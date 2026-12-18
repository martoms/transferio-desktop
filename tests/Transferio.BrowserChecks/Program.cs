using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Playwright;
using Transferio.Pairing;

if (!OperatingSystem.IsWindows() ||
    Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
    Environment.GetEnvironmentVariable("TRANSFERIO_BROWSER_CI") != "1")
{
    Console.Error.WriteLine("Blocked: browser checks may run only in the opted-in GitHub-hosted Windows job.");
    return 2;
}

string stage = "provision synthetic TLS fixture";
try
{
    using var identity = new BrowserTestIdentity();
    await using var server = await PairingServer.StartTestAsync(identity.Leaf, _ => Task.FromResult(true), TimeProvider.System);
    var address = new Uri(server.InviteUri.GetLeftPart(UriPartial.Authority));
    var launch = new BrowserTypeLaunchOptions { Channel = "msedge", Headless = true, Timeout = 20_000 };
    using var playwright = await Playwright.CreateAsync();

    stage = "fresh Edge refuses the untrusted root";
    await using (var clean = await playwright.Chromium.LaunchAsync(launch))
    await using (var context = await clean.NewContextAsync())
    {
        var page = await context.NewPageAsync();
        bool rejected = false;
        try { await page.GotoAsync(address.AbsoluteUri, new() { Timeout = 12_000 }); }
        catch (PlaywrightException ex) when (ex.Message.Contains("ERR_CERT_AUTHORITY_INVALID", StringComparison.Ordinal))
        { rejected = true; }
        Require(rejected);
    }
    Pass(stage);

    using var rootStore = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
    bool temporaryTrustOwned = false;
    try
    {
        stage = "enroll only the unique temporary CI root";
        rootStore.Open(OpenFlags.ReadWrite);
        Require(!ContainsExactRoot(rootStore, identity.Root));
        temporaryTrustOwned = true;
        rootStore.Add(identity.Root);
        Require(ContainsExactRoot(rootStore, identity.Root));
        Pass(stage);

        stage = "fresh trusted Edge follows bundle invitation and clears fragment";
        await using var browser = await playwright.Chromium.LaunchAsync(launch);
        await using var phone = await browser.NewContextAsync(new()
        {
            ViewportSize = new() { Width = 393, Height = 852 },
            IsMobile = true,
            HasTouch = true,
            ServiceWorkers = ServiceWorkerPolicy.Block
        });
        int externalPageRequests = 0;
        string origin = address.GetLeftPart(UriPartial.Authority);
        await phone.RouteAsync("**/*", async route =>
        {
            if (Uri.TryCreate(route.Request.Url, UriKind.Absolute, out var requested)
                && requested.GetLeftPart(UriPartial.Authority) == origin)
                await route.ContinueAsync();
            else { Interlocked.Increment(ref externalPageRequests); await route.AbortAsync(); }
        });
        var page = await phone.NewPageAsync();
        page.SetDefaultTimeout(12_000);
        var response = await page.GotoAsync(server.InviteUri.AbsoluteUri,
            new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 12_000 });
        Require(response?.Ok == true && await page.EvaluateAsync<bool>("window.isSecureContext"));
        await page.Locator("#verify").WaitForAsync(new() { State = WaitForSelectorState.Visible });
        Require(await page.EvaluateAsync<string>("location.hash") == "");
        var cookie = (await phone.CookiesAsync()).SingleOrDefault(c => c.Name == "__Host-transferio-session");
        Require(cookie is { Secure: true, HttpOnly: true, SameSite: SameSiteAttribute.Strict, Path: "/" });
        Pass(stage);

        stage = "phone and PC compare the same code and independently consent";
        string code = (await page.Locator("#code").TextContentAsync()) ?? "";
        var desktop = server.GetSnapshot();
        Require(desktop.Phase == "Verify" && code.Length == 8 && code == desktop.Code);
        Require(!server.SendFromDesktop("Not allowed before consent"));
        var confirmation = await page.RunAndWaitForResponseAsync(
            () => page.GetByRole(AriaRole.Button, new() { Name = "The codes match" }).ClickAsync(),
            r => r.Url == origin + "/api/confirm" && r.Request.Method == "POST");
        Require(confirmation.Status == 204 && server.GetSnapshot().Phase == "Verify");
        Require(server.ConfirmDesktop(code) && server.GetSnapshot().Phase == "Ready");
        await page.Locator("#chat").WaitForAsync(new() { State = WaitForSelectorState.Visible });
        Pass(stage);

        stage = "real controls exchange exact synthetic Unicode in both directions";
        const string fromPhone = "Kumusta 👋\nこんにちは";
        const string fromDesktop = "Hello from Windows • Cebu 🌊";
        await page.GetByLabel("Sample message (up to 240 characters)").FillAsync(fromPhone);
        var sent = await page.RunAndWaitForResponseAsync(
            () => page.GetByRole(AriaRole.Button, new() { Name = "Send to PC", Exact = true }).ClickAsync(),
            r => r.Url == origin + "/api/send" && r.Request.Method == "POST");
        Require(sent.Status == 204 && server.GetSnapshot().Messages.SequenceEqual(
            new[] { new DemoMessage("Phone", fromPhone) }));
        Require(server.SendFromDesktop(fromDesktop));
        await page.Locator("#messages li").Nth(1).WaitForAsync(new() { State = WaitForSelectorState.Visible });
        Require((await page.Locator("#messages li").AllTextContentsAsync()).SequenceEqual(
            new[] { "Phone: " + fromPhone, "PC: " + fromDesktop }));
        Require(Volatile.Read(ref externalPageRequests) == 0);
        Pass(stage);
    }
    finally
    {
        if (temporaryTrustOwned)
        {
            var originalThumbprint = identity.Root.Thumbprint;
            using var matches = new CertificateMatches(rootStore, identity.Root);
            foreach (var match in matches.Values)
            {
                if (!StringComparer.OrdinalIgnoreCase.Equals(match.Thumbprint, originalThumbprint))
                    throw new InvalidOperationException("CI root mismatch.");
                rootStore.Remove(match);
            }
            if (ContainsExactRoot(rootStore, identity.Root)) throw new InvalidOperationException("CI root cleanup failed.");
            Pass("temporary CI trust removed by exact thumbprint");
        }
    }
    return 0;
}
catch (Exception ex)
{
    // Playwright exceptions can contain the full navigation URL, including a live invite.
    // Never print raw diagnostics, browser traces, certificates or page contents.
    Console.Error.WriteLine("FAIL: " + stage + " (" + ex.GetType().Name + ")");
    return 1;
}

static bool ContainsExactRoot(X509Store store, X509Certificate2 root)
{
    using var matches = new CertificateMatches(store, root);
    return matches.Values.Count != 0;
}

static void Require(bool success)
{
    if (!success) throw new InvalidOperationException("Browser check did not match its acceptance condition.");
}

static void Pass(string name) => Console.WriteLine("PASS: " + name);

sealed class CertificateMatches : IDisposable
{
    private readonly X509Certificate2Collection certificates;
    public List<X509Certificate2> Values { get; }

    public CertificateMatches(X509Store store, X509Certificate2 root)
    {
        certificates = store.Certificates;
        Values = certificates.OfType<X509Certificate2>().Where(c =>
            StringComparer.OrdinalIgnoreCase.Equals(c.Thumbprint, root.Thumbprint) &&
            c.RawData.AsSpan().SequenceEqual(root.RawData)).ToList();
    }

    public void Dispose()
    {
        foreach (var cert in certificates) cert.Dispose();
    }
}

sealed class BrowserTestIdentity : IDisposable
{
    public X509Certificate2 Root { get; }
    public X509Certificate2 Leaf { get; }

    public BrowserTestIdentity()
    {
        using var rootKey = RSA.Create(2048);
        using var leafKey = RSA.Create(2048);
        var now = DateTimeOffset.UtcNow;
        var root = new CertificateRequest("CN=Transferio hosted CI " + Guid.NewGuid().ToString("N"),
            rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        root.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        root.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        root.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(root.PublicKey, false));

        using var signer = root.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(2));
        var leafRequest = new CertificateRequest("CN=Transferio CI loopback", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        leafRequest.CertificateExtensions.Add(san.Build());
        leafRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        leafRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        leafRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        using var issued = leafRequest.Create(signer, now.AddMinutes(-4), now.AddHours(1), RandomNumberGenerator.GetBytes(16));
        using var temporaryLeaf = issued.CopyWithPrivateKey(leafKey);
        var pwd = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var pfx = temporaryLeaf.Export(X509ContentType.Pkcs12, pwd);
        try { Leaf = X509CertificateLoader.LoadPkcs12(pfx, pwd, X509KeyStorageFlags.UserKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }

        try { Root = X509CertificateLoader.LoadCertificate(signer.RawData); }
        catch { Leaf.Dispose(); throw; }
    }

    public void Dispose()
    {
        Leaf.Dispose();
        Root.Dispose();
    }
}