namespace Ape.Core.Tests;

public sealed class BinarySpanBufferTests
{
    [Fact]
    public void Roundtrip_primitives_and_doubles()
    {
        var payload = new double[] { 1.5, -2.25, double.Epsilon };
        var bytes = new byte[sizeof(int) + sizeof(long) + sizeof(ulong) + payload.Length * sizeof(double)];
        var writer = new Buffers.BinarySpanWriter(bytes);
        writer.WriteInt32(42);
        writer.WriteInt64(-99);
        writer.WriteUInt64(ulong.MaxValue);
        writer.WriteDoubles(payload);
        Assert.Equal(bytes.Length, writer.Position);

        var reader = new Buffers.BinarySpanReader(bytes);
        Assert.Equal(42, reader.ReadInt32());
        Assert.Equal(-99L, reader.ReadInt64());
        Assert.Equal(ulong.MaxValue, reader.ReadUInt64());
        var restored = new double[payload.Length];
        reader.ReadDoubles(restored);
        Assert.Equal(payload, restored);
        Assert.Equal(bytes.Length, reader.Position);
    }

    [Fact]
    public void Nested_payload_uses_read_span_chunks()
    {
        const int kalmanBytes = (6 + 36) * sizeof(double);
        var bytes = new byte[sizeof(int) + 2 * sizeof(double) + 2 * kalmanBytes];
        var writer = new Buffers.BinarySpanWriter(bytes);
        writer.WriteInt32(2);
        writer.WriteDoubles([0.5, 0.5]);
        writer.Advance(2 * kalmanBytes);
        Assert.Equal(bytes.Length, writer.Position);

        var reader = new Buffers.BinarySpanReader(bytes);
        Assert.Equal(2, reader.ReadInt32());
        var probs = new double[2];
        reader.ReadDoubles(probs);
        Assert.Equal([0.5, 0.5], probs);
        _ = reader.ReadSpan(kalmanBytes);
        _ = reader.ReadSpan(kalmanBytes);
        Assert.Equal(0, reader.Remaining);
    }

    [Fact]
    public void Writer_throws_when_buffer_too_small()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
        {
            var writer = new Buffers.BinarySpanWriter(new byte[3]);
            writer.WriteInt32(1);
        });
        Assert.Contains("WriteInt32", ex.Message);
    }

    [Fact]
    public void Reader_throws_when_payload_truncated()
    {
        Assert.Throws<InvalidOperationException>(() =>
        {
            var reader = new Buffers.BinarySpanReader(new byte[] { 0, 0, 0 });
            reader.ReadInt32();
        });
    }
}