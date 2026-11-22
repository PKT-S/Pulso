using System.Diagnostics;

namespace Pulso.Agent.Games;

/// <summary>
/// Which other process is eating CPU right now (sampled every 2 s, only while a game runs).
/// Used to blame a stutter on "Defender scanning" rather than leaving it unexplained.
/// </summary>
public sealed class ProcessCpu
{
    private Dictionary<int, (TimeSpan Cpu, string Name)> _last = new();
    private long _lastTick;
    private static readonly int Cores = Environment.ProcessorCount;
    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase) { "Idle", "System", "Pulso.Agent", "PresentMon", "Memory Compression", "Registry" };

    public (string Name, double PctOfCore)? Top { get; private set; }

    public void Sample(int excludePid)
    {
        var now = Environment.TickCount64;
        var cur = new Dictionary<int, (TimeSpan, string)>();
        (string, double)? best = null;
        var dt = (now - _lastTick) / 1000.0;
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id == excludePid || Skip.Contains(p.ProcessName)) continue;
                    var cpu = p.TotalProcessorTime;
                    cur[p.Id] = (cpu, p.ProcessName);
                    if (_lastTick > 0 && _last.TryGetValue(p.Id, out var prev))
                    {
                        var pct = (cpu - prev.Cpu).TotalSeconds / dt * 100; // % of one core
                        if (best is null || pct > best.Value.Item2) best = (p.ProcessName + ".exe", pct);
                    }
                }
                catch { /* access denied or exited */ }
            }
        }
        _last = cur;
        _lastTick = now;
        Top = best is { } b ? (b.Item1, Math.Round(b.Item2)) : null;
    }

    /// <summary>Working set (MB) and CPU (% of the whole machine) of the agent and its PresentMon child.</summary>
    private TimeSpan _selfCpu;
    private long _selfTick;
    public (double RamMb, double CpuPct) Self()
    {
        double ram = 0;
        var cpu = TimeSpan.Zero;
        using (var me = Process.GetCurrentProcess()) { ram += me.WorkingSet64; cpu += me.TotalProcessorTime; }
        foreach (var p in Process.GetProcessesByName("PresentMon"))
            using (p) try { ram += p.WorkingSet64; cpu += p.TotalProcessorTime; } catch { /* exited */ }
        var now = Environment.TickCount64;
        double pct = 0;
        if (_selfTick > 0 && now > _selfTick) pct = (cpu - _selfCpu).TotalMilliseconds / (now - _selfTick) / Cores * 100;
        _selfCpu = cpu; _selfTick = now;
        return (Math.Round(ram / 1048576), Math.Round(Math.Max(0, pct), 1));
    }
}
