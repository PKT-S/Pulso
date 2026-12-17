using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.Extensions.Logging;

namespace Pulso.Agent.Games;

/// <summary>
/// Which overlays hooked into each program (Discord, Steam, NVIDIA, RivaTuner, OBS…): their DLLs loading into it, from
/// the kernel's image-load events. The game's process is never opened (anti-cheats watch who opens it): Windows itself
/// reports every DLL a process loads, and at the start the ones already loaded. Only known overlay DLLs are kept.
/// Needs administrator; without it, nothing is known (null).
/// </summary>
public sealed class Overlays : IDisposable
{
    /// <summary>An overlay's DLL (lower case) → its name as the widget writes it.</summary>
    internal static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["discordhook64.dll"] = "Discord", ["discordhook.dll"] = "Discord",
        ["gameoverlayrenderer64.dll"] = "Steam", ["gameoverlayrenderer.dll"] = "Steam",
        ["nvspcap64.dll"] = "NVIDIA", ["nvspcap.dll"] = "NVIDIA",
        ["rtsshooks64.dll"] = "RivaTuner", ["rtsshooks.dll"] = "RivaTuner",
        ["graphics-hook64.dll"] = "OBS", ["graphics-hook32.dll"] = "OBS",
        ["ow-graphics-hook64.dll"] = "Overwolf",
        ["eosoverlayrenderer-win64-shipping.dll"] = "Epic",
        ["igo64.dll"] = "EA",
        ["specialk64.dll"] = "Special K",
        ["nahimicosd.dll"] = "Nahimic", ["nahimic2osd.dll"] = "Nahimic", ["nahimicosd64.dll"] = "Nahimic",
    };

    private readonly ILogger? _log;
    private TraceEventSession? _etw;
    private readonly object _lock = new();
    private readonly Dictionary<int, HashSet<string>> _byPid = [];

    public Overlays(ILogger? log = null) => _log = log;

    /// <summary>The overlay a DLL path belongs to, if any.</summary>
    internal static string? Of(string? path) =>
        string.IsNullOrEmpty(path) ? null : Known.GetValueOrDefault(Path.GetFileName(path.Replace('/', '\\')));

    public void Start()
    {
        if (_etw is not null || !Environment.IsPrivilegedProcess) return;
        try
        {
            _etw = new TraceEventSession("PulsoAgentImages") { StopOnDispose = true, BufferSizeMB = 1 };
            _etw.EnableKernelProvider(KernelTraceEventParser.Keywords.ImageLoad | KernelTraceEventParser.Keywords.Process);
            var k = _etw.Source.Kernel;
            k.ImageLoad += d => Loaded(d.ProcessID, d.FileName);
            k.ImageDCStart += d => Loaded(d.ProcessID, d.FileName);
            k.ProcessStart += d => { lock (_lock) _byPid.Remove(d.ProcessID); };
            k.ProcessStop += d => { lock (_lock) _byPid.Remove(d.ProcessID); };
            var t = new Thread(() => { try { _etw.Source.Process(); } catch (Exception e) { _log?.LogDebug(e, "etw images stopped"); } })
            { IsBackground = true, Name = "pulso-etw-images" };
            t.Start();
        }
        catch (Exception e)
        {
            _log?.LogInformation("Overlays not traced ({Msg})", e.Message);
            _etw?.Dispose();
            _etw = null;
        }
    }

    private void Loaded(int pid, string? file)
    {
        if (pid <= 0 || Of(file) is not { } name) return;
        lock (_lock)
        {
            if (!_byPid.TryGetValue(pid, out var set)) _byPid[pid] = set = new(StringComparer.OrdinalIgnoreCase);
            set.Add(name);
        }
    }

    /// <summary>The overlays hooked into a process; empty when none, null when not traced (no administrator).</summary>
    public IReadOnlyCollection<string>? For(int pid)
    {
        if (_etw is null || pid <= 0) return null;
        lock (_lock) return _byPid.TryGetValue(pid, out var set) ? [.. set] : [];
    }

    public void Dispose()
    {
        try { _etw?.Dispose(); } catch { /* stopping */ }
        _etw = null;
    }
}
