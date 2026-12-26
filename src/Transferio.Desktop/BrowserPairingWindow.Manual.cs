using System.Windows;

namespace Transferio.Desktop;

public partial class BrowserPairingWindow
{
    private bool manualRequested, manualDisabled, inviteExtended;
    private DateTimeOffset? manualExpiry;

    private static string Countdown(DateTimeOffset? expiresAt)
    {
        if (expiresAt is null) return "0:00";
        int seconds = (int)Math.Clamp(Math.Ceiling((expiresAt.Value - DateTimeOffset.UtcNow).TotalSeconds), 0, 360);
        return $"{seconds / 60}:{seconds % 60:00}";
    }

    private void ResetManualControls()
    {
        manualRequested = manualDisabled = inviteExtended = false;
        manualExpiry = null;
        ManualAddress.Clear();
        ManualCode.Clear();
        ManualClock.Text = InvitationClock.Text = "";
        ManualStatus.Text = "No entry code has been issued.";
        ManualSecret.Visibility = Visibility.Collapsed;
    }

    private void RenderInvitationControls(bool waiting, bool controlsEnabled)
    {
        if (ManualAddress is null) return;
        var active = server;
        if (!waiting || active is null)
        {
            if (ManualCode.Text.Length != 0) ManualCode.Clear();
            if (ManualAddress.Text.Length != 0) ManualAddress.Clear();
            ManualSecret.Visibility = Visibility.Collapsed;
            return;
        }

        Put(ManualAddress, active.InvitationAddress.AbsoluteUri);
        var inviteEnd = active.GetInviteExpiresAt();
        var status = active.GetManualInvite();
        if (status.ExpiresAt is { } codeEnd) manualExpiry = codeEnd;
        bool codeShown = !manualDisabled && status.Enabled && status.Code is { Length: 8 };
        string clock = $"QR invitation expires in {Countdown(inviteEnd)}.";
        if (InvitationClock.Text != clock) InvitationClock.Text = clock;
        CopyManualAddress.IsEnabled = controlsEnabled;
        ExtendInvitation.IsEnabled = controlsEnabled && !inviteExtended && inviteEnd > DateTimeOffset.UtcNow;
        GenerateManualCode.IsEnabled = controlsEnabled && !manualRequested && !codeShown &&
            status.AttemptsRemaining > 0 && inviteEnd > DateTimeOffset.UtcNow;
        DisableManualCode.IsEnabled = controlsEnabled && codeShown;
        GenerateManualCode.Visibility = Visible(!manualRequested && !codeShown);
        DisableManualCode.Visibility = Visible(codeShown);
        ManualSecret.Visibility = Visible(codeShown);
        Put(ManualCode, codeShown ? status.Code! : "");
        var manualClock = codeShown ? $"Expires in {Countdown(status.ExpiresAt)} · {status.AttemptsRemaining} attempts left" : "";
        if (ManualClock.Text != manualClock) ManualClock.Text = manualClock;
        string message = codeShown ? "Enter this private code on the phone." :
            manualDisabled ? "The entry code is off. The QR invitation is separate." :
            status.AttemptsRemaining <= 0 ? "Too many incorrect codes. Use the QR invitation or start a new one." :
            manualRequested && manualExpiry <= DateTimeOffset.UtcNow ? "The entry code expired. Use the QR invitation or start a new one." :
            manualRequested ? "No active entry code. Use the QR invitation or start a new one." :
            "No entry code has been issued.";
        if (ManualStatus.Text != message) ManualStatus.Text = message;
    }

    private static void Put(System.Windows.Controls.TextBox box, string value)
    {
        if (box.Text != value) box.Text = value; // preserve selection across countdown ticks.
    }

    private void GenerateManualCode_Click(object sender, RoutedEventArgs e)
    {
        if (!GenerateManualCode.IsEnabled) return;
        IssueManualCode();
        Render();
    }

    private void IssueManualCode()
    {
        if (server is null || manualRequested) return;
        manualRequested = true;
        var status = server.EnableManualInvite();
        manualExpiry = status.ExpiresAt;
        if (!status.Enabled)
            Feedback.Text = "There is not enough time to issue a code. Use the QR invitation or start a new one.";
    }

    private void DisableManualCode_Click(object sender, RoutedEventArgs e)
    {
        if (!DisableManualCode.IsEnabled || server is null) return;
        server.DisableManualInvite();
        manualDisabled = true;
        ManualCode.Clear();
        Render();
    }

    private void CopyManualAddress_Click(object sender, RoutedEventArgs e)
    {
        if (!CopyManualAddress.IsEnabled || server is null || server.GetSnapshot().Phase != "Waiting") return;
        try { Clipboard.SetText(server.InvitationAddress.AbsoluteUri); Feedback.Text = "Copied only the HTTPS address, not the entry code."; }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Feedback.Text = "Clipboard is unavailable. Select and copy the address yourself.";
        }
    }

    private void ExtendInvitation_Click(object sender, RoutedEventArgs e)
    {
        if (!ExtendInvitation.IsEnabled || server is null || inviteExtended) return;
        inviteExtended = server.ExtendInvite();
        Feedback.Text = inviteExtended
            ? "The QR invitation has more time. This does not extend or re-enable an entry code."
            : "The current invitation could not be extended.";
        Render();
    }
}
