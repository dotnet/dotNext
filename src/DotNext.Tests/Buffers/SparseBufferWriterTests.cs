using System.Buffers;
using DotNext.IO;

namespace DotNext.Buffers;

public sealed class SparseBufferWriterTests : Test
{
    [Theory]
    [InlineData(false, SparseBufferGrowth.None)]
    [InlineData(true, SparseBufferGrowth.None)]
    [InlineData(false, SparseBufferGrowth.Linear)]
    [InlineData(true, SparseBufferGrowth.Linear)]
    [InlineData(false, SparseBufferGrowth.Exponential)]
    [InlineData(true, SparseBufferGrowth.Exponential)]
    public static void WriteSequence(bool copyMemory, SparseBufferGrowth growth)
    {
        using var writer = new SparseBufferWriter<byte>(128, growth);
        var sequence = ToReadOnlySequence(new ReadOnlyMemory<byte>(RandomBytes(5000)), 1000);
        writer.Write(in sequence, copyMemory);
        True(sequence.SequenceEqual(writer.Concat()));
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(10_000)]
    [InlineData(100_000)]
    public static void StressTest(int totalSize)
    {
        using var writer = new SparseBufferWriter<byte>();
        using var output = Stream.CreateWritable(writer, flush: null, flushAsync: null);
        var data = RandomBytes(2048);
        for (int remaining = totalSize, take; remaining > 0; remaining -= take)
        {
            take = int.Min(remaining, data.Length);
            output.Write(data, 0, take);
            remaining -= take;
        }
    }

    [Fact]
    public static void ExtractSingleSegment()
    {
        using var writer = new SparseBufferWriter<int>();
        True(writer.IsSingleSegment);
        True(writer.TryGetWrittenContent(out var segment));
        True(segment.IsEmpty);

        writer.Add(10);
        True(writer.IsSingleSegment);
        True(writer.TryGetWrittenContent(out segment));
        Equal(10, segment.Span[0]);
    }

    [Fact]
    public static void ReadFromStart()
    {
        using var writer = new SparseBufferWriter<int>(chunkSize: 16);
        var current = writer.End;
        writer.Write(Enumerable.Range(0, 16).ToArray());

        Equal(Enumerable.Range(0, 16), writer.Read(ref current, 16L).ToArray());
    }

    [Fact]
    public static void ReadLastElements()
    {
        using var writer = new SparseBufferWriter<int>(chunkSize: 16);
        writer.Write(new int[3]);

        var current = writer.End;
        writer.Write(Enumerable.Range(0, 16).ToArray());
        writer.Write(Enumerable.Range(16, 16).ToArray());

        Equal(Enumerable.Range(0, 32), writer.Read(ref current, 32L).ToArray());
    }

    [Fact]
    public static void CopyChunks()
    {
        using var writer = new SparseBufferWriter<int>(chunkSize: 16);
        writer.Write(Enumerable.Range(0, 16).ToArray());
        writer.Write(Enumerable.Range(16, 16).ToArray());

        var position = default(SequencePosition);
        var buffer = new int[16];
        Equal(buffer.Length, writer.CopyTo(buffer, ref position));
        Equal(Enumerable.Range(0, 16), buffer);

        Equal(buffer.Length, writer.CopyTo(buffer, ref position));
        Equal(Enumerable.Range(16, 16), buffer);

        Equal(0, writer.CopyTo(buffer, ref position));
    }

    [Fact]
    public static void CopyToBuffer()
    {
        using var writer = new SparseBufferWriter<int>(chunkSize: 16);
        writer.Write(Enumerable.Range(0, 16).ToArray());
        writer.Write(Enumerable.Range(16, 16).ToArray());

        var buffer = new ArrayBufferWriter<int>();
        writer.CopyTo(Write, buffer);

        True(writer.Concat().SequenceEqual(buffer.WrittenSpan));

        static void Write(ReadOnlySpan<int> span, ArrayBufferWriter<int> buffer)
            => buffer.Write(span);
    }

    [Fact]
    public static void CopyChunksToStream()
    {
        using var writer = new SparseBufferWriter<byte>(chunkSize: 16);
        writer.Write([0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15]);

        var middle = writer.End;
        writer.Write([16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31]);

        using var dest = new MemoryStream(capacity: 32);
        writer.CopyTo<StreamConsumer>(dest, default);
        Equal<byte>([0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31],
            dest.ToArray());

        dest.Position = 0L;
        dest.SetLength(0L);
        Equal(2L, writer.CopyTo<StreamConsumer>(dest, ref middle, 2L));
        Equal<byte>([16, 17], dest.ToArray());
    }

    [Fact]
    public static void EnumerateSegments()
    {
        using var writer = new SparseBufferWriter<int>(chunkSize: 16);
        for (var i = 0; i < 32; i++)
            writer.Add(i);

        Collection(
            writer,
            static block => Equal(Enumerable.Range(0, 16).ToArray(), block),
            static block => Equal(Enumerable.Range(16, 16), block.ToArray()));
    }

    [Fact]
    public static void Navigation()
    {
        using var writer = new SparseBufferWriter<int>(chunkSize: 16);
        writer.Write(Enumerable.Range(0, 16).ToArray());
        writer.Write(Enumerable.Range(16, 16).ToArray());

        var buffer = new int[14];
        var position = writer.GetPosition(3L);
        Equal(buffer.Length, writer.CopyTo(buffer, ref position));
        Equal(Enumerable.Range(3, 14), buffer);

        position = writer.GetPosition(3L, position);
        Equal(12, writer.CopyTo(buffer, ref position));
        Equal(Enumerable.Range(20, 12), buffer.Take(12));
    }

    [Fact]
    public static void BuildString()
    {
        using var writer = new SparseBufferWriter<char>();
        writer.Write("Hello, ".AsMemory(), copyMemory: false);
        writer.Write("world!".AsMemory(), copyMemory: false);

        Equal("Hello, world!", writer.ToString());
    }

    [Fact]
    public static void ImportAndGetMemory()
    {
        const string input = "Hello, world!";
        using var writer = new SparseBufferWriter<char>();
        writer.Write(input.AsMemory(), copyMemory: false);
        var memory = writer.As<IBufferWriter<char>>().GetMemory(sizeHint: 0);
        False(memory.IsEmpty);
        Equal(input.Length, writer.WrittenCount);
    }

    [Fact]
    public static void ImportAndWrite()
    {
        const string input = "Hello, world!";
        using var writer = new SparseBufferWriter<char>();
        writer.Write(input.AsMemory(), copyMemory: false);
        writer.Add(' ');
        Equal(input.Length + 1, writer.WrittenCount);
    }

    [Fact]
    public static void GetPositionWithinSameChunkAndErrors()
    {
        using var writer = new SparseBufferWriter<int>(chunkSize: 16);
        writer.Write(Enumerable.Range(0, 16).ToArray());

        var p1 = writer.GetPosition(2L);
        var p2 = writer.GetPosition(3L, p1);
        var buffer = new int[11];
        Equal(11, writer.CopyTo(buffer, ref p2));
        Equal(Enumerable.Range(5, 11), buffer);

        Throws<ArgumentOutOfRangeException>(() => writer.GetPosition(-1L));

        var stale = writer.GetPosition(5L);
        writer.Clear();
        Throws<ArgumentOutOfRangeException>(() => writer.GetPosition(1L, stale));
    }

    [Fact]
    public static void ToStringAfterDispose()
    {
        var writer = new SparseBufferWriter<char>(chunkSize: 16);
        writer.Write("Hello");
        Equal("Hello", writer.ToString());

        writer.Dispose();
        Equal(string.Empty, writer.ToString());
    }

    [Fact]
    public static void ClearResetsGrowth()
    {
        using var writer = new SparseBufferWriter<byte>(chunkSize: 8, SparseBufferGrowth.Exponential, MemoryAllocator<byte>.Array);
        writer.Write(new byte[8 + 16 + 32]);
        Equal([8, 16, 32], writer.Select(static s => s.Length));

        writer.Clear();
        writer.Write(new byte[8 + 16]);
        Equal([8, 16], writer.Select(static s => s.Length));
    }

    [Fact]
    public static void AdvanceNegativeCountThrows()
    {
        using var writer = new SparseBufferWriter<byte>(chunkSize: 16);
        var bw = writer.As<IBufferWriter<byte>>();
        bw.GetSpan(4);
        bw.Advance(4);

        Throws<ArgumentOutOfRangeException>(() => bw.Advance(-1));
        Equal(4, writer.WrittenCount);
    }

    [Fact]
    public static void EmptyWritesAndDisposedChecks()
    {
        Throws<ArgumentNullException>(() => new SparseBufferWriter<byte>(null!));

        var writer = new SparseBufferWriter<byte>(chunkSize: 16, allocator: MemoryAllocator<byte>.Array);
        writer.Write(ReadOnlySpan<byte>.Empty);
        Empty(writer);

        var bw = writer.As<IBufferWriter<byte>>();
        var span = bw.GetSpan(4);
        Equal(16, span.Length);

        writer.Write(new byte[] { 1, 2, 3 }.AsMemory(), copyMemory: false);
        using (var stream = StreamSource.Create(writer, writable: false))
        {
            var readBuf = new byte[4];
            Equal(3, stream.Read(readBuf));
            Equal([1, 2, 3], readBuf.AsSpan(0, 3).ToArray());
        }

        writer.Dispose();
        Throws<ObjectDisposedException>(() => writer.Write(ReadOnlySequence<byte>.Empty));
    }
}