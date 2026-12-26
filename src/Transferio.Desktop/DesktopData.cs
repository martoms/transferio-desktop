using System.IO;
using System.Windows;
using Transferio.History;
using ShareTheme = Transferio.History.ThemeMode;

namespace Transferio.Desktop;

internal static class DesktopData
{
    private static readonly SettingsStore settingsStore = new();
    private static readonly SemaphoreSlim historyGate = new(1, 1);
    private static long historyEpoch;
    internal static long HistoryEpoch => Interlocked.Read(ref historyEpoch);

    internal static async Task WriteObservedHistoryAsync(long epoch, Action write)
    {
        await historyGate.WaitAsync();
        try
        {
            // A successful Clear invalidates writes and retries observed before that Clear.
            if (epoch == HistoryEpoch)
                await Task.Run(write);
        }
        finally { historyGate.Release(); }
    }

    internal static async Task ClearHistoryAsync()
    {
        await historyGate.WaitAsync();
        try
        {
            await Task.Run(History.Clear); // Only metadata; no local file paths are passed to Clear.
            Interlocked.Increment(ref historyEpoch);
        }
        finally { historyGate.Release(); }
    }
    internal static TransferSettings Settings { get; private set; } = new();
    internal static HistoryStore History { get; } = new();

    internal static async Task<bool> LoadAsync()
    {
        try { Settings = await Task.Run(settingsStore.Load); }
        catch (Exception) { return false; }
        ApplyTheme();
        return true;
    }

    internal static async Task SaveSettings(TransferSettings next)
    {
        await Task.Run(() => settingsStore.Save(next));
        Settings = next;
        ApplyTheme();
    }

    internal static void ApplyTheme()
    {
        // WPF's native Fluent theme accounts for OS system mode and accessibility overrides.
#pragma warning disable WPF0001
        if (Application.Current is { } app)
        {
            BrandPalette.Apply(app, Settings.Theme);
            app.ThemeMode = Settings.Theme switch
            {
                ShareTheme.Light => System.Windows.ThemeMode.Light,
                ShareTheme.Dark => System.Windows.ThemeMode.Dark,
                _ => System.Windows.ThemeMode.System
            };
        }
#pragma warning restore WPF0001
    }

    internal static string? SafeExistingDirectory(string? path)
    {
        if (path is null) return null;
        try
        {
            if (!DrivePath(path)) return null;
            var canonical = Path.GetFullPath(path);
            var drive = new DriveInfo(Path.GetPathRoot(canonical)!);
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) return null;
            for (DirectoryInfo? folder = new DirectoryInfo(canonical); folder is not null; folder = folder.Parent)
            {
                if (!folder.Exists || (folder.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            }
            return canonical;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    internal static string? SafeExistingFile(string? input)
    {
        try
        {
            if (input is null || !DrivePath(input)) return null;
            var file = Path.GetFullPath(input);
            if (SafeExistingDirectory(Path.GetDirectoryName(file)) is null || !File.Exists(file)) return null;
            const FileAttributes unsupported = FileAttributes.Device | FileAttributes.ReparsePoint | FileAttributes.Directory;
            return (File.GetAttributes(file) & unsupported) == 0 ? file : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    private static bool DrivePath(string path) => path.Length >= 3 && char.IsAsciiLetter(path[0]) &&
        path[1] == ':' && path[2] is '\\' or '/' && path.IndexOf(':', 2) < 0;
}
