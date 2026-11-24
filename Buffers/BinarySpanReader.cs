using System.Runtime.InteropServices;

namespace Ape.Core.Buffers;

/// <summary>
/// Sequential, non-allocating reader over a fixed buffer (native-endian primitives and IEEE doubles).
/// </summary>
public ref struct BinarySpanReader
{
    private ReadOnlySpan<byte> _buffer;
    private int _position;

    public BinarySpanReader(ReadOnlySpan<byte> buffer)
    {
        _buffer = buffer;
        _position = 0;
    }

    public int Position => _position;

    public int Length => _buffer.Length;

    public int Remaining => _buffer.Length - _position;

    public ReadOnlySpan<byte> Unread => _buffer[_position..];

    public int ReadInt32()
    {
        EnsureRemaining(sizeof(int), nameof(ReadInt32));
        var value = BitConverter.ToInt32(_buffer.Slice(_position, sizeof(int)));
        _position += sizeof(int);
        return value;
    }

    public long ReadInt64()
    {
        EnsureRemaining(sizeof(long), nameof(ReadInt64));
        var value = BitConverter.ToInt64(_buffer.Slice(_position, sizeof(long)));
        _position += sizeof(long);
        return value;
    }

    public ulong ReadUInt64()
    {
        EnsureRemaining(sizeof(ulong), nameof(ReadUInt64));
        var value = BitConverter.ToUInt64(_buffer.Slice(_position, sizeof(ulong)));
        _position += sizeof(ulong);
        return value;
    }

    public void ReadDoubles(Span<double> destination)
    {
        var byteCount = BinarySnapshotMath.ByteCountForDoubles(destination.Length);
        EnsureRemaining(byteCount, nameof(ReadDoubles));
        _buffer.Slice(_position, byteCount).CopyTo(MemoryMarshal.AsBytes(destination));
        _position += byteCount;
    }

    public ReadOnlySpan<byte> ReadSpan(int length)
    {
        if (length < 0)
            throw new ArgumentOutOfRangeException(nameof(length));
        EnsureRemaining(length, nameof(ReadSpan));
        var slice = _buffer.Slice(_position, length);
        _position += length;
        return slice;
    }

    public void Skip(int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        EnsureRemaining(count, nameof(Skip));
        _position += count;
    }

    private void EnsureRemaining(int count, string operation)
    {
        if (Remaining < count)
        {
            throw new InvalidOperationException(
                $"{operation} requires {count} bytes at position {_position}, length {_buffer.Length}.");
        }
    }
}