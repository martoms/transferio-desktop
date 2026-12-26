namespace Transferio.History;

public enum ThemeMode { System, Light, Dark }

/// <summary>AutoAcceptNewFiles is a prospective preference, not a command to accept existing pending offers.</summary>
public sealed record TransferSettings(
    ThemeMode Theme = ThemeMode.System,
    bool AutoAcceptNewFiles = false,
    string? DownloadDirectory = null,
    bool PreferOffline = false,
    bool PreferBrowserLan = false);

public sealed class SettingsStore
{
    private readonly AtomicJson document;

    public SettingsStore(string? storageDirectory = null) =>
        document = new(storageDirectory, "settings.json", 32 * 1024);

    public TransferSettings Load()
    {
        var settings = document.Read(new TransferSettings());
        if (!Enum.IsDefined(settings.Theme) || !PrivatePaths.IsNormalizedOptional(settings.DownloadDirectory))
            throw new InvalidDataException("Transferio settings are invalid. Nothing was overwritten.");
        return settings;
    }

    public void Save(TransferSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!Enum.IsDefined(settings.Theme)) throw new ArgumentException("Invalid theme.");
        var normalized = settings with { DownloadDirectory = PrivatePaths.NormalizeOptional(settings.DownloadDirectory) };
        using var locked = document.Lock();
        document.Write(normalized);
    }
}
