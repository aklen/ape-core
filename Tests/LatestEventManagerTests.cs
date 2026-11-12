using Ape.Core.Event.Services;
using Ape.Core.Replication;

namespace Ape.Core.Tests;

public class LatestEventManagerTests
{
    [Fact]
    public void Hundred_thousand_changes_are_coalesced_before_the_plugin_FIFO()
    {
        var events = new EventManager();
        var seen = new List<PropertyChangedEvent>();
        events.SubscribeLatest<PropertyChangedEvent>("ui", e => e.ReplicaId, seen.Add, () => Assert.Fail("Unexpected overflow"));
        for (var i = 0; i < 100000; i++) events.Publish(new PropertyChangedEvent("a", "", i.ToString()));
        Assert.Empty(seen); // Publishing never invokes the plugin handler.
        Assert.Equal(1, events.GetLatestStatistics<PropertyChangedEvent>("ui")!.PendingKeys);
        Assert.Equal(99999, events.GetLatestStatistics<PropertyChangedEvent>("ui")!.Coalesced);
        events.DrainEventsFor("ui");
        Assert.Equal("99999", Assert.Single(seen).PropertyName);
    }

    [Fact]
    public void Every_entity_is_retained_and_ordinary_subscribers_still_receive_every_event()
    {
        var events = new EventManager();
        var latest = new List<string>();
        var ordinary = 0;
        events.SubscribeLatest<PropertyChangedEvent>("ui", e => e.ReplicaId, e => latest.Add(e.ReplicaId), () => Assert.Fail("overflow"));
        events.Subscribe<PropertyChangedEvent>("history", _ => ordinary++);
        for (var i = 0; i < 100; i++) events.Publish(new PropertyChangedEvent((i % 3).ToString(), "", "position"));
        events.DrainEventsFor("ui"); events.DrainEventsFor("history");
        Assert.Equal(3, latest.Distinct().Count()); Assert.Equal(100, ordinary);
    }

    [Fact]
    public void Distinct_key_overflow_requests_resynchronization_on_the_plugin_thread_then_recovers()
    {
        var events = new EventManager(); var seen = 0; var resync = 0;
        events.SubscribeLatest<PropertyChangedEvent>("ui", e => e.ReplicaId, _ => seen++, () => resync++, 2);
        for (var i = 0; i < 1000; i++) events.Publish(new PropertyChangedEvent(i.ToString(), "", "position"));
        Assert.Equal(0, resync); Assert.Equal(0, events.GetLatestStatistics<PropertyChangedEvent>("ui")!.PendingKeys);
        events.DrainEventsFor("ui"); Assert.Equal(1, resync); Assert.Equal(0, seen);
        events.Publish(new PropertyChangedEvent("new", "", "position")); events.DrainEventsFor("ui"); Assert.Equal(1, seen);
    }

    [Fact]
    public void Concurrent_publishers_keep_independent_keys_and_draining_is_finite()
    {
        var events = new EventManager(); var seen = new List<string>();
        events.SubscribeLatest<PropertyChangedEvent>("ui", e => e.ReplicaId, e =>
        {
            seen.Add(e.ReplicaId);
            events.Publish(new PropertyChangedEvent("next", "", "position"));
        }, () => Assert.Fail("overflow"));
        Parallel.For(0, 10000, i => events.Publish(new PropertyChangedEvent((i % 10).ToString(), "", "position")));
        events.DrainEventsFor("ui"); Assert.Equal(10, seen.Count);
        events.DrainEventsFor("ui"); Assert.Equal(11, seen.Count);
        events.Unsubscribe<PropertyChangedEvent>("ui"); events.DrainEventsFor("ui"); Assert.Equal(11, seen.Count);
    }
}
