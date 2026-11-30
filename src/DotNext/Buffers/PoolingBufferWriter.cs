using System.Buffers;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;

namespace DotNext.Buffers;

/// <summary>
/// Represents memory writer that uses pooled memory.
/// </summary>
/// <typeparam name="T">The data type that can be written.</typeparam>
/// <remarks>
/// Initializes a new writer with the default initial capacity.
/// </remarks>
/// <param name="allocator">The allocator of internal buffer.</param>
public sealed class PoolingBufferWriter<T>(MemoryAllocator<T>? allocator = null) : BufferWriter<T>, IMemoryOwner<T>
{
    private readonly MemoryAllocator<T> allocator = allocator.DefaultIfNull;
    private MemoryOwner<T>.Ownership buffer;

    /// <inheritdoc />
    public override int Capacity
    {
        get => buffer.Length;

        init => buffer = value switch
        {
            < 0 => throw new ArgumentOutOfRangeException(nameof(value)),
            > 0 => allocator.AllocateAtLeast(value).TakeOwnership(),
            _ => default,
        };
    }

    private Memory<T> GetWrittenMemory()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return buffer.Memory.Slice(0, position);
    }

    /// <summary>
    /// Gets the data written to the underlying buffer so far.
    /// </summary>
    /// <exception cref="ObjectDisposedException">This writer has been disposed.</exception>
    public override ReadOnlyMemory<T> WrittenMemory => GetWrittenMemory();

    /// <inheritdoc />
    Memory<T> IMemoryOwner<T>.Memory => GetWrittenMemory();

    /// <summary>
    /// Clears the data written to the underlying memory.
    /// </summary>
    /// <param name="reuseBuffer"><see langword="true"/> to reuse the internal buffer; <see langword="false"/> to destroy the internal buffer.</param>
    /// <exception cref="ObjectDisposedException">This writer has been disposed.</exception>
    public override void Clear(bool reuseBuffer = false)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        if (!reuseBuffer)
        {
            buffer.Clear(RuntimeHelpers.IsReferenceOrContainsReferences<T>());
            buffer = default;
        }
        else if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            buffer.Span.Slice(0, position).Clear();
        }

        position = 0;
    }

    private ref readonly MemoryOwner<T>.Ownership GetBuffer(int sizeHint)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        CheckAndResizeBuffer(sizeHint);
        return ref buffer;
    }

    /// <inheritdoc/>
    public override Memory<T> GetMemory(int sizeHint = 0)
        => GetBuffer(sizeHint).Memory.Slice(position);

    /// <inheritdoc/>
    public override Span<T> GetSpan(int sizeHint = 0)
        => GetBuffer(sizeHint).Span.Slice(position);

    /// <inheritdoc />
    public override MemoryOwner<T> DetachBuffer()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        MemoryOwner<T> result;
        if (position > 0)
        {
            result = new(buffer, position);
            position = 0;
        }
        else
        {
            buffer.Clear(RuntimeHelpers.IsReferenceOrContainsReferences<T>());
            result = default;
        }

        buffer = default;
        return result;
    }

    /// <inheritdoc/>
    private protected override void Resize(int newSize)
    {
        buffer.Reallocate(newSize, allocator);
        PoolingBufferWriter.AllocationMeter.Record(buffer.Length, measurementTags);
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        buffer.Clear(RuntimeHelpers.IsReferenceOrContainsReferences<T>());
        buffer = default;
        base.Dispose(disposing);
    }
}

file static class PoolingBufferWriter
{
    internal static readonly Histogram<int> AllocationMeter;

    static PoolingBufferWriter()
    {
        var meter = new Meter("DotNext.Buffers.PooledBuffer");
        AllocationMeter = meter.CreateHistogram<int>("capacity", description: "Capacity");
    }
}