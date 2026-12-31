namespace Pulso.Agent.Live;

/// <summary>
/// Runs each step of the live loop on its own: one that throws is logged and the rest go on. A sensor that keeps failing
/// is tried less and less often (the next second, then 2 s, 4 s… up to a minute) and every second again once it works.
/// Used from the live loop's thread only.
/// </summary>
internal sealed class StepGuard(ILogger log, TimeProvider? time = null)
{
    private const double MaxWaitS = 60;
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, Failing> _failing = [];

    /// <summary>A step failing now: how many times in a row, when it last did and how long to leave it alone since.</summary>
    private readonly record struct Failing(int Count, long At, TimeSpan Wait);

    /// <summary>A reading that can wait: spaced out while it fails. False when it failed or was not tried.</summary>
    public bool Sensor(string step, Action body)
    {
        if (_failing.TryGetValue(step, out var f) && _time.GetElapsedTime(f.At) < f.Wait) return false;
        return Run(step, body, spaced: true);
    }

    /// <summary>A step that must not be missed (detection, recording, publishing): tried every time. False when it failed.</summary>
    public bool Always(string step, Action body) => Run(step, body, spaced: false);

    private bool Run(string step, Action body, bool spaced)
    {
        try { body(); }
        catch (Exception e)
        {
            var count = _failing.GetValueOrDefault(step).Count + 1;
            var wait = spaced ? WaitAfter(count) : TimeSpan.Zero;
            _failing[step] = new Failing(count, _time.GetTimestamp(), wait);
            log.LogWarning(e, "{Step} failed", step);
            return false;
        }
        // a warning with a fixed text, so the log groups it too when a step keeps failing and coming back
        if (_failing.Remove(step)) log.LogWarning("{Step} works again", step);
        return true;
    }

    /// <summary>None after the first failure (it is tried again the next second), then 2 s, 4 s, 8 s… up to a minute.</summary>
    private static TimeSpan WaitAfter(int failures) =>
        failures <= 1 ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(MaxWaitS, Math.Pow(2, failures - 1)));
}
