using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Transferio.Desktop;

/// <summary>Hosts the first-party web application online or from a separately verified local bundle.
/// The existing web data channel protocol is used in both modes; no native translation or host bridge.</summary>
public partial class OnlineWindow : Window
{
    internal static readonly Uri ProductionOrigin = new("https://transferio.martomz.com/");
    private readonly Uri origin;
    private readonly string browserProfile;
    private readonly Func<OfflineWebBundle>? loadBundle;
    private bool Bundled => loadBundle is not null;
    private WebView2? browser;
    private bool closed, starting, pageReady;
    private readonly DispatcherTimer deadline = new() { Interval = TimeSpan.FromSeconds(20) };

    public OnlineWindow() : this(ProductionOrigin, Profile("online-browser")) { }

    internal static OnlineWindow BundledOffline() =>
        new(OfflineWebBundle.EntryPoint,Profile("offline-browser"),OfflineWebBundle.LoadPackaged);

    // Only the separate hosted integration test supplies a verified fixture loader.
    internal static OnlineWindow BundledOfflineTest(string profile,Func<OfflineWebBundle> loader) =>
        new(OfflineWebBundle.EntryPoint,profile,loader);

    private static string Profile(string name) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Transferio",name);

    // The non-shipping integration harness uses a pinned copy of the real web app on loopback.
    // No CLI switch, user configuration or environment variable can change the production origin.
    internal OnlineWindow(Uri testOrigin,string profile) : this(testOrigin,profile,null) { }

    private OnlineWindow(Uri testOrigin,string profile,Func<OfflineWebBundle>? bundle)
    {
        if (bundle is null ? !SameOrigin(ProductionOrigin,testOrigin.AbsoluteUri) &&
            !(testOrigin.Scheme == "http" && testOrigin.IsLoopback && string.IsNullOrEmpty(testOrigin.UserInfo))
            : testOrigin != OfflineWebBundle.EntryPoint)
            throw new ArgumentException("Unexpected online origin.");
        origin = testOrigin;
        browserProfile = profile;
        loadBundle = bundle;
        InitializeComponent();
        if (Bundled)
        {
            ModeTitle.Text = "Offline direct";
            ModeDescription.Text = "No internet for pairing · Scan or import on both devices";
            SwitchMode.Content = "Use online";
            System.Windows.Automation.AutomationProperties.SetName(SwitchMode,"Use online mode");
            BrowserLan.Visibility = Visibility.Visible;
            OpenWebsite.Visibility = Visibility.Collapsed;
        }
        deadline.Tick += (_, _) => { deadline.Stop(); Fail(Bundled
            ? "The bundled offline workspace took too long to open. Try again or use Browser LAN."
            : "The website took too long to open. Try again, or use offline mode."); };
    }

    internal event Action? OfflineRequested;
    internal event Action? OnlineRequested;
    internal event Action? BrowserLanRequested;
    internal int RejectedExternalRequests { get; private set; }
    internal bool IsBundled => Bundled;
    internal CoreWebView2? ActiveBrowser => browser?.CoreWebView2;
    internal bool PageReady => pageReady;
    internal string StartupDiagnostic { get; private set; } = "Not started";
    internal void ReportPreferenceFailure() => PreferenceNotice.Text = "The mode could not be remembered for next launch.";

    internal static bool SameOrigin(Uri expected, string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var requested) &&
        string.IsNullOrEmpty(requested.UserInfo) && requested.Scheme == expected.Scheme &&
        requested.IdnHost == expected.IdnHost && requested.Port == expected.Port;

    internal static bool SameOriginBlob(Uri expected, string? value) =>
        value?.StartsWith("blob:", StringComparison.Ordinal) == true && SameOrigin(expected, value[5..]);

    internal async Task OpenAsync()
    {
        if (closed || starting || browser is not null) return;
        starting = true;
        StartupDiagnostic = "Initializing WebView2";
        StatusTitle.Text = "Opening Transferio";
        StatusText.Text = Bundled
            ? "Opening the verified local offline workspace."
            : "Connecting to the secure website. Your phone can scan the QR code as soon as the invitation appears.";
        ProblemActions.Visibility = Visibility.Collapsed;
        Loading.Visibility = Visibility.Visible;
        StatusPanel.Visibility = Visibility.Visible;
        var view = new WebView2();
        browser = view;
        BrowserHost.Visibility = Visibility.Hidden;
        BrowserHost.Children.Add(view);
        try
        {
            // The evergreen runtime is normally already installed on Windows. Never install it silently;
            // offline LAN remains independent of the runtime and of any public website.
            var verifiedBundle = Bundled ? await Task.Run(loadBundle!) : null;
            if (closed || browser != view) return;
            _ = CoreWebView2Environment.GetAvailableBrowserVersionString();
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: browserProfile);
            if (closed || browser != view) return;
            await view.EnsureCoreWebView2Async(environment);
            if (closed || browser != view) return;
            var core = view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            if (verifiedBundle is not null)
            {
                ConfigureOfflineResources(core,verifiedBundle);
            }
            var cancelled = new HashSet<ulong>();
            core.NavigationStarting += (_, e) =>
            {
                if (SameOrigin(origin, e.Uri)) return;
                e.Cancel = true;
                cancelled.Add(e.NavigationId);
            };
            core.FrameNavigationStarting += (_, e) => { if (!SameOrigin(origin, e.Uri)) e.Cancel = true; };
            // Preserve the website's explicit local PDF viewer link. For direct offline, host the
            // popup ourselves so it cannot escape the external HTTP guard into an unguarded browser.
            core.NewWindowRequested += async (_, e) =>
            {
                if (!e.IsUserInitiated || !SameOriginBlob(origin,e.Uri)) { e.Handled=true; return; }
                if (verifiedBundle is not null) await OpenBundledPdfAsync(core,verifiedBundle,e);
            };
            core.ServerCertificateErrorDetected += (_, e) => e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
            core.PermissionRequested += (_, e) =>
            {
                if (!SameOrigin(origin, e.Uri) || (!Bundled && e.PermissionKind == CoreWebView2PermissionKind.Camera) ||
                    e.PermissionKind is CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.Geolocation
                    or CoreWebView2PermissionKind.Notifications or CoreWebView2PermissionKind.OtherSensors
                    or CoreWebView2PermissionKind.MidiSystemExclusiveMessages)
                    e.State = CoreWebView2PermissionState.Deny;
                else if (Bundled && e.PermissionKind == CoreWebView2PermissionKind.Camera)
                {
                    // The trusted offline scan UI initiates the request; leave approval to the runtime/user.
                    e.SavesInProfile = false;
                    e.State = CoreWebView2PermissionState.Default;
                }
                // File picker, automatic downloads and clipboard retain normal browser permission behavior.
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (closed || browser != view || cancelled.Remove(e.NavigationId)) return;
                deadline.Stop();
                StartupDiagnostic = $"Navigation: success={e.IsSuccess}, status={e.HttpStatusCode}, error={e.WebErrorStatus}";
                if (!e.IsSuccess || e.HttpStatusCode >= 400)
                {
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!closed && browser == view)
                            Fail(Bundled
                                ? "Couldn’t open the bundled offline workspace. Use Browser LAN or reinstall a verified package."
                                : "Couldn’t open the secure Transferio website. Check internet access or use offline mode.");
                    }));
                    return;
                }
                pageReady = true;
                StatusPanel.Visibility = Visibility.Collapsed;
                BrowserHost.Visibility = Visibility.Visible;
            };
            core.ProcessFailed += (_, _) =>
            {
                // Dispatch outside the WebView event before releasing its native resources.
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!closed && browser == view) Fail(Bundled
                        ? "The offline browser stopped. Try again or use Browser LAN."
                        : "The online browser stopped. Try again or use offline mode.");
                }));
            };
            deadline.Start();
            core.Navigate(origin.AbsoluteUri);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            StartupDiagnostic = "WebView2 runtime unavailable";
            Fail(Bundled
                ? "Microsoft Edge WebView2 is missing. Browser LAN remains available without this runtime."
                : "The Microsoft Edge WebView2 runtime is missing. Open Transferio in your usual browser or use offline mode.");
        }
        catch (Exception ex)
        {
            StartupDiagnostic = ex.GetType().Name;
            if (!closed) Fail(Bundled
                ? "The bundled offline workspace failed integrity verification or could not start. Use Browser LAN or reinstall the verified package."
                : "The online browser is unavailable. Try again, open the website, or use offline mode.");
        }
        finally { starting = false; }
    }

    private void ConfigureOfflineResources(CoreWebView2 core,OfflineWebBundle bundle,bool pdfViewer=false)
    {
        core.SetVirtualHostNameToFolderMapping(OfflineWebBundle.Origin.IdnHost,
            bundle.DirectoryPath,CoreWebView2HostResourceAccessKind.Deny);
        // Public HTTP page and worker requests are blocked. Direct WebRTC data channels are
        // independent of HTTP request filtering.
        core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            var uri=e.Request.Uri;
            // Chromium's built-in PDF viewer may load browser-internal assets; these are not public
            // HTTP requests, and do not have access to any native host object.
            bool internalViewer=pdfViewer && (uri.StartsWith("chrome-extension://",StringComparison.Ordinal) ||
                uri.StartsWith("edge://",StringComparison.Ordinal) || uri=="about:blank");
            if (OfflineWebBundle.AllowsResource(uri) || internalViewer) return;
            RejectedExternalRequests++;
            e.Response=core.Environment.CreateWebResourceResponse(
                new MemoryStream(Array.Empty<byte>(),writable:false),403,"Offline mode","Content-Type: text/plain");
        };
    }

    private async Task OpenBundledPdfAsync(CoreWebView2 parent,OfflineWebBundle bundle,CoreWebView2NewWindowRequestedEventArgs request)
    {
        var deferral=request.GetDeferral();
        request.Handled=true;
        var requested=request.Uri;
        var viewer=new WebView2();
        var popup=new Window
        {
            Title="Transferio · Local PDF preview",Owner=this,Width=850,Height=650,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Icon=Icon,Content=viewer
        };
        bool popupClosed=false;
        popup.Closed+=(_,_)=>{popupClosed=true;viewer.Dispose();};
        try
        {
            popup.Show();
            await viewer.EnsureCoreWebView2Async(parent.Environment);
            if (closed || popupClosed) return;
            var core=viewer.CoreWebView2;
            core.Settings.AreHostObjectsAllowed=false;
            core.Settings.IsWebMessageEnabled=false;
            core.Settings.AreDevToolsEnabled=false;
            core.Settings.AreDefaultContextMenusEnabled=false;
            core.Settings.AreBrowserAcceleratorKeysEnabled=false;
            ConfigureOfflineResources(core,bundle,pdfViewer:true);
            core.NavigationStarting+=(_,e)=>{if(e.Uri!=requested && e.Uri!="about:blank")e.Cancel=true;};
            core.FrameNavigationStarting+=(_,e)=>
            {
                if(e.Uri!=requested && e.Uri!="about:blank" &&
                    !e.Uri.StartsWith("chrome-extension://",StringComparison.Ordinal) &&
                    !e.Uri.StartsWith("edge://",StringComparison.Ordinal)) e.Cancel=true;
            };
            core.NewWindowRequested+=(_,e)=>e.Handled=true;
            core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
            core.ServerCertificateErrorDetected+=(_,e)=>e.Action=CoreWebView2ServerCertificateErrorAction.Cancel;
            request.NewWindow=core;
        }
        catch (Exception)
        {
            if (!popupClosed && !closed)
            {
                viewer.Dispose();
                popup.Content=new System.Windows.Controls.TextBlock
                {
                    Text="Couldn’t open the PDF preview. Open the saved file on your device.",
                    Margin=new Thickness(20),TextWrapping=TextWrapping.Wrap
                };
            }
        }
        finally { deferral.Complete(); }
    }

    private void Fail(string explanation)
    {
        if (closed) return;
        pageReady = false;
        deadline.Stop();
        StatusTitle.Text = Bundled ? "Offline direct unavailable" : "Online mode unavailable";
        StatusText.Text = explanation;
        Loading.Visibility = Visibility.Collapsed;
        ProblemActions.Visibility = Visibility.Visible;
        StatusPanel.Visibility = Visibility.Visible;
        BrowserHost.Visibility = Visibility.Collapsed;
        ReleaseBrowser();
    }

    private void ReleaseBrowser()
    {
        var old = browser;
        browser = null; // Invalidates asynchronous startup and late events.
        if (old is null) return;
        BrowserHost.Children.Remove(old);
        try { old.Dispose(); } catch (Exception) { }
    }

    private async void Retry_Click(object sender, RoutedEventArgs e) => await OpenAsync();

    private bool ConfirmSwitch() => !pageReady || MessageBox.Show(this,
        "Switching ends the current session. Save important files and copy text first. Saved files stay on disk. Continue?",
        "Switch pairing mode?",MessageBoxButton.YesNo,MessageBoxImage.Question) == MessageBoxResult.Yes;

    private void SwitchMode_Click(object sender,RoutedEventArgs e)
    {
        if (!ConfirmSwitch()) return;
        if (Bundled) OnlineRequested?.Invoke(); else OfflineRequested?.Invoke();
    }

    private void BrowserLan_Click(object sender,RoutedEventArgs e)
    {
        if (Bundled && ConfirmSwitch()) BrowserLanRequested?.Invoke();
    }

    private void Browser_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ProductionOrigin.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception) { StatusText.Text = "Open https://transferio.martomz.com/ in your browser to start a new session."; }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        closed = true;
        deadline.Stop();
        ReleaseBrowser();
    }
}
