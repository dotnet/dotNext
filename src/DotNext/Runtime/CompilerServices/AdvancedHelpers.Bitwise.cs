using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace DotNext.Runtime.CompilerServices;

partial class AdvancedHelpers
{
    /// <summary>
    /// Compares two byte representations of the same length up to 16 bytes.
    /// </summary>
    /// <remarks>
    /// XOR identifies differing bits. The first nonzero byte in memory order
    /// determines the result. The final word may overlap the first because
    /// it is only examined after the first word compares equal.
    /// For a full vector, each bit in the mismatch mask represents one byte.
    /// Implementation by OpenAI Codex. All rights reserved.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Compare(ref readonly byte first, ref readonly byte second, int length)
    {
        if (length <= 1)
            return length is 0 ? 0 : first - second;

        if (length is 16 && Vector128.IsHardwareAccelerated)
        {
            var equal = Vector128.Equals(Vector128.LoadUnsafe(in first), Vector128.LoadUnsafe(in second));
            var mask = ~equal.ExtractMostSignificantBits() & 0xFFFFU;
            if (mask is 0U)
                return 0;

            var index = BitOperations.TrailingZeroCount(mask);
            return At(in first, index) - At(in second, index);
        }

        var width = length switch
        {
            < 4 => sizeof(ushort),
            < 8 => sizeof(uint),
            _ => sizeof(ulong)
        };

        var offset = 0;
        var difference = Difference(in first, in second, width);
        if (difference is 0UL && length != width)
        {
            offset = length - width;
            difference = Difference(in At(in first, offset), in At(in second, offset), width);
        }

        if (difference is 0UL)
            return 0;

        offset += BitConverter.IsLittleEndian
            ? BitOperations.TrailingZeroCount(difference) >> 3
            : width - 1 - (BitOperations.Log2(difference) >> 3);
        return At(in first, offset) - At(in second, offset);

        static ref readonly byte At(ref readonly byte start, int offset)
            => ref Unsafe.Add(ref Unsafe.AsRef(in start), offset);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ulong Difference(ref readonly byte x, ref readonly byte y, int width)
            => width switch
            {
                sizeof(ulong) => Unsafe.ReadUnaligned<ulong>(in x) ^ Unsafe.ReadUnaligned<ulong>(in y),
                sizeof(uint) => Unsafe.ReadUnaligned<uint>(in x) ^ Unsafe.ReadUnaligned<uint>(in y),
                _ => (uint)(Unsafe.ReadUnaligned<ushort>(in x) ^ Unsafe.ReadUnaligned<ushort>(in y))
            };
    }
}
