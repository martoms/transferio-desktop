using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Transferio.Pairing;

static void Check(bool passes, string test)
{
    if (!passes) throw new InvalidOperationException(test);
    Console.WriteLine("PASS: " + test);
}

static HttpClient NewClient(X509Certificate2? root = null)
{
    var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
    if (root is not null)
        handler.ServerCertificateCustomValidationCallback = (_, server, _, errors) =>
        {
            if (server is null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
                return false;
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(root);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.DisableCertificateDownloads = true;
            chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
            return chain.Build(server);
        };
    return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
}

static async Task<HttpResponseMessage> Post(HttpClient client, Uri address, string path, object payload, string? origin = null)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(address, path));
    request.Content = JsonContent.Create(payload);
    request.Headers.Add("Origin", origin ?? address.GetLeftPart(UriPartial.Authority));
    request.Headers.Add("X-Transferio", "1");
    return await client.SendAsync(request);
}

static async Task ExpectStatus(HttpClient client, Uri address, string path, object payload, HttpStatusCode status, string test,
    string? origin = null)
{
    using var reply = await Post(client, address, path, payload, origin);
    Check(reply.StatusCode == status, test + " (HTTP " + (int)reply.StatusCode + ")");
}

static (X509Certificate2 Root, X509Certificate2 Server) Identity(IPAddress listenAddress)
{
    using var rootKey = RSA.Create(2048);
    using var leafKey = RSA.Create(2048);
    var rootRequest = new CertificateRequest("CN=Transferio CI root", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
    rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
    using var signer = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddDays(1));
    var root = X509CertificateLoader.LoadCertificate(signer.Export(X509ContentType.Cert));
    var request = new CertificateRequest("CN=Transferio CI leaf", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    var san = new SubjectAlternativeNameBuilder();
    san.AddIpAddress(listenAddress);
    request.CertificateExtensions.Add(san.Build());
    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
    request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
    request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
    using var issued = request.Create(signer, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1), RandomNumberGenerator.GetBytes(16));
    using var leaf = issued.CopyWithPrivateKey(leafKey);
    if (!OperatingSystem.IsWindows()) return (root, issued.CopyWithPrivateKey(leafKey));
    // Schannel requires a key it can reopen; never add the test certificate to any trust store.
    var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    var temporaryPfx = leaf.Export(X509ContentType.Pkcs12, password);
    try { return (root, X509CertificateLoader.LoadPkcs12(temporaryPfx, password, X509KeyStorageFlags.UserKeySet)); }
    finally { CryptographicOperations.ZeroMemory(temporaryPfx); }
}

var (root, certificate) = Identity(IPAddress.Loopback);
using var trustedRoot = root;
using var serverCert = certificate;
var wrongIdentity = Identity(IPAddress.Parse("127.0.0.2"));
using var wrongRoot = wrongIdentity.Root;
using var wrongLeaf = wrongIdentity.Server;
var clock = new TestClock();
try
{
    await using var invalid = await PairingServer.StartTestAsync(wrongLeaf, _ => Task.FromResult(true), clock);
    throw new InvalidOperationException("TLS permitted a certificate for the wrong IP.");
}
catch (ArgumentException) { Console.WriteLine("PASS: server requires an exact IP SAN"); }

int privateNetwork = 1;
await using (var app = await PairingServer.StartTestAsync(serverCert, _ => Task.FromResult(Volatile.Read(ref privateNetwork) == 1), clock))
{
    var invite = app.InviteUri;
    var token = invite.Fragment["#invite=".Length..];
    var localPage = new Uri(invite.GetLeftPart(UriPartial.Authority));
    using var defaultClient = NewClient();
    try
    {
        using var rejected = await defaultClient.GetAsync(localPage);
        throw new InvalidOperationException("An untrusted TLS certificate was accepted.");
    }
    catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.SecureConnectionError)
    { Console.WriteLine("PASS: default OS TLS rejects untrusted identity"); }
    using var phone = NewClient(trustedRoot);
    using var other = NewClient(trustedRoot);
    using var page = await phone.GetAsync(localPage);
    var html = await page.Content.ReadAsStringAsync();
    using var script = await phone.GetAsync(new Uri(localPage, "app.js"));
    var js = await script.Content.ReadAsStringAsync();
    Check(page.IsSuccessStatusCode && script.IsSuccessStatusCode && html.Contains("app.js") &&
        js.Contains("history.replaceState") && page.Headers.CacheControl?.NoStore == true &&
        !html.Contains("http://") && !html.Contains("https://"), "local bundled app with fragment removal and no external assets");

    using var wrongHost = new HttpRequestMessage(HttpMethod.Get, localPage);
    wrongHost.Headers.Host = "other.invalid:" + localPage.Port;
    // A custom Host can also change TLS server-name validation; either rejection is correct.
    try
    {
        using var rejected = await phone.SendAsync(wrongHost);
        Check(rejected.StatusCode == HttpStatusCode.Forbidden, "reject unexpected host");
    }
    catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.SecureConnectionError)
    { Console.WriteLine("PASS: TLS rejects unexpected host"); }

    await ExpectStatus(phone, localPage, "api/claim", new { token }, HttpStatusCode.Forbidden, "reject cross-origin mutation", "https://another.invalid");
    await ExpectStatus(other, localPage, "api/claim", new { token = new string('0', 64) }, HttpStatusCode.Forbidden, "reject incorrect invite");
    using var claimed = await Post(phone, localPage, "api/claim", new { token });
    var flags = claimed.Headers.GetValues("Set-Cookie").Single();
    Check(claimed.StatusCode == HttpStatusCode.NoContent && flags.StartsWith("__Host-transferio-session=") &&
        flags.Contains("secure", StringComparison.OrdinalIgnoreCase) && flags.Contains("httponly", StringComparison.OrdinalIgnoreCase) &&
        flags.Contains("samesite=strict", StringComparison.OrdinalIgnoreCase) && flags.Contains("path=/", StringComparison.OrdinalIgnoreCase),
        "accepted invite gives a restricted session cookie");
    await ExpectStatus(other, localPage, "api/claim", new { token }, HttpStatusCode.Forbidden, "reject invite replay from third device");
    using var unknown = await other.GetAsync(new Uri(localPage, "api/state"));
    Check(unknown.StatusCode == HttpStatusCode.Unauthorized, "third device cannot see pairing state");

    var first = app.GetSnapshot();
    var phoneState = await phone.GetFromJsonAsync<PairingSnapshot>(new Uri(localPage, "api/state"));
    Check(first.Phase == "Verify" && first.Code?.Length == 8 && first.Code == phoneState?.Code, "same verification code on both peers");
    Check(!app.ConfirmDesktop("not-the-code"), "PC rejects wrong verification code");
    await ExpectStatus(phone, localPage, "api/confirm", new { code = "not-the-code" }, HttpStatusCode.Conflict, "phone rejects wrong verification code");
    var message = new { id = Guid.NewGuid(), text = "Test from phone" };
    Check(!app.SendFromDesktop("Early content"), "PC cannot send before consent");
    await ExpectStatus(phone, localPage, "api/send", message, HttpStatusCode.Conflict, "phone cannot send before consent");
    await ExpectStatus(phone, localPage, "api/confirm", new { code = first.Code }, HttpStatusCode.NoContent, "phone consent");
    Check(app.GetSnapshot().Phase == "Verify" && !app.SendFromDesktop("Early content"), "one confirmation is insufficient");
    Check(app.ConfirmDesktop(first.Code!) && app.GetSnapshot().Phase == "Ready", "mutual consent completes pairing");
    await ExpectStatus(other, localPage, "api/send", message, HttpStatusCode.Unauthorized, "third device cannot write after consent");
    await ExpectStatus(phone, localPage, "api/send", new { id = Guid.NewGuid(), text = new string('x', 8001) }, HttpStatusCode.Conflict, "validation rejects oversized message");
    await ExpectStatus(phone, localPage, "api/send", message, HttpStatusCode.NoContent, "phone sends sample text");
    await ExpectStatus(phone, localPage, "api/send", message, HttpStatusCode.NoContent, "same request can retry safely");
    Check(app.SendFromDesktop("Test from PC"), "PC sends sample text");
    var transcript = await phone.GetFromJsonAsync<PairingSnapshot>(new Uri(localPage, "api/state"));
    Check(transcript is not null && transcript.Messages.Count == 2 &&
        transcript.Messages[0].Text == "Test from phone" && transcript.Messages[0].Id == message.id &&
        transcript.Messages[1].Text == "Test from PC" && transcript.Messages[1].Id != Guid.Empty &&
        transcript.Messages.All(m => !m.Delivered && m.ReceivedAt != default) &&
        app.GetSnapshot().Messages.SequenceEqual(transcript.Messages), "two-way text exactly once; polling is not a receipt");
    var desktopId = transcript!.Messages[1].Id;
    await ExpectStatus(phone, localPage, "api/messages/ack", new { ids = new[] { desktopId, message.id } }, HttpStatusCode.Conflict, "invalid whole batch cannot mark either message delivered");
    await ExpectStatus(other, localPage, "api/messages/ack", new { ids = new[] { desktopId } }, HttpStatusCode.Unauthorized, "third device cannot acknowledge text");
    Check(app.AcknowledgeDesktopMessages(new[] { message.id }) && !app.AcknowledgeDesktopMessages(new[] { desktopId }), "PC alone acknowledges received phone text");
    await ExpectStatus(phone, localPage, "api/messages/ack", new { ids = new[] { desktopId } }, HttpStatusCode.NoContent, "phone confirms receipt of PC text");
    await ExpectStatus(phone, localPage, "api/messages/ack", new { ids = new[] { desktopId } }, HttpStatusCode.NoContent, "receipt may safely retry");
    Check(app.GetSnapshot().Messages.All(m => m.Delivered), "receipts reflect actual peer acknowledgements");
    var longerText = "First line\n" + new string('\u65E5', 5000);
    await ExpectStatus(phone, localPage, "api/send", new { id = Guid.NewGuid(), text = longerText }, HttpStatusCode.NoContent, "bounded longer multiline Unicode");
    Check(app.GetSnapshot().Messages.Last().Text == longerText, "longer multiline Unicode preserved exactly");

    Volatile.Write(ref privateNetwork, 0);
    try
    {
        using var stopped = await phone.GetAsync(new Uri(localPage, "api/state"));
        Check(stopped.StatusCode == HttpStatusCode.ServiceUnavailable, "profile change denies browser");
    }
    catch (HttpRequestException) { Console.WriteLine("PASS: network loss closed listener"); }
    await Task.Delay(TimeSpan.FromSeconds(3));
    Check(app.GetSnapshot().Phase == "Stopped" && app.GetSnapshot().Messages.Count == 0 && !app.SendFromDesktop("Must not send"),
        "profile change clears session and denies sends");
    try
    {
        using var response = await phone.GetAsync(localPage);
        throw new InvalidOperationException("Network listener stayed open after private profile changed.");
    }
    catch (HttpRequestException) { Console.WriteLine("PASS: profile change releases the listening socket"); }
}

var expirationClock = new TestClock();
await using (var expired = await PairingServer.StartTestAsync(serverCert, _ => Task.FromResult(true), expirationClock))
{
    expirationClock.Advance(TimeSpan.FromMinutes(4));
    using var late = NewClient(trustedRoot);
    var token = expired.InviteUri.Fragment["#invite=".Length..];
    var origin = new Uri(expired.InviteUri.GetLeftPart(UriPartial.Authority));
    try
    {
        await ExpectStatus(late, origin, "api/claim", new { token }, HttpStatusCode.Forbidden, "reject expired invite");
    }
    catch (HttpRequestException) { Console.WriteLine("PASS: expired invite closes listener"); }
    Check(expired.GetSnapshot().Phase == "Expired", "expiration is reported to desktop");
}

int profileCheckFails = 0;
await using (var unavailable = await PairingServer.StartTestAsync(serverCert, _ =>
{
    if (Volatile.Read(ref profileCheckFails) == 1) throw new InvalidOperationException("Test: adapter query failed.");
    return Task.FromResult(true);
}, new TestClock()))
{
    var address = new Uri(unavailable.InviteUri.GetLeftPart(UriPartial.Authority));
    Volatile.Write(ref profileCheckFails, 1);
    using var client = NewClient(trustedRoot);
    using var shutdownBudget = new CancellationTokenSource(TimeSpan.FromSeconds(6));
    while (true)
    {
        try
        {
            using var response = await client.GetAsync(address, shutdownBudget.Token);
            Check(response.StatusCode == HttpStatusCode.ServiceUnavailable, "failed profile check denies pairing requests");
            await Task.Delay(200, shutdownBudget.Token);
        }
        catch (HttpRequestException) { break; }
    }
    Check(unavailable.GetSnapshot().Phase == "Stopped", "failed profile check revokes session and releases socket");
}

var leafClock = new TestClock();
leafClock.Advance(new DateTimeOffset(serverCert.NotAfter.ToUniversalTime()) - DateTimeOffset.UtcNow - TimeSpan.FromSeconds(4));
await using (var shortLeaf = await PairingServer.StartTestAsync(serverCert, _ => Task.FromResult(true), leafClock))
{
    using var leafPhone = NewClient(trustedRoot);
    var leafAddress = new Uri(shortLeaf.InviteUri.GetLeftPart(UriPartial.Authority));
    var leafToken = shortLeaf.InviteUri.Fragment["#invite=".Length..];
    await ExpectStatus(leafPhone, leafAddress, "api/claim", new { token = leafToken }, HttpStatusCode.NoContent, "valid leaf accepts invite");
    leafClock.Advance(TimeSpan.FromSeconds(5));
    var snapshot = shortLeaf.GetSnapshot();
    Check(snapshot.Phase == "Expired" && snapshot.Messages.Count == 0 && !shortLeaf.SendFromDesktop("Expired"),
        "certificate expiry revokes the active session");
    try
    {
        using var rejected = await leafPhone.GetAsync(new Uri(leafAddress, "api/state"));
        Check(rejected.StatusCode == HttpStatusCode.ServiceUnavailable, "expired certificate denies existing TLS clients");
    }
    catch (HttpRequestException) { Console.WriteLine("PASS: expired leaf closed the listener"); }
}

await using (var manual = await PairingServer.StartTestAsync(serverCert, _ => Task.FromResult(true), new TestClock()))
{
    var address = manual.InvitationAddress;
    Check(address.Scheme == "https" && address.Fragment.Length == 0 && manual.InviteUri.Fragment.Length > 0,
        "manual invite uses the exact HTTPS address without putting code in URL");
    using var phone = NewClient(trustedRoot);
    using var another = NewClient(trustedRoot);
    await ExpectStatus(phone, address, "api/claim-manual", new { code = "00000000" }, HttpStatusCode.Forbidden, "manual pairing is off by default");
    var enabled = manual.EnableManualInvite();
    Check(enabled is { Enabled: true, AttemptsRemaining: 5, Code.Length: 8 }, "native PC explicitly enables five manual attempts");
    await ExpectStatus(phone, address, "api/claim-manual", new { code = enabled.Code }, HttpStatusCode.Forbidden,
        "cross-origin manual claim cannot use a legitimate code", "https://other.invalid");
    Check(manual.GetManualInvite().AttemptsRemaining == 5, "invalid Origin never reaches the manual attempt counter");
    for (int failures = 1; failures <= 5; failures++)
    {
        var expected = manual.GetManualInvite().Code!;
        var wrong = expected == "00000000" ? "99999999" : "00000000";
        await ExpectStatus(failures % 2 == 0 ? another : phone, address, "api/claim-manual", new { code = wrong },
            HttpStatusCode.Forbidden, "incorrect manual code denied");
        if (failures == 2)
            Check(manual.DisableManualInvite() && manual.EnableManualInvite().AttemptsRemaining == 3, "toggling does not reset manual counter");
    }
    Check(manual.EnableManualInvite() is { Enabled: false, AttemptsRemaining: 0 }, "global manual limit cannot be reset");
    var token = manual.InviteUri.Fragment["#invite=".Length..];
    await ExpectStatus(another, address, "api/claim", new { token }, HttpStatusCode.NoContent, "manual exhaustion leaves QR working");
}

await using (var manual = await PairingServer.StartTestAsync(serverCert, _ => Task.FromResult(true), new TestClock()))
{
    using var phone = NewClient(trustedRoot);
    using var other = NewClient(trustedRoot);
    var address = manual.InvitationAddress;
    var code = manual.EnableManualInvite().Code!;
    await ExpectStatus(phone, address, "api/claim-manual", new { code }, HttpStatusCode.NoContent, "manual code claims over real trusted TLS");
    await ExpectStatus(other, address, "api/claim-manual", new { code }, HttpStatusCode.Forbidden, "manual invitation is single-use");
    var token = manual.InviteUri.Fragment["#invite=".Length..];
    await ExpectStatus(other, address, "api/claim", new { token }, HttpStatusCode.Forbidden, "manual claim consumes the matching QR");
    var compare = manual.GetSnapshot();
    var phoneState = await phone.GetFromJsonAsync<PairingSnapshot>(new Uri(address, "api/state"));
    Check(compare.Phase == "Verify" && compare.Code != code && compare.Code == phoneState?.Code &&
        !manual.SendFromDesktop("Not verified"), "manual claim still requires distinct mutual verification");
    Check(manual.ConfirmDesktop(compare.Code!) && manual.GetSnapshot().Phase == "Verify", "PC alone cannot complete manual pairing");
    await ExpectStatus(phone, address, "api/confirm", new { code = compare.Code }, HttpStatusCode.NoContent, "phone confirms matching code");
    Check(manual.GetSnapshot().Phase == "Ready", "both consents are required for manual pairing");
}

var inviteTime = new TestClock();
var extendible = new PairingSession(inviteTime, inviteTime.GetUtcNow().AddHours(2));
var qrDeadline = extendible.GetInviteExpiresAt();
var manualDeadline = extendible.EnableManualInvite().ExpiresAt;
Check(extendible.ExtendInvite() && !extendible.ExtendInvite() &&
    extendible.GetInviteExpiresAt()?.Subtract(qrDeadline.GetValueOrDefault()) <= TimeSpan.FromMinutes(2) &&
    extendible.GetManualInvite().ExpiresAt == manualDeadline, "extend QR once; never extend the manual code");
inviteTime.AdvanceElapsed(TimeSpan.FromMinutes(3.1));
Check(extendible.DesktopSnapshot().Phase == "Waiting" && !extendible.EnableManualInvite().Enabled,
    "expired manual code cannot revive during QR extension");
inviteTime.AdvanceElapsed(TimeSpan.FromMinutes(2));
Check(extendible.DesktopSnapshot().Phase == "Expired" && !extendible.ExtendInvite(),
    "monotonic capped QR extension does not revive expired invitation");

var activeTime = new TestClock();
var boundedSession = new PairingSession(activeTime, activeTime.GetUtcNow().AddHours(2));
var credential = boundedSession.Claim(boundedSession.InviteToken);
var verification = boundedSession.DesktopSnapshot().Code;
Check(credential is not null && boundedSession.ConfirmDesktop(verification) &&
    boundedSession.ConfirmPhone(credential, verification), "fixture obtains ready session for hard-limit test");
activeTime.Advance(TimeSpan.FromMinutes(-20));
for (int i = 0; i < 4; i++)
{
    activeTime.AdvanceElapsed(TimeSpan.FromMinutes(14));
    Check(boundedSession.KeepActive(credential), "authenticated activity renews idle time within hard lifetime");
}
activeTime.AdvanceElapsed(TimeSpan.FromMinutes(4));
Check(boundedSession.DesktopSnapshot().Phase == "Expired" && !boundedSession.KeepActive(credential),
    "one-hour monotonic hard expiry survives wall-clock rollback and repeated authenticated activity");
static async Task<HttpResponseMessage> RequestDraftKey(HttpClient phone, Uri path)
{
    using var request = new HttpRequestMessage(HttpMethod.Get, path);
    request.Headers.Add("X-Transferio", "1");
    return await phone.SendAsync(request);
}

static async Task<string> ReadDraftKey(HttpClient phone, Uri address)
{
    using var response = await RequestDraftKey(phone, new Uri(address, "/api/draft-key"));
    Check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore == true,
        "verified browser receives key with no-store");
    using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
    var encoded = json.RootElement.GetProperty("key").GetString() ?? "";
    var decoded = Convert.FromBase64String(encoded);
    try { Check(decoded.Length == 32, "draft key is 256-bit standard padded Base64"); }
    finally { CryptographicOperations.ZeroMemory(decoded); }
    return encoded;
}

string firstDraftKey;
using (var phone = NewClient(trustedRoot))
{
    await using (var first = await PairingServer.StartTestAsync(serverCert, _ => Task.FromResult(true), new TestClock()))
    {
        var origin = first.InvitationAddress;
        var keyPath = new Uri(origin, "/api/draft-key");
        using (var pre = await RequestDraftKey(phone, keyPath))
            Check(pre.StatusCode == HttpStatusCode.Unauthorized, "draft key requires a verified cookie");
        string token = first.InviteUri.Fragment["#invite=".Length..];
        await ExpectStatus(phone, origin, "api/claim", new { token }, HttpStatusCode.NoContent, "draft-key fixture claims QR");
        using (var claimedButUnverified = await RequestDraftKey(phone, keyPath))
            Check(claimedButUnverified.StatusCode == HttpStatusCode.Unauthorized, "claim alone cannot get draft key");
        var code = first.GetSnapshot().Code;
        Check(code is not null && first.ConfirmDesktop(code), "PC confirms key fixture");
        using (var oneConsent = await RequestDraftKey(phone, keyPath))
            Check(oneConsent.StatusCode == HttpStatusCode.Unauthorized, "one-sided consent cannot get draft key");
        await ExpectStatus(phone, origin, "api/confirm", new { code }, HttpStatusCode.NoContent, "phone confirms key fixture");
        using (var bare = await phone.GetAsync(keyPath))
            Check(bare.StatusCode == HttpStatusCode.Forbidden && (await bare.Content.ReadAsByteArrayAsync()).Length == 0,
                "direct navigation cannot expose draft key even when paired");
        firstDraftKey = await ReadDraftKey(phone, origin);
        Check(await ReadDraftKey(phone, origin) == firstDraftKey, "draft key remains stable within the verified pairing");
        using (var another = NewClient(trustedRoot))
        using (var denied = await RequestDraftKey(another, keyPath))
            Check(denied.StatusCode == HttpStatusCode.Unauthorized, "third device cannot get draft key");
        var state = await phone.GetStringAsync(new Uri(origin, "/api/state"));
        Check(!state.Contains(firstDraftKey, StringComparison.Ordinal) && !state.Contains("\"key\"", StringComparison.Ordinal),
            "normal pairing snapshot omits the draft key");
        await ExpectStatus(phone, origin, "api/disconnect", new { }, HttpStatusCode.NoContent, "draft-key fixture disconnects");
        try
        {
            using var ended = await RequestDraftKey(phone, keyPath);
            Check(ended.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.ServiceUnavailable, "disconnected cookie cannot retrieve draft key");
        }
        catch (HttpRequestException) { Console.WriteLine("PASS: disconnected listener cannot return draft key"); }
    }

    await using (var next = await PairingServer.StartTestAsync(serverCert, _ => Task.FromResult(true), new TestClock()))
    {
        var origin = next.InvitationAddress;
        using (var stale = await RequestDraftKey(phone, new Uri(origin, "/api/draft-key")))
            Check(stale.StatusCode == HttpStatusCode.Unauthorized, "a fresh pairing at the same IP denies the previous cookie");
        string token = next.InviteUri.Fragment["#invite=".Length..];
        await ExpectStatus(phone, origin, "api/claim", new { token }, HttpStatusCode.NoContent, "fresh draft fixture claims QR");
        var code = next.GetSnapshot().Code;
        Check(code is not null && next.ConfirmDesktop(code), "PC confirms fresh draft fixture");
        await ExpectStatus(phone, origin, "api/confirm", new { code }, HttpStatusCode.NoContent, "phone confirms fresh draft fixture");
        Check(await ReadDraftKey(phone, origin) != firstDraftKey, "recreated verified session rotates draft key at the same IP");
    }
}
sealed class TestClock : TimeProvider
{
    private long offset, elapsed;
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref offset));
    public override long GetTimestamp() => base.GetTimestamp() + Interlocked.Read(ref elapsed);
    public void Advance(TimeSpan time) => Interlocked.Add(ref offset, time.Ticks);
    public void AdvanceElapsed(TimeSpan time) => Interlocked.Add(ref elapsed, (long)(time.TotalSeconds * TimestampFrequency));
}