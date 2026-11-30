using System.Buffers;
using System.Collections;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Pipelines;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace DotNext.Buffers;

using Binary;
using Collections.Generic;
using IO;
using Numerics;
using Runtime;
using Runtime.CompilerServices;
using static IO.Pipelines.PipeExtensions;
using DecodingContext = DotNext.Text.DecodingContext;

/// <summary>
/// Represents binary reader for the sequence of bytes.
/// </summary>
/// <remarks>
/// Initializes a new sequence reader.
/// </remarks>
/// <param name="sequence">A sequence of elements.</param>
[StructLayout(LayoutKind.Auto)]
public struct SequenceReader(ReadOnlySequence<byte> sequence) : IAsyncBinaryReader, IResettable
{
    private SequencePosition position = sequence.Start;

    /// <summary>
    /// Initializes a new sequence reader for the specified block of memory.
    /// </summary>
    /// <param name="memory">The memory block to read.</param>
    public SequenceReader(ReadOnlyMemory<byte> memory)
        : this(new ReadOnlySequence<byte>(memory))
    {
    }

    /// <summary>
    /// Resets the reader so it can be used again.
    /// </summary>
    public void Reset() => position = sequence.Start;

    /// <summary>
    /// Gets unread part of the sequence.
    /// </summary>
    public readonly ReadOnlySequence<byte> RemainingSequence => sequence.Slice(position);

    // the length is untrusted, the buffer must not be allocated if the sequence doesn't contain the data
    private readonly void EnsureAvailable(int length)
    {
        if (RemainingSequence.Length < length)
            throw new EndOfStreamException();
    }

    /// <summary>
    /// Gets position in the underlying sequence.
    /// </summary>
    public readonly SequencePosition Position => position;

    /// <summary>
    /// Consumes and parser this sequence.
    /// </summary>
    /// <param name="parser">The parser that consumes the sequence.</param>
    /// <typeparam name="TParser">The type of the parser.</typeparam>
    /// <exception cref="EndOfStreamException"><paramref name="parser"/> requires more data.</exception>
    public void Read<TParser>(ref TParser parser)
        where TParser : struct, IBufferReader, allows ref struct
    {
        position = parser.Append(RemainingSequence);
        parser.EndOfStream();
    }

    private TResult Read<TResult, TParser>(ref TParser parser)
        where TParser : struct, IBufferReader, ISupplier<TResult>, allows ref struct
    {
        Read(ref parser);
        return parser.Invoke();
    }

    /// <summary>
    /// Parses the value encoded as a sequence of bytes.
    /// </summary>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <returns>The parsed value.</returns>
    public T Read<T>()
        where T : IBinaryFormattable<T>
    {
        if (BinaryFormattable256Reader<T>.IsApplicable)
            return Read<T, BinaryFormattable256Reader<T>>();

        using var buffer = Read(T.Size, out var block);
        return T.Parse(block);
    }

    // returns the block without copying if the remaining data is contiguous; otherwise, copies the block to the rented buffer
    private SpanOwner<byte> Read(int length, out ReadOnlySpan<byte> block)
    {
        var remaining = RemainingSequence;
        var firstSpan = remaining.FirstSpan;
        SpanOwner<byte> buffer;
        if (firstSpan.Length >= length)
        {
            buffer = default;
            block = firstSpan.Slice(0, length);
        }
        else if (remaining.Length < length)
        {
            // the length is untrusted, the buffer must not be allocated if the sequence doesn't contain the data
            throw new EndOfStreamException();
        }
        else
        {
            buffer = new(length);
            remaining.Slice(0, length).CopyTo(buffer.Span);
            block = buffer.Span;
        }

        position = remaining.GetPosition(length);
        return buffer;
    }

    private TResult Read<TResult, TParser>()
        where TParser : struct, IBufferReader, ISupplier<TResult>, allows ref struct
    {
        var parser = new TParser();
        return Read<TResult, TParser>(ref parser);
    }

    /// <summary>
    /// Reads integer encoded in little-endian format.
    /// </summary>
    /// <typeparam name="T">The integer type.</typeparam>
    /// <returns>The integer value.</returns>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    public T ReadLittleEndian<T>()
        where T : IBinaryInteger<T>
    {
        if (WellKnownIntegerReader<T>.IsApplicable)
        {
            var parser = WellKnownIntegerReader<T>.LittleEndian;
            return Read<T, WellKnownIntegerReader<T>>(ref parser);
        }
        else
        {
            using var buffer = Read(Number.get_MaxByteCount<T>(), out var block);
            return T.ReadLittleEndian(block, Number.get_IsSigned<T>() is false);
        }
    }

    /// <summary>
    /// Reads integer encoded in big-endian format.
    /// </summary>
    /// <typeparam name="T">The integer type.</typeparam>
    /// <returns>The integer value.</returns>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    public T ReadBigEndian<T>()
        where T : IBinaryInteger<T>
    {
        if (WellKnownIntegerReader<T>.IsApplicable)
        {
            var parser = WellKnownIntegerReader<T>.BigEndian;
            return Read<T, WellKnownIntegerReader<T>>(ref parser);
        }
        else
        {
            using var buffer = Read(Number.get_MaxByteCount<T>(), out var block);
            return T.ReadBigEndian(block, Number.get_IsSigned<T>() is false);
        }
    }

    /// <summary>
    /// Copies the bytes from the sequence into contiguous block of memory.
    /// </summary>
    /// <param name="output">The block of memory to fill.</param>
    /// <exception cref="EndOfStreamException">Unexpected end of sequence.</exception>
    public void Read(Span<byte> output)
    {
        var parser = new SpanReader(output);
        Read(ref parser);
    }

    /// <summary>
    /// Reads single byte.
    /// </summary>
    /// <returns>A byte.</returns>
    /// <exception cref="EndOfStreamException">Unexpected end of sequence.</exception>
    public byte ReadByte() => Read<byte, ByteReader>();

    /// <summary>
    /// Reads the specified number of bytes.
    /// </summary>
    /// <param name="count">The number of bytes to read.</param>
    /// <returns>The buffer of length <paramref name="count"/>.</returns>
    /// <exception cref="EndOfStreamException"><paramref name="count"/> is larger than the available buffer to read.</exception>
    public ReadOnlySequence<byte> Read(long count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        ReadOnlySequence<byte> result;
        try
        {
            result = sequence.Slice(position, count);
        }
        catch (ArgumentOutOfRangeException e)
        {
            throw new EndOfStreamException(e.Message, e);
        }

        position = result.End;
        return result;
    }

    /// <summary>
    /// Gets unread part of the buffer and advances the current reader
    /// to the end of the buffer.
    /// </summary>
    /// <returns>Unread part of the buffer.</returns>
    public ReadOnlySequence<byte> ReadToEnd()
    {
        var result = RemainingSequence;
        position = result.End;
        return result;
    }

    /// <summary>
    /// Indicates that the current reader has no more data to read.
    /// </summary>
    public readonly bool IsEmpty => position.Equals(sequence.End);

    /// <summary>
    /// Tries to read the next chunk.
    /// </summary>
    /// <param name="chunk">The chunk of bytes.</param>
    /// <returns><see langword="true"/> if the next chunk is obtained successfully; <see langword="false"/> if the end of the stream reached.</returns>
    public bool TryRead(out ReadOnlyMemory<byte> chunk)
    {
        var remaining = RemainingSequence;
        if (remaining.TryGet(ref position, out chunk, advance: false))
        {
            position = remaining.GetPosition(chunk.Length, position);
        }

        return chunk.Length > 0;
    }

    /// <summary>
    /// Tries to read the next chunk.
    /// </summary>
    /// <param name="maxLength">The maximum length of the requested chunk.</param>
    /// <param name="chunk">The chunk of bytes. Its length is less than or equal to <paramref name="maxLength"/>.</param>
    /// <returns><see langword="true"/> if next chunk is obtained successfully; <see langword="false"/> if the end of the stream reached.</returns>
    public bool TryRead(int maxLength, out ReadOnlyMemory<byte> chunk)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLength);

        if (RemainingSequence is { IsEmpty: false } remaining)
        {
            chunk = remaining.First % maxLength;
            position = remaining.GetPosition(chunk.Length);
        }
        else
        {
            chunk = default;
        }

        return chunk.Length > 0;
    }

    /// <summary>
    /// Skips the specified number of bytes.
    /// </summary>
    /// <param name="length">The number of bytes to skip.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is less than zero.</exception>
    /// <exception cref="EndOfStreamException">Unexpected end of sequence.</exception>
    public void Skip(long length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        try
        {
            position = sequence.GetPosition(length, position);
        }
        catch (ArgumentOutOfRangeException e)
        {
            throw new EndOfStreamException(e.Message, e);
        }
    }

    /// <summary>
    /// Reads length-prefixed block of bytes.
    /// </summary>
    /// <param name="lengthFormat">The format of the block length encoded in the underlying stream.</param>
    /// <param name="allocator">The memory allocator used to place the decoded block of bytes.</param>
    /// <returns>The decoded block of bytes.</returns>
    /// <exception cref="EndOfStreamException">Unexpected end of sequence.</exception>
    /// <exception cref="InvalidDataException">The encoded length is negative.</exception>
    public MemoryOwner<byte> ReadBlock(LengthFormat lengthFormat, MemoryAllocator<byte>? allocator)
    {
        var length = ReadLength(lengthFormat);
        MemoryOwner<byte> result;
        if (length > 0)
        {
            EnsureAvailable(length);
            result = allocator.DefaultIfNull.AllocateExactly(length);
            Read(result.Span);
        }
        else
        {
            result = default;
        }

        return result;
    }

    /// <summary>
    /// Reads length-prefixed block of bytes.
    /// </summary>
    /// <param name="lengthFormat">The format of the block length encoded in the underlying stream.</param>
    /// <returns>The decoded block of bytes.</returns>
    /// <exception cref="EndOfStreamException">Unexpected end of sequence.</exception>
    /// <exception cref="InvalidDataException">The encoded length is negative.</exception>
    public ReadOnlySequence<byte> ReadBlock(LengthFormat lengthFormat)
        => Read(ReadLength(lengthFormat));

    private int ReadLength(LengthFormat lengthFormat)
    {
        var length = lengthFormat switch
        {
            LengthFormat.LittleEndian => ReadLittleEndian<int>(),
            LengthFormat.BigEndian => ReadBigEndian<int>(),
            LengthFormat.Compressed => Read<int, SevenBitEncodedIntReader>(),
            _ => throw new ArgumentOutOfRangeException(nameof(lengthFormat)),
        };

        return length >= 0 ? length : throw new InvalidDataException(ExceptionMessages.NegativeLength);
    }

    /// <summary>
    /// Decodes a block of characters.
    /// </summary>
    /// <param name="context">The decoding context containing string characters encoding.</param>
    /// <param name="lengthFormat">The format of the string length encoded in the stream.</param>
    /// <param name="allocator">The allocator of the buffer of characters.</param>
    /// <returns>The buffer of characters.</returns>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    /// <exception cref="InvalidDataException">The encoded length is negative.</exception>
    public MemoryOwner<char> Decode(in DecodingContext context, LengthFormat lengthFormat, MemoryAllocator<char>? allocator = null)
    {
        MemoryOwner<char> result;

        var length = ReadLength(lengthFormat);
        if (length > 0)
        {
            EnsureAvailable(length);
            result = allocator.DefaultIfNull.AllocateExactly(context.Encoding.GetMaxCharCount(length));
            var parser = new CharBufferDecodingReader(in context, length, result.Memory);
            try
            {
                result.TryResize(Read<int, CharBufferDecodingReader>(ref parser));
            }
            catch
            {
                // the decoder can throw DecoderFallbackException
                result.Dispose();
                throw;
            }
        }
        else
        {
            result = default;
        }

        return result;
    }

    /// <summary>
    /// Decodes the sequence of characters.
    /// </summary>
    /// <param name="context">The decoding context containing string characters encoding.</param>
    /// <param name="lengthFormat">The format of the string length encoded in the stream.</param>
    /// <param name="buffer">The buffer of characters.</param>
    /// <returns>The enumerator of characters.</returns>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    /// <exception cref="InvalidDataException">The encoded length is negative.</exception>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is too small to decode at least one character.</exception>
    [UnscopedRef]
    public SpanDecodingEnumerable Decode(in DecodingContext context, LengthFormat lengthFormat, Span<char> buffer)
    {
        var chunkSize = context.GetMaxChunkSize(buffer.Length);
        if (chunkSize is 0)
            throw ArgumentException.BufferTooSmall(nameof(buffer));

        var length = ReadLength(lengthFormat);
        var bytes = RemainingSequence;
        try
        {
            bytes = bytes.Slice(0, length);
        }
        catch (ArgumentOutOfRangeException e)
        {
            throw new EndOfStreamException(e.Message, e);
        }

        return new(in bytes, ref position, context, buffer, chunkSize);
    }

    /// <summary>
    /// Decodes the sequence of characters.
    /// </summary>
    /// <param name="context">The decoding context containing string characters encoding.</param>
    /// <param name="lengthFormat">The format of the string length encoded in the stream.</param>
    /// <param name="buffer">The buffer of characters.</param>
    /// <returns>The enumerator of characters.</returns>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    /// <exception cref="InvalidDataException">The encoded length is negative.</exception>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is too small to decode at least one character.</exception>
    public DecodingEnumerable Decode(in DecodingContext context, LengthFormat lengthFormat, Memory<char> buffer)
    {
        var chunkSize = context.GetMaxChunkSize(buffer.Length);
        if (chunkSize is 0)
            throw ArgumentException.BufferTooSmall(nameof(buffer));

        var length = ReadLength(lengthFormat);
        return new(Read(length), in context, in buffer, chunkSize);
    }

    /// <summary>
    /// Parses a block of characters.
    /// </summary>
    /// <typeparam name="TArg">The type of the argument to be passed to <paramref name="parser"/>.</typeparam>
    /// <typeparam name="TResult">The type of the parsing result.</typeparam>
    /// <param name="arg">The argument to be passed to <paramref name="parser"/>.</param>
    /// <param name="parser">The parser.</param>
    /// <param name="context">The decoding context containing string characters encoding.</param>
    /// <param name="lengthFormat">The format of the string length encoded in the stream.</param>
    /// <param name="allocator">The allocator of the buffer of characters.</param>
    /// <returns>The parsed block of characters.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parser"/> is <see langword="null"/>.</exception>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    /// <exception cref="InvalidDataException">The encoded length is negative.</exception>
    public TResult Parse<TArg, TResult>(TArg arg, Func<ReadOnlySpan<char>, TArg, TResult> parser, in DecodingContext context, LengthFormat lengthFormat, MemoryAllocator<char>? allocator = null)
    {
        ArgumentNullException.ThrowIfNull(parser);

        using var buffer = Decode(context, lengthFormat, allocator);
        return parser(buffer.Span, arg);
    }

    private unsafe TResult Parse<TArg, TResult>(TArg arg, delegate*<ReadOnlySpan<byte>, TArg, TResult> parser, LengthFormat lengthFormat)
    {
        var length = ReadLength(lengthFormat);
        if (length is 0)
        {
            return parser([], arg);
        }

        if (Parsing256Reader<IFormatProvider?, TResult>.IsApplicable(length))
        {
            var reader = new Parsing256Reader<TArg, TResult>(arg, parser, length);
            return Read<TResult, Parsing256Reader<TArg, TResult>>(ref reader);
        }

        using var buffer = Read(length, out var block);
        return parser(block, arg);
    }

    /// <summary>
    /// Parses the sequence of characters encoded as UTF-8.
    /// </summary>
    /// <typeparam name="T">The type that supports parsing from UTF-8.</typeparam>
    /// <param name="lengthFormat">The format of the string length (in bytes) encoded in the stream.</param>
    /// <param name="provider">Culture-specific formatting information.</param>
    /// <returns>The result of parsing.</returns>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    /// <exception cref="InvalidDataException">The encoded length is negative.</exception>
    public T Parse<T>(LengthFormat lengthFormat, IFormatProvider? provider = null)
        where T : IUtf8SpanParsable<T>
    {
        unsafe
        {
            return Parse(provider, &T.Parse, lengthFormat);
        }
    }

    /// <summary>
    /// Parses the numeric value from UTF-8 encoded characters.
    /// </summary>
    /// <typeparam name="T">The numeric type.</typeparam>
    /// <param name="lengthFormat">The format of the string length (in bytes) encoded in the stream.</param>
    /// <param name="style">A combination of number styles.</param>
    /// <param name="provider">Culture-specific formatting information.</param>
    /// <returns>The result of parsing.</returns>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    /// <exception cref="InvalidDataException">The encoded length is negative.</exception>
    public T Parse<T>(LengthFormat lengthFormat, NumberStyles style, IFormatProvider? provider = null)
        where T : INumberBase<T>
    {
        unsafe
        {
            return Parse((style, provider), &ParseCore, lengthFormat);
        }

        static T ParseCore(ReadOnlySpan<byte> source, (NumberStyles, IFormatProvider?) args)
            => T.Parse(source, args.Item1, args.Item2);
    }

    /// <summary>
    /// Parses the numeric value.
    /// </summary>
    /// <typeparam name="T">The numeric type.</typeparam>
    /// <param name="context">The decoding context containing string characters encoding.</param>
    /// <param name="lengthFormat">The format of the string length (in bytes) encoded in the stream.</param>
    /// <param name="style">A combination of number styles.</param>
    /// <param name="provider">Culture-specific formatting information.</param>
    /// <param name="allocator">The allocator of internal buffer.</param>
    /// <returns>The result of parsing.</returns>
    /// <exception cref="EndOfStreamException">The underlying source doesn't contain necessary amount of bytes to decode the value.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    /// <exception cref="InvalidDataException">The encoded length is negative.</exception>
    public T Parse<T>(in DecodingContext context, LengthFormat lengthFormat, NumberStyles style, IFormatProvider? provider = null, MemoryAllocator<char>? allocator = null)
        where T : INumberBase<T>
    {
        using var buffer = Decode(context, lengthFormat, allocator);
        return T.Parse(buffer.Span, style, provider);
    }

    /// <inheritdoc/>
    ValueTask<T> IAsyncBinaryReader.ReadAsync<T>(CancellationToken token)
    {
        ValueTask<T> result;

        if (token.IsCancellationRequested)
        {
            result = ValueTask.FromCanceled<T>(token);
        }
        else
        {
            try
            {
                result = new(Read<T>());
            }
            catch (Exception e)
            {
                result = ValueTask.FromException<T>(e);
            }
        }

        return result;
    }

    /// <inheritdoc/>
    ValueTask<T> IAsyncBinaryReader.ReadLittleEndianAsync<T>(CancellationToken token)
    {
        ValueTask<T> result;

        if (token.IsCancellationRequested)
        {
            result = ValueTask.FromCanceled<T>(token);
        }
        else
        {
            try
            {
                result = new(ReadLittleEndian<T>());
            }
            catch (Exception e)
            {
                result = ValueTask.FromException<T>(e);
            }
        }

        return result;
    }

    /// <inheritdoc/>
    ValueTask<T> IAsyncBinaryReader.ReadBigEndianAsync<T>(CancellationToken token)
    {
        ValueTask<T> result;

        if (token.IsCancellationRequested)
        {
            result = ValueTask.FromCanceled<T>(token);
        }
        else
        {
            try
            {
                result = new(ReadBigEndian<T>());
            }
            catch (Exception e)
            {
                result = ValueTask.FromException<T>(e);
            }
        }

        return result;
    }

    /// <inheritdoc/>
    ValueTask<TReader> IAsyncBinaryReader.ReadAsync<TReader>(TReader reader, CancellationToken token)
    {
        ValueTask<TReader> result;

        if (token.IsCancellationRequested)
        {
            result = ValueTask.FromCanceled<TReader>(token);
        }
        else
        {
            try
            {
                Read(ref reader);
                result = new(reader);
            }
            catch (Exception e)
            {
                result = ValueTask.FromException<TReader>(e);
            }
        }

        return result;
    }

    /// <inheritdoc/>
    ValueTask IAsyncBinaryReader.ReadAsync(Memory<byte> output, CancellationToken token)
    {
        ValueTask result;

        if (token.IsCancellationRequested)
        {
            result = ValueTask.FromCanceled(token);
        }
        else
        {
            result = ValueTask.CompletedTask;
            try
            {
                Read(output.Span);
            }
            catch (Exception e)
            {
                result = ValueTask.FromException(e);
            }
        }

        return result;
    }

    /// <inheritdoc/>
    ValueTask IAsyncBinaryReader.SkipAsync(long length, CancellationToken token)
    {
        ValueTask result;

        if (token.IsCancellationRequested)
        {
            result = ValueTask.FromCanceled(token);
        }
        else
        {
            result = ValueTask.CompletedTask;
            try
            {
                Skip(length);
            }
            catch (Exception e)
            {
                result = ValueTask.FromException(e);
            }
        }

        return result;
    }

    /// <inheritdoc/>
    ValueTask<MemoryOwner<byte>> IAsyncBinaryReader.ReadAsync(LengthFormat lengthFormat, MemoryAllocator<byte>? allocator, CancellationToken token)
    {
        ValueTask<MemoryOwner<byte>> result;

        if (token.IsCancellationRequested)
        {
            result = ValueTask.FromCanceled<MemoryOwner<byte>>(token);
        }
        else
        {
            try
            {
                result = new(ReadBlock(lengthFormat, allocator));
            }
            catch (Exception e)
            {
                result = ValueTask.FromException<MemoryOwner<byte>>(e);
            }
        }

        return result;
    }

    /// <inheritdoc/>
    ValueTask<TResult> IAsyncBinaryReader.ParseAsync<TArg, TResult>(TArg arg, Func<ReadOnlySpan<char>, TArg, TResult> parser, DecodingContext context, LengthFormat lengthFormat, MemoryAllocator<char>? allocator, CancellationToken token)
    {
        ValueTask<TResult> result;

        if (token.IsCancellationRequested)
        {
            result = ValueTask.FromCanceled<TResult>(token);
        }
        else
        {
            try
            {
                result = new(Parse(arg, parser, context, lengthFormat, allocator));
            }
            catch (Exception e)
            {
                result = ValueTask.FromException<TResult>(e);
            }
        }

        return result;
    }

    /// <inheritdoc/>
    ValueTask<T> IAsyncBinaryReader.ParseAsync<T>(LengthFormat lengthFormat, IFormatProvider? provider, CancellationToken token)
    {
        ValueTask<T> result;

        if (token.IsCancellationRequested)
        {
            result = ValueTask.FromCanceled<T>(token);
        }
        else
        {
            try
            {
                result = new(Parse<T>(lengthFormat, provider));
            }
            catch (Exception e)
            {
                result = ValueTask.FromException<T>(e);
            }
        }

        return result;
    }

    /// <inheritdoc/>
    ValueTask<T> IAsyncBinaryReader.ParseAsync<T>(LengthFormat lengthFormat, NumberStyles style, IFormatProvider? provider, CancellationToken token)
    {
        ValueTask<T> result;

        if (token.IsCancellationRequested)
        {
            result = ValueTask.FromCanceled<T>(token);
        }
        else
        {
            try
            {
                result = new(Parse<T>(lengthFormat, style, provider));
            }
            catch (Exception e)
            {
                result = ValueTask.FromException<T>(e);
            }
        }

        return result;
    }

    /// <inheritdoc/>
    ValueTask<T> IAsyncBinaryReader.ParseAsync<T>(DecodingContext context, LengthFormat lengthFormat, NumberStyles style, IFormatProvider? provider, MemoryAllocator<char>? allocator, CancellationToken token)
    {
        ValueTask<T> result;

        if (token.IsCancellationRequested)
        {
            result = ValueTask.FromCanceled<T>(token);
        }
        else
        {
            try
            {
                result = new(Parse<T>(in context, lengthFormat, style, provider));
            }
            catch (Exception e)
            {
                result = ValueTask.FromException<T>(e);
            }
        }

        return result;
    }

    /// <inheritdoc />
    ValueTask<MemoryOwner<char>> IAsyncBinaryReader.DecodeAsync(DecodingContext context, LengthFormat lengthFormat, MemoryAllocator<char>? allocator, CancellationToken token)
    {
        ValueTask<MemoryOwner<char>> result;
        if (token.IsCancellationRequested)
        {
            result = ValueTask.FromCanceled<MemoryOwner<char>>(token);
        }
        else
        {
            try
            {
                result = new(Decode(in context, lengthFormat, allocator));
            }
            catch (Exception e)
            {
                result = ValueTask.FromException<MemoryOwner<char>>(e);
            }
        }

        return result;
    }

    /// <inheritdoc/>
    IAsyncEnumerable<ReadOnlyMemory<char>> IAsyncBinaryReader.DecodeAsync(DecodingContext context, LengthFormat lengthFormat, Memory<char> buffer,
        CancellationToken token)
        => Decode(context, lengthFormat, buffer);

    /// <inheritdoc/>
    ValueTask IAsyncBinaryReader.CopyToAsync(Stream destination, long? count, CancellationToken token)
    {
        ValueTask result;
        try
        {
            var remaining = count.HasValue
                ? Read(count.GetValueOrDefault())
                : ReadToEnd();

            result = destination.WriteAsync(remaining, token);
        }
        catch (Exception e)
        {
            result = ValueTask.FromException(e);
        }

        return result;
    }

    /// <inheritdoc/>
    ValueTask IAsyncBinaryReader.CopyToAsync(PipeWriter destination, long? count, CancellationToken token)
    {
        ValueTask result;
        try
        {
            var remaining = count.HasValue
                ? Read(count.GetValueOrDefault())
                : ReadToEnd();

            result = destination.WriteAsync(remaining, token);
        }
        catch (Exception e)
        {
            result = ValueTask.FromException(e);
        }

        return result;
    }

    /// <inheritdoc/>
    ValueTask IAsyncBinaryReader.CopyToAsync(IBufferWriter<byte> writer, long? count, CancellationToken token)
    {
        ValueTask result;
        if (token.IsCancellationRequested)
        {
            result = ValueTask.FromCanceled(token);
        }
        else
        {
            result = ValueTask.CompletedTask;
            try
            {
                writer.Write(count.HasValue ? Read(count.GetValueOrDefault()) : ReadToEnd());
            }
            catch (Exception e)
            {
                result = ValueTask.FromException(e);
            }
        }

        return result;
    }

    /// <inheritdoc/>
    async ValueTask IAsyncBinaryReader.CopyToAsync<TConsumer>(TConsumer consumer, long? count, CancellationToken token)
    {
        foreach (var segment in count.HasValue ? Read(count.GetValueOrDefault()) : ReadToEnd())
            await consumer.Invoke(segment, token).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    readonly bool IAsyncBinaryReader.TryGetSequence(out ReadOnlySequence<byte> bytes)
    {
        bytes = RemainingSequence;
        return true;
    }

    /// <inheritdoc />
    readonly bool IAsyncBinaryReader.TryGetRemainingBytesCount(out long count)
    {
        count = RemainingSequence.Length;
        return true;
    }

    /// <inheritdoc/>
    public readonly override string ToString() => RemainingSequence.ToString();

    /// <summary>
    /// Represents decoding enumerable.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    public readonly struct DecodingEnumerable : IEnumerable<ReadOnlyMemory<char>>, IAsyncEnumerable<ReadOnlyMemory<char>>
    {
        private readonly ReadOnlySequence<byte> bytes;
        private readonly DecodingContext context;
        private readonly Memory<char> buffer;
        private readonly int chunkSize;

        internal DecodingEnumerable(ReadOnlySequence<byte> bytes, in DecodingContext context, in Memory<char> buffer, int chunkSize)
        {
            Debug.Assert(chunkSize > 0);

            this.bytes = bytes;
            this.context = context;
            this.buffer = buffer;
            this.chunkSize = chunkSize;
        }

        /// <summary>
        /// Gets enumerator over decoded chunks of characters.
        /// </summary>
        /// <returns>The enumerator over decoded chunks of characters.</returns>
        public Enumerator GetEnumerator() => new(in bytes, in context, buffer, chunkSize);

        /// <inheritdoc />
        IEnumerator<ReadOnlyMemory<char>> IEnumerable<ReadOnlyMemory<char>>.GetEnumerator()
            => IEnumerator<ReadOnlyMemory<char>>.Create(GetEnumerator());

        /// <inheritdoc />
        IEnumerator IEnumerable.GetEnumerator() => IEnumerator<ReadOnlyMemory<char>>.Create(GetEnumerator());

        /// <inheritdoc />
        IAsyncEnumerator<ReadOnlyMemory<char>> IAsyncEnumerable<ReadOnlyMemory<char>>.GetAsyncEnumerator(CancellationToken token)
            => IAsyncEnumerator<ReadOnlyMemory<char>>.Create(GetEnumerator(), token);

        /// <summary>
        /// Represents enumerator over decoded characters.
        /// </summary>
        [StructLayout(LayoutKind.Auto)]
        public struct Enumerator : IEnumerator<Enumerator, ReadOnlyMemory<char>>
        {
            private readonly ReadOnlySequence<byte> bytes;
            private readonly Decoder decoder;
            private readonly Memory<char> buffer;
            private readonly int chunkSize;
            private SequencePosition position;
            private int charsWritten;

            internal Enumerator(in ReadOnlySequence<byte> bytes, in DecodingContext context, in Memory<char> buffer, int chunkSize)
            {
                this.bytes = bytes;
                decoder = context.GetDecoder();
                this.buffer = buffer;
                this.chunkSize = chunkSize;
                position = bytes.Start;
            }

            /// <summary>
            /// Gets the current chunk of decoded characters.
            /// </summary>
            public readonly ReadOnlyMemory<char> Current => buffer.Slice(0, charsWritten);

            /// <summary>
            /// Decodes the next chunk of bytes.
            /// </summary>
            /// <returns><see langword="true"/> if decoding is successful; <see langword="false"/> if nothing to decode.</returns>
            public bool MoveNext() => GetChars(in bytes, ref position, decoder, buffer.Span, chunkSize, out charsWritten);
        }
    }

    /// <summary>
    /// Represents decoding enumerable.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    public readonly ref struct SpanDecodingEnumerable
    {
        private readonly ReadOnlySequence<byte> bytes;
        private readonly DecodingContext context;
        private readonly Span<char> buffer;
        private readonly ref SequencePosition position;
        private readonly int chunkSize;

        internal SpanDecodingEnumerable(scoped in ReadOnlySequence<byte> bytes, ref SequencePosition position, scoped in DecodingContext context, Span<char> buffer, int chunkSize)
        {
            Debug.Assert(chunkSize > 0);

            this.bytes = bytes;
            this.position = ref position;
            this.context = context;
            this.buffer = buffer;
            this.chunkSize = chunkSize;
        }

        /// <summary>
        /// Gets enumerator over decoded chunks of characters.
        /// </summary>
        /// <returns>The enumerator over decoded chunks of characters.</returns>
        public Enumerator GetEnumerator() => new(in bytes, ref position, context.GetDecoder(), buffer, chunkSize);

        /// <summary>
        /// Represents enumerator over decoded characters.
        /// </summary>
        [StructLayout(LayoutKind.Auto)]
        public ref struct Enumerator
        {
            private readonly ReadOnlySequence<byte> bytes;
            private readonly Decoder decoder;
            private readonly Span<char> buffer;
            private readonly ref SequencePosition position;
            private readonly int chunkSize;
            private int charsWritten;

            internal Enumerator(scoped in ReadOnlySequence<byte> bytes, ref SequencePosition position, Decoder decoder, Span<char> buffer, int chunkSize)
            {
                this.bytes = bytes;
                this.position = ref position;
                this.decoder = decoder;
                this.buffer = buffer;
                this.chunkSize = chunkSize;
            }

            /// <summary>
            /// Gets the current chunk of decoded characters.
            /// </summary>
            public readonly ReadOnlySpan<char> Current => buffer.Slice(0, charsWritten);

            /// <summary>
            /// Decodes the next chunk of bytes.
            /// </summary>
            /// <returns><see langword="true"/> if decoding is successful; <see langword="false"/> if nothing to decode.</returns>
            public bool MoveNext() => GetChars(in bytes, ref position, decoder, buffer, chunkSize, out charsWritten);
        }
    }

    // returns false if there are no more bytes to decode
    private static bool GetChars(in ReadOnlySequence<byte> bytes, ref SequencePosition position, Decoder decoder, Span<char> buffer, int chunkSize, out int charsWritten)
    {
        // a chunk can produce no chars, e.g. if it contains only the leading bytes of the multibyte char
        for (charsWritten = 0; charsWritten is 0; )
        {
            if (!bytes.TryGet(ref position, out var source, advance: false) || source.IsEmpty)
                return false;

            var length = int.Min(source.Length, chunkSize);
            position = bytes.GetPosition(length, position);
            charsWritten = decoder.GetChars(source.Span.Slice(0, length), buffer, position.Equals(bytes.End));
        }

        return true;
    }
}

[StructLayout(LayoutKind.Auto)]
file ref struct SpanReader(Span<byte> buffer) : IBufferReader
{
    private SpanWriter<byte> writer = new(buffer);

    readonly int IBufferReader.RemainingBytes => writer.FreeCapacity;

    void IBufferReader.Apply(scoped ReadOnlySpan<byte> buffer) => writer += buffer;
}

[StructLayout(LayoutKind.Auto)]
file ref struct ByteReader() : IBufferReader, ISupplier<byte>
{
    private int value = int.MinValue;

    readonly int IBufferReader.RemainingBytes => Unsafe.BitCast<bool, byte>(value < 0);

    void IBufferReader.Apply(scoped ReadOnlySpan<byte> buffer)
        => value = MemoryMarshal.GetReference(buffer);

    byte ISupplier<byte>.Invoke() => (byte)value;

    void IFunctional.DynamicInvoke(scoped ref readonly Variant args, int count, scoped Variant result)
        => throw new NotSupportedException();
}