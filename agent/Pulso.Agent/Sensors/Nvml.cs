using System.Runtime.InteropServices;
using System.Text;

namespace Pulso.Agent.Sensors;

/// <summary>
/// Minimal NVML binding (nvml.dll ships with the NVIDIA driver): enforced power limit, the reason the clocks
/// are being held back right now, and the driver version. Everything degrades to null if NVML is missing.
/// </summary>
public sealed partial class Nvml : IDisposable
{
    private const string Lib = "nvml.dll";
    private readonly IntPtr _device;
    private readonly bool _ok;
    private readonly string? _driver;
    private readonly double? _clockMax; // the graphics clock's ceiling, MHz (NVML_CLOCK_GRAPHICS)

    [LibraryImport(Lib, EntryPoint = "nvmlInit_v2")] private static partial int Init();
    [LibraryImport(Lib, EntryPoint = "nvmlShutdown")] private static partial int Shutdown();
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

    /// <summary>How the card is connected (for «Revisión del PC»): the PCIe link now and at most (the card's and the
    /// slot's together; <see cref="GpuBus.GpuMaxGen"/> is the card's alone), and the BAR1 window: as big as the VRAM
    /// with Resizable BAR on, 256 MB without it. Null fields: NVML could not say.</summary>
    public sealed record GpuBus(int? Width, int? MaxWidth, int? Gen, int? MaxGen, int? GpuMaxGen, double? Bar1Mb, double? VramMb);

    public GpuBus? Bus()
    {
        if (!_ok) return null;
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
            U(() => (GetPcieWidth(_device, out var v), v)), U(() => (GetPcieMaxWidth(_device, out var v), v)),
            U(() => (GetPcieGen(_device, out var v), v)), U(() => (GetPcieMaxGen(_device, out var v), v)), U(() => (GetPcieGpuMaxGen(_device, out var v), v)),
            Mb(() => (GetBar1(_device, out var m), m)), Mb(() => (GetMemory(_device, out var m), m)));
    }

    public Nvml()
    {
        try
        {
            if (Init() != 0 || GetHandle(0, out _device) != 0) return;
            _ok = true;
            unsafe
            {
                var buf = stackalloc byte[96];
                if (GetDriver(buf, 96) == 0) _driver = Encoding.ASCII.GetString(buf, 96).TrimEnd('\0');
            }
            try { if (GetMaxClock(_device, 0, out var mhz) == 0 && mhz > 0) _clockMax = mhz; } catch (EntryPointNotFoundException) { }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { _ok = false; }
    }

    public void Fill(GpuInfo gpu)
    {
        gpu.Driver = GpuDriver.Current() ?? _driver; // the installed one, even if it changed after the agent started
        gpu.ClockMax = _clockMax;
        if (!_ok) return;
        try
        {
            if (GetPowerLimit(_device, out var mw) == 0) gpu.PowerLimit = Math.Round(mw / 1000.0);
            if (GetReasons(_device, out var r) == 0) gpu.Limit = Describe(r);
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
