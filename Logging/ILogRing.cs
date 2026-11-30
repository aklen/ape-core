namespace Ape.Core.Logging;

/// <summary>Recent log lines retained in-process for inspectors. Not a scene document.</summary>
public interface ILogRing
{
    IReadOnlyList<LogRingEntry> Recent(int count, LogLevel minLevel = LogLevel.Debug);
}

public sealed class LogRingEntry
{
    public required DateTimeOffset Timestamp { get; init; }

    public required LogLevel Level { get; init; }

    public required string Message { get; init; }

    public string? Exception { get; init; }

    public int ThreadId { get; init; }
}
