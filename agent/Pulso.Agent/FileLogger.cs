using System.Text;
using Pulso.Agent.Storage;

namespace Pulso.Agent;

/// <summary>
/// Minimal file logger: agent.log in the data folder. When it would pass 1 MB it becomes agent.old.log (replacing the one
/// before) and a new one starts. Warnings and errors carry their exception whole (the ones inside it and the stack trace);
/// the same one again within a minute is only counted, and the count written.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    public static readonly string Path = System.IO.Path.Combine(Db.Folder, "agent.log");
    private const long DefaultMaxBytes = 1_000_000;
    /// <summary>An entry longer than this is cut (a very deep stack trace).</summary>
    private const int MaxEntryChars = 8000;
    private const int MaxTracked = 100;
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromMinutes(1);

    private readonly string _path;
    private readonly long _maxBytes;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly Dictionary<string, Repeat> _repeats = [];

    /// <summary>An error written at <paramref name="At"/>, and how many more times it came since, the last at <paramref name="Last"/>.</summary>
    private readonly record struct Repeat(string Head, long At, int More, DateTimeOffset Last);

    public FileLoggerProvider() : this(Path, DefaultMaxBytes) => Security.EnsureDataFolder();

    /// <summary>A log at another path (the tests use a temporary one).</summary>
    internal FileLoggerProvider(string path, long maxBytes, TimeProvider? time = null)
    {
        _path = path; _maxBytes = maxBytes; _time = time ?? TimeProvider.System;
        OldPath = System.IO.Path.ChangeExtension(path, ".old.log");
    }

    /// <summary>The log before this one.</summary>
    internal string OldPath { get; }

    public ILogger CreateLogger(string category) => new L(this, category[(category.LastIndexOf('.') + 1)..]);

    /// <summary>Writes the counts still waiting.</summary>
    public void Dispose() { lock (_lock) FlushRepeats(_ => true); }

    private void Write(LogLevel level, string category, string message, Exception? e)
    {
        var head = $"{level.ToString()[..4]} {category}: {message}";
        lock (_lock)
        {
            FlushRepeats(r => _time.GetElapsedTime(r.At) >= RepeatWindow);
            // the whole text is the key: the same message with another cause or from another place is another error
            var text = e is null ? head : $"{head} | {Indent(e.ToString())}";
            if (level >= LogLevel.Warning && IsRepeat(text, head)) return;
            if (!Append(_time.GetLocalNow(), text)) _repeats.Remove(text); // not on disk: the next one is not a repeat
        }
    }

    /// <summary>The same entry already written within the window: counted instead.</summary>
    private bool IsRepeat(string key, string head)
    {
        if (_repeats.TryGetValue(key, out var r))
        {
            _repeats[key] = r with { More = r.More + 1, Last = _time.GetLocalNow() };
            return true;
        }
        // too many different ones at once: the counts so far are written and it starts over
        if (_repeats.Count >= MaxTracked) FlushRepeats(_ => true);
        _repeats[key] = new Repeat(head, _time.GetTimestamp(), 0, default);
        return false;
    }

    /// <summary>Forgets these errors, writing how many times each one came again.</summary>
    private void FlushRepeats(Func<Repeat, bool> which)
    {
        foreach (var (key, r) in _repeats.Where(kv => which(kv.Value)).ToList())
        {
            _repeats.Remove(key);
            if (r.More > 0) Append(r.Last, $"{r.Head} ({r.More} more {(r.More == 1 ? "time" : "times")} until then)");
        }
    }

    /// <summary>False when it could not be written.</summary>
    private bool Append(DateTimeOffset at, string text)
    {
        if (text.Length > MaxEntryChars) text = text[..MaxEntryChars] + "…";
        var line = $"{at:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}";
        try
        {
            var file = new FileInfo(_path);
            if (file.Exists && file.Length + Encoding.UTF8.GetByteCount(line) > _maxBytes) Rotate(file.Length);
            File.AppendAllText(_path, line);
            return true;
        }
        catch { return false; /* disk full / locked */ }
    }

    /// <summary>With one of the two open in another program it goes on in the same file and tries again at the next entry;
    /// only at twice the limit is the log emptied, so it never grows without end.</summary>
    private void Rotate(long length)
    {
        try { File.Move(_path, OldPath, overwrite: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (length > 2 * _maxBytes) File.WriteAllText(_path, "");
        }
    }

    private static string Indent(string text) => text.ReplaceLineEndings(Environment.NewLine + "    ");

    private sealed class L(FileLoggerProvider p, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level is >= LogLevel.Information and < LogLevel.None;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? e, Func<TState, Exception?, string> fmt)
        {
            if (IsEnabled(level)) p.Write(level, category, fmt(state, e), e);
        }
    }
}
