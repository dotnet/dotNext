using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace DotNext.IO;

using Buffers;
using Buffers.Binary;
using Text;
using static Runtime.CompilerServices.ConfiguredValueTaskAwaitableExtensions;

public static partial class StreamExtensions
{
    /// <summary>
    /// Encodes formattable value as a sequence of bytes.
    /// </summary>
    /// <typeparam name="T">The type of formattable value.</typeparam>
    /// <param name="stream">The stream to write into.</param>
    /// <param name="value">The type value to be written as string.</param>
    /// <param name="buffer">The buffer to be used for characters encoding.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is too small to encode <paramref name="value"/>.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    public static ValueTask WriteAsync<T>(this Stream stream, T value, Memory<byte> buffer, CancellationToken token = default)
        where T : IBinaryFormattable<T>
    {
        if (buffer.Length < T.Size)
            return ValueTask.FromException(ArgumentException.BufferTooSmall(nameof(buffer)));

        buffer = buffer.Slice(0, T.Size);
        value.Format(buffer.Span);
        return stream.WriteAsync(buffer, token);
    }

    /// <summary>
    /// Writes the integer to the stream in little-endian format.
    /// </summary>
    /// <typeparam name="T">The integer type.</typeparam>
    /// <param name="stream">The stream to write into.</param>
    /// <param name="value">The value to be written in little-endian format.</param>
    /// <param name="buffer">The buffer to be used for characters encoding.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is too small to encode <paramref name="value"/>.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    public static ValueTask WriteLittleEndianAsync<T>(this Stream stream, T value, Memory<byte> buffer, CancellationToken token = default)
        where T : IBinaryInteger<T>
    {
        return value.TryWriteLittleEndian(buffer.Span, out var bytesWritten)
            ? stream.WriteAsync(buffer.Slice(0, bytesWritten), token)
            : ValueTask.FromException(ArgumentException.BufferTooSmall(nameof(buffer)));
    }

    /// <summary>
    /// Writes the integer to the stream in big-endian format.
    /// </summary>
    /// <typeparam name="T">The integer type.</typeparam>
    /// <param name="stream">The stream to write into.</param>
    /// <param name="value">The value to be written in big-endian format.</param>
    /// <param name="buffer">The buffer to be used for characters encoding.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is too small to encode <paramref name="value"/>.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    public static ValueTask WriteBigEndianAsync<T>(this Stream stream, T value, Memory<byte> buffer, CancellationToken token = default)
        where T : IBinaryInteger<T>
    {
        return value.TryWriteBigEndian(buffer.Span, out var bytesWritten)
            ? stream.WriteAsync(buffer.Slice(0, bytesWritten), token)
            : ValueTask.FromException(ArgumentException.BufferTooSmall(nameof(buffer)));
    }

    /// <summary>
    /// Encodes the octet string asynchronously.
    /// </summary>
    /// <param name="stream">The stream to write into.</param>
    /// <param name="value">The octet string to encode.</param>
    /// <param name="lengthFormat">The format of the octet string length that must be inserted before the payload.</param>
    /// <param name="buffer">The buffer for internal I/O operations.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous state of the operation.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is too small for encoding minimal portion of <paramref name="value"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    public static ValueTask WriteAsync(this Stream stream, ReadOnlyMemory<byte> value, LengthFormat lengthFormat, Memory<byte> buffer, CancellationToken token = default)
    {
        if (stream is null)
            return ValueTask.FromException(new ArgumentNullException(nameof(stream)));

        var lengthSize = lengthFormat.GetLengthSize(value.Length);
        if (buffer.Length < lengthSize)
            return ValueTask.FromException(ArgumentException.BufferTooSmall(nameof(buffer)));

        var written = buffer.Span.WriteLength(value.Length, lengthFormat);
        Debug.Assert(written == lengthSize);

        if (buffer.Length - lengthSize >= value.Length)
        {
            value.Span.CopyTo(buffer.Span.Slice(lengthSize));
            return stream.WriteAsync(buffer.Slice(0, lengthSize + value.Length), token);
        }

        return WriteSlowAsync(stream, buffer.Slice(0, lengthSize), value, token);

        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
        static async ValueTask WriteSlowAsync(Stream stream, ReadOnlyMemory<byte> lengthBuffer, ReadOnlyMemory<byte> value, CancellationToken token)
        {
            await stream.WriteAsync(lengthBuffer, token).ConfigureAwait(false);
            await stream.WriteAsync(value, token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes a length-prefixed or raw string to the stream asynchronously using supplied reusable buffer.
    /// </summary>
    /// <remarks>
    /// This method doesn't encode the length of the string.
    /// </remarks>
    /// <param name="stream">The stream to write into.</param>
    /// <param name="chars">The string to be encoded.</param>
    /// <param name="context">The encoding context.</param>
    /// <param name="lengthFormat">String length encoding format; or <see langword="null"/> to prevent encoding of string length.</param>
    /// <param name="buffer">The buffer allocated by the caller needed for characters encoding.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous state of the operation.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is too small for encoding minimal portion of <paramref name="chars"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    public static ValueTask<long> EncodeAsync(this Stream stream, ReadOnlyMemory<char> chars, EncodingContext context, LengthFormat? lengthFormat, Memory<byte> buffer, CancellationToken token = default)
    {
        if (stream is null)
            return ValueTask.FromException<long>(new ArgumentNullException(nameof(stream)));

        if (lengthFormat.HasValue)
            return stream.EncodePrefixedAsync(chars, context, lengthFormat.GetValueOrDefault(), buffer, token);

        if (buffer.Length < context.Encoding.GetMaxByteCount(1))
            return ValueTask.FromException<long>(ArgumentException.BufferTooSmall(nameof(buffer)));

        return chars.IsEmpty
            ? ValueTask.FromResult(0L)
            : stream.EncodeChunksAsync(chars, context, buffer, initialResult: 0L, token);
    }
    
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private static async ValueTask<long> EncodeChunksAsync(
        this Stream stream,
        ReadOnlyMemory<char> chars,
        EncodingContext context,
        Memory<byte> buffer,
        long initialResult,
        CancellationToken token)
    {
        var result = initialResult;

        // the encoder can keep the bytes produced by the fallback if the buffer is full, even if all chars are used
        var encoder = context.GetEncoder();
        var maxByteCount = context.Encoding.GetMaxByteCount(1);
        for (int charsUsed, bytesWritten, completed = 0; completed is 0; chars = chars.Slice(charsUsed), result += bytesWritten)
        {
            var flush = chars.Length <= buffer.Length / maxByteCount;
            encoder.Convert(chars.Span, buffer.Span, flush, out charsUsed, out bytesWritten, out var isCompleted);
            if (isCompleted && flush)
                completed = 1;

            if (bytesWritten > 0)
                await stream.WriteAsync(buffer.Slice(0, bytesWritten), token).ConfigureAwait(false);
        }

        return result;
    }

    private static ValueTask<long> EncodePrefixedAsync(this Stream stream, ReadOnlyMemory<char> chars, EncodingContext context,
        LengthFormat lengthFormat, Memory<byte> buffer, CancellationToken token)
    {
        var byteCount = context.Encoding.GetByteCount(chars.Span);
        var lengthSize = lengthFormat.GetLengthSize(byteCount);
        if (buffer.Length < lengthSize)
            return ValueTask.FromException<long>(ArgumentException.BufferTooSmall(nameof(buffer)));

        if (buffer.Length - lengthSize >= byteCount)
            return stream.EncodePrefixedFastAsync(chars.Span, in context, lengthFormat, buffer, byteCount, lengthSize, token);

        if (byteCount > buffer.Length && buffer.Length < context.Encoding.GetMaxByteCount(1))
            return ValueTask.FromException<long>(ArgumentException.BufferTooSmall(nameof(buffer)));

        return EncodePrefixedSlowAsync(stream, chars, context, lengthFormat, byteCount, lengthSize, buffer, token);
        
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        static async ValueTask<long> EncodePrefixedSlowAsync(
            Stream stream,
            ReadOnlyMemory<char> chars,
            EncodingContext context,
            LengthFormat lengthFormat,
            int byteCount,
            int lengthSize,
            Memory<byte> buffer,
            CancellationToken token)
        {
            var written = buffer.Span.WriteLength(byteCount, lengthFormat);
            Debug.Assert(written == lengthSize);
            await stream.WriteAsync(buffer.Slice(0, lengthSize), token).ConfigureAwait(false);

            if (byteCount is 0)
                return lengthSize;

            if (byteCount <= buffer.Length)
            {
                written = context.GetBytes(chars.Span, buffer.Span);
                Debug.Assert(written == byteCount);
                await stream.WriteAsync(buffer.Slice(0, byteCount), token).ConfigureAwait(false);
                return (long)lengthSize + byteCount;
            }

            return await EncodeChunksAsync(stream, chars, context, buffer, lengthSize, token).ConfigureAwait(false);
        }
    }

    private static ValueTask<long> EncodePrefixedFastAsync(
        this Stream stream,
        ReadOnlySpan<char> chars,
        in EncodingContext context,
        LengthFormat lengthFormat,
        Memory<byte> buffer,
        int byteCount,
        int lengthSize,
        CancellationToken token)
    {
        var bufferSpan = buffer.Span;
        var written = lengthSize > 0
            ? bufferSpan.WriteLength(byteCount, lengthFormat)
            : 0;
        Debug.Assert(written == lengthSize);

        written = byteCount > 0
            ? context.GetBytes(chars, bufferSpan.Slice(lengthSize))
            : 0;
        Debug.Assert(written == byteCount);

        var totalSize = lengthSize + byteCount;
        var task = stream.WriteAsync(buffer.Slice(0, totalSize), token);
        return task.IsCompletedSuccessfully
            ? ValueTask.FromResult<long>(totalSize)
            : task.ConfigureAwait(false).WaitAsync<long>(totalSize);
    }

    /// <summary>
    /// Encodes formattable value as a set of characters using the specified encoding.
    /// </summary>
    /// <typeparam name="T">The type of formattable value.</typeparam>
    /// <param name="stream">The stream to write into.</param>
    /// <param name="value">The type value to be written as string.</param>
    /// <param name="context">The context describing encoding of characters.</param>
    /// <param name="lengthFormat">String length encoding format; or <see langword="null"/> to prevent encoding of string length.</param>
    /// <param name="buffer">The buffer to be used for characters encoding.</param>
    /// <param name="format">The format of the value.</param>
    /// <param name="provider">The format provider.</param>
    /// <param name="allocator">A memory allocator for internal buffer of chars.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The number of written bytes.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is too small for encoding minimal portion of the formatted value.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    public static ValueTask<long> FormatAsync<T>(this Stream stream, T value, EncodingContext context, LengthFormat? lengthFormat, Memory<byte> buffer, string? format = null, IFormatProvider? provider = null, MemoryAllocator<char>? allocator = null, CancellationToken token = default)
        where T : ISpanFormattable
    {
        ValueTask<long> task;
        if (stream is null)
        {
            task = ValueTask.FromException<long>(new ArgumentNullException(nameof(stream)));
        }
        else if (buffer.IsEmpty)
        {
            task = ValueTask.FromException<long>(ArgumentException.BufferTooSmall(nameof(buffer)));
        }
        else if (!TryEncodePrefixed(stream, value, in context, lengthFormat, buffer, format, provider, allocator, out task, token))
        {
            task = FormatSlowAsync(stream, value, context, lengthFormat, buffer, format, provider, allocator.DefaultIfNull, token);
        }

        return task;

        [SkipLocalsInit]
        static bool TryEncodePrefixed(Stream stream, T value, in EncodingContext context, LengthFormat? lengthFormat,
            Memory<byte> buffer,
            string? format,
            IFormatProvider? provider,
            MemoryAllocator<char>? allocator, out ValueTask<long> task, CancellationToken token)
        {
            Span<char> charBuffer = stackalloc char[SpanOwner<char>.StackallocThreshold];
            var result = value.TryFormat(charBuffer, out var charsWritten, format, provider);
            task = result
                ? EncodePrefixedAsync(stream,
                    charBuffer.Slice(0, charsWritten),
                    in context,
                    lengthFormat,
                    buffer,
                    allocator,
                    token)
                : default;

            return result;
        }

        static ValueTask<long> EncodePrefixedAsync(Stream stream, ReadOnlySpan<char> chars, in EncodingContext context, LengthFormat? lengthFormat,
            Memory<byte> buffer, MemoryAllocator<char>? allocator, CancellationToken token)
        {
            var byteCount = context.Encoding.GetByteCount(chars);
            var lengthSize = lengthFormat?.GetLengthSize(byteCount) ?? 0;

            if (byteCount is 0 && lengthSize is 0)
                return ValueTask.FromResult(0L);

            return buffer.Length >= lengthSize && buffer.Length - lengthSize >= byteCount
                ? stream.EncodePrefixedFastAsync(chars,
                    in context,
                    lengthFormat.GetValueOrDefault(),
                    buffer,
                    byteCount,
                    lengthSize,
                    token)
                : EncodeAndDisposeAsync(stream,
                    chars.Copy(allocator),
                    context,
                    lengthFormat,
                    buffer,
                    token);
        }

        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        static async ValueTask<long> EncodeAndDisposeAsync(
            Stream stream,
            MemoryOwner<char> owner,
            EncodingContext context,
            LengthFormat? lengthFormat,
            Memory<byte> buffer,
            CancellationToken token)
        {
            using (owner)
                return await stream.EncodeAsync(owner.Memory, context, lengthFormat, buffer, token).ConfigureAwait(false);
        }

        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        static async ValueTask<long> FormatSlowAsync(
            Stream stream,
            T value,
            EncodingContext context,
            LengthFormat? lengthFormat,
            Memory<byte> buffer,
            string? format,
            IFormatProvider? provider,
            MemoryAllocator<char> allocator,
            CancellationToken token)
        {
            for (var charBufferSize = SpanOwner<char>.StackallocThreshold << 1; ; charBufferSize = BufferWriter.Grow(charBufferSize))
            {
                using var owner = allocator.AllocateAtLeast(charBufferSize);

                if (value.TryFormat(owner.Span, out var charsWritten, format, provider))
                    return await stream.EncodeAsync(owner.Memory.Slice(0, charsWritten), context, lengthFormat, buffer, token).ConfigureAwait(false);

                charBufferSize = int.Max(charBufferSize, owner.Length);
            }
        }
    }

    /// <summary>
    /// Encodes formattable value as a set of UTf-8 encoded characters.
    /// </summary>
    /// <typeparam name="T">The type of formattable value.</typeparam>
    /// <param name="stream">The stream to write into.</param>
    /// <param name="value">The type value to be written as string.</param>
    /// <param name="lengthFormat">String length encoding format.</param>
    /// <param name="buffer">The buffer to be used for characters encoding.</param>
    /// <param name="format">The format of the value.</param>
    /// <param name="provider">The format provider.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The number of written bytes.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is too small for the length and the formatted value.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    public static ValueTask<int> FormatAsync<T>(this Stream stream, T value, LengthFormat? lengthFormat, Memory<byte> buffer, string? format = null, IFormatProvider? provider = null, CancellationToken token = default)
        where T : IUtf8SpanFormattable
    {
        if (stream is null)
            return ValueTask.FromException<int>(new ArgumentNullException(nameof(stream)));

        var expectedLengthSize = lengthFormat?.MinLengthSize ?? 0;
        if (buffer.Length < expectedLengthSize || !value.TryFormat(buffer.Span.Slice(expectedLengthSize), out var dataSize, format, provider))
            return ValueTask.FromException<int>(ArgumentException.BufferTooSmall(nameof(buffer)));

        int actualLengthSize;
        if (lengthFormat is { } fmt)
        {
            actualLengthSize = fmt.GetLengthSize(dataSize);
            if (actualLengthSize > expectedLengthSize)
            {
                Debug.Assert(fmt is LengthFormat.Compressed);

                if (buffer.Length - actualLengthSize < dataSize)
                    return ValueTask.FromException<int>(ArgumentException.BufferTooSmall(nameof(buffer)));

                buffer.Span.Slice(expectedLengthSize, dataSize).CopyTo(buffer.Span.Slice(actualLengthSize));
            }

            var written = buffer.Span.WriteLength(dataSize, fmt);
            Debug.Assert(written == actualLengthSize);
        }
        else
        {
            actualLengthSize = 0;
        }

        var totalSize = actualLengthSize + dataSize;
        var task = stream.WriteAsync(buffer.Slice(0, totalSize), token);
        return task.IsCompletedSuccessfully
            ? ValueTask.FromResult(totalSize)
            : task.ConfigureAwait(false).WaitAsync(totalSize);
    }

    /// <summary>
    /// Writes sequence of bytes to the underlying stream asynchronously.
    /// </summary>
    /// <param name="stream">The stream to write into.</param>
    /// <param name="sequence">The sequence of bytes.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous execution of this method.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    public static ValueTask WriteAsync(this Stream stream, ReadOnlySequence<byte> sequence, CancellationToken token = default)
    {
        return sequence.IsSingleSegment
            ? stream.WriteAsync(sequence.First, token)
            : WriteSegmentsAsync(stream, sequence, token);

        static async ValueTask WriteSegmentsAsync(Stream stream, ReadOnlySequence<byte> sequence, CancellationToken token)
        {
            foreach (var block in sequence)
                await stream.WriteAsync(block, token).ConfigureAwait(false);
        }
    }
}