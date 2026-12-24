namespace HkEngine.Core;

public enum LogLevel
{
    Info,
    Warn,
    Error
}

public sealed record LogEntry(DateTime Timestamp, LogLevel Level, string Message)
{
    public override string ToString()
    {
        var tag = Level switch
        {
            LogLevel.Warn => "WARN",
            LogLevel.Error => "ERR ",
            _ => "INFO"
        };
        return $"[{Timestamp:HH:mm:ss}] [{tag}] {Message}";
    }
}

public sealed class EngineLog
{
    private readonly List<LogEntry> _entries = [];
    private readonly int _maxEntries;

    public event Action<LogEntry>? EntryAdded;
    public event Action? Cleared;

    public EngineLog(int maxEntries = 300)
    {
        _maxEntries = Math.Max(20, maxEntries);
    }

    public IReadOnlyList<LogEntry> Entries => _entries;

    public void Info(string message) => Write(LogLevel.Info, message);
    public void Warn(string message) => Write(LogLevel.Warn, message);
    public void Error(string message) => Write(LogLevel.Error, message);

    public void Write(LogLevel level, string message)
    {
        var entry = new LogEntry(DateTime.Now, level, message);
        _entries.Add(entry);
        if (_entries.Count > _maxEntries)
            _entries.RemoveAt(0);
        EntryAdded?.Invoke(entry);
    }

    public void Clear()
    {
        _entries.Clear();
        Cleared?.Invoke();
    }
}
