using System.Diagnostics;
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
        return length switch
        {
            0 => true,
            sizeof(byte) => start is 0,
            sizeof(ushort) => Unsafe.ReadUnaligned<ushort>(in start) is 0,
            sizeof(ushort) + sizeof(byte) => (Unsafe.ReadUnaligned<ushort>(in start) | Unsafe.Add(ref start, 2)) is 0,
            sizeof(uint) => Unsafe.ReadUnaligned<uint>(in start) is 0U,
            5 or 6 or 7 => (Unsafe.ReadUnaligned<uint>(in start) | Read<uint>(ref start, length - 4)) is 0U,
            sizeof(ulong) => Unsafe.ReadUnaligned<ulong>(in start) is 0UL,
            <= sizeof(ulong) * 2 => (Unsafe.ReadUnaligned<ulong>(in start) | Read<ulong>(ref start, length - 8)) is 0UL,
            <= 32 when Vector128.IsHardwareAccelerated
                => (Vector128.LoadUnsafe(in start) | Vector128.LoadUnsafe(in start, length - 16)) == Vector128<byte>.Zero,
            > 32 and <= 64 when Vector256.IsHardwareAccelerated
                => (Vector256.LoadUnsafe(in start) | Vector256.LoadUnsafe(in start, length - 32)) == Vector256<byte>.Zero,
            _ => Vector.IsHardwareAccelerated && length >= (nuint)(2 * Vector<byte>.Count)
                ? Vectorized(in start, length)
                : SoftwareFallback(ref start, length)
        };

        static bool Vectorized(ref readonly byte start, nuint length)
        {
            Debug.Assert(length >= (nuint)(2 * Vector<byte>.Count));

            nuint width = (uint)Vector<byte>.Count;
            var last = length - 2 * width;
            for (nuint offset = 0U; offset < last; offset += 2 * width)
            {
                var first = Vector.LoadUnsafe(in start, offset);
                var second = Vector.LoadUnsafe(in start, offset + width);
                if ((first | second) != Vector<byte>.Zero)
                    return false;
            }

            var tail = Vector.LoadUnsafe(in start, last) | Vector.LoadUnsafe(in start, last + width);
            return tail == Vector<byte>.Zero;
        }

        static bool SoftwareFallback(ref byte start, nuint length)
        {
            nuint wordSize = (uint)nuint.Size;
            if (length <= 4 * wordSize)
            {
                var first = Read<nuint>(ref start, 0) | Read<nuint>(ref start, wordSize);
                var last = Read<nuint>(ref start, length - wordSize);
                if (length > 3 * wordSize)
                    last |= Read<nuint>(ref start, length - 2 * wordSize);

                return (first | last) is 0;
            }

            var blockSize = 4U * wordSize;
            while (length > 2 * blockSize)
            {
                if (OrFourWords(ref start) is not 0)
                    return false;

                start = ref Unsafe.Add(ref start, blockSize);
                length -= blockSize;
            }

            ref var end = ref Unsafe.Add(ref start, length - blockSize);
            return (OrFourWords(ref start) | OrFourWords(ref end)) is 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static nuint OrFourWords(ref byte start)
        {
            var size = (uint)nuint.Size;
            return Unsafe.ReadUnaligned<nuint>(in start)
                   | Read<nuint>(ref start, size)
                   | Read<nuint>(ref start, 2 * size)
                   | Read<nuint>(ref start, 3 * size);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static T Read<T>(ref byte start, nuint offset)
            where T : unmanaged, IBinaryInteger<T>
            => Unsafe.ReadUnaligned<T>(in Unsafe.Add(ref start, offset));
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

