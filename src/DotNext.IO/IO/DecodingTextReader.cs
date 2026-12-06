using System.Buffers;
using System.Text;
using Debug = System.Diagnostics.Debug;

namespace DotNext.IO;

using Buffers;

internal sealed class DecodingTextReader : TextBufferReader
{
    private readonly Decoder decoder;
    private readonly MemoryAllocator<char> allocator;
    private readonly int minCharCount;
    private ReadOnlySequence<byte> sequence;
    private MemoryOwner<char> buffer;
    private int charPos, charLen;
    private bool flushed;

    internal DecodingTextReader(in ReadOnlySequence<byte> sequence, Encoding encoding, int bufferSize, MemoryAllocator<char>? allocator)
    {
        Debug.Assert(bufferSize > 0);
        Debug.Assert(encoding is not null);

        decoder = encoding.GetDecoder();
        minCharCount = int.Max(encoding.GetMaxCharCount(1), 2);
        this.sequence = sequence;
        buffer = (this.allocator = allocator.DefaultIfNull).AllocateAtLeast(int.Max(bufferSize, minCharCount));
        flushed = sequence.IsEmpty;
    }

    private Span<char> Buffer => buffer.Span;

    private Span<char> ReadyToReadChars => Buffer.Slice(charPos, charLen - charPos);

    private int ReadBuffer()
    {
        charPos = 0;
        return charLen = ReadBuffer(Buffer);
    }

    private int ReadBuffer(Span<char> output)
    {
        Debug.Assert(output.Length >= minCharCount || flushed);

        var result = 0;

        while (!flushed && output.Length >= minCharCount)
        {
            while (sequence.FirstSpan.IsEmpty && !sequence.IsEmpty)
            {
                var position = sequence.Start;
                if (!sequence.TryGet(ref position, out _, advance: true))
                    break;

                sequence = sequence.Slice(position);
            }

            var input = sequence.FirstSpan;
            var flush = input.Length == sequence.Length;
            decoder.Convert(input, output, flush, out var bytesConsumed, out var charsProduced, out var completed);
            flushed = flush && completed;

            sequence = sequence.Slice(bytesConsumed);
            output = output.Slice(charsProduced);
            result += charsProduced;
        }

        return result;
    }

    public override int Peek()
        => charPos == charLen && ReadBuffer() is 0 ? InvalidChar : buffer[charPos];

    public override int Read(Span<char> buffer)
    {
        var result = 0;
        if (charPos < charLen)
        {
            result = ReadyToReadChars >>> buffer;
            charPos += result;
            buffer = buffer.Slice(result);
        }

        if (buffer.Length >= minCharCount)
        {
            result += ReadBuffer(buffer);
        }
        else if (!buffer.IsEmpty && ReadBuffer() > 0)
        {
            var writtenCount = ReadyToReadChars >>> buffer;
            charPos += writtenCount;
            result += writtenCount;
        }

        return result;
    }

    public override string? ReadLine()
    {
        if (charPos == charLen && ReadBuffer() is 0)
            return null;

        var newLine = Environment.NewLine.AsSpan();
        var span = ReadyToReadChars;
        var index = span.IndexOf(newLine);
        if (index >= 0)
        {
            var line = index > 0 ? new string(span.Slice(0, index)) : string.Empty;
            charPos += index + newLine.Length;
            return line;
        }

        var result = new BufferWriterSlim<char>(stackalloc char[SpanOwner<char>.StackallocThreshold], allocator);
        try
        {
            result += span;
            charPos = charLen;

            while (ReadBuffer() > 0)
            {
                span = ReadyToReadChars;

                if (newLine.Length > 1)
                {
                    var match = MatchNewLineAcrossBoundary(ref result, span, newLine);
                    if (match > 0)
                    {
                        charPos += match;
                        break;
                    }

                    if (match < 0)
                    {
                        result += span;
                        charPos = charLen;
                        continue;
                    }
                }

                index = span.IndexOf(newLine);
                if (index >= 0)
                {
                    result += span.Slice(0, index);
                    charPos += index + newLine.Length;
                    break;
                }

                result += span;
                charPos = charLen;
            }

            return result.WrittenCount > 0 ? new(result.WrittenSpan) : string.Empty;
        }
        finally
        {
            result.Dispose();
        }
    }

    private static int MatchNewLineAcrossBoundary(ref BufferWriterSlim<char> result, ReadOnlySpan<char> span, ReadOnlySpan<char> newLine)
    {
        var tailLen = int.Min(result.WrittenCount, newLine.Length - 1);
        for (var k = tailLen; k >= 1; k--)
        {
            if (result.WrittenSpan.Slice(result.WrittenCount - k, k).SequenceEqual(newLine.Slice(0, k)))
            {
                var remaining = newLine.Length - k;
                if (span.Length >= remaining)
                {
                    if (span.Slice(0, remaining).SequenceEqual(newLine.Slice(k)))
                    {
                        result.Rewind(k);
                        return remaining;
                    }
                }
                else if (span.SequenceEqual(newLine.Slice(k, span.Length)))
                {
                    return -1;
                }
            }
        }

        return 0;
    }

    public override string ReadToEnd()
    {
        if (sequence.IsEmpty && flushed)
        {
            if (charPos < charLen)
            {
                var remaining = new string(ReadyToReadChars);
                charPos = charLen;
                return remaining;
            }

            return string.Empty;
        }

        var initialCapacity = int.Max(
            minCharCount,
            int.CreateSaturating(long.Min(ReadyToReadChars.Length + sequence.Length, int.MaxValue / 4)));

        using var writer = new BufferWriterSlim<char>(initialCapacity, allocator);
        if (charPos < charLen)
        {
            writer.Write(ReadyToReadChars);
            charPos = charLen;
        }

        for (int count; (count = ReadBuffer(writer.GetSpan(minCharCount))) > 0;)
        {
            writer.Advance(count);
        }

        return writer.WrittenCount > 0 ? new(writer.WrittenSpan) : string.Empty;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            buffer.Dispose();
            buffer = default;
            sequence = default;
        }

        charLen = charPos = 0;
        flushed = true;

        base.Dispose(disposing);
    }
}