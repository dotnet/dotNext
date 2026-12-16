using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace DotNext.Runtime.CompilerServices;

/// <summary>
/// Represents advanced helpers.
/// </summary>
public static partial class AdvancedHelpers
{
    /// <summary>
    /// Converts typed reference into managed pointer.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="reference">The typed reference.</param>
    /// <returns>A managed pointer to the value represented by reference.</returns>
    /// <exception cref="InvalidCastException"><typeparamref name="T"/> is not identical to the type stored in the typed reference.</exception>
    [CLSCompliant(false)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref T AsRef<T>(this TypedReference reference)
        where T : allows ref struct
        => ref Unsafe.AsRef(ref __refvalue(reference, T));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsZero(ref readonly byte address, nuint length)
    {
        ref var start = ref Unsafe.AsRef(in address);

        // The first and last blocks may overlap without affecting the OR.
        if (length <= 16)
        {
            return length switch
            {
                0 => true,
                1 => start is 0,
                2 => Unsafe.ReadUnaligned<ushort>(in start) is 0,
                3 => (Unsafe.ReadUnaligned<ushort>(in start) | Unsafe.Add(ref start, 2)) is 0,
                4 => Unsafe.ReadUnaligned<uint>(in start) is 0U,
                < 8 => (Unsafe.ReadUnaligned<uint>(in start) | Read<uint>(ref start, length - 4)) is 0U,
                8 => Unsafe.ReadUnaligned<ulong>(in start) is 0UL,
                _ => (Unsafe.ReadUnaligned<ulong>(in start) | Read<ulong>(ref start, length - 8)) is 0UL,
            };
        }

        if (Vector128.IsHardwareAccelerated && length <= 32)
        {
            var first = Vector128.LoadUnsafe(in start);
            var last = Vector128.LoadUnsafe(in start, length - 16);
            return (first | last) == Vector128<byte>.Zero;
        }

        if (Vector256.IsHardwareAccelerated && length is > 32 and <= 64)
        {
            var first = Vector256.LoadUnsafe(in start);
            var last = Vector256.LoadUnsafe(in start, length - 32);
            return (first | last) == Vector256<byte>.Zero;
        }

        return IsZeroBlock(ref start, length);
    }

    private static unsafe bool IsZeroBlock(ref byte start, nuint length)
    {
        if (Vector.IsHardwareAccelerated && length >= (nuint)(2 * Vector<byte>.Count))
        {
            var width = (nuint)Vector<byte>.Count;
            var last = length - 2 * width;
            for (nuint offset = 0; offset < last; offset += 2 * width)
            {
                var first = Vector.LoadUnsafe(in start, offset);
                var second = Vector.LoadUnsafe(in start, offset + width);
                if ((first | second) != Vector<byte>.Zero)
                    return false;
            }

            var tail = Vector.LoadUnsafe(in start, last) | Vector.LoadUnsafe(in start, last + width);
            return tail == Vector<byte>.Zero;
        }

        nuint wordSize = (uint)sizeof(nuint);
        if (length <= 4 * wordSize)
        {
            var first = Read<nuint>(ref start, 0) | Read<nuint>(ref start, wordSize);
            var last = Read<nuint>(ref start, length - wordSize);
            if (length > 3 * wordSize)
                last |= Read<nuint>(ref start, length - 2 * wordSize);

            return (first | last) is 0;
        }

        var blockSize = 4 * wordSize;
        while (length > 2 * blockSize)
        {
            if (OrFourWords(ref start) != 0)
                return false;

            start = ref Unsafe.Add(ref start, blockSize);
            length -= blockSize;
        }

        ref var end = ref Unsafe.Add(ref start, length - blockSize);
        return (OrFourWords(ref start) | OrFourWords(ref end)) is 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T Read<T>(ref byte start, nuint offset)
        where T : unmanaged
        => Unsafe.ReadUnaligned<T>(in Unsafe.Add(ref start, offset));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe nuint OrFourWords(ref byte start)
    {
        nuint size = (uint)sizeof(nuint);
        return Read<nuint>(ref start, 0) | Read<nuint>(ref start, size)
            | Read<nuint>(ref start, 2 * size) | Read<nuint>(ref start, 3 * size);
    }

    internal static int CompareUnaligned(ref readonly byte first, ref readonly byte second, nuint length)
    {
        var comparison = 0;
        for (int count;
             length > 0 && comparison is 0;
             length -= (uint)count,
             first = ref Unsafe.Add(ref Unsafe.AsRef(in first), count),
             second = ref Unsafe.Add(ref Unsafe.AsRef(in second), count))
        {
            count = int.CreateSaturating(length);
            comparison = MemoryMarshal.CreateReadOnlySpan(in first, count)
                .SequenceCompareTo(MemoryMarshal.CreateReadOnlySpan(in second, count));
        }

        return comparison;
    }

    internal static bool EqualsUnaligned(ref readonly byte first, ref readonly byte second, nuint length)
    {
        for (int count;
             length > 0;
             length -= (uint)count,
             first = ref Unsafe.Add(ref Unsafe.AsRef(in first), count),
             second = ref Unsafe.Add(ref Unsafe.AsRef(in second), count))
        {
            count = int.CreateSaturating(length);
            if (!MemoryMarshal.CreateReadOnlySpan(in first, count)
                    .SequenceEqual(MemoryMarshal.CreateReadOnlySpan(in second, count)))
                return false;
        }

        return true;
    }

    private static void Copy(ref readonly byte source, ref byte destination, nuint length)
    {
        for (uint count;
             length > 0;
             length -= count,
             source = ref Unsafe.Add(ref Unsafe.AsRef(in source), count),
             destination = ref Unsafe.Add(ref destination, count))
        {
            count = uint.CreateSaturating(length);
            Unsafe.CopyBlockUnaligned(ref destination, in source, count);
        }
    }
}

