using System.Runtime.InteropServices;

namespace Ape.Core.Buffers;

/// <summary>
/// Sequential, non-allocating writer over a fixed buffer (native-endian primitives and IEEE doubles).
/// </summary>
public ref struct BinarySpanWriter
{
    private Span<byte> _buffer;
    private int _position;

    public BinarySpanWriter(Span<byte> buffer)
    {
        _buffer = buffer;
        _position = 0;
    }

    public int Position => _position;

    public int Capacity => _buffer.Length;

    public int Remaining => _buffer.Length - _position;

    public Span<byte> Unwritten => _buffer[_position..];

    public void WriteInt32(int value)
    {
        EnsureRemaining(sizeof(int), nameof(WriteInt32));
        if (!BitConverter.TryWriteBytes(_buffer.Slice(_position), value))
            throw new InvalidOperationException("Failed to write Int32.");
        _position += sizeof(int);
    }

    public void WriteInt64(long value)
    {
        EnsureRemaining(sizeof(long), nameof(WriteInt64));
        if (!BitConverter.TryWriteBytes(_buffer.Slice(_position), value))
            throw new InvalidOperationException("Failed to write Int64.");
        _position += sizeof(long);
    }

    public void WriteUInt64(ulong value)
    {
        EnsureRemaining(sizeof(ulong), nameof(WriteUInt64));
        if (!BitConverter.TryWriteBytes(_buffer.Slice(_position), value))
            throw new InvalidOperationException("Failed to write UInt64.");
        _position += sizeof(ulong);
    }

    public void WriteDoubles(ReadOnlySpan<double> values)
    {
        var byteCount = BinarySnapshotMath.ByteCountForDoubles(values.Length);
        EnsureRemaining(byteCount, nameof(WriteDoubles));
        MemoryMarshal.AsBytes(values).CopyTo(_buffer.Slice(_position, byteCount));
        _position += byteCount;
    }

    public void WriteBytes(ReadOnlySpan<byte> source)
    {
        EnsureRemaining(source.Length, nameof(WriteBytes));
        source.CopyTo(_buffer.Slice(_position, source.Length));
        _position += source.Length;
    }

    public void Advance(int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        EnsureRemaining(count, nameof(Advance));
        _position += count;
    }

    private void EnsureRemaining(int count, string operation)
    {
        if (Remaining < count)
        {
            throw new InvalidOperationException(
                $"{operation} requires {count} bytes at position {_position}, capacity {_buffer.Length}.");
        }
    }
}