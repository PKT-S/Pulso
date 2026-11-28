using System.Diagnostics;
using System.Globalization;

namespace Pulso.Agent.Frames;

/// <summary>One presented frame. <paramref name="Qpc"/>: when the CPU started it (QueryPerformanceCounter, the same clock as
/// <see cref="System.Diagnostics.Stopwatch"/>), 0 if PresentMon did not give it. <paramref name="Mode"/>: 1 independent flip
/// (the game owns the screen), 2 composed by Windows (something is drawn over it, or windowed), 0 unknown.</summary>
public readonly record struct Frame(int Pid, string App, double Ms, double? GpuBusy, double? CpuBusy, double? Latency,
                                    long Qpc = 0, double? CpuWait = null, double? GpuWait = null, byte Mode = 0, double? PcLatency = null);

/// <summary>
/// Runs PresentMon (Intel, ETW-based: nothing is injected into the game, so anti-cheats are not involved)
/// and turns its CSV stream into <see cref="Frame"/>s. Restarts it if it stops.
/// </summary>
public sealed class PresentMonReader(FrameHub hub, ILogger<PresentMonReader> log) : BackgroundService
{
    public string Status { get; private set; } = "starting";
    private Process? _proc;
    private bool _qpc = true;

    private static readonly string Exe = Path.Combine(AppContext.BaseDirectory, "tools", "PresentMon.exe");
    /// <summary>PresentMon 2.6.0 (Intel, Authenticode-signed). Checked before every start; any other file is refused.</summary>
    private const string Sha256 = "B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF";

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!File.Exists(Exe)) { Status = "missing"; log.LogWarning("PresentMon.exe not found at {Path}", Exe); return; }
        while (!ct.IsCancellationRequested)
        {
            try { await RunOnce(ct); }
            catch (OperationCanceledException) { break; }
            catch (Exception e) { log.LogWarning(e, "PresentMon failed"); }
            if (ct.IsCancellationRequested) break;
            Status = "restarting";
            await Task.Delay(TimeSpan.FromSeconds(5), ct).ContinueWith(_ => { });
        }
    }

    private async Task RunOnce(CancellationToken ct)
    {
        if (!string.Equals(Security.Sha256(Exe), Sha256, StringComparison.OrdinalIgnoreCase))
        {
            Status = "integrity";
            log.LogError("PresentMon.exe does not match the expected SHA-256: not starting it");
            await Task.Delay(Timeout.Infinite, ct);
        }
        var psi = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        // Frame start times on the QPC clock, so a stutter is placed where it happened and not when PresentMon delivered
        // it (it hands frames over in batches up to ~1 s late). Dropped if this PresentMon refuses the option.
        if (_qpc) psi.ArgumentList.Add("--qpc_time");
        // Classic columns: only they carry MsPCLatency, the latency NVIDIA Reflex games report (--track_pc_latency).
        foreach (var a in new[] { "--output_stdout", "--no_console_stats", "--track_pc_latency", "--no_track_input",
                     "--session_name", "PulsoAgent", "--stop_existing_session",
                     "--exclude", "Pulso.Agent.exe", "--exclude", "dwm.exe" })
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start PresentMon");
        _proc = p;
        ChildJob.Adopt(p);
        Pulso.OffVcache.Apply(p); // off the game's V-Cache cores
        _ = Task.Run(async () => { while (await p.StandardError.ReadLineAsync(ct) is { } e) log.LogDebug("PresentMon: {Line}", e); }, ct);
        using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { /* already gone */ } });

        var csv = new PresentMonCsv();
        var started = Environment.TickCount64;
        var lines = 0L;
        Status = "running";
        while (await p.StandardOutput.ReadLineAsync(ct) is { } line)
        {
            if (csv.TryHeader(line)) continue;
            if (csv.Row(line) is not { } frame) continue;
            lines++;
            hub.Add(frame);
        }
        // A PresentMon that does not know --qpc_time stops at once without output: start it again without the option.
        if (_qpc && lines == 0 && Environment.TickCount64 - started < 5000 && p.HasExited && p.ExitCode != 0)
        {
            _qpc = false;
            log.LogWarning("PresentMon refused --qpc_time; stutter times will be the arrival times");
        }
        Status = p.HasExited && p.ExitCode != 0 ? $"exit {p.ExitCode}" : "stopped";
    }

    public override async Task StopAsync(CancellationToken ct)
    {
        try { if (_proc is { HasExited: false }) _proc.Kill(true); } catch { /* ignore */ }
        await base.StopAsync(ct);
    }
}
