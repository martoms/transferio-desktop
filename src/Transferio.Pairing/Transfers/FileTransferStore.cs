using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Transferio.Pairing.Transfers;

public sealed class FileTransferStore : IAsyncDisposable
{
    public const int MaxChunkSize = 1024 * 1024;
    public const long MaxFileSize = 128L * 1024 * 1024;
    private const long MaxSessionBytes = 256L * 1024 * 1024;
    private const int MaxFiles = 16;
    private const string Incoming = "PhoneToPc", Outgoing = "PcToPhone";
    private readonly object gate = new();
    private readonly Dictionary<Guid, TransferEntry> entries = [];
    private readonly HashSet<Guid> drainedReceipts = [];
    private readonly Func<bool> verified;
    private readonly string directory, spoolAnchor;
    private readonly bool useAppSpool;
    private bool spoolInitialized;
    private long reserved;
    private bool stopped;
    private string? autoDestination;

    internal FileTransferStore(Func<bool> verified, string? spoolParent = null)
    {
        this.verified = verified;
        useAppSpool = spoolParent is null;
        spoolAnchor = spoolParent ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var spoolBase = useAppSpool ? Path.Combine(spoolAnchor, "Transferio", "private-spool") : spoolAnchor;
        directory = Path.Combine(spoolBase, "Transferio-session-" + Guid.NewGuid().ToString("N"));
    }

    private bool Active => !stopped && verified();

    public IReadOnlyList<FileTransferSnapshot> GetSnapshot()
    {
        lock (gate) return Active ? entries.Values.Where(x => x.State != "Preparing").Select(x => x.Snapshot()).ToArray() : [];
    }

    // Native-only history ingest. Browser endpoints always use the live verified snapshot instead.
    public IReadOnlyList<FileTransferSnapshot> DrainCompletedDesktopReceipts()
    {
        lock (gate)
            return entries.Values.Where(e => e.State == "Complete" && drainedReceipts.Add(e.Id))
                .Select(e => e.Snapshot() with { SourceFingerprint = null }).ToArray();
    }

    internal FileTransferSnapshot? Find(Guid id)
    {
        lock (gate) return Active && entries.GetValueOrDefault(id) is { State: not "Preparing" } e ? e.Snapshot() : null;
    }

    public bool SetAutoAcceptFromPhone(string? destinationDirectory)
    {
        string? destination = NormalizeDirectory(destinationDirectory);
        lock (gate)
        {
            if (!Active || (destinationDirectory is not null && destination is null)) return false;
            autoDestination = destination;
            return true;
        }
    }

    private TransferEntry? Reserve(Guid id, string direction, string suppliedName, long size, string? fingerprint = null)
    {
        if (!Active || id == Guid.Empty || entries.ContainsKey(id) || entries.Count >= MaxFiles ||
            suppliedName.Length is 0 or > 255 || size < 0 || size > MaxFileSize || reserved + size > MaxSessionBytes)
            return null;
        var e = new TransferEntry(id, direction, suppliedName, SafeName(suppliedName), size, Path.Combine(directory, id.ToString("N") + ".part"), fingerprint);
        entries.Add(id, e);
        reserved += size;
        return e;
    }

    public async Task<FileTransferSnapshot?> OfferFromDesktopAsync(string path, CancellationToken cancellationToken = default)
    {
        TransferEntry? e = null;
        try
        {
            var checkedSource = LocalFilePath.Checked(path, directory: false);
            if (checkedSource is null) return null;
            var source = new FileInfo(checkedSource);
            lock (gate)
            {
                e = Reserve(Guid.NewGuid(), Outgoing, source.Name, source.Length);
                if (e is null) return null;
                e.State = "Preparing";
                e.Io.Wait(); // A new entry cannot yet have another holder while gate is held.
            }
            try
            {
                using var until = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, e.Stop.Token);
                EnsureSpool();
                if (LocalFilePath.Checked(source.FullName, directory: false) is null) throw new IOException("Source directory changed.");
                await using (var input = new FileStream(source.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    LocalFilePath.VerifyOpened(input, source.FullName);
                    await using var output = new FileStream(e.Spool, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
                    LocalFilePath.VerifyOpened(output, e.Spool);
                    e.SpoolOwned = true;
                    await CopyBytesAsync(input, output, e.Size, until.Token);
                    if (input.ReadByte() != -1) throw new IOException("Source length changed.");
                    await output.FlushAsync(until.Token);
                }
                lock (gate)
                {
                    if (!Active || e.State != "Preparing") return null;
                    e.State = "Offered";
                    return e.Snapshot();
                }
            }
            finally { e.Io.Release(); }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or OperationCanceledException or NotSupportedException)
        {
            if (e is not null)
            {
                lock (gate) if (e.State == "Preparing") e.State = ex is OperationCanceledException ? "Cancelled" : "Failed";
                DeleteSpool(e);
            }
            return null;
        }
    }

    internal async Task<FileTransferSnapshot?> OfferFromPhoneAsync(Guid id, string? name, long size, CancellationToken token, string? sourceFingerprint = null)
    {
        if (name is null || (sourceFingerprint is not null &&
            (sourceFingerprint.Length != 64 || sourceFingerprint.Any(c => c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')))))
            return null;
        TransferEntry? e;
        string? destination;
        lock (gate)
        {
            if (!Active) return null;
            if (entries.TryGetValue(id, out var existing))
                return existing.Direction == Incoming && existing.OriginalName == name && existing.Size == size && existing.SourceFingerprint == sourceFingerprint ? existing.Snapshot() : null;
            e = Reserve(id, Incoming, name, size, sourceFingerprint);
            destination = autoDestination;
        }
        if (e is null) return null;
        if (destination is not null) await AcceptFromPhoneAsync(id, destination, token);
        return Find(id);
    }

    public async Task<bool> AcceptFromPhoneAsync(Guid id, string destinationDirectory, CancellationToken cancellationToken = default)
    {
        var target = NormalizeDirectory(destinationDirectory);
        if (target is null) return false;
        TransferEntry? e;
        lock (gate)
        {
            if (!Active || !entries.TryGetValue(id, out e) || e.Direction != Incoming) return false;
            if (e.State is "Accepted" or "Complete") return e.Destination == target;
            if (e.State != "Offered") return false;
            e.Destination = target;
            e.State = "Accepted";
        }
        if (e.Size != 0) return true;
        await e.Io.WaitAsync();
        try { return await SaveIncomingAsync(e, cancellationToken); }
        finally { e.Io.Release(); }
    }

    public bool DeclineFromPhone(Guid id) => Decline(id, Incoming);
    internal bool DeclineOnPhone(Guid id) => Decline(id, Outgoing);
    private bool Decline(Guid id, string direction)
    {
        lock (gate)
        {
            if (!Active || !entries.TryGetValue(id, out var e) || e.Direction != direction) return false;
            if (e.State == "Declined") return true;
            if (e.State != "Offered") return false;
            e.State = "Declined";
            e.Stop.Cancel();
            DeleteSpool(e);
            return true;
        }
    }

    internal bool AcceptOnPhone(Guid id)
    {
        lock (gate)
        {
            if (!Active || !entries.TryGetValue(id, out var e) || e.Direction != Outgoing) return false;
            if (e.State == "Accepted") return true;
            if (e.State != "Offered") return false;
            e.State = "Accepted";
            return true;
        }
    }

    public bool Cancel(Guid id)
    {
        TransferEntry e;
        lock (gate)
        {
            if (!Active || !entries.TryGetValue(id, out var found)) return false;
            e = found;
            if (e.State == "Cancelled") return true;
            if (e.State is not ("Preparing" or "Offered" or "Accepted")) return false;
            e.State = "Cancelled";
        }
        e.Stop.Cancel();
        if (e.Io.Wait(0))
        {
            try { DeleteSpool(e); }
            finally { e.Io.Release(); }
        }
        return true;
    }

    internal async Task<bool> UploadAsync(Guid id, long offset, int count, Stream body, CancellationToken token)
    {
        if (offset < 0 || count is < 1 or > MaxChunkSize) return false;
        TransferEntry e;
        lock (gate)
        {
            if (!Active || !entries.TryGetValue(id, out var found) || found.Direction != Incoming) return false;
            e = found;
        }
        if (!await e.Io.WaitAsync(0, token)) return false;
        try
        {
            lock (gate)
                if (!Active || e.State != "Accepted" || e.Offset != offset || count > e.Size - offset) return false;

            using var until = CancellationTokenSource.CreateLinkedTokenSource(e.Stop.Token, token);
            EnsureSpool();
            if (e.SpoolOwned && LocalFilePath.Checked(e.Spool, directory: false) is null) throw new IOException("Spool changed.");
            await using (var output = new FileStream(e.Spool, e.SpoolOwned ? FileMode.Open : FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
            {
                LocalFilePath.VerifyOpened(output, e.Spool);
                e.SpoolOwned = true;
                output.SetLength(offset);
                output.Position = offset;
                try
                {
                    await CopyBytesAsync(body, output, count, until.Token, resumableInput: true);
                    await output.FlushAsync(until.Token);
                }
                catch { output.SetLength(offset); throw; }
            }
            lock (gate)
            {
                if (!Active || e.State != "Accepted") return false;
                e.Offset += count;
            }
            return e.Offset != e.Size || await SaveIncomingAsync(e, token);
        }
        catch (OperationCanceledException) { return false; } // interrupted delivery may resume from the last committed offset.
        catch (EndOfStreamException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (gate) if (e.State == "Accepted") e.State = "Failed";
            return false;
        }
        finally
        {
            lock (gate) if (e.State is "Cancelled" or "Failed") DeleteSpool(e);
            e.Io.Release();
        }
    }

    private async Task<bool> SaveIncomingAsync(TransferEntry e, CancellationToken token)
    {
        string? temp = null;
        bool tempOwned = false;
        try
        {
            using var until = CancellationTokenSource.CreateLinkedTokenSource(e.Stop.Token, token);
            lock (gate)
            {
                if (!Active) return false;
                if (e.State == "Complete") return true;
                if (e.State != "Accepted") return false;
            }
            var destination = e.Destination!;
            if (LocalFilePath.Checked(destination, directory: true) is null) throw new IOException("Save directory changed.");
            temp = Path.Combine(destination, ".transferio-" + Guid.NewGuid().ToString("N") + ".part");
            await using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
            {
                LocalFilePath.VerifyOpened(target, temp);
                tempOwned = true;
                if (e.Size > 0)
                {
                    if (!e.SpoolOwned || LocalFilePath.Checked(e.Spool, directory: false) is null) throw new IOException("Spool changed.");
                    await using var input = File.OpenRead(e.Spool);
                    LocalFilePath.VerifyOpened(input, e.Spool);
                    if (e.SourceFingerprint is { } fingerprint)
                        await CopyFingerprintedAsync(input, target, e.Size, fingerprint, until.Token);
                    else await CopyBytesAsync(input, target, e.Size, until.Token);
                }
                else if (e.SourceFingerprint is { } emptyFingerprint && emptyFingerprint != Convert.ToHexStringLower(SHA256.HashData(Array.Empty<byte>())))
                    throw new IOException("Source fingerprint changed.");
                await target.FlushAsync(until.Token);
                target.Flush(flushToDisk: true);
            }
            if (LocalFilePath.Checked(temp, directory: false) is null) throw new IOException("Save directory changed.");
            MarkAsUntrusted(temp);
            lock (gate)
            {
                if (!Active || e.State != "Accepted" || until.IsCancellationRequested) return false;
                for (int n = 0; n < 1000; n++)
                {
                    var name = n == 0 ? e.Name : Path.GetFileNameWithoutExtension(e.Name) + " (" + n.ToString(CultureInfo.InvariantCulture) + ")" + Path.GetExtension(e.Name);
                    var final = Path.Combine(destination, name);
                    if (LocalFilePath.Checked(temp, directory: false) is null ||
                        LocalFilePath.Checked(destination, directory: true) is null) throw new IOException("Save directory changed.");
                    try { File.Move(temp, final, overwrite: false); }
                    catch (IOException) when (File.Exists(final) || Directory.Exists(final)) { continue; }
                    e.State = "Complete";
                    e.SavedPath = final;
                    DeleteSpool(e);
                    return true;
                }
                e.State = "Failed";
                return false;
            }
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (gate) if (e.State == "Accepted") e.State = "Failed";
            return false;
        }
        finally { if (tempOwned && temp is not null) TryDelete(temp); }
    }

    // Retrying the final save is safe when all bytes were committed but the last request was lost/cancelled.
    internal async Task<bool> FinishUploadAsync(Guid id, CancellationToken token)
    {
        TransferEntry e;
        lock (gate)
        {
            if (!Active || !entries.TryGetValue(id, out var found) || found.Direction != Incoming) return false;
            e = found;
            if (e.State == "Complete") return true;
            if (e.State != "Accepted" || e.Offset != e.Size) return false;
        }
        if (!await e.Io.WaitAsync(0, token)) return false;
        try
        {
            lock (gate)
            {
                if (!Active || e.State is not ("Accepted" or "Complete")) return false;
                if (e.State == "Complete") return true;
            }
            return await SaveIncomingAsync(e, token);
        }
        finally { e.Io.Release(); }
    }

    internal bool MarkReceived(Guid id)
    {
        lock (gate)
        {
            if (!Active || !entries.TryGetValue(id, out var e) || e.Direction != Outgoing) return false;
            if (e.State == "Complete") return true;
            if (e.State != "Accepted" || !e.DownloadExposed) return false;
            e.Offset = e.Size;
            e.State = "Complete";
            return true;
        }
    }

    internal (FileStream Stream, string Name, CancellationToken Stop)? Download(Guid id)
    {
        lock (gate)
        {
            if (!Active || !entries.TryGetValue(id, out var e) || e.Direction != Outgoing || e.State is not ("Accepted" or "Complete")) return null;
            if (!e.SpoolOwned || LocalFilePath.Checked(e.Spool, directory: false) is null) return null;
            FileStream? stream = null;
            try
            {
                stream = new FileStream(e.Spool, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536, FileOptions.Asynchronous);
                LocalFilePath.VerifyOpened(stream, e.Spool);
                e.DownloadExposed = true;
                return (stream, e.Name, e.Stop.Token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { stream?.Dispose(); return null; }
        }
    }

    private static async Task CopyFingerprintedAsync(Stream input, Stream output, long size, string fingerprint, CancellationToken token)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] block = new byte[MaxChunkSize];
        while (size > 0)
        {
            int count = (int)Math.Min(size, block.Length);
            await input.ReadExactlyAsync(block.AsMemory(0, count), token);
            var blockHex = Convert.ToHexStringLower(SHA256.HashData(block.AsSpan(0, count)));
            digest.AppendData(Encoding.ASCII.GetBytes(blockHex));
            await output.WriteAsync(block.AsMemory(0, count), token);
            size -= count;
        }
        if (Convert.ToHexStringLower(digest.GetHashAndReset()) != fingerprint) throw new IOException("Source fingerprint changed.");
    }

    private static async Task CopyBytesAsync(Stream input, Stream output, long count, CancellationToken token, bool resumableInput = false)
    {
        byte[] buffer = new byte[65536];
        while (count > 0)
        {
            int n;
            try { n = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(count, buffer.Length)), token); }
            catch (IOException ex) when (resumableInput) { throw new EndOfStreamException("Upload interrupted.", ex); }
            if (n == 0) throw new EndOfStreamException();
            await output.WriteAsync(buffer.AsMemory(0, n), token);
            count -= n;
        }
    }

    internal static string SafeName(string name)
    {
        var chars = name.Take(128).Select(c => char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format ||
            "<>:\"/\\|?*".Contains(c) ? '_' : c).ToArray();
        var safe = new string(chars).Trim().Trim('.');
        if (safe.Length > 0 && char.IsHighSurrogate(safe[^1])) safe = safe[..^1];
        safe = safe.TrimEnd(' ', '.');
        if (safe.Length == 0) safe = "file";
        var stem = safe.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
             "123456789¹²³".Contains(stem[3]))) safe = "_" + safe;
        return safe;
    }

    private static string? NormalizeDirectory(string? path) => LocalFilePath.Checked(path, directory: true);

    private void EnsureSpool()
    {
        lock (gate)
        {
            if (!Active) throw new IOException("Session ended.");
            if (spoolInitialized)
            {
                if (LocalFilePath.Checked(directory, directory: true) is null) throw new IOException("Spool changed.");
                return;
            }
            string parent = LocalFilePath.Checked(spoolAnchor, directory: true) ?? throw new IOException("No local app storage.");
            if (useAppSpool)
            {
                parent = LocalFilePath.CreateChildDirectory(parent, "Transferio");
                parent = LocalFilePath.CreateChildDirectory(parent, "private-spool");
            }
            LocalFilePath.CreateChildDirectory(parent, Path.GetFileName(directory), mustBeNew: true);
            spoolInitialized = true;
        }
    }

    private static void MarkAsUntrusted(string ownedTemp)
    {
        if (!OperatingSystem.IsWindows() ||
            !string.Equals(new DriveInfo(Path.GetPathRoot(ownedTemp)!).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase)) return;
        // Add Mark of the Web to the uniquely created local reservation before its atomic rename.
        using var zone = new FileStream(ownedTemp + ":Zone.Identifier", FileMode.CreateNew, FileAccess.Write, FileShare.None);
        zone.Write("[ZoneTransfer]\r\nZoneId=3\r\n"u8);
    }

    private static void DeleteSpool(TransferEntry e)
    {
        if (e.SpoolOwned) TryDelete(e.Spool);
    }

    private static void TryDelete(string path)
    {
        if (LocalFilePath.Checked(path, directory: false) is null) return;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public async ValueTask DisposeAsync()
    {
        TransferEntry[] all;
        lock (gate)
        {
            if (stopped) return;
            stopped = true;
            all = entries.Values.ToArray();
        }
        foreach (var e in all) e.Stop.Cancel();
        foreach (var e in all)
        {
            await e.Io.WaitAsync();
            try { DeleteSpool(e); }
            finally { e.Io.Release(); }
        }
        try { if (spoolInitialized && LocalFilePath.Checked(directory, directory: true) is not null) Directory.Delete(directory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}