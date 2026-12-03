using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace DotNext.IO;

using Buffers;
using Buffers.Binary;
using Numerics;
using static Runtime.CompilerServices.ConfiguredValueTaskAwaitableExtensions;
using EncodingContext = Text.EncodingContext;

/// <summary>
/// Providers a uniform way to encode the data.
/// </summary>
/// <seealso cref="IAsyncBinaryReader"/>
public interface IAsyncBinaryWriter : ISupplier<ReadOnlyMemory<byte>, CancellationToken, ValueTask>
{
    /// <summary>
    /// Encodes formattable value as a set of bytes.
    /// </summary>
    /// <typeparam name="T">The type of formattable value.</typeparam>
    /// <param name="value">The value to be written as a sequence of bytes.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    ValueTask WriteAsync<T>(T value, CancellationToken token = default)
        where T : IBinaryFormattable<T>
    {
        return value.TryFormat(Buffer.Span)
            ? AdvanceAsync(T.Size, token)
            : WriteSlowAsync(value, token);
    }

    private async ValueTask WriteSlowAsync<T>(T value, CancellationToken token = default)
        where T : IBinaryFormattable<T>
    {
        using var buffer = value.Format();
        await WriteAsync(buffer.Memory, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes integer value in little-endian format.
    /// </summary>
    /// <typeparam name="T">The integer type.</typeparam>
    /// <param name="value">The value to be written in little-endian format.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    ValueTask WriteLittleEndianAsync<T>(T value, CancellationToken token = default)
        where T : IBinaryInteger<T>
    {
        return value.TryWriteLittleEndian(Buffer.Span, out var bytesWritten)
            ? AdvanceAsync(bytesWritten, token)
            : WriteLittleEndianSlowAsync(value, token);
    }

    private async ValueTask WriteLittleEndianSlowAsync<T>(T value, CancellationToken token)
        where T : IBinaryInteger<T>
    {
        using var buffer = MemoryAllocator<byte>.Default.AllocateExactly(Number.get_MaxByteCount<T>());
        value.TryWriteLittleEndian(buffer.Span, out var bytesWritten);
        await WriteAsync(buffer.Memory.Slice(0, bytesWritten), token).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes integer value in big-endian format.
    /// </summary>
    /// <typeparam name="T">The integer type.</typeparam>
    /// <param name="value">The value to be written in big-endian format.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    ValueTask WriteBigEndianAsync<T>(T value, CancellationToken token = default)
        where T : IBinaryInteger<T>
    {
        return value.TryWriteBigEndian(Buffer.Span, out var bytesWritten)
            ? AdvanceAsync(bytesWritten, token)
            : WriteBigEndianSlowAsync(value, token);
    }

    private async ValueTask WriteBigEndianSlowAsync<T>(T value, CancellationToken token)
        where T : IBinaryInteger<T>
    {
        using var buffer = MemoryAllocator<byte>.Default.AllocateExactly(Number.get_MaxByteCount<T>());
        value.TryWriteBigEndian(buffer.Span, out var bytesWritten);
        await WriteAsync(buffer.Memory.Slice(0, bytesWritten), token).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the buffer to modify.
    /// </summary>
    /// <seealso cref="AdvanceAsync(int, CancellationToken)"/>
    [EditorBrowsable(EditorBrowsableState.Advanced)]
    Memory<byte> Buffer { get; }

    /// <summary>
    /// Instructs the writer that the specified number of bytes of <see cref="Buffer"/> is modified.
    /// </summary>
    /// <param name="bytesWritten">The number of written bytes to <see cref="Buffer"/>.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bytesWritten"/> is negative.</exception>
    [EditorBrowsable(EditorBrowsableState.Advanced)]
    ValueTask AdvanceAsync(int bytesWritten, CancellationToken token = default);

    /// <summary>
    /// Encodes a block of memory, optionally prefixed with the length encoded as a sequence of bytes
    /// according to the specified format.
    /// </summary>
    /// <param name="input">A block of memory.</param>
    /// <param name="lengthFormat">Indicates how the length of the BLOB must be encoded; or <see langword="null"/> to prevent length encoding.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    ValueTask WriteAsync(ReadOnlyMemory<byte> input, LengthFormat? lengthFormat = null, CancellationToken token = default)
    {
        return lengthFormat.HasValue
            ? WriteAsync(input, lengthFormat.GetValueOrDefault(), token)
            : WriteAsync(input, token);
    }

    private ValueTask WriteAsync(ReadOnlyMemory<byte> input, LengthFormat lengthFormat, CancellationToken token)
    {
        var lengthSize = lengthFormat.GetLengthSize(input.Length);
        var buffer = Buffer;
        if (buffer.Length >= lengthSize && buffer.Length - lengthSize >= input.Length)
        {
            var written = buffer.Span.WriteLength(input.Length, lengthFormat);
            Debug.Assert(written == lengthSize);
            input.Span.CopyTo(buffer.Span.Slice(lengthSize));
            return AdvanceAsync(lengthSize + input.Length, token);
        }

        return WriteSlowAsync(input, lengthFormat, lengthSize, token);
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask WriteSlowAsync(ReadOnlyMemory<byte> input, LengthFormat lengthFormat, int lengthSize, CancellationToken token)
    {
        await WriteLengthAsync(input.Length, lengthFormat, lengthSize, token).ConfigureAwait(false);
        await WriteAsync(input, token).ConfigureAwait(false);
    }

    private async ValueTask WriteAsync(ReadOnlyMemory<byte> input, CancellationToken token)
    {
        for (int bytesWritten; !input.IsEmpty; input = input.Slice(bytesWritten))
        {
            bytesWritten = input.Span >>> Buffer.Span;
            await AdvanceAsync(bytesWritten, token).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    ValueTask ISupplier<ReadOnlyMemory<byte>, CancellationToken, ValueTask>.Invoke(ReadOnlyMemory<byte> input, CancellationToken token)
        => WriteAsync(input, lengthFormat: null, token);

    /// <summary>
    /// Attempts to get synchronous writer.
    /// </summary>
    /// <returns>Synchronous writer wrapped by this asynchronous writer; or <see langword="null"/> if underlying I/O is fully asynchronous.</returns>
    IBufferWriter<byte>? TryGetBufferWriter() => null;

    /// <summary>
    /// Encodes a block of characters using the specified encoding.
    /// </summary>
    /// <param name="chars">The characters to encode.</param>
    /// <param name="context">The context describing encoding of characters.</param>
    /// <param name="lengthFormat">String length encoding format; or <see langword="null"/> to prevent encoding of string length.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The number of written bytes.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    ValueTask<long> EncodeAsync(ReadOnlyMemory<char> chars, EncodingContext context, LengthFormat? lengthFormat = null,
        CancellationToken token = default)
    {
        if (lengthFormat.HasValue)
            return EncodePrefixedAsync(chars, context, lengthFormat.GetValueOrDefault(), token);

        return chars.IsEmpty
            ? ValueTask.FromResult(0L)
            : EncodeSlowAsync(chars, context, initialResult: 0L, token);
    }

    private ValueTask<long> EncodePrefixedAsync(
        ReadOnlyMemory<char> chars,
        EncodingContext context,
        LengthFormat lengthFormat,
        CancellationToken token)
    {
        var byteCount = context.Encoding.GetByteCount(chars.Span);
        var lengthSize = lengthFormat.GetLengthSize(byteCount);
        var buffer = Buffer;
        return buffer.Length >= lengthSize && buffer.Length - lengthSize >= byteCount
            ? EncodePrefixedFastAsync(chars.Span, in context, lengthFormat, buffer.Span, byteCount, lengthSize, token)
            : EncodePrefixedSlowAsync(chars, context, lengthFormat, byteCount, lengthSize, token);
    }

    private ValueTask<long> EncodePrefixedFastAsync(ReadOnlySpan<char> chars,
        in EncodingContext context,
        LengthFormat lengthFormat,
        Span<byte> buffer,
        int byteCount,
        int lengthSize,
        CancellationToken token)
    {
        var written = lengthSize > 0
            ? buffer.WriteLength(byteCount, lengthFormat)
            : 0;
        Debug.Assert(written == lengthSize);

        written = byteCount > 0
            ? context.GetBytes(chars, buffer.Slice(lengthSize))
            : 0;
        Debug.Assert(written == byteCount);

        var totalSize = lengthSize + byteCount;
        var task = AdvanceAsync(totalSize, token);
        return task.IsCompletedSuccessfully
            ? ValueTask.FromResult<long>(totalSize)
            : task.ConfigureAwait(false).WaitAsync<long>(totalSize);
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<long> EncodePrefixedSlowAsync(
        ReadOnlyMemory<char> chars,
        EncodingContext context,
        LengthFormat lengthFormat,
        int byteCount,
        int lengthSize,
        CancellationToken token)
    {
        var written = await WriteLengthAsync(byteCount, lengthFormat, lengthSize, token).ConfigureAwait(false);
        Debug.Assert(written == lengthSize);

        return byteCount > 0
            ? await EncodeSlowAsync(chars, context, lengthSize, token).ConfigureAwait(false)
            : lengthSize;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<long> EncodeSlowAsync(ReadOnlyMemory<char> chars, EncodingContext context, long initialResult, CancellationToken token)
    {
        var result = initialResult;

        // the encoder can keep the bytes produced by the fallback if the buffer is full, even if all chars are used
        var encoder = context.GetEncoder();
        var maxByteCount = context.Encoding.GetMaxByteCount(1);
        for (int charsUsed, bytesWritten, completed = 0; completed is 0; chars = chars.Slice(charsUsed), result += bytesWritten)
        {
            var buffer = Buffer;

            bool flush, isCompleted;
            if (buffer.Length < maxByteCount)
            {
                using var extraBuffer = MemoryAllocator<byte>.Default.AllocateExactly(maxByteCount);
                flush = chars.Length <= 1;
                await EncodeAsync(encoder, chars.Span, extraBuffer.Memory, flush, isFragment: false, out charsUsed, out bytesWritten, out isCompleted,
                        token)
                    .ConfigureAwait(false);
            }
            else
            {
                flush = chars.Length <= buffer.Length / maxByteCount;
                await EncodeAsync(encoder, chars.Span, buffer, flush, isFragment: true, out charsUsed, out bytesWritten, out isCompleted, token)
                    .ConfigureAwait(false);
            }

            if (isCompleted && flush)
                completed = 1;
        }

        return result;
    }

    private ValueTask EncodeAsync(
        Encoder encoder,
        ReadOnlySpan<char> chars,
        Memory<byte> buffer,
        bool flush,
        bool isFragment,
        out int charsUsed,
        out int bytesWritten,
        out bool completed,
        CancellationToken token)
    {
        encoder.Convert(chars, buffer.Span, flush, out charsUsed, out bytesWritten, out completed);
        if (bytesWritten is 0)
            return ValueTask.CompletedTask;

        return isFragment
            ? AdvanceAsync(bytesWritten, token)
            : WriteAsync(buffer.Slice(0, bytesWritten), token);
    }

    private bool TryWriteLengthFast(int length, LengthFormat lengthFormat, int lengthSize, out int bytesWritten)
    {
        var buffer = Buffer;

        var canBeDoneSynchronously = buffer.Length >= lengthSize;
        bytesWritten = canBeDoneSynchronously
            ? buffer.Span.WriteLength(length, lengthFormat)
            : 0;

        return canBeDoneSynchronously;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> WriteLengthAsync(int length, LengthFormat lengthFormat, int lengthSize, CancellationToken token)
    {
        if (TryWriteLengthFast(length, lengthFormat, lengthSize, out var bytesWritten))
        {
            await AdvanceAsync(bytesWritten, token).ConfigureAwait(false);
        }
        else
        {
            bytesWritten = await WriteLengthSlowAsync(length, lengthFormat, lengthSize, token).ConfigureAwait(false);
        }

        return bytesWritten;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> WriteLengthSlowAsync(int length, LengthFormat lengthFormat, int lengthSize, CancellationToken token)
    {
        using var buffer = MemoryAllocator<byte>.Default.AllocateExactly(lengthSize);
        length = buffer.Span.WriteLength(length, lengthFormat);
        Debug.Assert(length == lengthSize);
        await WriteAsync(buffer.Memory.Slice(0, length), token).ConfigureAwait(false);
        return length;
    }

    /// <summary>
    /// Encodes formattable value as a set of characters using the specified encoding.
    /// </summary>
    /// <typeparam name="T">The type of formattable value.</typeparam>
    /// <param name="value">The value to be written as string.</param>
    /// <param name="context">The context describing encoding of characters.</param>
    /// <param name="lengthFormat">String length encoding format.</param>
    /// <param name="format">The format of the value.</param>
    /// <param name="provider">The format provider.</param>
    /// <param name="allocator">Characters buffer allocator.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The number of written bytes.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    ValueTask<long> FormatAsync<T>(T value, EncodingContext context, LengthFormat? lengthFormat = null, string? format = null,
        IFormatProvider? provider = null, MemoryAllocator<char>? allocator = null, CancellationToken token = default)
        where T : ISpanFormattable
    {
        if (!TryEncodePrefixed(value, in context, lengthFormat, format, provider, allocator, out var task, token))
        {
            task = FormatSlowAsync(value, context, lengthFormat, format, provider, allocator.DefaultIfNull, token);
        }

        return task;
    }

    [SkipLocalsInit]
    private bool TryEncodePrefixed<T>(T value, in EncodingContext context, LengthFormat? lengthFormat,
        string? format,
        IFormatProvider? provider,
        MemoryAllocator<char>? allocator, out ValueTask<long> task, CancellationToken token)
        where T : ISpanFormattable
    {
        Span<char> charBuffer = stackalloc char[SpanOwner<char>.StackallocThreshold];
        var result = value.TryFormat(charBuffer, out var charsWritten, format, provider);
        task = result
            ? EncodePrefixedAsync(charBuffer.Slice(0, charsWritten),
                in context,
                lengthFormat,
                allocator,
                token)
            : default;

        return result;
    }

    private ValueTask<long> EncodePrefixedAsync(ReadOnlySpan<char> chars, in EncodingContext context, LengthFormat? lengthFormat,
        MemoryAllocator<char>? allocator, CancellationToken token)
    {
        var byteCount = context.Encoding.GetByteCount(chars);
        var lengthSize = lengthFormat?.GetLengthSize(byteCount) ?? 0;

        if (byteCount is 0 && lengthSize is 0)
            return ValueTask.FromResult(0L);

        var buffer = Buffer;
        return buffer.Length >= lengthSize && buffer.Length - lengthSize >= byteCount
            ? EncodePrefixedFastAsync(chars,
                in context,
                lengthFormat.GetValueOrDefault(),
                buffer.Span,
                byteCount,
                lengthSize,
                token)
            : EncodeAndDisposeAsync(
                chars.Copy(allocator),
                context,
                lengthFormat,
                token);
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<long> EncodeAndDisposeAsync(
        MemoryOwner<char> owner,
        EncodingContext context,
        LengthFormat? lengthFormat,
        CancellationToken token)
    {
        using (owner)
            return await EncodeAsync(owner.Memory, context, lengthFormat, token).ConfigureAwait(false);
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<long> FormatSlowAsync<T>(
        T value,
        EncodingContext context,
        LengthFormat? lengthFormat,
        string? format,
        IFormatProvider? provider,
        MemoryAllocator<char> allocator,
        CancellationToken token)
        where T : ISpanFormattable
    {
        for (var charBufferSize = SpanOwner<char>.StackallocThreshold << 1;; charBufferSize = BufferWriter.Grow(charBufferSize))
        {
            using var owner = allocator.AllocateAtLeast(charBufferSize);

            if (value.TryFormat(owner.Span, out var charsWritten, format, provider))
                return await EncodeAsync(owner.Memory.Slice(0, charsWritten), context, lengthFormat, token).ConfigureAwait(false);

            charBufferSize = int.Max(charBufferSize, owner.Length);
        }
    }

    /// <summary>
    /// Converts the value to UTF-8 encoded characters.
    /// </summary>
    /// <typeparam name="T">The type of the value to convert.</typeparam>
    /// <param name="value">The value to convert.</param>
    /// <param name="lengthFormat">String length encoding format.</param>
    /// <param name="format">The format of the value.</param>
    /// <param name="provider">The format provider.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The number of written bytes.</returns>
    /// <exception cref="InsufficientMemoryException">The internal buffer cannot place all UTF-8 bytes exposed by <paramref name="value"/>.</exception>
    ValueTask<int> FormatAsync<T>(T value, LengthFormat lengthFormat, string? format = null, IFormatProvider? provider = null,
        CancellationToken token = default)
        where T : IUtf8SpanFormattable
    {
        var buffer = Buffer;

        if (TryFormatUtf8(value, lengthFormat, format, provider, buffer.Span, out var bytesWritten))
        {
            var task = AdvanceAsync(bytesWritten, token);
            return task.IsCompletedSuccessfully
                ? ValueTask.FromResult(bytesWritten)
                : task.ConfigureAwait(false).WaitAsync(bytesWritten);
        }

        return FormatSlowAsync(value, lengthFormat, format, provider, token);
    }

    private static bool TryFormatUtf8<T>(T value, LengthFormat lengthFormat, ReadOnlySpan<char> format, IFormatProvider? provider, Span<byte> buffer, out int bytesWritten)
        where T : IUtf8SpanFormattable
    {
        var expectedLengthSize = lengthFormat.MinLengthSize;
        if (buffer.Length < expectedLengthSize || !value.TryFormat(buffer.Slice(expectedLengthSize), out var dataSize, format, provider))
        {
            bytesWritten = 0;
            return false;
        }

        var actualLengthSize = lengthFormat.GetLengthSize(dataSize);
        if (actualLengthSize > expectedLengthSize)
        {
            Debug.Assert(lengthFormat is LengthFormat.Compressed);

            if (buffer.Length - actualLengthSize < dataSize)
            {
                bytesWritten = 0;
                return false;
            }

            buffer.Slice(expectedLengthSize, dataSize).CopyTo(buffer.Slice(actualLengthSize));
        }

        var written = buffer.WriteLength(dataSize, lengthFormat);
        Debug.Assert(written == actualLengthSize);
        bytesWritten = actualLengthSize + dataSize;
        return true;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> FormatSlowAsync<T>(T value, LengthFormat lengthFormat, string? format, IFormatProvider? provider, CancellationToken token)
        where T : IUtf8SpanFormattable
    {
        for (var bufferSize = SpanOwner<byte>.StackallocThreshold; ; bufferSize = BufferWriter.Grow(bufferSize))
        {
            using var buffer = MemoryAllocator<byte>.Default.AllocateAtLeast(bufferSize);

            if (TryFormatUtf8(value, lengthFormat, format, provider, buffer.Span, out var bytesWritten))
            {
                await WriteAsync(buffer.Memory.Slice(0, bytesWritten), token).ConfigureAwait(false);
                return bytesWritten;
            }

            bufferSize = int.Max(bufferSize, buffer.Length);
        }
    }

    /// <summary>
    /// Writes the content from the specified stream.
    /// </summary>
    /// <param name="source">The stream to read from the source.</param>
    /// <param name="count">The number of bytes to read from the source.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    ValueTask CopyFromAsync(Stream source, long? count = null, CancellationToken token = default)
        => source is null
            ? ValueTask.FromException(new ArgumentNullException(nameof(source)))
            : count.HasValue
                ? CopyFromAsync(source, count.GetValueOrDefault(), token)
                : CopyFromAsync(source, token);

    private async ValueTask CopyFromAsync(Stream source, CancellationToken token)
    {
        for (int bytesWritten; (bytesWritten = await source.ReadAsync(Buffer, token).ConfigureAwait(false)) > 0;)
        {
            await AdvanceAsync(bytesWritten, token).ConfigureAwait(false);
        }
    }

    private async ValueTask CopyFromAsync(Stream source, long count, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        for (int bytesWritten; count > 0L; count -= bytesWritten)
        {
            bytesWritten = await source.ReadAsync(Buffer, token).ConfigureAwait(false);

            if (bytesWritten <= 0)
                throw new EndOfStreamException();

            await AdvanceAsync(bytesWritten, token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes the content from the specified pipe.
    /// </summary>
    /// <param name="source">The pipe to read from.</param>
    /// <param name="count">The number of bytes to read from the source.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    ValueTask CopyFromAsync(PipeReader source, long? count = null, CancellationToken token = default)
        => count.HasValue
            ? Pipelines.PipeExtensions.CopyToAsync(source, this, count.GetValueOrDefault(), token)
            : Pipelines.PipeExtensions.CopyToAsync(source, this, token);

    /// <summary>
    /// Creates default implementation of binary writer for the stream.
    /// </summary>
    /// <remarks>
    /// It is recommended to use extension methods from <see cref="StreamExtensions"/> class
    /// for encoding data to the stream. This method is intended for situation
    /// when you need an object implementing <see cref="IAsyncBinaryWriter"/> interface.
    /// </remarks>
    /// <param name="output">The stream instance.</param>
    /// <param name="buffer">The buffer used for encoding binary data.</param>
    /// <returns>The stream writer.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="output"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is empty.</exception>
    public static IAsyncBinaryWriter Create(Stream output, Memory<byte> buffer)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentException.EnsureWritable(output);
        ArgumentException.ThrowIfEmpty(buffer);

        return new AsyncStreamBinaryAccessor(output, buffer);
    }

    internal static Stream CreateStream<TWriter>(TWriter writer)
        where TWriter : IAsyncBinaryWriter
        => Stream.CreateAsyncWritable(new Wrapper<TWriter>(writer));

    [StructLayout(LayoutKind.Auto)]
    private struct Wrapper<TWriter>(TWriter writer) : ISupplier<ReadOnlyMemory<byte>, CancellationToken, ValueTask>, IFlushable
        where TWriter : IAsyncBinaryWriter
    {
        private TWriter writer = writer; // not readonly to avoid defensive copy
        
        ValueTask ISupplier<ReadOnlyMemory<byte>, CancellationToken, ValueTask>.Invoke(ReadOnlyMemory<byte> source, CancellationToken token)
            => writer.Invoke(source, token);

        void IFlushable.Flush()
        {
        }

        Task IFlushable.FlushAsync(CancellationToken token)
            => token.IsCancellationRequested ? Task.FromCanceled(token) : Task.CompletedTask;
    }
}