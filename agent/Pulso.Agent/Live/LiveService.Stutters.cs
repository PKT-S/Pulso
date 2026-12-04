using System.Diagnostics;
using System.IO.Compression;
using Pulso.Agent.Frames;
using Pulso.Agent.Sensors;
using Pulso.Agent.Sessions;

namespace Pulso.Agent.Live;

/// <summary>
/// Stutter analysis. A stutter is shown at once with a first guess; about 2 s later, when the frames after it have
/// arrived, it is analysed with everything measured at that exact moment (PresentMon's own clock): the frame's CPU
/// and GPU times, drivers holding a CPU, a change in how Windows presents the game, other programs above their normal,
/// Pulso's own hardware reads, memory, network. Then it is saved with its black box (the 2 s before and after).
/// </summary>
public sealed partial class LiveService
{
    private static readonly long Sec = Stopwatch.Frequency;
    private readonly object _pendLock = new();
    private readonly List<Pending> _pending = [];

    private sealed record Pending(FrameHub.BoxFrame F, double Median, long Id, long Arrived, bool Precise,
                                  double? Ping, double? PingMedian, string Server, double? Vram, double? VramTotal,
                                  double? HardFaults, bool RamTight, string? RamOther, double? RamAvailable, double? Down, double? Up,
                                  double? Internet, double? InternetUsual);

    /// <summary>On PresentMon's thread: the stutter appears live straight away; the analysis comes later.</summary>
    private void OnStutter(FrameHub.BoxFrame f, double median)
    {
        var now = Stopwatch.GetTimestamp();
        var id = Interlocked.Increment(ref _eventId);
        var gpuFirst = !float.IsNaN(f.GpuBusy) && f.GpuBusy >= f.Ms * 0.8;
        var at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - (now - f.Qpc) * 1000 / Sec;
        var ev = new StutterEvent { Id = id, At = at, Ms = Math.Round(f.Ms), Cause = gpuFirst ? "Pico de GPU" : "Pico de CPU", Detail = "analizando…" };
        lock (_evLock)
        {
            _events.Insert(0, ev);
            if (_events.Count > 20) _events.RemoveAt(_events.Count - 1);
        }
        var mem = _mem.Current;
        var tight = mem is { Available: { } av, Total: { } tot } && tot > 0 && av / tot < 0.15
                    || mem is { Commit: { } cm, CommitLimit: { } cl } && cl > 0 && cm / cl > 0.9;
        var other = _mem.TopOther;
        var gpu = _reading?.Gpu;
        var p = new Pending(f, median, id, now, _hub.Last.Precise, _net.CurrentPing, _net.RecentMedian(), _net.Server?.ToString() ?? "1.1.1.1",
            gpu?.Vram, gpu?.VramTotal, _mem.GameHardFaults, tight, other is { Gb: >= 1 } o ? $"{o.Name} ocupaba {o.Gb:0.0} GB" : null, mem.Available,
            _net.Rate.Down, _net.Rate.Up, _net.Pings.Internet, _net.Usual.Internet);
        lock (_pendLock) { if (_pending.Count < 64) _pending.Add(p); }
    }

    /// <summary>Analyses the stutters whose 2 s afterwards have arrived (all of them with <paramref name="all"/>).</summary>
    private void FinishStutters(bool all)
    {
        List<Pending> ready;
        var last = _hub.Last.Qpc;
        var now = Stopwatch.GetTimestamp();
        lock (_pendLock)
        {
            if (_pending.Count == 0) return;
            ready = _pending.Where(p => all || last >= p.F.EndQpc + 2 * Sec || now - p.Arrived > 5 * Sec).ToList();
            foreach (var p in ready) _pending.Remove(p);
        }
        foreach (var p in ready)
        {
            try { Analyse(p); }
            catch (Exception e) { _log.LogWarning(e, "stutter analysis failed"); }
        }
    }

    private void Analyse(Pending p)
    {
        var f = p.F;
        double ms = f.Ms, excess = ms - p.Median;
        var frames = _hub.Box(f.Qpc - 2 * Sec, f.Qpc + 2 * Sec);
        var dpc = _dpc.Window(f.Qpc, f.EndQpc);
        var unusual = _procs.Unusual(f.EndQpc, count: _rec.Active);
        var upkeep = _procs.Maintenance(f.EndQpc);
        var overlap = AgentActivity.Overlap(f.Qpc, f.EndQpc);
        int before = Majority(frames, f.Qpc - Sec, f.Qpc - 1), after = Majority(frames, f.Qpc, f.Qpc + Sec);
        double? cb = N(f.CpuBusy), cw = N(f.CpuWait), gb = N(f.GpuBusy), gw = N(f.GpuWait);
        string cause, detail;
        string? driver = null;

        if (p.PingMedian is { } pm && (p.Ping is null || p.Ping > pm * 2 && p.Ping > pm + 30))
        {
            cause = "Pico de ping";
            detail = p.Ping is null ? $"ping perdido con {p.Server}" : $"{p.Ping:0} ms con {p.Server} (normal {pm:0} ms)";
            // the server alone, or the line too: internet (1.1.1.1) measured at the same moment says which
            if (p.Server != "1.1.1.1" && p is { Internet: { } inet, InternetUsual: { } iu })
                detail += Net.ServerLag.High(inet, iu)
                    ? $"; internet también subió ({inet:0} ms, normal {iu:0} ms): es tu conexión, no el servidor"
                    : $"; internet iba normal ({inet:0} ms): fue el servidor";
            // a game needs well under 1 Mb/s: more than that is something else filling the line (bufferbloat)
            if (p.Down >= 10 || p.Up >= 3)
                detail += $"; el PC estaba {(p.Down >= 10 ? $"descargando {p.Down:0} Mb/s" : $"subiendo {p.Up:0} Mb/s")} a la vez (otra descarga o una actualización llenaba la conexión)";
        }
        else if (gb is { } g && g >= ms * 0.8)
        {
            cause = "Pico de GPU";
            detail = $"la GPU tardó {g:0.#} ms en ese frame";
        }
        else if (dpc is { } d && (d.ExcessMs >= Math.Max(3, excess * 0.3) || d.LongestMs >= 2))
        {
            driver = (d.LongestMs >= 2 ? d.LongestDriver : d.TopDriver) ?? d.LongestDriver ?? "?";
            cause = "Driver";
            detail = $"{DpcMonitor.Describe(driver)} ocupó una CPU {d.ExcessMs:0.#} ms más de lo normal durante el frame"
                     + (d.LongestMs >= 1 ? $" (de una vez, hasta {d.LongestMs:0.#} ms)" : "");
        }
        else if (before != 0 && after != 0 && before != after)
        {
            cause = "Cambio de presentación";
            detail = after == 2
                ? "Windows pasó a componer el juego: una ventana o un aviso encima, o dejó la pantalla completa"
                : "el juego volvió a tener la pantalla para él solo (flip independiente)";
        }
        else if (cw is { } w && w >= ms * 0.5)
        {
            cause = "Espera al presentar";
            detail = $"el juego esperó {w:0.#} ms a que Windows aceptara el frame (cola de la GPU llena o Windows ocupado)";
        }
        else if (upkeep is { } up)
        {
            cause = "Mantenimiento de Windows";
            detail = $"{up.What} ({up.Name}) usaba {up.Pct:0} % de un núcleo";
        }
        else if (unusual is { } u)
        {
            cause = "Segundo plano";
            detail = $"{u.Name} usaba {u.Pct:0} % de un núcleo (lo normal en esta sesión, {u.Normal:0} %)";
        }
        else if (p is { Vram: { } v, VramTotal: { } vt } && vt > 0 && v / vt >= 0.95)
        {
            cause = $"VRAM al {v / vt * 100:0} %";
            detail = $"{v:0.0} de {vt:0} GB";
        }
        else if (p.HardFaults is >= 300 and var hf)
        {
            if (p.RamTight)
            {
                cause = "Falta de RAM";
                detail = $"el juego leía {hf:0} páginas/s del disco y quedaban {p.RamAvailable:0.0} GB libres" + (p.RamOther is { } ro ? $" ({ro})" : "");
            }
            else
            {
                cause = "Carga desde disco";
                detail = $"el juego leía {hf:0} páginas/s de sus archivos (sobraba RAM): carga de zona o streaming";
            }
        }
        else if (cb is { } c && c >= ms * 0.8)
        {
            cause = "Pico de CPU";
            detail = $"el juego tardó {c:0.#} ms en preparar el frame; ningún driver ni otro programa destacaba";
        }
        else
        {
            cause = "Sin causa clara";
            detail = "ni la CPU, ni la GPU, ni drivers, ni la red: carga de datos o compilación de shaders";
        }
        if ((overlap & AgentActivity.Sensors) != 0) detail += "; coincidió con una lectura de sensores de Pulso";

        lock (_evLock)
        {
            var i = _events.FindIndex(e => e.Id == p.Id);
            if (i >= 0) _events[i] = new StutterEvent { Id = p.Id, At = _events[i].At, Ms = _events[i].Ms, Cause = cause, Detail = detail };
        }

        byte[]? box = null;
        if (_rec.WantsBox && frames.Count > 0)
        {
            var laneFrom = f.Qpc - 2 * Sec;
            box = EncodeBox(f, frames, _dpc.Lane(laneFrom, (int)(4 * Sec / DpcMonitor.LaneSlotTicks)), laneFrom);
        }
        _rec.Stutter(new SessionRecorder.StutterRow(f.Qpc, p.Precise, ms, cause, detail, cb, cw, gb, gw, f.Mode,
            dpc?.ExcessMs is { } wm ? Math.Round(wm, 2) : null, /* above that CPU's usual (raw before 2026-11-28) */ driver ?? dpc?.TopDriver, overlap, _exp.Condition, box));
    }

    private volatile string? _over;

    /// <summary>Windows changed how it shows the game: note what was over it at that moment.</summary>
    private void OnModeChanged(byte mode, long qpc)
    {
        var pid = _hub.TrackedPid;
        if (pid == 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                if (mode != 2) _over = null;
                if (Games.Covers.Take(pid, mode) is not { } snap) return;
                if (mode == 2) _over = snap.Above.FirstOrDefault(w => w.New)?.Exe;
                _rec.Cover(qpc, snap);
                if (mode == 2)
                    _log.LogInformation("Composed from now on; over the game: {Windows}",
                        snap.Above.Count == 0 ? "nothing" : string.Join(", ", snap.Above.Select(w => $"{w.Exe}/{w.Class}{(w.New ? " (new)" : "")}")));
            }
            catch (Exception e) { _log.LogDebug(e, "cover snapshot failed"); }
        });
    }

    private static double? N(float v) => float.IsNaN(v) ? null : Math.Round(v, 2);

    /// <summary>The presentation mode most frames between two times had (0 if none known).</summary>
    private static int Majority(List<FrameHub.BoxFrame> frames, long from, long to)
    {
        int a = 0, b = 0;
        foreach (var x in frames)
        {
            if (x.Qpc < from || x.Qpc > to) continue;
            if (x.Mode == 1) a++; else if (x.Mode == 2) b++;
        }
        return a + b < 5 ? 0 : a >= b ? 1 : 2;
    }

    /// <summary>
    /// Black box, version 1, Brotli-compressed: [1][u16 n] then per frame [i32 µs from the stutter's start][u16 ms×100]
    /// [u16 CPU busy][u16 CPU wait][u16 GPU busy][u16 GPU wait] (×100, 65535 = not measured)[u8 mode], then the driver lane
    /// [i32 µs of its first slot][u16 slots] and per 10 ms slot [u16 ms×100 of DPC/ISR on the busiest CPU].
    /// </summary>
    private static byte[] EncodeBox(FrameHub.BoxFrame f, List<FrameHub.BoxFrame> frames, float[] lane, long laneFrom)
    {
        using var raw = new MemoryStream(frames.Count * 15 + lane.Length * 2 + 16);
        using (var w = new BinaryWriter(raw, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write((byte)1);
            w.Write((ushort)Math.Min(frames.Count, ushort.MaxValue));
            foreach (var x in frames.Take(ushort.MaxValue))
            {
                w.Write((int)((x.Qpc - f.Qpc) * 1_000_000 / Sec));
                w.Write(U(x.Ms)); w.Write(U(x.CpuBusy)); w.Write(U(x.CpuWait)); w.Write(U(x.GpuBusy)); w.Write(U(x.GpuWait));
                w.Write(x.Mode);
            }
            w.Write((int)((laneFrom - f.Qpc) * 1_000_000 / Sec));
            w.Write((ushort)lane.Length);
            foreach (var v in lane) w.Write(U(v));
        }
        using var outp = new MemoryStream();
        using (var br = new BrotliStream(outp, CompressionLevel.Optimal)) br.Write(raw.GetBuffer(), 0, (int)raw.Length);
        return outp.ToArray();
    }

    private static ushort U(float v) => float.IsNaN(v) ? ushort.MaxValue : (ushort)Math.Clamp(Math.Round(v * 100), 0, 65534);
}
