using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Transferio.Desktop;

/// <summary>Only packaged web assets whose manifest was pinned at build time are allowed to run as
/// the offline app. No downloaded, mutable remote or development URL is used as a fallback.</summary>
internal sealed record OfflineWebBundle(string DirectoryPath, string SourceCommit)
{
    internal static readonly Uri Origin = new("https://transferio-offline.invalid/");
    internal static readonly Uri EntryPoint = new(Origin, "index.html#offline");
    private const string SourceMetadata = "TransferioOfflineWebSource";
    private const string ManifestMetadata = "TransferioOfflineWebManifestSha256";
    private const string ManifestName = "offline-bundle.json";
    private static string? Metadata(string key) => typeof(OfflineWebBundle).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(x => x.Key == key)?.Value;

    internal static bool IsConfigured => IsHex(Metadata(SourceMetadata),40) && IsHex(Metadata(ManifestMetadata),64);
    internal static OfflineWebBundle LoadPackaged() =>
        Verify(Path.Combine(AppContext.BaseDirectory, "offline-web"),
            Metadata(SourceMetadata), Metadata(ManifestMetadata));

    private static bool IsHex(string? value,int length) =>
        value?.Length == length && value.All(char.IsAsciiHexDigit);

    private sealed record Entry(string Path,string Sha256,long Size);
    private sealed record Manifest(string Source,Entry[] Files);

    internal static OfflineWebBundle Verify(string root,string? expectedCommit,string? expectedManifestHash)
    {
        if (!IsHex(expectedCommit,40) || !IsHex(expectedManifestHash,64))
            throw new InvalidDataException("Offline web assets are not pinned in this build.");
        var directory = new DirectoryInfo(Path.GetFullPath(root));
        if (!directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Missing or redirected offline web bundle.");
        var manifestFile = directory.GetFiles(ManifestName).SingleOrDefault();
        if (manifestFile is null || manifestFile.Length is <= 0 or > 256_000 ||
            (manifestFile.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Missing or unsafe offline manifest.");
        byte[] bytes = File.ReadAllBytes(manifestFile.FullName);
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes),Convert.FromHexString(expectedManifestHash!)))
            throw new InvalidDataException("Offline manifest does not match the pinned build.");
        var manifest = JsonSerializer.Deserialize<Manifest>(bytes,new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (manifest is null || !string.Equals(manifest.Source,expectedCommit,StringComparison.OrdinalIgnoreCase) ||
            manifest.Files is null || manifest.Files.Length is <= 0 or > 512)
            throw new InvalidDataException("Invalid offline asset manifest.");
        var expected = new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var file in manifest.Files)
        {
            if (file is null || string.IsNullOrEmpty(file.Path) || file.Path.Length > 240 ||
                file.Path.Split('/').Any(part => part is "" or "." or ".." || part.StartsWith('.')) ||
                file.Path.Contains('\\') || file.Path.Contains(':') || file.Path == ManifestName ||
                !IsHex(file.Sha256,64) || file.Size is < 0 or > 16*1024*1024 ||
                !expected.TryAdd(file.Path,file))
                throw new InvalidDataException("Unsafe manifest path or asset.");
            total += file.Size;
            if (total > 64*1024*1024) throw new InvalidDataException("Offline bundle exceeds its size limit.");
        }
        if (!expected.ContainsKey("index.html")) throw new InvalidDataException("Missing offline entry point.");
        var stack = new Stack<DirectoryInfo>();
        stack.Push(directory);
        int observed = 0;
        while (stack.TryPop(out var folder))
        {
            foreach (var child in folder.EnumerateFileSystemInfos())
            {
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Redirected offline asset.");
                if (child is DirectoryInfo next) { stack.Push(next); continue; }
                var file = (FileInfo)child;
                var relative = Path.GetRelativePath(directory.FullName,file.FullName).Replace('\\','/');
                if (relative == ManifestName) continue;
                if (!expected.Remove(relative,out var entry) || file.Length != entry.Size)
                    throw new InvalidDataException("Unexpected or altered offline asset.");
                using var stream = file.OpenRead();
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream),Convert.FromHexString(entry.Sha256)))
                    throw new InvalidDataException("Offline asset checksum mismatch.");
                if (++observed > 512) throw new InvalidDataException("Too many offline assets.");
            }
        }
        if (expected.Count != 0) throw new InvalidDataException("Missing offline asset.");
        return new(directory.FullName,manifest.Source);
    }

    internal static bool AllowsResource(string? uri) =>
        OnlineWindow.SameOrigin(Origin,uri) || OnlineWindow.SameOriginBlob(Origin,uri) ||
        uri?.StartsWith("data:",StringComparison.Ordinal) == true;
}
