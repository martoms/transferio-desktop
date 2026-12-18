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

    private void Selected_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || Fingerprint is null) return;
        identity?.Dispose();
        identity = null;
        ClearTrust();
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

    private async void Find_Click(object sender, RoutedEventArgs e) => await Act(async () =>
    {
        if (server is not null) return;
        Addresses.ItemsSource = null;
        var items = await PrivateLan.DiscoverAsync(lifetime.Token);
        Addresses.ItemsSource = items.Select(x => new Choice(x)).ToList();
        Addresses.SelectedIndex = -1;
        Feedback.Text = items.Count == 0
            ? "No eligible private Wi-Fi or Ethernet interface was found. Check your connection; Transferio does not change network profiles."
            : "Choose the private adapter that connects this PC and your phone.";
    }, "Private network information is unavailable. No invitation was started.");

    private async void Prepare_Click(object sender, RoutedEventArgs e) => await Act(async () =>
    {
        var network = selected;
        if (network is null || server is not null) return;
        if (!await PrivateLan.IsStillPrivateAsync(network, lifetime.Token))
        {
            Feedback.Text = "This network is no longer eligible. Choose Find private networks again.";
            return;
        }
        var next = await Task.Run(() => TrustIdentity.OpenOrCreate(network), lifetime.Token);
        identity?.Dispose();
        identity = next;
        Trusted.IsChecked = false;
        RootLabelBox.Text = identity.RootLabel;
        Fingerprint.Text = identity.RootFingerprint;
        Validity.Text = $"For {network.Address}; expires {identity.ExpiresUtc.ToLocalTime():yyyy-MM-dd HH:mm zzz}. The root signing key is not retained.";
        Feedback.Text = "Identity ready. No network listener or device trust has been enabled.";
    }, "Could not prepare this identity. If it is expired or damaged, first remove the old root on your phone, then use Forget stored identity and prepare a new one.");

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
        identity?.Dispose();
        identity = null;
        ClearTrust();
        TrustIdentity.Forget(network);
        Feedback.Text = "The PC no longer retains this identity. Remove the old root certificate from your phone.";
        return Task.CompletedTask;
    }, "Could not forget the saved identity. No phone trust settings were changed.");

    private async void Start_Click(object sender, RoutedEventArgs e) => await Act(async () =>
    {
        var network = selected;
        var currentIdentity = identity;
        if (network is null || currentIdentity is null || server is not null || Trusted.IsChecked != true) return;
        if (currentIdentity.ExpiresUtc <= DateTimeOffset.UtcNow)
        {
            Feedback.Text = "The certificate expired. Remove its root from your phone, then forget the stored identity and prepare a new one.";
            return;
        }
        if (!await PrivateLan.IsStillPrivateAsync(network, lifetime.Token))
        {
            Feedback.Text = "Private-network status changed. Refresh networks before continuing.";
            return;
        }
        server = await PairingServer.StartAsync(network.Address, currentIdentity.ServerCertificate,
                                              ct => currentIdentity.ExpiresUtc > DateTimeOffset.UtcNow
                           ? PrivateLan.IsStillPrivateAsync(network, ct)
                           : Task.FromResult(false),
                       lifetime.Token, allowedPeer: network.ContainsPeer);
        desktopConfirmed = false;
        recordedText.Clear();
        observedTextEpochs.Clear();
        ResetManualControls();
        ResetAutoHistory();
        ApplyAutoAccept();
        timer.Start();
    }, "Could not start secure pairing. Check the selected private adapter, the certificate validity and whether another session already uses the pairing port. Transferio does not change your firewall.");

    private async Task StopSession()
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
        Addresses.IsEnabled = live && idle;
        Prepare.IsEnabled = live && idle && network is not null;
        Forget.IsEnabled = live && idle && network is not null;
        TrustPanel.Visibility = Visible(identity is not null);
        Trusted.IsEnabled = live && idle;
        Start.IsEnabled = live && idle && identity is not null && identity.ExpiresUtc > DateTimeOffset.UtcNow && Trusted.IsChecked == true;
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
            "Idle" => "Pairing stopped. No phone connection is open.",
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
