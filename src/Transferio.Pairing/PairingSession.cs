using System.Security.Cryptography;
using System.Text;

namespace Transferio.Pairing;

public sealed record DemoMessage(string Sender, string Text)
{
    public Guid Id { get; init; }
    public bool Delivered { get; init; }
    // Timestamp at local service acceptance; Delivered is separate and requires the receiving peer's acknowledgement.
    public DateTimeOffset ReceivedAt { get; init; }
}

public sealed record PairingSnapshot(string Phase, string? Code, IReadOnlyList<DemoMessage> Messages);

internal sealed class PairingSession(TimeProvider clock, DateTimeOffset certificateExpiresAt)
{
    private const int MaxMessages = 128;
    internal const int MaxMessageLength = 8_000;
    private const int MaxTextInSession = 256_000;
    private readonly object gate = new();
    private static readonly TimeSpan InviteLifetime = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan VerificationLifetime = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ReadyLifetime = TimeSpan.FromMinutes(15);
    private DateTimeOffset deadline = clock.GetUtcNow() + InviteLifetime;
    private string? invite = RandomToken(), session, code;
    private bool desktopConfirmed, phoneConfirmed;
    private string phase = "Waiting";
    private readonly List<DemoMessage> messages = [];
    private readonly Dictionary<Guid, int> messageIndices = [];
    private int textInSession;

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
        messageIndices.Clear();
        textInSession = 0;
        desktopConfirmed = phoneConfirmed = false;
    }

    public void Stop() { lock (gate) { Refresh(); if (phase != "Expired") Clear("Stopped"); } }

    public bool DisconnectPhone(string? credential)
    {
        lock (gate)
        {
            Refresh();
            if (!Matches(session, credential)) return false;
            Clear("Stopped");
            return true;
        }
    }

    public bool KeepActive(string? credential)
    {
        lock (gate)
        {
            Refresh();
            if (phase != "Ready" || !Matches(session, credential)) return false;
            deadline = clock.GetUtcNow() + ReadyLifetime;
            return true;
        }
    }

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

    private PairingSnapshot Snapshot() => new(phase, phase == "Verify" ? code : null, messages.ToArray());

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
        lock (gate) { Refresh(); return Add("PC", Guid.NewGuid(), text); }
    }

    public bool SendFromPhone(string? credential, Guid id, string? text)
    {
        lock (gate)
        {
            Refresh();
            return Matches(session, credential) && Add("Phone", id, text);
        }
    }

    private bool Add(string sender, Guid id, string? text)
    {
        if (phase != "Ready" || id == Guid.Empty || string.IsNullOrWhiteSpace(text) || text.Length > MaxMessageLength) return false;
        if (messageIndices.TryGetValue(id, out var existing))
            return messages[existing].Sender == sender && messages[existing].Text == text;
        if (messages.Count >= MaxMessages || textInSession + text.Length > MaxTextInSession) return false;
        var now = clock.GetUtcNow();
        messageIndices.Add(id, messages.Count);
        messages.Add(new(sender, text) { Id = id, ReceivedAt = now });
        textInSession += text.Length;
        deadline = now + ReadyLifetime;
        return true;
    }

    public bool AcknowledgeFromDesktop(IReadOnlyList<Guid>? ids)
    {
        lock (gate) { Refresh(); return Acknowledge("Phone", ids); }
    }

    public bool AcknowledgeFromPhone(string? credential, IReadOnlyList<Guid>? ids)
    {
        lock (gate)
        {
            Refresh();
            return Matches(session, credential) && Acknowledge("PC", ids);
        }
    }

    private bool Acknowledge(string sentBy, IReadOnlyList<Guid>? ids)
    {
        if (phase != "Ready" || ids is null || ids.Count is < 1 or > MaxMessages) return false;
        // A bad item invalidates the entire batch; no partial acknowledgement.
        foreach (var id in ids)
            if (!messageIndices.TryGetValue(id, out int index) || messages[index].Sender != sentBy) return false;
        foreach (var id in ids)
        {
            var index = messageIndices[id];
            if (!messages[index].Delivered) messages[index] = messages[index] with { Delivered = true };
        }
        return true;
    }
}
