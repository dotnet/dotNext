using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace DotNext.IO;

using Buffers;
using Buffers.Binary;
using Numerics;
using Text;
using static Pipelines.PipeExtensions;

public partial class FileWriter : IAsyncBinaryWriter
{
    private ValueTask WriteAsync<T>(T arg, SpanAction<byte, T> writer, int length, CancellationToken token)
    {
        ValueTask task;

        if (FreeCapacity >= length)
        {
            task = ValueTask.CompletedTask;
            try
            {
                writer(Buffer.Span, arg);
                bufferOffset += length;
            }
            catch (Exception e)
            {
                task = ValueTask.FromException(e);
            }
        }
        else if (maxBufferSize >= length)
        {
            task = WriteBufferedAsync(arg, writer, length, token);
        }
        else
        {
            task = WriteDirectAsync(arg, writer, length, token);
        }

        return task;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask WriteBufferedAsync<T>(T arg, SpanAction<byte, T> writer, int length, CancellationToken token)
    {
        await FlushAsync(token).ConfigureAwait(false);
        writer(BufferSpan, arg);

        Debug.Assert(bufferOffset is 0);
        bufferOffset = length;
    }

    private async ValueTask WriteDirectAsync<T>(T arg, SpanAction<byte, T> writer, int length, CancellationToken token)
    {
        using var buffer = Allocator.AllocateExactly(length);
        writer(buffer.Span, arg);
        await WriteDirectAsync(buffer.Memory, token).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    Memory<byte> IAsyncBinaryWriter.Buffer => Buffer;

    /// <inheritdoc/>
    ValueTask IAsyncBinaryWriter.AdvanceAsync(int bytesWritten, CancellationToken token)
    {
        Produce(bytesWritten);
        return FreeCapacity is 0 ? WriteAsync(token) : ValueTask.CompletedTask;
    }

    /// <summary>
    /// Encodes formattable value as a set of bytes.
    /// </summary>
    /// <typeparam name="T">The type of formattable value.</typeparam>
    /// <param name="value">The value to be written as a sequence of bytes.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    public ValueTask WriteAsync<T>(T value, CancellationToken token = default)
        where T : IBinaryFormattable<T>
        => WriteAsync(value, static (destination, value) => value.Format(destination), T.Size, token);

    /// <summary>
    /// Writes integer value in little-endian format.
    /// </summary>
    /// <typeparam name="T">The integer type.</typeparam>
    /// <param name="value">The value to be written in little-endian format.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    public ValueTask WriteLittleEndianAsync<T>(T value, CancellationToken token = default)
        where T : IBinaryInteger<T>
    {
        return WriteAsync(value, Write, Number.get_MaxByteCount<T>(), token);

        static void Write(Span<byte> destination, T value)
        {
            if (!value.TryWriteLittleEndian(destination, out _))
                throw new InternalBufferOverflowException();
        }
    }

    /// <summary>
    /// Writes integer value in big-endian format.
    /// </summary>
    /// <typeparam name="T">The integer type.</typeparam>
    /// <param name="value">The value to be written in big-endian format.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    public ValueTask WriteBigEndianAsync<T>(T value, CancellationToken token = default)
        where T : IBinaryInteger<T>
    {
        return WriteAsync(value, Write, Number.get_MaxByteCount<T>(), token);

        static void Write(Span<byte> destination, T value)
        {
            if (!value.TryWriteBigEndian(destination, out _))
                throw new InternalBufferOverflowException();
        }
    }

    private int WriteLength(int length, LengthFormat lengthFormat)
    {
        var bytesWritten = BufferSpan.WriteLength(length, lengthFormat);
        Produce(bytesWritten);
        return bytesWritten;
    }

    /// <summary>
    /// Encodes a block of memory, optionally prefixed with the length encoded as a sequence of bytes
    /// according to the specified format.
    /// </summary>
    /// <param name="input">A block of memory.</param>
    /// <param name="lengthFormat">Indicates how the length of the BLOB must be encoded.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    public ValueTask WriteAsync(ReadOnlyMemory<byte> input, LengthFormat lengthFormat, CancellationToken token = default)
    {
        if (IsDisposed)
            return new(DisposedTask);

        var lengthSize = lengthFormat.GetLengthSize(input.Length);
        if (FreeCapacity >= lengthSize)
        {
            var written = WriteLength(input.Length, lengthFormat);
            Debug.Assert(written == lengthSize);
            return WriteAsync(input, token);
        }

        return FlushAndWriteAsync(input, lengthFormat, token);
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask FlushAndWriteAsync(ReadOnlyMemory<byte> input, LengthFormat lengthFormat, CancellationToken token)
    {
        await FlushAsync(token).ConfigureAwait(false);
        WriteLength(input.Length, lengthFormat);
        await WriteAsync(input, token).ConfigureAwait(false);
    }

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
    public ValueTask<long> EncodeAsync(ReadOnlyMemory<char> chars, EncodingContext context, LengthFormat? lengthFormat,
        CancellationToken token = default)
    {
        if (IsDisposed)
            return new(GetDisposedTask<long>());

        if (lengthFormat.HasValue)
            return EncodePrefixedAsync(chars, context, lengthFormat.GetValueOrDefault(), token);

        return chars.IsEmpty
            ? ValueTask.FromResult(0L)
            : EncodeSlowAsync(chars, context, initialResult: 0L, token);
    }

    private ValueTask<long> EncodePrefixedAsync(ReadOnlyMemory<char> chars, EncodingContext context, LengthFormat lengthFormat, CancellationToken token)
    {
        var byteCount = context.Encoding.GetByteCount(chars.Span);
        var lengthSize = lengthFormat.GetLengthSize(byteCount);

        return FreeCapacity >= lengthSize && FreeCapacity - lengthSize >= byteCount
            ? new(EncodePrefixedFast(chars.Span, in context, lengthFormat, byteCount, lengthSize))
            : EncodePrefixedSlowAsync(chars, context, lengthFormat, byteCount, lengthSize, token);
    }

    private long EncodePrefixedFast(ReadOnlySpan<char> chars,
        in EncodingContext context,
        LengthFormat lengthFormat,
        int byteCount,
        int lengthSize)
    {
        var buffer = BufferSpan;
        var written = lengthSize > 0
            ? buffer.WriteLength(byteCount, lengthFormat)
            : 0;
        Debug.Assert(written == lengthSize);

        written = byteCount > 0
            ? context.GetBytes(chars, buffer.Slice(lengthSize))
            : 0;
        Debug.Assert(written == byteCount);

        var totalSize = lengthSize + byteCount;
        Produce(totalSize);
        return totalSize;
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
        if (FreeCapacity < lengthSize)
            await FlushAsync(token).ConfigureAwait(false);

        var written = WriteLength(byteCount, lengthFormat);
        Debug.Assert(written == lengthSize);

        if (byteCount is 0)
            return lengthSize;

        if (FreeCapacity >= byteCount)
        {
            var target = BufferSpan;
            written = context.GetBytes(chars.Span, target);
            Debug.Assert(written == byteCount);
            Produce(byteCount);
            return (long)lengthSize + byteCount;
        }

        return await EncodeSlowAsync(chars, context, lengthSize, token).ConfigureAwait(false);
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<long> EncodeSlowAsync(ReadOnlyMemory<char> chars, EncodingContext context, long initialResult, CancellationToken token)
    {
        var result = initialResult;
        var maxByteCount = context.Encoding.GetMaxByteCount(1);
        var encoder = context.GetEncoder();

        // the internal buffer can be too small to place the bytes of a single char
        using var extraBuffer = maxByteCount > maxBufferSize
            ? Allocator.AllocateExactly(maxByteCount)
            : default;

        for (int charsUsed, bytesUsed, completed = 0; completed is 0; chars = chars.Slice(charsUsed), result += bytesUsed)
        {
            bool flush, isCompleted;
            if (extraBuffer.IsEmpty)
            {
                if (FreeCapacity < maxByteCount)
                    await FlushAsync(token).ConfigureAwait(false);

                var output = BufferSpan;
                flush = chars.Length <= output.Length / maxByteCount;
                encoder.Convert(chars.Span, output, flush, out charsUsed, out bytesUsed, out isCompleted);
                if (bytesUsed > 0)
                    Produce(bytesUsed);
            }
            else
            {
                flush = chars.Length <= 1;
                encoder.Convert(chars.Span, extraBuffer.Span, flush, out charsUsed, out bytesUsed, out isCompleted);
                if (bytesUsed > 0)
                    await WriteAsync(extraBuffer.Memory.Slice(0, bytesUsed), token).ConfigureAwait(false);
            }

            if (isCompleted && flush)
                completed = 1;
        }

        return result;
    }

    /// <summary>
    /// Encodes formatted value as a set of characters using the specified encoding.
    /// </summary>
    /// <typeparam name="T">The type of formattable value.</typeparam>
    /// <param name="value">The type value to be written as string.</param>
    /// <param name="context">The context describing encoding of characters.</param>
    /// <param name="lengthFormat">String length encoding format; or <see langword="null"/> to prevent encoding of string length.</param>
    /// <param name="format">The format of the value.</param>
    /// <param name="provider">The format provider.</param>
    /// <param name="allocator">Characters buffer allocator.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The number of written bytes.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    public ValueTask<long> FormatAsync<T>(T value, EncodingContext context, LengthFormat? lengthFormat, string? format = null,
        IFormatProvider? provider = null, MemoryAllocator<char>? allocator = null, CancellationToken token = default)
        where T : ISpanFormattable
    {
        ValueTask<long> task;
        if (IsDisposed)
        {
            task = new(GetDisposedTask<long>());
        }
        else if (!TryEncodePrefixed(value, in context, lengthFormat, format, provider, allocator, out task, token))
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

        return FreeCapacity >= lengthSize && FreeCapacity - lengthSize >= byteCount
            ? new(EncodePrefixedFast(
                chars,
                in context,
                lengthFormat.GetValueOrDefault(),
                byteCount,
                lengthSize))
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
        for (var charBufferSize = SpanOwner<char>.StackallocThreshold << 1; ; charBufferSize = BufferWriter.Grow(charBufferSize))
        {
            using var charBuffer = allocator.AllocateAtLeast(charBufferSize);

            if (value.TryFormat(charBuffer.Span, out var charsWritten, format, provider))
                return await EncodeAsync(charBuffer.Memory.Slice(0, charsWritten), context, lengthFormat, token).ConfigureAwait(false);

            charBufferSize = int.Max(charBufferSize, charBuffer.Length);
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
    /// <exception cref="InternalBufferOverflowException">The internal buffer cannot place all UTF-8 bytes exposed by <paramref name="value"/>.</exception>
    public ValueTask<int> FormatAsync<T>(T value, LengthFormat? lengthFormat, string? format = null, IFormatProvider? provider = null, CancellationToken token = default)
        where T : IUtf8SpanFormattable
    {
        if (IsDisposed)
            return new(GetDisposedTask<int>());

        return TryFormat(value, lengthFormat, format, provider, out var bytesWritten)
            ? ValueTask.FromResult(bytesWritten)
            : FormatSlowAsync(value, lengthFormat, format, provider, token);
    }

    private bool TryFormat<T>(T value, LengthFormat? lengthFormat, ReadOnlySpan<char> format, IFormatProvider? provider, out int bytesWritten)
        where T : IUtf8SpanFormattable
    {
        if (!TryFormatUtf8(value, lengthFormat, format, provider, BufferSpan, out bytesWritten))
            return false;

        Produce(bytesWritten);
        return true;
    }

    private static bool TryFormatUtf8<T>(T value, LengthFormat? lengthFormat, ReadOnlySpan<char> format, IFormatProvider? provider, Span<byte> buffer, out int bytesWritten)
        where T : IUtf8SpanFormattable
    {
        var expectedLengthSize = lengthFormat?.MinLengthSize ?? 0;
        if (buffer.Length < expectedLengthSize || !value.TryFormat(buffer.Slice(expectedLengthSize), out var dataSize, format, provider))
        {
            bytesWritten = 0;
            return false;
        }

        int actualLengthSize;
        if (lengthFormat is { } fmt)
        {
            actualLengthSize = fmt.GetLengthSize(dataSize);
            if (actualLengthSize > expectedLengthSize)
            {
                Debug.Assert(fmt is LengthFormat.Compressed);

                if (buffer.Length - actualLengthSize < dataSize)
                {
                    bytesWritten = 0;
                    return false;
                }

                buffer.Slice(expectedLengthSize, dataSize).CopyTo(buffer.Slice(actualLengthSize));
            }

            var written = buffer.WriteLength(dataSize, fmt);
            Debug.Assert(written == actualLengthSize);
        }
        else
        {
            actualLengthSize = 0;
        }

        bytesWritten = actualLengthSize + dataSize;
        return true;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> FormatSlowAsync<T>(T value, LengthFormat? lengthFormat, string? format, IFormatProvider? provider, CancellationToken token)
        where T : IUtf8SpanFormattable
    {
        await FlushAsync(token).ConfigureAwait(false);

        if (!TryFormat(value, lengthFormat, format, provider, out var bytesWritten))
        {
            // the value doesn't fit in the internal buffer
            for (var bufferSize = int.Min(maxBufferSize, BufferWriter.MaxBufferSize) << 1; ; bufferSize = BufferWriter.Grow(bufferSize))
            {
                using var buffer = Allocator.AllocateAtLeast(bufferSize);
                if (TryFormatUtf8(value, lengthFormat, format, provider, buffer.Span, out bytesWritten))
                {
                    await WriteAsync(buffer.Memory.Slice(0, bytesWritten), token).ConfigureAwait(false);
                    break;
                }

                bufferSize = int.Max(bufferSize, buffer.Length);
            }
        }

        return bytesWritten;
    }

    /// <inheritdoc />
    ValueTask<int> IAsyncBinaryWriter.FormatAsync<T>(T value, LengthFormat lengthFormat, string? format, IFormatProvider? provider,
        CancellationToken token)
        => FormatAsync(value, lengthFormat, format, provider, token);

    /// <inheritdoc />
    ValueTask IAsyncBinaryWriter.WriteAsync(ReadOnlyMemory<byte> input, LengthFormat? lengthFormat, CancellationToken token)
        => lengthFormat is null ? WriteAsync(input, token) : WriteAsync(input, lengthFormat.GetValueOrDefault(), token);

    /// <summary>
    /// Writes the content from the specified stream.
    /// </summary>
    /// <param name="input">The stream to read from.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    public async ValueTask CopyFromAsync(Stream input, CancellationToken token = default)
    {
        await WriteAsync(token).ConfigureAwait(false);

        var buffer = EnsureBufferAllocated().Memory;

        for (int bytesWritten; (bytesWritten = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0; fileOffset += bytesWritten)
        {
            await RandomAccess.WriteAsync(handle, buffer.Slice(0, bytesWritten), fileOffset, token).ConfigureAwait(false);
        }
        
        Reset();
    }

    /// <summary>
    /// Writes the content from the specified stream.
    /// </summary>
    /// <param name="source">The stream to read from.</param>
    /// <param name="count">The number of bytes to copy.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing state of asynchronous execution.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="EndOfStreamException"><paramref name="source"/> doesn't have enough data to read.</exception>
    public async ValueTask CopyFromAsync(Stream source, long count, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        await WriteAsync(token).ConfigureAwait(false);

        var buffer = EnsureBufferAllocated().Memory;

        for (int bytesWritten; count > 0L; fileOffset += bytesWritten, count -= bytesWritten)
        {
            bytesWritten = await source.ReadAsync(buffer % int.CreateSaturating(count), token).ConfigureAwait(false);
            if (bytesWritten <= 0)
                throw new EndOfStreamException();

            await RandomAccess.WriteAsync(handle, buffer.Slice(0, bytesWritten), fileOffset, token).ConfigureAwait(false);
        }
        
        Reset();
    }

    /// <inheritdoc/>
    ValueTask IAsyncBinaryWriter.CopyFromAsync(Stream source, long? count, CancellationToken token)
        => count.HasValue ? CopyFromAsync(source, count.GetValueOrDefault(), token) : CopyFromAsync(source, token);

    /// <inheritdoc/>
    ValueTask IAsyncBinaryWriter.CopyFromAsync(PipeReader source, long? count, CancellationToken token)
        => count.HasValue ? source.CopyToAsync(this, count.GetValueOrDefault(), token) : source.CopyToAsync(this, token);

    /// <inheritdoc />
    ValueTask ISupplier<ReadOnlyMemory<byte>, CancellationToken, ValueTask>.Invoke(ReadOnlyMemory<byte> input, CancellationToken token)
        => WriteAsync(input, token);
}