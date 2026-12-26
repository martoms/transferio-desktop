using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Runtime.CompilerServices;
[assembly: InternalsVisibleTo("Transferio.TrustChecks")]
[assembly: InternalsVisibleTo("Transferio")]

namespace Transferio.Trust;

public sealed record LanEndpoint(Guid AdapterId, int InterfaceIndex, string DisplayName, IPAddress Address, int PrefixLength)
{
    public Guid ProfileId { get; init; }

    public bool ContainsPeer(IPAddress peer)
    {
        if (peer.IsIPv4MappedToIPv6) peer = peer.MapToIPv4();
        if (!PrivateLan.IsPrivateV4(Address) || !PrivateLan.IsPrivateV4(peer) || peer.Equals(Address) || PrefixLength is < 1 or > 30) return false;
        var a = Address.GetAddressBytes(); var b = peer.GetAddressBytes();
        var anyHostBit = false; var allHostBits = true;
        for (int i=0; i<4; ++i) {
            int count = Math.Clamp(PrefixLength - 8*i, 0, 8);
            int mask = (255 << (8-count)) & 255;
            if ((a[i] & mask) != (b[i] & mask)) return false;
            int host = ~mask & 255;
            anyHostBit |= (b[i] & host) != 0; allHostBits &= (b[i] & host) == host;
        }
        return anyHostBit && !allHostBits;
    }
}

public static class PrivateLan
{
    public static bool IsPrivateV4(IPAddress value) {
        if (value.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = value.GetAddressBytes();
        return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168;
    }

    public static async Task<IReadOnlyList<LanEndpoint>> DiscoverAsync(CancellationToken token = default) =>
        (await InspectAsync(token).ConfigureAwait(false)).Endpoints;

    // Reasons are local UI diagnostics only. A blocked adapter is NEVER a selectable endpoint.
    public static Task<LanDiscovery> InspectAsync(CancellationToken token = default) =>
        Task.Run(() => {
            token.ThrowIfCancellationRequested();
            if (!OperatingSystem.IsWindows()) return new LanDiscovery([], [LanIssue.ProfileUnavailable]);
            try { return DiscoverWindows(token); }
            catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
            { return new LanDiscovery([], [LanIssue.ProfileUnavailable]); }
        }, token);

    public static async Task<bool> IsStillPrivateAsync(LanEndpoint selected, CancellationToken token = default) {
        if (selected.ProfileId == Guid.Empty) return false;
        return (await DiscoverAsync(token).ConfigureAwait(false)).Any(x => x.AdapterId == selected.AdapterId && x.InterfaceIndex == selected.InterfaceIndex &&
            x.ProfileId == selected.ProfileId && x.Address.Equals(selected.Address) && x.PrefixLength == selected.PrefixLength);
    }

    // All linked network profiles must name the same private network; ambiguous/unknown is not private.
    internal static bool EligibleProfile(IReadOnlyList<(Guid Id,int Category)> profiles) =>
        profiles.Count > 0 && profiles.All(p => p.Category == 1 && p.Id != Guid.Empty && p.Id == profiles[0].Id);

    [SupportedOSPlatform("windows")]
    private static LanDiscovery DiscoverWindows(CancellationToken token) {
        var profiles = WindowsProfiles.Read(token);
        var endpoints = new List<LanEndpoint>();
        var issues = new HashSet<LanIssue>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces()) {
            token.ThrowIfCancellationRequested();
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType is not (NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT)) continue;
            try {
                var ip = adapter.GetIPProperties(); var index = ip.GetIPv4Properties()?.Index;
                if (!Guid.TryParse(adapter.Id, out var id) || index is null) { issues.Add(LanIssue.NoPrivateIPv4); continue; }
                if (!IsPhysical(index.Value,id)) continue;
                profiles.TryGetValue(id, out var matches);
                if (!EligibleProfile(matches ?? [])) {
                    issues.Add(ClassifyBlockedProfile(matches ?? []));
                    continue;
                }
                var count = endpoints.Count;
                foreach (var unicast in ip.UnicastAddresses) {
                    if (!IsPrivateV4(unicast.Address) || unicast.PrefixLength is < 1 or > 30 ||
                        unicast.DuplicateAddressDetectionState != DuplicateAddressDetectionState.Preferred) continue;
                    endpoints.Add(new(id,index.Value,adapter.Name,unicast.Address,unicast.PrefixLength) { ProfileId = matches![0].Id });
                }
                if (count == endpoints.Count) issues.Add(LanIssue.NoPrivateIPv4);
            } catch (NetworkInformationException) { issues.Add(LanIssue.ProfileUnavailable); }
        }
        var unique = endpoints.Where(x => endpoints.Count(e => e.Address.Equals(x.Address)) == 1)
            .OrderBy(x=>x.InterfaceIndex).ThenBy(x=>x.Address.ToString()).ToArray();
        if (unique.Length != endpoints.Count) issues.Add(LanIssue.DuplicateAddress);
        if (unique.Length == 0 && issues.Count == 0) issues.Add(LanIssue.NoPhysicalConnection);
        return new LanDiscovery(unique, issues.ToArray());
    }

    internal static LanIssue ClassifyBlockedProfile(IReadOnlyList<(Guid Id,int Category)> rows) =>
        rows.Count != 0 && rows.All(p => p.Category == 0) ? LanIssue.PublicNetwork :
        rows.Count != 0 && rows.All(p => p.Category == 2) ? LanIssue.ManagedNetwork : LanIssue.ProfileUnavailable;

    // MIB_IF_ROW2 prefix, followed by an oversized reserved tail for the native counters.
    // Windows SDK netioapi.h: IF_MAX_STRING_SIZE=256, IF_MAX_PHYS_ADDRESS_LENGTH=32.
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private unsafe struct IfRow {
        public ulong Luid; public uint Index; public Guid Id;
        public fixed char Alias[257]; public fixed char Description[257];
        public uint PhysicalAddressLength; public fixed byte PhysicalAddress[32]; public fixed byte PermanentAddress[32];
        public uint Mtu, Type, TunnelType, MediaType, PhysicalMediumType, AccessType, DirectionType;
        public byte Flags;
        public fixed byte Tail[2048];
    }
    [DllImport("iphlpapi.dll", ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetIfEntry2(ref IfRow row);
    private static bool IsPhysical(int index,Guid id) {
        var row = new IfRow { Index=(uint)index };
        return GetIfEntry2(ref row) == 0 && row.Id == id && row.TunnelType == 0 &&
            PhysicalFlags(row.Flags, row.Type);
    }

    // ConnectorPresent refers to a physical connector, not whether wireless is connected.
    // Keep requiring a hardware, non-filter interface. Ethernet still requires the connector.
    internal static bool PhysicalFlags(byte flags, uint type) {
        const int hardware = 1, filter = 2, connector = 4;
        return (flags & (hardware | filter)) == hardware && (type == 71 || (flags & connector) != 0);
    }
}
