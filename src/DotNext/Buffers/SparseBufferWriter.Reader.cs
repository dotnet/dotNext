using System.Buffers;
using System.Collections;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Debug = System.Diagnostics.Debug;

namespace DotNext.Buffers;

using Collections.Generic;

public partial class SparseBufferWriter<T> : IEnumerable<ReadOnlyMemory<T>>
{
    /// <summary>
    /// Represents enumerator over memory segments.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    public struct Enumerator : IEnumerator<Enumerator, ReadOnlyMemory<T>>
    {
        private MemoryChunk? current;
        private bool initialized;

        internal Enumerator(MemoryChunk? head)
        {
            current = head;
            initialized = false;
        }

        /// <inheritdoc cref="IEnumerator{T}.Current"/>
        public readonly ReadOnlyMemory<T> Current
            => current?.WrittenMemory ?? ReadOnlyMemory<T>.Empty;

        /// <inheritdoc cref="IEnumerator.MoveNext()"/>
        public bool MoveNext()
        {
            if (initialized)
                current = current?.Next;
            else
                initialized = true;

            return current is not null;
        }
    }

    /// <summary>
    /// Gets the current write position within the buffer.
    /// </summary>
    /// <remarks>
    /// Position within the buffer can be used later to retrieve the portion of data placed to the buffer.
    /// However, the call of <see cref="Clear"/> method invalidates any position object. The value of this
    /// property remains unchanged between invocations of read-only operations.
    /// </remarks>
    /// <seealso cref="Read(ref SequencePosition, long)"/>
    public SequencePosition End => last?.EndOfChunk ?? default;

    /// <summary>
    /// Gets the position of the first chunk of data within the buffer.
    /// </summary>
    public SequencePosition Start => new(first, 0);

    /// <summary>
    /// Returns a position at an offset from the specified position within this buffer.
    /// </summary>
    /// <param name="offset">The offset from the specified <paramref name="origin"/> position.</param>
    /// <param name="origin">A position from which to initiate the offset.</param>
    /// <returns>The position at <paramref name="offset"/> from <paramref name="origin"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is negative or greater than the number of available elements starting from <paramref name="origin"/>.</exception>
    public SequencePosition GetPosition(long offset, SequencePosition origin = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);

        if (offset is 0L)
            return origin;

        NormalizePosition(ref origin);

        for (long chunkLength; origin.GetObject() is MemoryChunk current; offset -= chunkLength, origin = new(current.Next, 0))
        {
            var chunkOffset = origin.GetInteger();
            var writtenLength = current.WrittenMemory.Length;
            if ((uint)chunkOffset > (uint)writtenLength)
                throw new ArgumentOutOfRangeException(nameof(origin));

            chunkLength = writtenLength - chunkOffset;
            if (offset <= chunkLength)
                return new(current, unchecked((int)(offset + chunkOffset)));
        }

        throw new ArgumentOutOfRangeException(nameof(offset));
    }

    private static ReadOnlyMemory<T> Read(ref SequencePosition position, ref long count)
    {
        Debug.Assert(count >= 0L);

        while (count > 0L && position.GetObject() is MemoryChunk currentChunk)
        {
            var offset = position.GetInteger();
            switch (currentChunk.WrittenMemory.Slice(offset))
            {
                case { IsEmpty: true } when currentChunk.Next is null: // end of buffer reached
                    return ReadOnlyMemory<T>.Empty;
                case { IsEmpty: true }: // skip empty chunk
                    position = currentChunk.StartOfNextChunk;
                    continue;
                case var block when block.Length < count:
                    // next chunk may be null, in this case adjust position correctly to the end of this buffer
                    position = currentChunk.Next is null
                        ? currentChunk.EndOfChunk
                        : currentChunk.StartOfNextChunk;
                    count -= block.Length;
                    return block;
                case var block:
                    block = block.Slice(0, unchecked((int)count));
                    count = 0L;
                    position = new(currentChunk, offset + block.Length);
                    return block;
            }
        }

        return ReadOnlyMemory<T>.Empty;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void NormalizePosition(ref SequencePosition position)
    {
        if (position.GetObject() is not MemoryChunk)
            position = new(first, position.GetInteger());
    }

    /// <summary>
    /// Reads the data from this buffer, and advances the position to the specified number of elements.
    /// </summary>
    /// <param name="position">The start position within this buffer.</param>
    /// <param name="count">The number of elements to read.</param>
    /// <returns>A collection of memory chunks containing the requested number of elements.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is less than zero.</exception>
    /// <exception cref="InvalidOperationException">The end of the buffer has reached but <paramref name="count"/> is larger than the number of available elements.</exception>
    /// <exception cref="ObjectDisposedException">The buffer has been disposed.</exception>
    public ReadOnlySequence<T> Read(ref SequencePosition position, long count)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        NormalizePosition(ref position);
        Chunk<T>? head = null, tail = null;

        while (Read(ref position, ref count) is { IsEmpty: false } block)
        {
            Chunk<T>.AddChunk(in block, ref head, ref tail);
        }

        return count is 0L
            ? Chunk<T>.CreateSequence(head, tail)
            : throw new InvalidOperationException(ExceptionMessages.EndOfBuffer(count));
    }

    /// <summary>
    /// Copies the elements from this buffer to the destination location, starting at the specified position,
    /// and advances the position.
    /// </summary>
    /// <param name="output">The destination block of memory.</param>
    /// <param name="position">The position within this buffer.</param>
    /// <returns>The number of copied elements.</returns>
    /// <exception cref="ObjectDisposedException">The buffer has been disposed.</exception>
    public int CopyTo(scoped Span<T> output, scoped ref SequencePosition position)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        NormalizePosition(ref position);
        var result = 0;

        for (long count = output.Length; Read(ref position, ref count) is { IsEmpty: false } block; result += block.Length, output = output.Slice(block.Length))
        {
            block.Span.CopyTo(output);
        }

        return result;
    }

    /// <summary>
    /// Passes the elements from this buffer to the specified consumer, starting at the specified position.
    /// </summary>
    /// <typeparam name="TConsumer">The type of the consumer.</typeparam>
    /// <param name="consumer">The consumer to be called multiple times to process the chunk of data.</param>
    /// <param name="start">The start position within this buffer.</param>
    /// <exception cref="ObjectDisposedException">The buffer has been disposed.</exception>
    public void CopyTo<TConsumer>(TConsumer consumer, SequencePosition start)
        where TConsumer : IConsumer<ReadOnlySpan<T>>, allows ref struct
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        NormalizePosition(ref start);
        for (var count = length; Read(ref start, ref count) is { IsEmpty: false } block;)
        {
            consumer.Invoke(block.Span);
        }
    }

    /// <summary>
    /// Passes the elements from this buffer to the specified consumer, starting at the specified position,
    /// and advances the position.
    /// </summary>
    /// <typeparam name="TConsumer">The type of the consumer.</typeparam>
    /// <param name="consumer">The consumer to be called multiple times to process the chunk of data.</param>
    /// <param name="position">The position within this buffer.</param>
    /// <param name="count">The number of elements to read.</param>
    /// <returns>The actual number of copied elements.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is less than zero.</exception>
    /// <exception cref="ObjectDisposedException">The buffer has been disposed.</exception>
    public long CopyTo<TConsumer>(scoped TConsumer consumer, scoped ref SequencePosition position, long count)
        where TConsumer : IConsumer<ReadOnlySpan<T>>, allows ref struct
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        NormalizePosition(ref position);

        long result;
        for (result = 0L; Read(ref position, ref count) is { IsEmpty: false } block; result += block.Length)
        {
            consumer.Invoke(block.Span);
        }

        return result;
    }

    /// <summary>
    /// Gets enumerator over memory segments.
    /// </summary>
    /// <returns>The enumerator over memory segments.</returns>
    /// <exception cref="ObjectDisposedException">The buffer has been disposed.</exception>
    public Enumerator GetEnumerator()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return new Enumerator(first);
    }
    
    /// <inheritdoc />
    IEnumerator<ReadOnlyMemory<T>> IEnumerable<ReadOnlyMemory<T>>.GetEnumerator()
        => IEnumerator<ReadOnlyMemory<T>>.Create(GetEnumerator());

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => IEnumerator<ReadOnlyMemory<T>>.Create(GetEnumerator());
}