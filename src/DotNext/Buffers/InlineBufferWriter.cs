using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotNext.Buffers;

using Runtime.ExceptionServices;

[StructLayout(LayoutKind.Auto)]
internal struct InlineBufferWriter<T>(MemoryAllocator<T>? allocator) : IGrowableBuffer<T>
{
    private readonly MemoryAllocator<T> allocator = allocator.DefaultIfNull;
    private MemoryOwner<T>.Ownership buffer;
    private int position;

    public InlineBufferWriter(in MemoryOwner<T> buffer, MemoryAllocator<T>? allocator)
        : this(allocator)
        => this.buffer = buffer.TakeOwnership();

    readonly long IGrowableBuffer<T>.WrittenCount => position;

    public int Capacity
    {
        readonly get => buffer.Length;
        init => buffer = value switch
        {
            > 0 => allocator.AllocateAtLeast(value).TakeOwnership(),
            0 => default,
            _ => throw new ArgumentOutOfRangeException(nameof(value)),
        };
    }

    public void Write(ReadOnlySpan<T> input)
        => Memory.Write<T, Ref>(new(ref this), input);

    private ref T Add()
    {
        ref T result = ref MemoryMarshal.GetReference(GetSpan(1));
        position += 1;
        return ref result;
    }

    public void AddAll(IEnumerable<T> enumerable, int sizeHint)
    {
        using var enumerator = enumerable.GetEnumerator();
        if (sizeHint > 0)
            Copy(enumerator, GetSpan(sizeHint), ref position);

        while (enumerator.MoveNext())
        {
            Add() = enumerator.Current;
        }

        static void Copy(IEnumerator<T> source, Span<T> destination, ref int position)
        {
            var count = 0;
            try
            {
                while ((uint)count < (uint)destination.Length && source.MoveNext())
                {
                    destination[count++] = source.Current;
                }
            }
            finally
            {
                position += count;
            }
        }
    }

    readonly void IGrowableBuffer<T>.CopyTo<TConsumer>(TConsumer consumer)
        => consumer.Invoke(WrittenMemory.Span);

    readonly ValueTask IGrowableBuffer<T>.CopyToAsync<TConsumer>(TConsumer consumer, CancellationToken token)
        => consumer.Invoke(WrittenMemory, token);

    readonly int IGrowableBuffer<T>.CopyTo(Span<T> output)
        => WrittenMemory.Span >>> output;

    public void Reset()
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            buffer.Span.Slice(0, position).Clear();
        
        position = 0;
    }

    readonly bool IGrowableBuffer<T>.TryGetWrittenContent(out ReadOnlyMemory<T> block)
    {
        block = WrittenMemory;
        return true;
    }

    private readonly ReadOnlyMemory<T> WrittenMemory => buffer.Memory.Slice(0, position);

    public void Advance(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        var newPosition = position + count;
        if ((uint)newPosition > (uint)buffer.Length)
            InvalidOperationException.Throw();

        position = newPosition;
    }

    public Memory<T> GetMemory(int sizeHint) => GetBuffer(sizeHint).Memory.Slice(position);

    public Span<T> GetSpan(int sizeHint) => GetBuffer(sizeHint).Span.Slice(position);

    [UnscopedRef]
    private ref readonly MemoryOwner<T>.Ownership GetBuffer(int sizeHint)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);

        if (IGrowableBuffer<T>.GetBufferSize(sizeHint, buffer.Length, position, out sizeHint))
            buffer.Reallocate(position, sizeHint, allocator);

        return ref buffer;
    }

    public MemoryOwner<T> DetachBuffer()
    {
        MemoryOwner<T> result;

        if (position is 0)
        {
            result = default;
            buffer.Clear(RuntimeHelpers.IsReferenceOrContainsReferences<T>());
        }
        else
        {
            result = new(buffer, position);
            position = 0;
        }

        buffer = default;
        return result;
    }

    public void Dispose()
    {
        buffer.Clear(RuntimeHelpers.IsReferenceOrContainsReferences<T>());
        buffer = default;
        position = 0;
    }

    public readonly override string ToString() => WrittenMemory.ToString();

    [StructLayout(LayoutKind.Auto)]
    public readonly ref struct Ref(ref InlineBufferWriter<T> writer) : IBufferWriter<T>, ITypedReference<InlineBufferWriter<T>>
    {
        private readonly ref InlineBufferWriter<T> writer = ref writer;

        void IBufferWriter<T>.Advance(int count) => writer.Advance(count);

        Memory<T> IBufferWriter<T>.GetMemory(int sizeHint) => writer.GetMemory(sizeHint);

        Span<T> IBufferWriter<T>.GetSpan(int sizeHint) => writer.GetSpan(sizeHint);

        ref readonly InlineBufferWriter<T> ITypedReference<InlineBufferWriter<T>>.Value => ref writer;
    }
}