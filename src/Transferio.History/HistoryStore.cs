using System.IO;

namespace Transferio.History;

public enum EntryKind { Text, File }
public enum TransferDirection { Sent, Received }

/// <summary>Only a completed transfer's user content or a native file reference, not a live session or credential.</summary>
public sealed record HistoryEntry(
    Guid Id, EntryKind Kind, TransferDirection Direction, DateTimeOffset CreatedUtc,
    string? Text = null, string? FileName = null, long? SizeBytes = null, string? LocalPath = null);

/// <summary>A bounded, per-user snapshot. Removing history never touches the referenced file.</summary>
public sealed class HistoryStore
{
    public const int Capacity = 100;
    public const int MaximumTextLength = 16_384;
    private const int MaximumNameLength = 255;
    private static readonly long MaximumDocumentBytes = 12L * 1024 * 1024;
    private readonly AtomicJson document;

    public HistoryStore(string? storageDirectory = null) =>
        document = new(storageDirectory, "history.json", MaximumDocumentBytes);

    public IReadOnlyList<HistoryEntry> Load() => Array.AsReadOnly(Read());

    public HistoryEntry AddText(TransferDirection direction, string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        if (text.Length > MaximumTextLength) throw new ArgumentException("Text is too long for transfer history.");
        return Add(new(Guid.NewGuid(), EntryKind.Text, direction, DateTimeOffset.UtcNow, Text: text));
    }

    public HistoryEntry AddFile(TransferDirection direction, string name, long sizeBytes, string? localPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegative(sizeBytes);
        if (!ValidName(name)) throw new ArgumentException("Invalid history filename.");
        return Add(new(Guid.NewGuid(), EntryKind.File, direction, DateTimeOffset.UtcNow,
                       FileName: name, SizeBytes: sizeBytes, LocalPath: PrivatePaths.NormalizeOptional(localPath)));
    }

    public bool Remove(Guid id)
    {
        if (id == Guid.Empty) return false;
        using var locked = document.Lock();
        var entries = Read();
        var updated = entries.Where(e => e.Id != id).ToArray();
        if (updated.Length == entries.Length) return false;
        document.Write(updated);
        return true;
    }

    public void Clear()
    {
        using var locked = document.Lock();
        // An explicit user clear may also recover a corrupted history file.
        document.Write(Array.Empty<HistoryEntry>());
    }

    private HistoryEntry Add(HistoryEntry entry)
    {
        if (!Enum.IsDefined(entry.Direction)) throw new ArgumentException("Invalid transfer direction.");
        using var locked = document.Lock();
        var entries = Read();
        document.Write(entries.Take(Capacity - 1).Prepend(entry).ToArray());
        return entry;
    }

    private HistoryEntry[] Read()
    {
        var entries = document.Read(Array.Empty<HistoryEntry>());
        if (entries.Length > Capacity || entries.Any(e => !ValidEntry(e)) ||
            entries.Select(e => e.Id).Distinct().Count() != entries.Length)
            throw new InvalidDataException("Transfer history is invalid. Nothing was overwritten.");
        return entries;
    }

    private static bool ValidEntry(HistoryEntry? e)
    {
        if (e is null || e.Id == Guid.Empty || !Enum.IsDefined(e.Direction) || e.CreatedUtc == default ||
            e.CreatedUtc.Offset != TimeSpan.Zero) return false;
        return e.Kind switch
        {
            EntryKind.Text => e.Text is { Length: > 0 and <= MaximumTextLength } &&
                              e.FileName is null && e.SizeBytes is null && e.LocalPath is null,
            EntryKind.File => e.Text is null && e.FileName is { } name && ValidName(name) &&
                              e.SizeBytes is >= 0 && PrivatePaths.IsNormalizedOptional(e.LocalPath),
            _ => false
        };
    }

    private static bool ValidName(string name) => name.Length is > 0 and <= MaximumNameLength &&
        !string.IsNullOrWhiteSpace(name) && name is not ("." or "..") &&
        !name.Any(c => char.IsControl(c) || c is '/' or '\\');
}
