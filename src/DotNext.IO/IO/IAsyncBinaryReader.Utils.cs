using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotNext.IO;

using Buffers;
using Buffers.Binary;
using Numerics;

partial interface IAsyncBinaryReader
{
    // the maximum size of the buffer that can be allocated before the data arrives
    internal const int MaxPreallocationSize = 64 * 1024;

    // reads the block from the source that cannot report the number of available bytes
    internal static async ValueTask<MemoryOwner<byte>> ReadAsync<TReader>(TReader reader, int length, MemoryAllocator<byte> allocator,
        CancellationToken token)
        where TReader : struct, IMemoryBlockReader
    {
        var result = allocator.AllocateExactly(int.Min(length, MaxPreallocationSize));
        try
        {
            for (int offset = 0, size = result.Length;; size = (int)long.Min(length, size * 2L))
            {
                // the buffer grows only when its previous part is filled with the received data
                result.Resize(size, allocator);
                await reader.ReadExactlyAsync(result.Memory[offset..size], token).ConfigureAwait(false);

                if ((offset = size) == length)
                    break;
            }

            result.TryResize(length);
        }
        catch
        {
            result.Dispose();
            throw;
        }

        return result;
    }

    // decodes the value that doesn't fit into the inline buffer
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    internal static async ValueTask<T> ReadFormattableAsync<T, TReader>(TReader reader, CancellationToken token)
        where T : IBinaryFormattable<T>
        where TReader : struct, IMemoryBlockReader
    {
        using var buffer = MemoryAllocator<byte>.Default.AllocateExactly(T.Size);
        await reader.ReadExactlyAsync(buffer.Memory, token).ConfigureAwait(false);
        return T.Parse(buffer.Span);
    }

    // decodes the integer of the type that is not well-known
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    internal static async ValueTask<T> ReadIntegerAsync<T, TReader>(TReader reader, bool littleEndian, CancellationToken token)
        where T : IBinaryInteger<T>
        where TReader : struct, IMemoryBlockReader
    {
        using var buffer = MemoryAllocator<byte>.Default.AllocateExactly(Number.get_MaxByteCount<T>());
        await reader.ReadExactlyAsync(buffer.Memory, token).ConfigureAwait(false);

        var isUnsigned = Number.get_IsSigned<T>() is false;
        return littleEndian
            ? T.ReadLittleEndian(buffer.Span, isUnsigned)
            : T.ReadBigEndian(buffer.Span, isUnsigned);
    }

    internal interface IMemoryBlockReader
    {
        ValueTask ReadExactlyAsync(Memory<byte> buffer, CancellationToken token);
    }

    [StructLayout(LayoutKind.Auto)]
    internal readonly struct BinaryBlockReader(IAsyncBinaryReader reader) : IMemoryBlockReader
    {
        ValueTask IMemoryBlockReader.ReadExactlyAsync(Memory<byte> buffer, CancellationToken token)
            => reader.ReadAsync(buffer, token);
    }
}