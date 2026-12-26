using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Transferio.Desktop;

/// <summary>The existing HTTPS web application is the online peer; no native protocol translation,
/// injected scripts, host bridge, certificate overrides or native history uploads are used.</summary>
public partial class OnlineWindow : Window
{
    internal static readonly Uri ProductionOrigin = new("https://transferio.martomz.com/");
    private readonly Uri origin;
    private readonly string browserProfile;
    private WebView2? browser;
    private bool closed, starting, pageReady;
    private readonly DispatcherTimer deadline = new() { Interval = TimeSpan.FromSeconds(20) };

    public OnlineWindow() : this(ProductionOrigin, Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Transferio", "online-browser")) { }

    // The non-shipping integration harness uses a pinned copy of the real web app on loopback.
    // No CLI switch, user configuration or environment variable can change the production origin.
    internal OnlineWindow(Uri testOrigin, string profile)
    {
        if (!SameOrigin(ProductionOrigin, testOrigin.AbsoluteUri) &&
            !(testOrigin.Scheme == "http" && testOrigin.IsLoopback && string.IsNullOrEmpty(testOrigin.UserInfo)))
            throw new ArgumentException("Unexpected online origin.");
        origin = testOrigin;
        browserProfile = profile;
        InitializeComponent();
        deadline.Tick += (_, _) => { deadline.Stop(); Fail("The website took too long to open. Try again, or use offline LAN mode."); };
    }

    internal event Action? OfflineRequested;
    internal CoreWebView2? ActiveBrowser => browser?.CoreWebView2;
    internal bool PageReady => pageReady;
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
        StatusTitle.Text = "Opening Transferio";
        StatusText.Text = "Connecting to the secure website. Your phone can scan the QR code as soon as the invitation appears.";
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
            var cancelled = new HashSet<ulong>();
            core.NavigationStarting += (_, e) =>
            {
                if (SameOrigin(origin, e.Uri)) return;
                e.Cancel = true;
                cancelled.Add(e.NavigationId);
            };
            core.FrameNavigationStarting += (_, e) => { if (!SameOrigin(origin, e.Uri)) e.Cancel = true; };
            // The website's explicit PDF viewer link opens a browser-owned same-origin blob.
            core.NewWindowRequested += (_, e) => e.Handled = !(e.IsUserInitiated && SameOriginBlob(origin, e.Uri));
            core.ServerCertificateErrorDetected += (_, e) => e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
            core.PermissionRequested += (_, e) =>
            {
                if (!SameOrigin(origin, e.Uri) || e.PermissionKind is CoreWebView2PermissionKind.Camera
                    or CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.Geolocation
                    or CoreWebView2PermissionKind.Notifications or CoreWebView2PermissionKind.OtherSensors
                    or CoreWebView2PermissionKind.MidiSystemExclusiveMessages)
                    e.State = CoreWebView2PermissionState.Deny;
                // File picker, automatic downloads and clipboard retain normal browser permission behavior.
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (closed || browser != view || cancelled.Remove(e.NavigationId)) return;
                deadline.Stop();
                if (!e.IsSuccess || e.HttpStatusCode >= 400)
                {
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!closed && browser == view)
                            Fail("Couldn’t open the secure Transferio website. Check internet access or use offline LAN mode.");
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
                    if (!closed && browser == view) Fail("The online browser stopped. Try again or use offline LAN mode.");
                }));
            };
            deadline.Start();
            core.Navigate(origin.AbsoluteUri);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            Fail("The Microsoft Edge WebView2 runtime is missing. Open Transferio in your usual browser or use offline LAN mode.");
        }
        catch (Exception)
        {
            if (!closed) Fail("The online browser is unavailable. Try again, open the website, or use offline LAN mode.");
        }
        finally { starting = false; }
    }

    private void Fail(string explanation)
    {
        if (closed) return;
        pageReady = false;
        deadline.Stop();
        StatusTitle.Text = "Online mode unavailable";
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

    private void Offline_Click(object sender, RoutedEventArgs e)
    {
        if (pageReady && MessageBox.Show(this, "Switching ends the online session. Save important files and copy text first. Saved files stay on disk. Continue?",
            "Use offline LAN mode?", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        OfflineRequested?.Invoke();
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
