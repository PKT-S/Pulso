using Microsoft.Win32;

namespace Pulso.Agent.Sensors;

/// <summary>
/// The NVIDIA driver version as Windows has it installed now (NVML only knows the one loaded when the agent started,
/// so a driver updated without restarting Pulso would be recorded under the old version). Read from the display
/// adapters' registry key, which needs no rights, at most once every 30 s.
/// </summary>
public static class GpuDriver
{
    private const string Adapters = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
    private static string? _cached;
    private static long _at = long.MinValue / 2;
    private static readonly object Lock = new();

    public static string? Current()
    {
        lock (Lock)
        {
            if (Environment.TickCount64 - _at < 30_000) return _cached;
            _at = Environment.TickCount64;
            try { _cached = Read(); } catch { /* keep the last one */ }
            return _cached;
        }
    }

    private static string? Read()
    {
        using var root = Registry.LocalMachine.OpenSubKey(Adapters);
        if (root is null) return null;
        foreach (var name in root.GetSubKeyNames())
        {
            if (name.Length != 4 || !name.All(char.IsAsciiDigit)) continue;
            using var k = root.OpenSubKey(name);
            if (k?.GetValue("ProviderName") is not string provider || !provider.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) continue;
            if (k.GetValue("DriverVersion") is string v && Nvidia(v) is { } nv) return nv;
        }
        return null;
    }

    /// <summary>Windows' 32.0.16.2124 is NVIDIA's 621.24: the last five digits of the last two parts.</summary>
    public static string? Nvidia(string windowsVersion)
    {
        var parts = windowsVersion.Split('.');
        if (parts.Length != 4) return null;
        var digits = parts[2] + parts[3].PadLeft(4, '0');
        if (digits.Length < 5 || !digits.All(char.IsAsciiDigit)) return null;
        var last = digits[^5..];
        return $"{int.Parse(last[..3])}.{last[3..]}";
    }
}
