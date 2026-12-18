using System.Runtime.InteropServices;
using System.Runtime.Versioning;
namespace Transferio.Trust;

// Imported prefix of the read-only interfaces in Windows SDK netlistmgr.idl.
// Unused members retain their vtable positions. No profile or network is modified.
[SupportedOSPlatform("windows")]
internal static class WindowsProfiles
{
    [ComImport, Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IManager { void Slot1(); void Slot2(); IConnections GetNetworkConnections(); }
    [ComImport, Guid("DCB00006-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IConnections {
        void Slot1();
        [PreserveSig] int Next(uint count, [MarshalAs(UnmanagedType.Interface)] out IConnection? connection, out uint fetched);
    }
    [ComImport, Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IConnection { INetwork GetNetwork(); void Slot2(); [return:MarshalAs(UnmanagedType.VariantBool)] bool IsConnected(); void Slot4(); void Slot5(); Guid GetAdapterId(); }
    [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetwork {
        void Slot1(); void Slot2(); void Slot3(); void Slot4(); Guid GetNetworkId();
        void Slot6(); void Slot7(); void Slot8(); void Slot9(); void Slot10(); void Slot11(); int GetCategory();
    }
    private static void Release(object? obj) { if (obj != null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj); }

    internal static Dictionary<Guid,List<(Guid Id,int Category)>> Read(CancellationToken ct) {
        var state = new Dictionary<Guid,List<(Guid,int)>>();
        var cls = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"),true)!;
        var manager = (IManager)Activator.CreateInstance(cls)!;
        IConnections? iterator=null;
        try {
            iterator = manager.GetNetworkConnections();
            while (true) {
                ct.ThrowIfCancellationRequested();
                var hr=iterator.Next(1,out var connection,out var fetched);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                if (fetched == 0 || connection is null) break;
                INetwork? network=null;
                try {
                    if (!connection.IsConnected()) continue;
                    var adapter=connection.GetAdapterId(); network=connection.GetNetwork();
                    if (!state.TryGetValue(adapter,out var rows)) state[adapter]=rows=new();
                    rows.Add((network.GetNetworkId(),network.GetCategory()));
                } finally {Release(network); Release(connection);}
            }
            return state;
        } finally { Release(iterator); Release(manager); }
    }
}
