using System.Buffers;

namespace DotNext.Buffers;

public partial class SparseBufferWriter<T>
{
    private unsafe Memory<T> GetMemory()
    {
        switch (last)
        {
            case null:
                first = last = new PooledMemoryChunk(allocator, chunkSize);
                break;
            case { FreeCapacity: 0 }:
                last = new PooledMemoryChunk(allocator, growth(chunkSize, ref chunkIndex), last);
                break;
        }

        return last.FreeMemory;
    }

    private unsafe Memory<T> GetMemory(int sizeHint)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);

        if (sizeHint is 0)
        {
            return GetMemory();
        }
        else if (last is null)
        {
            first = last = new PooledMemoryChunk(allocator, int.Max(sizeHint, chunkSize));
        }
        else if (last.FreeCapacity is 0)
        {
            last = new PooledMemoryChunk(allocator, int.Max(sizeHint, growth(chunkSize, ref chunkIndex)), last);
        }
        else if (last.FreeCapacity < sizeHint)
        {
            // there are two possible cases:
            // the last chunk has occupied elements - attach a new chunk (causes a hole in the memory)
            // the last chunk has no occupied elements - realloc the memory
            if (last is PooledMemoryChunk { IsUnused: true } pooledChunk)
                pooledChunk.Realloc(allocator, int.Max(sizeHint, chunkSize));
            else
                last = new PooledMemoryChunk(allocator, int.Max(sizeHint, growth(chunkSize, ref chunkIndex)), last);
        }

        return last.FreeMemory;
    }

    /// <inheritdoc />
    Memory<T> IBufferWriter<T>.GetMemory(int sizeHint)
        => GetMemory(sizeHint);

    /// <inheritdoc />
    Span<T> IBufferWriter<T>.GetSpan(int sizeHint)
        => GetMemory(sizeHint).Span;

    /// <inheritdoc />
    void IBufferWriter<T>.Advance(int count)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        var chunk = last as PooledMemoryChunk ?? throw new InvalidOperationException();
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)count, (uint)chunk.FreeCapacity, nameof(count));
        chunk.Advance(count);
        length += count;
    }
}