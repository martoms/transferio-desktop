using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Transferio.Pairing.Transfers;

// Check ancestors before descendants so even metadata probes cannot traverse a network junction.
internal static class LocalFilePath
{
    internal static string? Checked(string? path, bool directory)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var root = Path.GetPathRoot(full);
            if (root is null) return null;
            if (OperatingSystem.IsWindows())
            {
                if (root.Length != 3 || root[1] != ':' || root[2] != '\\' || full.AsSpan(root.Length).Contains(':')) return null;
                var target = new char[1024];
                var length = QueryDosDeviceW(root[..2], target, (uint)target.Length);
                const string physical = @"\Device\HarddiskVolume";
                ReadOnlySpan<char> mapping = target;
                int end = mapping.IndexOf('\0');
                if (length == 0 || end <= physical.Length || !mapping.StartsWith(physical, StringComparison.OrdinalIgnoreCase)) return null;
                foreach (char digit in mapping[physical.Length..end])
                    if (digit is < '0' or > '9') return null;
            }
            if (new DriveInfo(root).DriveType != DriveType.Fixed) return null;
            var parts = full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            string current = root;
            if (!Ordinary(File.GetAttributes(root), directory: true)) return null;
            for (int i = 0; i < parts.Length; i++)
            {
                current = Path.Combine(current, parts[i]);
                if (!Ordinary(File.GetAttributes(current), directory: i != parts.Length - 1 || directory)) return null;
            }
            return parts.Length != 0 || directory ? full : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    internal static string CreateChildDirectory(string parent, string name, bool mustBeNew = false)
    {
        if (Checked(parent, directory: true) is not { } valid) throw new IOException("Unsafe directory.");
        var next = Path.Combine(valid, name);
        if (OperatingSystem.IsWindows())
        {
            // Call the one-component create directly. Avoid probing targets of a preexisting junction.
            if (!CreateDirectoryW(next, IntPtr.Zero))
            {
                if (Marshal.GetLastWin32Error() != 183 || mustBeNew) throw new IOException("Cannot create an owned local directory.");
            }
        }
        else
        {
            if (mustBeNew && (Directory.Exists(next) || File.Exists(next))) throw new IOException("Directory already exists.");
            Directory.CreateDirectory(next);
        }
        return Checked(next, directory: true) ?? throw new IOException("Unsafe directory.");
    }

    internal static void VerifyOpened(FileStream stream, string expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        var result = new char[32768];
        var length = GetFinalPathNameByHandleW(stream.SafeFileHandle, result, (uint)result.Length, 0);
        ReadOnlySpan<char> resolved = result;
        if (length is < 5 or >= 32768 || !resolved[..4].SequenceEqual(@"\\?\") ||
            !resolved.Slice(4, (int)length - 4).Equals(expected, StringComparison.OrdinalIgnoreCase) ||
            Checked(expected, directory: false) is null) throw new IOException("Opened file is not the selected local path.");
    }

    private static bool Ordinary(FileAttributes value, bool directory) =>
        (value & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0 &&
        ((value & FileAttributes.Directory) != 0) == directory;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, IntPtr securityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint QueryDosDeviceW(string name, [Out] char[] target, uint capacity);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint capacity, uint flags);
}