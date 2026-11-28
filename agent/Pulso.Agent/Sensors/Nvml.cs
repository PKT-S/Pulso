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
