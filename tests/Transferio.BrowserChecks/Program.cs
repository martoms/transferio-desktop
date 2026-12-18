using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Playwright;
using Microsoft.Win32;
using Transferio.Pairing;

if (!OperatingSystem.IsWindows() ||
    Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
    Environment.GetEnvironmentVariable("TRANSFERIO_BROWSER_CI") != "1")
{
    Console.Error.WriteLine("Blocked: browser checks may run only in the opted-in GitHub-hosted Windows job.");
    return 2;
}

string stage = Begin("provision synthetic TLS fixture");
try
{
    using var identity = new BrowserTestIdentity();
    await using var server = await PairingServer.StartTestAsync(identity.Leaf, _ => Task.FromResult(true), TimeProvider.System);
    var address = new Uri(server.InviteUri.GetLeftPart(UriPartial.Authority));
    var launch = new BrowserTypeLaunchOptions { Channel = "msedge", Headless = true, Timeout = 20_000 };
    using var playwright = await Playwright.CreateAsync().WaitAsync(TimeSpan.FromSeconds(12));

    stage = Begin("fresh Edge refuses the untrusted root");
    await VerifyUntrustedAsync(playwright.Chromium, launch, address);
    Pass(stage);

    // This supported Edge policy preserves normal browser TLS validation. It does not
    // add anything to the Windows CA store or authorize any host besides the fixture.
    const string edgePolicies = @"Software\Policies\Microsoft\Edge";
    const string trustPolicy = "CACertificatesWithConstraints";
    using var machinePolicies = Registry.LocalMachine.OpenSubKey(edgePolicies);
    using var userPolicies = Registry.CurrentUser.CreateSubKey(edgePolicies, writable: true);
    bool temporaryTrustOwned = false;
    var exactPolicy = JsonSerializer.Serialize(new[] { new
    {
        certificate = Convert.ToBase64String(identity.Root.RawData),
        constraints = new { permitted_cidrs = new[] { "127.0.0.1/32" }, permitted_dns_names = new[] { "transferio-ci.invalid" } }
    } });
    try
    {
        stage = Begin("enroll a temporary Edge-only loopback trust anchor");
        Require(!HasValue(machinePolicies, trustPolicy) && !HasValue(userPolicies, trustPolicy));
        userPolicies.SetValue(trustPolicy, exactPolicy, RegistryValueKind.String);
        temporaryTrustOwned = true;
        userPolicies.Flush();
        Require(StringComparer.Ordinal.Equals(userPolicies.GetValue(trustPolicy) as string, exactPolicy));
        Pass(stage);

        stage = Begin("fresh trusted Edge follows bundle invitation and clears fragment");
        await using var browser = await playwright.Chromium.LaunchAsync(launch);
        await using var phone = await browser.NewContextAsync(new()
        {
            ViewportSize = new() { Width = 393, Height = 852 },
            IsMobile = true,
            HasTouch = true,
            ServiceWorkers = ServiceWorkerPolicy.Block
        }).WaitAsync(TimeSpan.FromSeconds(12));
        int externalPageRequests = 0;
        string origin = address.GetLeftPart(UriPartial.Authority);
        await phone.RouteAsync("**/*", async route =>
        {
            if (Uri.TryCreate(route.Request.Url, UriKind.Absolute, out var requested)
                && requested.GetLeftPart(UriPartial.Authority) == origin)
                await route.ContinueAsync();
            else { Interlocked.Increment(ref externalPageRequests); await route.AbortAsync(); }
        });
        var page = await phone.NewPageAsync().WaitAsync(TimeSpan.FromSeconds(12));
        page.SetDefaultTimeout(12_000);
        var response = await page.GotoAsync(server.InviteUri.AbsoluteUri,
            new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 12_000 });
        Require(response?.Ok == true && await page.EvaluateAsync<bool>("window.isSecureContext"));
        await page.Locator("#verify").WaitForAsync(new() { State = WaitForSelectorState.Visible });
        Require(await page.EvaluateAsync<string>("location.hash") == "");
        var cookie = (await phone.CookiesAsync()).SingleOrDefault(c => c.Name == "__Host-transferio-session");
        Require(cookie is { Secure: true, HttpOnly: true, SameSite: SameSiteAttribute.Strict, Path: "/" });
        Pass(stage);

        stage = Begin("phone and PC compare the same code and independently consent");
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

        stage = Begin("real controls exchange exact synthetic Unicode in both directions");
        const string fromPhone = "Kumusta 👋\nこんにちは";
        const string fromDesktop = "Hello from Windows • Cebu 🌊";
        await page.Locator("#textTab").ClickAsync();
        await page.GetByLabel("Message to PC").FillAsync(fromPhone);
        var sent = await page.RunAndWaitForResponseAsync(
            () => page.GetByRole(AriaRole.Button, new() { Name = "Send to PC", Exact = true }).ClickAsync(),
            r => r.Url == origin + "/api/send" && r.Request.Method == "POST");
        Require(sent.Status == 204 && server.GetSnapshot().Messages.Any(m => m.Sender == "Phone" && m.Text == fromPhone));
        Require(server.SendFromDesktop(fromDesktop));
        await page.Locator("#messages li").Nth(1).WaitForAsync(new() { State = WaitForSelectorState.Visible });
        Require((await page.Locator("#messages li .message").AllTextContentsAsync()).SequenceEqual(
            new[] { "Phone: " + fromPhone, "PC: " + fromDesktop }));
        Require(Volatile.Read(ref externalPageRequests) == 0);
        Pass(stage);

        stage = Begin("fresh authenticated page loads the draft key only when needed");
        // The earlier text send already imported a key into that page's memory. Reload to observe a
        // fresh, genuine application fetch rather than waiting for a second fetch from the same page.
        await page.ReloadAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        await page.Locator("#chat").WaitForAsync(new() { State = WaitForSelectorState.Visible });
        await page.Locator("#textTab").ClickAsync();
        const string sampleDraft = "Unsent synthetic draft 123.";
        const string draftSlot = "transferio.draft.v1";
        int messagesBeforeDraft = server.GetSnapshot().Messages.Count;
        var draft = page.GetByLabel("Message to PC");
        var draftKeyResponse = await page.RunAndWaitForResponseAsync(
            () => draft.FillAsync(sampleDraft), r => r.Url == origin + "/api/draft-key" && r.Request.Method == "GET");
        Require(draftKeyResponse.Status == 200);
        Pass(stage);

        stage = Begin("browser draft storage contains ciphertext but neither the draft nor its key");
        using (var draftKeyBody = JsonDocument.Parse(await draftKeyResponse.BodyAsync()))
        {
            string fixtureDraftKey = draftKeyBody.RootElement.GetProperty("key").GetString() ?? "";
            Require(Convert.FromBase64String(fixtureDraftKey).Length == 32);
            await page.WaitForFunctionAsync("slot => sessionStorage.getItem(slot) !== null", draftSlot);
            Require(await page.EvaluateAsync<bool>(
                "([slot,draft,key]) => { const values = JSON.stringify([Object.entries(localStorage), Object.entries(sessionStorage)]); " +
                "return Object.keys(sessionStorage).length===1 && Object.keys(sessionStorage)[0]===slot " +
                "&& Object.keys(localStorage).every(k => k==='transferio.theme') && !values.includes(draft) && !values.includes(key); }",
                new[] { draftSlot, sampleDraft, fixtureDraftKey }));
        }
        string encryptedFixtureDraft = await page.EvaluateAsync<string>("slot => sessionStorage.getItem(slot)", draftSlot);
        await page.Locator("#filesTab").ClickAsync();
        await page.Locator("#textTab").ClickAsync();
        Require(await draft.InputValueAsync() == sampleDraft);
        Pass(stage);

        stage = Begin("same authenticated tab restores the unsent draft after reload without sending");
        await page.ReloadAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        await page.Locator("#chat").WaitForAsync(new() { State = WaitForSelectorState.Visible });
        await page.Locator("#textTab").ClickAsync();
        await page.WaitForFunctionAsync("text => document.querySelector('#draft').value===text", sampleDraft);
        Require(server.GetSnapshot().Messages.Count == messagesBeforeDraft);
        Pass(stage);

        stage = Begin("clearing the draft removes the stored ciphertext");
        await draft.FillAsync(string.Empty);
        Require(await page.EvaluateAsync<bool>("slot => sessionStorage.getItem(slot) === null", draftSlot));
        await page.Locator("#theme").SelectOptionAsync("dark");
        Require(await page.Locator("html").GetAttributeAsync("data-theme") == "dark");
        Pass(stage);

        stage = Begin("manual browser invitation accepts only the current opted-in code on trusted HTTPS");
        await using (var manualServer = await PairingServer.StartTestAsync(identity.Leaf, _ => Task.FromResult(true), TimeProvider.System))
        await using (var manualPhone = await browser.NewContextAsync(new() { ServiceWorkers = ServiceWorkerPolicy.Block }))
        {
            var manualInvite = manualServer.EnableManualInvite();
            var invitation = manualInvite.Code ?? throw new InvalidOperationException("Manual fixture did not issue an invitation.");
            Require(manualInvite.Enabled && invitation.Length == 8);
            var manualAddress = manualServer.InvitationAddress;
            var manualOrigin = manualAddress.GetLeftPart(UriPartial.Authority);
            int manualExternal = 0;
            await manualPhone.RouteAsync("**/*", async route =>
            {
                if (Uri.TryCreate(route.Request.Url, UriKind.Absolute, out var target)
                    && target.GetLeftPart(UriPartial.Authority) == manualOrigin)
                    await route.ContinueAsync();
                else { Interlocked.Increment(ref manualExternal); await route.AbortAsync(); }
            });
            var entryPage = await manualPhone.NewPageAsync();
            entryPage.SetDefaultTimeout(12_000);
            var opened = await entryPage.GotoAsync(manualAddress.AbsoluteUri, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 12_000 });
            Require(opened?.Ok == true && await entryPage.EvaluateAsync<bool>("isSecureContext && !location.hash && !location.search"));
            await entryPage.Locator("#manual").WaitForAsync(new() { State = WaitForSelectorState.Visible });
            Require(!await entryPage.Locator("#verify").IsVisibleAsync() && !await entryPage.Locator("#chat").IsVisibleAsync());

            var digits = entryPage.GetByLabel("Eight-digit invitation code");
            var enterCode = entryPage.GetByRole(AriaRole.Button, new() { Name = "Use invitation code", Exact = true });
            string wrong = (invitation[0] == '0' ? "1" : "0") + invitation[1..];
            await digits.FillAsync(wrong);
            var denied = await entryPage.RunAndWaitForResponseAsync(
                () => enterCode.ClickAsync(), r => r.Request.Method == "POST" && r.Url == manualOrigin + "/api/claim-manual");
            Require(denied.Status == 403 && manualServer.GetSnapshot().Phase == "Waiting" &&
                !(await manualPhone.CookiesAsync()).Any(c => c.Name == "__Host-transferio-session"));
            await entryPage.GetByText("Code not accepted. Check the Windows app or ask for a new invitation.", new() { Exact = true }).WaitForAsync();
            Require(await digits.InputValueAsync() == "");
            Pass(stage);

            stage = Begin("manual claim clears entry and requires a separate mutual comparison before sharing");
            await digits.FillAsync(invitation);
            var accepted = await entryPage.RunAndWaitForResponseAsync(
                () => digits.PressAsync("Enter"), r => r.Request.Method == "POST" && r.Url == manualOrigin + "/api/claim-manual");
            Require(accepted.Status == 204);
            await entryPage.Locator("#verify").WaitForAsync(new() { State = WaitForSelectorState.Visible });
            Require(!await entryPage.Locator("#manual").IsVisibleAsync() && !await entryPage.Locator("#chat").IsVisibleAsync());
            Require(await digits.InputValueAsync() == "" &&
                await entryPage.EvaluateAsync<bool>("!location.hash && !location.search && localStorage.length===0 && sessionStorage.length===0"));
            var comparison = await entryPage.Locator("#code").TextContentAsync() ?? "";
            Require(comparison.Length == 8 && comparison != invitation && comparison == manualServer.GetSnapshot().Code);
            Require(!manualServer.SendFromDesktop("Not allowed before manual pairing is verified"));
            var approval = await entryPage.RunAndWaitForResponseAsync(
                () => entryPage.GetByRole(AriaRole.Button, new() { Name = "The codes match", Exact = true }).ClickAsync(),
                r => r.Request.Method == "POST" && r.Url == manualOrigin + "/api/confirm");
            Require(approval.Status == 204 && manualServer.GetSnapshot().Phase == "Verify");
            Require(manualServer.ConfirmDesktop(comparison));
            await entryPage.Locator("#chat").WaitForAsync(new() { State = WaitForSelectorState.Visible });
            Require(Volatile.Read(ref manualExternal) == 0);
            Pass(stage);
            stage = Begin("another verified pairing cannot restore ciphertext from the previous PC session");
            // Plant only the old ciphertext, as if the private origin were reassigned on the LAN.
            await entryPage.EvaluateAsync<object>("([slot,record]) => sessionStorage.setItem(slot,record)",
                new[] { draftSlot, encryptedFixtureDraft });
            await entryPage.ReloadAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded });
            await entryPage.Locator("#chat").WaitForAsync(new() { State = WaitForSelectorState.Visible });
            await entryPage.WaitForFunctionAsync("slot => sessionStorage.getItem(slot) === null", draftSlot);
            await entryPage.Locator("#textTab").ClickAsync();
            Require(await entryPage.GetByLabel("Message to PC").InputValueAsync() == "");
            Require(manualServer.GetSnapshot().Messages.Count == 0 && Volatile.Read(ref manualExternal) == 0);
            Pass(stage);
        }

        stage = Begin("actual file input, authenticated chunk resume after refresh, and safe PC save");
        var directory=Path.Combine(Path.GetTempPath(),"Transferio-browser-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            byte[] sample=new byte[1024*1024+79]; for(int i=0;i<sample.Length;i++)sample[i]=(byte)(i%251);
            await page.Locator("#filesTab").ClickAsync();
            // Let Edge send the first block, including its real TLS policy. Drop only the next block
            // and hold the interruption until a fresh page has seen the authenticated saved offset.
            const int firstBlockSize = 1024 * 1024;
            var secondChunk = new System.Text.RegularExpressions.Regex(
                "^" + System.Text.RegularExpressions.Regex.Escape(origin) + @"/api/files/[^/]+/chunk\?offset=1048576$");
            int interruptionSeen = 0;
            await phone.RouteAsync(secondChunk, async route =>
            {
                Interlocked.Exchange(ref interruptionSeen, 1);
                await route.AbortAsync();
            });
            await page.Locator("#files").SetInputFilesAsync(new FilePayload
                { Name = "fixture-upload.bin", MimeType = "application/octet-stream", Buffer = sample });
            await WaitUntil(() => server.Transfers.GetSnapshot().Any(x => x.Name == "fixture-upload.bin" && x.State == "Offered"));
            var inbound = server.Transfers.GetSnapshot().Single(x => x.Name == "fixture-upload.bin");
            Pass(stage);

            stage = Begin("desktop reserves the safe destination and accepts fixture upload");
            Require(await server.Transfers.AcceptFromPhoneAsync(inbound.Id, directory));
            Pass(stage);

            stage = Begin("real Edge commits exactly one MiB before the next block is interrupted");
            await WaitUntil(() => server.Transfers.GetSnapshot().Any(x =>
                x.Id == inbound.Id && x.State == "Accepted" && x.Offset == firstBlockSize));
            await WaitUntil(() => Volatile.Read(ref interruptionSeen) != 0);
            Pass(stage);

            stage = Begin("fresh page sees paused transfer and reselects the same source");
            await page.ReloadAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded });
            await page.Locator("#chat").WaitForAsync(new() { State = WaitForSelectorState.Visible });
            await page.GetByText("If recovery does not resume, choose the same file again. Its contents must match.").WaitForAsync();
            await phone.UnrouteAsync(secondChunk);
            await page.Locator("#files").SetInputFilesAsync(new FilePayload
                { Name = "fixture-upload.bin", MimeType = "application/octet-stream", Buffer = sample });
            Pass(stage);

            stage = Begin("verified source resumes original transfer and saves identical bytes");
            await WaitUntil(() => server.Transfers.GetSnapshot().Any(x => x.Id == inbound.Id && x.State == "Complete"));
            Require(File.ReadAllBytes(Path.Combine(directory, "fixture-upload.bin")).SequenceEqual(sample));
            Pass(stage);

            stage=Begin("manual browser decision survives auto-accept toggle and download contains exact bytes");
            Require(!await page.Locator("#auto").IsCheckedAsync());
            string source=Path.Combine(directory,"pc-source.txt");
            byte[] reply=System.Text.Encoding.UTF8.GetBytes("Only fixture text.");
            await File.WriteAllBytesAsync(source,reply);
            var outgoing=await server.Transfers.OfferFromDesktopAsync(source) ?? throw new InvalidOperationException();
            var transfer=page.Locator("#transfers li").Filter(new(){ HasText="pc-source.txt" });
            await transfer.GetByRole(AriaRole.Button,new(){Name="Accept and download",Exact=true}).WaitForAsync();
            await page.Locator("#auto").CheckAsync();
            await page.GetByText("Only future file offers will be accepted automatically.",new(){Exact=true}).WaitForAsync();
            Require(server.Transfers.GetSnapshot().Single(x=>x.Id==outgoing.Id).State=="Offered");
            var received=await page.RunAndWaitForDownloadAsync(()=>transfer.GetByRole(AriaRole.Button,new(){Name="Accept and download",Exact=true}).ClickAsync());
            string saved=Path.Combine(directory,"received-test.bin");await received.SaveAsAsync(saved);
            Require(File.ReadAllBytes(saved).SequenceEqual(reply));
            await page.Locator("#hf").ClickAsync();
            var entry=page.Locator("#entries li").Filter(new(){HasText="pc-source.txt"});
            await entry.GetByRole(AriaRole.Button,new(){Name="Preview",Exact=true}).ClickAsync();
            await page.GetByText("Only fixture text.",new(){Exact=true}).WaitForAsync();
            await page.Locator("#closePreview").ClickAsync();
            await entry.GetByRole(AriaRole.Button,new(){Name="Remove from history",Exact=true}).ClickAsync();
            Require(File.Exists(saved));
            Require(Volatile.Read(ref externalPageRequests)==0);
            Pass(stage);
        }
        finally{Directory.Delete(directory,recursive:true);}
    }
    finally
    {
        if (temporaryTrustOwned)
        {
            Console.WriteLine("START: remove the exact temporary Edge trust policy");
            var current = userPolicies.GetValue(trustPolicy);
            if (StringComparer.Ordinal.Equals(current as string, exactPolicy))
            {
                userPolicies.DeleteValue(trustPolicy);
                userPolicies.Flush();
            }
            Require(!HasValue(userPolicies, trustPolicy));
            Pass("exact temporary Edge trust policy removed");
        }
    }
    stage = Begin("fresh Edge refuses the root after policy cleanup");
    await VerifyUntrustedAsync(playwright.Chromium, launch, address);
    Pass(stage);
    return 0;
}
catch (Exception ex)
{
    // Playwright exceptions can contain the full navigation URL, including a live invite.
    // Never print raw diagnostics, browser traces, certificates or page contents.
    Console.Error.WriteLine("FAIL: " + stage + " (" + ex.GetType().Name + ")");
    return 1;
}

static bool HasValue(RegistryKey? key, string name) =>
    key?.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase) ?? false;

static async Task VerifyUntrustedAsync(IBrowserType engine, BrowserTypeLaunchOptions launch, Uri address)
{
    await using var browser = await engine.LaunchAsync(launch);
    await using var context = await browser.NewContextAsync().WaitAsync(TimeSpan.FromSeconds(12));
    var page = await context.NewPageAsync().WaitAsync(TimeSpan.FromSeconds(12));
    bool rejected = false;
    try { await page.GotoAsync(address.AbsoluteUri, new() { Timeout = 12_000 }); }
    catch (PlaywrightException ex) when (ex.Message.Contains("ERR_CERT_AUTHORITY_INVALID", StringComparison.Ordinal))
    { rejected = true; }
    Require(rejected);
}

static async Task WaitUntil(Func<bool> predicate)
{
    var until=DateTime.UtcNow.AddSeconds(20);
    while(!predicate()){ if(DateTime.UtcNow>=until)throw new TimeoutException(); await Task.Delay(75); }
}
static void Require(bool success)
{
    if (!success) throw new InvalidOperationException("Browser check did not match its acceptance condition.");
}

static string Begin(string name)
{
    Console.WriteLine("START: " + name);
    return name;
}

static void Pass(string name) => Console.WriteLine("PASS: " + name);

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