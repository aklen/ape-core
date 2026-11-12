namespace Ape.Core.Event;

/// <summary>Opt-in latest-state notifications. Ordinary subscriptions retain their event semantics.</summary>
public interface ILatestEventManager : IEventManager
{
    /// <summary>
    /// Keep at most one notification per key, before the ordinary plugin FIFO.
    /// Handlers and onOverflow run only during DrainEventsFor, on the plugin thread.
    /// Overflow invalidates pending notifications and requests authoritative resynchronization.
    /// This is for state observers, never lossless commands or historical measurements.
    /// </summary>
    void SubscribeLatest<T>(string pluginId, Func<T, string> keySelector, Action<T> handler,
        Action onOverflow, int maxPendingKeys = 4096) where T : IEvent;

    LatestEventQueueStatistics? GetLatestStatistics<T>(string pluginId) where T : IEvent;
}

public sealed record LatestEventQueueStatistics(int PendingKeys, long Coalesced, long Overflows);
