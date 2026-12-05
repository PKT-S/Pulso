using Pulso.Agent.Games;
using Pulso.Agent.Storage;

namespace Pulso.Agent.Live;

/// <summary>A program over a period: its CPU (average and worst second, % of the whole CPU), how long it ran, its
/// private RAM (average and most, GB), committed memory (most, GB) and reads and writes (average, MB/s).</summary>
public sealed record ProcUse(string Name, double Avg, double Max, int Seconds, double Ram = 0, double RamMax = 0, double Commit = 0, double Read = 0, double Write = 0);

/// <summary>
/// Which programs use the CPU, once a second, with or without a game (the game too): the last 15 minutes second by
/// second in memory, and each minute's busiest programs in the database for 24 h. One system call a second.
/// </summary>
public sealed class ProcessLog : IDisposable
{
    private const int RingS = 900, PerMinute = 12, Day = 86400;
    private static readonly int Cores = Math.Max(1, Environment.ProcessorCount);
    private readonly ProcessCpu _scan = new() { MemoryAndIo = true };
    private readonly Db _db;
    private readonly object _lock = new();
    private readonly Queue<(long T, Dictionary<string, Sec> Pct)> _ring = new();
    // the minute being gathered: each program's sums and worsts, and how many seconds were read
    private readonly Dictionary<string, Acc> _minute = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A program's second: CPU %, RAM and commit GB, read and write MB/s.</summary>
    private readonly record struct Sec(float Cpu, float Ram, float Commit, float Read, float Write);
    private sealed class Acc
    {
        public double Cpu, CpuMax, Ram, RamMax, CommitMax, Read, Write;
        public int N;
        public void Add(Sec s, int n = 1)
        {
            Cpu += s.Cpu * n; CpuMax = Math.Max(CpuMax, s.Cpu); Ram += s.Ram * n; RamMax = Math.Max(RamMax, s.Ram);
            CommitMax = Math.Max(CommitMax, s.Commit); Read += s.Read * n; Write += s.Write * n; N += n;
        }
    }
    private long _minuteT;
    private int _minuteN;
    private long _lastPrune;

    public ProcessLog(Db db)
    {
        _db = db;
        _db.Exec("""
            CREATE TABLE IF NOT EXISTS proc_minutes(t INTEGER NOT NULL, name TEXT NOT NULL, avg REAL NOT NULL, max REAL NOT NULL, n INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS proc_minutes_t ON proc_minutes(t);
            """);
        foreach (var c in new[] { "ram", "ram_max", "commit_max", "rd", "wr" }) _db.AddColumn("proc_minutes", c, "REAL");
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>Reads every program's CPU since the last second.</summary>
    public void Second()
    {
        _scan.Scan(0);
        var t = Now();
        var pct = new Dictionary<string, Sec>(_scan.LastMemIo.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (n, m) in _scan.LastMemIo)
            if (_scan.Last.GetValueOrDefault(n) >= 1 || m.Ram >= 0.05 || m.Read + m.Write >= 0.1) // drop the idle crowd
                pct[n] = new Sec(_scan.Last.GetValueOrDefault(n) / Cores, m.Ram, m.Commit, m.Read, m.Write); // % of one core → of the whole CPU
        List<(string Name, Acc A)>? write = null;
        long writeT = 0; int writeN = 0;
        lock (_lock)
        {
            _ring.Enqueue((t, pct));
            while (_ring.Count > 0 && _ring.Peek().T <= t - RingS) _ring.Dequeue();
            var minute = t / 60 * 60;
            if (_minuteT != 0 && minute != _minuteT && _minuteN > 0)
            {
                writeT = _minuteT; writeN = _minuteN;
                // the busiest by CPU, by RAM and by I/O
                var keep = _minute.OrderByDescending(kv => kv.Value.Cpu).Take(PerMinute)
                    .Concat(_minute.OrderByDescending(kv => kv.Value.Ram).Take(PerMinute))
                    .Concat(_minute.OrderByDescending(kv => kv.Value.Read + kv.Value.Write).Take(PerMinute));
                write = keep.DistinctBy(kv => kv.Key).Select(kv => (kv.Key, kv.Value)).ToList();
                _minute.Clear(); _minuteN = 0;
            }
            _minuteT = minute;
            _minuteN++;
            foreach (var (n, v) in pct)
            {
                if (!_minute.TryGetValue(n, out var a)) _minute[n] = a = new Acc();
                a.Add(v);
            }
        }
        if (write is not null)
        {
            try
            {
                _db.Batch(exec =>
                {
                    foreach (var (n, a) in write)
                        exec("INSERT INTO proc_minutes(t, name, avg, max, n, ram, ram_max, commit_max, rd, wr) VALUES ($t, $n, $a, $m, $c, $r, $rm, $cm, $rd, $wr)",
                            [("$t", writeT), ("$n", n), ("$a", Math.Round(a.Cpu / writeN, 3)), ("$m", Math.Round(a.CpuMax, 2)), ("$c", writeN),
                             ("$r", Math.Round(a.Ram / writeN, 3)), ("$rm", Math.Round(a.RamMax, 3)), ("$cm", Math.Round(a.CommitMax, 3)),
                             ("$rd", Math.Round(a.Read / writeN, 3)), ("$wr", Math.Round(a.Write / writeN, 3))]);
                });
            }
            catch { /* the next minute */ }
        }
        if (t - _lastPrune >= 600) { _lastPrune = t; try { _db.Exec("DELETE FROM proc_minutes WHERE t < $f", ("$f", t - Day)); } catch { /* next time */ } }
    }

    /// <summary>The busiest programs of the last <paramref name="seconds"/> by CPU, by RAM and by I/O (each list's top,
    /// together): averages over the whole period (a program that ran for a minute of an hour counts a sixtieth), worst
    /// second (past 15 minutes, worst minute's average for RAM, worst second's for CPU).</summary>
    public List<ProcUse> Query(int seconds, int top = 10)
    {
        seconds = Math.Clamp(seconds, 30, Day);
        var from = Now() - seconds;
        var sum = new Dictionary<string, Acc>(StringComparer.OrdinalIgnoreCase);
        Acc Of(string n) { if (!sum.TryGetValue(n, out var a)) sum[n] = a = new Acc(); return a; }
        int total;
        if (seconds <= RingS)
        {
            lock (_lock)
            {
                var rows = _ring.Where(r => r.T > from).ToList();
                total = rows.Count;
                foreach (var (_, pct) in rows)
                    foreach (var (n, v) in pct) Of(n).Add(v);
            }
        }
        else
        {
            var rows = _db.Query("SELECT t, name, avg, max, n, ram, ram_max, commit_max, rd, wr FROM proc_minutes WHERE t > $f", r =>
            {
                float F(int i) => r.IsDBNull(i) ? 0 : (float)r.GetDouble(i);
                return (T: r.GetInt64(0), Name: r.GetString(1), N: r.GetInt32(4), Avg: new Sec(F(2), F(5), F(7), F(8), F(9)), Max: new Sec(F(3), F(6), F(7), 0, 0));
            }, ("$f", from));
            // seconds read: each stored minute's count, once per minute
            total = rows.GroupBy(r => r.T).Sum(g => g.First().N);
            foreach (var r in rows)
            {
                var a = Of(r.Name);
                a.Add(r.Avg, r.N);
                a.CpuMax = Math.Max(a.CpuMax, r.Max.Cpu); a.RamMax = Math.Max(a.RamMax, r.Max.Ram);
            }
            lock (_lock)
            {
                total += _minuteN;
                foreach (var (n, m) in _minute)
                {
                    var a = Of(n);
                    a.Cpu += m.Cpu; a.Ram += m.Ram; a.Read += m.Read; a.Write += m.Write; a.N += m.N;
                    a.CpuMax = Math.Max(a.CpuMax, m.CpuMax); a.RamMax = Math.Max(a.RamMax, m.RamMax); a.CommitMax = Math.Max(a.CommitMax, m.CommitMax);
                }
            }
        }
        if (total == 0) return [];
        var keep = sum.OrderByDescending(kv => kv.Value.Cpu).Take(top)
            .Concat(sum.OrderByDescending(kv => kv.Value.Ram).Take(top))
            .Concat(sum.OrderByDescending(kv => kv.Value.Read + kv.Value.Write).Take(top))
            .DistinctBy(kv => kv.Key);
        return keep.Select(kv =>
        {
            var a = kv.Value;
            return new ProcUse(kv.Key, Math.Round(a.Cpu / total, 2), Math.Round(a.CpuMax, 1), Math.Min(a.N, total),
                Math.Round(a.Ram / total, 2), Math.Round(a.RamMax, 2), Math.Round(a.CommitMax, 2), Math.Round(a.Read / total, 2), Math.Round(a.Write / total, 2));
        }).OrderByDescending(p => p.Avg).ToList();
    }

    public void Dispose() => _scan.Dispose();
}
