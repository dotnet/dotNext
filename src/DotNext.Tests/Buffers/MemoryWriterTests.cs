using System.Buffers;
using System.Collections.Immutable;

namespace DotNext.Buffers;

using IO;

public sealed class MemoryWriterTests : Test
{
    private static void WriteReadUsingSpan(BufferWriter<byte> writer)
    {
        True(writer.WrittenMemory.IsEmpty);
        Equal(0, writer.WrittenCount);

        var span = writer.GetSpan(100);
        new byte[] { 10, 20, 30 }.AsSpan().CopyTo(span);
        writer.Advance(3);

        var result = writer.WrittenMemory.Span;
        Equal(3, writer.WrittenCount);
        Equal(3, result.Length);
        Equal(10, result[0]);
        Equal(20, result[1]);
        Equal(30, result[2]);

        span = writer.GetSpan(3);
        new byte[] { 40, 50, 60 }.AsSpan().CopyTo(span);
        writer.Advance(3);

        result = writer.WrittenMemory.Span;
        Equal(6, writer.WrittenCount);
        Equal(6, result.Length);
        Equal(10, result[0]);
        Equal(20, result[1]);
        Equal(30, result[2]);
        Equal(40, result[3]);
        Equal(50, result[4]);
        Equal(60, result[5]);
    }

    private static void WriteReadUsingMemory(BufferWriter<byte> writer)
    {
        True(writer.WrittenMemory.IsEmpty);
        Equal(0, writer.WrittenCount);

        var memory = writer.GetMemory(100);
        new byte[] { 10, 20, 30 }.AsMemory().CopyTo(memory);
        writer.Advance(3);

        var result = writer.WrittenMemory.Span;
        Equal(3, result.Length);
        Equal(3, writer.WrittenCount);
        Equal(10, result[0]);
        Equal(20, result[1]);
        Equal(30, result[2]);

        memory = writer.GetMemory(3);
        new byte[] { 40, 50, 60 }.AsMemory().CopyTo(memory);
        writer.Advance(3);

        result = writer.WrittenMemory.Span;
        Equal(6, writer.WrittenCount);
        Equal(6, result.Length);
        Equal(10, result[0]);
        Equal(20, result[1]);
        Equal(30, result[2]);
        Equal(40, result[3]);
        Equal(50, result[4]);
        Equal(60, result[5]);
    }

    [Fact]
    public static void PooledBufferWriterDefaultCapacity()
    {
        var allocator = MemoryPool<byte>.Shared.ToAllocator();
        using (var writer = new PoolingBufferWriter<byte>(allocator))
            WriteReadUsingSpan(writer);
        using (var writer = new PoolingBufferWriter<byte>(allocator))
            WriteReadUsingMemory(writer);
    }

    [Fact]
    public static void PooledBufferWriterWithCapacity()
    {
        var allocator = MemoryPool<byte>.Shared.ToAllocator();
        Throws<ArgumentOutOfRangeException>(new Action(() => new PoolingBufferWriter<byte> { Capacity = -1 }));
        using (var writer = new PoolingBufferWriter<byte>(allocator) { Capacity = 30 })
            WriteReadUsingSpan(writer);
        using (var writer = new PoolingBufferWriter<byte>(allocator) { Capacity = 20 })
            WriteReadUsingMemory(writer);
    }

    [Fact]
    public static void PooledArrayBufferWriterDefaultCapacity()
    {
        using (var writer = new PoolingArrayBufferWriter<byte>())
            WriteReadUsingSpan(writer);
        using (var writer = new PoolingArrayBufferWriter<byte>())
            WriteReadUsingMemory(writer);
    }

    [Fact]
    public static void PooledArrayBufferWriterWithCapacity()
    {
        Throws<ArgumentOutOfRangeException>(new Action(() => new PoolingArrayBufferWriter<byte> { Capacity = -1 }));
        using (var writer = new PoolingArrayBufferWriter<byte> { Capacity = 30 })
            WriteReadUsingSpan(writer);
        using (var writer = new PoolingArrayBufferWriter<byte> { Capacity = 20 })
            WriteReadUsingMemory(writer);
    }

    [Fact]
    public static void ReadWriteUsingArray()
    {
        using var writer = new PoolingArrayBufferWriter<byte> { Capacity = 25 };
        True(writer.Capacity >= 25);
        Equal(0, writer.WrittenArray.Count);
        Equal(0, writer.WrittenCount);

        var memory = writer.GetArray(100);
        new ArraySegment<byte>(new byte[] { 10, 20, 30 }).CopyTo(memory);
        writer.Advance(3);

        var result = writer.WrittenArray;
        Equal(3, result.Count);
        Equal(3, writer.WrittenCount);
        Equal(10, result[0]);
        Equal(20, result[1]);
        Equal(30, result[2]);
        Equal(10, writer[0]);
        Equal(20, writer[1]);
        Equal(30, writer[2]);

        memory = writer.GetArray(3);
        new ArraySegment<byte>(new byte[] { 40, 50, 60 }).CopyTo(memory);
        writer.Advance(3);

        result = writer.WrittenArray;
        Equal(6, writer.WrittenCount);
        Equal(6, result.Count);
        Equal(10, result[0]);
        Equal(20, result[1]);
        Equal(30, result[2]);
        Equal(40, result[3]);
        Equal(50, result[4]);
        Equal(60, result[5]);
    }

    [Fact]
    public static async Task StressTest()
    {
        var dict = new Dictionary<string, string>
            {
                {"Key1", "Value1"},
                {"Key2", "Value2"}
            };

        Memory<byte> buffer = new byte[16];
        using var writer = new PoolingArrayBufferWriter<byte>();

        // serialize dictionary to memory
        await using (var output = Stream.CreateWritable(writer, flush: null, flushAsync: null))
        {
            await DictionarySerializer.SerializeAsync(dict, output, buffer);
        }

        // deserialize from memory
        await using (var input = Stream.Create(writer.WrittenArray))
        {
            Equal(dict, await DictionarySerializer.DeserializeAsync(input, buffer));
        }
    }

    [Fact]
    public static void ReuseArrayWriter()
    {
        using var writer = new PoolingArrayBufferWriter<byte>();
        var span = writer.GetSpan(10);
        span[0] = 20;
        span[9] = 30;
        writer.Advance(10);
        writer.Clear(true);

        span = writer.GetSpan(10);
        span[0] = 40;
        span[9] = 50;
        writer.Advance(10);

        Equal(40, writer.WrittenMemory.Span[0]);
        Equal(50, writer.WrittenMemory.Span[9]);
    }

    [Fact]
    public static void ReuseMemoryWriter()
    {
        using var writer = new PoolingBufferWriter<byte>(MemoryPool<byte>.Shared.ToAllocator());
        Equal(0, writer.Capacity);
        var span = writer.GetSpan(10);
        span[0] = 20;
        span[9] = 30;
        writer.Advance(10);
        writer.Clear(true);

        span = writer.GetSpan(10);
        span[0] = 40;
        span[9] = 50;
        writer.Advance(10);

        Equal(40, writer.WrittenMemory.Span[0]);
        Equal(50, writer.WrittenMemory.Span[9]);
        Equal(40, writer[0]);
        Equal(50, writer[9]);
    }

    [Fact]
    public static void WriterAsReadOnlyCollection()
    {
        using var writer = new PoolingArrayBufferWriter<int>();
        IReadOnlyList<int> collection = writer;
        Empty(collection);

        writer.Add(42);
        Equal(1, writer.WrittenCount);
        Single(collection);
        Equal(42, collection[0]);
        Throws<IndexOutOfRangeException>(() => collection[1]);
        Equal(42, Single(collection));

        writer.AddAll([43, 44]);
        Equal(3, writer.WrittenCount);
        Equal(3, collection.Count);
        Equal(42, collection[0]);
        Equal(43, collection[1]);
        Equal(44, collection[2]);
        Throws<IndexOutOfRangeException>(() => collection[3]);
        Equal(3, Enumerable.Count(collection));
        Equal<int>([42, 43, 44], collection);
    }

    [Fact]
    public static void WriterAsList()
    {
        using var writer = new PoolingArrayBufferWriter<int>();
        IList<int> list = writer;
        False(list.IsReadOnly);
        Empty(writer);
        True(list.IndexOf(0) < 0);
        False(list.Contains(0));
        False(list.Remove(0));
        Throws<ArgumentOutOfRangeException>(() => list.RemoveAt(0));

        list.Add(42);
        Equal(1, writer.WrittenCount);
        Equal(42, Single(list));
        True(list.Contains(42));
        False(list.Contains(0));
        Equal(0, list.IndexOf(42));
        Throws<ArgumentOutOfRangeException>(() => list[1]);
        Equal(42, Single(list));
        list[0] = 10;
        Equal(10, writer.WrittenArray[0]);

        list.Insert(0, 42);
        Equal(2, writer.WrittenCount);
        Equal(2, list.Count);
        True(list.Contains(10));
        True(list.Contains(42));
        Equal(0, list.IndexOf(42));
        Equal(1, list.IndexOf(10));
        Equal(42, list[0]);
        Equal(10, list[1]);

        list.RemoveAt(0);
        Equal(1, writer.WrittenCount);
        Equal(10, Single(list));
        True(list.Contains(10));
        False(list.Contains(42));

        True(list.Remove(10));
        Empty(list);
        Throws<ArgumentOutOfRangeException>(() => list.Insert(1, 56));

        list.Insert(0, 56);
        Equal(1, writer.WrittenCount);
        Equal(56, Single(list));

        //check insertion with overflow
        for (var i = writer.Capacity; i > 0; i--)
        {
            list.Insert(0, i + 100);
        }
    }

    [Fact]
    public static void Insertion()
    {
        Span<byte> block = [10, 20, 30];
        using var writer = new PoolingArrayBufferWriter<byte>();

        writer.Insert(0, block);
        Equal(3, writer.WrittenCount);
        Equal(10, writer[0]);
        Equal(20, writer[1]);
        Equal(30, writer[2]);

        block[0] = 40;
        block[1] = 50;
        block[2] = 60;
        writer.Insert(3, block);
        Equal(6, writer.WrittenCount);
        Equal(10, writer[0]);
        Equal(20, writer[1]);
        Equal(30, writer[2]);
        Equal(40, writer[3]);
        Equal(50, writer[4]);
        Equal(60, writer[5]);

        writer.Clear(true);
        var random = RandomBytes(writer.FreeCapacity);
        writer.Write(random);
        Equal(0, writer.FreeCapacity);

        block[0] = 100;
        block[1] = 110;
        block[2] = 120;

        writer.Insert(writer.WrittenCount - 1, block);
        Equal(random[..^1], writer.WrittenMemory.Span.Slice(0, random.Length - 1));
        Equal(block, writer.WrittenMemory.Span.Slice(random.Length - 1, 3));
    }

    [Fact]
    public static void Overwrite()
    {
        Span<byte> block = [10, 20, 30];
        using var writer = new PoolingArrayBufferWriter<byte>();

        writer.Overwrite(0, block);
        Equal(3, writer.WrittenCount);
        Equal(10, writer[0]);
        Equal(20, writer[1]);
        Equal(30, writer[2]);

        writer.Clear(true);
        var random = RandomBytes(writer.FreeCapacity);
        writer.Write(random);
        Equal(0, writer.FreeCapacity);
        var random2 = RandomBytes(random.Length + 1);
        writer.Overwrite(1, random2);
        Equal(random[0], writer[0]);
        Equal(random2, writer.WrittenMemory.Span.Slice(1));
    }

    [Fact]
    public static void RemoveTailElements()
    {
        using var writer = new PoolingArrayBufferWriter<string>()
            {
                "a",
                "b",
                "c",
            };

        writer.RemoveLast(2);
        Equal(1, writer.WrittenCount);
        Equal("a", writer[0]);
        writer.RemoveLast(1);
        Equal(0, writer.WrittenCount);
        Throws<ArgumentOutOfRangeException>(() => writer.RemoveLast(-1));
    }

    [Fact]
    public static void RemoveHeadElements()
    {
        using var writer = new PoolingArrayBufferWriter<string>()
            {
                "a",
                "b",
                "c",
            };

        writer.RemoveFirst(2);
        Equal(1, writer.WrittenCount);
        Equal("c", writer[0]);
        writer.RemoveFirst(1);
        Equal(0, writer.WrittenCount);
        Throws<ArgumentOutOfRangeException>(() => writer.RemoveFirst(-1));
    }

    [Theory]
    [MemberData(nameof(CollectionsToAdd))]
    public static void AddAll(ICollection<int> items)
    {
        using (var writer = new PoolingBufferWriter<int>())
        {
            AddElements(writer, items);
        }

        using (var writer = new PoolingArrayBufferWriter<int>())
        {
            AddElements(writer, items);
        }
        
        static void AddElements(BufferWriter<int> writer, ICollection<int> items)
        {
            writer.AddAll(items);
            Equal(writer, items);
        }
    }

    public static TheoryData<ICollection<int>> CollectionsToAdd =>
    [
        ImmutableArray<int>.Empty,
        new[] { 1, 2, 3 },
        new List<int> { 1, 2, 3 },
        new ArraySegment<int>([1, 2, 3]),
        ImmutableList.Create(1, 2, 3)
    ];

    [Fact]
    public static void InsertAtEndAndRemoveLastOnExactPool()
    {
        var pool = new ExactArrayPool<int>();
        using var writer = new PoolingArrayBufferWriter<int>(pool) { Capacity = 4 };
        writer.Write([1, 2]);

        // In-place insert at end filling buffer to exact capacity
        writer.Insert(2, [3, 4]);
        Equal([1, 2, 3, 4], writer.WrittenMemory.Span);

        // Overflow insert at end when position == buffer.Length
        writer.Insert(4, [5, 6]);
        Equal([1, 2, 3, 4, 5, 6], writer.WrittenMemory.Span);

        // RemoveAt last element when position == buffer.Length (for exact pool)
        var exactWriter = new PoolingArrayBufferWriter<int>(pool) { Capacity = 1 };
        using (exactWriter)
        {
            exactWriter.Add(42);
            IList<int> list = exactWriter;
            list.RemoveAt(0);
            Equal(0, exactWriter.WrittenCount);
        }
    }

    [Fact]
    public static void InsertMiddleOverflowPreservesTail()
    {
        var pool = new ExactArrayPool<int>();
        using var writer = new PoolingArrayBufferWriter<int>(pool) { Capacity = 4 };
        writer.Write([1, 4]);
        writer.Insert(1, [2, 3, 99]);
        Equal([1, 2, 3, 99, 4], writer.WrittenMemory.Span);
    }

    [Fact]
    public static void OverwriteEdgeCases()
    {
        var pool = new ExactArrayPool<string>();
        using var writer = new PoolingArrayBufferWriter<string>(pool);
        writer.Overwrite(0);
        Equal(0, writer.Capacity);

        writer.Write(["a", "b", "c", "d"]);
        writer.Overwrite(1, ["x"]);
        Equal(["a", "x"], writer.WrittenMemory.Span);
        writer.WrittenCount = 4;
        Null(writer[2]);
        Null(writer[3]);
    }

    [Fact]
    public static void RemoveFirstClearsTailReferences()
    {
        using var writer = new PoolingArrayBufferWriter<string> { "a", "b", "c" };
        writer.RemoveFirst(1);
        Equal(["b", "c"], writer.WrittenMemory.Span);
        writer.WrittenCount = 3;
        Null(writer[2]);
    }

    [Fact]
    public static void RewindAndWrittenCountClearReferencesAndCheckDisposed()
    {
        TestWriter(new PoolingBufferWriter<string>());
        TestWriter(new PoolingArrayBufferWriter<string>());

        static void TestWriter(BufferWriter<string> writer)
        {
            using (writer)
            {
                writer.Add("1");
                writer.Add("2");
                writer.Add("3");

                writer.Rewind(1);
                writer.WrittenCount = 3;
                Equal("1", writer.WrittenMemory.Span[0]);
                Equal("2", writer.WrittenMemory.Span[1]);
                Null(writer.WrittenMemory.Span[2]);

                writer.WrittenCount = 1;
                writer.WrittenCount = 3;
                Equal("1", writer.WrittenMemory.Span[0]);
                Null(writer.WrittenMemory.Span[1]);
                Null(writer.WrittenMemory.Span[2]);
            }

            Throws<ObjectDisposedException>(() => writer.WrittenCount = 0);
            Throws<ObjectDisposedException>(() => writer.AddAll([]));
        }
    }

    [Fact]
    public static void AddAllNullThrows()
    {
        using var poolingWriter = new PoolingBufferWriter<int>();
        Throws<ArgumentNullException>(() => poolingWriter.AddAll(null!));

        using var arrayWriter = new PoolingArrayBufferWriter<int>();
        Throws<ArgumentNullException>(() => arrayWriter.AddAll(null!));
    }

    private sealed class ExactArrayPool<T> : ArrayPool<T>
    {
        public override T[] Rent(int minimumLength) => minimumLength is 0 ? [] : new T[minimumLength];

        public override void Return(T[] array, bool clearArray = false)
        {
            if (clearArray)
                Array.Clear(array);
        }
    }
}