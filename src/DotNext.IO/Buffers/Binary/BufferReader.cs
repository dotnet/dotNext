using System.Buffers;

namespace DotNext.Buffers.Binary;

internal static class BufferReader
{
    extension<TParser>(ref TParser parser) where TParser : struct, IBufferReader, allows ref struct
    {
        internal SequencePosition Append(in ReadOnlySequence<byte> input)
        {
            SequencePosition position = input.Start, next;
            for (int remainingBytes; (remainingBytes = parser.RemainingBytes) > 0; position = next)
            {
                next = position;
                if (!input.TryGet(ref next, out var block, advance: true))
                    break;

                if (block.Length > remainingBytes)
                {
                    parser.Apply(block.Span.Slice(0, remainingBytes));
                    next = input.GetPosition(remainingBytes, position);
                }
                else if (!block.IsEmpty)
                {
                    parser.Apply(block.Span);
                }
            }

            // TryGet sets position to default after the last segment; preserve input.End for callers
            return position.GetObject() is null ? input.End : position;
        }

        internal void EndOfStream()
        {
            if (TParser.ThrowOnPartialData && parser.RemainingBytes > 0)
                throw new EndOfStreamException();
        }
    }
}