namespace Pulso.Agent.Live;

/// <summary>
/// What holds the hardware back, second by second: who sets the frame rate (the GPU, the CPU or the game's own pace,
/// or a frame cap) and why the GPU is not clocking higher (its power limit, its temperature, a hardware slowdown).
/// Codes, so they fit the history's rows and the samples' columns.
/// </summary>
public static class HwLimits
{
    public const int GpuBound = 1, CpuBound = 2, Capped = 3;
    public const int NoLimit = 0, PowerLimit = 1, ThermalLimit = 2, HardwareLimit = 3;

    /// <summary>The usual frame caps (Reflex, V-Sync on common screens, in-game limits).</summary>
    private static readonly double[] Caps = [30, 60, 72, 75, 90, 100, 115, 117, 120, 138, 141, 142, 144, 160, 162, 165, 170, 180, 200, 225, 237, 240, 280, 300, 360, 480, 500];

    /// <summary>
    /// Who set the frame rate this second. The GPU, when it was busy for (nearly) the whole frame (PresentMon's GPU
    /// busy against the frametime; without it, its load). Otherwise the frames waited on something else: a frame cap
    /// when the FPS sit on a usual one, the CPU (or the game's own pace) when not. Null without a game's frames.
    /// </summary>
    public static int? Bound(double? fps, double? ft, double? gpuBusy, double? gpuLoad)
    {
        if (fps is not > 0 || ft is not > 0) return null;
        double? ratio = gpuBusy is > 0 ? gpuBusy / ft : null;
        if (ratio >= 0.9 || ratio is null && gpuLoad >= 95) return GpuBound;
        if (ratio is null && gpuLoad is null) return null;
        foreach (var c in Caps) if (Math.Abs(fps.Value - c) <= c * 0.015) return Capped;
        return CpuBound;
    }

    /// <summary>NVML's reason the GPU clocks are held back (see <see cref="Sensors.Nvml"/>), as a code.</summary>
    public static int? GpuLimit(string? limit) => limit switch
    {
        "Ninguno" => NoLimit,
        "Potencia" => PowerLimit,
        "Temperatura" => ThermalLimit,
        "Hardware" => HardwareLimit,
        _ => null,
    };
}
