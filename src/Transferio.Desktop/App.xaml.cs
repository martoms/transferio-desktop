using System.Net.Http;
using System.Windows;
using Transferio.Preview;
using Transferio.History;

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
        if (e.Args.Length == 0 || e.Args is ["--offline"] || e.Args is ["--online"] || e.Args is ["--lan"])
        {
            var settingsLoaded = await DesktopData.LoadAsync();
            DesktopData.ApplyTheme();
            ShowWorkspace(ChooseWorkspace(e.Args,settingsLoaded,DesktopData.Settings,OfflineWebBundle.IsConfigured),settingsLoaded);
            return;
        }
        if (e.Args is ["--check-offline-bundle"])
        {
            int bundleResult = 1;
            try
            {
                _ = OfflineWebBundle.LoadPackaged();
                Console.WriteLine("Verified pinned bundled offline web assets.");
                bundleResult = 0;
            }
            catch (Exception) { Console.Error.WriteLine("Pinned offline bundle missing or invalid."); }
            Shutdown(bundleResult);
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
                if (OfflineWebBundle.IsConfigured) await CheckPackagedDirectWorkspaceAsync();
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
                pairing.ApplyPreparedIdentity(Transferio.Trust.TrustIdentity.Create(sample.Address,DateTimeOffset.UtcNow),false);
                if (pairing.TrustPanel.Visibility != Visibility.Visible || pairing.Start.IsEnabled) throw new InvalidOperationException("New identity must require verified setup");
                pairing.Trusted.IsChecked = true;
                if (!pairing.Start.IsEnabled) throw new InvalidOperationException("Explicit setup acknowledgement unlocks the pairing action");
                pairing.ApplyPreparedIdentity(Transferio.Trust.TrustIdentity.Create(sample.Address,DateTimeOffset.UtcNow),true);
                if (pairing.Trusted.IsChecked == true || pairing.TrustPanel.Visibility != Visibility.Collapsed ||
                    pairing.RememberedPanel.Visibility != Visibility.Visible || !pairing.Start.IsEnabled ||
                    pairing.InvitePanel.Visibility != Visibility.Collapsed) throw new InvalidOperationException("Remembered identity should expose one action without another trust checkbox or listener");
                await WorkspaceSmoke.CheckRememberedLayout(pairing);

                // Loopback only; no network profile, firewall or trust-store changes. The actual UI's
                // presentation method must render both entry routes immediately and clear them on stop.
                using (var fixture = WorkspaceSmoke.LoopbackCertificate())
                await using (var local = await Transferio.Pairing.PairingServer.StartTestAsync(fixture,_=>Task.FromResult(true),TimeProvider.System))
                {
                    pairing.PresentInvitation(local);
                    var manual = local.GetManualInvite();
                    if (!manual.Enabled || manual.Code?.Length != 8 || pairing.ManualCode.Text != manual.Code ||
                        pairing.ManualSecret.Visibility != Visibility.Visible || pairing.InviteQr.Source is null ||
                        pairing.InvitePanel.Visibility != Visibility.Visible) throw new InvalidOperationException("Explicit pairing action did not show code and QR");
                    await pairing.StopSession();
                    if (pairing.ManualCode.Text.Length != 0 || pairing.InviteQr.Source is not null) throw new InvalidOperationException("Stopped invitation still visible");
                }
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

    private static async Task CheckPackagedDirectWorkspaceAsync()
    {
        // Load the actual shipped assets from the actual compiled EXE in an isolated profile.
        // No internet, network listener, production browser state, camera or session invitation.
        var loaded = OfflineWebBundle.LoadPackaged();
        var profile = System.IO.Directory.CreateTempSubdirectory("transferio-bundle-smoke-");
        try
        {
            var window = OnlineWindow.BundledOfflineTest(profile.FullName,() => loaded);
            try
            {
                window.Show();
                await window.OpenAsync();
                var until = DateTimeOffset.UtcNow.AddSeconds(20);
                while (DateTimeOffset.UtcNow < until)
                {
                    if (window.PageReady && window.ActiveBrowser is { } core)
                    {
                        var ready = await core.ExecuteScriptAsync(
                            "isSecureContext && location.hash === '#offline' && [...document.querySelectorAll('button')].some(b => b.textContent.trim() === 'Create offline invitation')");
                        if (ready == "true" && window.RejectedExternalRequests == 0) return;
                    }
                    await Task.Delay(100);
                }
                throw new InvalidOperationException("Packaged direct offline workspace did not open from the verified local origin.");
            }
            finally { window.Close(); }
        }
        finally
        {
            // The disposed browser can briefly hold profile files open. Delete only this empty test user's profile.
            try { profile.Delete(recursive: true); } catch (System.IO.IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal enum WorkspaceMode { Online, DirectOffline, BrowserLan }

    internal static WorkspaceMode ChooseWorkspace(string[] arguments,bool settingsAvailable,TransferSettings settings,bool bundleConfigured)
    {
        var offlineMode = bundleConfigured ? WorkspaceMode.DirectOffline : WorkspaceMode.BrowserLan;
        if (arguments is ["--online"]) return WorkspaceMode.Online;
        if (arguments is ["--lan"]) return WorkspaceMode.BrowserLan;
        if (arguments is ["--offline"]) return offlineMode;
        if (!settingsAvailable) return WorkspaceMode.BrowserLan;
        if (!settings.PreferOffline) return WorkspaceMode.Online;
        return settings.PreferBrowserLan ? WorkspaceMode.BrowserLan : offlineMode;
    }

    private void ShowWorkspace(WorkspaceMode mode,bool settingsAvailable)
    {
        WorkspaceMode? next = null;
        Window workspace;
        var offlineMode = OfflineWebBundle.IsConfigured ? WorkspaceMode.DirectOffline : WorkspaceMode.BrowserLan;
        if (mode == WorkspaceMode.BrowserLan)
        {
            var local = new BrowserPairingWindow();
            if (!settingsAvailable) local.ReportSettingsUnavailable();
            if (OfflineWebBundle.IsConfigured) local.ShowDirectOfflineOption();
            local.Loaded += async (_, _) => await local.RefreshNetworksAsync();
            local.OnlineRequested += () => { next = WorkspaceMode.Online; local.Close(); };
            local.DirectOfflineRequested += () => { next = offlineMode; local.Close(); };
            workspace = local;
        }
        else
        {
            var web = mode == WorkspaceMode.DirectOffline ? OnlineWindow.BundledOffline() : new OnlineWindow();
            web.Loaded += async (_, _) => await web.OpenAsync();
            web.OfflineRequested += () => { next = offlineMode; web.Close(); };
            web.OnlineRequested += () => { next = WorkspaceMode.Online; web.Close(); };
            web.BrowserLanRequested += () => { next = WorkspaceMode.BrowserLan; web.Close(); };
            workspace = web;
        }
        MainWindow = workspace;
        workspace.Closed += async (_, _) =>
        {
            if (next is not WorkspaceMode selected) { Shutdown(); return; }
            bool saved = true;
            try
            {
                if (settingsAvailable)
                    await DesktopData.SaveSettings(DesktopData.Settings with
                    {
                        PreferOffline = selected != WorkspaceMode.Online,
                        PreferBrowserLan = selected == WorkspaceMode.BrowserLan && OfflineWebBundle.IsConfigured
                    });
                else saved = false;
            }
            catch (Exception) { saved = false; }
            ShowWorkspace(selected,saved);
            if (!saved && MainWindow is OnlineWindow failed) failed.ReportPreferenceFailure();
        };
        workspace.Show();
    }
}
