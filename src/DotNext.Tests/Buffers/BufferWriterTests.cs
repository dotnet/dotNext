using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Text;
using static System.Globalization.CultureInfo;

namespace DotNext.Buffers;

using Binary;
using Text;
using IO;
using DecodingContext = DotNext.Text.DecodingContext;
using EncodingContext = DotNext.Text.EncodingContext;

public sealed class BufferWriterTests : Test
{
    [Fact]
    public static async Task ReadBlittableTypes()
    {
        var writer = new ArrayBufferWriter<byte>();
        writer.WriteLittleEndian(42L);
        writer.WriteLittleEndian(44);
        writer.WriteLittleEndian<short>(46);

        IAsyncBinaryReader reader = new SequenceReader(writer.WrittenMemory);
        Equal(42L, await reader.ReadLittleEndianAsync<long>(TestToken));
        Equal(44, await reader.ReadLittleEndianAsync<int>(TestToken));
        Equal(46, await reader.ReadLittleEndianAsync<short>(TestToken));
    }

    private static async Task ReadWriteStringUsingEncodingAsync(string value, Encoding encoding, LengthFormat lengthEnc)
    {
        var writer = new ArrayBufferWriter<byte>();
        writer.Encode(value.AsSpan(), encoding, lengthEnc);
        IAsyncBinaryReader reader = new SequenceReader(writer.WrittenMemory);
        using var buffer = await reader.DecodeAsync(encoding, lengthEnc);
        Equal(value, buffer.ToString());
    }

    [Theory]
    [InlineData(LengthFormat.Compressed)]
    [InlineData(LengthFormat.LittleEndian)]
    [InlineData(LengthFormat.BigEndian)]
    public static async Task ReadWriteBufferedStringAsync(LengthFormat lengthEnc)
    {
        const string testString1 = "Hello, world!&*(@&*(fghjwgfwffgw";
        await ReadWriteStringUsingEncodingAsync(testString1, Encoding.UTF8, lengthEnc);
        await ReadWriteStringUsingEncodingAsync(testString1, Encoding.Unicode, lengthEnc);
        await ReadWriteStringUsingEncodingAsync(testString1, Encoding.UTF32, lengthEnc);
        await ReadWriteStringUsingEncodingAsync(testString1, Encoding.ASCII, lengthEnc);
        const string testString2 = "������, ���!";
        await ReadWriteStringUsingEncodingAsync(testString2, Encoding.UTF8, lengthEnc);
        await ReadWriteStringUsingEncodingAsync(testString2, Encoding.Unicode, lengthEnc);
        await ReadWriteStringUsingEncodingAsync(testString2, Encoding.UTF32, lengthEnc);
    }

    public static TheoryData<IBufferWriter<char>> CharWriters() => new()
    {
        new PoolingBufferWriter<char>(MemoryPool<char>.Shared.ToAllocator()),
        new PoolingArrayBufferWriter<char>(),
        new SparseBufferWriter<char>(),
        new SparseBufferWriter<char>(32),
    };

    [Theory]
    [MemberData(nameof(CharWriters))]
    public static void MutableStringBuffer<TWriter>(TWriter writer)
        where TWriter : class, IBufferWriter<char>, IGrowableBuffer<char>
    {
        using (writer)
        {
            writer.Write("Hello, world");
            writer.Write('!');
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
            writer.Format(guid);

            var dt = DateTime.Now;
            writer.Format(dt, provider: InvariantCulture);

            var dto = DateTimeOffset.Now;
            writer.Format(dto, provider: InvariantCulture);

            writer.Format(42.5M, provider: InvariantCulture);
            writer.Format(32.2F, provider: InvariantCulture);
            writer.Format(56.6D, provider: InvariantCulture);

            Equal("Hello, world!!!" + Environment.NewLine + "4256102288997766" + guid + dt.ToString(InvariantCulture) + dto.ToString(InvariantCulture) + "42.532.256.6", writer.ToString());
        }
    }

    [Fact]
    public static void EncodeAsString()
    {
        using (var writer = new PoolingBufferWriter<byte>(MemoryPool<byte>.Shared.ToAllocator()))
        {
            EncodeDecode(writer, Encoding.UTF8);
        }

        using (var writer = new PoolingArrayBufferWriter<byte>())
        {
            EncodeDecode(writer, Encoding.UTF32);
        }

        using (var writer = new FileBufferingWriter())
        {
            EncodeDecode(writer, Encoding.UTF8);
        }

        static void EncodeDecode<TBuffer>(TBuffer writer, Encoding encoding)
            where TBuffer : class, IBufferWriter<byte>, IDisposable, IGrowableBuffer<byte>
        {
            var encodingContext = new EncodingContext(encoding, true);
            var g = Guid.NewGuid();
            var dt = DateTime.Now;
            var dto = DateTimeOffset.Now;
            writer.Format(42L, in encodingContext, LengthFormat.LittleEndian, provider: InvariantCulture);
            writer.Format(12UL, in encodingContext, LengthFormat.LittleEndian, provider: InvariantCulture);
            writer.Format(34, in encodingContext, LengthFormat.BigEndian, provider: InvariantCulture);
            writer.Format(78U, in encodingContext, LengthFormat.LittleEndian, provider: InvariantCulture);
            writer.Format<short>(90, in encodingContext, LengthFormat.LittleEndian, provider: InvariantCulture);
            writer.Format<ushort>(12, in encodingContext, LengthFormat.LittleEndian, format: "X", provider: InvariantCulture);
            writer.Format<ushort>(12, in encodingContext, LengthFormat.LittleEndian, provider: InvariantCulture);
            writer.Format<byte>(10, in encodingContext, LengthFormat.LittleEndian, format: "X", provider: InvariantCulture);
            writer.Format<sbyte>(11, in encodingContext, LengthFormat.LittleEndian, format: "X", provider: InvariantCulture);
            writer.Format<byte>(10, in encodingContext, LengthFormat.LittleEndian, provider: InvariantCulture);
            writer.Format<sbyte>(11, in encodingContext, LengthFormat.LittleEndian, provider: InvariantCulture);
            writer.Format(g, in encodingContext, LengthFormat.LittleEndian);
            writer.Format(g, in encodingContext, LengthFormat.LittleEndian, format: "X");
            writer.Format(dt, in encodingContext, LengthFormat.LittleEndian, format: "O", provider: InvariantCulture);
            writer.Format(dto, in encodingContext, LengthFormat.LittleEndian, format: "O", provider: InvariantCulture);
            writer.Format(dt, in encodingContext, LengthFormat.LittleEndian, format: "O", provider: InvariantCulture);
            writer.Format(dto, in encodingContext, LengthFormat.LittleEndian, format: "O", provider: InvariantCulture);
            writer.Format(42.5M, in encodingContext, LengthFormat.LittleEndian, provider: InvariantCulture);
            writer.Format(32.2F, in encodingContext, LengthFormat.LittleEndian, provider: InvariantCulture);
            writer.Format(56.6D, in encodingContext, LengthFormat.LittleEndian, provider: InvariantCulture);

            var decodingContext = new DecodingContext(encoding, true);
            True(writer.TryGetWrittenContent(out var writtenMemory));
            var reader = new SequenceReader(writtenMemory);
            Equal(42L, reader.Parse<IFormatProvider, long>(InvariantCulture, long.Parse, in decodingContext, LengthFormat.LittleEndian));
            Equal(12UL, reader.Parse<IFormatProvider, ulong>(InvariantCulture, ulong.Parse, in decodingContext, LengthFormat.LittleEndian));
            Equal(34, reader.Parse<IFormatProvider, int>(InvariantCulture, int.Parse, in decodingContext, LengthFormat.BigEndian));
            Equal(78U, reader.Parse<uint>(in decodingContext, LengthFormat.LittleEndian, NumberStyles.Integer, InvariantCulture));
            Equal(90, reader.Parse<short>(in decodingContext, LengthFormat.LittleEndian, NumberStyles.Integer, InvariantCulture));
            Equal(12, reader.Parse<ushort>(in decodingContext, LengthFormat.LittleEndian, NumberStyles.HexNumber, InvariantCulture));
            Equal(12, reader.Parse<ushort>(in decodingContext, LengthFormat.LittleEndian, NumberStyles.Integer, InvariantCulture));
            Equal(10, reader.Parse<byte>(in decodingContext, LengthFormat.LittleEndian, NumberStyles.HexNumber, InvariantCulture));
            Equal(11, reader.Parse<sbyte>(in decodingContext, LengthFormat.LittleEndian, NumberStyles.HexNumber, InvariantCulture));
            Equal(10, reader.Parse<byte>(in decodingContext, LengthFormat.LittleEndian, NumberStyles.Integer, InvariantCulture));
            Equal(11, reader.Parse<sbyte>(in decodingContext, LengthFormat.LittleEndian, NumberStyles.Integer, InvariantCulture));
            Equal(g, reader.Parse<IFormatProvider, Guid>(InvariantCulture, Guid.Parse, in decodingContext, LengthFormat.LittleEndian));
            Equal(g, reader.Parse<IFormatProvider, Guid>(InvariantCulture, static (c, _) => Guid.ParseExact(c, "X"), in decodingContext, LengthFormat.LittleEndian));
            Equal(dt, reader.Parse<IFormatProvider, DateTime>(InvariantCulture, static (c, p) => DateTime.Parse(c, p, DateTimeStyles.RoundtripKind), in decodingContext, LengthFormat.LittleEndian));
            Equal(dto, reader.Parse<IFormatProvider, DateTimeOffset>(InvariantCulture, static (c, p) => DateTimeOffset.Parse(c, p, DateTimeStyles.RoundtripKind), in decodingContext, LengthFormat.LittleEndian));
            Equal(dt, reader.Parse<IFormatProvider, DateTime>(InvariantCulture, static (c, p) => DateTime.ParseExact(c, "O", p, DateTimeStyles.RoundtripKind), in decodingContext, LengthFormat.LittleEndian));
            Equal(dto, reader.Parse<IFormatProvider, DateTimeOffset>(InvariantCulture, static (c, p) => DateTimeOffset.ParseExact(c, "O", p, DateTimeStyles.RoundtripKind), in decodingContext, LengthFormat.LittleEndian));
            Equal(42.5M, reader.Parse<decimal>(in decodingContext, LengthFormat.LittleEndian, NumberStyles.Float, InvariantCulture));
            Equal(32.2F, reader.Parse<float>(in decodingContext, LengthFormat.LittleEndian, NumberStyles.Float, InvariantCulture));
            Equal(56.6D, reader.Parse<double>(in decodingContext, LengthFormat.LittleEndian, NumberStyles.Float, InvariantCulture));
        }
    }

    [Fact]
    public static void FormatValues()
    {
        using var writer = new PoolingArrayBufferWriter<char> { Capacity = 64 };

        const string expectedString = "Hello, world!";
        Equal(expectedString.Length, writer.Format(expectedString));
        Equal(expectedString, writer.ToString());
        writer.Clear();

        Equal(2, writer.Format(56, provider: InvariantCulture));
        Equal("56", writer.ToString());
    }

    public static TheoryData<BufferWriter<byte>> ContiguousBuffers() =>
    [
        new PoolingBufferWriter<byte>(),
        new PoolingArrayBufferWriter<byte>()
    ];

    [Theory]
    [MemberData(nameof(ContiguousBuffers))]
    public static void DetachBuffer(BufferWriter<byte> writer)
    {
        using (writer)
        {
            var buffer = writer.DetachBuffer();
            True(buffer.IsEmpty);
            var bytes = new byte[] { 10, 20, 30 };
            writer.Write(bytes);
            Equal(3, writer.WrittenCount);
            buffer = writer.DetachBuffer();
            Equal(0, writer.WrittenCount);
            Equal(0, writer.FreeCapacity);
            False(buffer.IsEmpty);
            Equal(3, buffer.Length);
            Equal(bytes, buffer.Memory);
            buffer.Dispose();
        }
    }

    [Fact]
    public static void Concatenation()
    {
        var writer = new ArrayBufferWriter<char>();
        writer.Concat([]);
        Empty(writer.WrittenSpan.ToString());

        writer.Concat(["Hello, world!"]);
        Equal("Hello, world!", writer.WrittenSpan.ToString());
        writer.Clear();

        writer.Concat(["Hello, ", "world!"]);
        Equal("Hello, world!", writer.WrittenSpan.ToString());
    }

    [Fact]
    public static void ChangeWrittenCount()
    {
        using var buffer = new PoolingArrayBufferWriter<int>();

        Throws<ArgumentOutOfRangeException>(() => buffer.WrittenCount = 1);

        buffer.Add(42);
        Equal(1, buffer.WrittenCount);

        buffer.WrittenCount = 0;
        Equal(0, buffer.WrittenCount);

        buffer.WrittenCount = 1;
        Equal(42, buffer[0]);
    }

    [Fact]
    public static void AdvanceRewind()
    {
        using var buffer = new PoolingArrayBufferWriter<int>();

        Throws<ArgumentOutOfRangeException>(() => buffer.Rewind(1));

        buffer.Add(42);
        Equal(1, buffer.WrittenCount);

        buffer.Rewind(1);
        Equal(0, buffer.WrittenCount);

        buffer.Advance(1);
        Equal(42, buffer[0]);
    }

    [Fact]
    public static void EncodeAsUtf8()
    {
        var writer = new ArrayBufferWriter<byte>();
        writer.Format(42);
        Equal(2, writer.WrittenCount);
        Equal(42, int.Parse(writer.WrittenSpan));
    }

    [Fact]
    public static void Rendering()
    {
        var writer = new ArrayBufferWriter<char>();
        writer.Format(CompositeFormat.Parse("{0}, {1}!"), ["Hello", "world"]);
        Equal("Hello, world!", writer.WrittenSpan.ToString());
    }
    
    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    [InlineData(128)]
    [InlineData(124)]
    public static void WriteStringBuilder(int stringLength)
    {
        var str = Random.Shared.GetString(Alphabet, stringLength);

        var builder = new StringBuilder();
        for (var i = 0; i < 3; i++)
        {
            builder.Append(str);
        }

        var writer = new BufferWriterSlim<char>();

        writer.Write(builder);
        Equal(builder.ToString(), writer.WrittenSpan);
    }
    
    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    [InlineData(128)]
    [InlineData(124)]
    public static void WriteStringBuilder2(int stringLength)
    {
        var str = Random.Shared.GetString(Alphabet, stringLength);

        var builder = new StringBuilder();
        for (var i = 0; i < 3; i++)
        {
            builder.Append(str);
        }

        var writer = new ArrayBufferWriter<char>();

        writer.Write(builder);
        Equal(builder.ToString(), writer.WrittenSpan);
    }

    [Theory]
    [MemberData(nameof(ContiguousBuffers))]
    public static void WriteLargeBuffer(BufferWriter<byte> writer)
    {
        var expectedData = RandomBytes(1024 * 1024);
        writer.Write(expectedData);
        
        Equal(expectedData, writer.WrittenMemory.Span);
    }

    [Fact]
    public static void WrongLimitedCapacity()
    {
        Throws<ArgumentOutOfRangeException>(() => new ArrayBufferWriter<byte>().Limit(-1L));
    }

    [Fact]
    public static void LimitedCapacity()
    {
        var writer = new ArrayBufferWriter<byte>();
        var limited = writer.Limit(10);
        limited.Write(new byte[10]);
        Equal(10, writer.WrittenCount);

        Throws<BufferSizeLimitExceededException>(() => limited.GetSpan(sizeHint: 0));
        Throws<BufferSizeLimitExceededException>(() => limited.GetSpan(sizeHint: 1));
    }
    
    [Fact]
    public static void EncodeDecodeInt32() => EncodeDecode([0, int.MaxValue, int.MinValue, 0x80, -1]);
    
    [Fact]
    public static void EncodeDecodeInt64() => EncodeDecode([0L, long.MaxValue, long.MinValue, 0x80L, -1L]);

    [Fact]
    public static void EncodeDecodeUInt32() => EncodeDecode([uint.MinValue, uint.MaxValue, 0x80U]);
    
    private static void EncodeDecode<T>(ReadOnlySpan<T> values)
        where T : struct, IBinaryInteger<T>
    {
        var writer = new PoolingBufferWriter<byte>();

        foreach (var expected in values)
        {
            writer.Clear(reuseBuffer: true);

            True(writer.WriteLeb128(expected) > 0);
            var reader = new SpanReader<byte>(writer.WrittenMemory.Span);
            Equal(expected, reader.ReadLeb128<T>());
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(LengthFormat.Compressed)]
    [InlineData(LengthFormat.LittleEndian)]
    [InlineData(LengthFormat.BigEndian)]
    public static void EncodeStringWithoutAndWithLengthFormat(LengthFormat? lengthFormat)
    {
        const string expected = "Hello, \U0001F600 world! Привет, мир! 1234567890";
        using var writer = new SparseBufferWriter<byte>(chunkSize: 8);
        var context = new EncodingContext(Encoding.UTF8, reuseEncoder: true);

        var written = writer.Encode(expected.AsSpan(), in context, lengthFormat);
        True(written > 0);

        if (lengthFormat.HasValue)
        {
            var reader = new SequenceReader(writer.Concat());
            using var actual = reader.Decode(Encoding.UTF8, lengthFormat.GetValueOrDefault());
            Equal(expected, actual.ToString());
        }
        else
        {
            Equal(expected, Encoding.UTF8.GetString(writer.Concat().ToArray()));
        }
    }

    [Fact]
    public static void EncodeEmptyStringOnBoundedWriter()
    {
        var backing = new ArrayBufferWriter<byte>();
        var limitedCompressed = backing.Limit(1);
        Equal(1, limitedCompressed.Encode(ReadOnlySpan<char>.Empty, Encoding.UTF8, LengthFormat.Compressed));
        Equal([0], backing.WrittenSpan.ToArray());

        backing.Clear();
        var limitedFixed = backing.Limit(4);
        Equal(4, limitedFixed.Encode(ReadOnlySpan<char>.Empty, Encoding.UTF8, LengthFormat.LittleEndian));
        Equal([0, 0, 0, 0], backing.WrittenSpan.ToArray());

        backing.Clear();
        var limitedUnprefixed = backing.Limit(0);
        Equal(0, limitedUnprefixed.Encode(ReadOnlySpan<char>.Empty, Encoding.UTF8));
        Equal(0, backing.WrittenCount);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData(LengthFormat.Compressed, false)]
    [InlineData(LengthFormat.Compressed, true)]
    [InlineData(LengthFormat.LittleEndian, false)]
    [InlineData(LengthFormat.LittleEndian, true)]
    [InlineData(LengthFormat.BigEndian, false)]
    [InlineData(LengthFormat.BigEndian, true)]
    public static void EncodeSpanWriter(LengthFormat? lengthFormat, bool reuseEncoder)
    {
        const string expected = "Hello, \U0001F600!";
        Span<byte> buffer = stackalloc byte[64];
        var writer = new SpanWriter<byte>(buffer);
        var context = new EncodingContext(Encoding.UTF8, reuseEncoder);

        var written = writer.Encode(expected.AsSpan(), in context, lengthFormat);
        Equal(written, writer.WrittenCount);

        if (lengthFormat.HasValue)
        {
            var reader = new SequenceReader(writer.WrittenSpan.ToArray());
            using var actual = reader.Decode(Encoding.UTF8, lengthFormat.GetValueOrDefault());
            Equal(expected, actual.ToString());
        }
        else
        {
            Equal(expected, Encoding.UTF8.GetString(writer.WrittenSpan));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(LengthFormat.Compressed)]
    [InlineData(LengthFormat.LittleEndian)]
    [InlineData(LengthFormat.BigEndian)]
    public static void EncodeSpanWriterInsufficientMemoryPreservesState(LengthFormat? lengthFormat)
    {
        Span<byte> buffer = stackalloc byte[5];
        var writer = new SpanWriter<byte>(buffer);
        writer.Add(0xAA);

        var thrown = false;
        try
        {
            writer.Encode("Hello, world!".AsSpan(), Encoding.UTF8, lengthFormat);
        }
        catch (InsufficientMemoryException)
        {
            thrown = true;
        }

        True(thrown);
        Equal(1, writer.WrittenCount);
        Equal(0xAA, buffer[0]);
    }

    [Fact]
    public static void WriteSpanWriterInsufficientMemoryPreservesState()
    {
        Span<byte> buffer = stackalloc byte[5];
        var writer = new SpanWriter<byte>(buffer);
        writer.Add(0xAA);

        var thrown = false;
        try
        {
            writer.Write([1, 2, 3, 4, 5], LengthFormat.LittleEndian);
        }
        catch (InsufficientMemoryException)
        {
            thrown = true;
        }

        True(thrown);
        Equal(1, writer.WrittenCount);
        Equal(0xAA, buffer[0]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(LengthFormat.Compressed)]
    [InlineData(LengthFormat.LittleEndian)]
    [InlineData(LengthFormat.BigEndian)]
    public static void FormatUtf8SpanFormattableWithLengthFormat(LengthFormat? lengthFormat)
    {
        var writer = new ArrayBufferWriter<byte>();
        var written = writer.Format(42, lengthFormat, provider: InvariantCulture);
        Equal(written, writer.WrittenCount);

        if (lengthFormat.HasValue)
        {
            var reader = new SequenceReader(writer.WrittenMemory);
            using var actual = reader.Decode(Encoding.UTF8, lengthFormat.GetValueOrDefault());
            Equal("42", actual.ToString());
        }
        else
        {
            Equal("42", Encoding.UTF8.GetString(writer.WrittenSpan));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(LengthFormat.Compressed)]
    public static void FormatUtf8WhenFirstGetSpanReturnsEmpty(LengthFormat? lengthFormat)
    {
        var writer = new EmptyFirstGetSpanBufferWriter();
        var written = writer.Format(12345, lengthFormat, provider: InvariantCulture);
        if (lengthFormat.HasValue)
        {
            Equal(6, written);
            Equal(6, writer.WrittenSpan.Length);
            Equal(5, writer.WrittenSpan[0]);
            Equal("12345", Encoding.UTF8.GetString(writer.WrittenSpan.Slice(1)));
        }
        else
        {
            Equal(5, written);
            Equal("12345", Encoding.UTF8.GetString(writer.WrittenSpan));
        }
    }

    [Fact]
    public static void FormatUtf8WhenBufferWriterIgnoresSizeHint()
    {
        var writer = new UndersizedBufferWriter();
        Throws<InsufficientMemoryException>(() => writer.Format(12345, LengthFormat.Compressed, provider: InvariantCulture));
    }

    [Fact]
    public static void EncodeAndFormatNullChecks()
    {
        IBufferWriter<byte> nullWriter = null;
        Throws<ArgumentNullException>(() => nullWriter.Encode(ReadOnlySpan<char>.Empty, Encoding.UTF8));
        Throws<ArgumentNullException>(() => nullWriter.Format(42, Encoding.UTF8, null));
        Throws<ArgumentNullException>(() => nullWriter.Format(42, null));
        Throws<ArgumentNullException>(() => nullWriter.Write(ReadOnlySequence<byte>.Empty));
    }

    [Fact]
    public static void FormatUtf8CompressedMinimalAndRightShift()
    {
        var backing = new ArrayBufferWriter<byte>();
        var limited3 = backing.Limit(3);
        Equal(3, limited3.Format(42, LengthFormat.Compressed, provider: InvariantCulture));
        Equal([2, (byte)'4', (byte)'2'], backing.WrittenSpan.ToArray());

        backing.Clear();
        var value130 = new RepeatedUtf8Formattable('a', 130);
        var limited132 = backing.Limit(132);
        Equal(132, limited132.Format(value130, LengthFormat.Compressed));
        var reader = new SequenceReader(backing.WrittenMemory);
        using var actual = reader.Decode(Encoding.UTF8, LengthFormat.Compressed);
        Equal(new string('a', 130), actual.ToString());

        var exactWriter = new ExactBufferWriter();
        Equal(132, exactWriter.Format(value130, LengthFormat.Compressed));
        reader = new SequenceReader(exactWriter.WrittenMemory);
        using var actual2 = reader.Decode(Encoding.UTF8, LengthFormat.Compressed);
        Equal(new string('a', 130), actual2.ToString());
    }

    private sealed class ExactBufferWriter : IBufferWriter<byte>
    {
        private byte[] buffer;
        private int written;

        public ReadOnlyMemory<byte> WrittenMemory => buffer.AsMemory(0, written);

        public void Advance(int count) => written += count;

        public Memory<byte> GetMemory(int sizeHint = 0) => throw new NotSupportedException();

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            // Return 131 bytes when requested 128 to force the 1 + 130 -> 2 + 130 retry branch
            var size = sizeHint is 128 ? 131 : Math.Max(sizeHint, 1);
            if (buffer is null || buffer.Length - written < size)
                Array.Resize(ref buffer, written + size);

            return buffer.AsSpan(written, size);
        }
    }

    private sealed class RepeatedUtf8Formattable(char ch, int count) : IUtf8SpanFormattable
    {
        public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider provider)
        {
            if (utf8Destination.Length < count)
            {
                bytesWritten = 0;
                return false;
            }

            utf8Destination.Slice(0, count).Fill((byte)ch);
            bytesWritten = count;
            return true;
        }
    }

    private sealed class EmptyFirstGetSpanBufferWriter : IBufferWriter<byte>
    {
        private byte[] buffer;
        private int written;

        public ReadOnlySpan<byte> WrittenSpan => buffer.AsSpan(0, written);

        public void Advance(int count) => written += count;

        public Memory<byte> GetMemory(int sizeHint = 0) => throw new NotSupportedException();

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            if (sizeHint is 0)
                return Span<byte>.Empty;

            buffer ??= new byte[Math.Max(sizeHint, 16)];
            return buffer.AsSpan(written);
        }
    }

    private sealed class UndersizedBufferWriter : IBufferWriter<byte>
    {
        private readonly byte[] buffer = new byte[2];

        public void Advance(int count)
        {
        }

        public Memory<byte> GetMemory(int sizeHint = 0) => buffer;

        public Span<byte> GetSpan(int sizeHint = 0) => buffer;
    }
}