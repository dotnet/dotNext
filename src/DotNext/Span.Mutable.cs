using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotNext;

using Buffers;
using Runtime.CompilerServices;

partial class Span
{
    /// <summary>
    /// Represents extensions for <see cref="Span{T}"/> type.
    /// </summary>
    /// <param name="span">The span to iterate.</param>
    /// <typeparam name="T">The type of the elements.</typeparam>
    extension<T>(Span<T> span)
    {
        /// <summary>
        /// Iterates over elements of the span.
        /// </summary>
        /// <param name="action">The action to be applied for each element of the span.</param>
        public void ForEach(Action<LocalReference<T>, int> action)
        {
            for (var i = 0; i < span.Length; i++)
                action(new(ref span[i]), i);
        }

        /// <summary>
        /// Iterates over elements of the span.
        /// </summary>
        /// <typeparam name="TArg">The type of the argument to be passed to the action.</typeparam>
        /// <param name="action">The action to be applied for each element of the span.</param>
        /// <param name="arg">The argument to be passed to the action.</param>
        /// <exception cref="ArgumentNullException"><paramref name="action"/> is zero.</exception>
        [CLSCompliant(false)]
        public unsafe void ForEach<TArg>(delegate*<ref T, TArg, void> action, TArg arg)
            where TArg : allows ref struct
        {
            ArgumentNullException.ThrowIfNull(action);

            foreach (ref var item in span)
                action(ref item, arg);
        }
        
        /// <summary>
        /// Sorts the elements.
        /// </summary>
        /// <param name="comparison">The comparer used for sorting.</param>
        [CLSCompliant(false)]
        public unsafe void Sort(delegate*<T?, T?, int> comparison)
            => span.Sort<T, ComparerWrapper<T>>(comparison);

        /// <summary>
        /// Trims the span to specified length if it exceeds it.
        /// If length is less that <paramref name="maxLength" /> then the original span returned.
        /// </summary>
        /// <param name="maxLength">Maximum length.</param>
        /// <returns>Trimmed span.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxLength"/> is less than zero.</exception>
        public Span<T> TrimLength(int maxLength)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(maxLength);

            return maxLength < span.Length
                ? MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(span), maxLength)
                : span;
        }

        /// <summary>
        /// Trims the span to specified length if it exceeds it.
        /// If length is less that <paramref name="maxLength" /> then the original span returned.
        /// </summary>
        /// <param name="x">The span to trim.</param>
        /// <param name="maxLength">Maximum length.</param>
        /// <returns>Trimmed span.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxLength"/> is less than zero.</exception>
        public static Span<T> operator %(Span<T> x, int maxLength)
            => x.TrimLength(maxLength);
        
        /// <summary>
        /// Trims the span to specified length if it exceeds it.
        /// If length is less that <paramref name="maxLength" /> then the original span returned.
        /// </summary>
        /// <param name="maxLength">Maximum length.</param>
        /// <param name="rest">The rest of <paramref name="span"/>.</param>
        /// <returns>Trimmed span.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxLength"/> is less than zero.</exception>
        public Span<T> TrimLength(int maxLength, out Span<T> rest)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(maxLength);

            return TrimLengthCore(span, maxLength, out rest);
        }
        
        /// <summary>
        /// Swaps two ranges within the same span.
        /// </summary>
        /// <param name="range1">The first range.</param>
        /// <param name="range2">The second range.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="range1"/> or <paramref name="range2"/> is out of valid range.</exception>
        /// <exception cref="ArgumentException"><paramref name="range2"/> is overlapped with <paramref name="range1"/>.</exception>
        public void Swap(Range range1, Range range2)
        {
            var (start1, length1) = range1.GetOffsetAndLength(span.Length);
            var (start2, length2) = range2.GetOffsetAndLength(span.Length);

            // if both ranges start at the same index, the empty one goes first
            if (start1 > start2 || (start1 == start2 && length1 > length2))
            {
                RuntimeHelpers.Swap(ref start1, ref start2);
                RuntimeHelpers.Swap(ref length1, ref length2);
            }

            var endOfLeftSegment = start1 + length1;
            if (endOfLeftSegment > start2)
                throw new ArgumentException(ExceptionMessages.OverlappedRange, nameof(range2));

            if (length1 == length2)
            {
                // the gap between the ranges remains untouched
                SwapCore(span.Slice(start1, length1), span.Slice(start2, length2));
            }
            else
            {
                RotateCore(span[start1..(start2 + length2)], length1, start2 - endOfLeftSegment);
            }

            // rotates A G B to B G A in place
            static void RotateCore(Span<T> span, int length1, int gapLength)
            {
                var length2 = span.Length - length1 - gapLength;
                var largeLength = int.Max(length1, length2);

                if (RuntimeHelpers.IsReferenceOrContainsReferences<T>() || largeLength > SpanOwner<T>.StackallocThreshold)
                {
                    // no allocation, but the gap is copied twice
                    span.Reverse(); // B' G' A'
                    span.Slice(0, length2).Reverse();
                    span.Slice(length2, gapLength).Reverse();
                    span.Slice(length2 + gapLength).Reverse();
                }
                else
                {
                    // the gap is copied only once
                    unsafe
                    {
                        void* buffer = stackalloc byte[Unsafe.SizeOf<T>() * largeLength];
                        RotateBuffered(span, length1, gapLength, length2, new(buffer, largeLength));
                    }
                }
            }

            static void RotateBuffered(Span<T> span, int length1, int gapLength, int length2, Span<T> buffer)
            {
                Span<T> range1 = span.Slice(0, length1),
                    gap = span.Slice(length1, gapLength),
                    range2 = span.Slice(length1 + gapLength);

                if (length1 > length2)
                {
                    range1.CopyTo(buffer);
                    gap.CopyTo(span.Slice(length2));
                    range2.CopyTo(span);
                    buffer.CopyTo(span.Slice(length2 + gapLength));
                }
                else
                {
                    range2.CopyTo(buffer);
                    gap.CopyTo(span.Slice(length2));
                    range1.CopyTo(span.Slice(length2 + gapLength));
                    buffer.CopyTo(span);
                }
            }
        }

        /// <summary>
        /// Moves the range within the span to the specified index.
        /// </summary>
        /// <param name="range">The range of elements within the source span to move.</param>
        /// <param name="destinationIndex">The index of the element before which <paramref name="range"/> of elements will be placed. It can be equal to the length of the span.</param>
        /// <exception cref="ArgumentOutOfRangeException">
        /// <paramref name="range"/> is out of the span's bounds;
        /// or <paramref name="destinationIndex"/> is greater than the length of the span or points inside of <paramref name="range"/>.
        /// </exception>
        public void Move(Range range, Index destinationIndex)
        {
            var (sourceIndex, length) = range.GetOffsetAndLength(span.Length);
            var destination = destinationIndex.GetOffset(span.Length);
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)destination, (uint)span.Length, nameof(destinationIndex));

            var endOfRange = sourceIndex + length;
            if (length is 0 || destination == sourceIndex || destination == endOfRange)
            {
                // nothing to move
            }
            else if (destination < sourceIndex)
            {
                // G A => A G
                RotateLeft(span[destination..endOfRange], sourceIndex - destination);
            }
            else if (destination > endOfRange)
            {
                // A G => G A
                RotateLeft(span[sourceIndex..destination], length);
            }
            else
            {
                throw new ArgumentOutOfRangeException(nameof(destinationIndex));
            }
        }

        /// <summary>
        /// Swaps contents of the two spans.
        /// </summary>
        /// <param name="other">The second span.</param>
        /// <exception cref="ArgumentOutOfRangeException">The length of <paramref name="other"/> is not of the same length as the source span.</exception>
        /// <exception cref="ArgumentException"><paramref name="other"/> is overlapped with the source span.</exception>
        public void Swap(Span<T> other)
        {
            ArgumentOutOfRangeException.ThrowIfNotEqual(span.Length, other.Length, nameof(other));

            if (span.Overlaps(other))
                throw new ArgumentException(ExceptionMessages.OverlappedRange, nameof(other));

            SwapCore(span, other);
        }
    }
    
    /// <summary>
    /// Extends <see cref="Span{T}"/> type.
    /// </summary>
    /// <param name="source">The source span.</param>
    /// <typeparam name="T">The type of elements in the span.</typeparam>
    extension<T>(ref Span<T> source)
    {
        /// <summary>
        /// Takes the specified number of elements and adjusts the span.
        /// </summary>
        /// <param name="count">The number of elements to take.</param>
        /// <returns>The span containing <paramref name="count"/> elements.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is greater than the length of the source span.</exception>
        public Span<T> Advance(int count)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)count, (uint)source.Length, nameof(count));

            ref var ptr = ref MemoryMarshal.GetReference(source);
            source = MemoryMarshal.CreateSpan(ref Unsafe.Add(ref ptr, (uint)count), source.Length - count);
            return MemoryMarshal.CreateSpan(ref ptr, count);
        }

        /// <summary>
        /// Takes the first element and adjusts the span.
        /// </summary>
        /// <returns>The reference to the first element in the span.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The source span is empty.</exception>
        public ref T Advance()
        {
            ArgumentOutOfRangeException.ThrowIfZero(source.Length, nameof(source));

            const nuint one = 1U;
            ref T ptr = ref MemoryMarshal.GetReference(source);
            source = MemoryMarshal.CreateSpan(ref Unsafe.Add(ref ptr, one), source.Length - 1);
            return ref ptr;
        }
    }
    
    /// <summary>
    /// Initializes each element in the span.
    /// </summary>
    /// <remarks>
    /// This method has the same behavior as <see cref="Array.Initialize"/> and supports reference types.
    /// </remarks>
    /// <typeparam name="T">The type of the element.</typeparam>
    /// <param name="span">The span of elements.</param>
    public static void Initialize<T>(this Span<T> span)
        where T : new()
    {
        foreach (ref var item in span)
            item = new T();
    }
    
    private static Span<T> TrimLengthCore<T>(Span<T> span, int maxLength, out Span<T> rest)
    {
        var length = span.Length;
        if (length > maxLength)
        {
            ref var ptr = ref MemoryMarshal.GetReference(span);
            span = MemoryMarshal.CreateSpan(ref ptr, maxLength);
            rest = MemoryMarshal.CreateSpan(ref Unsafe.Add(ref ptr, maxLength), length - maxLength);
        }
        else
        {
            rest = Span<T>.Empty;
        }

        return span;
    }
    
    // rotates the span to the left by the specified number of elements
    private static void RotateLeft<T>(Span<T> span, int count)
    {
        Debug.Assert((uint)count <= (uint)span.Length);

        var smallLength = int.Min(count, span.Length - count);
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>() || smallLength > SpanOwner<T>.StackallocThreshold)
        {
            // no allocation, but each element is copied twice
            span.Reverse();
            span.Slice(0, span.Length - count).Reverse();
            span.Slice(span.Length - count).Reverse();
        }
        else
        {
            // the larger part is copied only once
            unsafe
            {
                void* buffer = stackalloc byte[Unsafe.SizeOf<T>() * smallLength];
                RotateBuffered(span, count, new Span<T>(buffer, smallLength));
            }
        }

        static void RotateBuffered(Span<T> span, int count, scoped Span<T> buffer)
        {
            if (count == buffer.Length)
            {
                // buffer the left part
                span.Slice(0, count).CopyTo(buffer);
                span.Slice(count).CopyTo(span);
                buffer.CopyTo(span.Slice(span.Length - count));
            }
            else
            {
                // buffer the right part
                span.Slice(count).CopyTo(buffer);
                span.Slice(0, count).CopyTo(span.Slice(buffer.Length));
                buffer.CopyTo(span);
            }
        }
    }

    private static void SwapCore<T>(Span<T> x, Span<T> y)
    {
        const int inlineBufferLength = 16; // must match the length of InlineArray16<T>
        Debug.Assert(x.Length == y.Length);
        
        if (x.IsEmpty)
        {
            return;
        }
        else if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            SwapReferences(x, y);
        }
        else if (Vector.IsHardwareAccelerated)
        {
            SwapVectorized(ref MemoryMarshal.GetReference(x), ref MemoryMarshal.GetReference(y), (uint)x.Length);
        }
        else
        {
            var bufferSize = int.Min(SpanOwner<T>.StackallocThreshold, x.Length);
            unsafe
            {
                // Only T without references inside can be allocated on the stack.
                // GC cannot track references placed on the stack using `localloc` IL instruction.
                void* buffer = stackalloc byte[Unsafe.SizeOf<T>() * bufferSize];
                SwapBuffered(x, y, new(buffer, bufferSize));
            }
        }

        static void SwapReferences(Span<T> x, Span<T> y)
        {
            if (SpanOwner<T>.StackallocThreshold >= inlineBufferLength)
            {
                SwapInlineBuffered(x, y);
            }
            else
            {
                // T is too large to be buffered on the stack, swap element by element
                SwapMemory(x, y);
            }
        }

        // the buffer is declared in a separate method to avoid zeroing of the stack frame on other paths
        static void SwapInlineBuffered(Span<T> x, Span<T> y)
        {
            var buffer = new InlineArray16<T>();
            SwapBuffered(x, y, buffer);
        }

        static void SwapVectorized(ref T x, ref T y, ulong length)
        {
            Debug.Assert(Vector.IsHardwareAccelerated);

            length *= (uint)Unsafe.SizeOf<T>();
            ref var ptrX = ref Unsafe.As<T, byte>(ref x);
            ref var ptrY = ref Unsafe.As<T, byte>(ref y);

            for (Vector<byte> vecX, vecY; length >= (uint)Vector<byte>.Count; length -= (uint)Vector<byte>.Count)
            {
                vecX = Vector.LoadUnsafe(in ptrX);
                vecY = Vector.LoadUnsafe(in ptrY);

                vecY.StoreUnsafe(ref ptrX);
                vecX.StoreUnsafe(ref ptrY);

                ptrX = ref Unsafe.Add(ref ptrX, Vector<byte>.Count);
                ptrY = ref Unsafe.Add(ref ptrY, Vector<byte>.Count);
            }

            if (length > 0L)
            {
                Debug.Assert(length <= (uint)Vector<byte>.Count);

                Span<byte> buffer = stackalloc byte[(int)length];
                SwapMemory(MemoryMarshal.CreateSpan(ref ptrX, buffer.Length),
                    MemoryMarshal.CreateSpan(ref ptrY, buffer.Length),
                    buffer);
            }
        }

        static void SwapBuffered(Span<T> x, Span<T> y, scoped Span<T> buffer)
        {
            Debug.Assert(x.Length == y.Length);
            Debug.Assert(buffer is not []);

            while (x.Length >= buffer.Length)
            {
                SwapMemory(TrimLengthCore(x, buffer.Length, out x), TrimLengthCore(y, buffer.Length, out y), buffer);
            }

            if (x is not [])
            {
                Debug.Assert(x.Length <= buffer.Length);

                SwapMemory(x, y, buffer.Slice(0, x.Length));
            }
        }
    }
    
    private static void SwapMemory<T>(Span<T> x, Span<T> y, scoped Span<T> buffer)
    {
        x.CopyTo(buffer);
        y.CopyTo(x);
        buffer.CopyTo(y);
    }

    private static void SwapMemory<T>(Span<T> x, Span<T> y)
    {
        y = y.Slice(0, x.Length); // helps JIT to eliminate bounds check
        for (var i = 0; i < x.Length; i++)
        {
            RuntimeHelpers.Swap(ref x[i], ref y[i]);
        }
    }
}