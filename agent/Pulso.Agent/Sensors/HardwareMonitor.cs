using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Gpu;
using Microsoft.Win32;

namespace Pulso.Agent.Sensors;

public sealed record HwReading(GpuInfo Gpu, CpuInfo Cpu, RamInfo Ram);

/// <summary>
/// LibreHardwareMonitor wrapper. Reads CPU, GPU and memory once per call (the caller drives it at ~1 Hz).
/// CPU temperature/power need administrator rights and the PawnIO driver; without them those values are null.
/// </summary>
public sealed partial class HardwareMonitor : IDisposable
{
    private Computer _computer;
    /// <summary>The motherboard could not be read (a library Windows would not load, a chip that fails): Pulso goes on
    /// without the fan headers instead of stopping.</summary>
    private bool _boardOff;
    private readonly Nvml _nvml = new();
    /// <summary>The graphics card Pulso shows (see <see cref="SelectGpu"/>), or null without any.</summary>
    private IHardware? _gpu;

    /// <summary>How the card shown is connected (PCIe, Resizable BAR), or null if it is not NVIDIA's or without NVML.</summary>
    public Nvml.GpuBus? GpuBus() => _nvml.Bus();
    private readonly object _lock = new();

    public static bool IsElevated { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    /// <summary>PawnIO's driver is installed. Checked again while it is missing (see <see cref="PickUpPawnIo"/>).</summary>
    public static bool PawnIoInstalled { get; private set; } = HasPawnIo();

    private static bool HasPawnIo()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
        return key is not null;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetPhysicallyInstalledSystemMemory(out ulong kilobytes);

    /// <summary>RAM installed on the board (32 GB), not the slightly smaller amount Windows can address.</summary>
    internal static readonly double? InstalledGb = GetPhysicallyInstalledSystemMemory(out var kb) ? Math.Round(kb / 1048576.0) : null;

    private readonly ILogger<HardwareMonitor>? _log;

    public HardwareMonitor(ILogger<HardwareMonitor>? log = null)
    {
        _log = log;
        // The motherboard only for its fan and pump headers (SuperIO, through the same PawnIO driver as the CPU sensors).
        // Read only: Pulso never sets a fan's speed.
        _computer = Open(board: true);
        SelectGpu();
    }

    private Computer Open(bool board)
    {
        var c = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true, IsMotherboardEnabled = board };
        try { c.Open(); return c; }
        catch (Exception e) when (board)
        {
            _log?.LogWarning("Sensores de la placa desactivados: {Error}: {Message}", e.GetType().Name, e.Message);
            try { c.Close(); } catch { /* half open */ }
            _boardOff = true;
            return Open(board: false);
        }
    }

    [GeneratedRegex(@"^CPU Core #(\d+)$")] private static partial Regex CoreRx();
    [GeneratedRegex(@"^CPU Core #(\d+) Thread #\d+$")] private static partial Regex ThreadRx();

    private long _pawnChecked;

    /// <summary>
    /// PawnIO installed while the agent is running (from install.cmd, or by hand after seeing «Sin PawnIO»): LibreHardwareMonitor
    /// only finds it when it opens, so every 15 s while it is missing the registry is checked again and, once it is there,
    /// the sensors are opened afresh. Without this the CPU's temperature, clock and power stayed «—» until the agent
    /// restarted, and closing the widget does not restart it.
    /// </summary>
    private void PickUpPawnIo()
    {
        if (PawnIoInstalled || !IsElevated) return;
        var now = Environment.TickCount64;
        if (now - _pawnChecked < 15_000) return;
        _pawnChecked = now;
        if (!HasPawnIo()) return;
        _log?.LogInformation("PawnIO instalado: se vuelven a abrir los sensores");
        // the card of the sensors about to close is never read again, even if opening them afresh fails
        _gpu = null;
        _nvml.Use(null);
        try { _computer.Close(); } catch (Exception e) { _log?.LogWarning("Cerrar los sensores: {Message}", e.Message); }
        _boardOff = false;
        _computer = Open(board: true);
        SelectGpu();
        PawnIoInstalled = true; // only once open: if it fails, it is tried again in 15 s
    }

    private static GpuVendor? VendorOf(IHardware hw) => hw.HardwareType switch
    {
        HardwareType.GpuNvidia => GpuVendor.Nvidia,
        HardwareType.GpuAmd => GpuVendor.Amd,
        HardwareType.GpuIntel => GpuVendor.Intel,
        _ => null,
    };

    /// <summary>
    /// Chooses the graphics card to read, once each time the sensors are opened: the user's (Options.Gpu) or the dedicated
    /// one with the most memory (<see cref="GpuSelector"/>). It uses what each card already said when it was opened and
    /// never updates them: reading a card that is not shown can kill the agent (see <see cref="Read"/>).
    /// </summary>
    private void SelectGpu()
    {
        var gpus = _computer.Hardware.Where(h => VendorOf(h) is not null).ToList();
        var nvidia = gpus.Where(h => VendorOf(h) == GpuVendor.Nvidia).Select(h => (Hw: h, Pnp: PnpId(h))).ToList();
        // Two cards of the same model may both get the path of one of them: then the bus it leads to proves nothing.
        var cards = nvidia.ToDictionary(n => n.Hw, n => Nvml.Match(n.Hw.Name, n.Pnp,
            nvidia.Count(o => o.Pnp == n.Pnp) == 1 ? BusOf(n.Pnp) : null, _nvml.Cards, soleNvidia: nvidia.Count == 1));
        int? CardOf(IHardware h) => cards.GetValueOrDefault(h);

        var candidates = gpus.Select(h => new GpuCandidate(VendorOf(h)!.Value, h.Name, h.Identifier.ToString(),
            (CardOf(h) is { } c ? _nvml.Cards[c].VramMb : null) ?? Val(h, SensorType.SmallData, "GPU Memory Total", "D3D Dedicated Memory Total"))).ToList();
        var pick = GpuSelector.Pick(candidates, Options.Gpu);
        _gpu = pick is { } p ? gpus[p] : null;
        _nvml.Use(_gpu is null ? null : CardOf(_gpu));
        GpuDriver.Prefer(_gpu is null ? null : VendorOf(_gpu));

        if (pick is not { } chosen) return;
        if (Options.Gpu is { } wanted && GpuSelector.MatchTier(candidates[chosen], wanted) == 0)
            _log?.LogWarning("Ninguna gráfica coincide con «{Wanted}»: la elige Pulso", wanted);
        _log?.LogInformation("Gráfica: {Name} (de {All})", GpuSelector.Normalize(candidates[chosen].Name),
            string.Join("; ", candidates.Select(c => $"{GpuSelector.Normalize(c.Name)} [{GpuSelector.Normalize(c.Identifier)}] {(c.VramMb is { } mb ? $"{mb:0} MB" : "memoria desconocida")}")));
    }

    /// <summary>The card's device path in Windows (PCI\VEN_10DE&amp;DEV_…), or null if it is not known.</summary>
    private static string? PnpId(IHardware hw)
    {
        try { return (hw as GenericGpu)?.DeviceId; }
        catch { return null; } // read from the driver: without it, the name decides
    }

    private static int? BusOf(string? pnpId)
    {
        if (string.IsNullOrEmpty(pnpId)) return null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + pnpId);
            return GpuSelector.BusOf(key?.GetValue("LocationInformation") as string);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { return null; }
    }

    public HwReading Read()
    {
        lock (_lock)
        {
            PickUpPawnIo();
            var gpu = new GpuInfo();
            var cpu = new CpuInfo();
            var ram = new RamInfo();
            // Only the GPU Pulso shows is read (SelectGpu). Reading the others is not
            // only wasted, it can kill the agent: on 2026-12-17 LibreHardwareMonitor's AMD reader crashed with an
            // AccessViolationException on a 7950X3D's integrated Radeon, which .NET cannot catch.
            foreach (var hw in _computer.Hardware)
            {
                if (VendorOf(hw) is not null && hw != _gpu) continue;
                if (hw.HardwareType == HardwareType.Motherboard)
                {
                    if (_boardOff) continue;
                    try { hw.Update(); foreach (var sub in hw.SubHardware) sub.Update(); ReadFans(hw, cpu); }
                    catch (Exception e)
                    {
                        _boardOff = true;
                        _log?.LogWarning("Sensores de la placa desactivados: {Error}: {Message}", e.GetType().Name, e.Message);
                    }
                    continue;
                }
                hw.Update();
                foreach (var sub in hw.SubHardware) sub.Update();
                switch (hw.HardwareType)
                {
                    case HardwareType.Cpu: ReadCpu(hw, cpu); break;
                    case HardwareType.Memory when !hw.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase): ReadMemory(hw, ram); break;
                }
            }
            if (_gpu is not null) ReadGpu(_gpu, gpu);
            if (cpu.Clock is { } ck) _cpuClockSeen = Math.Max(_cpuClockSeen, ck);
            cpu.ClockMax = BoostMhz(cpu.Name) ?? (_cpuClockSeen > 0 ? _cpuClockSeen : null);
            if (_gpu?.HardwareType == HardwareType.GpuNvidia) _nvml.Fill(gpu);
            else if (_gpu is not null) gpu.Driver = GpuDriver.Current();
            return new HwReading(gpu, cpu, ram);
        }
    }

    private double _cpuClockSeen;

    /// <summary>Top boost clock of common gaming CPUs, MHz (AMD's spec sheets); the rest learn it from what they reach.</summary>
    private static double? BoostMhz(string? name)
    {
        if (name is null) return null;
        (string Model, double Mhz)[] table =
        [
            ("9950X3D", 5700), ("9900X3D", 5500), ("9800X3D", 5200), ("7950X3D", 5700), ("7900X3D", 5600), ("7800X3D", 5050),
            ("5800X3D", 4500), ("5700X3D", 4100), ("9950X", 5700), ("9900X", 5600), ("9700X", 5500), ("9600X", 5400),
            ("7950X", 5700), ("7900X", 5600), ("7700X", 5400), ("7600X", 5300),
        ];
        foreach (var (model, mhz) in table) if (name.Contains(model, StringComparison.OrdinalIgnoreCase)) return mhz;
        return null;
    }

    private static double? Val(IHardware hw, SensorType type, params string[] names)
    {
        foreach (var n in names)
        {
            var s = hw.Sensors.FirstOrDefault(x => x.SensorType == type && x.Name.Equals(n, StringComparison.OrdinalIgnoreCase) && x.Value.HasValue);
            if (s?.Value is float v && !float.IsNaN(v)) return Math.Round(v, 2);
        }
        return null;
    }

    private static void ReadCpu(IHardware hw, CpuInfo cpu)
    {
        cpu.Name = hw.Name;
        var temp = Val(hw, SensorType.Temperature, "Core (Tctl/Tdie)", "CPU Package", "Core (Tctl)", "Core (Tdie)", "Core Average");
        if (temp is > 0) cpu.Temp = temp; // 0 °C means "not readable" (no driver / no rights)
        var power = Val(hw, SensorType.Power, "Package", "CPU Package");
        if (power is > 0) cpu.Power = power;
        // the fastest core: its effective clock (what it really ran at), or the reported one when that is missing
        var clocks = hw.Sensors.Where(s => s.SensorType == SensorType.Clock && s.Value is float f && f > 0 && s.Name.StartsWith("Core #", StringComparison.Ordinal)).ToList();
        var eff = clocks.Where(s => s.Name.EndsWith("(Effective)", StringComparison.Ordinal)).Select(s => (double)s.Value!.Value).ToList();
        var all = eff.Count > 0 ? eff : clocks.Select(s => (double)s.Value!.Value).ToList();
        if (all.Count > 0) cpu.Clock = Math.Round(all.Max());

        var perCore = new SortedDictionary<int, List<double>>();
        foreach (var s in hw.Sensors.Where(s => s.SensorType == SensorType.Load && s.Value.HasValue))
        {
            var m = CoreRx().Match(s.Name);
            if (!m.Success) m = ThreadRx().Match(s.Name);
            if (!m.Success) continue;
            var idx = int.Parse(m.Groups[1].Value);
            if (!perCore.TryGetValue(idx, out var list)) perCore[idx] = list = [];
            list.Add(s.Value!.Value);
        }
        var loads = perCore.Values.Select(l => l.Max()).ToArray();
        // LHM may list logical processors (32 on a 16-core SMT part). Windows numbers SMT siblings next to
        // each other, so fold pairs into physical cores. A core's load is its busiest thread: that is what
        // limits a game's main thread.
        var physical = hw.Sensors.Count(s => s.SensorType == SensorType.Power && s.Name.EndsWith("(SMU)", StringComparison.Ordinal));
        if (physical == 0) physical = hw.Sensors.Count(s => s.SensorType == SensorType.Clock && s.Name.EndsWith("(Effective)", StringComparison.Ordinal) && s.Name.StartsWith("Core #", StringComparison.Ordinal));
        if (physical > 0 && loads.Length == physical * 2)
            loads = Enumerable.Range(0, physical).Select(i => Math.Max(loads[2 * i], loads[2 * i + 1])).ToArray();
        cpu.Cores = loads.Select(v => Math.Round(v, 1)).ToArray();

        var n = cpu.Cores.Length;
        var x3d = hw.Name.Contains("X3D", StringComparison.OrdinalIgnoreCase);
        // Dual-CCD Ryzen (12/16 cores): on X3D parts CCD0 carries the 3D V-Cache.
        cpu.Ccds = hw.Name.Contains("Ryzen", StringComparison.OrdinalIgnoreCase) && n >= 12 ? 2 : 1;
        // Which CCD has it, from the hardware (the larger L3); the name is the fallback.
        var other = Pulso.OffVcache.Other;
        cpu.VcacheCcd = other != 0 ? ((other & 1) != 0 ? 1 : 0) : x3d ? 0 : null;
    }

    /// <summary>Every header with a fan or pump on it (a speed above zero now or at any time since Pulso started: a fan
    /// that stops at idle is still a fan).</summary>
    private readonly HashSet<string> _seenFans = [];

    private void ReadFans(IHardware board, CpuInfo cpu)
    {
        var list = new List<FanInfo>();
        foreach (var chip in board.SubHardware)
        {
            var controls = chip.Sensors.Where(s => s.SensorType == SensorType.Control && s.Value.HasValue).ToList();
            foreach (var s in chip.Sensors.Where(s => s.SensorType == SensorType.Fan && s.Value is float f && !float.IsNaN(f)))
            {
                var rpm = Math.Round((double)s.Value!.Value);
                if (rpm > 0) _seenFans.Add(s.Name);
                if (!_seenFans.Contains(s.Name) || rpm > 20000) continue; // nothing plugged in, or a misread
                var pct = controls.FirstOrDefault(c => c.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase))?.Value;
                list.Add(new FanInfo { Name = s.Name, Rpm = rpm, Pct = pct is float p && !float.IsNaN(p) ? Math.Round(p) : null });
            }
        }
        if (list.Count > 0) cpu.Fans = [.. list];
    }

    private static void ReadMemory(IHardware hw, RamInfo ram)
    {
        var used = Val(hw, SensorType.Data, "Memory Used");
        var avail = Val(hw, SensorType.Data, "Memory Available");
        if (used is null) return;
        ram.Used = used;
        ram.Total = InstalledGb ?? (avail is null ? null : Math.Round(used.Value + avail.Value));
    }

    private static void ReadGpu(IHardware hw, GpuInfo gpu)
    {
        gpu.Name = hw.Name?.Replace("NVIDIA GeForce ", "").Replace("AMD Radeon ", "Radeon ");
        gpu.Temp = Val(hw, SensorType.Temperature, "GPU Core");
        gpu.Hotspot = Val(hw, SensorType.Temperature, "GPU Hot Spot");
        gpu.Load = Val(hw, SensorType.Load, "GPU Core");
        gpu.Power = Val(hw, SensorType.Power, "GPU Package", "GPU Power", "GPU Core");
        gpu.Clock = Val(hw, SensorType.Clock, "GPU Core");
        var used = Val(hw, SensorType.SmallData, "GPU Memory Used", "D3D Dedicated Memory Used");
        var total = Val(hw, SensorType.SmallData, "GPU Memory Total");
        if (used is not null) gpu.Vram = Math.Round(used.Value / 1024, 2);
        if (total is not null) gpu.VramTotal = Math.Round(total.Value / 1024);
        // the fastest of the card's fans (they may stop altogether at idle), and the duty the card asks of them
        var fans = hw.Sensors.Where(s => s.SensorType == SensorType.Fan && s.Value is float f && !float.IsNaN(f) && f < 20000).Select(s => (double)s.Value!.Value).ToList();
        if (fans.Count > 0) gpu.FanRpm = Math.Round(fans.Max());
        var duty = hw.Sensors.Where(s => s.SensorType == SensorType.Control && s.Value is float f && !float.IsNaN(f)).Select(s => (double)s.Value!.Value).ToList();
        if (duty.Count > 0) gpu.FanPct = Math.Round(duty.Max());
    }

    /// <summary>Every sensor LibreHardwareMonitor exposes (diagnostics).</summary>
    public object Dump()
    {
        lock (_lock)
        {
            return _computer.Hardware.Select(h => new
            {
                hardware = h.Name, type = h.HardwareType.ToString(),
                sensors = h.Sensors.Concat(h.SubHardware.SelectMany(s => s.Sensors))
                    .Select(s => new { type = s.SensorType.ToString(), name = s.Name, value = s.Value }).ToArray(),
            }).ToArray();
        }
    }

    public void Dispose()
    {
        lock (_lock) _computer.Close();
        _nvml.Dispose();
    }
}
