using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Debug = System.Diagnostics.Debug;

namespace DotNext.Collections.Generic;

using Buffers;

public static partial class Collection
{
    /// <summary>
    /// Creates a copy of the elements from the collection.
    /// </summary>
    /// <typeparam name="T">The type of elements in the collection.</typeparam>
    /// <param name="enumerable">The collection to copy.</param>
    /// <param name="sizeHint">The approximate size of the collection, if known.</param>
    /// <param name="allocator">The allocator of the memory block used to place copied elements.</param>
    /// <returns>Rented memory block containing a copy of the elements from the collection.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="enumerable"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeHint"/> is less than zero.</exception>
    public static MemoryOwner<T> Copy<T>(this IEnumerable<T> enumerable, int sizeHint = 0, MemoryAllocator<T>? allocator = null)
    {
        ArgumentNullException.ThrowIfNull(enumerable);
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);

        return enumerable switch
        {
            List<T> typedList => CollectionsMarshal.AsSpan(typedList).Copy(allocator),
            T[] array => array.Copy(allocator),
            string str => Unsafe.BitCast<MemoryOwner<char>, MemoryOwner<T>>(str.AsSpan().Copy(Unsafe.As<MemoryAllocator<char>>(allocator))),
            ArraySegment<T> segment => segment.AsSpan().Copy(allocator),
            ICollection<T> collection => CopyCollection(collection, allocator.DefaultIfNull),
            IReadOnlyCollection<T> collection => collection.Count <= 0 ? default : CopySlow(collection, collection.Count, allocator),
            _ => CopySlow(enumerable, enumerable.TryGetNonEnumeratedCount(out var count) ? int.Max(0, count) : sizeHint, allocator),
        };

        [MethodImpl(MethodImplOptions.NoInlining)]
        static MemoryOwner<T> CopyCollection(ICollection<T> collection, MemoryAllocator<T> allocator)
        {
            var count = collection.Count;
            MemoryOwner<T> owner;
            if (count <= 0)
            {
                owner = default;
            }
            else
            {
                owner = allocator.AllocateExactly(count);
                bool copied;
                try
                {
                    copied = collection.TryCopyTo(owner.Memory, out count);
                }
                catch
                {
                    owner.Dispose();
                    throw;
                }

                if (!copied)
                {
                    CopyEnumerated(collection, ref owner, allocator);
                }
                else if (count > 0)
                {
                    owner.Truncate(count);
                }
                else
                {
                    owner.Dispose();
                    owner = default;
                }
            }

            return owner;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void CopyEnumerated(IEnumerable<T> enumerable, ref MemoryOwner<T> owner, MemoryAllocator<T> allocator)
        {
            using var writer = new InlineBufferWriter<T>(in owner, allocator);
            writer.AddAll(enumerable, writer.Capacity);
            owner = writer.DetachBuffer();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static MemoryOwner<T> CopySlow(IEnumerable<T> enumerable, int sizeHint, MemoryAllocator<T>? allocator)
        {
            using var writer = new InlineBufferWriter<T>(allocator) { Capacity = sizeHint };
            writer.AddAll(enumerable, sizeHint);
            return writer.DetachBuffer();
        }
    }

    /// <summary>
    /// Creates a copy of the elements from the collection.
    /// </summary>
    /// <typeparam name="T">The type of elements in the collection.</typeparam>
    /// <param name="enumerable">The collection to copy.</param>
    /// <param name="buffer">The initial buffer.</param>
    /// <param name="usePooledMemory">
    /// <see langword="true"/> to use memory pooling if <paramref name="buffer"/> overflows;
    /// <see langword="false"/> to use regular array allocation.
    /// </param>
    /// <returns>Rented memory block containing a copy of the elements from the collection.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="enumerable"/> is <see langword="null"/>.</exception>
    public static SpanOwner<T> Copy<T>(this IEnumerable<T> enumerable, Span<T> buffer, bool usePooledMemory = true)
    {
        ArgumentNullException.ThrowIfNull(enumerable);

        using var writer = new BufferWriterSlim<T>(buffer, usePooledMemory ? MemoryAllocator<T>.ArrayPool : MemoryAllocator<T>.Array);
        writer.AddAll(enumerable);
        var detached = writer.TryDetachBuffer(out SpanOwner<T> owner);
        Debug.Assert(detached);
        return owner;
    }
}