using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace DotNext.Buffers;

using Binary;
using IO;
using EncodingContext = DotNext.Text.EncodingContext;

/// <summary>
/// Represents extension methods for writing typed data into buffer.
/// </summary>
public static class BufferWriter
{
    internal const int MaxBufferSize = int.MaxValue / 2;

    /// <param name="writer">The buffer writer.</param>
    /// <typeparam name="T">The type of the elements in the sequence.</typeparam>
    extension<T>(IBufferWriter<T> writer)
    {
        /// <summary>
        /// Writes the sequence of elements to the buffer.
        /// </summary>
        /// <param name="value">The sequence of elements to be written.</param>
        /// <exception cref="ArgumentNullException">The receiver is <see langword="null"/>.</exception>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Write(in ReadOnlySequence<T> value)
        {
            ArgumentNullException.ThrowIfNull(writer);

            if (value.IsSingleSegment)
            {
                writer.Write(value.FirstSpan);
            }
            else
            {
                WriteSlow(writer, in value);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            static void WriteSlow(IBufferWriter<T> writer, in ReadOnlySequence<T> value)
            {
                foreach (var segment in value)
                    writer.Write(segment.Span);
            }
        }

        /// <summary>
        /// Limits the buffer with the maximum allowed elements.
        /// </summary>
        /// <remarks>
        /// The following operations on the returned writer may throw <see cref="BufferSizeLimitExceededException"/> exception:
        /// <see cref="IBufferWriter{T}.GetMemory"/>, <see cref="IBufferWriter{T}.GetSpan"/>
        /// </remarks>
        /// <param name="maxCapacity">The maximum elements that can be written to the buffer.</param>
        /// <returns>The capped buffer writer.</returns>
        /// <exception cref="ArgumentNullException">The receiver is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxCapacity"/> is negative.</exception>
        public IBufferWriter<T> Limit(long maxCapacity)
        {
            ArgumentNullException.ThrowIfNull(writer);
            ArgumentOutOfRangeException.ThrowIfNegative(maxCapacity);

            return new BoundedBufferWriter<T>(writer, maxCapacity);
        }
    }

    internal static unsafe int WriteLength(this ref SpanWriter<byte> destination, int value, LengthFormat lengthFormat)
    {
        Debug.Assert(value >= 0);

        delegate*<ref SpanWriter<byte>, uint, int> writer = lengthFormat switch
        {
            LengthFormat.LittleEndian => &ByteBuffer.WriteLittleEndian,
            LengthFormat.BigEndian => &ByteBuffer.WriteBigEndian,
            LengthFormat.Compressed => &ByteBuffer.WriteLeb128<uint>,
            _ => throw new ArgumentOutOfRangeException(nameof(lengthFormat)),
        };

        return writer(ref destination, (uint)value);
    }

    private static int WriteLength<TWriter>(TWriter writer, int length, LengthFormat lengthFormat)
        where TWriter : IBufferWriter<byte>, allows ref struct
    {
        var lengthSize = lengthFormat.GetLengthSize(length);
        var bytesWritten = writer.GetSpanChecked(lengthSize).WriteLength(length, lengthFormat);
        writer.Advance(bytesWritten);
        return bytesWritten;
    }

    internal static int WriteLength(this IBufferWriter<byte> buffer, int length, LengthFormat lengthFormat)
        => WriteLength<IBufferWriter<byte>>(buffer, length, lengthFormat);

    internal static int WriteLength(this Span<byte> buffer, int length, LengthFormat lengthFormat)
    {
        var writer = new SpanWriter<byte>(buffer);
        return writer.WriteLength(length, lengthFormat);
    }

    private static int Encode<TWriter>(TWriter writer, ReadOnlySpan<char> chars, in EncodingContext context, LengthFormat? lengthFormat)
        where TWriter : IBufferWriter<byte>, allows ref struct
    {
        Span<byte> buffer;
        int byteCount, result;
        if (lengthFormat.HasValue)
        {
            byteCount = context.Encoding.GetByteCount(chars);
            result = WriteLength(writer, byteCount, lengthFormat.GetValueOrDefault());

            if (byteCount > 0)
            {
                buffer = writer.GetSpanChecked(byteCount);
                byteCount = context.GetBytes(chars, buffer);

                result = checked(result + byteCount);
                writer.Advance(byteCount);
            }
        }
        else if (chars.IsEmpty)
        {
            result = 0;
        }
        else
        {
            result = 0;
            var encoder = context.GetEncoder();
            byteCount = context.Encoding.GetMaxByteCount(1);

            // the encoder can keep the bytes produced by the fallback if the buffer is full, even if all chars are used
            int charsUsed, bytesWritten;
            for (var completed = false; !completed; chars = chars.Slice(charsUsed), result = checked(result + bytesWritten))
            {
                buffer = writer.GetSpanChecked(byteCount);

                var flush = chars.Length <= buffer.Length / byteCount;
                encoder.Convert(chars, buffer, flush, out charsUsed, out bytesWritten, out completed);
                completed &= flush;

                if (bytesWritten > 0)
                    writer.Advance(bytesWritten);
            }
        }

        return result;
    }

    /// <summary>
    /// Encodes string using the specified encoding.
    /// </summary>
    /// <param name="writer">The buffer writer.</param>
    /// <param name="chars">The sequence of characters.</param>
    /// <param name="context">The encoding context.</param>
    /// <param name="lengthFormat">String length encoding format; or <see langword="null"/> to prevent encoding of string length.</param>
    /// <returns>The number of written bytes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    public static int Encode(this IBufferWriter<byte> writer, ReadOnlySpan<char> chars, in EncodingContext context,
        LengthFormat? lengthFormat = null)
    {
        ArgumentNullException.ThrowIfNull(writer);

        return Encode<IBufferWriter<byte>>(writer, chars, in context, lengthFormat);
    }

    /// <summary>
    /// Encodes string using the specified encoding.
    /// </summary>
    /// <param name="writer">The buffer writer.</param>
    /// <param name="chars">The sequence of characters.</param>
    /// <param name="context">The encoding context.</param>
    /// <param name="lengthFormat">String length encoding format; or <see langword="null"/> to prevent encoding of string length.</param>
    /// <returns>The number of written bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    /// <exception cref="InsufficientMemoryException"><paramref name="writer"/> has not enough free space to place encoded bytes.</exception>
    public static int Encode(this ref SpanWriter<byte> writer, scoped ReadOnlySpan<char> chars, in EncodingContext context,
        LengthFormat? lengthFormat = null)
    {
        var expectedLength = context.Encoding.GetByteCount(chars);
        var lengthSize = lengthFormat?.GetLengthSize(expectedLength) ?? 0;

        var totalSize = checked(lengthSize + expectedLength);
        if (writer.FreeCapacity < totalSize)
            throw new InsufficientMemoryException();

        if (lengthSize > 0)
            writer.WriteLength(expectedLength, lengthFormat.GetValueOrDefault());

        if (expectedLength > 0)
        {
            var bytesWritten = context.GetBytes(chars, writer.RemainingSpan);
            Debug.Assert(bytesWritten == expectedLength);

            writer.Advance(bytesWritten);
            totalSize = checked(lengthSize + bytesWritten);
        }

        return totalSize;
    }

    /// <summary>
    /// Writes a sequence of bytes prefixed with the length.
    /// </summary>
    /// <param name="writer">The buffer writer.</param>
    /// <param name="value">A sequence of bytes to be written.</param>
    /// <param name="lengthFormat">A format of the buffer length to be written.</param>
    /// <returns>A number of bytes written.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    /// <exception cref="InsufficientMemoryException"><paramref name="writer"/> has not enough free space to place <paramref name="value"/>.</exception>
    public static int Write(this ref SpanWriter<byte> writer, scoped ReadOnlySpan<byte> value, LengthFormat lengthFormat)
    {
        var lengthSize = lengthFormat.GetLengthSize(value.Length);
        var totalSize = checked(lengthSize + value.Length);
        if (writer.FreeCapacity < totalSize)
            throw new InsufficientMemoryException();

        writer.WriteLength(value.Length, lengthFormat);
        writer.Write(value);
        return totalSize;
    }

    /// <summary>
    /// Encodes string using the specified encoding.
    /// </summary>
    /// <param name="writer">The buffer writer.</param>
    /// <param name="chars">The sequence of characters.</param>
    /// <param name="context">The encoding context.</param>
    /// <param name="lengthFormat">String length encoding format; or <see langword="null"/> to prevent encoding of string length.</param>
    /// <returns>The number of written bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    public static int Encode(this ref BufferWriterSlim<byte> writer, scoped ReadOnlySpan<char> chars, in EncodingContext context,
        LengthFormat? lengthFormat = null)
        => Encode<BufferWriterSlim<byte>.Ref>(new(ref writer), chars, in context, lengthFormat);

    /// <summary>
    /// Writes a sequence of bytes prefixed with the length.
    /// </summary>
    /// <param name="writer">The buffer writer.</param>
    /// <param name="value">A sequence of bytes to be written.</param>
    /// <param name="lengthFormat">A format of the buffer length to be written.</param>
    /// <returns>A number of bytes written.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    public static int Write(this ref BufferWriterSlim<byte> writer, scoped ReadOnlySpan<byte> value, LengthFormat lengthFormat)
    {
        var result = WriteLength<BufferWriterSlim<byte>.Ref>(new(ref writer), value.Length, lengthFormat);
        writer += value;
        return checked(result + value.Length);
    }

    private static bool TryFormat<T>(IBufferWriter<byte> writer, T value, Span<char> buffer, in EncodingContext context, LengthFormat? lengthFormat, ReadOnlySpan<char> format, IFormatProvider? provider, out long bytesWritten)
        where T : ISpanFormattable
    {
        if (!value.TryFormat(buffer, out var charsWritten, format, provider))
        {
            bytesWritten = 0L;
            return false;
        }

        bytesWritten = Encode<IBufferWriter<byte>>(writer, buffer.Slice(0, charsWritten), in context, lengthFormat);
        return true;
    }

    /// <summary>
    /// Encodes formatted value as a set of characters using the specified encoding.
    /// </summary>
    /// <typeparam name="T">The type of formattable value.</typeparam>
    /// <param name="writer">The buffer writer.</param>
    /// <param name="value">The type value to be written as string.</param>
    /// <param name="context">The context describing encoding of characters.</param>
    /// <param name="lengthFormat">String length encoding format; or <see langword="null"/> to prevent encoding of string length.</param>
    /// <param name="format">The format of the value.</param>
    /// <param name="provider">The format provider.</param>
    /// <param name="allocator">The allocator of internal buffer of characters.</param>
    /// <returns>The number of written bytes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    /// <exception cref="InsufficientMemoryException">Failed to allocate buffer for formatting <paramref name="value"/>.</exception>
    public static long Format<T>(this IBufferWriter<byte> writer, T value, in EncodingContext context, LengthFormat? lengthFormat, ReadOnlySpan<char> format = default, IFormatProvider? provider = null, MemoryAllocator<char>? allocator = null)
        where T : ISpanFormattable
    {
        ArgumentNullException.ThrowIfNull(writer);

        return TryFormatFast(writer, value, in context, lengthFormat, format, provider, out var bytesWritten)
            ? bytesWritten
            : FormatSlow(writer, value, in context, lengthFormat, format, provider, allocator.DefaultIfNull);

        static long FormatSlow(IBufferWriter<byte> writer, T value, in EncodingContext context, LengthFormat? lengthFormat,
            ReadOnlySpan<char> format, IFormatProvider? provider, MemoryAllocator<char> allocator)
        {
            long bytesWritten;
            for (var charBufferSize = SpanOwner<char>.StackallocThreshold << 1;; charBufferSize = Grow(charBufferSize))
            {
                using var owner = allocator.AllocateAtLeast(charBufferSize);
                if (TryFormat(writer, value, owner.Span, in context, lengthFormat, format, provider, out bytesWritten))
                    break;

                charBufferSize = int.Max(charBufferSize, owner.Length);
            }

            return bytesWritten;
        }

        [SkipLocalsInit]
        static bool TryFormatFast(IBufferWriter<byte> writer, T value, in EncodingContext context, LengthFormat? lengthFormat,
            ReadOnlySpan<char> format, IFormatProvider? provider, out long bytesWritten)
        {
            // attempt to allocate char buffer on the stack
            Span<char> charBuffer = stackalloc char[SpanOwner<char>.StackallocThreshold];
            return TryFormat(writer, value, charBuffer, in context, lengthFormat, format, provider, out bytesWritten);
        }
    }

    /// <summary>
    /// Encodes formatted value as a set of UTF-8 bytes.
    /// </summary>
    /// <typeparam name="T">The type of formattable value.</typeparam>
    /// <param name="writer">The buffer writer.</param>
    /// <param name="value">The type value to be written as string.</param>
    /// <param name="lengthFormat">String length encoding format; or <see langword="null"/> to prevent encoding of string length.</param>
    /// <param name="format">The format of the value.</param>
    /// <param name="provider">The format provider.</param>
    /// <returns>The number of written bytes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lengthFormat"/> is invalid.</exception>
    /// <exception cref="InsufficientMemoryException"><paramref name="writer"/> has not enough free space to place UTF-8 bytes.</exception>
    public static int Format<T>(this IBufferWriter<byte> writer, T value, LengthFormat? lengthFormat, ReadOnlySpan<char> format = default, IFormatProvider? provider = null)
        where T : IUtf8SpanFormattable
    {
        ArgumentNullException.ThrowIfNull(writer);
        var expectedLengthSize = lengthFormat?.MinLengthSize ?? 0;

        int bytesWritten;
        for (var bufferSize = expectedLengthSize; ; )
        {
            var buffer = writer.GetSpanChecked(bufferSize);

            if (!value.TryFormat(buffer.Slice(expectedLengthSize), out bytesWritten, format, provider))
            {
                bufferSize = Grow(buffer.Length);
                continue;
            }

            if (lengthFormat is { } fmt)
            {
                var actualLengthSize = fmt.GetLengthSize(bytesWritten);
                if (actualLengthSize > expectedLengthSize)
                {
                    Debug.Assert(fmt is LengthFormat.Compressed);

                    if (buffer.Length - actualLengthSize < bytesWritten)
                    {
                        bufferSize = (uint)actualLengthSize + (uint)bytesWritten is var requiredSize && requiredSize <= Array.MaxLength
                            ? (int)requiredSize
                            : throw new InsufficientMemoryException();
                        continue;
                    }

                    buffer.Slice(expectedLengthSize, bytesWritten).CopyTo(buffer.Slice(actualLengthSize));
                }

                var written = buffer.WriteLength(bytesWritten, fmt);
                Debug.Assert(written == actualLengthSize);
                bytesWritten += actualLengthSize;
            }

            writer.Advance(bytesWritten);
            break;
        }

        return bytesWritten;
    }

    private static Span<byte> GetSpanChecked<TWriter>(this TWriter writer, int length)
        where TWriter : IBufferWriter<byte>, allows ref struct
    {
        var span = writer.GetSpan(length);
        return span.Length >= length
            ? span
            : throw new InsufficientMemoryException();
    }

    internal static int Grow(int bufferSize) => bufferSize switch
    {
        0 => 1,
        <= MaxBufferSize => bufferSize << 1,
        _ => throw new InsufficientMemoryException(),
    };

    /// <summary>
    /// Extends <see cref="IAsyncBinaryWriter"/> type.
    /// </summary>
    extension(IAsyncBinaryWriter)
    {
        /// <summary>
        /// Creates default implementation of binary writer for the buffer writer.
        /// </summary>
        /// <param name="writer">The buffer writer.</param>
        /// <returns>The binary writer.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
        public static IAsyncBinaryWriter Create(IBufferWriter<byte> writer)
        {
            ArgumentNullException.ThrowIfNull(writer);

            return new AsyncBufferWriter(writer);
        }
    }
}