using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Transferio.History;

internal sealed class AtomicJson
{
    private readonly string directory;
    private readonly string path;
    private readonly long maxBytes;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8
    };

    internal AtomicJson(string? storageDirectory, string filename, long maxBytes)
    {
        if (storageDirectory is null)
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!Path.IsPathFullyQualified(local)) throw new IOException("The local Windows user profile is unavailable.");
            storageDirectory = Path.Combine(local, "Transferio", "data");
        }
        directory = Path.GetFullPath(storageDirectory);
        path = Path.Combine(directory, filename);
        this.maxBytes = maxBytes;
    }

    internal FileStream Lock()
    {
        Directory.CreateDirectory(directory);
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            try { return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(1))
            {
                Thread.Sleep(25);
            }
        }
    }

    internal T Read<T>(T onMissing) where T : class
    {
        try
        {
            // Permit an atomic replace while retaining our open snapshot.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length <= 0 || file.Length > maxBytes) throw new InvalidDataException("The saved data is outside its allowed size.");
            return JsonSerializer.Deserialize<T>(file,Options)
                ?? throw new InvalidDataException("The saved data is invalid.");
        }
        catch (FileNotFoundException) { return onMissing; }
        catch (DirectoryNotFoundException) { return onMissing; }
        catch (JsonException) { throw new InvalidDataException("The saved data is invalid. Nothing was overwritten."); }
    }

    internal void Write<T>(T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value,Options);
        if (bytes.LongLength > maxBytes) throw new IOException("The saved data would exceed its allowed size.");
        var temporary = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        var created = false;
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (created && File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
