using System.Security.Cryptography;
using System.Text;

namespace Transferio.Pairing;

public sealed record DemoMessage(string Sender, string Text);
public sealed record PairingSnapshot(string Phase, string? Code, IReadOnlyList<DemoMessage> Messages);

internal sealed class PairingSession(TimeProvider clock, DateTimeOffset certificateExpiresAt)
{
    private readonly object gate = new();
    private static readonly TimeSpan InviteLifetime = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan VerificationLifetime = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ReadyLifetime = TimeSpan.FromMinutes(15);
    private DateTimeOffset deadline = clock.GetUtcNow() + InviteLifetime;
    private string? invite = RandomToken(), session, code;
    private bool desktopConfirmed, phoneConfirmed;
    private string phase = "Waiting";
    private readonly List<DemoMessage> messages = [];
    private readonly Dictionary<Guid, string> phoneRequests = [];

    public string InviteToken => invite ?? throw new InvalidOperationException("Invitation unavailable.");

    private static string RandomToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static bool Matches(string? expected, string? supplied) =>
        expected is not null && supplied?.Length == expected.Length &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(supplied));

    private void Refresh()
    {
        var now = clock.GetUtcNow();
        if (phase != "Expired" && phase != "Stopped" && (now >= deadline || now >= certificateExpiresAt)) Clear("Expired");
    }

    private void Clear(string newPhase)
    {
        phase = newPhase;
        invite = session = code = null;
        messages.Clear();
        phoneRequests.Clear();
        desktopConfirmed = phoneConfirmed = false;
    }

    public void Stop() { lock (gate) { Refresh(); if (phase != "Expired") Clear("Stopped"); } }

    public string? Claim(string? token)
    {
        lock (gate)
        {
            Refresh();
            if (phase != "Waiting" || !Matches(invite, token)) return null;
            invite = null;
            session = RandomToken();
            code = RandomNumberGenerator.GetInt32(100_000_000).ToString("D8", System.Globalization.CultureInfo.InvariantCulture);
            phase = "Verify";
            deadline = clock.GetUtcNow() + VerificationLifetime;
            return session;
        }
    }

    private PairingSnapshot Snapshot() =>
        new(phase, phase == "Verify" ? code : null, messages.ToArray());

    public PairingSnapshot DesktopSnapshot()
    {
        lock (gate) { Refresh(); return Snapshot(); }
    }

    public PairingSnapshot? PhoneSnapshot(string? credential)
    {
        lock (gate) { Refresh(); return Matches(session, credential) ? Snapshot() : null; }
    }

    public bool ConfirmDesktop(string? typedCode) => Confirm(true, null, typedCode);
    public bool ConfirmPhone(string? credential, string? typedCode) => Confirm(false, credential, typedCode);

    private bool Confirm(bool desktop, string? credential, string? typedCode)
    {
        lock (gate)
        {
            Refresh();
            if (phase != "Verify" || (!desktop && !Matches(session, credential)) || !Matches(code, typedCode))
                return false;
            if (desktop) desktopConfirmed = true;
            else phoneConfirmed = true;
            if (desktopConfirmed && phoneConfirmed)
            {
                code = null;
                phase = "Ready";
                deadline = clock.GetUtcNow() + ReadyLifetime;
            }
            return true;
        }
    }

    public bool SendFromDesktop(string? text)
    {
        lock (gate) { Refresh(); return Add("PC", text); }
    }

    public bool SendFromPhone(string? credential, Guid id, string? text)
    {
        lock (gate)
        {
            Refresh();
            if (phase != "Ready" || !Matches(session, credential) || id == Guid.Empty) return false;
            if (phoneRequests.TryGetValue(id, out var existing)) return existing == text;
            if (!Add("Phone", text)) return false;
            phoneRequests.Add(id, text!);
            return true;
        }
    }

    private bool Add(string sender, string? text)
    {
        if (phase != "Ready" || string.IsNullOrWhiteSpace(text) || text.Length > 240 || messages.Count >= 24) return false;
        messages.Add(new(sender, text));
        return true;
    }
}