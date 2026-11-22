using System.Diagnostics;
using System.Globalization;

namespace Pulso.Agent.Frames;

public readonly record struct Frame(int Pid, string App, double Ms, double? GpuBusy, double? CpuBusy, double? Latency);

/// <summary>
/// Runs PresentMon (Intel, ETW-based: nothing is injected into the game, so anti-cheats are not involved)
/// and turns its CSV stream into <see cref="Frame"/>s. Restarts it if it stops.
/// </summary>
public sealed class PresentMonReader(FrameHub hub, ILogger<PresentMonReader> log) : BackgroundService
{
    public string Status { get; private set; } = "starting";
    private Process? _proc;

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
        foreach (var a in new[] { "--output_stdout", "--no_console_stats", "--v2_metrics", "--no_track_input",
                     "--session_name", "PulsoAgent", "--stop_existing_session",
                     "--exclude", "Pulso.Agent.exe", "--exclude", "dwm.exe" })
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start PresentMon");
        _proc = p;
        ChildJob.Adopt(p);
        Pulso.OffVcache.Apply(p); // off the game's V-Cache cores
        _ = Task.Run(async () => { while (await p.StandardError.ReadLineAsync(ct) is { } e) log.LogDebug("PresentMon: {Line}", e); }, ct);
        using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { /* already gone */ } });

        int iApp = -1, iPid = -1, iFt = -1, iGpu = -1, iCpu = -1, iLat = -1;
        Status = "running";
        while (await p.StandardOutput.ReadLineAsync(ct) is { } line)
        {
            if (line.StartsWith("Application,", StringComparison.Ordinal))
            {
                var h = line.Split(',');
                int Col(params string[] names) { foreach (var n in names) { var i = Array.IndexOf(h, n); if (i >= 0) return i; } return -1; }
                iApp = Col("Application"); iPid = Col("ProcessID");
                iFt = Col("FrameTime", "MsBetweenPresents"); iGpu = Col("GPUBusy", "MsGPUBusy");
                iCpu = Col("CPUBusy", "MsCPUBusy"); iLat = Col("DisplayLatency", "MsUntilDisplayed");
                continue;
            }
            if (iFt < 0) continue;
            var c = line.Split(',');
            if (c.Length <= iFt) continue;
            if (!double.TryParse(c[iFt], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) || ms <= 0 || ms > 5000) continue;
            int.TryParse(c[iPid], out var pid);
            hub.Add(new Frame(pid, c[iApp], ms, Num(c, iGpu), Num(c, iCpu), Num(c, iLat)));
        }
        Status = p.HasExited && p.ExitCode != 0 ? $"exit {p.ExitCode}" : "stopped";
    }

    private static double? Num(string[] c, int i) =>
        i >= 0 && i < c.Length && double.TryParse(c[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    public override async Task StopAsync(CancellationToken ct)
    {
        try { if (_proc is { HasExited: false }) _proc.Kill(true); } catch { /* ignore */ }
        await base.StopAsync(ct);
    }
}
