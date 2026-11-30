using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotNext.Buffers;

/// <summary>
/// Represents memory writer that is backed by the array obtained from the pool.
/// </summary>
/// <remarks>
/// This class provides additional methods for access to array segments in contrast to <see cref="PoolingBufferWriter{T}"/>.
/// </remarks>
/// <typeparam name="T">The data type that can be written.</typeparam>
/// <remarks>
/// Initializes a new writer with the default initial capacity.
/// </remarks>
/// <param name="pool">The array pool.</param>
public sealed class PoolingArrayBufferWriter<T>(ArrayPool<T>? pool = null) : BufferWriter<T>, ISupplier<ArraySegment<T>>, IList<T>
{
    private readonly ArrayPool<T> pool = pool ?? ArrayPool<T>.Shared;
    private T[] buffer = [];

    /// <inheritdoc/>
    int ICollection<T>.Count => WrittenCount;

    /// <inheritdoc/>
    bool ICollection<T>.IsReadOnly => false;

    private ReadOnlySpan<T> WrittenSpan
        => MemoryMarshal.CreateReadOnlySpan(ref MemoryMarshal.GetArrayDataReference(buffer), position);

    /// <inheritdoc/>
    void ICollection<T>.CopyTo(T[] array, int arrayIndex)
        => WrittenSpan.CopyTo(array.AsSpan(arrayIndex));

    /// <summary>
    /// Gets the element at the specified index.
    /// </summary>
    /// <param name="index">The index of the element to retrieve.</param>
    /// <value>The element at the specified index.</value>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> the index is invalid.</exception>
    public new ref T this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)position, nameof(index));

            return ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(buffer), index);
        }
    }

    /// <inheritdoc/>
    int IList<T>.IndexOf(T item) => WrittenSpan.IndexOf(item);

    /// <inheritdoc/>
    bool ICollection<T>.Contains(T item) => WrittenSpan.Contains(item);

    private void RemoveAt(int index)
    {
        Debug.Assert(buffer.Length > 0);
        if (index < position - 1)
            CopyFast(buffer, index + 1, buffer, index, position - index - 1);

        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            buffer[position - 1] = default!;

        if (--position is 0)
        {
            ReturnBuffer();
            buffer = [];
        }
    }

    /// <inheritdoc/>
    void IList<T>.RemoveAt(int index)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)position, nameof(index));

        RemoveAt(index);
    }

    /// <inheritdoc/>
    bool ICollection<T>.Remove(T item)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        var index = WrittenSpan.IndexOf(item);
        if (index < 0)
            return false;

        RemoveAt(index);
        return true;
    }

    /// <inheritdoc/>
    void IList<T>.Insert(int index, T item)
        => Insert(index, item);

    /// <summary>
    /// Inserts the elements into this buffer at the specified index.
    /// </summary>
    /// <param name="index">The zero-based index at which the new elements should be inserted.</param>
    /// <param name="items">The span whose elements should be inserted into this buffer.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is invalid.</exception>
    /// <exception cref="InsufficientMemoryException">The size of the internal buffer becomes greater than <see cref="Array.MaxLength"/>.</exception>
    /// <exception cref="ObjectDisposedException">This writer has been disposed.</exception>
    public void Insert(int index, params ReadOnlySpan<T> items)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)index, (uint)position, nameof(index));

        if (items is [])
            goto exit;

        if (buffer is [])
        {
            buffer = pool.Rent(items.Length);
        }
        else if ((uint)position + (uint)items.Length <= Array.GetLength(buffer))
        {
            if (index < position)
                CopyFast(buffer, index, buffer, index + items.Length, position - index);
        }
        else
        {
            Debug.Assert(buffer.Length > 0);

            if ((uint)position + (uint)items.Length > (uint)Array.MaxLength)
                throw new InsufficientMemoryException();

            var newBuffer = pool.Rent((int)uint.Min((uint)buffer.Length + (uint)items.Length, (uint)Array.MaxLength));
            if (index > 0)
                CopyFast(buffer, newBuffer, index);
            if (index < position)
                CopyFast(buffer, index, newBuffer, index + items.Length, position - index);
            ReturnBuffer();
            buffer = newBuffer;
            PoolingArrayBufferWriter.AllocationMeter.Record(newBuffer.LongLength, measurementTags);
        }

        items.CopyTo(buffer.AsSpan(index));
        position += items.Length;

    exit:
        return;
    }

    /// <summary>
    /// Overwrites the elements in this buffer.
    /// </summary>
    /// <param name="index">The zero-based index at which the new elements should be rewritten.</param>
    /// <param name="items">The span whose elements should be added into this buffer.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is invalid.</exception>
    /// <exception cref="InsufficientMemoryException">The size of the internal buffer becomes greater than <see cref="Array.MaxLength"/>.</exception>
    /// <exception cref="ObjectDisposedException">This writer has been disposed.</exception>
    public void Overwrite(int index, params ReadOnlySpan<T> items)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)index, (uint)position, nameof(index));

        if (buffer is [])
        {
            if (items is [])
                return;

            buffer = pool.Rent(items.Length);
        }
        else if ((uint)index + (uint)items.Length <= Array.GetLength(buffer))
        {
            var newPosition = index + items.Length;
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>() && newPosition < position)
                Array.Clear(buffer, newPosition, position - newPosition);
        }
        else
        {
            Debug.Assert(buffer is not []);

            var newLength = (uint)index + (uint)items.Length;
            if (newLength > (uint)Array.MaxLength)
                throw new InsufficientMemoryException();

            var newBuffer = pool.Rent((int)newLength);
            if (index > 0)
                CopyFast(buffer, newBuffer, index);
            ReturnBuffer();
            buffer = newBuffer;
            PoolingArrayBufferWriter.AllocationMeter.Record(newBuffer.LongLength, measurementTags);
        }

        items.CopyTo(buffer.AsSpan(index));
        position = index + items.Length;
    }

    /// <inheritdoc/>
    T IList<T>.this[int index]
    {
        get => this[index];
        set => this[index] = value;
    }

    /// <inheritdoc/>
    void ICollection<T>.Clear() => Clear();

    /// <inheritdoc />
    public override int Capacity
    {
        get => buffer.Length;

        init => buffer = value switch
        {
            < 0 => throw new ArgumentOutOfRangeException(nameof(value)),
            > 0 => pool.Rent(value),
            _ => []
        };
    }

    private ArraySegment<T> GetWrittenArray() => new(buffer, 0, position);

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private protected override Memory<T> WrittenBuffer => GetWrittenArray();

    /// <summary>
    /// Gets the data written to the underlying array so far.
    /// </summary>
    /// <exception cref="ObjectDisposedException">This writer has been disposed.</exception>
    public ArraySegment<T> WrittenArray
    {
        get
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            return GetWrittenArray();
        }
    }

    /// <inheritdoc/>
    ArraySegment<T> ISupplier<ArraySegment<T>>.Invoke() => WrittenArray;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ReturnBuffer() => pool.Return(buffer, RuntimeHelpers.IsReferenceOrContainsReferences<T>());

    /// <summary>
    /// Clears the data written to the underlying memory.
    /// </summary>
    /// <param name="reuseBuffer"><see langword="true"/> to reuse the internal buffer; <see langword="false"/> to destroy the internal buffer.</param>
    /// <exception cref="ObjectDisposedException">This writer has been disposed.</exception>
    public override void Clear(bool reuseBuffer = false)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        if (buffer is [])
        {
            // nothing to do
        }
        else if (!reuseBuffer)
        {
            ReturnBuffer();
            buffer = [];
        }
        else if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            Array.Clear(buffer, 0, position);
        }

        position = 0;
    }

    /// <inheritdoc />
    public override MemoryOwner<T> DetachBuffer()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        MemoryOwner<T> result;
        if (position > 0)
        {
            result = new(pool, buffer, position);
            position = 0;
        }
        else
        {
            if (buffer is not [])
                ReturnBuffer();

            result = default;
        }

        buffer = [];
        return result;
    }

    private T[] GetRawArray(int sizeHint)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        CheckAndResizeBuffer(sizeHint);
        return buffer;
    }

    /// <summary>
    /// Returns the memory to write to that is at least the requested size.
    /// </summary>
    /// <param name="sizeHint">The minimum length of the returned memory.</param>
    /// <returns>The memory block of at least the size <paramref name="sizeHint"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeHint"/> is less than zero.</exception>
    /// <exception cref="InsufficientMemoryException">The requested buffer size is not available.</exception>
    /// <exception cref="OutOfMemoryException">The requested buffer size is not available.</exception>
    /// <exception cref="ObjectDisposedException">This writer has been disposed.</exception>
    public override Memory<T> GetMemory(int sizeHint = 0)
        => GetRawArray(sizeHint).AsMemory(position);

    /// <summary>
    /// Returns the memory to write to that is at least the requested size.
    /// </summary>
    /// <param name="sizeHint">The minimum length of the returned memory.</param>
    /// <returns>The memory block of at least the size <paramref name="sizeHint"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeHint"/> is less than zero.</exception>
    /// <exception cref="InsufficientMemoryException">The requested buffer size is not available.</exception>
    /// <exception cref="OutOfMemoryException">The requested buffer size is not available.</exception>
    /// <exception cref="ObjectDisposedException">This writer has been disposed.</exception>
    public override Span<T> GetSpan(int sizeHint = 0)
    {
        var array = GetRawArray(sizeHint);
        Debug.Assert(position <= array.Length);

        // Perf: skip redundant checks implemented internally by MemoryExtensions.AsSpan() extension method
        return MemoryMarshal.CreateSpan(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(array), position), array.Length - position);
    }

    /// <summary>
    /// Returns the memory to write to that is at least the requested size.
    /// </summary>
    /// <param name="sizeHint">The minimum length of the returned memory.</param>
    /// <returns>The memory block of at least the size <paramref name="sizeHint"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeHint"/> is less than zero.</exception>
    /// <exception cref="InsufficientMemoryException">The requested buffer size is not available.</exception>
    /// <exception cref="OutOfMemoryException">The requested buffer size is not available.</exception>
    /// <exception cref="ObjectDisposedException">This writer has been disposed.</exception>
    public ArraySegment<T> GetArray(int sizeHint = 0)
        => new(GetRawArray(sizeHint), position, FreeCapacity);

    /// <inheritdoc/>
    public override void AddAll(ICollection<T> items)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentNullException.ThrowIfNull(items);

        var count = items.Count;
        if (count <= 0)
            return;

        CheckAndResizeBuffer(count);
        items.CopyTo(buffer, position);
        position += count;
    }

    /// <summary>
    /// Removes the specified number of elements from the tail of this buffer.
    /// </summary>
    /// <param name="count">The number of elements to be removed from the tail of this buffer.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is less than 0.</exception>
    /// <exception cref="ObjectDisposedException">This writer has been disposed.</exception>
    public void RemoveLast(int count)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        if (buffer is [])
        {
            // nothing to do
        }
        else if (count >= position)
        {
            ReturnBuffer();
            buffer = [];
            position = 0;
        }
        else if (count > 0)
        {
            var newSize = position - count;
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            {
                Array.Clear(buffer, newSize, position - newSize);
            }

            position = newSize;
        }
    }

    /// <summary>
    /// Removes the specified number of elements from the head of this buffer.
    /// </summary>
    /// <param name="count">The number of elements to be removed from the head of this buffer.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is less than 0.</exception>
    /// <exception cref="ObjectDisposedException">This writer has been disposed.</exception>
    public void RemoveFirst(int count)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        if (buffer is [])
        {
            // nothing to do
        }
        else if (count >= position)
        {
            ReturnBuffer();
            buffer = [];
            position = 0;
        }
        else if (count > 0)
        {
            Debug.Assert(buffer is not []);

            var newSize = position - count;
            CopyFast(buffer, count, buffer, 0, newSize);
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                Array.Clear(buffer, newSize, count);

            position = newSize;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopyFast(T[] source, T[] destination, int length)
    {
        Debug.Assert(length <= source.Length);
        Debug.Assert(length <= destination.Length);

        var src = MemoryMarshal.CreateReadOnlySpan(ref MemoryMarshal.GetArrayDataReference(source), length);
        var dest = MemoryMarshal.CreateSpan(ref MemoryMarshal.GetArrayDataReference(destination), length);
        src.CopyTo(dest);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopyFast(T[] source, int sourceIndex, T[] destination, int destinationIndex, int length)
    {
        Debug.Assert(sourceIndex < source.Length);
        Debug.Assert(length <= source.Length - sourceIndex);
        Debug.Assert(destinationIndex < destination.Length);
        Debug.Assert(length <= destination.Length - destinationIndex);

        var src = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(source), sourceIndex), length);
        var dest = MemoryMarshal.CreateSpan(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(destination), destinationIndex), length);
        src.CopyTo(dest);
    }

    /// <inheritdoc/>
    private protected override void Resize(int newSize)
    {
        var newBuffer = pool.Rent(newSize);
        if (buffer is not [])
        {
            CopyFast(buffer, newBuffer, position);
            ReturnBuffer();
        }

        buffer = newBuffer;
        PoolingArrayBufferWriter.AllocationMeter.Record(newBuffer.LongLength, measurementTags);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (buffer is not [])
            {
                ReturnBuffer();
                buffer = [];
            }
        }

        base.Dispose(disposing);
    }
}

file static class PoolingArrayBufferWriter
{
    internal static readonly Histogram<long> AllocationMeter;

    static PoolingArrayBufferWriter()
    {
        var meter = new Meter("DotNext.Buffers.PooledArrayBuffer");
        AllocationMeter = meter.CreateHistogram<long>("capacity", "Capacity");
    }
}