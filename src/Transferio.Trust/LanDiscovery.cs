namespace Transferio.Trust;

public enum LanIssue { PublicNetwork, ManagedNetwork, ProfileUnavailable, NoPrivateIPv4, DuplicateAddress, NoPhysicalConnection }

public sealed record LanDiscovery(IReadOnlyList<LanEndpoint> Endpoints, IReadOnlyList<LanIssue> Issues)
{
    public string Guidance => Endpoints.Count > 1 ? "Choose the connection shared by your PC and phone." :
        Endpoints.Count == 1 ? "Private connection found. Set up your phone once, or show a pairing code for a phone already set up." :
        Issues.Contains(LanIssue.PublicNetwork) ? "Windows marks your network as Public. On a trusted home network only, open its Windows properties and select Private, then check again. On shared or guest Wi-Fi, leave it Public and switch networks." :
        Issues.Contains(LanIssue.ManagedNetwork) ? "This connection is managed by your organization. Use a trusted private network or ask your administrator. Do not change company policy." :
        Issues.Contains(LanIssue.ProfileUnavailable) ? "Windows could not confirm a private network profile. Check the active network in Settings, then check again. Nothing is listening." :
        Issues.Contains(LanIssue.DuplicateAddress) ? "Two adapters share the same address. Choose a network with a unique local address, then check again." :
        Issues.Contains(LanIssue.NoPrivateIPv4) ? "No usable private IPv4 address was found. Connect the PC and phone to the same trusted router, then check again." :
        "No connected Wi-Fi or Ethernet adapter was found. Connect to the same trusted network as your phone, then check again.";
}
