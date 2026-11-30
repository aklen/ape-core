namespace Ape.Core.Logging;

/// <summary>Empty ring when logging is disabled.</summary>
public sealed class NullLogRing : ILogRing
{
    public static NullLogRing Instance { get; } = new();

    public IReadOnlyList<LogRingEntry> Recent(int count, LogLevel minLevel = LogLevel.Debug) => [];
}
