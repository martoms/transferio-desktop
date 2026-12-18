using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Transferio.Pairing;
using Transferio.Pairing.Transfers;

static void Check(bool yes, string name)
{
    if (!yes) throw new InvalidOperationException(name);
    Console.WriteLine("PASS: " + name);
}

static async Task<HttpResponseMessage> Post(HttpClient client, Uri origin, string path, HttpContent content, bool authorizedOrigin = true)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, path));
    request.Headers.Add("Origin", authorizedOrigin ? origin.GetLeftPart(UriPartial.Authority) : "https://unrelated.invalid");
    request.Headers.Add("X-Transferio", "1");
    request.Content = content;
    return await client.SendAsync(request);
}

static async Task<HttpResponseMessage> Chunk(HttpClient client, Uri origin, Guid id, long offset, byte[] bytes, bool authorizedOrigin = true)
{
    using var content = new ByteArrayContent(bytes);
    content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
    return await Post(client, origin, $"/api/files/{id:D}/chunk?offset={offset}", content, authorizedOrigin);
}

static HttpClient Client(X509Certificate2 trustedRoot)
{
    var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
    handler.ServerCertificateCustomValidationCallback = (_, cert, _, ssl) =>
    {
        if (cert is null || (ssl & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None) return false;
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(trustedRoot);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
        return chain.Build(cert);
    };
    return new(handler) { Timeout = TimeSpan.FromSeconds(20) };
}

static (X509Certificate2, X509Certificate2) NewIdentity()
{
    using var rk = RSA.Create(2048);
    using var sk = RSA.Create(2048);
    var rootReq = new CertificateRequest("CN=Transferio file checks", rk, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
    rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
    using var signer = rootReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddDays(1));
    var request = new CertificateRequest("CN=Transferio file checks leaf", sk, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    var san = new SubjectAlternativeNameBuilder();
    san.AddIpAddress(IPAddress.Loopback);
    request.CertificateExtensions.Add(san.Build());
    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
    request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
    request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
    using var issued = request.Create(signer, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1), RandomNumberGenerator.GetBytes(16));
    using var leaf = issued.CopyWithPrivateKey(sk);
    var publicRoot = X509CertificateLoader.LoadCertificate(signer.RawData);
    if (!OperatingSystem.IsWindows()) return (publicRoot, issued.CopyWithPrivateKey(sk));
    var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    var pfx = leaf.Export(X509ContentType.Pkcs12, key);
    try { return (publicRoot, X509CertificateLoader.LoadPkcs12(pfx, key, X509KeyStorageFlags.UserKeySet)); }
    catch { publicRoot.Dispose(); throw; }
    finally { CryptographicOperations.ZeroMemory(pfx); }
}

var fixture = Path.Combine(Path.GetTempPath(), "Transferio-file-check-" + Guid.NewGuid().ToString("N"));
var destination = Path.Combine(fixture, "saved");
Directory.CreateDirectory(destination);
try
{
    bool ready = false;
    Check(LocalFilePath.Checked(destination, directory: true) == destination, "accept an ordinary local destination");
    if (OperatingSystem.IsWindows())
    {
        Check(LocalFilePath.Checked(@"\\transferio-offline-fixture.invalid\share", directory: true) is null,
            "reject UNC destinations before probing storage");
        var alias = Path.Combine(fixture, "redirected");
        bool linked = false;
        try { Directory.CreateSymbolicLink(alias, destination); linked = true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        { Console.WriteLine("SKIP: runner cannot create a directory symlink"); }
        if (linked)
        {
            try { Check(LocalFilePath.Checked(alias, directory: true) is null &&
                LocalFilePath.Checked(Path.Combine(alias, "subdirectory"), directory: true) is null,
                "reject reparse paths and ancestors"); }
            finally { Directory.Delete(alias); }
        }
    }
    byte[] bytes = [0, 255, 184, 11, 100, 24, 9];
    var id = Guid.NewGuid();
    string fingerprint = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(
        Convert.ToHexStringLower(SHA256.HashData(bytes)))));
    await using (var store = new FileTransferStore(() => ready, fixture))
    {
        Check((await store.OfferFromPhoneAsync(id, "../sample.bin", bytes.Length, default)) is null,
            "unverified peer cannot reserve a transfer");
        ready = true;
        Check(FileTransferStore.SafeName("CON.txt") == "_CON.txt" &&
            FileTransferStore.SafeName("..\\..\\file.txt").IndexOfAny(['/', '\\', ':']) == -1 &&
            !FileTransferStore.SafeName("name\u202e.exe").Contains('\u202e'),
            "names reject traversal, reserved device stems and bidi controls");
        var offer = await store.OfferFromPhoneAsync(id, "../sample.bin", bytes.Length, default, fingerprint);
        Check(offer?.SourceFingerprint == fingerprint, "verified peer can recover the accepted file fingerprint");
        Check(offer is { State: "Offered", Offset: 0 }, "new offer awaits explicit consent");
        Check(!await store.UploadAsync(id, 0, bytes.Length, new MemoryStream(bytes), default), "refuse upload before consent");
        Check(store.SetAutoAcceptFromPhone(destination) && store.Find(id)?.State == "Offered", "autoaccept is prospective only");
        var empty = await store.OfferFromPhoneAsync(Guid.NewGuid(), "zero.bin", 0, default);
        Check(empty is { State: "Complete", SavedPath: not null } && new FileInfo(empty.SavedPath).Length == 0, "zero-byte offer saves after future autoaccept");
        var existingName = Path.Combine(destination, offer!.Name);
        await File.WriteAllTextAsync(existingName, "original copy");
        Check(await store.AcceptFromPhoneAsync(id, destination), "native PC confirms save directory");
        Check(!await store.UploadAsync(id, 0, 4, new MemoryStream(bytes[..2]), default) && store.Find(id)?.Offset == 0,
            "truncated uploaded chunk does not advance committed offset");
        Check(await store.UploadAsync(id, 0, 3, new MemoryStream(bytes[..3]), default) && store.Find(id)?.Offset == 3,
            "complete chunk advances authoritative offset");
        Check(!await store.UploadAsync(id, 0, 3, new MemoryStream([7, 7, 7]), default) && store.Find(id)?.Offset == 3,
            "replayed conflicting offset cannot corrupt partial bytes");
        Check(await store.UploadAsync(id, 3, 4, new MemoryStream(bytes[3..]), default), "resume from confirmed offset completes");
        var saved = store.Find(id);
        Check(saved is { State: "Complete", SavedPath: not null } &&
            Path.GetDirectoryName(saved.SavedPath) == destination && saved.SavedPath != existingName &&
            File.ReadAllBytes(saved.SavedPath).SequenceEqual(bytes) && File.ReadAllText(existingName) == "original copy",
            "same-directory atomic save preserves colliding file and matches exactly");
        if (OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(destination)!).DriveFormat == "NTFS")
        {
            var mark = File.ReadAllText(saved!.SavedPath! + ":Zone.Identifier");
            Check(mark.Contains("ZoneId=3", StringComparison.Ordinal), "NTFS passes Mark of the Web through final rename");
        }
        Check(await store.FinishUploadAsync(id, default), "complete-save retry is idempotent");
        Check((await store.OfferFromPhoneAsync(id, "../sample.bin", bytes.Length, default, fingerprint))?.SavedPath == saved!.SavedPath &&
            await store.OfferFromPhoneAsync(id, "different.bin", bytes.Length, default, fingerprint) is null &&
            await store.OfferFromPhoneAsync(id, "../sample.bin", bytes.Length, default, new string('0', 64)) is null,
            "duplicate intent preserves metadata and fingerprint");
        Check(store.SetAutoAcceptFromPhone(null), "disable autoaccept");
        var cancelled = await store.OfferFromPhoneAsync(Guid.NewGuid(), "cancelled.bin", 4, default);
        Check(cancelled is not null && store.Cancel(cancelled.Id) && store.Find(cancelled.Id)?.State == "Cancelled" &&
            !await store.AcceptFromPhoneAsync(cancelled.Id, destination), "cancelled file never commits");
        var wrong = await store.OfferFromPhoneAsync(Guid.NewGuid(), "wrong.bin", bytes.Length, default, new string('0', 64));
        Check(wrong is not null && await store.AcceptFromPhoneAsync(wrong.Id, destination) &&
            !await store.UploadAsync(wrong.Id, 0, bytes.Length, new MemoryStream(bytes), default) &&
            store.Find(wrong.Id)?.State == "Failed" && !File.Exists(Path.Combine(destination, "wrong.bin")),
            "fingerprint mismatch cannot commit a final file");
        var vanished = Path.Combine(fixture, "vanished");
        Directory.CreateDirectory(vanished);
        var broken = await store.OfferFromPhoneAsync(Guid.NewGuid(), "never-saved.bin", bytes.Length, default);
        Check(broken is not null && await store.AcceptFromPhoneAsync(broken.Id, vanished), "can select a valid present destination");
        Directory.Delete(vanished);
        Check(!await store.UploadAsync(broken!.Id, 0, bytes.Length, new MemoryStream(bytes), default) &&
            store.Find(broken.Id)?.State == "Failed" && !Directory.Exists(vanished) && File.Exists(existingName),
            "missing destination fails without writing or replacing a saved file");
        var large = await store.OfferFromPhoneAsync(Guid.NewGuid(), "large.bin", FileTransferStore.MaxFileSize, default);
        Check(large is { State: "Offered" } &&
            await store.OfferFromPhoneAsync(Guid.NewGuid(), "too-large.bin", FileTransferStore.MaxFileSize + 1, default) is null &&
            await store.OfferFromPhoneAsync(Guid.NewGuid(), "over-budget.bin", FileTransferStore.MaxFileSize, default) is null, "file and session capacity bounded");
    }
    Check(!Directory.EnumerateDirectories(fixture, "Transferio-session-*").Any() &&
        File.Exists(Path.Combine(destination, "zero.bin")), "session-spool cleanup preserves completed files");

    var (root, leaf) = NewIdentity();
    using var pinned = root;
    using var cert = leaf;
    await using var app = await PairingServer.StartTestAsync(cert, _ => Task.FromResult(true), TimeProvider.System);
    using var phone = Client(pinned);
    using var unrelated = Client(pinned);
    var invite = app.InviteUri;
    var address = new Uri(invite.GetLeftPart(UriPartial.Authority));
    var claimed = await Post(phone, address, "/api/claim", JsonContent.Create(new { token = invite.Fragment["#invite=".Length..] }));
    Check(claimed.StatusCode == HttpStatusCode.NoContent, "fixture pairs over trusted transport");
    using (var denied = await phone.GetAsync(new Uri(address, "/api/files")))
        Check(denied.StatusCode == HttpStatusCode.Unauthorized, "claimed browser still cannot access files before both consents");
    var code = app.GetSnapshot().Code!;
    using (var consent = await Post(phone, address, "/api/confirm", JsonContent.Create(new { code })))
        Check(consent.StatusCode == HttpStatusCode.NoContent && app.ConfirmDesktop(code), "both endpoints consent");
    var downloadSource = Path.Combine(fixture, "offline-🌊.bin");
    await File.WriteAllBytesAsync(downloadSource, bytes);
    var outbound = await app.Transfers.OfferFromDesktopAsync(downloadSource) ?? throw new InvalidOperationException("Offer creation failed.");
    var download = new Uri(address, $"/api/files/{outbound.Id:D}/download");
    using (var denied = await phone.GetAsync(download))
        Check(denied.StatusCode == HttpStatusCode.NotFound, "unaccepted browser cannot download bytes");
    using (var denied = await unrelated.GetAsync(download))
        Check(denied.StatusCode == HttpStatusCode.Unauthorized, "different peer cannot download");
    using (var accepted = await Post(phone, address, $"/api/files/{outbound.Id:D}/accept", JsonContent.Create(new { })))
        Check(accepted.StatusCode == HttpStatusCode.NoContent, "phone accepts outbound file");
    using (var earlyReceipt = await Post(phone, address, $"/api/files/{outbound.Id:D}/received", JsonContent.Create(new { })))
        Check(earlyReceipt.StatusCode == HttpStatusCode.Conflict, "receipt before a download is rejected");
    using (var request = new HttpRequestMessage(HttpMethod.Get, download))
    {
        request.Headers.Range = new RangeHeaderValue(3, null);
        using var partial = await phone.SendAsync(request);
        Check(partial.StatusCode == HttpStatusCode.PartialContent && partial.Content.Headers.ContentRange?.From == 3 &&
            (await partial.Content.ReadAsByteArrayAsync()).SequenceEqual(bytes[3..]), "attachment resumes at browser-specified confirmed offset");
    }
    using (var full = await phone.GetAsync(download))
        Check(full.IsSuccessStatusCode && full.Content.Headers.ContentDisposition?.DispositionType == "attachment" &&
            (await full.Content.ReadAsByteArrayAsync()).SequenceEqual(bytes), "TLS download streams unchanged as an attachment");
    Check(app.Transfers.GetSnapshot().Single(x => x.Id == outbound.Id).State == "Accepted", "native browser handoff has no false receipt");
    using (var receipt = await Post(phone, address, $"/api/files/{outbound.Id:D}/received", JsonContent.Create(new { })))
        Check(receipt.StatusCode == HttpStatusCode.NoContent && app.Transfers.GetSnapshot().Single(x => x.Id == outbound.Id).State == "Complete",
            "explicit save receipt completes desktop offer");
    var inbound = Guid.NewGuid();
    using (var offered = await Post(phone, address, "/api/files", JsonContent.Create(new { id = inbound, name = "incoming.bin", size = bytes.Length })))
        Check(offered.IsSuccessStatusCode && await app.Transfers.AcceptFromPhoneAsync(inbound, destination), "TLS file offer and PC acceptance");
    using (var csrf = await Chunk(phone, address, inbound, 0, bytes, authorizedOrigin: false))
        Check(csrf.StatusCode == HttpStatusCode.Forbidden, "cross-origin binary write rejected");
    using (var first = await Chunk(phone, address, inbound, 0, bytes[..3]))
        Check(first.IsSuccessStatusCode && (await first.Content.ReadFromJsonAsync<FileTransferSnapshot>())?.Offset == 3, "TLS upload reports committed prefix");
    using (var stale = await Chunk(phone, address, inbound, 0, bytes[..3]))
        Check(stale.StatusCode == HttpStatusCode.Conflict && (await stale.Content.ReadFromJsonAsync<FileTransferSnapshot>())?.Offset == 3, "TLS retry resolves against authoritative offset");
    using (var last = await Chunk(phone, address, inbound, 3, bytes[3..]))
        Check(last.IsSuccessStatusCode && !(await last.Content.ReadAsStringAsync()).Contains("savedPath", StringComparison.OrdinalIgnoreCase) &&
            File.ReadAllBytes(Path.Combine(destination, "incoming.bin")).SequenceEqual(bytes), "TLS upload completes byte-exactly without disclosing save path");
    using (var disconnected = await Post(phone, address, "/api/disconnect", JsonContent.Create(new { })))
        Check(disconnected.StatusCode == HttpStatusCode.NoContent, "browser explicitly disconnects immediately after completed save");
    await app.DisposeAsync();
    var completed = app.Transfers.DrainCompletedDesktopReceipts();
    Check(completed.Count == 2 && completed.Any(x => x.Id == inbound && x.SavedPath == Path.Combine(destination, "incoming.bin")) &&
        completed.Any(x => x.Id == outbound.Id && x.SavedPath is null) &&
        app.Transfers.DrainCompletedDesktopReceipts().Count == 0 && File.Exists(Path.Combine(destination, "incoming.bin")),
        "native completed receipts drain once even after disconnect, preserving saved file");
}
finally { Directory.Delete(fixture, recursive: true); }
