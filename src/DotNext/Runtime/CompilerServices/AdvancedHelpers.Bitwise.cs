using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using static System.Buffers.Binary.BinaryPrimitives;

namespace DotNext.Runtime.CompilerServices;

partial class AdvancedHelpers
{
    /// <summary>
    /// Tests two byte representations for equality.
    /// </summary>
    /// <remarks>
    /// XOR marks differing bits. Combining the first and last differences with OR
    /// preserves every mismatch even when the two blocks overlap.
    /// Implementation by OpenAI Codex. All rights reserved.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Equals(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        if (first.Length != second.Length)
            return false;

        var length = first.Length;
        if (length >= 32 || BitOperations.IsPow2(length))
            return first.SequenceEqual(second);

        if (length is 0)
            return true;

        if (length < 16)
        {
            var width = BlockWidth(length);
            var head = Difference(first, second, width);
            var tail = Difference(first[^width..], second[^width..], width);
            return (head | tail) is 0UL;
        }

        if (!Vector128.IsHardwareAccelerated)
            return first.SequenceEqual(second);

        ref readonly var x = ref MemoryMarshal.GetReference(first);
        ref readonly var y = ref MemoryMarshal.GetReference(second);
        var offset = (nuint)(length - 16);
        var prefix = Vector128.LoadUnsafe(in x) ^ Vector128.LoadUnsafe(in y);
        var suffix = Vector128.LoadUnsafe(in x, offset) ^ Vector128.LoadUnsafe(in y, offset);
        return (prefix | suffix) == Vector128<byte>.Zero;
    }

    private static int BlockWidth(int length)
        => length switch
        {
            < 4 => sizeof(ushort),
            < 8 => sizeof(uint),
            _ => sizeof(ulong)
        };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Difference(ReadOnlySpan<byte> x, ReadOnlySpan<byte> y, int width)
        => width switch
        {
            sizeof(ulong) => ReadUInt64LittleEndian(x) ^ ReadUInt64LittleEndian(y),
            sizeof(uint) => ReadUInt32LittleEndian(x) ^ ReadUInt32LittleEndian(y),
            _ => (uint)(ReadUInt16LittleEndian(x) ^ ReadUInt16LittleEndian(y))
        };

    /// <summary>
    /// Compares two byte representations in lexicographic order.
    /// </summary>
    /// <remarks>
    /// A little-endian XOR places the first differing byte at the least significant
    /// nonzero byte. For vectors, each bit of the inverted equality mask represents
    /// one differing byte. Counting trailing zeros locates the first mismatch in
    /// address order. A final overlapping block only revisits bytes already equal.
    /// Implementation by OpenAI Codex. All rights reserved.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Compare(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        if (first.Length != second.Length)
            return first.SequenceCompareTo(second);

        var length = first.Length;
        if (length >= 16 && Vector128.IsHardwareAccelerated)
            return CompareVectors(first, second);

        if (length < 2)
            return length is 0 ? 0 : first[0] - second[0];

        if (length > 16)
            return first.SequenceCompareTo(second);

        var width = BlockWidth(length);
        var offset = 0;
        var difference = Difference(first, second, width);
        if (difference is 0UL && length != width)
        {
            offset = length - width;
            difference = Difference(first[offset..], second[offset..], width);
        }

        if (difference is 0UL)
            return 0;

        offset += BitOperations.TrailingZeroCount(difference) >> 3;
        return first[offset] - second[offset];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CompareVectors(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        ref readonly var x = ref MemoryMarshal.GetReference(first);
        ref readonly var y = ref MemoryMarshal.GetReference(second);
        var wide = Vector256.IsHardwareAccelerated && first.Length >= 32;
        var width = wide ? 32 : 16;
        var last = first.Length - width;

        for (var offset = 0; ; offset = Math.Min(offset + width, last))
        {
            var index = (nuint)offset;
            uint mask;
            if (wide)
            {
                var equal = Vector256.Equals(Vector256.LoadUnsafe(in x, index), Vector256.LoadUnsafe(in y, index));
                mask = ~equal.ExtractMostSignificantBits();
            }
            else
            {
                var equal = Vector128.Equals(Vector128.LoadUnsafe(in x, index), Vector128.LoadUnsafe(in y, index));
                mask = ~equal.ExtractMostSignificantBits() & 0xFFFFU;
            }

            if (mask != 0U)
            {
                var mismatch = offset + BitOperations.TrailingZeroCount(mask);
                return first[mismatch] - second[mismatch];
            }

            if (offset == last)
                return 0;
        }
    }
}
