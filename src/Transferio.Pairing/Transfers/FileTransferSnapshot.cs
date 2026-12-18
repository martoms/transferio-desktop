using System.Text.Json.Serialization;

namespace Transferio.Pairing.Transfers;

public sealed record FileTransferSnapshot(Guid Id, string Direction, string Name, long Size, long Offset, string State)
{
    public string? SourceFingerprint { get; init; }
    [JsonIgnore] public string? SavedPath { get; init; }
}

internal sealed class TransferEntry(Guid id, string direction, string originalName, string name, long size, string spool, string? sourceFingerprint)
{
    public readonly Guid Id = id;
    public readonly string Direction = direction, OriginalName = originalName, Name = name, Spool = spool;
    public readonly long Size = size;
    public readonly string? SourceFingerprint = sourceFingerprint;
    public readonly SemaphoreSlim Io = new(1, 1);
    public readonly CancellationTokenSource Stop = new();
    public long Offset;
    public bool SpoolOwned, DownloadExposed;
    public string State = "Offered";
    public string? Destination, SavedPath;
    public FileTransferSnapshot Snapshot() => new(Id, Direction, Name, Size, Offset, State) { SavedPath = SavedPath, SourceFingerprint = SourceFingerprint };
}