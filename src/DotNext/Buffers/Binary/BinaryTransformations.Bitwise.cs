using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotNext.Buffers.Binary;

public static partial class BinaryTransformations
{
    /// <summary>
    /// Performs bitwise AND operation between two vectors in-place.
    /// </summary>
    /// <typeparam name="T">The type of elements in vector.</typeparam>
    /// <param name="x">The first vector.</param>
    /// <param name="y">The second vector. It will be replaced with a result of operation.</param>
    /// <exception cref="ArgumentOutOfRangeException">The length of <paramref name="x"/> is not equal to <paramref name="y"/>.</exception>
    public static void BitwiseAnd<T>(this ReadOnlySpan<T> x, Span<T> y)
        where T : unmanaged
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(x.Length, y.Length, nameof(y));

        Transform<T, BitwiseAndTransformation>(x, y);
    }

    /// <summary>
    /// Performs bitwise AND-NOT operation (<c>x &amp; ~y</c>) between two vectors in-place.
    /// </summary>
    /// <typeparam name="T">The type of elements in vector.</typeparam>
    /// <param name="x">The first vector.</param>
    /// <param name="y">The second vector. It will be replaced with a result of operation.</param>
    /// <exception cref="ArgumentOutOfRangeException">The length of <paramref name="x"/> is not equal to <paramref name="y"/>.</exception>
    public static void AndNot<T>(this ReadOnlySpan<T> x, Span<T> y)
        where T : unmanaged
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(x.Length, y.Length, nameof(y));

        Transform<T, BitwiseAndNotTransformation>(x, y);
    }

    /// <summary>
    /// Performs bitwise AND-NOT operation (<c>x &amp; ~y</c>) between two vectors in-place.
    /// </summary>
    /// <typeparam name="T">The type of elements in vector.</typeparam>
    /// <param name="x">The first vector. It will be replaced with a result of operation.</param>
    /// <param name="y">The second vector.</param>
    /// <exception cref="ArgumentOutOfRangeException">The length of <paramref name="x"/> is not equal to <paramref name="y"/>.</exception>
    public static void AndNot<T>(this Span<T> x, ReadOnlySpan<T> y)
        where T : unmanaged
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(x.Length, y.Length, nameof(y));

        Transform<T, BitwiseNotAndTransformation>(y, x);
    }

    /// <summary>
    /// Performs bitwise OR operation between two vectors in-place.
    /// </summary>
    /// <typeparam name="T">The type of elements in vector.</typeparam>
    /// <param name="x">The first vector.</param>
    /// <param name="y">The second vector. It will be replaced with a result of operation.</param>
    /// <exception cref="ArgumentOutOfRangeException">The length of <paramref name="x"/> is not equal to <paramref name="y"/>.</exception>
    public static void BitwiseOr<T>(this ReadOnlySpan<T> x, Span<T> y)
        where T : unmanaged
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(x.Length, y.Length, nameof(y));

        Transform<T, BitwiseOrTransformation>(x, y);
    }

    /// <summary>
    /// Performs bitwise XOR operation between two vectors in-place.
    /// </summary>
    /// <typeparam name="T">The type of elements in vector.</typeparam>
    /// <param name="x">The first vector.</param>
    /// <param name="y">The second vector. It will be replaced with a result of operation.</param>
    /// <exception cref="ArgumentOutOfRangeException">The length of <paramref name="x"/> is not equal to <paramref name="y"/>.</exception>
    public static void BitwiseXor<T>(this ReadOnlySpan<T> x, Span<T> y)
        where T : unmanaged
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(x.Length, y.Length, nameof(y));

        Transform<T, BitwiseXorTransformation>(x, y);
    }

    /// <summary>
    /// Inverts all bits within the provided vector in-place.
    /// </summary>
    /// <typeparam name="T">The type of elements in vector.</typeparam>
    /// <param name="values">The vector to modify.</param>
    public static void OnesComplement<T>(this Span<T> values)
        where T : unmanaged
        => Transform<T, OnesComplementTransformation>(values);

    private static void Transform<TTransformation>(ref byte x, nuint length)
        where TTransformation : struct, IUnaryTransformation<nuint>, IUnaryTransformation<Vector<byte>>
    {
        // iterate by Vector
        if (Vector.IsHardwareAccelerated)
        {
            for (; length >= (uint)Vector<byte>.Count; length -= (uint)Vector<byte>.Count)
            {
                TTransformation.Transform(Vector.LoadUnsafe(ref x)).StoreUnsafe(ref x);

                x = ref Unsafe.Add(ref x, Vector<byte>.Count);
            }
        }

        // iterate by nuint.Size
        for (; length >= (uint)nuint.Size; length -= (uint)nuint.Size)
        {
            Unsafe.WriteUnaligned(ref x, TTransformation.Transform(Unsafe.ReadUnaligned<nuint>(ref x)));
            x = ref Unsafe.Add(ref x, nuint.Size);
        }

        // iterate by byte
        for (; length > 0; length--)
        {
            x = (byte)TTransformation.Transform(x);
            x = ref Unsafe.Add(ref x, 1);
        }
    }

    private static void Transform<T, TTransformation>(Span<T> values)
        where T : unmanaged
        where TTransformation : struct, IUnaryTransformation<nuint>, IUnaryTransformation<Vector<byte>>
    {
        Transform<TTransformation>(
            ref Unsafe.As<T, byte>(ref MemoryMarshal.GetReference(values)),
            (nuint)(uint)values.Length * (uint)Unsafe.SizeOf<T>());
    }

    private static void Transform<TTransformation>([In] ref byte x, ref byte y, nuint length)
        where TTransformation : struct, IBinaryTransformation<nuint>, IBinaryTransformation<Vector<byte>>
    {
        // iterate by Vector
        if (Vector.IsHardwareAccelerated)
        {
            for (; length >= (uint)Vector<byte>.Count; length -= (uint)Vector<byte>.Count)
            {
                TTransformation.Transform(Vector.LoadUnsafe(ref x), Vector.LoadUnsafe(ref y)).StoreUnsafe(ref y);

                x = ref Unsafe.Add(ref x, Vector<byte>.Count);
                y = ref Unsafe.Add(ref y, Vector<byte>.Count);
            }
        }

        // iterate by nuint.Size
        for (; length >= (uint)nuint.Size; length -= (uint)nuint.Size)
        {
            Unsafe.WriteUnaligned(
                ref y,
                TTransformation.Transform(Unsafe.ReadUnaligned<nuint>(ref x), Unsafe.ReadUnaligned<nuint>(ref y)));

            x = ref Unsafe.Add(ref x, nuint.Size);
            y = ref Unsafe.Add(ref y, nuint.Size);
        }

        // iterate by byte
        for (; length > 0; length--)
        {
            y = (byte)TTransformation.Transform(x, y);
            x = ref Unsafe.Add(ref x, 1);
            y = ref Unsafe.Add(ref y, 1);
        }
    }

    private static void Transform<T, TTransformation>(ReadOnlySpan<T> x, Span<T> y)
        where T : unmanaged
        where TTransformation : struct, IBinaryTransformation<nuint>, IBinaryTransformation<Vector<byte>>
    {
        Transform<TTransformation>(
            ref Unsafe.As<T, byte>(ref MemoryMarshal.GetReference(x)),
            ref Unsafe.As<T, byte>(ref MemoryMarshal.GetReference(y)),
            (nuint)(uint)x.Length * (uint)Unsafe.SizeOf<T>());
    }

    private readonly struct BitwiseAndTransformation : IBinaryTransformation<nuint>, IBinaryTransformation<Vector<byte>>
    {
        static Vector<byte> IBinaryTransformation<Vector<byte>>.Transform(Vector<byte> x, Vector<byte> y) => Vector.BitwiseAnd(x, y);

        static nuint IBinaryTransformation<nuint>.Transform(nuint x, nuint y) => x & y;
    }

    private readonly struct BitwiseOrTransformation : IBinaryTransformation<nuint>, IBinaryTransformation<Vector<byte>>
    {
        static Vector<byte> IBinaryTransformation<Vector<byte>>.Transform(Vector<byte> x, Vector<byte> y) => Vector.BitwiseOr(x, y);

        static nuint IBinaryTransformation<nuint>.Transform(nuint x, nuint y) => x | y;
    }

    private readonly struct BitwiseXorTransformation : IBinaryTransformation<nuint>, IBinaryTransformation<Vector<byte>>
    {
        static Vector<byte> IBinaryTransformation<Vector<byte>>.Transform(Vector<byte> x, Vector<byte> y) => Vector.Xor(x, y);

        static nuint IBinaryTransformation<nuint>.Transform(nuint x, nuint y) => x ^ y;
    }

    private readonly struct BitwiseAndNotTransformation : IBinaryTransformation<nuint>, IBinaryTransformation<Vector<byte>>
    {
        static Vector<byte> IBinaryTransformation<Vector<byte>>.Transform(Vector<byte> x, Vector<byte> y) => Vector.AndNot(x, y);

        static nuint IBinaryTransformation<nuint>.Transform(nuint x, nuint y) => x & ~y;
    }
    
    private readonly struct BitwiseNotAndTransformation : IBinaryTransformation<nuint>, IBinaryTransformation<Vector<byte>>
    {
        static Vector<byte> IBinaryTransformation<Vector<byte>>.Transform(Vector<byte> x, Vector<byte> y) => Vector.AndNot(y, x);

        static nuint IBinaryTransformation<nuint>.Transform(nuint x, nuint y) => y & ~x;
    }

    private readonly struct OnesComplementTransformation : IUnaryTransformation<nuint>, IUnaryTransformation<Vector<byte>>
    {
        static Vector<byte> IUnaryTransformation<Vector<byte>>.Transform(Vector<byte> value) => Vector.OnesComplement(value);

        static nuint IUnaryTransformation<nuint>.Transform(nuint value) => ~value;
    }
}