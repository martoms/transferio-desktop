using System.Buffers.Binary;
using System.IO;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace Transferio.Desktop;

internal static class NativeHistoryPreview
{
    private const int MaxSourceBytes = 8 * 1024 * 1024;
    private const uint MaxImageSide = 6144;
    private const ulong MaxImagePixels = 12_000_000;
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];

    internal static string Extension(string? path) => Path.GetExtension(path)?.ToLowerInvariant() ?? "";
    internal static bool ImageExtension(string ext) => ext is ".png" or ".jpeg" or ".jpg";

    internal static async Task<byte[]> ReadBoundedAsync(string path)
    {
        var file = DesktopData.SafeExistingFile(path) ?? throw new IOException("Local file unavailable.");
        await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        if (input.Length is < 1 or > MaxSourceBytes) throw new InvalidDataException("Preview size is out of bounds.");
        var bytes = new byte[checked((int)input.Length)];
        await input.ReadExactlyAsync(bytes);
        if (input.ReadByte() != -1 || DesktopData.SafeExistingFile(file) is null)
            throw new IOException("Preview input changed.");
        return bytes;
    }

    internal static BitmapSource Image(string ext, byte[] content)
    {
        var bytes = content.AsSpan();
        bool png = ext == ".png";
        (uint Width, uint Height) size = png ? PngSize(bytes) : ImageExtension(ext) ? JpegSize(bytes) : default;
        if (size.Width == 0 || size.Height == 0 || size.Width > MaxImageSide || size.Height > MaxImageSide ||
            (ulong)size.Width * size.Height > MaxImagePixels)
            throw new InvalidDataException("Unsupported image dimensions or signature.");
        using var input = new MemoryStream(content, writable: false);
        const BitmapCreateOptions options = BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile;
        BitmapDecoder decoder = png
            ? new PngBitmapDecoder(input, options, BitmapCacheOption.OnLoad)
            : new JpegBitmapDecoder(input, options, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        if (frame.PixelWidth != size.Width || frame.PixelHeight != size.Height)
            throw new InvalidDataException("Decoded dimensions did not match the input header.");
        double scale = Math.Min(1.0, 1000.0 / Math.Max(frame.PixelWidth, frame.PixelHeight));
        BitmapSource display = scale < 1
            ? new TransformedBitmap(frame, new System.Windows.Media.ScaleTransform(scale, scale))
            : frame;
        display.Freeze();
        return display;
    }

    private static (uint Width, uint Height) PngSize(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 33 || !bytes[..8].SequenceEqual(PngSignature) ||
            BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(8, 4)) != 13 || !bytes.Slice(12, 4).SequenceEqual("IHDR"u8))
            return default;
        return (BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(16, 4)), BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(20, 4)));
    }

    private static (uint Width, uint Height) JpegSize(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 9 || bytes[0] != 0xff || bytes[1] != 0xd8) return default;
        int offset = 2;
        while (offset < bytes.Length - 4)
        {
            if (bytes[offset++] != 0xff) return default;
            while (offset < bytes.Length && bytes[offset] == 0xff) offset++;
            if (offset > bytes.Length - 3) return default;
            byte marker = bytes[offset++];
            if (marker is 0 or 0xd8 or 0xd9 or 0xda or >= 0xd0 and <= 0xd7) return default;
            int length = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset, 2));
            if (length < 2 || length > bytes.Length - offset) return default;
            if (marker is 0xc0 or 0xc1 or 0xc2)
            {
                if (length < 8 || bytes[offset + 2] != 8) return default;
                return (BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset + 5, 2)),
                        BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset + 3, 2)));
            }
            offset += length;
        }
        return default;
    }

    internal static async Task<BitmapSource> FirstPdfPageAsync(byte[] bytes)
    {
        if (bytes.Length < 9 || !bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8))
            throw new InvalidDataException("Invalid PDF signature.");
        using var input = await BufferAsync(bytes);
        var pdf = await PdfDocument.LoadFromStreamAsync(input);
        if (pdf.PageCount is < 1 or > 200 || pdf.IsPasswordProtected)
            throw new InvalidDataException("Use a non-password-protected PDF with up to 200 pages.");
        using var page = pdf.GetPage(0);
        var w = page.Size.Width;
        var h = page.Size.Height;
        if (!double.IsFinite(w) || !double.IsFinite(h) || w < 1 || h < 1 || w > 14_400 || h > 14_400)
            throw new InvalidDataException("PDF page is outside preview limits.");
        var scale = Math.Min(1, 1000 / Math.Max(w, h));
        using var target = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(target, new PdfPageRenderOptions
        {
            DestinationWidth = (uint)Math.Max(1, Math.Round(w * scale)),
            DestinationHeight = (uint)Math.Max(1, Math.Round(h * scale)),
            BitmapEncoderId = Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId
        });
        if (target.Size is 0 or > MaxSourceBytes) throw new InvalidDataException("PDF raster preview exceeds the limit.");
        using var reader = new DataReader(target.GetInputStreamAt(0));
        var size = (uint)target.Size;
        if (await reader.LoadAsync(size) != size) throw new EndOfStreamException();
        var picture = new byte[size];
        reader.ReadBytes(picture);
        return Image(".png", picture);
    }

    internal static bool IsSimpleWave(ReadOnlySpan<byte> source)
    {
        // Accept only little-endian linear PCM, bounded size/time, no auxiliary data sources.
        if (source.Length < 44 || !source[..4].SequenceEqual("RIFF"u8) ||
            !source.Slice(8, 4).SequenceEqual("WAVE"u8) || BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(4, 4)) != source.Length - 8)
            return false;
        int i = 12;
        uint bytesPerSecond = 0;
        ushort frameBytes = 0;
        bool data = false;
        while (i <= source.Length - 8)
        {
            var chunk = source.Slice(i, 4);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(i + 4, 4));
            i += 8;
            if (length > source.Length - i) return false;
            if (chunk.SequenceEqual("fmt "u8))
            {
                if (bytesPerSecond != 0 || length != 16) return false;
                var format = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(i, 2));
                var channels = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(i + 2, 2));
                var rate = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(i + 4, 4));
                bytesPerSecond = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(i + 8, 4));
                frameBytes = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(i + 12, 2));
                var bits = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(i + 14, 2));
                if (format != 1 || channels is < 1 or > 2 || bits is not (8 or 16) || rate is < 8_000 or > 48_000 ||
                    frameBytes != channels * bits / 8 || bytesPerSecond != rate * frameBytes)
                    return false;
            }
            else if (chunk.SequenceEqual("data"u8))
            {
                if (data || bytesPerSecond == 0 || length == 0 || length % frameBytes != 0 || length > 30 * bytesPerSecond)
                    return false;
                data = true;
            }
            else return false;
            i += (int)length + (int)(length & 1);
        }
        return data && i == source.Length;
    }

    internal static async Task<InMemoryRandomAccessStream> BufferAsync(byte[] bytes)
    {
        var stream = new InMemoryRandomAccessStream();
        try
        {
            using var output = stream.GetOutputStreamAt(0);
            using var writer = new DataWriter(output);
            writer.WriteBytes(bytes);
            if (await writer.StoreAsync() != bytes.Length || !await writer.FlushAsync())
                throw new IOException("Could not prepare local preview buffer.");
            writer.DetachStream();
            stream.Seek(0);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }
}
