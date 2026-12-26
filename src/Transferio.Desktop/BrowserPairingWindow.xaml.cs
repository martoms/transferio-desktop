using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Net.Codecrete.QrCodeGenerator;
using Transferio.Pairing;
using Transferio.Trust;

namespace Transferio.Desktop;

public partial class BrowserPairingWindow : Window
{
    private sealed record Choice(LanEndpoint Endpoint)
    {
        public override string ToString() => $"{Endpoint.DisplayName}  •  {Endpoint.Address}/{Endpoint.PrefixLength}";
    }

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private TrustIdentity? identity;
    private PairingServer? server;
    private LanEndpoint? selected => (Addresses.SelectedItem as Choice)?.Endpoint;
    private bool busy, closing, mayClose, desktopConfirmed;
    private bool applyingNetworkScan, rememberedEnrollment, identityLoadFailed, showNetworkDetails;
    private string? shownPhase;
    private Uri? shownInvite;

    public BrowserPairingWindow()
    {
        InitializeComponent();
        InitializeSharing();
        timer.Tick += (_, _) => Render();
        Render();
    }

    // Only a synthetic fixed URL is passed here by the packaged smoke test.
    internal static BitmapSource LocalQr(string uri)
    {
        var qr = QrCode.EncodeText(uri, QrCode.Ecc.Medium);
        using var png = new MemoryStream(qr.ToPngBitmap(4, 6), writable: false);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = png;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private async Task Act(Func<Task> work, string failure)
    {
        if (closing || !await gate.WaitAsync(0)) return;
        try
        {
            busy = true;
            Feedback.Text = "";
            Render();
            await work();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception) { Feedback.Text = failure; }
        finally { busy = false; Render(); gate.Release(); }
    }

    private async void Selected_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || Fingerprint is null) return;
        ClearIdentity();
        Render();
        if (applyingNetworkScan || busy || closing) return;
        await Act(LoadSelectedIdentityAsync,"Could not read the saved phone setup. No listener was started.");
    }

    private void ClearIdentity()
    {
        identity?.Dispose();
        identity = null;
        rememberedEnrollment = identityLoadFailed = showNetworkDetails = false;
        ClearTrust();
    }

    private async Task LoadSelectedIdentityAsync()
    {
        var network = selected;
        if (network is null) return;
        try
        {
            var loaded = await Task.Run(() =>
            {
                var existing = TrustIdentity.OpenExisting(network);
                return (Identity: existing, Remembered: existing is not null && PhoneEnrollment.IsRemembered(network,existing));
            },lifetime.Token);
            if (closing || selected != network)
            {
                loaded.Identity?.Dispose();
                return;
            }
            if (loaded.Identity is not null) ApplyPreparedIdentity(loaded.Identity,loaded.Remembered);
        }
        catch (OperationCanceledException) when(lifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            identityLoadFailed = true;
            Feedback.Text = "The saved certificate is expired or unreadable. Remove the old phone certificate, then forget the PC identity to set up a new one.";
        }
    }

    internal void ApplyPreparedIdentity(TrustIdentity next,bool remembered)
    {
        if (!ReferenceEquals(identity,next)) identity?.Dispose();
        identity = next;
        rememberedEnrollment = remembered;
        showNetworkDetails = false;
        NetworkHint.Text = remembered ? "Private connection found. Previously verified setup available." : "Private connection found. Complete the one-time phone setup.";
        identityLoadFailed = false;
        Trusted.IsChecked = false;
        RootLabelBox.Text = identity.RootLabel;
        Fingerprint.Text = identity.RootFingerprint;
        Validity.Text = $"For {selected?.Address}; expires {identity.ExpiresUtc.ToLocalTime():yyyy-MM-dd HH:mm zzz}. The root signing key is not retained.";
        Render();
    }

    private void ClearTrust()
    {
        RootLabelBox.Clear();
        Fingerprint.Clear();
        Validity.Text = "";
        Trusted.IsChecked = false;
    }

    private void Trust_Changed(object sender, RoutedEventArgs e)
    {
        if (IsInitialized && PhaseLabel is not null) Render();
    }

    private bool settingsAvailable, settingsReadFailed;
    internal void ReportSettingsUnavailable() => settingsReadFailed = true;

    private async void Find_Click(object sender, RoutedEventArgs e) => await RefreshNetworksAsync();
    internal Task RefreshNetworksAsync() => Act(async () =>
    {
        if (server is not null) return;
        var previous = selected;
        Addresses.ItemsSource = null;
        NetworkHint.Text = "Checking available connections…";
        var scan = await PrivateLan.InspectAsync(lifetime.Token);
        ApplyNetworkScan(scan, previous);
        await LoadSelectedIdentityAsync();
        if (settingsReadFailed) Feedback.Text = "Saved settings could not be read. Automatic acceptance is off.";
    }, "Windows network information is unavailable. No invitation was started.");

    internal void ApplyNetworkScan(LanDiscovery scan, LanEndpoint? previous = null)
    {
        var choices = scan.Endpoints.Select(x => new Choice(x)).ToList();
        applyingNetworkScan = true;
        try
        {
            ClearIdentity();
            Addresses.ItemsSource = choices;
            Addresses.SelectedItem = choices.Count == 1 ? choices[0] : choices.FirstOrDefault(c => c.Endpoint == previous);
        }
        finally { applyingNetworkScan = false; }
        Addresses.Visibility = Visible(choices.Count != 0);
        NetworkHint.Text = scan.Guidance;
        settingsAvailable = choices.Count == 0;
        NetworkSettings.Visibility = Visible(settingsAvailable);
        Render();
    }

    private void NetworkSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!settingsAvailable || server is not null) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:network-status") { UseShellExecute = true }); }
        catch (Exception) { Feedback.Text = "Open Windows Settings → Network & internet, then choose the active network’s properties."; }
    }

    internal event Action? OnlineRequested;
    internal event Action? DirectOfflineRequested;
    internal void ShowDirectOfflineOption() => UseDirectOffline.Visibility = Visibility.Visible;
    private void DirectOffline_Click(object sender,RoutedEventArgs e)
    {
        if (closing || busy) return;
        if ((server is not null || Draft.Text.Length != 0) &&
            MessageBox.Show(this,"Switching ends this browser LAN session and discards unfinished transfers or drafts. Saved files remain. Continue?",
                "Use direct offline?",MessageBoxButton.YesNo,MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        DirectOfflineRequested?.Invoke();
    }
    private void Online_Click(object sender, RoutedEventArgs e)
    {
        if (closing || busy) return;
        if ((server is not null || Draft.Text.Length != 0) &&
            MessageBox.Show(this, "Switching to online ends your local session and discards unfinished transfers or drafts. Saved files remain. Continue?",
                "Use online mode?", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        OnlineRequested?.Invoke();
    }

    private void Help_Click(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this, "1. Connect this PC and your phone to the same trusted private network.\n\n2. Prepare this PC’s certificate and verify its fingerprint on your phone before trusting it. Do not continue through a certificate warning.\n\n3. Start an invitation, scan the QR code or enter a short-lived code, and confirm the digits on both screens.\n\nIf the invitation won’t open, avoid isolated guest Wi-Fi and check that your private-network firewall allows Transferio. Do not disable the firewall.", "How Transferio works", MessageBoxButton.OK, MessageBoxImage.Information);
    private void Preview_Click(object sender, RoutedEventArgs e) { if (!closing) new ShellWindow { Owner = this }.ShowDialog(); }

    private void Workspace_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateWorkspaceLayout();
    private void UpdateWorkspaceLayout()
    {
        if (Hero is null || PairCard is null) return;
        bool small = ActualWidth < 800;
        bool sharing = server is not null || (identity is not null && !rememberedEnrollment);
        bool columns = !small && !sharing;
        Hero.Visibility = Visible(!sharing && (!small || !rememberedEnrollment));
        Art.Visibility = Visible(!small);
        HeroTitle.FontSize = small ? 31 : 44;
        LeadCol.Width = columns ? new GridLength(0.95, GridUnitType.Star) : new GridLength(1, GridUnitType.Star);
        CardCol.Width = columns ? new GridLength(1.05, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(PairCard, columns || sharing || rememberedEnrollment ? 0 : 1);
        Grid.SetColumn(PairCard, columns ? 1 : 0);
        HelpButton.Content = ActualWidth < 540 ? "?" : "How it works";
        HistoryButton.Content = ActualWidth < 440 ? "↺" : "History";
    }

    private async void Prepare_Click(object sender, RoutedEventArgs e) => await Act(async () =>
    {
        var network = selected;
        if (network is null || server is not null) return;
        if (!await PrivateLan.IsStillPrivateAsync(network, lifetime.Token))
        {
            Feedback.Text = "This network is no longer eligible. Choose Check again.";
            return;
        }
        var next = await Task.Run(() => TrustIdentity.OpenOrCreate(network), lifetime.Token);
        ApplyPreparedIdentity(next,false);
        Feedback.Text = "Certificate ready. Finish the one-time phone setup below. Nothing is listening.";
    }, "Could not prepare this identity. If it is expired or damaged, first remove the old root on your phone, then forget the stored identity.");

    private void ConnectionDetails_Click(object sender, RoutedEventArgs e)
    {
        if (busy || closing || server is not null || !rememberedEnrollment) return;
        showNetworkDetails = !showNetworkDetails;
        Render();
    }

    private async void ReviewPhoneSetup_Click(object sender, RoutedEventArgs e) => await Act(() =>
    {
        if (selected is not { } network || identity is null || server is not null) return Task.CompletedTask;
        rememberedEnrollment = false;
        Trusted.IsChecked = false;
        PhoneEnrollment.Forget(network);
        Feedback.Text = "Review or repeat phone setup. This did not change any phone certificate or Windows trust setting.";
        return Task.CompletedTask;
    }, "Could not clear the remembered setup. Verify the phone again; the previous acknowledgement may remain for next launch.");

    private async void Export_Click(object sender, RoutedEventArgs e) => await Act(() =>
    {
        if (identity is null) return Task.CompletedTask;
        var dialog = new SaveFileDialog
        {
            Title = "Export the public root only (choose a new file)",
            FileName = "Transferio-root.cer", Filter = "Public DER certificate (*.cer)|*.cer",
            DefaultExt = ".cer", AddExtension = true, OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return Task.CompletedTask;
        identity.ExportPublicRoot(dialog.FileName);
        Feedback.Text = "Public root exported. Deliver this file over an independent trusted channel; never send a private key.";
        return Task.CompletedTask;
    }, "Could not export the public root. Choose a new file name in a writable folder; existing files are never overwritten.");

    private async void Forget_Click(object sender, RoutedEventArgs e) => await Act(() =>
    {
        var network = selected;
        if (network is null || server is not null) return Task.CompletedTask;
        if (MessageBox.Show(this, "Forget the saved PC identity for the selected adapter and address? This does NOT remove the trusted root on your phone. Remove the old phone root manually; a new identity needs verification again.", "Forget this identity?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return Task.CompletedTask;
        TrustIdentity.Forget(network);
        ClearIdentity();
        Feedback.Text = "The PC no longer retains this identity. Remove the old root certificate from your phone.";
        return Task.CompletedTask;
    }, "Could not forget the saved identity. No phone trust settings were changed.");

    private async void Start_Click(object sender, RoutedEventArgs e) => await Act(async () =>
    {
        var network = selected;
        var currentIdentity = identity;
        if (network is null || currentIdentity is null || server is not null || (!rememberedEnrollment && Trusted.IsChecked != true)) return;
        if (currentIdentity.ExpiresUtc <= DateTimeOffset.UtcNow)
        {
            Feedback.Text = "The certificate expired. Remove its root from your phone, then forget the stored identity and prepare a new one.";
            return;
        }
        if (!await PrivateLan.IsStillPrivateAsync(network, lifetime.Token))
        {
            Feedback.Text = "Private-network status changed. Choose Check again before continuing.";
            return;
        }
        if (rememberedEnrollment && !await Task.Run(() => PhoneEnrollment.IsRemembered(network,currentIdentity),lifetime.Token))
        {
            rememberedEnrollment = false;
            Trusted.IsChecked = false;
            Feedback.Text = "The remembered setup changed. Verify the current phone certificate again.";
            return;
        }
        if (!rememberedEnrollment)
        {
            try
            {
                await Task.Run(() => PhoneEnrollment.Remember(network,currentIdentity),lifetime.Token);
                rememberedEnrollment = true;
            }
            catch (InvalidOperationException)
            {
                rememberedEnrollment = false;
                Trusted.IsChecked = false;
                Feedback.Text = "The stored PC identity changed. Check again and verify its current fingerprint.";
                return;
            }
            catch (OperationCanceledException) when(lifetime.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                Feedback.Text = "Phone trust was confirmed for this invitation, but it could not be remembered for next time.";
            }
        }
        var running = await PairingServer.StartAsync(network.Address, currentIdentity.ServerCertificate,
                                              ct => currentIdentity.ExpiresUtc > DateTimeOffset.UtcNow
                           ? PrivateLan.IsStillPrivateAsync(network, ct)
                           : Task.FromResult(false),
                       lifetime.Token, allowedPeer: network.ContainsPeer);
        PresentInvitation(running);
    }, "Could not start secure pairing. Check the selected private adapter, certificate and pairing port. Transferio does not change your firewall.");

    internal void PresentInvitation(PairingServer running)
    {
        server = running;
        desktopConfirmed = false;
        recordedText.Clear();
        observedTextEpochs.Clear();
        ResetManualControls();
        IssueManualCode();
        ResetAutoHistory();
        ApplyAutoAccept();
        timer.Start();
        Render();
    }

    internal async Task StopSession()
    {
        timer.Stop();
        var running = server;
        server = null;
        desktopConfirmed = false;
        ClearInvite();
        ResetManualControls();
        ResetAutoHistory();
        Code.Clear();
        fileRows.Clear();
        Transcript.Clear();
        shownPhase = null;
        if (running is not null)
        {
            CaptureCompletedFiles(running, force: true);
            try { await running.DisposeAsync(); }
            finally
            {
                CaptureCompletedFiles(running, force: true);
                await pendingHistory;
            }
        }
        else
        {
            CaptureCompletedFiles(null, force: true);
            await pendingHistory;
        }
    }

    private async void Stop_Click(object sender, RoutedEventArgs e) => await Act(async () =>
    {
        await StopSession();
        Feedback.Text = "Disconnected. Your phone's trust and this PC's identity are unchanged.";
    }, "Could not stop the listener cleanly. Close Transferio to end the session.");

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (server is null || busy || closing || string.IsNullOrEmpty(Code.Text)) return;
        desktopConfirmed = server.ConfirmDesktop(Code.Text);
        Feedback.Text = desktopConfirmed ? "PC confirmed. Both devices must confirm before sending." : "Verification failed or expired. Disconnect and start again.";
        Render();
    }

    private void Send_Click(object sender, RoutedEventArgs e)
    {
        if (server is null || closing || busy) return;
        var text = Draft.Text;
        if (string.IsNullOrWhiteSpace(text)) { Feedback.Text = "Enter the message you want to send."; return; }
        if (server.SendFromDesktop(text)) { Draft.Clear(); Feedback.Text = "Queued for the verified phone."; }
        else Feedback.Text = "Could not send. Check both confirmations and the 8,000-character / 128-message limits.";
        Render();
    }

    private void ClearInvite()
    {
        shownInvite = null;
        InviteQr.Source = null;
        InviteAddress.Clear();
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private void Render()
    {
        if (PhaseLabel is null) return;
        var snap = server?.GetSnapshot();
        var phase = snap?.Phase ?? "Idle";
        var idle = server is null;
        bool live = !closing && !busy;
        var network = selected;
        Find.IsEnabled = live && idle;
        UseOnline.IsEnabled = live;
        UseDirectOffline.IsEnabled = live;
        NetworkSettings.IsEnabled = live && idle;
        NetworkPanel.Visibility = Visible(idle && (!rememberedEnrollment || showNetworkDetails));
        Prepare.Visibility = Visible(network is not null && identity is null && !identityLoadFailed);
        Forget.Visibility = Visible(network is not null && (identity is not null || identityLoadFailed));
        SessionActions.Visibility = Visible(!idle || Draft.Text.Length != 0);
        CardTitle.Text = phase == "Ready" ? "Share with your phone" : phase == "Verify" ? "Verify your connection" : "Pair your devices";
        UpdateWorkspaceLayout();
        Addresses.IsEnabled = live && idle;
        Prepare.IsEnabled = live && idle && network is not null && identity is null && !identityLoadFailed;
        Forget.IsEnabled = live && idle && network is not null && (identity is not null || identityLoadFailed);
        TrustPanel.Visibility = Visible(identity is not null && idle && !rememberedEnrollment);
        RememberedPanel.Visibility = Visible(identity is not null && idle && rememberedEnrollment);
        RememberedActions.Visibility = RememberedPanel.Visibility;
        ConnectionDetails.Content = showNetworkDetails ? "Hide connection details" : "Connection details";
        ConnectionDetails.IsEnabled = live && idle;
        ReviewPhoneSetup.IsEnabled = live && idle;
        Start.Visibility = Visible(identity is not null && idle);
        Trusted.IsEnabled = live && idle;
        Start.IsEnabled = live && idle && identity is not null && identity.ExpiresUtc > DateTimeOffset.UtcNow && (rememberedEnrollment || Trusted.IsChecked == true);
        Export.IsEnabled = live && idle;
        Stop.IsEnabled = live && !idle;
        StartOver.IsEnabled = live && (!idle || Draft.Text.Length != 0);
        InvitePanel.Visibility = Visible(phase == "Waiting");
        VerifyPanel.Visibility = Visible(phase == "Verify");
        MessagePanel.Visibility = Visible(phase == "Ready");
        if (phase == "Waiting" && server is not null && shownInvite != server.InviteUri)
        {
            shownInvite = server.InviteUri;
            InviteAddress.Text = shownInvite.AbsoluteUri;
            try { InviteQr.Source = LocalQr(shownInvite.AbsoluteUri); }
            catch (Exception) { InviteQr.Source = null; Feedback.Text = "QR could not be rendered. Use the complete private invitation URL instead."; }
        }
        else if (phase != "Waiting" && shownInvite is not null) ClearInvite();
        RenderInvitationControls(phase == "Waiting", live);
        var code = phase == "Verify" ? snap?.Code ?? "" : "";
        if (Code.Text != code) Code.Text = code;
        Confirm.IsEnabled = live && phase == "Verify" && !desktopConfirmed && code.Length > 0;
        Send.IsEnabled = live && phase == "Ready";
        if (phase == "Ready" && snap is not null)
        {
            RenderText(snap);
        }
        else if (phase != "Ready" && Transcript.Text.Length != 0) Transcript.Clear();
        RefreshFiles(phase == "Ready");
        if (shownPhase == phase) return;
        if (phase == "Ready") ApplyAutoAccept();
        shownPhase = phase;
        PhaseLabel.Text = phase switch
        {
            "Waiting" => "Waiting for a phone. Keep this window open.",
            "Verify" => "Phone claimed the invitation. Compare the digits.",
            "Ready" => "Both devices verified. You can send text or share files.",
            "Expired" => "The invitation expired. Disconnect and start a new invitation.",
            "Stopped" => "The listener stopped or the network changed. Disconnect and check the private adapter.",
            "Idle" => "Connect both devices to the same private Wi-Fi or Ethernet network.",
            _ => "Connection not ready. Disconnect before trying again."
        };
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || mayClose) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        IsEnabled = false;
        lifetime.Cancel();
        await System.Windows.Threading.Dispatcher.Yield();
        await gate.WaitAsync();
        try { await StopSession(); await pendingHistory; }
        catch (Exception) { /* The listener also stops on process exit. */ }
        finally { identity?.Dispose(); lifetime.Dispose(); gate.Release(); mayClose = true; Close(); }
    }
}
