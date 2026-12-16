namespace Pulso.Agent.Sensors;

/// <summary>
/// Hard faults per second from each process's running count: the whole PC's, the game's, and the program with the most.
/// A hard fault is a program waiting for the disk to bring something into its memory. Reading a file mapped in memory
/// counts as one (a checksum tool, a game loading a level), so on its own it says nothing about RAM running short:
/// see <see cref="RamInfo.Tight"/>.
/// </summary>
public sealed class HardFaultRates
{
    public readonly record struct Count(long Pid, long Created, string Name, uint Faults);

    private Dictionary<(long Pid, long Created), uint>? _last;

    /// <summary>The rates since the last call, <paramref name="seconds"/> ago; all null on the first one.</summary>
    public (double? Total, double? Game, RamFaults? Top) Next(IReadOnlyCollection<Count> now, double seconds, long gamePid)
    {
        var last = _last;
        var seen = new Dictionary<(long, long), uint>(now.Count);
        var byName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        double total = 0;
        double? game = null;
        foreach (var p in now)
        {
            seen[(p.Pid, p.Created)] = p.Faults;
            if (last is null || seconds <= 0) continue;
            // the count is 32 bits and wraps; a process not seen before (PIDs are reused) started since: all its faults are new
            var rate = (last.TryGetValue((p.Pid, p.Created), out var before) ? unchecked(p.Faults - before) : p.Faults) / seconds;
            total += rate;
            byName[p.Name] = byName.GetValueOrDefault(p.Name) + rate;
            if (gamePid != 0 && p.Pid == gamePid) game = Math.Round(rate);
        }
        _last = seen;
        if (last is null || seconds <= 0) return (null, null, null);
        var top = byName.OrderByDescending(kv => kv.Value).FirstOrDefault();
        return (Math.Round(total), game, top.Value >= 1 ? new RamFaults { Name = top.Key, PerSecond = Math.Round(top.Value) } : null);
    }
}
