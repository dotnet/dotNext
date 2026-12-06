using System.Buffers;
using System.Diagnostics;
using System.Text;

namespace DotNext.Text;

using Buffers;

partial interface IInterpolatedStringHandler
{
    private const byte WhitespaceUtf8 = (byte)WhitespaceUtf16;
    
    protected static int AppendFormatted<TWriter>(ReadOnlySpan<char> value, TWriter writer, Encoder encoder)
        where TWriter : IBufferWriter<byte>, allows ref struct
    {
        int bytesWritten;
        if (value.IsEmpty)
        {
            bytesWritten = 0;
        }
        else
        {
            var output = writer.GetSpan(encoder.GetByteCount(value, flush: true));
            bytesWritten = encoder.GetBytes(value, output, flush: true);
            writer.Advance(bytesWritten);
        }
        
        return bytesWritten;
    }

    protected static int AppendFormatted<T, TWriter>(T value, TWriter writer, Encoder encoder, Span<char> buffer, string? format, IFormatProvider? provider)
        where TWriter : IBufferWriter<byte>, allows ref struct
    {
        if (typeof(T).IsEnum)
            return UnsafeWriteEnumUtf8(value, writer, encoder, buffer, format);

        var bytesWritten = 0;
        switch (value)
        {
            case IUtf8SpanFormattable when encoder.IsUtf8:
                var span = writer.GetSpan();
                for (int sizeHint; !((IUtf8SpanFormattable)value).TryFormat(span, out bytesWritten, format, provider); span = writer.GetSpan(sizeHint))
                {
                    sizeHint = int.Max(1, span.Length);
                    sizeHint = sizeHint <= MaxBufferSize ? sizeHint << 1 : throw new InsufficientMemoryException();
                }

                writer.Advance(bytesWritten);
                break;
            case ISpanFormattable:
                int bufferSize;
                for (bufferSize = int.Max(1, buffer.Length); ; bufferSize = bufferSize <= MaxBufferSize ? bufferSize << 1 : throw new InsufficientMemoryException())
                {
                    using var tempBuffer = bufferSize <= buffer.Length
                        ? buffer
                        : new SpanOwner<char>(bufferSize, exactSize: false);

                    var tempSpan = tempBuffer.Span;

                    // constrained call avoiding boxing for value types
                    if (((ISpanFormattable)value).TryFormat(tempSpan, out var charsWritten, format, provider))
                    {
                        bytesWritten = AppendFormatted(tempSpan.Slice(0, charsWritten), writer, encoder);
                        break;
                    }

                    bufferSize = int.Max(bufferSize, tempSpan.Length);
                }

                break;
            case IFormattable:
                bytesWritten = AppendFormatted(((IFormattable)value).ToString(format, provider), writer, encoder); // constrained call avoiding boxing for value types
                break;
            case not null:
                bytesWritten = AppendFormatted(ToStringNonBoxing(value), writer, encoder);
                break;
        }

        return bytesWritten;
        
        static int UnsafeWriteEnumUtf8(T value, TWriter writer, Encoder encoder, Span<char> buffer, ReadOnlySpan<char> format)
        {
            for (var bufferSize = int.Max(1, buffer.Length);;
                 bufferSize = bufferSize <= MaxBufferSize ? bufferSize << 1 : throw new InsufficientMemoryException())
            {
                using var tempBuffer = bufferSize <= buffer.Length
                    ? buffer
                    : new SpanOwner<char>(bufferSize, exactSize: false);

                var tempSpan = tempBuffer.Span;
                if (UnsafeTryFormatEnum(value, tempSpan, out var charsWritten, format))
                    return AppendFormatted(tempSpan.Slice(0, charsWritten), writer, encoder);

                bufferSize = int.Max(bufferSize, tempSpan.Length);
            }
        }
    }

    protected static int AppendFormatted<TWriter>(TWriter writer, Encoder encoder, Span<char> buffer, scoped ReadOnlySpan<char> value, int alignment)
        where TWriter : IBufferWriter<byte>, allows ref struct
    {
        bool leftAlign;

        if (leftAlign = alignment < 0)
            checked { alignment = -alignment; }

        return AppendFormatted(writer, encoder, buffer, value, alignment, leftAlign);
    }

    private static int AppendFormatted<TWriter>(TWriter writer, Encoder encoder, Span<char> buffer, scoped ReadOnlySpan<char> value, int alignment,
        bool leftAlign)
        where TWriter : IBufferWriter<byte>, allows ref struct
    {
        Debug.Assert(alignment >= 0);

        var padding = alignment - value.Length;
        if (padding <= 0)
        {
            return AppendFormatted(value, writer, encoder);
        }

        using var tempBuffer = alignment <= buffer.Length
            ? buffer.Slice(0, alignment)
            : new SpanOwner<char>(alignment);

        var span = tempBuffer.Span;
        var filler = leftAlign
            ? span.Slice(value.Length, padding)
            : span.TrimLength(padding, out span);

        filler.Fill(WhitespaceUtf16);
        value.CopyTo(span);

        return AppendFormatted(span, writer, encoder);
    }

    protected static int AppendFormatted<T, TWriter>(T value, TWriter writer, Encoder encoder, Span<char> buffer, int alignment, string? format, IFormatProvider? provider)
        where TWriter : IBufferWriter<byte>, allows ref struct
    {
        bool leftAlign;

        if (leftAlign = alignment < 0)
            checked { alignment = -alignment; }

        if (typeof(T).IsEnum)
            return UnsafeWriteEnumUtf8(value, writer, encoder, buffer, alignment, leftAlign, format);

        var bytesWritten = 0;
        switch (value)
        {
            case IUtf8SpanFormattable when encoder.IsUtf8:
                int bufferSize;
                for (bufferSize = int.Max(1, alignment); ;)
                {
                    var span = writer.GetSpan(bufferSize);
                    if (((IUtf8SpanFormattable)value).TryFormat(span, out bytesWritten, format, provider))
                    {
                        if (alignment > 0)
                        {
                            var charCount = bytesWritten > 0 ? Encoding.UTF8.GetCharCount(span.Slice(0, bytesWritten)) : 0;
                            var padding = alignment - charCount;
                            if (padding > 0)
                            {
                                var totalBytes = checked(bytesWritten + padding);
                                if (totalBytes > span.Length)
                                {
                                    bufferSize = totalBytes;
                                    continue;
                                }

                                bytesWritten = Align(span, WhitespaceUtf8, totalBytes, bytesWritten, leftAlign);
                            }
                        }

                        writer.Advance(bytesWritten);
                        break;
                    }

                    bufferSize = int.Max(bufferSize, span.Length);
                    bufferSize = bufferSize <= MaxBufferSize ? bufferSize << 1 : throw new InsufficientMemoryException();
                }

                break;
            case ISpanFormattable:
                for (bufferSize = int.Max(1, int.Max(alignment, buffer.Length)); ; bufferSize = bufferSize <= MaxBufferSize ? bufferSize << 1 : throw new InsufficientMemoryException())
                {
                    using var tempBuffer = bufferSize <= buffer.Length
                        ? buffer
                        : new SpanOwner<char>(bufferSize, exactSize: false);

                    var span = tempBuffer.Span;

                    if (((ISpanFormattable)value).TryFormat(span, out var charsWritten, format, provider))
                    {
                        bytesWritten = AppendFormatted(
                            span.Slice(0, Align(span, WhitespaceUtf16, alignment, charsWritten, leftAlign)),
                            writer,
                            encoder);
                        break;
                    }

                    bufferSize = int.Max(bufferSize, span.Length);
                }

                break;
            case IFormattable:
                bytesWritten = AppendFormatted(writer, encoder, buffer, ((IFormattable)value).ToString(format, provider).AsSpan(), alignment, leftAlign);
                break;
            case not null:
                bytesWritten = AppendFormatted(writer, encoder, buffer, ToStringNonBoxing(value), alignment, leftAlign);
                break;
        }

        return bytesWritten;

        static int UnsafeWriteEnumUtf8(T value, TWriter writer, Encoder encoder, Span<char> buffer, int alignment, bool leftAlign,
            ReadOnlySpan<char> format)
        {
            for (var bufferSize = int.Max(1, int.Max(alignment, buffer.Length));;
                 bufferSize = bufferSize <= MaxBufferSize ? bufferSize << 1 : throw new InsufficientMemoryException())
            {
                using var tempBuffer = bufferSize <= buffer.Length
                    ? buffer
                    : new SpanOwner<char>(bufferSize, exactSize: false);

                var span = tempBuffer.Span;
                if (UnsafeTryFormatEnum(value, span, out var charsWritten, format))
                {
                    return AppendFormatted(
                        span.Slice(0, Align(span, WhitespaceUtf16, alignment, charsWritten, leftAlign)),
                        writer,
                        encoder);
                }

                bufferSize = int.Max(bufferSize, span.Length);
            }
        }
    }

    protected static int EstimateUtf8BufferSize(int literalLength, int formattedCount)
        => EstimateCharBufferSize(literalLength, formattedCount, bufferItemSize: 4);
}