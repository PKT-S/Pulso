namespace Pulso.Agent;

// Wire format for the dashboard. Nullable means "not available on this machine / right now":
// the UI prints a dash, never a fake zero.

public sealed record LiveSnapshot
{
    public long Now { get; set; }
    public LiveGame? Game { get; set; }
    /// <summary>New frames since the previous message for this client: [t seconds, frametime ms].</summary>
    public List<double[]> Frames { get; set; } = [];
    public double? Fps { get; set; }
    public double? Low1 { get; set; }
    public double? Low01 { get; set; }
    public double? Frametime { get; set; }
    public double? GpuBusy { get; set; }
    public double? Latency { get; set; }
    /// <summary>PC latency reported by NVIDIA Reflex games (ms); null when the game does not report it.</summary>
    public double? PcLatency { get; set; }
    public double? Pacing { get; set; }
    public GpuInfo Gpu { get; set; } = new();
    public CpuInfo Cpu { get; set; } = new();
    public RamInfo Ram { get; set; } = new();
    public DiskInfo? Disk { get; set; }
    public NetInfo Net { get; set; } = new();
    public AgentInfo Agent { get; set; } = new();
    public ExperimentInfo Experiment { get; set; } = new();
    public List<StutterEvent> Events { get; set; } = [];
    public int Stutters60 { get; set; }
}

public sealed class LiveGame
{
    public string Name { get; set; } = "";
    public string Exe { get; set; } = "";
    public int Pid { get; set; }
    public long SessionId { get; set; }
    public long SessionStart { get; set; }
    public bool Recording { get; set; }
    /// <summary>Not the foreground window (alt-tab): its frames are not counted and its slow frames are not stutters.</summary>
    public bool Background { get; set; }
    /// <summary>Seconds Windows has been composing the game without a break (0 while it has the screen to itself).</summary>
    public int Composed { get; set; }
    /// <summary>The program whose window appeared over the game when that started (exe name), if one did.</summary>
    public string? Over { get; set; }
}

public sealed class GpuInfo
{
    public string? Name { get; set; }
    public double? Temp { get; set; }
    public double? Hotspot { get; set; }
    public double? Power { get; set; }
    public double? PowerLimit { get; set; }
    public double? Clock { get; set; }
    /// <summary>The highest graphics clock the card allows, MHz.</summary>
    public double? ClockMax { get; set; }
    public double? Load { get; set; }
    public double? Vram { get; set; }
    public double? VramTotal { get; set; }
    public string? Limit { get; set; }
    public string? Driver { get; set; }
    /// <summary>The card's fans: the fastest one's speed (0 when they stop at idle) and its duty, %.</summary>
    public double? FanRpm { get; set; }
    public double? FanPct { get; set; }
}

/// <summary>A fan or pump header on the motherboard that reports a speed.</summary>
public sealed class FanInfo
{
    public string Name { get; set; } = "";
    public double Rpm { get; set; }
    public double? Pct { get; set; }
}

public sealed class CpuInfo
{
    public string? Name { get; set; }
    public double? Temp { get; set; }
    public double? Power { get; set; }
    public double[] Cores { get; set; } = [];
    public int Ccds { get; set; } = 1;
    public int? VcacheCcd { get; set; }
    public int? GameCcd { get; set; }
    /// <summary>Average core load of each CCD (two-CCD parts).</summary>
    public double[]? CcdLoad { get; set; }
    /// <summary>Share (0–1) of the logical processors of the CCD without V-Cache that Windows has parked.</summary>
    public double? OtherParked { get; set; }
    /// <summary>The fastest core's clock now, MHz (its effective clock: what it really ran at).</summary>
    public double? Clock { get; set; }
    /// <summary>The CPU's top boost clock, MHz (from the model; otherwise the highest seen).</summary>
    public double? ClockMax { get; set; }
    /// <summary>The motherboard's fan and pump headers (an AIO's pump and radiator fans are among them). Read only.</summary>
    public FanInfo[]? Fans { get; set; }
}

public sealed class RamInfo
{
    public double? Used { get; set; }
    public double? Total { get; set; }
    public double? Available { get; set; }
    /// <summary>Task Manager's breakdown, GB: modified (waiting to be written), standby cache, free.</summary>
    public double? Modified { get; set; }
    public double? Standby { get; set; }
    public double? Free { get; set; }
    public double? Commit { get; set; }
    public double? CommitLimit { get; set; }
    /// <summary>The most committed since Windows started, GB.</summary>
    public double? CommitPeak { get; set; }
    /// <summary>The paging files (path, size, in use, peak; GB), and how they are set: "auto", "system", "custom:min-max" (MB), "none".</summary>
    public List<PageFileInfo> PageFiles { get; set; } = [];
    public string? PageFileMode { get; set; }
    /// <summary>RAM holding compressed pages (Task Manager's «Comprimida»), GB.</summary>
    public double? Compressed { get; set; }
    /// <summary>Hard faults per second of every program together, and the one with the most. Reading files mapped in
    /// memory counts too: they only mean RAM running short when <see cref="Tight"/>.</summary>
    public double? HardFaults { get; set; }
    public RamFaults? FaultsTop { get; set; }
    /// <summary>RAM running short: 85 % or more in use. Not the commit charge: at its limit programs fail to get memory,
    /// but with RAM free nothing is paged out. The same rule as <see cref="TightSql"/>, for what was recorded.</summary>
    public bool Tight => Total > 0 && Used >= Total * 0.85;
    /// <summary><see cref="Tight"/> over a row of samples (alias x); $rt = the installed RAM, 0 if unknown.</summary>
    public const string TightSql = "($rt > 0 AND x.ram_used >= $rt * 0.85)";
    public RamGame? Game { get; set; }
    /// <summary>The program using the most RAM apart from the game (and Windows itself).</summary>
    public RamProcess? TopOther { get; set; }
    public List<RamProcess> Top { get; set; } = [];
    public List<RamModule> Modules { get; set; } = [];
    /// <summary>RAM in use, one value per second, oldest first (2 min).</summary>
    public double?[] History { get; set; } = [];
}

public sealed class PageFileInfo
{
    public string Path { get; set; } = "";
    public double Size { get; set; }
    public double Used { get; set; }
    public double Peak { get; set; }
}

public sealed class RamGame
{
    public string Name { get; set; } = "";
    public double? Gb { get; set; }
    public double? HardFaults { get; set; }
    /// <summary>Highest private RAM of the game since it started.</summary>
    public double? Peak { get; set; }
    /// <summary>The game's RAM since it started, one value every <see cref="Step"/> seconds (at most 360 values).</summary>
    public double[] History { get; set; } = [];
    public int Step { get; set; } = 10;
}

/// <summary>A program and its hard faults per second.</summary>
public sealed class RamFaults
{
    public string Name { get; set; } = "";
    public double PerSecond { get; set; }
}

public sealed class RamProcess
{
    public string Name { get; set; } = "";
    public double Gb { get; set; }
    public int Count { get; set; }
}

public sealed class RamModule
{
    public string Slot { get; set; } = "";
    public double Gb { get; set; }
    public string? Type { get; set; }
    public int? RatedSpeed { get; set; }
    public int? ConfiguredSpeed { get; set; }
    public string? Maker { get; set; }
    public string? Part { get; set; }
    /// <summary>The speed printed on the kit (from the part number), i.e. its EXPO/XMP profile.</summary>
    public int? KitSpeed { get; set; }
}

/// <summary>The disk the game runs from (without a game, the one Windows is on).</summary>
public sealed class DiskInfo
{
    public int Number { get; set; }
    /// <summary>The model, as the disk reports it ("Force MP600").</summary>
    public string? Name { get; set; }
    /// <summary>"NVMe", "SSD" or "HDD".</summary>
    public string? Kind { get; set; }
    public string Letters { get; set; } = "";
    /// <summary>The game is installed on it.</summary>
    public bool ForGame { get; set; }
    /// <summary>MB/s now.</summary>
    public double? Read { get; set; }
    public double? Write { get; set; }
    /// <summary>Share of the last second it was working, %.</summary>
    public double? Busy { get; set; }
    /// <summary>How long a read or write took on average, ms; reads and writes apart; requests waiting now.</summary>
    public double? Latency { get; set; }
    public double? ReadLatency { get; set; }
    public double? WriteLatency { get; set; }
    public double? Queue { get; set; }
    /// <summary>GB, of its volumes.</summary>
    public double? Free { get; set; }
    public double? Total { get; set; }
    /// <summary>SMART: temperature and the one it warns at, °C; life left, %; data written, TB; hours on.</summary>
    public double? Temp { get; set; }
    public double? TempWarn { get; set; }
    public double? Life { get; set; }
    public double? Written { get; set; }
    public double? Hours { get; set; }
    /// <summary>What the game reads now, MB/s, and in all since it started, GB.</summary>
    public double? GameRead { get; set; }
    public double? GameReadTotal { get; set; }
    /// <summary>One value per second, oldest first (2 min), MB/s.</summary>
    public double?[] ReadHistory { get; set; } = [];
    public double?[] WriteHistory { get; set; } = [];
    public double?[]? GameHistory { get; set; }
}

public sealed class NetInfo
{
    public string Target { get; set; } = "internet"; // "game" | "internet"
    public string TargetName { get; set; } = "1.1.1.1";
    public string? Server { get; set; }
    public bool ServerAnswersPing { get; set; } = true;
    public double? Ping { get; set; }
    public double? Jitter { get; set; }
    public double? Loss { get; set; }
    public double? GatewayPing { get; set; }
    public double? InternetPing { get; set; }
    /// <summary>Each on its own (the shown ones above mix them): the game server's, while it is known and answers
    /// ping, and the internet's (1.1.1.1). Last reading, jitter, loss, usual (median), a minute of history.</summary>
    public double? ServerPing { get; set; }
    public double? ServerJitter { get; set; }
    public double? ServerLoss { get; set; }
    public double? ServerUsual { get; set; }
    public double?[] ServerHistory { get; set; } = [];
    public double? InternetJitter { get; set; }
    public double? InternetLoss { get; set; }
    public double? InternetUsual { get; set; }
    public double?[] InternetHistory { get; set; } = [];
    /// <summary>The server is lagging right now while the internet is fine (<see cref="Net.ServerLag"/>), and how many
    /// times it has in this game.</summary>
    public bool ServerLagging { get; set; }
    public int ServerLags { get; set; }
    /// <summary>"cable", "wifi" or null.</summary>
    public string? Link { get; set; }
    /// <summary>On Wi‑Fi: the signal as Windows shows it (0–100 %), its RSSI (dBm) and channel (<see cref="Net.Wifi"/>).</summary>
    public int? WifiSignal { get; set; }
    public int? WifiRssi { get; set; }
    public int? WifiChannel { get; set; }
    public double? Down { get; set; }
    public double? Up { get; set; }
    public double?[] History { get; set; } = [];
}

public sealed class AgentInfo
{
    public double Ram { get; set; }
    public double Cpu { get; set; }
    public bool Elevated { get; set; }
    public bool PawnIo { get; set; }
    public string PresentMon { get; set; } = "starting";
    /// <summary>DPC/ISR measurement: off (not administrator), idle (no game), running, error.</summary>
    public string Drivers { get; set; } = "off";
    /// <summary>Frame times come from PresentMon's own clock (exact) rather than their arrival.</summary>
    public bool PreciseTimes { get; set; }
}

public sealed class ExperimentInfo
{
    public bool On { get; set; }
    /// <summary>Bit 0: sensors paused; bit 1: apps moved off the V-Cache cores. Null outside a recorded session.</summary>
    public int? Condition { get; set; }
    public int SecondsLeft { get; set; }
}

public sealed class StutterEvent
{
    public long Id { get; set; }
    public long At { get; set; }
    public double Ms { get; set; }
    public string Cause { get; set; } = "";
    public string Detail { get; set; } = "";
}

public sealed class SessionSummary
{
    public long Id { get; set; }
    public string Exe { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The game has an icon at /api/icons/{exe}.</summary>
    public bool Icon { get; set; }
    public long Start { get; set; }
    public double Minutes { get; set; }
    public double? Fps { get; set; }
    public double? Low { get; set; }
    public double? Low01 { get; set; }
    public double? GpuMax { get; set; }
    public double? CpuMax { get; set; }
    public double? Ping { get; set; }
    public int Stutters { get; set; }
    public string? Server { get; set; }
    public string? Driver { get; set; }
    public double? GameRamMax { get; set; }
    public double? RamMax { get; set; }
    public int? RamSpeed { get; set; }
    public string? GameVersion { get; set; }
    public string? OsBuild { get; set; }
    public double? PcLatency { get; set; }
    /// <summary>Average GPU and CPU temperature while the GPU was at 90 % or more (null: never).</summary>
    public double? GpuHot { get; set; }
    public double? CpuHot { get; set; }
    public string? NetLink { get; set; }
    /// <summary>Minutes out of the game (alt-tab, the Start menu, another window in front); null on sessions recorded before it was kept.</summary>
    public double? AwayMinutes { get; set; }
    /// <summary>Your note on it, if you wrote one.</summary>
    public string? Note { get; set; }
    /// <summary>The overlays that hooked into the game (Discord, Steam, NVIDIA…), comma-separated; null before 2026-12-17.</summary>
    public string? Overlays { get; set; }
    /// <summary>Energy the graphics card and the CPU used over it (Wh); the CPU's only since 2026-12-17.</summary>
    public double? GpuWh { get; set; }
    public double? CpuWh { get; set; }
    /// <summary>Its second-by-second detail was removed to save space: it cannot be replayed.</summary>
    public bool Trimmed { get; set; }
}

public sealed class SessionSeriesDto
{
    public int Step { get; set; }
    public List<double> T { get; set; } = [];
    public List<double?> Fps { get; set; } = [];
    public List<double?> Gpu { get; set; } = [];
    public List<double?> Cpu { get; set; } = [];
    public List<double?> Ping { get; set; } = [];
    public List<double?> GameRam { get; set; } = [];
    public List<double?> Ram { get; set; } = [];
    /// <summary>The game's hard faults per second, the worst of each bucket; and only those of the seconds with RAM
    /// running short (<see cref="RamInfo.Tight"/>): the rest is the game reading its files.</summary>
    public List<double?> HardFaults { get; set; } = [];
    public List<double?> Paging { get; set; } = [];
    /// <summary>Average load of CCD0 and CCD1, the share of the non-V-Cache CCD parked, and the share of seconds the
    /// game was on CCD1 (0 = always on CCD0), per bucket. Empty for sessions recorded before they existed.</summary>
    public List<double?> Ccd0 { get; set; } = [];
    public List<double?> Ccd1 { get; set; } = [];
    public List<double?> OtherParked { get; set; } = [];
    public List<double?> GameCcd { get; set; } = [];
    /// <summary>The game server's and the internet's pings each on its own, per bucket, and the server's lags found
    /// second by second (<see cref="Net.ServerLag"/>). Empty for sessions recorded before 2026-11-29.</summary>
    public List<double?> Server { get; set; } = [];
    public List<double?> Internet { get; set; } = [];
    public List<Net.ServerLag.Episode> ServerLags { get; set; } = [];
    /// <summary>Share of each bucket's seconds out of the game (0–1). Empty for sessions recorded before it was kept.</summary>
    public List<double?> Away { get; set; } = [];
    public List<SeriesEvent> Events { get; set; } = [];
}

public sealed class SeriesEvent
{
    public long Id { get; set; }
    public double T { get; set; }
    public double Ms { get; set; }
    public string Cause { get; set; } = "";
    public string Detail { get; set; } = "";
    // Since 2026-11-27 (null before): exact time, the frame's timings, drivers, Pulso's own reads, the experiment.
    public bool? Precise { get; set; }
    public double? CpuBusy { get; set; }
    public double? CpuWait { get; set; }
    public double? GpuBusy { get; set; }
    public double? GpuWait { get; set; }
    public int? Mode { get; set; }
    public double? DpcMs { get; set; }
    public string? DpcDriver { get; set; }
    public int? Overlap { get; set; }
    public int? Cond { get; set; }
    /// <summary>The black box is at /api/sessions/{id}/events/{eventId}/box.</summary>
    public bool Box { get; set; }
}

/// <summary>Who held the frames back and the hardware's limits over a period of games (seconds of each code).</summary>
public sealed class HwLimitsDto
{
    /// <summary>Seconds each held the frame rate (Live.HwLimits: 1 GPU, 2 CPU, 3 a cap), in all and per game.</summary>
    public Dictionary<string, int> Bound { get; set; } = [];
    public Dictionary<string, Dictionary<string, int>> ByGame { get; set; } = [];
    /// <summary>Seconds of each GPU limit under load (0 none, 1 power, 2 temperature, 3 hardware).</summary>
    public Dictionary<string, int> GpuLimit { get; set; } = [];
    /// <summary>Seconds with the CPU measured, and with each of its limits: core_full, hot, slow, dpc.</summary>
    public int CpuSeconds { get; set; }
    public int DpcSeconds { get; set; }
    public Dictionary<string, int> Cpu { get; set; } = [];
    public Dictionary<string, double> Figures { get; set; } = [];
    /// <summary>The first second measured so (older games have none of it), Unix ms.</summary>
    public long? Since { get; set; }
    public List<HwProc> Procs { get; set; } = [];
    /// <summary>Memory and disk: seconds measured, and with each limit (ram_full, commit_full, hard_faults,
    /// game_paging; busy, slow, queue, hot). MemSince: as <see cref="Since"/>, for them.</summary>
    public int MemSeconds { get; set; }
    /// <summary>Seconds with the whole PC's hard faults counted (until 2026-12-11 pages were kept instead).</summary>
    public int FaultSeconds { get; set; }
    public int DiskSeconds { get; set; }
    public Dictionary<string, int> Mem { get; set; } = [];
    public Dictionary<string, int> Disk { get; set; } = [];
    public long? MemSince { get; set; }
    /// <summary>The memory and the disk now: paging files and how they are set, the disk's model, space and health.</summary>
    public RamInfo? Ram { get; set; }
    public DiskInfo? DiskNow { get; set; }
}

/// <summary>Another program in your games: its usual CPU and at stutters (% of the whole CPU), times blamed, games.</summary>
public sealed record HwProc(string Name, double Normal, double AtStutters, int Flagged, int Sessions);
