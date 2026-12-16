using System.Runtime.InteropServices;

namespace Pulso.Agent.Net;

/// <summary>
/// The bytes the PC's network cards have received and sent, and from them what it downloads and uploads.
/// Only the cards themselves count: Windows also lists a filter (WFP, QoS, Hyper-V's switch) on top of each card for
/// every driver attached to it, each with the same bytes again, and .NET's NetworkInterface list includes them, so
/// adding up that list gave four times the real figure on a card with three filters. Virtual interfaces (a VPN
/// tunnel, Hyper-V's own) are left out too: what they carry to the internet also goes through a card.
/// </summary>
public static class LineCounters
{
    public readonly record struct Count(ulong Luid, string Name, long In, long Out);

    /// <summary>The cards that are up, or, if none is (a virtual machine), every interface that is not a filter or
    /// the loopback. Empty if Windows does not answer.</summary>
    public static List<Count> Read()
    {
        var cards = new List<Count>();
        var others = new List<Count>();
        if (GetIfTable2(out var table) != 0 || table == 0) return cards;
        try
        {
            var n = Marshal.ReadInt32(table);
            for (var i = 0; i < n; i++)
            {
                var r = table + 8 + i * RowSize; // MIB_IF_TABLE2: NumEntries, then the 8-aligned MIB_IF_ROW2s
                var flags = Marshal.ReadByte(r + 1152); // InterfaceAndOperStatusFlags: bit 0 HardwareInterface, bit 1 FilterInterface
                if (Marshal.ReadInt32(r + 1156) != 1 /* OperStatus up */ || (flags & 2) != 0 || Marshal.ReadInt32(r + 1128) == 24 /* loopback */) continue;
                var c = new Count((ulong)Marshal.ReadInt64(r), Marshal.PtrToStringUni(r + 28) ?? "", Marshal.ReadInt64(r + 1208), Marshal.ReadInt64(r + 1280));
                ((flags & 1) != 0 ? cards : others).Add(c);
            }
        }
        finally { FreeMibTable(table); }
        return cards.Count > 0 ? cards : others;
    }

    private const int RowSize = 1352;

    [DllImport("iphlpapi.dll")] private static extern int GetIfTable2(out nint table);
    [DllImport("iphlpapi.dll")] private static extern void FreeMibTable(nint memory);
}

/// <summary>Mb/s downloaded and uploaded between two readings of <see cref="LineCounters"/>. Each interface is compared
/// with itself: one that was not there before (Wi-Fi connecting) adds nothing that time, instead of all it ever carried.</summary>
public sealed class LineRates
{
    private Dictionary<ulong, (long In, long Out)>? _last;

    /// <summary>The rates since the last call, <paramref name="seconds"/> ago; null on the first one.</summary>
    public (double? Down, double? Up) Next(IReadOnlyCollection<LineCounters.Count> now, double seconds)
    {
        var last = _last;
        _last = now.ToDictionary(c => c.Luid, c => (c.In, c.Out));
        if (last is null || seconds <= 0) return (null, null);
        long down = 0, up = 0;
        foreach (var c in now)
        {
            if (!last.TryGetValue(c.Luid, out var b)) continue;
            down += Math.Max(0, c.In - b.In);
            up += Math.Max(0, c.Out - b.Out);
        }
        return (Math.Round(down * 8 / 1e6 / seconds, 2), Math.Round(up * 8 / 1e6 / seconds, 2));
    }
}
