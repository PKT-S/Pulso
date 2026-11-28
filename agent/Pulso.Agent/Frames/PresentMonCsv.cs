using System.Globalization;

namespace Pulso.Agent.Frames;

/// <summary>
/// PresentMon's CSV, one line at a time: the header says where each column is (classic or v2 names), each row becomes a
/// Frame. Kept apart from the process handling so it can be tested on its own.
/// </summary>
internal sealed class PresentMonCsv
{
    private int _app = -1, _pid = -1, _ft = -1, _gpu = -1, _cpu = -1, _lat = -1, _qpc = -1, _cw = -1, _gw = -1, _mode = -1, _until = -1, _pcl = -1;

    /// <summary>True (and the columns learnt) when the line is a header.</summary>
    public bool TryHeader(string line)
    {
        if (!line.StartsWith("Application,", StringComparison.Ordinal)) return false;
        var h = line.Split(',');
        int Col(params string[] names) { foreach (var n in names) { var i = Array.IndexOf(h, n); if (i >= 0) return i; } return -1; }
        _app = Col("Application"); _pid = Col("ProcessID");
        // the frame time from one frame's CPU start to the next (what the v2 FrameTime is)
        _ft = Col("FrameTime", "MsBetweenAppStart", "MsBetweenPresents"); _gpu = Col("GPUBusy", "MsGPUBusy");
        _cpu = Col("CPUBusy", "MsCPUBusy"); _lat = Col("DisplayLatency"); _until = Col("MsUntilDisplayed");
        _pcl = Col("PCLatency", "MsPCLatency");
        _qpc = Col("CPUStartQPC", "TimeInQPC"); _cw = Col("CPUWait", "MsCPUWait"); _gw = Col("GPUWait", "MsGPUWait");
        _mode = Col("PresentMode");
        return true;
    }

    /// <summary>The frame in a data row, or null (no header yet, a frame time missing or out of range).</summary>
    public Frame? Row(string line)
    {
        if (_ft < 0 || _app < 0) return null;
        var c = line.Split(',');
        if (c.Length <= _ft || c.Length <= _app) return null;
        if (!double.TryParse(c[_ft], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) || ms <= 0 || ms > 5000) return null;
        int pid = 0;
        if (_pid >= 0 && _pid < c.Length) int.TryParse(c[_pid], out pid);
        long qpc = 0;
        if (_qpc >= 0 && _qpc < c.Length) long.TryParse(c[_qpc], NumberStyles.Integer, CultureInfo.InvariantCulture, out qpc);
        double? cpu = Num(c, _cpu), cw = Num(c, _cw);
        // from the CPU starting the frame to it being on screen: v2 gives it whole; classic, as CPU busy + wait + until displayed
        var lat = _lat >= 0 ? Num(c, _lat) : Num(c, _until) is { } until && cpu is { } cb && cw is { } w ? cb + w + until : null;
        var pcl = Num(c, _pcl);
        return new Frame(pid, c[_app], ms, Num(c, _gpu), cpu, lat, qpc, cw, Num(c, _gw), Mode(c, _mode), pcl is > 0 and < 1000 ? pcl : null);
    }

    /// <summary>"Hardware: Independent Flip", "Hardware Composed: Independent Flip" → 1; "Composed: Flip", "Composed: Copy…" → 2.</summary>
    internal static byte Mode(string[] c, int i)
    {
        if (i < 0 || i >= c.Length) return 0;
        var m = c[i];
        if (m.StartsWith("Hardware", StringComparison.Ordinal)) return 1;
        return m.StartsWith("Composed", StringComparison.Ordinal) ? (byte)2 : (byte)0;
    }

    private static double? Num(string[] c, int i) =>
        i >= 0 && i < c.Length && double.TryParse(c[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
}
