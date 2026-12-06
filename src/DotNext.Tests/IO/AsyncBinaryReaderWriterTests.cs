using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using static System.Globalization.CultureInfo;
using DateTimeStyles = System.Globalization.DateTimeStyles;

namespace DotNext.IO;

using Buffers;
using Buffers.Binary;
using Numerics;
using Text;

public sealed partial class AsyncBinaryReaderWriterTests : Test
{
    public static TheoryData<IAsyncBinaryReaderWriterSource, Encoding> GetDataForPrimitives() => new()
    {
        { new FileSource(128), Encoding.UTF8 },
        { new FileSource(1024), Encoding.UTF8 },
        { new BufferedFileSource(128), Encoding.UTF8},
        { new BufferedFileSource(1024), Encoding.UTF8},
        { new StreamSource(), Encoding.UTF8 },
        { new PipeSource(), Encoding.UTF8 },
        { new BufferSource(), Encoding.UTF8 },
        { new ReadOnlySequenceSource(), Encoding.UTF8 },
        { new DefaultSource(), Encoding.UTF8 },
        
        { new FileSource(128), Encoding.Unicode },
        { new FileSource(1024), Encoding.Unicode },
        { new BufferedFileSource(128), Encoding.Unicode},
        { new BufferedFileSource(1024), Encoding.Unicode},
        { new StreamSource(), Encoding.Unicode },
        { new PipeSource(), Encoding.Unicode },
        { new BufferSource(), Encoding.Unicode },
        { new ReadOnlySequenceSource(), Encoding.Unicode },
        { new DefaultSource(), Encoding.Unicode }
    };

    [Theory]
    [MemberData(nameof(GetDataForPrimitives))]
    public static async Task WriteReadPrimitivesAsync(IAsyncBinaryReaderWriterSource source, Encoding encoding)
    {
        await using (source)
        {
            const byte value8 = 254;
            const short value16 = 42;
            const int value32 = int.MaxValue;
            const long value64 = long.MaxValue;
            const decimal valueM = 42M;
            const float valueF = 56.6F;
            const double valueD = 67.7D;
            var valueG = Guid.NewGuid();
            var valueDT = DateTime.Now;
            var valueDTO = DateTimeOffset.Now;
            var valueT = TimeSpan.FromMilliseconds(1024);
            var blob = RandomBytes(128);
            var memberId = new Net.Cluster.ClusterMemberId(Random.Shared);

            var writer = source.CreateWriter();
            await writer.WriteLittleEndianAsync(value16, TestToken);
            await writer.WriteLittleEndianAsync(value32, TestToken);
            await writer.WriteBigEndianAsync(value64, TestToken);
            var encodingContext = new EncodingContext(encoding, true);
            await writer.FormatAsync(value8, encodingContext, LengthFormat.LittleEndian, provider: InvariantCulture, token: TestToken);
            await writer.FormatAsync(value16, encodingContext, LengthFormat.Compressed, provider: InvariantCulture, token: TestToken);
            await writer.FormatAsync(value32, encodingContext, LengthFormat.LittleEndian, provider: InvariantCulture, token: TestToken);
            await writer.FormatAsync(value64, encodingContext, LengthFormat.BigEndian, provider: InvariantCulture, token: TestToken);
            await writer.FormatAsync(valueM, encodingContext, LengthFormat.LittleEndian, provider: InvariantCulture, token: TestToken);
            await writer.FormatAsync(valueF, encodingContext, LengthFormat.LittleEndian, provider: InvariantCulture, token: TestToken);
            await writer.FormatAsync(valueD, encodingContext, LengthFormat.LittleEndian, provider: InvariantCulture, token: TestToken);
            await writer.FormatAsync(valueG, encodingContext, LengthFormat.LittleEndian, token: TestToken);
            await writer.FormatAsync(valueG, encodingContext, LengthFormat.LittleEndian, "X", token: TestToken);
            await writer.FormatAsync(valueDT, encodingContext, LengthFormat.LittleEndian, format: "O", provider: InvariantCulture, token: TestToken);
            await writer.FormatAsync(valueDTO, encodingContext, LengthFormat.LittleEndian, format: "O", provider: InvariantCulture, token: TestToken);
            await writer.FormatAsync(valueDT, encodingContext, LengthFormat.LittleEndian, format: "O", provider: InvariantCulture, token: TestToken);
            await writer.FormatAsync(valueDTO, encodingContext, LengthFormat.LittleEndian, format: "O", provider: InvariantCulture, token: TestToken);
            await writer.FormatAsync(valueT, encodingContext, LengthFormat.LittleEndian, token: TestToken);
            await writer.FormatAsync(valueT, encodingContext, LengthFormat.LittleEndian, "G", InvariantCulture, token: TestToken);
            await writer.WriteAsync(blob, LengthFormat.Compressed, TestToken);
            await writer.WriteAsync(memberId, TestToken);

            // UTF-8
            await writer.FormatAsync(value8, LengthFormat.Compressed, format: "X", provider: InvariantCulture, token: TestToken);
            await writer.FormatAsync(value16, LengthFormat.BigEndian, provider: InvariantCulture, token: TestToken);

            if (source is IFlushable flushable)
                await flushable.FlushAsync(TestToken);

            var reader = source.CreateReader();
            Equal(value16, await reader.ReadLittleEndianAsync<short>(TestToken));
            Equal(value32, await reader.ReadLittleEndianAsync<int>(TestToken));
            Equal(value64, await reader.ReadBigEndianAsync<long>(TestToken));
            var decodingContext = new DecodingContext(encoding, true);
            Equal(value8, await reader.ParseAsync<byte>(decodingContext, LengthFormat.LittleEndian, NumberStyles.Integer, InvariantCulture, token: TestToken));
            Equal(value16, await reader.ParseAsync<short>(decodingContext, LengthFormat.Compressed, NumberStyles.Integer, InvariantCulture, token: TestToken));
            Equal(value32, await reader.ParseAsync<IFormatProvider, int>(InvariantCulture, int.Parse, decodingContext, LengthFormat.LittleEndian, token: TestToken));
            Equal(value64, await reader.ParseAsync<IFormatProvider, long>(InvariantCulture, long.Parse, decodingContext, LengthFormat.BigEndian, token: TestToken));
            Equal(valueM, await reader.ParseAsync<decimal>(decodingContext, LengthFormat.LittleEndian, NumberStyles.Float, InvariantCulture,  token: TestToken));
            Equal(valueF, await reader.ParseAsync<float>(decodingContext, LengthFormat.LittleEndian, NumberStyles.Float, InvariantCulture, token: TestToken));
            Equal(valueD, await reader.ParseAsync<double>(decodingContext, LengthFormat.LittleEndian, NumberStyles.Float, InvariantCulture, token: TestToken));
            Equal(valueG, await reader.ParseAsync(InvariantCulture, Guid.Parse, decodingContext, LengthFormat.LittleEndian, token: TestToken));
            Equal(valueG, await reader.ParseAsync(InvariantCulture, static (c, _) => Guid.ParseExact(c, "X"), decodingContext, LengthFormat.LittleEndian, token: TestToken));
            Equal(valueDT, await reader.ParseAsync(InvariantCulture, static (c, p) => DateTime.Parse(c, p, DateTimeStyles.RoundtripKind), decodingContext, LengthFormat.LittleEndian, token: TestToken));
            Equal(valueDTO, await reader.ParseAsync(InvariantCulture, static (c, p) => DateTimeOffset.Parse(c, p, DateTimeStyles.RoundtripKind), decodingContext, LengthFormat.LittleEndian, token: TestToken));
            Equal(valueDT, await reader.ParseAsync(InvariantCulture, static (c, p) => DateTime.ParseExact(c, "O", p, DateTimeStyles.RoundtripKind), decodingContext, LengthFormat.LittleEndian, token: TestToken));
            Equal(valueDTO, await reader.ParseAsync(InvariantCulture, static (c, p) => DateTimeOffset.ParseExact(c, "O", p, DateTimeStyles.RoundtripKind), decodingContext, LengthFormat.LittleEndian, token: TestToken));
            Equal(valueT, await reader.ParseAsync(InvariantCulture, TimeSpan.Parse, decodingContext, LengthFormat.LittleEndian, token: TestToken));
            Equal(valueT, await reader.ParseAsync(InvariantCulture, static (c, p) => TimeSpan.ParseExact(c, "G", p), decodingContext, LengthFormat.LittleEndian, token: TestToken));
            using var decodedBlob = await reader.ReadAsync(LengthFormat.Compressed, token: TestToken);
            Equal(blob, decodedBlob.Memory);
            Equal(memberId, await reader.ReadAsync<Net.Cluster.ClusterMemberId>(TestToken));

            // UTF-8
            Equal(value8, await reader.ParseAsync<byte>(LengthFormat.Compressed, NumberStyles.HexNumber, InvariantCulture, TestToken));
            Equal(value16, await reader.ParseAsync<short>(LengthFormat.BigEndian, InvariantCulture, TestToken));
        }
    }

    public static TheoryData<IAsyncBinaryReaderWriterSource, Encoding, LengthFormat> GetDataForStringEncoding() => new()
    {
        { new StreamSource(), Encoding.UTF8, LengthFormat.Compressed },
        { new StreamSource(), Encoding.UTF8, LengthFormat.LittleEndian },
        { new StreamSource(), Encoding.UTF8, LengthFormat.BigEndian },
        { new StreamSource(), Encoding.UTF8, LengthFormat.LittleEndian },

        { new BufferSource(), Encoding.UTF8, LengthFormat.Compressed },
        { new BufferSource(), Encoding.UTF8, LengthFormat.LittleEndian },
        { new BufferSource(), Encoding.UTF8, LengthFormat.BigEndian },
        { new BufferSource(), Encoding.UTF8, LengthFormat.LittleEndian },

        { new PipeSource(), Encoding.UTF8, LengthFormat.Compressed },
        { new PipeSource(), Encoding.UTF8, LengthFormat.LittleEndian },
        { new PipeSource(), Encoding.UTF8, LengthFormat.BigEndian },
        { new PipeSource(), Encoding.UTF8, LengthFormat.LittleEndian },

        { new ReadOnlySequenceSource(), Encoding.UTF8, LengthFormat.Compressed },
        { new ReadOnlySequenceSource(), Encoding.UTF8, LengthFormat.LittleEndian },
        { new ReadOnlySequenceSource(), Encoding.UTF8, LengthFormat.BigEndian },
        { new ReadOnlySequenceSource(), Encoding.UTF8, LengthFormat.LittleEndian },
    };

    [Theory]
    [MemberData(nameof(GetDataForStringEncoding))]
    public static async Task WriteReadStringAsync(IAsyncBinaryReaderWriterSource source, Encoding encoding, LengthFormat lengthFormat)
    {
        await using (source)
        {
            const string value = "Hello, world!&*(@&*(fghjwgfwffgw Привет, мир!";
            var writer = source.CreateWriter();
            await writer.EncodeAsync(value.AsMemory(), encoding, lengthFormat, TestToken);

            if (source is IFlushable)
                await ((IFlushable)source).FlushAsync(TestToken);

            var reader = source.CreateReader();
            using var result = await reader.DecodeAsync(encoding, lengthFormat, token: TestToken);
            Equal(value, result.ToString());
        }
    }

    [Theory]
    [MemberData(nameof(GetDataForStringEncoding))]
    public static async Task WriteReadString2Async(IAsyncBinaryReaderWriterSource source, Encoding encoding, LengthFormat lengthFormat)
    {
        await using (source)
        {
            const string value = "Hello, world!&*(@&*(fghjwgfwffgw Привет, мир!";
            var writer = source.CreateWriter();
            await writer.EncodeAsync(value.AsMemory(), encoding, lengthFormat, TestToken);

            if (source is IFlushable)
                await ((IFlushable)source).FlushAsync(TestToken);

            var reader = source.CreateReader();
            Memory<char> charBuffer = new char[9];

            var bufferWriter = new ArrayBufferWriter<char>(value.Length);
            await foreach (var chunk in reader.DecodeAsync(encoding, lengthFormat, charBuffer, TestToken))
                bufferWriter.Write(chunk.Span);

            Equal(value, bufferWriter.WrittenSpan.ToString());
        }
    }

    [Theory]
    [MemberData(nameof(GetSources))]
    public static async Task EncodeInvalidSurrogates(IAsyncBinaryReaderWriterSource source)
    {
        await using (source)
        {
            // the lone low surrogate is the last char that fits into 512-byte buffer, so its replacement doesn't fit
            var text1 = new string('a', 510) + "\uDC00";

            // the lone high surrogate at the end is kept by the encoder until flush
            var text2 = new string('a', 1000) + "\uD800";

            var context = new EncodingContext(Encoding.UTF8, reuseEncoder: true);
            var writer = source.CreateWriter();
            await writer.EncodeAsync(text1.AsMemory(), context, lengthFormat: null, TestToken);
            await writer.EncodeAsync(text2.AsMemory(), context, lengthFormat: null, TestToken);
            await writer.EncodeAsync("x".AsMemory(), context, LengthFormat.LittleEndian, TestToken);

            if (source is IFlushable)
                await ((IFlushable)source).FlushAsync(TestToken);

            byte[] expected = [.. Encoding.UTF8.GetBytes(text1), .. Encoding.UTF8.GetBytes(text2), 1, 0, 0, 0, (byte)'x'];
            var actual = new byte[expected.Length];
            await source.CreateReader().ReadAsync(actual, TestToken);
            Equal(expected, actual);
        }
    }

    public static TheoryData<IAsyncBinaryReaderWriterSource> GetAllSources() =>
    [
        new StreamSource(),
        new PipeSource(),
        new BufferSource(),
        new DefaultSource(),
        new ReadOnlySequenceSource(),
        new FileSource(128),
        new BufferedFileSource(128)
    ];

    private static async Task CompleteWritingAsync(IAsyncBinaryReaderWriterSource source)
    {
        if (source is IFlushable flushable)
            await flushable.FlushAsync(TestToken);

        if (source is PipeSource pipe)
            await pipe.CompleteWriterAsync();
    }

    [Theory]
    [MemberData(nameof(GetAllSources))]
    public static async Task DecodeInvalidBytesReturnsBuffer(IAsyncBinaryReaderWriterSource source)
    {
        await using (source)
        {
            await source.CreateWriter().WriteAsync(new byte[] { 0xFF, 0xFE, 0xFD }, LengthFormat.LittleEndian, TestToken);
            await CompleteWritingAsync(source);

            var encoding = Encoding.GetEncoding("utf-8", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            var allocator = new TrackingAllocator<char>();
            await ThrowsAsync<DecoderFallbackException>(async () =>
            {
                using var result = await source.CreateReader().DecodeAsync(new(encoding, reuseDecoder: false), LengthFormat.LittleEndian, allocator.Allocator, TestToken);
            });

            Equal(1, allocator.Rented);
            Equal(1, allocator.Returned);
        }
    }

    [Theory]
    [MemberData(nameof(GetAllSources))]
    public static async Task ReadTruncatedBlockReturnsBuffer(IAsyncBinaryReaderWriterSource source)
    {
        await using (source)
        {
            var writer = source.CreateWriter();
            await writer.WriteLittleEndianAsync(10, TestToken);
            await writer.WriteAsync(new byte[5], lengthFormat: null, TestToken);
            await CompleteWritingAsync(source);

            var allocator = new TrackingAllocator<byte>();
            await ThrowsAsync<EndOfStreamException>(async () =>
            {
                using var result = await source.CreateReader().ReadAsync(LengthFormat.LittleEndian, allocator.Allocator, TestToken);
            });

            Equal(allocator.Rented, allocator.Returned);
        }
    }

    [Theory]
    [MemberData(nameof(GetAllSources))]
    public static async Task ReadLargeValues(IAsyncBinaryReaderWriterSource source)
    {
        var expected = LargeFormattable.Create(RandomBytes(LargeFormattable.Size));

        await using (source)
        {
            var writer = source.CreateWriter();
            await writer.WriteAsync(expected, TestToken);

            // BigInteger is not well-known integer type
            await writer.WriteLittleEndianAsync(new BigInteger(42), TestToken);
            await writer.WriteBigEndianAsync(new BigInteger(-123), TestToken);
            await writer.WriteAsync(expected, TestToken);
            await CompleteWritingAsync(source);

            var reader = source.CreateReader();
            Equal(expected.ToArray(), (await reader.ReadAsync<LargeFormattable>(TestToken)).ToArray());
            Equal(new BigInteger(42), await reader.ReadLittleEndianAsync<BigInteger>(TestToken));
            Equal(new BigInteger(-123), await reader.ReadBigEndianAsync<BigInteger>(TestToken));
            Equal(expected.ToArray(), (await reader.ReadAsync<LargeFormattable>(TestToken)).ToArray());
        }
    }

    [Theory]
    [MemberData(nameof(GetAllSources))]
    public static async Task ReadTruncatedLargeValue(IAsyncBinaryReaderWriterSource source)
    {
        await using (source)
        {
            await source.CreateWriter().WriteAsync(new byte[10], lengthFormat: null, TestToken);
            await CompleteWritingAsync(source);

            await ThrowsAsync<EndOfStreamException>(source.CreateReader().ReadAsync<LargeFormattable>(TestToken).AsTask);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(400)]
    public static void SequenceReaderReadsLargeValues(int chunkSize)
    {
        var expected = LargeFormattable.Create(RandomBytes(LargeFormattable.Size));
        var number = Encoding.UTF8.GetBytes(new string('0', 297) + "042");

        var integerSize = BigInteger.MaxByteCount;
        var bytes = new List<byte>(expected.ToArray()) { 42 };
        bytes.AddRange(Enumerable.Repeat<byte>(0, integerSize - 1)); // 42 in little-endian
        bytes.AddRange(Enumerable.Repeat<byte>(0xFF, integerSize - 1));
        bytes.Add(0x85); // -123 in big-endian
        bytes.AddRange(BitConverter.GetBytes(number.Length)); // little-endian on test platforms
        bytes.AddRange(number);
        bytes.Add(0xFF);

        var memory = bytes.ToArray().AsMemory();
        var reader = new SequenceReader(chunkSize > 0 ? ToReadOnlySequence<byte>(memory, chunkSize) : new(memory));

        Equal(expected.ToArray(), reader.Read<LargeFormattable>().ToArray());
        Equal(new BigInteger(42), reader.ReadLittleEndian<BigInteger>());
        Equal(new BigInteger(-123), reader.ReadBigEndian<BigInteger>());
        Equal(42, reader.Parse<int>(LengthFormat.LittleEndian, InvariantCulture));
        Equal(1L, reader.RemainingSequence.Length);

        // not enough data, the position must not be changed
        var position = reader.Position;
        Throws<EndOfStreamException>(() => reader.Read<LargeFormattable>());
        Equal(position, reader.Position);
    }

    public static TheoryData<IAsyncBinaryReaderWriterSource> GetSources() =>
    [
        new StreamSource(),
        new PipeSource(),
        new BufferSource(),
        new DefaultSource(),
        new BufferedFileSource(128)
    ];

    [Theory]
    [MemberData(nameof(GetSources))]
    public static async Task CopyFromStreamToStream(IAsyncBinaryReaderWriterSource source)
    {
        var content = new byte[] { 1, 2, 3 };

        await using (source)
        {
            using (var sourceStream = new MemoryStream(content, false))
            {
                var writer = source.CreateWriter();
                await writer.CopyFromAsync(sourceStream, token: TestToken);
                switch (source)
                {
                    case PipeSource pipe:
                        await pipe.CompleteWriterAsync();
                        break;
                    case IFlushable flushable:
                        await flushable.FlushAsync(TestToken);
                        break;
                }

                var reader = source.CreateReader();
                using var destStream = new MemoryStream(256);
                await reader.CopyToAsync(destStream, token: TestToken);
                Equal(content, destStream.ToArray());
            }
        }
    }

    [Theory]
    [MemberData(nameof(GetSources))]
    public static async Task CopyFromStreamToStreamWithLength(IAsyncBinaryReaderWriterSource source)
    {
        var content = new byte[] { 1, 2, 3 };

        await using (source)
        {
            using var sourceStream = new MemoryStream(content, false);
            var writer = source.CreateWriter();
            await writer.CopyFromAsync(sourceStream, sourceStream.Length, TestToken);
            switch (source)
            {
                case PipeSource pipe:
                    await pipe.CompleteWriterAsync();
                    break;
                case IFlushable flushable:
                    await flushable.FlushAsync(TestToken);
                    break;
            }

            var reader = source.CreateReader();
            using var destStream = new MemoryStream(256);
            await reader.CopyToAsync(destStream, sourceStream.Length, TestToken);
            Equal(content, destStream.ToArray());
        }
    }

    [Theory]
    [MemberData(nameof(GetSources))]
    public static async Task CopyFromStreamToConsumer(IAsyncBinaryReaderWriterSource source)
    {
        var content = new byte[] { 1, 2, 3 };

        await using (source)
        {
            using (var sourceStream = new MemoryStream(content, false))
            {
                var writer = source.CreateWriter();
                await writer.CopyFromAsync(sourceStream, token: TestToken);
                switch (source)
                {
                    case PipeSource pipe:
                        await pipe.CompleteWriterAsync();
                        break;
                    case IFlushable flushable:
                        await flushable.FlushAsync(TestToken);
                        break;
                }

                var reader = source.CreateReader();
                using var destStream = new MemoryStream(256);
                await reader.CopyToAsync<StreamConsumer>(destStream, token: TestToken);
                Equal(content, destStream.ToArray());
            }
        }
    }

    [Theory]
    [MemberData(nameof(GetSources))]
    public static async Task CopyFromStreamToConsumerWithLength(IAsyncBinaryReaderWriterSource source)
    {
        var content = new byte[] { 1, 2, 3 };

        await using (source)
        {
            using var sourceStream = new MemoryStream(content, false);
            var writer = source.CreateWriter();
            await writer.CopyFromAsync(sourceStream, sourceStream.Length, TestToken);
            switch (source)
            {
                case PipeSource pipe:
                    await pipe.CompleteWriterAsync();
                    break;
                case IFlushable flushable:
                    await flushable.FlushAsync(TestToken);
                    break;
            }

            var reader = source.CreateReader();
            using var destStream = new MemoryStream(256);
            await reader.CopyToAsync<StreamConsumer>(destStream, sourceStream.Length, TestToken);
            Equal(content, destStream.ToArray());
        }
    }

    [Theory]
    [MemberData(nameof(GetSources))]
    public static async Task CopyFromStreamToBuffer(IAsyncBinaryReaderWriterSource source)
    {
        var content = new byte[] { 1, 2, 3 };

        await using (source)
        {
            using (var sourceStream = new MemoryStream(content, false))
            {
                var writer = source.CreateWriter();
                await writer.CopyFromAsync(sourceStream, token: TestToken);
                switch (source)
                {
                    case PipeSource pipe:
                        await pipe.CompleteWriterAsync();
                        break;
                    case IFlushable flushable:
                        await flushable.FlushAsync(TestToken);
                        break;
                }

                var reader = source.CreateReader();
                var destination = new ArrayBufferWriter<byte>(256);
                await reader.CopyToAsync(destination, token: TestToken);
                Equal(content, destination.WrittenSpan);
            }
        }
    }

    [Theory]
    [MemberData(nameof(GetSources))]
    public static async Task CopyFromStreamToBufferWithLength(IAsyncBinaryReaderWriterSource source)
    {
        var content = new byte[] { 1, 2, 3 };

        await using (source)
        {
            using var sourceStream = new MemoryStream(content, false);
            var writer = source.CreateWriter();
            await writer.CopyFromAsync(sourceStream, sourceStream.Length, TestToken);
            switch (source)
            {
                case PipeSource pipe:
                    await pipe.CompleteWriterAsync();
                    break;
                case IFlushable flushable:
                    await flushable.FlushAsync(TestToken);
                    break;
            }

            var reader = source.CreateReader();
            var destination = new ArrayBufferWriter<byte>(256);
            await reader.CopyToAsync(destination, sourceStream.Length, TestToken);
            Equal(content, destination.WrittenSpan);
        }
    }

    [Theory]
    [MemberData(nameof(GetSources))]
    public static async Task SkipContent(IAsyncBinaryReaderWriterSource source)
    {
        await using (source)
        {
            var writer = source.CreateWriter();
            await writer.WriteAsync(new byte[] { 1, 2, 3 }, token: TestToken);
            await writer.WriteAsync(new byte[] { 4, 5, 6 },  token: TestToken);
            switch (source)
            {
                case PipeSource pipe:
                    await pipe.CompleteWriterAsync();
                    break;
                case IFlushable flushable:
                    await flushable.FlushAsync(TestToken);
                    break;
            }

            var reader = source.CreateReader();
            Memory<byte> buffer = new byte[3];
            await reader.SkipAsync(3, TestToken);
            await reader.ReadAsync(buffer, TestToken);
            Equal(4, buffer.Span[0]);
            Equal(5, buffer.Span[1]);
            Equal(6, buffer.Span[2]);
            await ThrowsAsync<EndOfStreamException>(() => reader.SkipAsync(3, TestToken).AsTask());
        }
    }

    [Fact]
    public static void EmptyReader()
    {
        var reader = IAsyncBinaryReader.Empty;
        True(reader.TryGetSequence(out var sequence));
        True(sequence.IsEmpty);
        True(reader.TryGetRemainingBytesCount(out var remainingCount));
        Equal(0L, remainingCount);
        True(reader.SkipAsync(0, TestToken).IsCompletedSuccessfully);
        True(reader.CopyToAsync(Stream.Null, token: TestToken).IsCompletedSuccessfully);
        True(reader.CopyToAsync(new ArrayBufferWriter<byte>(), token: TestToken).IsCompletedSuccessfully);
        True(reader.CopyToAsync(new StreamConsumer(Stream.Null), token: TestToken).IsCompletedSuccessfully);
        True(reader.ReadAsync<DummyReader>(new(false), TestToken).IsCompletedSuccessfully);
        Throws<EndOfStreamException>(() => reader.ReadAsync<Blittable<int>>(TestToken).Result);
        Throws<EndOfStreamException>(() => reader.ReadAsync(new byte[2].AsMemory(), TestToken).GetAwaiter().GetResult());
        Throws<EndOfStreamException>(() => reader.SkipAsync(10, TestToken).GetAwaiter().GetResult());
        True(reader.ReadAsync(Memory<byte>.Empty, TestToken).IsCompletedSuccessfully);
        Throws<EndOfStreamException>(() => reader.ReadLittleEndianAsync<short>(TestToken).Result);
        Throws<EndOfStreamException>(() => reader.ReadAsync<DummyReader>(new(true), TestToken).Result);

        Throws<EndOfStreamException>(() => reader.DecodeAsync(default, LengthFormat.LittleEndian, token: TestToken).Result);
        Throws<EndOfStreamException>(() => reader.ParseAsync<byte>(LengthFormat.LittleEndian, token: TestToken).Result);
        Throws<EndOfStreamException>(() => reader.ParseAsync<byte>(LengthFormat.LittleEndian, NumberStyles.Integer, token: TestToken).Result);
        Throws<EndOfStreamException>(() => reader.ParseAsync<byte>(default, LengthFormat.LittleEndian, NumberStyles.Integer, token: TestToken).Result);
        Throws<EndOfStreamException>(() => reader.ParseAsync<IFormatProvider, byte>(InvariantCulture, byte.Parse, default, LengthFormat.LittleEndian, token: TestToken).Result);
    }

    [Fact]
    public static async Task EmptyReaderAsync()
    {
        await using var ms = new MemoryStream();
        var reader = IAsyncBinaryReader.Empty;
        await reader.CopyToAsync(ms, token: TestToken);
        Equal(0, ms.Length);

        var writer = new ArrayBufferWriter<byte>();
        await reader.CopyToAsync(writer, token: TestToken);
        Equal(0, writer.WrittenCount);
    }

    [Fact]
    public static async Task DefaultWriterCoalescingAndTinyBuffers()
    {
        // EncodeAsync fits length + payload in 3-byte Buffer -> single AdvanceAsync
        await using var ms1 = new MemoryStream();
        var writer1 = new CountingDefaultWriter(ms1, new byte[3]);
        Equal(3L, await writer1.As<IAsyncBinaryWriter>().EncodeAsync("ab".AsMemory(), Encoding.UTF8, LengthFormat.Compressed, TestToken));
        Equal(1, writer1.AdvanceCount);
        Equal([2, (byte)'a', (byte)'b'], ms1.ToArray());

        // WriteAsync fits length + payload in 4-byte Buffer -> single AdvanceAsync
        await using var ms2 = new MemoryStream();
        var writer2 = new CountingDefaultWriter(ms2, new byte[4]);
        await writer2.As<IAsyncBinaryWriter>().WriteAsync(new byte[] { 7, 8, 9 }, LengthFormat.Compressed, TestToken);
        Equal(1, writer2.AdvanceCount);
        Equal([3, 7, 8, 9], ms2.ToArray());

        // EncodeAsync on 1-byte Buffer (smaller than maxByteCount and compressed prefix)
        await using var ms3 = new MemoryStream();
        var writer3 = new CountingDefaultWriter(ms3, new byte[1]);
        var written = await writer3.As<IAsyncBinaryWriter>().EncodeAsync("a😀b".AsMemory(), Encoding.UTF8, LengthFormat.Compressed, TestToken);
        Equal(ms3.Length, written);
        ms3.Position = 0L;
        using var decoded = await ms3.DecodeAsync(Encoding.UTF8, LengthFormat.Compressed, new byte[16], token: TestToken);
        Equal("a😀b", decoded.Span.ToString());

        // Empty string without lengthFormat does not call AdvanceAsync
        Equal(0L, await writer3.As<IAsyncBinaryWriter>().EncodeAsync(ReadOnlyMemory<char>.Empty, Encoding.UTF8, lengthFormat: null, TestToken));
    }

    [Fact]
    public static async Task DefaultWriterEncodeStatefulDoesNotFlushEarly()
    {
        var encoding = new StatefulEncoding();

        await using var msFragment = new MemoryStream();
        var fragmentWriter = new CountingDefaultWriter(msFragment, new byte[3]);
        var written1 = await fragmentWriter.As<IAsyncBinaryWriter>().EncodeAsync("abcdef".AsMemory(), encoding, lengthFormat: null, TestToken);
        Equal(written1, msFragment.Length);
        Equal("abcdef!", Encoding.ASCII.GetString(msFragment.ToArray()));

        // Buffer smaller than maxByteCount (2): exercises EncodeSingleCharAsync
        await using var msSingleChar = new MemoryStream();
        var singleCharWriter = new CountingDefaultWriter(msSingleChar, new byte[1]);
        var written2 = await singleCharWriter.As<IAsyncBinaryWriter>().EncodeAsync("abcdef".AsMemory(), encoding, lengthFormat: null, TestToken);
        Equal(written2, msSingleChar.Length);
        Equal("abcdef!", Encoding.ASCII.GetString(msSingleChar.ToArray()));
    }

    [Fact]
    public static async Task DefaultWriterFormatISpanFormattableUsesStackallocAndAllocator()
    {
        // Fast path: fits in stackalloc + Buffer -> 0 allocator calls, 1 AdvanceAsync
        var allocator1 = new TrackingAllocator<char>();
        await using var ms1 = new MemoryStream();
        var writer1 = new CountingDefaultWriter(ms1, new byte[64]);
        var written1 = await writer1.As<IAsyncBinaryWriter>().FormatAsync(42, Encoding.UTF8, LengthFormat.Compressed, provider: InvariantCulture, allocator: allocator1.Allocator, token: TestToken);
        Equal(3L, written1);
        Equal(0, allocator1.Rented);
        Equal(1, writer1.AdvanceCount);
        Equal([2, (byte)'4', (byte)'2'], ms1.ToArray());

        // Fast path with lengthFormat: null -> 0 allocator calls, 1 AdvanceAsync, no length prefix
        var allocatorNull = new TrackingAllocator<char>();
        await using var msNull = new MemoryStream();
        var writerNull = new CountingDefaultWriter(msNull, new byte[64]);
        var writtenNull = await writerNull.As<IAsyncBinaryWriter>().FormatAsync(99, Encoding.UTF8, lengthFormat: null, provider: InvariantCulture, allocator: allocatorNull.Allocator, token: TestToken);
        Equal(2L, writtenNull);
        Equal(0, allocatorNull.Rented);
        Equal(1, writerNull.AdvanceCount);
        Equal([(byte)'9', (byte)'9'], msNull.ToArray());

        // Fits in stackalloc but exceeds 4-byte Buffer -> uses allocator once and returns it
        var allocator2 = new TrackingAllocator<char>();
        await using var ms2 = new MemoryStream();
        var writer2 = new CountingDefaultWriter(ms2, new byte[4]);
        var written2 = await writer2.As<IAsyncBinaryWriter>().FormatAsync(123456, Encoding.UTF8, LengthFormat.Compressed, provider: InvariantCulture, allocator: allocator2.Allocator, token: TestToken);
        Equal(7L, written2);
        Equal(1, allocator2.Rented);
        Equal(1, allocator2.Returned);
        ms2.Position = 0L;
        Equal(123456, await ms2.ParseAsync<int>(LengthFormat.Compressed, new byte[16], InvariantCulture, TestToken));

        // Exceeds stackalloc threshold (256 chars) -> falls back to FormatSlowAsync using allocator
        var allocator3 = new TrackingAllocator<char>();
        await using var ms3 = new MemoryStream();
        var writer3 = new CountingDefaultWriter(ms3, new byte[64]);
        var largeSpanValue = new LargeSpanFormattable('z', 400);
        var written3 = await writer3.As<IAsyncBinaryWriter>().FormatAsync(largeSpanValue, Encoding.UTF8, LengthFormat.Compressed, allocator: allocator3.Allocator, token: TestToken);
        Equal(402L, written3);
        True(allocator3.Rented > 0);
        Equal(allocator3.Rented, allocator3.Returned);
        ms3.Position = 0L;
        using var decoded = await ms3.DecodeAsync(Encoding.UTF8, LengthFormat.Compressed, new byte[16], token: TestToken);
        Equal(new string('z', 400), decoded.Span.ToString());
    }

    [Fact]
    public static async Task DefaultWriterFormatUtf8CompressedAndSmallBuffer()
    {
        // Tight 3-byte Buffer for Compressed "42" -> single AdvanceAsync
        await using var ms1 = new MemoryStream();
        var writer1 = new CountingDefaultWriter(ms1, new byte[3]);
        Equal(3, await writer1.As<IAsyncBinaryWriter>().FormatAsync(42, LengthFormat.Compressed, provider: InvariantCulture, token: TestToken));
        Equal(1, writer1.AdvanceCount);
        Equal([2, (byte)'4', (byte)'2'], ms1.ToArray());

        // >= 128 bytes fitting in Buffer -> single AdvanceAsync via right shift
        var value130 = new RepeatedUtf8Formattable('k', 130);
        await using var ms2 = new MemoryStream();
        var writer2 = new CountingDefaultWriter(ms2, new byte[135]);
        Equal(132, await writer2.As<IAsyncBinaryWriter>().FormatAsync(value130, LengthFormat.Compressed, token: TestToken));
        Equal(1, writer2.AdvanceCount);
        ms2.Position = 0L;
        using var decoded2 = await ms2.DecodeAsync(Encoding.UTF8, LengthFormat.Compressed, new byte[16], token: TestToken);
        Equal(new string('k', 130), decoded2.Span.ToString());

        // Exceeds Buffer -> FormatSlowAsync fallback
        await using var ms3 = new MemoryStream();
        var writer3 = new CountingDefaultWriter(ms3, new byte[10]);
        Equal(132, await writer3.As<IAsyncBinaryWriter>().FormatAsync(value130, LengthFormat.Compressed, token: TestToken));
        ms3.Position = 0L;
        using var decoded3 = await ms3.DecodeAsync(Encoding.UTF8, LengthFormat.Compressed, new byte[16], token: TestToken);
        Equal(new string('k', 130), decoded3.Span.ToString());

        // Empty payload on Buffer smaller than LittleEndian length size (2 < 4) -> falls back to FormatSlowAsync cleanly
        var emptyValue = new RepeatedUtf8Formattable('k', 0);
        await using var ms4 = new MemoryStream();
        var writer4 = new CountingDefaultWriter(ms4, new byte[2]);
        Equal(4, await writer4.As<IAsyncBinaryWriter>().FormatAsync(emptyValue, LengthFormat.LittleEndian, token: TestToken));
        Equal([0, 0, 0, 0], ms4.ToArray());
    }
}

file sealed class CountingDefaultWriter(Stream stream, Memory<byte> buffer) : IAsyncBinaryWriter
{
    private readonly IAsyncBinaryWriter inner = IAsyncBinaryWriter.Create(stream, buffer);

    internal int AdvanceCount;

    Memory<byte> IAsyncBinaryWriter.Buffer => inner.Buffer;

    ValueTask IAsyncBinaryWriter.AdvanceAsync(int bytesWritten, CancellationToken token)
    {
        AdvanceCount++;
        return inner.AdvanceAsync(bytesWritten, token);
    }
}

file sealed class LargeSpanFormattable(char ch, int count) : ISpanFormattable
{
    public string ToString(string format, IFormatProvider formatProvider) => new(ch, count);

    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider provider)
    {
        if (destination.Length < count)
        {
            charsWritten = 0;
            return false;
        }

        destination.Slice(0, count).Fill(ch);
        charsWritten = count;
        return true;
    }
}

file sealed class RepeatedUtf8Formattable(char ch, int count) : IUtf8SpanFormattable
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

file sealed class StatefulEncoding : Encoding
{
    public override int GetByteCount(char[] chars, int index, int count) => count + 1;

    public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex)
        => GetBytes(chars.AsSpan(charIndex, charCount), bytes.AsSpan(byteIndex));

    public override int GetBytes(ReadOnlySpan<char> chars, Span<byte> bytes)
    {
        for (var i = 0; i < chars.Length; i++)
            bytes[i] = (byte)chars[i];

        bytes[chars.Length] = (byte)'!';
        return chars.Length + 1;
    }

    public override int GetCharCount(byte[] bytes, int index, int count) => count;

    public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex) => byteCount;

    public override int GetMaxByteCount(int charCount) => charCount + 1;

    public override int GetMaxCharCount(int byteCount) => byteCount;

    public override Encoder GetEncoder() => new MarkerEncoder();

    private sealed class MarkerEncoder : Encoder
    {
        private bool trailerPending;

        public override int GetByteCount(char[] chars, int index, int count, bool flush) => count + (flush ? 1 : 0);

        public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex, bool flush)
            => GetBytes(chars.AsSpan(charIndex, charCount), bytes.AsSpan(byteIndex), flush);

        public override void Convert(ReadOnlySpan<char> chars, Span<byte> bytes, bool flush, out int charsUsed, out int bytesUsed, out bool completed)
        {
            var toCopy = int.Min(chars.Length, bytes.Length);
            for (var i = 0; i < toCopy; i++)
                bytes[i] = (byte)chars[i];

            charsUsed = toCopy;
            bytesUsed = toCopy;

            if (flush && toCopy == chars.Length)
            {
                if (bytes.Length > toCopy)
                {
                    bytes[toCopy] = (byte)'!';
                    bytesUsed++;
                    trailerPending = false;
                    completed = true;
                }
                else
                {
                    trailerPending = true;
                    completed = false;
                }
            }
            else if (flush && trailerPending && bytes.Length > 0 && toCopy == 0)
            {
                bytes[0] = (byte)'!';
                bytesUsed = 1;
                trailerPending = false;
                completed = true;
            }
            else
            {
                completed = toCopy == chars.Length && !trailerPending;
            }
        }
    }
}

file sealed class TrackingAllocator<T>
{
    internal int Rented, Returned;

    internal MemoryAllocator<T> Allocator => length => new(Rent, length);

    private IMemoryOwner<T> Rent(int length)
    {
        Rented++;
        return new Owner(this, length);
    }

    private sealed class Owner(TrackingAllocator<T> allocator, int length) : IMemoryOwner<T>
    {
        public Memory<T> Memory { get; } = new T[length];

        public void Dispose() => allocator.Returned++;
    }
}

file readonly struct DummyReader(bool hasLength) : IBufferReader
{
    int IBufferReader.RemainingBytes => hasLength ? 1 : 0;

    void IBufferReader.Apply(ReadOnlySpan<byte> span) => Assert.Fail("Should never be called");
}

[InlineArray(LargeSize)]
file struct LargeFormattable : IBinaryFormattable<LargeFormattable>
{
    // larger than the inline buffer used for small values
    private const int LargeSize = 300;

    private byte element;

    public static int Size => LargeSize;

    public void Format(Span<byte> destination) => ((ReadOnlySpan<byte>)this).CopyTo(destination);

    public static LargeFormattable Parse(ReadOnlySpan<byte> source)
    {
        var result = new LargeFormattable();
        source.CopyTo(result);
        return result;
    }

    public static LargeFormattable Create(ReadOnlySpan<byte> source) => Parse(source);

    public readonly byte[] ToArray() => ((ReadOnlySpan<byte>)this).ToArray();
}