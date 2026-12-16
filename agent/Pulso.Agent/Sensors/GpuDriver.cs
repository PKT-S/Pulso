using Microsoft.Win32;

namespace Pulso.Agent.Sensors;

/// <summary>
/// The graphics driver version as Windows has it installed now (NVML only knows the one loaded when the agent started,
/// so a driver updated without restarting Pulso would be recorded under the old version). Read from the display
/// adapters' registry key, which needs no rights, at most once every 30 s. With more than one adapter, the same pick
/// as the sensors: NVIDIA first, then AMD, then Intel. Each in the number its maker shows: NVIDIA's 621.24, AMD's
/// Adrenalin 24.5.1 (or Windows' number if it has none), Intel's 31.0.101.5590.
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
        var found = new List<(string Provider, string? Windows, string? Adrenalin)>();
        foreach (var name in root.GetSubKeyNames())
        {
            if (name.Length != 4 || !name.All(char.IsAsciiDigit)) continue;
            using var k = root.OpenSubKey(name);
            if (k?.GetValue("ProviderName") is not string provider) continue;
            found.Add((provider, k.GetValue("DriverVersion") as string, k.GetValue("RadeonSoftwareVersion") as string));
        }
        return Pick(found);
    }

    /// <summary>The version to show, from the adapters Windows lists (maker, Windows' version, AMD's Adrenalin one).</summary>
    public static string? Pick(IEnumerable<(string Provider, string? Windows, string? Adrenalin)> adapters)
    {
        // whole names: «ATI» alone would also match Intel «Corporation»
        static int Rank(string p) =>
            p.StartsWith("NVIDIA", StringComparison.OrdinalIgnoreCase) ? 3
            : p.StartsWith("Advanced Micro Devices", StringComparison.OrdinalIgnoreCase) || p.StartsWith("AMD", StringComparison.OrdinalIgnoreCase)
              || p.StartsWith("ATI Technologies", StringComparison.OrdinalIgnoreCase) ? 2
            : p.StartsWith("Intel", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        foreach (var a in adapters.Where(a => Rank(a.Provider) > 0).OrderByDescending(a => Rank(a.Provider)))
        {
            var v = Rank(a.Provider) switch
            {
                3 => a.Windows is { } w ? Nvidia(w) : null,
                2 => Plain(a.Adrenalin) ?? Plain(a.Windows),
                _ => Plain(a.Windows),
            };
            if (v is not null) return v;
        }
        return null;
    }

    /// <summary>A version as it came, if it looks like one (digits and dots, not too long).</summary>
    private static string? Plain(string? v) =>
        v?.Trim() is { Length: > 0 and <= 24 } t && t.All(c => char.IsAsciiDigit(c) || c == '.') && char.IsAsciiDigit(t[0]) ? t : null;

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
