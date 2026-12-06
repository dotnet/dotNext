using System.Buffers;
using System.Text;
using System.Xml.Serialization;
using static System.Globalization.CultureInfo;

namespace DotNext.IO;

using Buffers;

public sealed class TextStreamTests : Test
{
    public sealed class XmlSerializableType
    {
        [XmlElement("Value")]
        public string Value { get; set; }

        [XmlArray("ByteItem")]
        public byte[] ByteArray
        {
            get => field ?? [];
            set;
        }

        [XmlArray("StringItem")]
        public string[] StringArray
        {
            get => field ?? [];
            set;
        }
    }

    [Fact]
    public static void WriteTextToCharBuffer()
    {
        using var writer = new PoolingArrayBufferWriter<char>();
        using var actual = TextWriter.Create(writer);

        using TextWriter expected = new StringWriter(InvariantCulture);

        actual.Write("Hello, world!");
        expected.Write("Hello, world!");

        actual.Write("123".AsSpan());
        expected.Write("123".AsSpan());

        actual.Write(TimeSpan.Zero);
        expected.Write(TimeSpan.Zero);

        actual.Write(true);
        expected.Write(true);

        actual.Write('a');
        expected.Write('a');

        actual.Write(20);
        expected.Write(20);

        actual.Write(20U);
        expected.Write(20U);

        actual.Write(42L);
        expected.Write(42L);

        actual.Write(46UL);
        expected.Write(46UL);

        actual.Write(89M);
        expected.Write(89M);

        actual.Write(78.8F);
        expected.Write(78.8F);

        actual.Write(90.9D);
        expected.Write(90.9D);

        actual.WriteLine();
        expected.WriteLine();

        actual.Write(default(StringBuilder));
        expected.Write(default(StringBuilder));

        actual.Flush();
        Equal(expected.ToString(), writer.ToString());
        Equal(expected.ToString(), actual.ToString());
    }

    [Fact]
    public static void EmptyLines()
    {
        var line = string.Concat(Environment.NewLine, "a", Environment.NewLine).AsMemory();
        using var reader = TextReader.Create(new ReadOnlySequence<char>(line));
        Equal(string.Empty, reader.ReadLine());
        Equal("a", reader.ReadLine());
        Null(reader.ReadLine());
    }

    [Fact]
    public static void InvalidLineTermination()
    {
        var newLine = Environment.NewLine;
        var str = string.Concat("a", newLine[0].ToString());
        if (newLine.Length > 1)
        {
            using var reader = TextReader.Create(new ReadOnlySequence<char>(str.AsMemory()));
            Equal(str, reader.ReadLine());
        }
    }

    [Theory]
    [InlineData("UTF-8", 16)]
    [InlineData("UTF-16BE", 16)]
    [InlineData("UTF-16LE", 16)]
    [InlineData("UTF-32BE", 16)]
    [InlineData("UTF-32LE", 16)]
    public static void InvalidLineTermination2(string encodingName, int bufferSize)
    {
        var newLine = Environment.NewLine;
        var str = string.Concat("a", newLine[0].ToString());
        if (newLine.Length > 1)
        {
            var enc = Encoding.GetEncoding(encodingName);
            using var reader = TextReader.Create(new ReadOnlySequence<byte>(enc.GetBytes(str).AsMemory()), enc, bufferSize);
            Equal(str, reader.ReadLine());
        }
    }

    [Theory]
    [InlineData("UTF-8", 16)]
    [InlineData("UTF-16BE", 16)]
    [InlineData("UTF-16LE", 16)]
    [InlineData("UTF-32BE", 16)]
    [InlineData("UTF-32LE", 16)]
    public static void DecodingSparseBuffer(string encodingName, int bufferSize)
    {
        var enc = Encoding.GetEncoding(encodingName);
        var block = ToReadOnlySequence<byte>(enc.GetBytes("Hello, world!&*(@&*(fghjwgfwffgw Привет, мир!").AsMemory(), 1);
        using var reader = TextReader.Create(block, enc, bufferSize);
        Equal("Hello, world!&*(@&*(fghjwgfwffgw Привет, мир!", reader.ReadToEnd());
    }

    [Theory]
    [InlineData("UTF-8", 16)]
    [InlineData("UTF-16BE", 16)]
    [InlineData("UTF-16LE", 16)]
    [InlineData("UTF-32BE", 16)]
    [InlineData("UTF-32LE", 16)]
    public static void DecodingSingleSegment(string encodingName, int bufferSize)
    {
        var enc = Encoding.GetEncoding(encodingName);
        var bytes = enc.GetBytes("Hello, world!&*(@&*(fghjwgfwffgw Привет, мир!").AsMemory();
        using var reader = TextReader.Create(new ReadOnlySequence<byte>(bytes), enc, bufferSize);
        Equal("Hello, world!&*(@&*(fghjwgfwffgw Привет, мир!", reader.ReadLine());
    }

    [Theory]
    [InlineData("UTF-8", 16)]
    [InlineData("UTF-16BE", 16)]
    [InlineData("UTF-16LE", 16)]
    [InlineData("UTF-32BE", 16)]
    [InlineData("UTF-32LE", 16)]
    public static void EncodingWriterDecodingReader(string encodingName, int bufferSize)
    {
        using var buffer = new SparseBufferWriter<byte>(32, SparseBufferGrowth.Linear);
        var enc = Encoding.GetEncoding(encodingName);

        // write data
        using (var writer = TextWriter.Create(buffer, enc, InvariantCulture))
        {
            writer.WriteLine("Привет, мир!");
            writer.WriteLine("Hello, world!&*(@&*(fghjwgfwffgw Привет, мир!");
            writer.WriteLine('c');
            writer.WriteLine(decimal.MaxValue);
            writer.WriteLine(0D);
            writer.WriteLine(1F);
            writer.WriteLine(42);
            writer.WriteLine(43U);
            writer.WriteLine(44L);
            writer.WriteLine(45UL);
            writer.WriteLine(true);
        }

        // decode data
        using (var reader = TextReader.Create(buffer.Concat(), enc, bufferSize))
        {
            Equal('П', reader.Peek());
            Equal("Привет, мир!", reader.ReadLine());
            Equal("Hello, world!&*(@&*(fghjwgfwffgw Привет, мир!", reader.ReadLine());
            Equal('c', reader.Read());
            var newLine = Environment.NewLine;
            for (var i = 0; i < newLine.Length; i++)
                Equal(newLine[i], reader.Read());
            Equal(decimal.MaxValue.ToString(InvariantCulture), reader.ReadLine());
            Equal(0D.ToString(InvariantCulture), reader.ReadLine());
            Equal(1F.ToString(InvariantCulture), reader.ReadLine());
            Equal(42.ToString(InvariantCulture), reader.ReadLine());
            Equal(43U.ToString(InvariantCulture), reader.ReadLine());
            Equal(44L.ToString(InvariantCulture), reader.ReadLine());
            Equal(45UL.ToString(InvariantCulture), reader.ReadLine());
            Equal(bool.TrueString, reader.ReadLine());
            Null(reader.ReadLine());
            Equal(string.Empty, reader.ReadToEnd());
            Equal(-1, reader.Peek());
            Equal(-1, reader.Read());
        }
    }

    [Fact]
    public static async Task WriteTextAsync()
    {
        var writer = new ArrayBufferWriter<char>();
        using var actual = TextWriter.Create(writer);

        using TextWriter expected = new StringWriter(InvariantCulture);

        await actual.WriteAsync("Hello, world!");
        await expected.WriteAsync("Hello, world!");

        await actual.WriteAsync("123".AsMemory(), TestToken);
        await expected.WriteAsync("123".AsMemory(), TestToken);

        await actual.WriteAsync('a');
        await expected.WriteAsync('a');

        await actual.WriteLineAsync();
        await expected.WriteLineAsync();

        await actual.FlushAsync(TestToken);
        Equal(expected.ToString(), writer.WrittenSpan.ToString());
        Equal(expected.ToString(), actual.ToString());
    }

    [Fact]
    public static async Task WriteSequence()
    {
        var sequence = new[] { "abc".AsMemory(), "def".AsMemory(), "g".AsMemory() }.Concat();
        await using var writer = new StringWriter();
        await writer.WriteAsync(sequence, TestToken);
        Equal("abcdefg", writer.ToString());
    }

    [Theory]
    [InlineData("UTF-8", 128)]
    [InlineData("UTF-16BE", 128)]
    [InlineData("UTF-16LE", 128)]
    [InlineData("UTF-32BE", 128)]
    [InlineData("UTF-32LE", 128)]
    public static void StressTest(string encodingName, int bufferSize)
    {
        var enc = Encoding.GetEncoding(encodingName);
        var expected = new XmlSerializableType
        {
            Value = "Привет, мир!",
            StringArray = ["String1", "String2"],
            ByteArray = RandomBytes(128),
        };

        using var buffer = new SparseBufferWriter<byte>(1024, SparseBufferGrowth.Linear);
        var serializer = new XmlSerializer(typeof(XmlSerializableType));

        using (var writer = TextWriter.Create(buffer, enc, InvariantCulture))
        {
            serializer.Serialize(writer, expected);
        }

        XmlSerializableType actual;
        using (var reader = TextReader.Create(buffer.Concat(), enc, bufferSize))
        {
            actual = (XmlSerializableType)serializer.Deserialize(reader);
        }

        NotNull(actual);
        Equal(expected.Value, actual.Value);
        Equal(expected.StringArray, actual.StringArray);
        Equal(expected.ByteArray, actual.ByteArray);
    }

    [Fact]
    public static async Task WriteInterpolatedString1Async()
    {
        await using var writer = new StringWriter();
        int x = 10, y = 20;
        await writer.WriteAsync(null, $"{x} + {y} = {x + y}", TestToken);
        Equal($"{x} + {y} = {x + y}", writer.ToString());
    }

    [Fact]
    public static async Task WriteInterpolatedString2Async()
    {
        await using var writer = new StringWriter();
        int x = 10, y = 20;
        await writer.WriteLineAsync(null, $"{x} + {y} = {x + y}", TestToken);
        Equal($"{x} + {y} = {x + y}{Environment.NewLine}", writer.ToString());
    }

    [Fact]
    public static void WriteInterpolatedString1()
    {
        using var writer = new StringWriter();
        int x = 10, y = 20;
        writer.Write(default(MemoryAllocator<char>), $"{x} + {y} = {x + y}");
        Equal($"{x} + {y} = {x + y}", writer.ToString());
    }

    [Fact]
    public static void WriteInterpolatedString2()
    {
        using var writer = new StringWriter();
        int x = 10, y = 20;
        writer.WriteLine(MemoryAllocator<char>.Default, $"{x} + {y} = {x + y}");
        Equal($"{x} + {y} = {x + y}{Environment.NewLine}", writer.ToString());
    }
    
    [Fact]
    public static void WriteInterpolatedString3()
    {
        using var writer = new StringWriter();
        int x = 10, y = 20;
        Span<char> buffer = stackalloc char[32];
        writer.Write(buffer, provider: null, $"{x} + {y} = {x + y}");

        Equal($"{x} + {y} = {x + y}", writer.ToString());
    }

    [Fact]
    public static void WriteInterpolatedString4()
    {
        using var writer = new StringWriter();
        int x = 10, y = 20;
        Span<char> buffer = stackalloc char[32];
        writer.WriteLine(buffer, provider: null, $"{x} + {y} = {x + y}");

        Equal($"{x} + {y} = {x + y}{Environment.NewLine}", writer.ToString());
    }

    private sealed class ByteSegment : ReadOnlySequenceSegment<byte>
    {
        internal ByteSegment(ReadOnlyMemory<byte> memory, ByteSegment previous = null)
        {
            Memory = memory;
            if (previous is not null)
            {
                previous.Next = this;
                RunningIndex = previous.RunningIndex + previous.Memory.Length;
            }
        }
    }

    private static MemoryAllocator<char> ExactAllocator => static len => new(new char[len]);

    [Fact]
    public static void DecodingSplitMultiByteAcrossLargeSegment()
    {
        const string expected = "0123456789abcdef0123456789abcdef😀Привет";
        var bytes = Encoding.UTF8.GetBytes(expected);
        // Split inside the 4-byte emoji (bytes 32..36) so the first segment is larger than GetMaxByteCount(bufferSize)
        var first = new ByteSegment(bytes.AsMemory(0, 33));
        var second = new ByteSegment(bytes.AsMemory(33), first);
        var sequence = new ReadOnlySequence<byte>(first, 0, second, second.Memory.Length);

        using var reader = TextReader.Create(sequence, Encoding.UTF8, bufferSize: 4, ExactAllocator);
        Equal(expected, reader.ReadToEnd());
        Equal(-1, reader.Peek());
        Equal(string.Empty, reader.ReadToEnd());
    }

    [Fact]
    public static void DecodingIncompleteTrailingBytesAtEof()
    {
        byte[] invalidBytes = [(byte)'a', 0xC3];
        var sequence = new ReadOnlySequence<byte>(invalidBytes);

        using (var reader = TextReader.Create(sequence, Encoding.UTF8, bufferSize: 16, ExactAllocator))
        {
            Equal("a\uFFFD", reader.ReadToEnd());
            Equal(-1, reader.Peek());
        }

        var strictEncoding = Encoding.GetEncoding("utf-8", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        using (var strictReader = TextReader.Create(sequence, strictEncoding, bufferSize: 16, ExactAllocator))
        {
            Throws<DecoderFallbackException>(() => strictReader.ReadToEnd());
        }
    }

    [Fact]
    public static void DecodingWithEmptySegments()
    {
        var part1 = "Hello, "u8.ToArray();
        var part2 = "world! 😀"u8.ToArray();

        var s0 = new ByteSegment(ReadOnlyMemory<byte>.Empty);
        var s1 = new ByteSegment(part1, s0);
        var s2 = new ByteSegment(ReadOnlyMemory<byte>.Empty, s1);
        var s3 = new ByteSegment(part2, s2);
        var s4 = new ByteSegment(ReadOnlyMemory<byte>.Empty, s3);

        var sequence = new ReadOnlySequence<byte>(s0, 0, s4, 0);

        using var reader = TextReader.Create(sequence, Encoding.UTF8, bufferSize: 4, ExactAllocator);
        Equal("Hello, world! 😀", reader.ReadToEnd());
    }

    [Fact]
    public static void DecodingSurrogatePairsWithMinimalBuffers()
    {
        const string expected = "😀🎉a😀";
        var bytes = Encoding.UTF8.GetBytes(expected);
        var sequence = ToReadOnlySequence<byte>(bytes, chunkSize: 1);

        using (var reader = TextReader.Create(sequence, Encoding.UTF8, bufferSize: 1, ExactAllocator))
        {
            var chars = new char[expected.Length];
            for (var i = 0; i < chars.Length; i++)
            {
                var ch = reader.Read();
                True(ch >= 0);
                chars[i] = (char)ch;
            }

            Equal(-1, reader.Read());
            Equal(expected, new string(chars));
        }

        // Also test Read(Span<char>) of length 1 and across a segment boundary before a surrogate pair
        var seg1 = new ByteSegment("a"u8.ToArray());
        var seg2 = new ByteSegment("😀"u8.ToArray(), seg1);
        var splitSeq = new ReadOnlySequence<byte>(seg1, 0, seg2, seg2.Memory.Length);

        using (var reader = TextReader.Create(splitSeq, Encoding.UTF8, bufferSize: 4, ExactAllocator))
        {
            Span<char> single = stackalloc char[1];
            Equal(1, reader.Read(single));
            Equal('a', single[0]);

            Equal(1, reader.Read(single));
            Equal(expected[0], single[0]);

            Equal(1, reader.Read(single));
            Equal(expected[1], single[0]);

            Equal(0, reader.Read(single));
        }
    }

    [Fact]
    public static void ReadToEndAfterPeekAndPartialRead()
    {
        const string text = "0123456789abcdefghij";
        var bytes = Encoding.UTF8.GetBytes(text);

        // Sequence fully buffered in internal buffer after Peek()
        using (var reader = TextReader.Create(new ReadOnlySequence<byte>(bytes), Encoding.UTF8, bufferSize: 64, ExactAllocator))
        {
            Equal('0', reader.Peek());
            Equal(text, reader.ReadToEnd());
            Equal(-1, reader.Peek());
            Equal(string.Empty, reader.ReadToEnd());
        }

        // ReadyToReadChars.Length > remaining sequence.Length
        using (var reader = TextReader.Create(ToReadOnlySequence<byte>(bytes, chunkSize: 15), Encoding.UTF8, bufferSize: 16, ExactAllocator))
        {
            Equal('0', reader.Read());
            Equal(text[1..], reader.ReadToEnd());
            Equal(-1, reader.Peek());
        }

        // Decoded char count > byte count via multi-char DecoderReplacementFallback
        var expandingEncoding = Encoding.GetEncoding("utf-8", EncoderFallback.ExceptionFallback, new DecoderReplacementFallback("???"));
        byte[] invalidOnly = [0xFF, 0xFF, 0xFF];
        using (var reader = TextReader.Create(new ReadOnlySequence<byte>(invalidOnly), expandingEncoding, bufferSize: 4, ExactAllocator))
        {
            Equal("?????????", reader.ReadToEnd());
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(8)]
    public static void ReadLinesAcrossSmallBuffers(int bufferSize)
    {
        var nl = Environment.NewLine;
        var text = string.Concat("first", nl, nl, "second line", nl, "third");
        var bytes = Encoding.UTF8.GetBytes(text);

        using var reader = TextReader.Create(ToReadOnlySequence<byte>(bytes, chunkSize: 2), Encoding.UTF8, bufferSize, ExactAllocator);
        Equal("first", reader.ReadLine());
        Equal(string.Empty, reader.ReadLine());
        Equal("second line", reader.ReadLine());
        Equal("third", reader.ReadLine());
        Null(reader.ReadLine());
    }

    [Fact]
    public static void CreateValidatesArgumentsEvenOnEmptySequence()
    {
        Throws<ArgumentNullException>(() => TextReader.Create(ReadOnlySequence<byte>.Empty, null!));
        Throws<ArgumentOutOfRangeException>(() => TextReader.Create(ReadOnlySequence<byte>.Empty, Encoding.UTF8, 0));
    }
}