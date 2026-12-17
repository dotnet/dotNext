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
        // The first and last blocks may overlap without affecting the OR.
        return length switch
        {
            0 => true,
            sizeof(byte) => address is 0,
            sizeof(ushort) => Unsafe.ReadUnaligned<ushort>(in address) is 0,
            sizeof(ushort) + sizeof(byte) => (Unsafe.ReadUnaligned<ushort>(in address) | Read<byte>(in address, 2)) is 0,
            sizeof(uint) => Unsafe.ReadUnaligned<uint>(in address) is 0U,
            5 or 6 or 7 => (Unsafe.ReadUnaligned<uint>(in address) | Read<uint>(in address, length - 4)) is 0U,
            sizeof(ulong) => Unsafe.ReadUnaligned<ulong>(in address) is 0UL,
            <= sizeof(ulong) * 2 => (Unsafe.ReadUnaligned<ulong>(in address) | Read<ulong>(in address, length - 8)) is 0UL,
            <= 32 when Vector128.IsHardwareAccelerated
                => (Vector128.LoadUnsafe(in address) | Vector128.LoadUnsafe(in address, length - 16)) == Vector128<byte>.Zero,
            > 32 and <= 64 when Vector256.IsHardwareAccelerated
                => (Vector256.LoadUnsafe(in address) | Vector256.LoadUnsafe(in address, length - 32)) == Vector256<byte>.Zero,
            _ => Vector.IsHardwareAccelerated && length >= (nuint)(2 * Vector<byte>.Count)
                ? Vectorized(in address, length)
                : SoftwareFallback(in address, length)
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

        static bool SoftwareFallback(ref readonly byte start, nuint length)
        {
            nuint wordSize = (uint)nuint.Size;
            Debug.Assert(length >= wordSize);

            var last = length - wordSize;
            for (nuint offset = 0U; offset < last; offset += wordSize)
            {
                if (Read<nuint>(in start, offset) is not 0U)
                    return false;
            }

            return Read<nuint>(in start, last) is 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static T Read<T>(ref readonly byte start, nuint offset)
            where T : unmanaged, IBinaryInteger<T>
            => Unsafe.ReadUnaligned<T>(in Unsafe.Add(ref Unsafe.AsRef(in start), offset));
    }

    internal static int CompareUnaligned(ref readonly byte first, ref readonly byte second, nuint length)
    {
        return length <= (uint)Array.MaxLength
            ? SmallMemoryBlock(in first, in second, (int)length)
            : LargeMemoryBlock(in first, in second, length);

        static int LargeMemoryBlock(ref readonly byte first, ref readonly byte second, nuint length)
        {
            var comparison = 0;
            for (int count;
                 length > 0 && comparison is 0;
                 length -= (uint)count,
                 first = ref Unsafe.Add(ref Unsafe.AsRef(in first), count),
                 second = ref Unsafe.Add(ref Unsafe.AsRef(in second), count))
            {
                count = int.CreateSaturating(length);
                comparison = SmallMemoryBlock(in first, in second, count);
            }

            return comparison;
        }

        static int SmallMemoryBlock(ref readonly byte first, ref readonly byte second, int length)
            => MemoryMarshal
                .CreateReadOnlySpan(in first, length)
                .SequenceCompareTo(MemoryMarshal.CreateReadOnlySpan(in second, length));
    }

    internal static bool EqualsUnaligned(ref readonly byte first, ref readonly byte second, nuint length)
    {
        return length <= (uint)Array.MaxLength
            ? SmallMemoryBlock(in first, in second, (int)length)
            : LargeMemoryBlock(in first, in second, length);

        static bool LargeMemoryBlock(ref readonly byte first, ref readonly byte second, nuint length)
        {
            for (int count;
                 length > 0;
                 length -= (uint)count,
                 first = ref Unsafe.Add(ref Unsafe.AsRef(in first), count),
                 second = ref Unsafe.Add(ref Unsafe.AsRef(in second), count))
            {
                count = int.CreateSaturating(length);
                if (!SmallMemoryBlock(in first, in second, count))
                    return false;
            }

            return true;
        }

        static bool SmallMemoryBlock(ref readonly byte first, ref readonly byte second, int length)
            => MemoryMarshal
                .CreateReadOnlySpan(in first, length)
                .SequenceEqual(MemoryMarshal.CreateReadOnlySpan(in second, length));
    }

    private static void Copy(ref readonly byte source, ref byte destination, nuint length)
    {
        if (length <= uint.MaxValue)
        {
            Unsafe.CopyBlockUnaligned(ref destination, in source, (uint)length);
        }
        else
        {
            LargeMemoryBlock(in source, ref destination, length);
        }

        static void LargeMemoryBlock(ref readonly byte source, ref byte destination, nuint length)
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
}

