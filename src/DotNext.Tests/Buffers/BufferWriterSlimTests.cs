using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using static System.Globalization.CultureInfo;

namespace DotNext.Buffers;

using Binary;
using Text;
using IO;
using static DotNext.Text.EncodingExtensions;

public sealed class BufferWriterSlimTests : Test
{
    [Fact]
    public static void GrowableBuffer()
    {
        using var builder = new BufferWriterSlim<int>(stackalloc int[2]);
        False(builder.IsBounded);
        Equal(0, builder.WrittenCount);
        Equal(2, builder.Capacity);
        Equal(2, builder.FreeCapacity);

        builder.Write([10, 20]);
        Equal(2, builder.WrittenCount);
        Equal(2, builder.Capacity);
        Equal(0, builder.FreeCapacity);

        Equal(10, builder[0]);
        Equal(20, builder[1]);

        builder.Write([30, 40]);
        Equal(4, builder.WrittenCount);
        True(builder.Capacity >= 2);
        Equal(30, builder[2]);
        Equal(40, builder[3]);
        Span<int> result = stackalloc int[5];
        var writtenCount = builder.WrittenSpan >>> result;
        Equal(4, writtenCount);
        Equal([10, 20, 30, 40, 0], result);

        builder.Clear(true);
        Equal(0, builder.WrittenCount);
        builder.Write([50, 60, 70, 80]);
        Equal(4, builder.WrittenCount);
        True(builder.Capacity >= 2);
        Equal(50, builder[0]);
        Equal(60, builder[1]);
        Equal(70, builder[2]);
        Equal(80, builder[3]);

        builder.Clear();
        Equal(0, builder.WrittenCount);
        builder.Write([10, 20, 30, 40]);
        Equal(4, builder.WrittenCount);
        True(builder.Capacity >= 2);
        Equal(10, builder[0]);
        Equal(20, builder[1]);
        Equal(30, builder[2]);
        Equal(40, builder[3]);
    }

    [Fact]
    public static void EmptyBuilder()
    {
        using var builder = new BufferWriterSlim<int>();
        Equal(0, builder.Capacity);
        builder.Add() = 10;
        Equal(1, builder.WrittenCount);
        Equal(10, builder[0]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    [InlineData(64)]
    public static void MutableOnStackWriter(int initialBufferSize)
    {
        var writer = new BufferWriterSlim<char>(initialBufferSize > 0 ? stackalloc char[initialBufferSize] : Span<char>.Empty);
        try
        {
            writer.Write("Hello, world");
            writer.Add('!');
            writer.WriteLine("!!");
            writer.Format(42, provider: InvariantCulture);
            writer.Format(56U, provider: InvariantCulture);
            writer.Format<byte>(10, provider: InvariantCulture);
            writer.Format<sbyte>(22, provider: InvariantCulture);
            writer.Format<short>(88, provider: InvariantCulture);
            writer.Format<ushort>(99, provider: InvariantCulture);
            writer.Format(77L, provider: InvariantCulture);
            writer.Format(66UL, provider: InvariantCulture);

            var guid = Guid.NewGuid();
            writer.Format(guid, provider: InvariantCulture);

            var dt = DateTime.Now;
            writer.Format(dt, provider: InvariantCulture);

            var dto = DateTimeOffset.Now;
            writer.Format(dto, provider: InvariantCulture);

            writer.Format(42.5M, provider: InvariantCulture);
            writer.Format(32.2F, provider: InvariantCulture);
            writer.Format(56.6D, provider: InvariantCulture);

            Equal("Hello, world!!!" + Environment.NewLine + "4256102288997766" + guid + dt.ToString(InvariantCulture) + dto.ToString(InvariantCulture) + "42.532.256.6", writer.ToString());
        }
        finally
        {
            writer.Dispose();
        }
    }

    [Fact]
    public static void ReadWritePrimitives()
    {
        var builder = new BufferWriterSlim<byte>(stackalloc byte[512]);
        try
        {
            builder.WriteLittleEndian(short.MinValue);
            builder.WriteBigEndian(short.MaxValue);
            builder.WriteLittleEndian<ushort>(42);
            builder.WriteBigEndian(ushort.MaxValue);
            builder.WriteLittleEndian(int.MaxValue);
            builder.WriteBigEndian(int.MinValue);
            builder.WriteLittleEndian(42U);
            builder.WriteBigEndian(uint.MaxValue);
            builder.WriteLittleEndian(long.MaxValue);
            builder.WriteBigEndian(long.MinValue);
            builder.WriteLittleEndian(42UL);
            builder.WriteBigEndian(ulong.MaxValue);

            var reader = new SpanReader<byte>(builder.WrittenSpan);
            Equal(short.MinValue, reader.ReadLittleEndian<short>());
            Equal(short.MaxValue, reader.ReadBigEndian<short>());
            Equal(42, reader.ReadLittleEndian<ushort>());
            Equal(ushort.MaxValue, reader.ReadBigEndian<ushort>());
            Equal(int.MaxValue, reader.ReadLittleEndian<int>());
            Equal(int.MinValue, reader.ReadBigEndian<int>());
            Equal(42U, reader.ReadLittleEndian<uint>());
            Equal(uint.MaxValue, reader.ReadBigEndian<uint>());
            Equal(long.MaxValue, reader.ReadLittleEndian<long>());
            Equal(long.MinValue, reader.ReadBigEndian<long>());
            Equal(42UL, reader.ReadLittleEndian<ulong>());
            Equal(ulong.MaxValue, reader.ReadBigEndian<ulong>());
        }
        finally
        {
            builder.Dispose();
        }
    }

    [Fact]
    public static void EscapeBuffer()
    {
        using var buffer = new BufferWriterSlim<int>(stackalloc int[2]);
        buffer.Add(10);
        buffer.Add(20);
        False(buffer.TryDetachBuffer(out var owner));

        buffer.Add(30);
        True(buffer.TryDetachBuffer(out owner));
        Equal(0, buffer.WrittenCount);
        Equal(10, owner[0]);
        Equal(20, owner[1]);
        Equal(30, owner[2]);
        Equal(3, owner.Length);
        owner.Dispose();
    }

    [Fact]
    public static void DetachOrCopyBuffer()
    {
        using var writer = new BufferWriterSlim<int>(stackalloc int[2]);
        writer.Add(10);
        writer.Add(20);

        using (var buffer = writer.DetachOrCopyBuffer())
        {
            Equal([10, 20], buffer.Span);
        }
        
        True(writer.WrittenCount is 0);
        
        // overflow
        writer.Add(10);
        writer.Add(20);
        writer.Add(30);
        
        using (var buffer = writer.DetachOrCopyBuffer())
        {
            Equal([10, 20, 30], buffer.Span);
        }
    }

    [Fact]
    public static void FormatValues()
    {
        var writer = new BufferWriterSlim<char>(stackalloc char[64]);
        try
        {
            const string expectedString = "Hello, world!";
            Equal(expectedString.Length, writer.Format(expectedString));
            Equal(expectedString, writer.ToString());
            writer.Clear();

            Equal(2, writer.Format(56));
            Equal("56", writer.ToString());
        }
        finally
        {
            writer.Dispose();
        }
    }

    [Fact]
    public static void Concatenation()
    {
        var writer = new BufferWriterSlim<char>(stackalloc char[32]);
        try
        {
            writer.Concat();
            Empty(writer.ToString());

            writer.Concat("Hello, world!");
            Equal("Hello, world!", writer.ToString());
            writer.Clear(reuseBuffer: true);

            writer.Concat("Hello, ", "world!");
            Equal("Hello, world!", writer.ToString());
        }
        finally
        {
            writer.Dispose();
        }
    }

    [Fact]
    public static void StackBehavior()
    {
        var writer = new BufferWriterSlim<int>(stackalloc int[4]);
        False(writer.TryPeek(out var item));
        False(writer.TryPop(out item));

        writer.Add(42);
        True(writer.TryPeek(out item));
        Equal(42, item);
        True(writer.TryPeek(out item));
        Equal(42, item);

        True(writer.TryPop(out item));
        Equal(42, item);
        False(writer.TryPop(out item));

        writer.Dispose();
    }

    [Fact]
    public static void RemoveMultipleElements()
    {
        Span<int> buffer = stackalloc int[4];
        var writer = new BufferWriterSlim<int>(stackalloc int[4]);

        False(writer.TryPop(buffer));
        True(writer.TryPop(Span<int>.Empty));

        writer.Write([10, 20, 30]);
        True(writer.TryPop(buffer.Slice(0, 2)));
        Equal(20, buffer[0]);
        Equal(30, buffer[1]);
        False(writer.TryPop(buffer));

        True(writer.TryPop(buffer.Slice(0, 1)));
        Equal(10, buffer[0]);
        Equal(0, writer.WrittenCount);
    }

    [Fact]
    public static void AdvanceRewind()
    {
        var buffer = new BufferWriterSlim<int>(stackalloc int[3]);

        var raised = false;
        try
        {
            buffer.Rewind(1);
        }
        catch (ArgumentOutOfRangeException)
        {
            raised = true;
        }

        True(raised);

        buffer.Add(42);
        Equal(1, buffer.WrittenCount);

        buffer.Rewind(1);
        Equal(0, buffer.WrittenCount);

        buffer.Advance(1);
        Equal(42, buffer[0]);
    }

    [Fact]
    public static void RewindClearBufferIfReferenceType()
    {
        var buffer = new InlineArray3<string>();
        var writer = new BufferWriterSlim<string>(buffer);

        writer.Add("1");
        writer.Add("2");
        writer.Add("3");

        writer.Rewind(count: 2);
        writer.WrittenCount = 3;
        Equal("1", writer[0]);
        Null(writer[1]);
        Null(writer[2]);
    }

    [Fact]
    public static void ChangeWrittenCount()
    {
        var buffer = new BufferWriterSlim<int>(stackalloc int[3]);

        var raised = false;
        try
        {
            buffer.WrittenCount = 4;
        }
        catch (ArgumentOutOfRangeException)
        {
            raised = true;
        }

        True(raised);

        buffer.Add(42);
        Equal(1, buffer.WrittenCount);

        buffer.WrittenCount = 0;
        Equal(0, buffer.WrittenCount);

        buffer.WrittenCount = 1;
        Equal(42, buffer[0]);
    }

    [Fact]
    public static void EncodeAsUtf8()
    {
        var writer = new BufferWriterSlim<byte>();
        writer.Format(42);
        Equal(2, writer.WrittenCount);
        Equal(42, int.Parse(writer.WrittenSpan));
    }

    [Fact]
    public static void Rendering()
    {
        var writer = new BufferWriterSlim<char>();
        writer.Format(CompositeFormat.Parse("{0}, {1}!"), ["Hello", "world"]);
        Equal("Hello, world!", writer.ToString());
    }

    [Fact]
    public static void WriteBlittable()
    {
        var writer = new BufferWriterSlim<byte>(stackalloc byte[16]);
        writer.Write<Blittable<int>>(new() { Value = 42 });

        var reader = new SpanReader<byte>(writer.WrittenSpan);
        Equal(42, reader.Read<Blittable<int>>().Value);
    }

    [Fact]
    public static void ReadWriteBigInteger()
    {
        var expected = (BigInteger)100500;
        var writer = new BufferWriterSlim<byte>(stackalloc byte[16]);
        Equal(3, writer.Write(expected));

        Equal(expected, new BigInteger(writer.WrittenSpan));
    }
    
    private static void EncodeDecode<T>(ReadOnlySpan<T> values)
        where T : struct, IBinaryInteger<T>
    {
        Span<byte> buffer = stackalloc byte[Leb128<T>.MaxSizeInBytes];
        var writer = new BufferWriterSlim<byte>(buffer);
        var reader = new SpanReader<byte>(buffer);

        foreach (var expected in values)
        {
            writer.Clear(reuseBuffer: true);
            reader.Reset();

            True(writer.WriteLeb128(expected) > 0);
            Equal(expected, reader.ReadLeb128<T>());
        }
    }
    
    [Fact]
    public static void EncodeDecodeInt32() => EncodeDecode([0, int.MaxValue, int.MinValue, 0x80, -1]);
    
    [Fact]
    public static void EncodeDecodeInt64() => EncodeDecode([0L, long.MaxValue, long.MinValue, 0x80L, -1L]);

    [Fact]
    public static void EncodeDecodeUInt32() => EncodeDecode([uint.MinValue, uint.MaxValue, 0x80U]);
    
    [InlineData(LengthFormat.BigEndian)]
    [InlineData(LengthFormat.LittleEndian)]
    [InlineData(LengthFormat.Compressed)]
    [Theory]
    public static void WriteLengthPrefixedBytes(LengthFormat format)
    {
        ReadOnlySpan<byte> expected = [1, 2, 3];

        var writer = new BufferWriterSlim<byte>();
        True(writer.Write(expected, format) > 0);

        using var buffer = writer.DetachOrCopyBuffer();
        var reader = new SequenceReader(buffer.Memory);
        using var actual = reader.ReadBlock(format, allocator: null);
        Equal(expected, actual.Span);
    }
    
    [Theory]
    [InlineData("UTF-8", null)]
    [InlineData("UTF-8", LengthFormat.LittleEndian)]
    [InlineData("UTF-8", LengthFormat.BigEndian)]
    [InlineData("UTF-8", LengthFormat.Compressed)]
    [InlineData("UTF-16LE", null)]
    [InlineData("UTF-16LE", LengthFormat.LittleEndian)]
    [InlineData("UTF-16LE", LengthFormat.BigEndian)]
    [InlineData("UTF-16LE", LengthFormat.Compressed)]
    [InlineData("UTF-16BE", null)]
    [InlineData("UTF-16BE", LengthFormat.LittleEndian)]
    [InlineData("UTF-16BE", LengthFormat.BigEndian)]
    [InlineData("UTF-16BE", LengthFormat.Compressed)]
    [InlineData("UTF-32LE", null)]
    [InlineData("UTF-32LE", LengthFormat.LittleEndian)]
    [InlineData("UTF-32LE", LengthFormat.BigEndian)]
    [InlineData("UTF-32LE", LengthFormat.Compressed)]
    [InlineData("UTF-32BE", null)]
    [InlineData("UTF-32BE", LengthFormat.LittleEndian)]
    [InlineData("UTF-32BE", LengthFormat.BigEndian)]
    [InlineData("UTF-32BE", LengthFormat.Compressed)]
    public static void EncodeDecodeString(string encodingName, LengthFormat? format)
    {
        var encoding = Encoding.GetEncoding(encodingName);
        const string expected = "Hello, world!&*(@&*(fghjwgfwffgw Привет, мир!";
        var writer = new BufferWriterSlim<byte>();

        True(writer.Encode(expected, encoding, format) > 0);

        using var buffer = writer.DetachOrCopyBuffer();
        MemoryOwner<char> actual;
        if (format.HasValue)
        {
            var reader = new SequenceReader(buffer.Memory);
            actual = reader.Decode(encoding, format.GetValueOrDefault());
            Equal(expected, actual.Span);
        }
        else
        {
            actual = encoding.GetChars(buffer.Span);
        }

        using (actual)
        {
            Equal(expected, actual.Span);
        }
    }

    public static TheoryData<IEnumerable<char>, int> AddTestData => new()
    {
        { new List<char>(['a', 'b']), 0 },
        { new List<char>(['a', 'b']), 2 },
        { new[] { 'a', 'b' }, 0 },
        { new[] { 'a', 'b' }, 2 },
        { "ab", 0 },
        { "ab", 2 },
        { ImmutableList.Create('a', 'b'), 0 },
        { ImmutableList.Create('a', 'b'), 2 },
        { ImmutableList<char>.Empty, 0 },
    };

    [Theory]
    [MemberData(nameof(AddTestData))]
    public static void AddCollectionToWriter(IEnumerable<char> collection, int initialBufferSize)
    {
        var writer = new BufferWriterSlim<char>(stackalloc char[initialBufferSize], MemoryAllocator<char>.Array);
        try
        {
            writer.AddAll(collection);

            var i = 0;
            foreach (var item in collection)
            {
                Equal(item, writer.WrittenSpan[i++]);
            }
        }
        finally
        {
            writer.Dispose();
        }
    }

    [Fact]
    public static void SizeLimitWithStackBuffer()
    {
        const int maxSize = 4;
        var writer = new BufferWriterSlim<byte>(stackalloc byte[maxSize]) { IsBounded = true };
        True(writer.IsBounded);
        writer.Write(RandomBytes(maxSize));

        var exceptionThrown = false;
        try
        {
            writer.GetSpan();
        }
        catch (BufferSizeLimitExceededException)
        {
            exceptionThrown = true;
        }
        
        True(exceptionThrown);
    }

    [Fact]
    public static void SizeLimitWithPoolingBuffer()
    {
        var writer = new BufferWriterSlim<byte>(initialCapacity: 4) { IsBounded = true };
        True(writer.IsBounded);
        writer.Write(RandomBytes(writer.FreeCapacity));
        
        var exceptionThrown = false;
        try
        {
            writer.GetSpan();
        }
        catch (BufferSizeLimitExceededException)
        {
            exceptionThrown = true;
        }
        finally
        {
            writer.Dispose();
        }
        
        True(exceptionThrown);
    }

    [Fact]
    public static void DetachOrCopyEmptyBuffer()
    {
        var writer = new BufferWriterSlim<byte>(initialCapacity: 64);
        False(writer.Capacity is 0);
        
        using var owner = writer.DetachOrCopyBuffer();
        True(writer.Capacity is 0);
        True(owner.IsEmpty);
    }

    [Fact]
    public static void TryDetachEmptyInitialCapacityBuffer()
    {
        using var writer = new BufferWriterSlim<int>(initialCapacity: 64);
        False(writer.Capacity is 0);
        False(writer.TryDetachBuffer(out var owner));
        True(owner.IsEmpty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void CopyCollectionViaSpanOwnerTrimsLength(bool usePooledMemory)
    {
        IEnumerable<int> items = [10, 20, 30, 40, 50];
        using var owner = Collections.Generic.Collection.Copy(items, stackalloc int[2], usePooledMemory);
        Equal([10, 20, 30, 40, 50], owner.Span);
    }

    [Fact]
    public static void AdvanceOverflowThrows()
    {
        var writer = new BufferWriterSlim<byte>(stackalloc byte[8]);
        writer.Add(1);

        var thrown = false;
        try
        {
            writer.Advance(int.MaxValue);
        }
        catch (InvalidOperationException)
        {
            thrown = true;
        }

        True(thrown);
        Equal(1, writer.WrittenCount);
    }

    [Fact]
    public static void PopAndWrittenCountClearBufferIfReferenceType()
    {
        var buffer = new InlineArray3<string>();
        var writer = new BufferWriterSlim<string>(buffer);

        writer.Add("1");
        writer.Add("2");
        writer.Add("3");

        True(writer.TryPop(out var popped));
        Equal("3", popped);
        writer.WrittenCount = 3;
        Equal("1", writer[0]);
        Equal("2", writer[1]);
        Null(writer[2]);

        writer[2] = "3";
        Span<string> dest = new string[2];
        True(writer.TryPop(dest));
        Equal(["2", "3"], dest);
        writer.WrittenCount = 3;
        Equal("1", writer[0]);
        Null(writer[1]);
        Null(writer[2]);

        writer[1] = "2";
        writer.WrittenCount = 1;
        writer.WrittenCount = 3;
        Equal("1", writer[0]);
        Null(writer[1]);
        Null(writer[2]);
    }

    [Fact]
    public static async Task CopyToAsyncEmptyWriter()
    {
        await TestCopyToAsync(new BufferWriterSlim<int>());
        await TestCopyToAsync(new BufferWriterSlim<int>(0, MemoryAllocator<int>.ByteArrayPool));
        await TestCopyToAsync(new BufferWriterSlim<int>() { IsBounded = true });

        static ValueTask TestCopyToAsync<TWriter>(TWriter writer)
            where TWriter : IGrowableBuffer<int>, allows ref struct
        {
            try
            {
                var consumer = new EmptyMemoryConsumer();
                var task = writer.CopyToAsync(consumer, TestToken);
                True(task.IsCompletedSuccessfully);
                return task;
            }
            finally
            {
                writer.Dispose();
            }
        }
    }

    private sealed class EmptyMemoryConsumer : ISupplier<ReadOnlyMemory<int>, CancellationToken, ValueTask>
    {
        public ValueTask Invoke(ReadOnlyMemory<int> memory, CancellationToken token)
        {
            True(memory.IsEmpty);
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public static void AddEmptyReadOnlyCollectionToBoundedFullWriter()
    {
        var writer = new BufferWriterSlim<int>(stackalloc int[2]) { IsBounded = true };
        writer.Write([1, 2]);

        IReadOnlyCollection<int> empty = Array.AsReadOnly(Array.Empty<int>());
        writer.AddAll(empty);
        Equal([1, 2], writer.WrittenSpan);
    }

    [Fact]
    public static void AddAllFaultyEnumerablePreservesWrittenCount()
    {
        var buffer = new InlineArray4<string>();
        var writer = new BufferWriterSlim<string>(buffer);
        try
        {
            var thrown = false;
            try
            {
                writer.AddAll(new FaultyReadOnlyCollection());
            }
            catch (InvalidOperationException)
            {
                thrown = true;
            }

            True(thrown);
            Equal(["a", "b"], writer.WrittenSpan);
        }
        finally
        {
            writer.Dispose();
        }
    }

    private sealed class FaultyReadOnlyCollection : IReadOnlyCollection<string>
    {
        public int Count => 3;

        public IEnumerator<string> GetEnumerator()
        {
            yield return "a";
            yield return "b";
            throw new InvalidOperationException();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public static void UndersizedAllocatorThrowsAndPreservesState()
    {
        var disposedCount = 0;
        var allocator = new MemoryAllocator<int>(length =>
        {
            if (length <= 4)
                return new MemoryOwner<int>(() => new TrackingMemoryOwner(length, () => disposedCount++));

            return new MemoryOwner<int>(() => new TrackingMemoryOwner(1, () => disposedCount++));
        });

        var writer = new BufferWriterSlim<int>(initialCapacity: 4, allocator);
        try
        {
            writer.Write([1, 2, 3, 4]);
            var thrown = false;
            try
            {
                writer.Add(5);
            }
            catch (InsufficientMemoryException)
            {
                thrown = true;
            }

            True(thrown);
            Equal(1, disposedCount);
            Equal([1, 2, 3, 4], writer.WrittenSpan);
        }
        finally
        {
            writer.Dispose();
        }

        Equal(2, disposedCount);
    }

    private sealed class TrackingMemoryOwner(int length, Action onDispose) : System.Buffers.MemoryManager<int>
    {
        private readonly int[] data = new int[length];

        public override Span<int> GetSpan() => data;

        public override System.Buffers.MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin() => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                onDispose();
        }
    }
}