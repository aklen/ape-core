using Ape.Core.Logging;
using Ape.Core.Logging.Transport;

namespace Ape.Core.Tests;

public sealed class MemoryLogTransportTests
{
    [Fact]
    public void Recent_returns_oldest_matching_then_newest_window()
    {
        var ring = new MemoryLogTransport(capacity: 4);
        ring.LogDebug("d1");
        ring.LogInfo("i1");
        ring.LogWarning("w1");
        ring.LogError("e1");
        ring.LogInfo("i2");

        var all = ring.Recent(10);
        Assert.Equal(["i1", "w1", "e1", "i2"], all.Select(e => e.Message).ToArray());

        var errors = ring.Recent(10, LogLevel.Error);
        Assert.Equal(["e1"], errors.Select(e => e.Message).ToArray());
    }
}
