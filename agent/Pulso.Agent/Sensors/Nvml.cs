using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Pulso.Agent.Sensors;

/// <summary>
/// Minimal NVML binding (nvml.dll ships with the NVIDIA driver): enforced power limit, the reason the clocks
/// are being held back right now, and the driver version. Everything degrades to null if NVML is missing.
/// With several NVIDIA cards it reads the one Pulso shows (<see cref="Use"/>): NVML numbers them in its own order.
/// </summary>
public sealed partial class Nvml : IDisposable
{
    private const string Lib = "nvml.dll";
    private readonly bool _ok;
    private readonly string? _driver;
    private readonly IntPtr[] _handles = []; // one per card in Cards

    /// <summary>The card being read and its graphics clock's ceiling, MHz (NVML_CLOCK_GRAPHICS). Replaced whole, so
    /// <see cref="Bus"/> can be called from another thread.</summary>
    private sealed record Target(IntPtr Device, double? ClockMax, double? VramMb);
    private volatile Target? _target;

    /// <summary>An NVIDIA card as NVML sees it. The PCI identifiers are packed as NVML gives them (device, then maker).</summary>
    public sealed record Card(string? Name, uint? PciDevice, uint? PciSubsystem, int? Bus, double? VramMb);
    /// <summary>The cards there were when the agent started, in NVML's order.</summary>
    public IReadOnlyList<Card> Cards { get; } = [];

    // Only from System32, where the driver puts it: by name alone Windows would also search the user's PATH, and this runs
    // as administrator. Init is the first call, nothing else runs if it fails, and the others reuse the loaded nvml.dll.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport(Lib, EntryPoint = "nvmlInit_v2")] private static partial int Init();
    [LibraryImport(Lib, EntryPoint = "nvmlShutdown")] private static partial int Shutdown();
    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetCount_v2")] private static partial int GetCount(out uint count);
    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetName")] private static unsafe partial int GetName(IntPtr device, byte* buffer, uint length);
    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetPciInfo_v3")] private static partial int GetPci(IntPtr device, out Pci pci);
    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] private static partial int GetHandle(uint index, out IntPtr device);
    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetEnforcedPowerLimit")] private static partial int GetPowerLimit(IntPtr device, out uint milliwatts);
    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetCurrentClocksThrottleReasons")] private static partial int GetReasons(IntPtr device, out ulong reasons);
    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetMaxClockInfo")] private static partial int GetMaxClock(IntPtr device, int type, out uint mhz);
    [LibraryImport(Lib, EntryPoint = "nvmlSystemGetDriverVersion")] private static unsafe partial int GetDriver(byte* buffer, uint length);
    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetCurrPcieLinkWidth")] private static partial int GetPcieWidth(IntPtr device, out uint width);
    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetMaxPcieLinkWidth")] private static partial int GetPcieMaxWidth(IntPtr device, out uint width);
    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetCurrPcieLinkGeneration")] private static partial int GetPcieGen(IntPtr device, out uint gen);
    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetMaxPcieLinkGeneration")] private static partial int GetPcieMaxGen(IntPtr device, out uint gen);
    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetGpuMaxPcieLinkGeneration")] private static partial int GetPcieGpuMaxGen(IntPtr device, out uint gen);
    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetBAR1MemoryInfo")] private static partial int GetBar1(IntPtr device, out Memory bar1);
    [LibraryImport(Lib, EntryPoint = "nvmlDeviceGetMemoryInfo")] private static partial int GetMemory(IntPtr device, out Memory memory);

    [StructLayout(LayoutKind.Sequential)] private struct Memory { public ulong Total, Free, Used; }

    /// <summary>nvmlPciInfo_t (68 bytes): only the fields used here.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 68)]
    private struct Pci
    {
        [FieldOffset(20)] public uint Bus;
        [FieldOffset(28)] public uint Device;
        [FieldOffset(32)] public uint Subsystem;
    }

    /// <summary>How the card is connected (for «Revisión del PC»): the PCIe link now and at most (the card's and the
    /// slot's together; <see cref="GpuBus.GpuMaxGen"/> is the card's alone), and the BAR1 window: as big as the VRAM
    /// with Resizable BAR on, 256 MB without it. Null fields: NVML could not say.</summary>
    public sealed record GpuBus(int? Width, int? MaxWidth, int? Gen, int? MaxGen, int? GpuMaxGen, double? Bar1Mb, double? VramMb);

    public GpuBus? Bus()
    {
        if (_target is not { } t) return null;
        int? U(Func<(int, uint)> read)
        {
            try { var (rc, v) = read(); return rc == 0 && v > 0 ? (int)v : null; }
            catch (EntryPointNotFoundException) { return null; }
        }
        double? Mb(Func<(int, Memory)> read)
        {
            try { var (rc, m) = read(); return rc == 0 && m.Total > 0 ? Math.Round(m.Total / 1048576.0) : null; }
            catch (EntryPointNotFoundException) { return null; }
        }
        return new GpuBus(
            U(() => (GetPcieWidth(t.Device, out var v), v)), U(() => (GetPcieMaxWidth(t.Device, out var v), v)),
            U(() => (GetPcieGen(t.Device, out var v), v)), U(() => (GetPcieMaxGen(t.Device, out var v), v)), U(() => (GetPcieGpuMaxGen(t.Device, out var v), v)),
            Mb(() => (GetBar1(t.Device, out var m), m)), Mb(() => (GetMemory(t.Device, out var m), m)));
    }

    public Nvml()
    {
        try
        {
            if (Init() != 0) return;
            _ok = true;
            unsafe { _driver = Text(GetDriver); }
            if (GetCount(out var count) != 0) return;
            var handles = new List<IntPtr>();
            for (uint i = 0; i < count; i++) if (GetHandle(i, out var device) == 0) handles.Add(device);
            _handles = [.. handles];
            Cards = [.. handles.Select(Describe)];
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { /* no NVIDIA driver, or a very old one */ }
    }

    private static Card Describe(IntPtr device)
    {
        string? name = null;
        Pci? pci = null;
        double? vram = null;
        try { unsafe { name = Text((buffer, length) => GetName(device, buffer, length)); } } catch (EntryPointNotFoundException) { }
        try { if (GetPci(device, out var p) == 0) pci = p; } catch (EntryPointNotFoundException) { }
        try { if (GetMemory(device, out var m) == 0 && m.Total > 0) vram = m.Total / 1048576.0; } catch (EntryPointNotFoundException) { }
        return new Card(name, pci?.Device, pci?.Subsystem, (int?)pci?.Bus, vram);
    }

    private unsafe delegate int TextReader(byte* buffer, uint length);

    /// <summary>A text NVML writes in a buffer, or null if it could not.</summary>
    private static unsafe string? Text(TextReader read)
    {
        const int size = 96;
        var buffer = stackalloc byte[size];
        if (read(buffer, size) != 0) return null;
        var text = new ReadOnlySpan<byte>(buffer, size);
        var end = text.IndexOf((byte)0);
        return Encoding.ASCII.GetString(end < 0 ? text : text[..end]);
    }

    [GeneratedRegex(@"VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})&SUBSYS_([0-9A-F]{8})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PnpRx();

    /// <summary>The card's PCI identifiers in Windows' device path (PCI\VEN_10DE&amp;DEV_2204&amp;SUBSYS_146710DE…), packed as in <see cref="Card"/>.</summary>
    public static (uint Device, uint Subsystem)? PciIds(string? pnpId)
    {
        if (pnpId is null || PnpRx().Match(pnpId) is not { Success: true } m) return null;
        uint Hex(int group) => Convert.ToUInt32(m.Groups[group].Value, 16);
        return (Hex(2) << 16 | Hex(1), Hex(3));
    }

    /// <summary>
    /// Which of NVML's cards is the one the sensors list with this name, Windows path and PCI bus; null when it cannot
    /// be told, because another card's power limit is worse than none. With a single card on both sides
    /// (<paramref name="soleNvidia"/>) there is nothing to tell apart.
    /// </summary>
    public static int? Match(string? name, string? pnpId, int? bus, IReadOnlyList<Card> cards, bool soleNvidia)
    {
        if (soleNvidia && cards.Count == 1) return 0;
        var ids = PciIds(pnpId);
        var wanted = ShortName(name);
        var same = Enumerable.Range(0, cards.Count).Where(i => ids is { } id
            ? cards[i].PciDevice == id.Device && cards[i].PciSubsystem == id.Subsystem
            : wanted.Length > 0 && ShortName(cards[i].Name) == wanted).ToList();
        if (same.Count > 1 && bus is not null) same = same.Where(i => cards[i].Bus == bus).ToList();
        return same.Count == 1 ? same[0] : null;
    }

    private static string ShortName(string? name)
    {
        const string maker = "nvidia ";
        var n = GpuSelector.Normalize(name);
        return n.StartsWith(maker, StringComparison.Ordinal) ? n[maker.Length..] : n;
    }

    /// <summary>Reads this card of <see cref="Cards"/> from now on; null: none (the card shown is not NVIDIA's, or it is
    /// not known which one it is).</summary>
    public void Use(int? card)
    {
        if (card is not { } i || i < 0 || i >= _handles.Length) { _target = null; return; }
        double? clockMax = null;
        try { if (GetMaxClock(_handles[i], 0, out var mhz) == 0 && mhz > 0) clockMax = mhz; } catch (EntryPointNotFoundException) { }
        _target = new Target(_handles[i], clockMax, Cards[i].VramMb);
    }

    public void Fill(GpuInfo gpu)
    {
        gpu.Driver = GpuDriver.Current() ?? _driver; // the installed one, even if it changed after the agent started
        if (_target is not { } t) return;
        gpu.ClockMax = t.ClockMax;
        gpu.VramTotal ??= t.VramMb is { } mb ? Math.Round(mb / 1024) : null; // LibreHardwareMonitor may not know it without a monitor
        try
        {
            if (GetPowerLimit(t.Device, out var mw) == 0) gpu.PowerLimit = Math.Round(mw / 1000.0);
            if (GetReasons(t.Device, out var r) == 0) gpu.Limit = Describe(r);
        }
        catch (EntryPointNotFoundException) { }
    }

    private static string Describe(ulong r)
    {
        const ulong swPower = 0x4, hwSlowdown = 0x8, swThermal = 0x20, hwThermal = 0x40, powerBrake = 0x80;
        if ((r & (swThermal | hwThermal)) != 0) return "Temperatura";
        if ((r & (swPower | powerBrake)) != 0) return "Potencia";
        if ((r & hwSlowdown) != 0) return "Hardware";
        return "Ninguno";
    }

    public void Dispose()
    {
        if (_ok) try { Shutdown(); } catch { /* driver gone */ }
    }
}
