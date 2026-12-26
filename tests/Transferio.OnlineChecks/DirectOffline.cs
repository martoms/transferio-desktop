using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;
using Microsoft.Web.WebView2.Core;
using Transferio.Desktop;
using Transferio.History;

internal static partial class Program
{
    private static string LabeledField(string name) =>
        "[...document.querySelectorAll('textarea,input')].find(e=>e.getAttribute('aria-label')===" +
        JsonSerializer.Serialize(name) + " || Array.from(e.labels??[]).some(l=>l.textContent.trim().startsWith(" +
        JsonSerializer.Serialize(name) + ")))";

    private static async Task EnterAsync(CoreWebView2 web,string field,string text)
    {
        await ClickAsync(web,field);
        await web.CallDevToolsProtocolMethodAsync("Input.insertText",JsonSerializer.Serialize(new {text}));
        Require(await Eval<string>(web,"(" + field + ").value") == text);
    }

    private static async Task<string> DecodeQrAsync(string png,string? bounds=null)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("node")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        };
        psi.ArgumentList.Add("tests/Transferio.OnlineChecks/decode-qr.cjs");
        psi.ArgumentList.Add(png);
        if(bounds is not null) psi.ArgumentList.Add(bounds);
        using var decoder = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException("Missing decoder");
        var tokenTask = decoder.StandardOutput.ReadToEndAsync();
        var metricsTask = decoder.StandardError.ReadToEndAsync();
        await decoder.WaitForExitAsync();
        var token = await tokenTask;
        Console.WriteLine(await metricsTask);
        Require(decoder.ExitCode == 0 && token.StartsWith("TIO1",StringComparison.Ordinal));
        return token;
    }

    private static void VerifyBundlePolicy(string temporary)
    {
        Require(App.ChooseWorkspace([],true,new TransferSettings(),true) == App.WorkspaceMode.Online);
        Require(App.ChooseWorkspace(["--offline"],true,new TransferSettings(),true) == App.WorkspaceMode.DirectOffline);
        Require(App.ChooseWorkspace(["--lan"],true,new TransferSettings(),true) == App.WorkspaceMode.BrowserLan);
        Require(App.ChooseWorkspace([],true,new TransferSettings(PreferOffline:true),false) == App.WorkspaceMode.BrowserLan);
        Require(App.ChooseWorkspace([],true,new TransferSettings(PreferOffline:true,PreferBrowserLan:true),true) == App.WorkspaceMode.BrowserLan);
        Require(App.ChooseWorkspace([],false,new TransferSettings(),true) == App.WorkspaceMode.BrowserLan);
        Require(OfflineWebBundle.AllowsResource("https://transferio-offline.invalid/assets/app.js") &&
            !OfflineWebBundle.AllowsResource("https://transferio.martomz.com/api/signal") &&
            !OfflineWebBundle.AllowsResource("http://transferio-offline.invalid/") &&
            !OfflineWebBundle.AllowsResource("file:///C:/private.txt"));
        Pass("offline mode selection preserves online and browser LAN; no public assets or local filesystem URLs");
        var dir = Directory.CreateDirectory(Path.Combine(temporary,"integrity-fixture")).FullName;
        string source = new string('a',40);
        var html = Path.Combine(dir,"index.html");
        File.WriteAllText(html,"<html>bundle integrity fixture only</html>");
        var bytes = File.ReadAllBytes(html);
        var json = JsonSerializer.SerializeToUtf8Bytes(new {source,files=new[] {
            new {path="index.html",sha256=Convert.ToHexString(SHA256.HashData(bytes)),size=bytes.LongLength}
        }});
        File.WriteAllBytes(Path.Combine(dir,"offline-bundle.json"),json);
        var pin = Convert.ToHexString(SHA256.HashData(json));
        Require(OfflineWebBundle.Verify(dir,source,pin).SourceCommit == source);
        void Reject()
        {
            try { OfflineWebBundle.Verify(dir,source,pin); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Altered bundle was accepted");
        }
        File.WriteAllText(html,"tampered");
        Reject();
        File.WriteAllBytes(html,bytes);
        File.WriteAllText(Path.Combine(dir,"extra.js"),"tampered");
        Reject();
        File.Delete(Path.Combine(dir,"extra.js"));
        Require(OfflineWebBundle.Verify(dir,source,pin).DirectoryPath == dir);
        Pass("packaged manifest pins exact asset bytes and rejects modified or extra content");
    }

    private static async Task CheckDirectOfflineAsync()
    {
        string temporary = Directory.CreateTempSubdirectory("transferio-direct-offline-check-").FullName;
        VerifyBundlePolicy(temporary);
        string root = Environment.GetEnvironmentVariable("TRANSFERIO_TEST_BUNDLE_DIR") ??
            throw new InvalidOperationException("Missing verified web bundle");
        string source = Environment.GetEnvironmentVariable("TRANSFERIO_TEST_BUNDLE_SOURCE") ??
            throw new InvalidOperationException("Missing web source pin");
        string manifest = Environment.GetEnvironmentVariable("TRANSFERIO_TEST_BUNDLE_MANIFEST") ??
            throw new InvalidOperationException("Missing manifest pin");
        var checkedBundle = OfflineWebBundle.Verify(root,source,manifest);
        using var playwright = await Playwright.CreateAsync();
        await using var phoneBrowser = await playwright.Chromium.LaunchAsync(new() { Channel="msedge",Headless=true });
        await using var phone = await phoneBrowser.NewContextAsync(new()
        {
            ViewportSize = new() { Width=390,Height=820 },
            IsMobile=true, HasTouch=true,AcceptDownloads=true,ServiceWorkers=ServiceWorkerPolicy.Block
        });
        var guest = await phone.NewPageAsync();
        guest.SetDefaultTimeout(40_000);
        var phoneOrigin = new Uri("http://127.0.0.1:4178/");
        int phoneUnexpected = 0;
        await guest.RouteAsync("**/*",async route =>
        {
            if (OnlineWindow.SameOrigin(phoneOrigin,route.Request.Url) &&
                !new Uri(route.Request.Url).AbsolutePath.StartsWith("/api/",StringComparison.OrdinalIgnoreCase))
                await route.ContinueAsync();
            else { Interlocked.Increment(ref phoneUnexpected); await route.AbortAsync(); }
        });
        var desktop = OnlineWindow.BundledOfflineTest(Path.Combine(temporary,"profile"),()=>checkedBundle);
        try
        {
            stage = "load exact bundled offline dist";
            desktop.Show();
            await desktop.OpenAsync();
            stage = "bundled WebView2 navigation";
            try { await WaitAsync(() => Task.FromResult(desktop.PageReady)); }
            catch { Console.Error.WriteLine("Offline startup: " + desktop.StartupDiagnostic + $"; blocked={desktop.RejectedExternalRequests}"); throw; }
            var web = desktop.ActiveBrowser ?? throw new InvalidOperationException("No WebView");
            Require(desktop.IsBundled && !web.Settings.AreHostObjectsAllowed && !web.Settings.IsWebMessageEnabled);
            Require(await Eval<bool>(web,"isSecureContext && location.origin === 'https://transferio-offline.invalid' && location.hash === '#offline'"));
            stage = "phone static offline page";
            await guest.GotoAsync(new Uri(phoneOrigin,"#offline").AbsoluteUri);
            await guest.GetByRole(AriaRole.Button,new() {Name="Join offline invitation",Exact=true}).WaitForAsync();
            stage = "bundled offline controls render";
            try { await WaitAsync(async () => await Eval<bool>(web,"Boolean(" + Button("Create offline invitation") + ")")); }
            catch { Console.Error.WriteLine("Offline shell: " + desktop.StartupDiagnostic + $"; blocked={desktop.RejectedExternalRequests}"); throw; }
            Pass("packaged secure-context offline web shell and mobile browser initialized without LAN setup or online signaling");

            stage = "desktop creates and renders offer";
            await ClickAsync(web,Button("Create offline invitation"));
            var outgoingCode = LabeledField("Outgoing code");
            await WaitAsync(async () => (await Eval<string>(web,"(" + outgoingCode + ")?.value"))?.StartsWith("TIO1",StringComparison.Ordinal)==true);
            string offerPng = Path.Combine(temporary,"desktop-offer.png");
            const string qr = "svg[aria-label=\"Offline exchange QR\"]";
            await WaitAsync(async () => await Eval<bool>(web,"Boolean(document.querySelector('" + qr.Replace("'","\\'") + "'))"));
            // Scroll the actual QR into view as a user would. Decode its captured screen pixels,
            // not the SVG source or the invitation textarea. Cropping merely focuses the scan;
            // it does not enlarge or reconstruct the QR.
            await web.ExecuteScriptAsync("document.querySelector('" + qr + "').scrollIntoView({block:'center'})");
            await Task.Delay(200);
            var geometry=await Eval<string>(web,"JSON.stringify((()=>{const e=document.querySelector('" + qr +
                "'),r=e.getBoundingClientRect();return {left:r.left,top:r.top,width:r.width,height:r.height,viewportWidth:innerWidth,viewportHeight:innerHeight,modules:e.viewBox.baseVal.width}})())");
            Console.WriteLine("Native QR geometry: " + geometry);
            using (var png = File.Create(offerPng))
                await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,png);
            stage = "decode captured native offer QR";
            var offer = await DecodeQrAsync(offerPng,geometry);
            stage = "native offer matches its displayed code";
            Require(offer == await Eval<string>(web,"(" + outgoingCode + ").value"));
            Pass("native WebView renders and decodes the actual one-time offline offer QR");

            stage = "phone imports offer and returns reply QR";
            await guest.GetByRole(AriaRole.Button,new() {Name="Join offline invitation",Exact=true}).ClickAsync();
            await guest.GetByLabel("Enter invitation",new() {Exact=true}).FillAsync(offer);
            await guest.GetByRole(AriaRole.Button,new() {Name="Create reply",Exact=true}).ClickAsync();
            var guestQr = guest.Locator(qr);
            await guestQr.WaitForAsync();
            var replyPng = Path.Combine(temporary,"phone-reply.png");
            await guestQr.ScreenshotAsync(new() {Path=replyPng});
            stage = "decode captured phone reply QR";
            var reply = await DecodeQrAsync(replyPng);
            stage = "phone QR matches its displayed code";
            await guest.GetByText("Show full text code",new(){Exact=true}).ClickAsync();
            var replyField = guest.Locator("details[open] textarea[readonly]");
            Require(await replyField.CountAsync()==1 && reply==await replyField.InputValueAsync());
            stage = "import decoded phone reply into native workspace";
            await EnterAsync(web,LabeledField("Enter reply"),reply);
            await ClickAsync(web,Button("Connect devices"));
            Pass("phone-size browser scans offer, renders reply QR and desktop imports the decoded answer");

            stage = "both match and independently approve verification";
            var guestDigits = guest.GetByLabel("Verification digits",new() {Exact=true});
            await guestDigits.WaitForAsync();
            const string digitsExpression = "document.querySelector('[aria-label=\"Verification digits\"]')?.textContent";
            await WaitAsync(async () => !string.IsNullOrWhiteSpace(await Eval<string>(web,digitsExpression)));
            Require(await Eval<string>(web,digitsExpression) == await guestDigits.InnerTextAsync());
            Require(await Eval<bool>(web,"!document.querySelector('input[type=file]')"));
            Require(await guest.GetByRole(AriaRole.Button,new() {Name="Choose files"}).CountAsync() == 0);
            await ClickAsync(web,Button("Codes match"));
            Require(await Eval<bool>(web,"!document.querySelector('input[type=file]')"));
            Require(await guest.GetByRole(AriaRole.Button,new() {Name="Choose files"}).CountAsync() == 0);
            await guest.GetByRole(AriaRole.Button,new() {Name="Codes match",Exact=true}).ClickAsync();
            await WaitAsync(async()=>await Eval<bool>(web,"Boolean(document.querySelector('input[type=file]'))"));
            await guest.GetByRole(AriaRole.Button,new() {Name="Choose files"}).WaitForAsync();
            Pass("matching fingerprints; neither peer transfers before both explicit approvals");

            stage = "native-to-mobile text";
            await ClickAsync(web,Tab("Text"));
            await WaitAsync(async()=>await Eval<bool>(web,"Boolean(document.querySelector('textarea'))"));
            await EnterAsync(web,"document.querySelector('textarea')","Bundled offline hello");
            await ClickAsync(web,Button("Send"));
            await guest.GetByText("Bundled offline hello",new() {Exact=true}).WaitForAsync();
            await guest.GetByRole(AriaRole.Button,new(){Name="Close history"}).ClickAsync();
            await guest.GetByRole(AriaRole.Tab,new(){Name="Text",Exact=true}).ClickAsync();
            await guest.GetByLabel("Message",new(){Exact=true}).FillAsync("Offline mobile reply");
            await guest.GetByRole(AriaRole.Button,new(){Name="Send",Exact=true}).ClickAsync();
            await WaitAsync(async()=>await Eval<bool>(web,"document.body.innerText.includes('Offline mobile reply')"));
            Pass("embedded offline WebView and mobile browser exchange text both directions");

            stage = "byte-identical offline files";
            if (await Eval<bool>(web,"Boolean(" + CloseHistory + ")")) await ClickAsync(web,CloseHistory);
            await ClickAsync(web,Tab("Files"));
            await WaitAsync(async()=>await Eval<bool>(web,"Boolean(document.querySelector('input[type=file]'))"));
            var received=guest.WaitForDownloadAsync(new(){Timeout=40_000});
            await web.ExecuteScriptAsync("""
                (() => { const input=document.querySelector('input[type=file]');
                const dt=new DataTransfer();dt.items.add(new File(['Bundled file bytes'],'direct-desktop.txt',{type:'text/plain'}));
                input.files=dt.files;input.dispatchEvent(new Event('change',{bubbles:true})); })()
                """);
            var download=await received;
            var mobileFile=Path.Combine(temporary,"mobile.txt");
            await download.SaveAsAsync(mobileFile);
            Require(await File.ReadAllTextAsync(mobileFile)=="Bundled file bytes");
            var pcFile=Path.Combine(temporary,"pc.txt");
            var downloaded=new TaskCompletionSource<bool>();
            web.DownloadStarting += (_,e) =>
            {
                e.ResultFilePath=pcFile;
                e.Handled=true;
                var operation=e.DownloadOperation;
                operation.StateChanged += (_,_) =>
                {
                    if(operation.State==CoreWebView2DownloadState.Completed) downloaded.TrySetResult(true);
                    else if(operation.State==CoreWebView2DownloadState.Interrupted) downloaded.TrySetResult(false);
                };
                if(operation.State==CoreWebView2DownloadState.Completed) downloaded.TrySetResult(true);
            };
            if(await guest.GetByRole(AriaRole.Button,new(){Name="Close history"}).IsVisibleAsync())
                await guest.GetByRole(AriaRole.Button,new(){Name="Close history"}).ClickAsync();
            await guest.GetByRole(AriaRole.Tab,new(){Name="Files",Exact=true}).ClickAsync();
            byte[] pattern=Enumerable.Range(0,35_413).Select(i=>(byte)(i*37%256)).ToArray();
            await guest.Locator("input[type=file]").SetInputFilesAsync(new FilePayload
            {Name="direct-phone.bin",MimeType="application/octet-stream",Buffer=pattern});
            Require(await downloaded.Task.WaitAsync(TimeSpan.FromSeconds(40)));
            Require((await File.ReadAllBytesAsync(pcFile)).SequenceEqual(pattern));
            Require(phoneUnexpected==0 && desktop.RejectedExternalRequests==0);
            Pass("bidirectional byte-identical files with no online signaling or external page requests");

            stage = "prove offline resource guard";
            await web.ExecuteScriptAsync("fetch('https://example.invalid/blocked',{mode:'no-cors'}).catch(()=>{})");
            await WaitAsync(()=>Task.FromResult(desktop.RejectedExternalRequests>0));
            Require(desktop.PageReady);
            Pass("bundled host blocks external HTTP rather than silently falling back online");
        }
        finally { desktop.Close(); }
    }
}
