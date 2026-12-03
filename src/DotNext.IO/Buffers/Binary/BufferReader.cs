using System.Buffers;

namespace DotNext.Buffers.Binary;

internal static class BufferReader
{
    extension<TParser>(ref TParser parser) where TParser : struct, IBufferReader, allows ref struct
    {
        internal SequencePosition Append(in ReadOnlySequence<byte> input)
        {
            var position = input.Start;
            for (int remainingBytes; (remainingBytes = parser.RemainingBytes) > 0;)
            {
                var next = position;
                if (!input.TryGet(ref next, out var block, advance: true))
                    break;

                if (!block.IsEmpty)
                {
                    if (block.Length > remainingBytes)
                    {
                        parser.Apply(block.Span.Slice(0, remainingBytes));
                        position = input.GetPosition(remainingBytes, position);
                        continue;
                    }

                    parser.Apply(block.Span);
                }

                // TryGet sets next to default after the last segment; preserve input.End for callers
                if (next.GetObject() is null)
                {
                    position = input.End;
                    break;
                }

                position = next;
            }

            return position;
        }

        internal void EndOfStream()
        {
            if (TParser.ThrowOnPartialData && parser.RemainingBytes > 0)
                throw new EndOfStreamException();
        }
    }
}