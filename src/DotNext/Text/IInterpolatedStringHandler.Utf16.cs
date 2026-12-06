using System.Buffers;
using System.Diagnostics;

namespace DotNext.Text;

using Buffers;

partial interface IInterpolatedStringHandler
{
    private const char WhitespaceUtf16 = ' ';
    
    internal static int AppendFormatted<T, TWriter>(TWriter writer, T value, string? format, IFormatProvider? provider)
        where TWriter : IBufferWriter<char>, allows ref struct
    {
        if (typeof(T).IsEnum)
            return UnsafeWriteEnum(value, writer, format);

        int charsWritten;
        switch (value)
        {
            case ISpanFormattable:
                var span = writer.GetSpan();

                // constrained call avoiding boxing for value types
                for (int sizeHint; !((ISpanFormattable)value).TryFormat(span, out charsWritten, format, provider); span = writer.GetSpan(sizeHint))
                {
                    sizeHint = int.Max(1, span.Length);
                    sizeHint = sizeHint <= MaxBufferSize ? sizeHint << 1 : throw new InsufficientMemoryException();
                }

                writer.Advance(charsWritten);
                break;
            case IFormattable:
                // constrained call avoiding boxing for value types
                charsWritten = Write(writer, ((IFormattable)value).ToString(format, provider));
                break;
            case not null:
                charsWritten = Write(writer, ToStringNonBoxing(value));
                break;
            default:
                charsWritten = 0;
                break;
        }

        return charsWritten;

        static int Write(TWriter writer, scoped ReadOnlySpan<char> chars)
        {
            Memory.Write(writer, chars);
            return chars.Length;
        }
    }

    protected static int AppendFormatted<TWriter>(TWriter writer, scoped ReadOnlySpan<char> value, int alignment)
        where TWriter : IBufferWriter<char>, allows ref struct
    {
        bool leftAlign;

        if (leftAlign = alignment < 0)
            checked { alignment = -alignment; }

        return AppendFormatted(writer, value, alignment, leftAlign);
    }

    private static int AppendFormatted<TWriter>(TWriter writer, scoped ReadOnlySpan<char> value, int alignment, bool leftAlign)
        where TWriter : IBufferWriter<char>, allows ref struct
    {
        Debug.Assert(alignment >= 0);

        var padding = alignment - value.Length;
        int writtenCount;
        if (padding <= 0)
        {
            Memory.Write(writer, value);
            writtenCount = value.Length;
        }
        else
        {
            var span = writer.GetSpan(alignment);
            var filler = leftAlign
                ? span.Slice(value.Length, padding)
                : span.TrimLength(padding, out span);

            filler.Fill(WhitespaceUtf16);
            value.CopyTo(span);

            writer.Advance(alignment);
            writtenCount = alignment;
        }

        return writtenCount;
    }
    
    internal static int AppendFormatted<T, TWriter>(TWriter writer, T value, int alignment, string? format, IFormatProvider? provider)
        where TWriter : IBufferWriter<char>, allows ref struct
    {
        bool leftAlign;

        if (leftAlign = alignment < 0)
            checked { alignment = -alignment; }

        if (typeof(T).IsEnum)
            return UnsafeWriteEnum(value, writer, format, alignment, leftAlign);

        var writtenCount = 0;
        switch (value)
        {
            case ISpanFormattable:
                for (var bufferSize = int.Max(1, alignment); ;)
                {
                    var span = writer.GetSpan(bufferSize);
                    if (((ISpanFormattable)value).TryFormat(span, out var charsWritten, format, provider))
                    {
                        writtenCount = Align(span, WhitespaceUtf16, alignment, charsWritten, leftAlign);
                        writer.Advance(writtenCount);
                        break;
                    }

                    bufferSize = int.Max(bufferSize, span.Length);
                    bufferSize = bufferSize <= MaxBufferSize ? bufferSize << 1 : throw new InsufficientMemoryException();
                }

                break;
            case IFormattable:
                writtenCount = AppendFormatted(writer, ((IFormattable)value).ToString(format, provider), alignment, leftAlign);
                break;
            case not null:
                writtenCount = AppendFormatted(writer, ToStringNonBoxing(value), alignment, leftAlign);
                break;
        }

        return writtenCount;
    }

    protected static int EstimateUtf16BufferSize(int literalLength, int formattedCount)
        => EstimateCharBufferSize(literalLength, formattedCount, bufferItemSize: 1);
    
    private static int UnsafeWriteEnum<T, TWriter>(T value, TWriter writer, ReadOnlySpan<char> format = default)
        where TWriter : IBufferWriter<char>, allows ref struct
    {
        var span = writer.GetSpan();
        int charsWritten;

        for (int sizeHint;
             !UnsafeTryFormatEnum(value, span, out charsWritten, format);
             span = writer.GetSpan(sizeHint))
        {
            sizeHint = int.Max(1, span.Length);
            sizeHint = sizeHint <= MaxBufferSize ? sizeHint << 1 : throw new InsufficientMemoryException();
        }

        writer.Advance(charsWritten);
        return charsWritten;
    }

    private static int UnsafeWriteEnum<T, TWriter>(T value, TWriter writer, ReadOnlySpan<char> format, int alignment, bool leftAlign)
        where TWriter : IBufferWriter<char>, allows ref struct
    {
        Debug.Assert(alignment >= 0);

        for (var bufferSize = int.Max(1, alignment); ;)
        {
            var span = writer.GetSpan(bufferSize);
            if (UnsafeTryFormatEnum(value, span, out var charsWritten, format))
            {
                alignment = Align(span, WhitespaceUtf16, alignment, charsWritten, leftAlign);
                writer.Advance(alignment);
                return alignment;
            }

            bufferSize = int.Max(bufferSize, span.Length);
            bufferSize = bufferSize <= MaxBufferSize ? bufferSize << 1 : throw new InsufficientMemoryException();
        }
    }
}