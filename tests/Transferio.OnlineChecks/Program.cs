using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Playwright;
using Microsoft.Web.WebView2.Core;
using Transferio.Desktop;

internal static partial class Program
{
    // This runner is deliberately separate from the shipped executable. It talks only to a pinned local
    // checkout of the real website and uses synthetic inputs and a disposable WebView2 profile.
    [STAThread]
    private static int Main()
    {
        bool direct = Environment.GetEnvironmentVariable("TRANSFERIO_DIRECT_OFFLINE_CI") == "1";
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            (!direct && Environment.GetEnvironmentVariable("TRANSFERIO_ONLINE_CI") != "1"))
            return 2;
        var app = new App(integrationHarness: true) { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent(); // Load the actual desktop app resources.
        app.Startup += async (_, _) =>
        {
            try { if (direct) await CheckDirectOfflineAsync(); else await CheckAsync(); app.Shutdown(0); }
            catch (Exception ex)
            {
                // Do not print invitation secrets or full URL-bearing Playwright exceptions.
                Console.Error.WriteLine("FAIL: " + (direct ? "Direct offline" : "Online") + " check, " + stage + " (" + ex.GetType().Name + ")");
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    private static string stage = "setup";
    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException(stage);
    }
    private static void Pass(string name) { Console.WriteLine("PASS: " + name); stage = name; }

    private static async Task WaitAsync(Func<Task<bool>> condition)
    {
        var limit = DateTime.UtcNow.AddSeconds(35);
        while (!await condition())
        {
            if (DateTime.UtcNow >= limit) throw new TimeoutException(stage);
            await Task.Delay(150);
        }
    }
    private static async Task<T?> Eval<T>(CoreWebView2 web, string script) =>
        JsonSerializer.Deserialize<T>(await web.ExecuteScriptAsync(script));

    // Radix Tabs use pointer-down, focus and keyboard behavior. Drive the actual embedded
    // browser's pointer instead of invoking DOM click(), which misses these events.
    private static async Task ClickAsync(CoreWebView2 web, string target)
    {
        var point = await Eval<double[]>(web,"(() => { const e = " + target +
            "; if (!e) return null; e.scrollIntoView({block:'center'}); const r=e.getBoundingClientRect(); return [r.x+r.width/2,r.y+r.height/2]; })()");
        Require(point is { Length: 2 });
        var x = point![0]; var y = point[1];
        foreach (var type in new[] { "mousePressed", "mouseReleased" })
            await web.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                JsonSerializer.Serialize(new { type, x, y, button="left",clickCount=1 }));
    }

    private const string CloseHistory = "document.querySelector('[aria-label=\"Close history\"]')";
    private static string Button(string name) =>
        "[...document.querySelectorAll('button')].find(b=>b.textContent.trim()===" + JsonSerializer.Serialize(name) + ")";
    private static string Tab(string name) =>
        "[...document.querySelectorAll('[role=tab]')].find(b=>b.textContent.trim()===" + JsonSerializer.Serialize(name) + ")";
    private static async Task CheckAsync()
    {
        var publicOrigin = OnlineWindow.ProductionOrigin;
        Require(OnlineWindow.SameOrigin(publicOrigin, "https://transferio.martomz.com/#join=synthetic"));
        foreach (var bad in new[] { "http://transferio.martomz.com", "https://transferio.martomz.com.evil.invalid/",
            "https://transferio.martomz.com:8443/", "https://user@transferio.martomz.com/", "file:///C:/Windows/win.ini", "data:text/html,test" })
            Require(!OnlineWindow.SameOrigin(publicOrigin, bad));
        Require(OnlineWindow.SameOriginBlob(publicOrigin, "blob:https://transferio.martomz.com/test") &&
            !OnlineWindow.SameOriginBlob(publicOrigin, "blob:https://transferio.martomz.com.example/test"));
        Pass("trusted online origin; deceptive and local-file navigations refused");

        var origin = new Uri("http://127.0.0.1:4177/");
        var temporary = Directory.CreateTempSubdirectory("transferio-online-check-");
        using var playwright = await Playwright.CreateAsync();
        await using var phoneBrowser = await playwright.Chromium.LaunchAsync(new() { Channel = "msedge", Headless = true });
        await using var phone = await phoneBrowser.NewContextAsync(new()
        {
            ViewportSize = new() { Width = 390, Height = 820 }, IsMobile = true, HasTouch = true,
            AcceptDownloads = true, ServiceWorkers = ServiceWorkerPolicy.Block
        });
        var guest = await phone.NewPageAsync();
        guest.SetDefaultTimeout(35_000);

        var window = new OnlineWindow(origin, Path.Combine(temporary.FullName,"profile"));
        try
        {
            stage = "initialize the actual native online window with the web fixture";
            window.Show();
            await window.OpenAsync();
            await WaitAsync(() => Task.FromResult(window.PageReady));
            var web = window.ActiveBrowser ?? throw new InvalidOperationException("Missing WebView2");
            Require(!web.Settings.AreHostObjectsAllowed && !web.Settings.IsWebMessageEnabled);
            Require(await Eval<bool>(web,"window.isSecureContext"));
            const string qr = "Boolean(document.querySelector('[aria-label=\"Invitation QR code\"] svg, svg[aria-label=\"Invitation QR code\"]'))";
            await WaitAsync(async () => await Eval<bool>(web,qr));
            Pass("actual WPF WebView2 renders the current web invitation QR without a desktop trust or LAN gate");

            // Decode the actual WebView2-rendered QR exactly as a phone camera would, using the
            // pinned web test dependencies. The short-lived link and screenshot never reach logs/artifacts.
            stage = "decode actual synthetic QR";
            var screenshot = Path.Combine(temporary.FullName,"synthetic-qr.png");
            using (var png = File.Create(screenshot))
                await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,png);
            var psi = new System.Diagnostics.ProcessStartInfo("node")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("tests/Transferio.OnlineChecks/decode-qr.cjs");
            psi.ArgumentList.Add(screenshot);
            using var decoder = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException("Missing QR decoder");
            var invite = await decoder.StandardOutput.ReadToEndAsync();
            await decoder.WaitForExitAsync();
            Require(decoder.ExitCode == 0 && !string.IsNullOrWhiteSpace(invite));
            Require(invite is not null && OnlineWindow.SameOrigin(origin,invite) && invite.Contains("#join="));
            Pass("synthetic QR decodes to real first-party invite link");
            stage = "scan and verify with phone-size Edge";
            // A camera scan opens a fresh document. Navigating an already-running SPA to its own fragment does not restart pairing.
            // Pass the short-lived synthetic invitation directly to the phone's address bar.
            await guest.EvaluateAsync("(url)=>location.replace(url)",invite);
            var guestDigits = guest.GetByLabel("Verification digits");
            await guestDigits.WaitForAsync();
            Pass("fresh web document scans and reaches verification");
            stage = "prove same digits and confirm before choosing files";
            string? desktopDigits = await Eval<string>(web,"document.querySelector('[aria-label=\"Verification digits\"]')?.textContent");
            Require(!string.IsNullOrWhiteSpace(desktopDigits) && desktopDigits == await guestDigits.InnerTextAsync());
            Require(await Eval<bool>(web,"!document.querySelector('#choose-files')"));
            Require(await guest.GetByRole(AriaRole.Button,new() { Name="Codes match",Exact=true }).IsVisibleAsync());
            await guest.GetByRole(AriaRole.Button,new() { Name="Codes match",Exact=true }).ClickAsync();
            stage = "confirmed mobile peer activates the desktop workspace";
            await WaitAsync(async () => await Eval<bool>(web,"Boolean(document.querySelector('#choose-files'))"));
            Pass("phone-size Edge joins the web invitation; six-digit verification before sharing");

            stage = "desktop switches to the Text tab";
            await ClickAsync(web,Tab("Text"));
            await WaitAsync(async () => await Eval<bool>(web,"Boolean(document.querySelector('textarea'))"));
            stage = "desktop enters text and sends";
            await ClickAsync(web,"document.querySelector('textarea')");
            await web.CallDevToolsProtocolMethodAsync("Input.insertText",JsonSerializer.Serialize(new { text="Desktop online sample" }));
            Require(await Eval<string>(web,"document.querySelector('textarea').value") == "Desktop online sample");
            await ClickAsync(web,Button("Send"));
            stage = "phone receives desktop text";
            await guest.GetByText("Desktop online sample",new() { Exact=true }).WaitForAsync();
            stage = "phone sends reverse text";
            await guest.GetByRole(AriaRole.Button,new() { Name="Close history" }).ClickAsync();
            await guest.GetByRole(AriaRole.Tab,new() { Name="Text",Exact=true }).ClickAsync();
            await guest.GetByLabel("Message",new() { Exact=true }).FillAsync("Phone online sample");
            await guest.GetByRole(AriaRole.Button,new() { Name="Send",Exact=true }).ClickAsync();
            await WaitAsync(async () => await Eval<bool>(web,"document.body.innerText.includes('Phone online sample')"));
            Pass("native online and phone web exchange both text messages");

            stage = "desktop switches to the Files tab";
            if (await Eval<bool>(web,"Boolean(" + CloseHistory + ")")) await ClickAsync(web,CloseHistory);
            await ClickAsync(web,Tab("Files"));
            await WaitAsync(async () => await Eval<bool>(web,"Boolean(document.querySelector('input[type=file]'))"));
            stage = "desktop sends synthetic file";
            var downloadPending = guest.WaitForDownloadAsync(new() { Timeout=35000 });
            await web.ExecuteScriptAsync("""
                (() => {
                  const input=document.querySelector('input[type=file]');
                  const file=new File(['Online file bytes'],'transferio-ci.txt',{type:'text/plain'});
                  const dt=new DataTransfer();dt.items.add(file);input.files=dt.files;
                  input.dispatchEvent(new Event('change',{bubbles:true}));
                })()
                """);
            var download = await downloadPending;
            var saved = Path.Combine(temporary.FullName,"received.txt");
            await download.SaveAsAsync(saved);
            Require(await File.ReadAllTextAsync(saved) == "Online file bytes");
            Pass("actual native online web client sends a byte-identical file to mobile browser");

            stage = "origin guard and disconnect";
            // The phone sends another file. Observe the normal WebView2 browser download, with a CI-only
            // destination override so no real Downloads folder or existing file is touched.
            stage = "phone-to-desktop file download";
            var incoming = Path.Combine(temporary.FullName,"received-on-pc.txt");
            var downloaded = new TaskCompletionSource<bool>();
            web.DownloadStarting += (_, e) =>
            {
                e.ResultFilePath = incoming;
                e.Handled = true;
                e.DownloadOperation.StateChanged += (_, _) =>
                {
                    if (e.DownloadOperation.State == CoreWebView2DownloadState.Completed)
                        downloaded.TrySetResult(true);
                    else if (e.DownloadOperation.State == CoreWebView2DownloadState.Interrupted)
                        downloaded.TrySetResult(false);
                };
            };
            if (await guest.GetByRole(AriaRole.Button,new() { Name="Close history" }).IsVisibleAsync())
                stage = "phone sends reverse text";
            await guest.GetByRole(AriaRole.Button,new() { Name="Close history" }).ClickAsync();
            await guest.GetByRole(AriaRole.Tab,new() { Name="Files",Exact=true }).ClickAsync();
            await guest.Locator("input[type=file]").SetInputFilesAsync(new FilePayload
            {
                Name = "transferio-ci-return.txt", MimeType = "text/plain",
                Buffer = System.Text.Encoding.UTF8.GetBytes("Phone file bytes")
            });
            Require(await downloaded.Task.WaitAsync(TimeSpan.FromSeconds(35)));
            Require(await File.ReadAllTextAsync(incoming) == "Phone file bytes");
            Pass("phone web sends a byte-identical file saved by native WebView2");

            stage = "origin guard and disconnect";
            var prior = web.Source;
            web.Navigate("https://example.invalid/");
            await Task.Delay(500);
            Require(window.PageReady && web.Source == prior);
            Pass("native top-level navigation refuses unrelated hosts");
            if (await Eval<bool>(web,"Boolean(" + CloseHistory + ")")) await ClickAsync(web,CloseHistory);
            await ClickAsync(web,Button("Disconnect"));
            await guest.GetByRole(AriaRole.Heading,new() { Name="Connection ended" }).WaitForAsync();
            Pass("native web disconnect ends the mobile browser session");
        }
        finally { window.Close(); }

        stage = "local-only simulated service failure";
        var unavailable = new OnlineWindow(new Uri("http://127.0.0.1:4178/"), Path.Combine(temporary.FullName,"unavailable"));
        try
        {
            unavailable.Show();
            await unavailable.OpenAsync();
            await WaitAsync(() => Task.FromResult(unavailable.StatusTitle.Text == "Online mode unavailable"));
            Require(unavailable.ActiveBrowser is null && !unavailable.PageReady &&
                unavailable.ProblemActions.Visibility == Visibility.Visible);
            Pass("unavailable online mode exposes explicit recovery without opening a LAN listener");
        }
        finally { unavailable.Close(); }
    }
}
