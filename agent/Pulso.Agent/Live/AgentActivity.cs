using System.Diagnostics;

namespace Pulso.Agent.Live;

/// <summary>
/// When Pulso itself was busy reading hardware (Stopwatch times), so each stutter can say whether it happened during
/// one of those reads, and the session can compare that with how often the reads run at all (their duty cycle).
/// </summary>
public static class AgentActivity
{
    public const int Sensors = 1, Smart = 2, Scan = 4;
    private const int Size = 256;
    private static readonly (long From, long To, int Kind)[] Ring = new (long, long, int)[Size];
    private static long _n;
    private static readonly object Lock = new();
    private static readonly long[] Busy = new long[8]; // ticks spent per kind since Reset

    public static void Add(int kind, long from, long to)
    {
        lock (Lock)
        {
            Ring[_n++ % Size] = (from, to, kind);
            Busy[kind] += to - from;
        }
    }

    /// <summary>Times a read with a using block.</summary>
    public static Timer Time(int kind) => new(kind, Stopwatch.GetTimestamp());

    public readonly struct Timer(int kind, long start) : IDisposable
    {
        public void Dispose() => Add(kind, start, Stopwatch.GetTimestamp());
    }

    /// <summary>The kinds of read that overlapped the interval (bits above).</summary>
    public static int Overlap(long from, long to)
    {
        var bits = 0;
        lock (Lock)
        {
            for (var i = Math.Max(0, _n - Size); i < _n; i++)
            {
                var r = Ring[i % Size];
                if (r.From <= to && r.To >= from) bits |= r.Kind;
            }
        }
        return bits;
    }

    /// <summary>Ticks spent in each kind since the last reset, then resets (a new session).</summary>
    public static long Spent(int kind) { lock (Lock) return Busy[kind]; }
    public static void Reset() { lock (Lock) Array.Clear(Busy); }
}
