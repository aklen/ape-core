namespace Ape.Core.Buffers;

/// <summary>Overflow-safe byte counts for fixed-width snapshot payloads (native-endian layout).</summary>
public static class BinarySnapshotMath
{
    public static int ByteCountForDoubles(int elementCount)
    {
        if (elementCount < 0)
            throw new ArgumentOutOfRangeException(nameof(elementCount));
        return checked(elementCount * sizeof(double));
    }

    public static int AddChecked(int a, int b) => checked(a + b);
}