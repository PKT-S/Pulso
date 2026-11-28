using System.Runtime.InteropServices;

namespace Pulso.Agent.Live;

/// <summary>
/// The stutter experiment, opt-in from the widget. While a session is recorded it cycles four conditions in 5-minute
/// blocks (each cycle in a new random order, so matches and fights fall evenly on all of them):
///   bit 0: Pulso's sensor readings paused (LibreHardwareMonitor: CPU, motherboard, memory; SMART). NVML stays.
///   bit 1: Chrome, Edge, Firefox, Spotify, Discord and Steam's browser moved to the cores without V-Cache (CPU Sets).
/// Every sample and stutter is saved with its condition, so the rate of stutters can be compared between them.
/// The apps get their cores back when a block ends, the session ends, the experiment is switched off or the agent stops.
/// </summary>
public sealed partial class Experiment : IDisposable
{
    public const int SensorsOff = 1, AppsMoved = 2;
    private static readonly TimeSpan Block = TimeSpan.FromMinutes(5);
    private static readonly HashSet<string> Apps = new(StringComparer.OrdinalIgnoreCase)
        { "chrome.exe", "msedge.exe", "firefox.exe", "Spotify.exe", "Discord.exe", "steamwebhelper.exe" };
    private static readonly string File_ = Path.Combine(Security.DataFolder, "experiment.txt");

    private readonly ILogger<Experiment> _log;
    private readonly object _lock = new();
    private readonly Dictionary<int, nint> _moved = [];
    private readonly Random _rng = new();
    private int[] _order = [];
    private int _block = -1;
    private DateTime _blockStart;

    public Experiment(ILogger<Experiment> log)
    {
        _log = log;
        try { On = File.Exists(File_) && File.ReadAllText(File_).Trim() == "1"; } catch { On = false; }
    }

    public bool On { get; private set; }

    /// <summary>The condition now (bits above), or null when the experiment is off or nothing is recorded.</summary>
    public int? Condition { get; private set; }

    public int SecondsLeft { get { lock (_lock) return Condition is null ? 0 : (int)Math.Max(0, (Block - (DateTime.UtcNow - _blockStart)).TotalSeconds); } }

    public void Set(bool on)
    {
        lock (_lock)
        {
            On = on;
            try { Security.EnsureDataFolder(); File.WriteAllText(File_, on ? "1" : "0"); } catch (Exception e) { _log.LogWarning(e, "experiment setting not saved"); }
            if (!on) { Condition = null; _block = -1; RestoreAll(); }
        }
        _log.LogInformation("Stutter experiment {State}", on ? "on" : "off");
    }

    /// <summary>Called every second: advances the blocks while a session is recorded.</summary>
    public void Tick(bool recording)
    {
        lock (_lock)
        {
            if (!On || !recording)
            {
                if (Condition is not null) { Condition = null; _block = -1; RestoreAll(); }
                return;
            }
            var now = DateTime.UtcNow;
            if (_block >= 0 && now - _blockStart < Block) return;
            _block++;
            if (_block % 4 == 0) _order = [.. new[] { 0, 1, 2, 3 }.OrderBy(_ => _rng.Next())];
            var next = _order[_block % 4];
            _blockStart = now;
            if ((next & AppsMoved) == 0) RestoreAll();
            Condition = next;
            _log.LogInformation("Experiment block {Block}: sensors {S}, apps {A}", _block, (next & SensorsOff) != 0 ? "paused" : "on", (next & AppsMoved) != 0 ? "moved" : "normal");
        }
    }

    public bool PauseSensors => Condition is { } c && (c & SensorsOff) != 0;

    /// <summary>Every process scan: moves the listed apps (new windows and helpers too) while the block asks for it.</summary>
    public void Scanned(IReadOnlyList<(int Pid, string Name)> procs)
    {
        lock (_lock)
        {
            if (Condition is not { } c || (c & AppsMoved) == 0)
            {
                if (_moved.Count > 0) RestoreAll();
                return;
            }
            var alive = new HashSet<int>();
            foreach (var (pid, name) in procs)
            {
                if (!Apps.Contains(name)) continue;
                alive.Add(pid);
                if (_moved.ContainsKey(pid)) continue;
                var h = OpenProcess(0x1000 /* QUERY_LIMITED */ | 0x2000 /* SET_LIMITED */, false, pid);
                if (h == 0) continue;
                if (Pulso.OffVcache.MoveOff(h, true)) _moved[pid] = h;
                else CloseHandle(h);
            }
            foreach (var pid in _moved.Keys.Where(p => !alive.Contains(p)).ToList())
            {
                CloseHandle(_moved[pid]);
                _moved.Remove(pid);
            }
        }
    }

    private void RestoreAll()
    {
        foreach (var (_, h) in _moved)
        {
            try { Pulso.OffVcache.MoveOff(h, false); } catch { /* exited */ }
            CloseHandle(h);
        }
        _moved.Clear();
    }

    public void Dispose() { lock (_lock) RestoreAll(); }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint h);
}
