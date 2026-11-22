using Pulso.Agent.Storage;

namespace Pulso.Agent;

/// <summary>Minimal file logger: %LOCALAPPDATA%Pulsoagent.log, restarted when it passes 1 MB.</summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    public static readonly string Path = System.IO.Path.Combine(Db.Folder, "agent.log");
    private readonly object _lock = new();

    public FileLoggerProvider()
    {
        Security.EnsureDataFolder();
        if (File.Exists(Path) && new FileInfo(Path).Length > 1_000_000) File.Delete(Path);
    }

    public ILogger CreateLogger(string category) => new L(this, category);
    public void Dispose() { }

    private void Write(string line)
    {
        lock (_lock) { try { File.AppendAllText(Path, line + Environment.NewLine); } catch { /* disk full / locked */ } }
    }

    private sealed class L(FileLoggerProvider p, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Information;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? e, Func<TState, Exception?, string> fmt)
        {
            if (!IsEnabled(level)) return;
            var cat = category[(category.LastIndexOf('.') + 1)..];
            p.Write($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level.ToString()[..4]} {cat}: {fmt(state, e)}{(e is null ? "" : " | " + e.GetType().Name + ": " + e.Message)}");
        }
    }
}
