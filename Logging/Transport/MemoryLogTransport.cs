namespace Ape.Core.Logging.Transport;

/// <summary>Fixed-capacity ring used as a log transport and as <see cref="ILogRing"/>.</summary>
public sealed class MemoryLogTransport : ILogTransport, ILogRing
{
    private readonly object _gate = new();
    private readonly LogRingEntry[] _buffer;
    private int _next;
    private int _count;

    public MemoryLogTransport(int capacity = 2048)
    {
        if (capacity < 1)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _buffer = new LogRingEntry[capacity];
    }

    public int Capacity => _buffer.Length;

    public void LogDebug(string message) => Append(LogLevel.Debug, message, null);

    public void LogInfo(string message) => Append(LogLevel.Info, message, null);

    public void LogWarning(string message) => Append(LogLevel.Warning, message, null);

    public void LogError(string message, Exception? ex = null) => Append(LogLevel.Error, message, ex);

    public IReadOnlyList<LogRingEntry> Recent(int count, LogLevel minLevel = LogLevel.Debug)
    {
        if (count < 1)
            return [];

        lock (_gate)
        {
            var matched = new List<LogRingEntry>(Math.Min(count, _count));
            for (var i = 0; i < _count; i++)
            {
                var index = (_next - _count + i + _buffer.Length) % _buffer.Length;
                var entry = _buffer[index];
                if (entry.Level < minLevel)
                    continue;
                matched.Add(entry);
            }

            if (matched.Count <= count)
                return matched;

            return matched.GetRange(matched.Count - count, count);
        }
    }

    private void Append(LogLevel level, string message, Exception? ex)
    {
        var entry = new LogRingEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            Level = level,
            Message = message ?? "",
            Exception = ex?.ToString(),
            ThreadId = Environment.CurrentManagedThreadId,
        };

        lock (_gate)
        {
            _buffer[_next] = entry;
            _next = (_next + 1) % _buffer.Length;
            if (_count < _buffer.Length)
                _count++;
        }
    }
}
