using System.Net.Http;
using System.Windows;
using Transferio.Preview;

namespace Transferio.Desktop;

public partial class App : Application
{
    private readonly bool integrationHarness;
    public App() { }
    // Internal constructor for the non-shipping Windows integration runner.
    internal App(bool integrationHarness) { this.integrationHarness = integrationHarness; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (integrationHarness) return;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (e.Args.Length == 0 || e.Args is ["--offline"] || e.Args is ["--online"])
        {
            var settingsLoaded = await DesktopData.LoadAsync();
            DesktopData.ApplyTheme();
            bool offline = e.Args is ["--offline"] || (e.Args.Length == 0 &&
                (!settingsLoaded || DesktopData.Settings.PreferOffline));
            ShowWorkspace(offline, settingsLoaded);
            return;
        }
        // Read-only support probe: never reports network names, IPs, profile IDs or user data.
        if (e.Args is ["--network-check"]) {
            var state = await Transferio.Trust.PrivateLan.InspectAsync();
            Console.WriteLine($"Eligible connections: {state.Endpoints.Count}; diagnostic: {string.Join(", ", state.Issues)}");
            Shutdown(0); return;
        }
        int result = 2;
        DesktopData.ApplyTheme();
        if (e.Args.Length == 1 && e.Args[0] == "--self-test")
        {
            result = 1;
            try
            {
                // Exercise packaged WPF XAML, both embedded browser assets, and actual HTTP.
                var shell = new ShellWindow();
                var history = new HistoryWindow();
                var pairing = new BrowserPairingWindow(); // construction must not discover networks or provision trust.
                // Validate the actual startup workspace, not only its constructors.
                pairing.ApplyNetworkScan(new Transferio.Trust.LanDiscovery([], [Transferio.Trust.LanIssue.PublicNetwork]));
                if (pairing.NetworkSettings.Visibility != Visibility.Visible || pairing.Addresses.Visibility != Visibility.Collapsed || pairing.Prepare.IsEnabled || !pairing.NetworkHint.Text.Contains("Public")) throw new InvalidOperationException("Public network recovery UI");
                await WorkspaceSmoke.CheckLayout(pairing);
                var sample = new Transferio.Trust.LanEndpoint(Guid.NewGuid(), 3, "Synthetic Wi-Fi", System.Net.IPAddress.Parse("192.168.20.4"), 24) { ProfileId = Guid.NewGuid() };
                pairing.ApplyNetworkScan(new Transferio.Trust.LanDiscovery([sample], []));
                if (pairing.Addresses.SelectedIndex != 0 || !pairing.Prepare.IsEnabled || pairing.NetworkSettings.Visibility == Visibility.Visible || pairing.Start.IsEnabled) throw new InvalidOperationException("Private network choice and trust gate");
                pairing.ApplyNetworkScan(new Transferio.Trust.LanDiscovery([sample, sample with { InterfaceIndex = 4 }], []));
                if (pairing.Addresses.SelectedIndex != -1 || pairing.Prepare.IsEnabled) throw new InvalidOperationException("Ambiguous adapter auto-selected");
                var qr = BrowserPairingWindow.LocalQr("https://example.invalid/#synthetic-test");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await using var preview = await PreviewServer.StartAsync(timeout.Token);
                using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
                var page = await client.GetStringAsync(preview.Address, timeout.Token);
                var css = await client.GetStringAsync(new Uri(preview.Address, "site.css"), timeout.Token);
                if (shell.Title.Contains("Local preview") && history.Title.Contains("History") && pairing.Title == "Transferio" && qr.PixelWidth > 20 && page.Contains("Not paired") && css.Contains("color-scheme"))
                    result = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine("Transferio self-test: " + ex.GetType().Name + ": " + ex.Message); }
        }
        Environment.ExitCode = result;
        Shutdown(result);
    }

    private void ShowWorkspace(bool offline, bool settingsAvailable)
    {
        bool? next = null;
        Window workspace;
        if (offline)
        {
            var local = new BrowserPairingWindow();
            if (!settingsAvailable) local.ReportSettingsUnavailable();
            local.Loaded += async (_, _) => await local.RefreshNetworksAsync();
            local.OnlineRequested += () => { next = false; local.Close(); };
            workspace = local;
        }
        else
        {
            var online = new OnlineWindow();
            online.Loaded += async (_, _) => await online.OpenAsync();
            online.OfflineRequested += () => { next = true; online.Close(); };
            workspace = online;
        }
        MainWindow = workspace;
        workspace.Closed += async (_, _) =>
        {
            if (next is not bool preferOffline) { Shutdown(); return; }
            bool saved = true;
            try
            {
                // Save only explicit mode changes, never a transient network failure.
                if (settingsAvailable)
                    await DesktopData.SaveSettings(DesktopData.Settings with { PreferOffline = preferOffline });
                else saved = false;
            }
            catch (Exception) { saved = false; }
            ShowWorkspace(preferOffline, saved);
            if (!saved && MainWindow is OnlineWindow failed) failed.ReportPreferenceFailure();
        };
        workspace.Show();
    }
}