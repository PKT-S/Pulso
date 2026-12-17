using System.Runtime.InteropServices;

namespace Pulso.Agent.Net;

/// <summary>
/// The Wi‑Fi connection's signal, through Windows' own WLAN API (wlanapi.dll): the quality Windows shows (0–100 %),
/// the RSSI in dBm and the channel. Null when there is no Wi‑Fi connected. Nothing is changed or scanned: it only
/// reads what the connection already reports.
/// </summary>
public static partial class Wifi
{
    public sealed record Reading(int Signal, int? Rssi, int? Channel)
    {
        /// <summary>2,4 GHz for channels 1–14; above, 5 GHz (or 6 GHz, which reuses the numbers).</summary>
        public string? Band => Channel is { } c ? c <= 14 ? "2,4 GHz" : "5 GHz" : null;
    }

    private const int CurrentConnection = 7, ChannelNumber = 8, Rssi = 0x10000102;
    private const int Connected = 1;
    // WLAN_INTERFACE_INFO: GUID (16) + description (256 WCHAR) + state (4)
    private const int InterfaceSize = 16 + 512 + 4;
    // WLAN_CONNECTION_ATTRIBUTES: state (4), mode (4), profile (256 WCHAR), then WLAN_ASSOCIATION_ATTRIBUTES:
    // SSID (36), BSS type (4), BSSID (6 + 2 padding), PHY type (4), PHY index (4), signal quality (4)...
    private const int SignalOffset = 4 + 4 + 512 + 36 + 4 + 8 + 4 + 4;

    [LibraryImport("wlanapi.dll")] private static partial uint WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [LibraryImport("wlanapi.dll")] private static partial uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [LibraryImport("wlanapi.dll")] private static partial uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [LibraryImport("wlanapi.dll")] private static partial uint WlanQueryInterface(IntPtr handle, in Guid iface, int opcode, IntPtr reserved, out uint size, out IntPtr data, out int type);
    [LibraryImport("wlanapi.dll")] private static partial void WlanFreeMemory(IntPtr memory);

    private static IntPtr _handle;
    private static bool _unavailable;
    private static readonly object Lock = new();

    public static Reading? Read()
    {
        lock (Lock)
        {
            if (_unavailable) return null;
            try
            {
                if (_handle == IntPtr.Zero && WlanOpenHandle(2, IntPtr.Zero, out _, out _handle) != 0) { _handle = IntPtr.Zero; return null; }
                if (WlanEnumInterfaces(_handle, IntPtr.Zero, out var list) != 0) return null;
                try
                {
                    var count = Marshal.ReadInt32(list);
                    for (var i = 0; i < count && i < 16; i++)
                    {
                        var item = list + 8 + i * InterfaceSize;
                        if (Marshal.ReadInt32(item + 16 + 512) != Connected) continue;
                        var guid = Marshal.PtrToStructure<Guid>(item);
                        if (Query(guid, CurrentConnection, SignalOffset + 4) is not { } conn) continue;
                        int signal;
                        try { signal = Marshal.ReadInt32(conn + SignalOffset); } finally { WlanFreeMemory(conn); }
                        if (signal is < 0 or > 100) continue;
                        return new Reading(signal, Int(guid, Rssi) is { } r and < 0 and > -120 ? r : null, Int(guid, ChannelNumber) is { } c and > 0 and < 256 ? c : null);
                    }
                }
                finally { WlanFreeMemory(list); }
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { _unavailable = true; } // no WLAN service (a desktop without Wi‑Fi)
            return null;
        }
    }

    private static IntPtr? Query(Guid iface, int opcode, int minSize)
    {
        if (WlanQueryInterface(_handle, in iface, opcode, IntPtr.Zero, out var size, out var data, out _) != 0 || data == IntPtr.Zero) return null;
        if (size < minSize) { WlanFreeMemory(data); return null; }
        return data;
    }

    private static int? Int(Guid iface, int opcode)
    {
        if (Query(iface, opcode, 4) is not { } data) return null;
        try { return Marshal.ReadInt32(data); } finally { WlanFreeMemory(data); }
    }
}
