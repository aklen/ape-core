namespace Ape.Core.Event.Services;

internal sealed class LatestEventSubscription(
    Func<IEvent, string> keySelector, Action<IEvent> handler, Action onOverflow, int capacity)
{
    private readonly object _gate = new();
    private Dictionary<string, IEvent> _pending = new(StringComparer.Ordinal);
    private bool _overflow;
    private long _coalesced;
    private long _overflows;

    public void Publish(IEvent evt)
    {
        var key = keySelector(evt);
        lock (_gate)
        {
            if (_overflow) return;
            if (_pending.ContainsKey(key)) _coalesced++;
            else if (_pending.Count >= capacity)
            {
                _pending.Clear();
                _overflow = true;
                _overflows++;
                return;
            }
            _pending[key] = evt;
        }
    }

    public void Drain(Action<Exception> reportError)
    {
        Dictionary<string, IEvent> batch;
        bool overflow;
        lock (_gate)
        {
            batch = _pending;
            _pending = new(StringComparer.Ordinal);
            overflow = _overflow;
            _overflow = false;
        }
        if (overflow)
        {
            try { onOverflow(); } catch (Exception ex) { reportError(ex); }
            return;
        }
        // A finite batch: producers cannot indefinitely extend this drain.
        foreach (var evt in batch.Values)
            try { handler(evt); } catch (Exception ex) { reportError(ex); }
    }

    public LatestEventQueueStatistics Statistics
    {
        get { lock (_gate) return new(_pending.Count, _coalesced, _overflows); }
    }
}
