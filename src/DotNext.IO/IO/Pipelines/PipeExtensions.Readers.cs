using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using static System.Linq.AsyncEnumerable;

namespace DotNext.IO.Pipelines;

using Buffers;
using Buffers.Binary;
using Collections.Generic;
using Text;

partial class PipeExtensions
{
    internal static ValueTask<TResult> ReadAsync<TResult, TParser>(PipeReader reader, TParser parser, CancellationToken token)
        where TParser : struct, IBufferReader, ISupplier<TResult>
    {
        // parse synchronously as many as possible
        if (TryReadBuffered(reader, ref parser))
        {
            return parser.RemainingBytes > 0
                ? ReadSlowAsync(reader, parser, token)
                : ValueTask.FromResult(parser.Invoke());
        }

        return ValueTask.FromCanceled<TResult>(token.IsCancellationRequested
            ? token
            : new(true));

        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        static async ValueTask<TResult> ReadSlowAsync(PipeReader reader, TParser parser, CancellationToken token)
        {
            for (SequencePosition consumed; parser.RemainingBytes > 0; reader.AdvanceTo(consumed))
            {
                var readResult = await reader.ReadAsync(token).ConfigureAwait(false);
                readResult.ThrowIfCancellationRequested(reader, token);
                var buffer = readResult.Buffer;
                if (buffer.IsEmpty)
                    break;

                consumed = parser.Append(buffer);
            }

            parser.EndOfStream();
            return parser.Invoke();
        }
    }

    private static ValueTask ReadAsync<TParser>(PipeReader reader, TParser parser, CancellationToken token)
        where TParser : struct, IBufferReader
    {
        // parse synchronously as many as possible
        if (!TryReadBuffered(reader, ref parser))
            return ValueTask.FromCanceled(token.IsCancellationRequested ? token : new(true));

        return parser.RemainingBytes > 0
            ? ReadSlowAsync(reader, parser, token)
            : ValueTask.CompletedTask;

        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
        static async ValueTask ReadSlowAsync(PipeReader reader, TParser parser, CancellationToken token)
        {
            for (SequencePosition consumed; parser.RemainingBytes > 0; reader.AdvanceTo(consumed))
            {
                var readResult = await reader.ReadAsync(token).ConfigureAwait(false);
                readResult.ThrowIfCancellationRequested(reader, token);
                var buffer = readResult.Buffer;
                if (buffer.IsEmpty)
                    break;

                consumed = parser.Append(buffer);
            }

            parser.EndOfStream();
        }
    }

    // returns false if the pending read is canceled, the buffered data remains unconsumed in that case
    private static bool TryReadBuffered<TParser>(PipeReader reader, ref TParser parser)
        where TParser : struct, IBufferReader
    {
        if (!reader.TryRead(out var readResult))
            return true;

        var buffer = readResult.Buffer;
        var position = buffer.Start;
        try
        {
            if (readResult.IsCanceled)
                return false;

            position = parser.Append(buffer);
        }
        finally
        {
            reader.AdvanceTo(position);
        }

        return true;
    }

    /// <summary>
    /// Decodes the value of binary formattable type.
    /// </summary>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <returns>The decoded value.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    public static ValueTask<T> ReadAsync<T>(this PipeReader reader, CancellationToken token = default)
        where T : IBinaryFormattable<T>
    {
        return BinaryFormattable256Reader<T>.IsApplicable
            ? ReadAsync<T, BinaryFormattable256Reader<T>>(reader, new(), token)
            : IAsyncBinaryReader.ReadFormattableAsync<T, PipeBlockReader>(new(reader), token);
    }

    /// <summary>
    /// Reads integer encoded in little-endian format.
    /// </summary>
    /// <typeparam name="T">The integer type.</typeparam>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The integer value.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    public static ValueTask<T> ReadLittleEndianAsync<T>(this PipeReader reader, CancellationToken token = default)
        where T : IBinaryInteger<T>
    {
        return WellKnownIntegerReader<T>.IsApplicable
            ? ReadAsync<T, WellKnownIntegerReader<T>>(reader, WellKnownIntegerReader<T>.LittleEndian, token)
            : IAsyncBinaryReader.ReadIntegerAsync<T, PipeBlockReader>(new(reader), littleEndian: true, token);
    }

    /// <summary>
    /// Reads integer encoded in big-endian format.
    /// </summary>
    /// <typeparam name="T">The integer type.</typeparam>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The integer value.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    public static ValueTask<T> ReadBigEndianAsync<T>(this PipeReader reader, CancellationToken token = default)
        where T : IBinaryInteger<T>
    {
        return WellKnownIntegerReader<T>.IsApplicable
            ? ReadAsync<T, WellKnownIntegerReader<T>>(reader, WellKnownIntegerReader<T>.BigEndian, token)
            : IAsyncBinaryReader.ReadIntegerAsync<T, PipeBlockReader>(new(reader), littleEndian: false, token);
    }

    private static ValueTask<int> ReadLengthAsync(this PipeReader reader, LengthFormat lengthFormat, CancellationToken token)
        => lengthFormat switch
        {
            LengthFormat.LittleEndian => reader.ReadLittleEndianAsync<int>(token),
            LengthFormat.BigEndian => reader.ReadBigEndianAsync<int>(token),
            LengthFormat.Compressed => ReadAsync<int, SevenBitEncodedIntReader>(reader, new(), token),
            _ => ValueTask.FromException<int>(new ArgumentOutOfRangeException(nameof(lengthFormat))),
        };
    
    /// <summary>
    /// Decodes string asynchronously from pipe.
    /// </summary>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="context">The text decoding context.</param>
    /// <param name="lengthFormat">Represents string length encoding format.</param>
    /// <param name="allocator">The allocator of the buffer of characters.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The buffer of characters.</returns>
    /// <exception cref="EndOfStreamException"><paramref name="reader"/> doesn't contain the necessary number of bytes to restore string.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    /// <exception cref="InvalidDataException">The encoded length is negative.</exception>
    public static async ValueTask<MemoryOwner<char>> DecodeAsync(this PipeReader reader, DecodingContext context, LengthFormat lengthFormat, MemoryAllocator<char>? allocator = null, CancellationToken token = default)
    {
        var length = await reader.ReadLengthAsync(lengthFormat, token).ConfigureAwait(false);

        MemoryOwner<char> result;
        switch (length)
        {
            case < 0:
                throw new InvalidDataException(ExceptionMessages.NegativeLength);
            case > IAsyncBinaryReader.MaxPreallocationSize:
                // the length is untrusted, the pipe buffers the data before the allocation
                var readResult = await reader.ReadAtLeastAsync(length, token).ConfigureAwait(false);
                readResult.ThrowIfCancellationRequested(reader, token);
                result = DecodeBufferedBlock(reader, in context, readResult.Buffer, length, allocator.DefaultIfNull);
                break;
            case > 0:
                result = allocator.DefaultIfNull.AllocateAtLeast(context.Encoding.GetMaxCharCount(length));
                try
                {
                    result.TryResize(
                        await ReadAsync<int, CharBufferDecodingReader>(reader,
                                new(in context, length, result.Memory), token)
                            .ConfigureAwait(false));
                }
                catch
                {
                    // avoid memory leak in case of exception
                    result.Dispose();
                    throw;
                }

                break;
            default:
                result = default;
                break;
        }

        return result;
        
        static MemoryOwner<char> DecodeBufferedBlock(PipeReader reader, in DecodingContext context, ReadOnlySequence<byte> source, int length, MemoryAllocator<char> allocator)
        {
            var consumed = source.Start;
            try
            {
                if (source.Length < length)
                {
                    consumed = source.End;
                    throw new EndOfStreamException();
                }

                var bytes = source.Slice(0, length);
                var result = allocator.AllocateAtLeast(context.Encoding.GetMaxCharCount(length));
                try
                {
                    var decoder = context.GetDecoder();
                    var writtenChars = 0;
                    var remaining = length;
                    for (var position = bytes.Start; bytes.TryGet(ref position, out var block);)
                    {
                        remaining -= block.Length;
                        writtenChars += decoder.GetChars(block.Span, result.Span.Slice(writtenChars), flush: remaining is 0);
                    }

                    result.TryResize(writtenChars);
                }
                catch
                {
                    result.Dispose();
                    throw;
                }

                consumed = bytes.End;
                return result;
            }
            finally
            {
                reader.AdvanceTo(consumed);
            }
        }
    }

    /// <summary>
    /// Decodes the sequence of characters.
    /// </summary>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="context">The decoding context containing string characters encoding.</param>
    /// <param name="lengthFormat">The format of the string length encoded in the stream.</param>
    /// <param name="buffer">The buffer of characters.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The enumerator of characters.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    /// <exception cref="InvalidDataException">The encoded length is negative.</exception>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is too small to decode at least one character.</exception>
    public static IAsyncEnumerable<ReadOnlyMemory<char>> DecodeAsync(this PipeReader reader, DecodingContext context, LengthFormat lengthFormat,
        Memory<char> buffer, CancellationToken token = default)
    {
        var chunkSize = context.GetMaxChunkSize(buffer.Length);
        return chunkSize > 0
            ? DecodeCoreAsync(reader, context.GetDecoder(), lengthFormat, buffer, chunkSize, token)
            : IAsyncEnumerable<ReadOnlyMemory<char>>.Throw(ArgumentException.BufferTooSmall(nameof(buffer)));

        static async IAsyncEnumerable<ReadOnlyMemory<char>> DecodeCoreAsync(PipeReader reader, Decoder decoder, LengthFormat lengthFormat,
            Memory<char> buffer, int chunkSize, [EnumeratorCancellation] CancellationToken token = default)
        {
            var lengthInBytes = await reader.ReadLengthAsync(lengthFormat, token).ConfigureAwait(false);
            if (lengthInBytes < 0)
                throw new InvalidDataException(ExceptionMessages.NegativeLength);

            for (DecodingReader state; lengthInBytes > 0; lengthInBytes -= state.RemainingBytes)
            {
                state = new(decoder, lengthInBytes, chunkSize, buffer);
                var writtenChars = await ReadAsync<int, DecodingReader>(reader, state, token).ConfigureAwait(false);
                yield return buffer.Slice(0, writtenChars);
            }
        }
    }

    /// <summary>
    /// Parses the sequence of characters.
    /// </summary>
    /// <typeparam name="TArg">The type of the argument to be passed to <paramref name="parser"/>.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="arg">The argument to be passed to <paramref name="parser"/>.</param>
    /// <param name="parser">The parser of characters.</param>
    /// <param name="context">The decoding context containing string characters encoding.</param>
    /// <param name="lengthFormat">The format of the string length (in bytes) encoded in the stream.</param>
    /// <param name="allocator">The allocator of internal buffer.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The parsed value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parser"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    /// <exception cref="InvalidDataException">The encoded length is negative.</exception>
    public static async ValueTask<TResult> ParseAsync<TArg, TResult>(this PipeReader reader, TArg arg, Func<ReadOnlySpan<char>, TArg, TResult> parser, DecodingContext context, LengthFormat lengthFormat, MemoryAllocator<char>? allocator = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(parser);

        using var chars = await reader.DecodeAsync(context, lengthFormat, allocator, token).ConfigureAwait(false);
        return parser(chars.Span, arg);
    }

    private static async ValueTask<TResult> ParseAsync<TResult, TArg>(this PipeReader reader, TArg arg, Func<ReadOnlySpan<byte>, TArg, TResult> parser, LengthFormat lengthFormat, CancellationToken token)
    {
        var length = await reader.ReadLengthAsync(lengthFormat, token).ConfigureAwait(false);
        switch (length)
        {
            case < 0:
                throw new InvalidDataException(ExceptionMessages.NegativeLength);
            case > 0:
                var readResult = await reader.ReadAtLeastAsync(length, token).ConfigureAwait(false);
                readResult.ThrowIfCancellationRequested(reader, token);
                return Parse(reader, arg, parser, length, readResult.Buffer);
            default:
                return parser([], arg);
        }

        static TResult Parse(PipeReader reader, TArg arg, Func<ReadOnlySpan<byte>, TArg, TResult> parser, int length, ReadOnlySequence<byte> source)
        {
            var consumed = source.Start;
            try
            {
                if (source.Length < length)
                {
                    consumed = source.End;
                    throw new EndOfStreamException();
                }

                if (source.TryGetBlock(length, out var block))
                {
                    consumed = source.GetPosition(block.Length, consumed);
                    return parser(block.Span, arg);
                }
                else
                {
                    using var destination = (uint)length <= (uint)SpanOwner<byte>.StackallocThreshold
                        ? stackalloc byte[length]
                        : new SpanOwner<byte>(length);

                    length = source.CopyTo(destination.Span, out consumed);
                    return parser(destination.Span.Slice(0, length), arg);
                }
            }
            finally
            {
                reader.AdvanceTo(consumed);
            }
        }
    }

    /// <summary>
    /// Parses the sequence of characters encoded as UTF-8.
    /// </summary>
    /// <typeparam name="T">The type that supports parsing from UTF-8.</typeparam>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="lengthFormat">The format of the string length (in bytes) encoded in the stream.</param>
    /// <param name="provider">Culture-specific formatting information.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The result of parsing.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    /// <exception cref="InvalidDataException">The encoded length is negative.</exception>
    public static ValueTask<T> ParseAsync<T>(this PipeReader reader, LengthFormat lengthFormat, IFormatProvider? provider = null, CancellationToken token = default)
        where T : IUtf8SpanParsable<T>
        => reader.ParseAsync(provider, T.Parse, lengthFormat, token);

    /// <summary>
    /// Parses the numeric value from UTF-8 encoded characters.
    /// </summary>
    /// <typeparam name="T">The numeric type.</typeparam>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="lengthFormat">The format of the string length (in bytes) encoded in the stream.</param>
    /// <param name="style">A combination of number styles.</param>
    /// <param name="provider">Culture-specific formatting information.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The result of parsing.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    /// <exception cref="InvalidDataException">The encoded length is negative.</exception>
    public static ValueTask<T> ParseAsync<T>(this PipeReader reader, LengthFormat lengthFormat, NumberStyles style, IFormatProvider? provider = null, CancellationToken token = default)
        where T : INumberBase<T>
    {
        return reader.ParseAsync((style, provider), Parse, lengthFormat, token);

        static T Parse(ReadOnlySpan<byte> source, (NumberStyles, IFormatProvider?) args)
            => T.Parse(source, args.Item1, args.Item2);
    }

    /// <summary>
    /// Reads the entire content using the specified consumer.
    /// </summary>
    /// <typeparam name="TConsumer">The type of the consumer.</typeparam>
    /// <param name="reader">The pipe to read from.</param>
    /// <param name="consumer">The content reader.</param>
    /// <param name="token">The token that can be used to cancel operation.</param>
    /// <returns>The task representing asynchronous execution of this method.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    public static async ValueTask CopyToAsync<TConsumer>(this PipeReader reader, TConsumer consumer, CancellationToken token = default)
        where TConsumer : ISupplier<ReadOnlyMemory<byte>, CancellationToken, ValueTask>
    {
        await foreach (var chunk in ReadAllAsync(reader, token).ConfigureAwait(false))
        {
            await consumer.Invoke(chunk, token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Reads the entire content using the specified consumer.
    /// </summary>
    /// <typeparam name="TConsumer">The type of the consumer.</typeparam>
    /// <param name="reader">The pipe to read from.</param>
    /// <param name="consumer">The content reader.</param>
    /// <param name="count">The number of bytes to copy.</param>
    /// <param name="token">The token that can be used to cancel operation.</param>
    /// <returns>The task representing asynchronous execution of this method.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    public static async ValueTask CopyToAsync<TConsumer>(this PipeReader reader, TConsumer consumer, long count, CancellationToken token = default)
        where TConsumer : ISupplier<ReadOnlyMemory<byte>, CancellationToken, ValueTask>
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        while (count > 0L)
        {
            var result = await reader.ReadAsync(token).ConfigureAwait(false);
            result.ThrowIfCancellationRequested(reader, token);

            var buffer = result.Buffer;
            var consumed = buffer.Start;

            try
            {
                if (buffer.Length >= count)
                {
                    buffer = buffer.Slice(consumed, count);
                }
                else if (buffer.IsEmpty)
                {
                    throw new EndOfStreamException();
                }

                for (var position = consumed;
                     buffer.TryGet(ref position, out var block);
                     count -= block.Length, consumed = position)
                {
                    if (!block.IsEmpty)
                        await consumer.Invoke(block, token).ConfigureAwait(false);
                }

                consumed = buffer.End;
            }
            finally
            {
                reader.AdvanceTo(consumed);
            }
        }
    }

    /// <summary>
    /// Reads the block of memory.
    /// </summary>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="output">The block of memory to fill from the pipe.</param>
    /// <param name="token">The token that can be used to cancel operation.</param>
    /// <returns>The task representing asynchronous state of the operation.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="EndOfStreamException">Reader doesn't have enough data.</exception>
    public static ValueTask ReadExactlyAsync(this PipeReader reader, Memory<byte> output, CancellationToken token = default)
        => output.IsEmpty ? ValueTask.CompletedTask : ReadAsync<MemoryBlockReader>(reader, new(output), token);

    /// <summary>
    /// Reads at least the specified number of bytes.
    /// </summary>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="destination">The buffer to write into.</param>
    /// <param name="minimumSize">The minimum number of bytes to read.</param>
    /// <param name="token">The token that can be used to cancel operation.</param>
    /// <returns>The actual number of bytes written to <paramref name="destination"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minimumSize"/> is negative or greater than the length of <paramref name="destination"/>.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="EndOfStreamException">Reader doesn't have enough data.</exception>
    public static ValueTask<int> ReadAtLeastAsync(this PipeReader reader, Memory<byte> destination, int minimumSize, CancellationToken token = default)
    {
        ValueTask<int> task;
        if ((uint)minimumSize > (uint)destination.Length)
        {
            task = ValueTask.FromException<int>(new ArgumentOutOfRangeException(nameof(minimumSize)));
        }
        else if (minimumSize is 0)
        {
            // the same as Stream.ReadAtLeastAsync, completes without waiting for the data
            task = ValueTask.FromResult(0);
        }
        else if (token.IsCancellationRequested)
        {
            task = ValueTask.FromCanceled<int>(token);
        }
        else if (!reader.TryRead(out var result))
        {
            task = ReadAtLeastSlowAsync(reader, destination, minimumSize, token);
        }
        else if (result.IsCanceled)
        {
            reader.AdvanceTo(result.Buffer.Start);
            task = ValueTask.FromCanceled<int>(new(canceled: true));
        }
        else if (result.Buffer.Length >= minimumSize || result.IsCompleted)
        {
            // fast path, the data is available synchronously
            try
            {
                task = ValueTask.FromResult(ReadAtLeast(reader, result.Buffer, destination.Span, minimumSize));
            }
            catch (Exception e)
            {
                task = ValueTask.FromException<int>(e);
            }
        }
        else
        {
            // ReadAtLeastAsync waits for the minimum by itself. Don't mark the buffer as examined:
            // Pipe.ReadAtLeastAsync doesn't complete after AdvanceTo(start, end) even if enough data arrives
            reader.AdvanceTo(result.Buffer.Start);
            task = ReadAtLeastSlowAsync(reader, destination, minimumSize, token);
        }

        return task;

        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        static async ValueTask<int> ReadAtLeastSlowAsync(PipeReader reader, Memory<byte> destination, int minimumSize, CancellationToken token)
        {
            var result = await reader.ReadAtLeastAsync(minimumSize, token).ConfigureAwait(false);
            result.ThrowIfCancellationRequested(reader, token);

            return ReadAtLeast(reader, result.Buffer, destination.Span, minimumSize);
        }

        static int ReadAtLeast(PipeReader reader, in ReadOnlySequence<byte> source, Span<byte> destination, int minimumSize)
        {
            var consumed = source.Start;
            try
            {
                var readCount = source.CopyTo(destination, out consumed);
                return minimumSize <= readCount ? readCount : throw new EndOfStreamException();
            }
            finally
            {
                reader.AdvanceTo(consumed);
            }
        }
    }

    /// <summary>
    /// Reads length-prefixed block of bytes.
    /// </summary>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="lengthFormat">The format of the block length encoded in the underlying pipe.</param>
    /// <param name="allocator">The memory allocator used to place the decoded block of bytes.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The decoded block of bytes.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="EndOfStreamException">Reader doesn't have enough data.</exception>
    /// <exception cref="InvalidDataException">The encoded length is negative.</exception>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public static async ValueTask<MemoryOwner<byte>> ReadAsync(this PipeReader reader, LengthFormat lengthFormat,
        MemoryAllocator<byte>? allocator = null, CancellationToken token = default)
    {
        var length = await reader.ReadLengthAsync(lengthFormat, token).ConfigureAwait(false);
        MemoryOwner<byte> result;
        switch (length)
        {
            case < 0:
                throw new InvalidDataException(ExceptionMessages.NegativeLength);
            case > IAsyncBinaryReader.MaxPreallocationSize:
                // the length is untrusted, the pipe buffers the data before the allocation
                var readResult = await reader.ReadAtLeastAsync(length, token).ConfigureAwait(false);
                readResult.ThrowIfCancellationRequested(reader, token);
                result = CopyBufferedBlock(reader, readResult.Buffer, length, allocator.DefaultIfNull);
                break;
            case > 0:
                result = allocator.DefaultIfNull.AllocateExactly(length);
                try
                {
                    await reader.ReadExactlyAsync(result.Memory, token).ConfigureAwait(false);
                }
                catch
                {
                    // avoid memory leak in case of exception
                    result.Dispose();
                    throw;
                }

                break;
            default:
                result = default;
                break;
        }

        return result;

        static MemoryOwner<byte> CopyBufferedBlock(PipeReader reader, ReadOnlySequence<byte> source, int length, MemoryAllocator<byte> allocator)
        {
            var consumed = source.Start;
            try
            {
                if (source.Length < length)
                {
                    consumed = source.End;
                    throw new EndOfStreamException();
                }

                var bytes = source.Slice(0, length);
                var result = allocator.AllocateExactly(length);
                bytes.CopyTo(result.Span);
                consumed = bytes.End;
                return result;
            }
            finally
            {
                reader.AdvanceTo(consumed);
            }
        }
    }

    /// <summary>
    /// Attempts to read block of data synchronously.
    /// </summary>
    /// <remarks>
    /// This method doesn't advance the reader position.
    /// </remarks>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="length">The length of the block to consume, in bytes.</param>
    /// <param name="result">
    /// The requested block of data which length is equal to <paramref name="length"/> in case of success;
    /// otherwise, empty block.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if the block of requested length is obtained successfully;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public static bool TryReadExactly(this PipeReader reader, long length, out ReadResult result)
    {
        if (reader.TryRead(out result))
        {
            if (length <= result.Buffer.Length)
            {
                result = new(result.Buffer.Slice(0L, length), result.IsCanceled, result.IsCompleted);
                return true;
            }

            reader.AdvanceTo(result.Buffer.Start, result.Buffer.End);
        }

        return false;
    }

    /// <summary>
    /// Drops the specified number of bytes from the pipe.
    /// </summary>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="length">The number of bytes to skip.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous execution of this method.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is less than zero.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="EndOfStreamException">Reader doesn't have enough data to skip.</exception>
    public static ValueTask SkipAsync(this PipeReader reader, long length, CancellationToken token = default)
    {
        return length switch
        {
            0L => ValueTask.CompletedTask,
            < 0L => ValueTask.FromException(new ArgumentOutOfRangeException(nameof(length))),
            _ => ReadAsync(reader, new SkippingReader(length), token),
        };
    }

    /// <summary>
    /// Reads the block of memory.
    /// </summary>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="output">The block of memory to fill from the pipe.</param>
    /// <param name="token">The token that can be used to cancel operation.</param>
    /// <returns>The actual number of copied bytes.</returns>
    public static ValueTask<int> ReadAsync(this PipeReader reader, Memory<byte> output, CancellationToken token = default)
        => output.IsEmpty ? ValueTask.FromResult(0) : ReadAsync<int, MemoryReader>(reader, new(output), token);

    /// <summary>
    /// Reads all chunks of data from the pipe.
    /// </summary>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>A sequence of data chunks.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    public static async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAllAsync(this PipeReader reader, [EnumeratorCancellation] CancellationToken token = default)
    {
        ReadResult result;
        do
        {
            result = await reader.ReadAsync(token).ConfigureAwait(false);
            result.ThrowIfCancellationRequested(reader, token);
            var buffer = result.Buffer;
            var consumed = buffer.Start;

            try
            {
                for (var position = consumed;
                     buffer.TryGet(ref position, out var block);
                     consumed = position)
                {
                    if (!block.IsEmpty)
                        yield return block;
                }

                consumed = buffer.End;
            }
            finally
            {
                reader.AdvanceTo(consumed);
            }
        }
        while (!result.IsCompleted);
    }
    
    /// <summary>
    /// Reads exactly the specified amount of bytes as a sequence of chunks.
    /// </summary>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="length">The numbers of bytes to read.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>A collection of chunks.</returns>
    /// <exception cref="EndOfStreamException">Reader doesn't have enough data to skip.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is</exception>
    public static IAsyncEnumerable<ReadOnlyMemory<byte>> ReadExactlyAsync(this PipeReader reader, long length, CancellationToken token = default)
    {
        return length switch
        {
            < 0L => IAsyncEnumerable<ReadOnlyMemory<byte>>.Throw(new ArgumentOutOfRangeException(nameof(length))),
            0L => Empty<ReadOnlyMemory<byte>>(),
            _ => DoReadExactlyAsync(reader, length, token),
        };
        
        static async IAsyncEnumerable<ReadOnlyMemory<byte>> DoReadExactlyAsync(PipeReader reader, long length, [EnumeratorCancellation] CancellationToken token)
        {
            while (length > 0L)
            {
                var result = await reader.ReadAsync(token).ConfigureAwait(false);
                result.ThrowIfCancellationRequested(reader, token);

                // the bytes beyond the requested length must stay in the pipe
                var buffer = result.Buffer;
                if (buffer.Length > length)
                    buffer = buffer.Slice(0L, length);

                var consumed = buffer.Start;
                try
                {
                    if (buffer.IsEmpty)
                        throw new EndOfStreamException();

                    for (var position = consumed;
                         buffer.TryGet(ref position, out var block);
                         consumed = position, length -= block.Length)
                    {
                        if (!block.IsEmpty)
                            yield return block;
                    }

                    // TryGet sets the position to default after the last segment
                    consumed = buffer.End;
                }
                finally
                {
                    reader.AdvanceTo(consumed);
                }
            }
        }
    }

    /// <summary>
    /// Decodes null-terminated UTF-8 encoded string.
    /// </summary>
    /// <remarks>
    /// This method returns when writer side completed or null char reached.
    /// </remarks>
    /// <param name="reader">The pipe reader.</param>
    /// <param name="output">The output buffer for decoded characters.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous execution of this method.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="reader"/> is <see langword="null"/>;
    /// or <paramref name="output"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    public static async ValueTask ReadUtf8Async(this PipeReader reader, IBufferWriter<char> output, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(output);

        var decoder = Encoding.UTF8.GetDecoder();
        ReadResult result;

        do
        {
            result = await reader.ReadAsync(token).ConfigureAwait(false);
        }
        while (!Decode(decoder, reader, in result, output, token));

        static bool Decode(Decoder decoder, PipeReader reader, in ReadResult result, IBufferWriter<char> output, CancellationToken token)
        {
            // the data must not be decoded if the read is canceled, because it stays in the pipe
            result.ThrowIfCancellationRequested(reader, token);

            bool completed;
            var buffer = result.Buffer;

            if (buffer.PositionOf(DecodingContext.Utf8NullChar).TryGetValue(out var consumed))
            {
                buffer = buffer.Slice(0, consumed);
                completed = true;
                consumed = result.Buffer.GetPosition(1L, consumed);
            }
            else
            {
                completed = result.IsCompleted;
                consumed = buffer.End;
            }

            decoder.Convert(in buffer, output, completed, out _, out _);
            reader.AdvanceTo(consumed);

            return completed;
        }
    }
}

[StructLayout(LayoutKind.Auto)]
file readonly struct PipeBlockReader(PipeReader reader) : IAsyncBinaryReader.IMemoryBlockReader
{
    ValueTask IAsyncBinaryReader.IMemoryBlockReader.ReadExactlyAsync(Memory<byte> buffer, CancellationToken token)
        => reader.ReadExactlyAsync(buffer, token);
}