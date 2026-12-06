using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace DotNext.Numerics;

public static partial class Number
{
    private const ulong VectorBitMask = 0B_0000_0001UL << 0
                               | 0B_0000_0010UL << 8
                               | 0B_0000_0100UL << 16
                               | 0B_0000_1000UL << 24
                               | 0B_0001_0000UL << 32
                               | 0B_0010_0000UL << 40
                               | 0B_0100_0000UL << 48
                               | 0B_1000_0000UL << 56;
    
    private const ulong ExtractDepositBitMask = 0B_0000_0001UL << 0
                                 | 0B_0000_0001UL << 8
                                 | 0B_0000_0001UL << 16
                                 | 0B_0000_0001UL << 24
                                 | 0B_0000_0001UL << 32
                                 | 0B_0000_0001UL << 40
                                 | 0B_0000_0001UL << 48
                                 | 0B_0000_0001UL << 56;

    /// <summary>
    /// Extends <see cref="IBinaryInteger{TSelf}"/> interface.
    /// </summary>
    /// <param name="number">The number to inspect.</param>
    /// <typeparam name="T">The type of the number.</typeparam>
    extension<T>(T number) where T : unmanaged, IBinaryInteger<T>
    {
        /// <summary>
        /// Gets a value indicating that the specified bit is set.
        /// </summary>
        /// <param name="position">The position of the bit within the receiver.</param>
        /// <returns><see langword="true"/> if the bit at <paramref name="position"/> is set; otherwise, <see langword="false"/>.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="position"/> is negative.</exception>
        public bool IsBitSet(int position) // TODO: Migrate to extension indexer
        {
            ArgumentOutOfRangeException.ThrowIfNegative(position);

            return (number & (T.One << position)) != T.Zero;
        }

        /// <summary>
        /// Sets the bit at the specified position.
        /// </summary>
        /// <param name="position">The position of the bit to set.</param>
        /// <param name="value">The bit value.</param>
        /// <returns>A modified number.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="position"/> is negative.</exception>
        public T SetBit(int position, bool value)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(position);

            var bit = T.One << position;
            return value
                ? number | bit
                : number & ~bit;
        }

        /// <summary>
        /// Converts bit vector to a value of type <typeparamref name="T"/>.
        /// </summary>
        /// <param name="bits">A vector of bits.</param>
        /// <returns>A value of type <typeparamref name="T"/> restored from the vector of bits.</returns>
        public static unsafe T FromBits(ReadOnlySpan<bool> bits)
        {
            var sizeInBits = get_MaxByteCount<T>() * 8;

            if (BitConverter.IsLittleEndian && get_IsBuiltInInteger<T>() && sizeInBits <= bits.Length)
            {
                if (Vector128.IsHardwareAccelerated)
                    return Vectorized(ref Unsafe.As<bool, byte>(ref MemoryMarshal.GetReference(bits)));

                if (Bmi2.X64.IsSupported)
                    return UsingBmi2(ref Unsafe.As<bool, byte>(ref MemoryMarshal.GetReference(bits)));
            }

            return SoftwareFallback(bits % sizeInBits);

            static T UsingBmi2(ref byte bits)
            {
                Debug.Assert(Bmi2.X64.IsSupported);
                Debug.Assert(BitConverter.IsLittleEndian);

                const ulong nonZeroHighBitsMask = 0x7F7F_7F7F_7F7F_7F7FUL;
                const ulong msbMask = 0x8080_8080_8080_8080UL;

                var result = T.Zero;

                for (var i = 0; i < sizeof(T); i++)
                {
                    var data = Unsafe.ReadUnaligned<ulong>(in Unsafe.Add(ref bits, i * 8));
                    var normalized = ((data & nonZeroHighBitsMask) + nonZeroHighBitsMask) | data;
                    var octet = Bmi2.X64.ParallelBitExtract(normalized, msbMask);
                    result |= T.CreateTruncating(octet) << (i * 8);
                }

                return result;
            }

            static T Vectorized(ref byte bits)
            {
                Debug.Assert(Vector128.IsHardwareAccelerated);
                Debug.Assert(BitConverter.IsLittleEndian);

                var result = T.Zero;
                var bitIndex = 0;
                var sizeInBits = sizeof(T) * 8;

                if (Vector256.IsHardwareAccelerated)
                {
                    for (; bitIndex + Vector256<byte>.Count <= sizeInBits; bitIndex += Vector256<byte>.Count)
                    {
                        var data = Vector256.LoadUnsafe(in Unsafe.Add(ref bits, bitIndex));
                        var mask = (~Vector256.Equals(data, Vector256<byte>.Zero)).ExtractMostSignificantBits();
                        result |= T.CreateTruncating(mask) << bitIndex;
                    }
                }

                for (; bitIndex + Vector128<byte>.Count <= sizeInBits; bitIndex += Vector128<byte>.Count)
                {
                    var data = Vector128.LoadUnsafe(in Unsafe.Add(ref bits, bitIndex));
                    var mask = (~Vector128.Equals(data, Vector128<byte>.Zero)).ExtractMostSignificantBits();
                    result |= T.CreateTruncating(mask) << bitIndex;
                }

                for (; bitIndex < sizeInBits; bitIndex += 8)
                {
                    var data = Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(in Unsafe.Add(ref bits, bitIndex))).AsByte();
                    var octet = (~Vector128.Equals(data, Vector128<byte>.Zero)).ExtractMostSignificantBits();
                    result |= T.CreateTruncating(octet) << bitIndex;
                }

                return result;
            }

            static T SoftwareFallback(ReadOnlySpan<bool> bits)
            {
                var result = T.Zero;

                for (var position = 0; position < bits.Length; position++)
                {
                    if (bits[position])
                        result |= T.One << position;
                }

                return result;
            }
        }

        /// <summary>
        /// Converts a value to a set of bits.
        /// </summary>
        /// <param name="bits">A buffer to be modified.</param>
        public unsafe void GetBits(Span<bool> bits)
        {
            var sizeInBits = get_MaxByteCount<T>() * 8;

            if (BitConverter.IsLittleEndian && get_IsBuiltInInteger<T>() && sizeInBits <= bits.Length)
            {
                if (Bmi2.X64.IsSupported)
                {
                    UsingBmi2(ref Unsafe.As<T, byte>(ref number),
                        (uint)sizeof(T),
                        ref Unsafe.As<bool, byte>(ref MemoryMarshal.GetReference(bits)));
                    return;
                }

                if (Vector.IsHardwareAccelerated && Vector<byte>.Count >= 8)
                {
                    Vectorized(ref Unsafe.As<T, byte>(ref number),
                        (uint)sizeof(T),
                        ref Unsafe.As<bool, byte>(ref MemoryMarshal.GetReference(bits)));
                    return;
                }
            }

            SoftwareFallback(number, bits % sizeInBits);

            static void UsingBmi2(ref byte bytes, nuint length, ref byte bits)
            {
                Debug.Assert(Bmi2.X64.IsSupported);
                Debug.Assert(BitConverter.IsLittleEndian);

                for (nuint i = 0; i < length; i++)
                {
                    ulong inputByte = Unsafe.Add(ref bytes, i);
                    var bitVector = Bmi2.X64.ParallelBitDeposit(inputByte, ExtractDepositBitMask);
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref bits, i * 8), bitVector);
                }
            }

            static void Vectorized(ref byte bytes, nuint length, ref byte bits)
            {
                Debug.Assert(Vector.IsHardwareAccelerated);
                Debug.Assert(BitConverter.IsLittleEndian);

                var bitMask = Vector.AsVectorByte(Vector.CreateScalarUnsafe(VectorBitMask));

                for (nuint i = 0; i < length; i++)
                {
                    var inputByte = Vector.Create(Unsafe.Add(ref bytes, i));
                    var bitVector = Vector.AsVectorUInt64(Vector.Min(inputByte & bitMask, Vector<byte>.One));
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref bits, i * 8), bitVector.ToScalar());
                }
            }

            static void SoftwareFallback(T number, Span<bool> bits)
            {
                for (var position = 0; position < bits.Length; position++)
                {
                    bits[position] = (number & (T.One << position)) != T.Zero;
                }
            }
        }
    }
}