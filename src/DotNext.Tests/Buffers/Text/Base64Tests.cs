using System.Buffers;
using System.Text;

namespace DotNext.Buffers.Text;

using IO;

public sealed class Base64Tests : Test
{
    [Theory]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(63)]
    public static void DecodeBase64BytesToMemoryBlock(int size)
    {
        var expected = RandomBytes(size);
        ReadOnlySpan<byte> base64 = Encoding.UTF8.GetBytes(Convert.ToBase64String(expected));
        var decoder = new Base64Decoder();
        using var actual = decoder.DecodeFromUtf8(base64);
        False(decoder.NeedMoreData);

        Equal(expected, actual.Span);
    }

    [Fact]
    public static void DecodePartiallyUtf8()
    {
        var decoder = new Base64Decoder();
        var writer = new ArrayBufferWriter<byte>();
        decoder.DecodeFromUtf8("AB"u8, writer);
        True(decoder.NeedMoreData);
        Equal(0, writer.WrittenCount);

        decoder.DecodeFromUtf8("CDEFGH"u8, writer);
        False(decoder.NeedMoreData);
        Equal("ABCDEFGH", Convert.ToBase64String(writer.WrittenSpan));
    }
    
    [Fact]
    public static void DecodePartiallyUtf16()
    {
        var decoder = new Base64Decoder();
        var writer = new ArrayBufferWriter<byte>();
        decoder.DecodeFromUtf16("AB", writer);
        True(decoder.NeedMoreData);
        Equal(0, writer.WrittenCount);

        decoder.DecodeFromUtf16("CDEFGH", writer);
        False(decoder.NeedMoreData);
        Equal("ABCDEFGH", Convert.ToBase64String(writer.WrittenSpan));
    }

    [Fact]
    public static void EncodePartiallyUtf8()
    {
        var encoder = new Base64Encoder();
        var writer = new ArrayBufferWriter<byte>();

        encoder.EncodeToUtf8([0, 16], writer);
        True(encoder.HasBufferedData);
        Equal(0, writer.WrittenCount);

        encoder.EncodeToUtf8([131, 16, 81, 135], writer);
        False(encoder.HasBufferedData);
        Equal([0, 16, 131, 16, 81, 135], Convert.FromBase64String(Encoding.UTF8.GetString(writer.WrittenSpan)));
    }
    
    [Fact]
    public static void EncodePartiallyUtf16()
    {
        var encoder = new Base64Encoder();
        var writer = new ArrayBufferWriter<char>();

        encoder.EncodeToUtf16([0, 16], writer);
        True(encoder.HasBufferedData);
        Equal(0, writer.WrittenCount);

        encoder.EncodeToUtf16([131, 16, 81, 135], writer);
        False(encoder.HasBufferedData);
        Equal([0, 16, 131, 16, 81, 135], Convert.FromBase64String(writer.WrittenSpan.ToString()));
    }

    [Theory]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(63)]
    public static void DecodeBase64CharsToMemoryBlock(int size)
    {
        var expected = RandomBytes(size);
        ReadOnlySpan<char> base64 = Convert.ToBase64String(expected);
        var decoder = new Base64Decoder();
        using var actual = decoder.DecodeFromUtf16(base64);
        False(decoder.NeedMoreData);

        Equal(expected, actual.Span);
    }

    [Theory]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(512)]
    [InlineData(1024)]
    public static void EncodeToBufferWriterUtf8(int size)
    {
        var expected = RandomBytes(size);

        var encoder = new Base64Encoder();
        False(encoder.HasBufferedData);
        var writer = new ArrayBufferWriter<byte>();

        encoder.EncodeToUtf8(expected.AsSpan(0, size / 2), writer, flush: false);
        encoder.EncodeToUtf8(expected.AsSpan().Slice(size / 2), writer, flush: true);
        Equal(0, encoder.BufferedData.Length);

        var decoder = new Base64Decoder();
        using var actual = decoder.DecodeFromUtf8(writer.WrittenSpan);

        Equal(expected, actual.Span);
    }

    [Theory]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(512)]
    [InlineData(1024)]
    public static void EncodeToBufferWriterUtf16(int size)
    {
        var expected = RandomBytes(size);

        var encoder = new Base64Encoder();
        var writer = new ArrayBufferWriter<char>();

        encoder.EncodeToUtf16(expected.AsSpan(0, size / 2), writer, flush: false);
        encoder.EncodeToUtf16(expected.AsSpan().Slice(size / 2), writer, flush: true);

        var decoder = new Base64Decoder();
        using var actual = decoder.DecodeFromUtf16(writer.WrittenSpan);

        Equal(expected, actual.Span);
    }

    [Theory]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(512)]
    [InlineData(1024)]
    public static void EncodeToUtf8(int size)
    {
        var expected = RandomBytes(size);

        var encoder = new Base64Encoder();
        using var base64 = encoder.EncodeToUtf8(expected, flush: true);

        var decoder = new Base64Decoder();
        using var actual = decoder.DecodeFromUtf8(base64.Span);

        Equal(expected, actual.Span);
    }

    [Theory]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(512)]
    [InlineData(1024)]
    public static void EncodeToUtf16(int size)
    {
        var expected = RandomBytes(size);

        var encoder = new Base64Encoder();
        using var base64 = encoder.EncodeToUtf16(expected, flush: true);

        var decoder = new Base64Decoder();
        using var actual = decoder.DecodeFromUtf16(base64.Span);

        Equal(expected, actual.Span);
    }

    [Fact]
    public static void FlushToBytes()
    {
        var encoder = new Base64Encoder();
        var writer = new ArrayBufferWriter<byte>();
        byte[] expected = [1, 2];

        encoder.EncodeToUtf8(expected, writer, flush: false);
        True(encoder.HasBufferedData);

        Equal(2, encoder.BufferedData.Length);
        Equal(expected, encoder.BufferedData.Slice(0, 2));

        Span<byte> base64 = stackalloc byte[Base64Encoder.MaxCharsToFlush];
        Equal(4, encoder.Flush(base64));
    }

    [Fact]
    public static void FlushToChars()
    {
        var encoder = new Base64Encoder();
        var writer = new ArrayBufferWriter<char>();
        byte[] expected = [1, 2];

        encoder.EncodeToUtf16(expected, writer, flush: false);
        True(encoder.HasBufferedData);

        Span<char> base64 = stackalloc char[4];
        Equal(4, encoder.Flush(base64));
    }

    [Theory]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(512)]
    [InlineData(1024)]
    public static void EncodeToBufferWriterSlimUtf16(int size)
    {
        var expected = RandomBytes(size);

        var encoder = new Base64Encoder();
        var writer = new BufferWriterSlim<char>();

        encoder.EncodeToUtf16(expected.AsSpan(0, size / 2), ref writer, flush: false);
        encoder.EncodeToUtf16(expected.AsSpan().Slice(size / 2), ref writer, flush: true);

        var decoder = new Base64Decoder();
        using var actual = decoder.DecodeFromUtf16(writer.ToString());

        Equal(expected, actual.Span);
    }

    [Theory]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(512)]
    [InlineData(1024)]
    public static void EncodeToBufferWriterSlimUtf8(int size)
    {
        var expected = RandomBytes(size);

        var encoder = new Base64Encoder();
        var writer = new BufferWriterSlim<byte>();

        encoder.EncodeToUtf8(expected.AsSpan(0, size / 2), ref writer, flush: false);
        encoder.EncodeToUtf8(expected.AsSpan().Slice(size / 2), ref writer, flush: true);

        var decoder = new Base64Decoder();
        using var actual = decoder.DecodeFromUtf8(writer.WrittenSpan);

        Equal(expected, actual.Span);
    }

    [Theory]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(512)]
    [InlineData(1024)]
    public static async Task EncodeToCharsAsync(int size)
    {
        var expected = RandomBytes(size);
        string base64;

        // encode
        using (var source = new MemoryStream(expected))
        {
            await using var destination = new StringWriter();

            await foreach (var chunk in Base64Encoder.EncodeToUtf16Async(source.ReadAllAsync(16, token:TestToken), token: TestToken))
            {
                await destination.WriteAsync(chunk, TestToken);
            }

            await destination.FlushAsync();
            base64 = destination.ToString();
        }

        // decode
        using (var source = new StringReader(base64))
        {
            using var destination = new MemoryStream(expected.Length);

            await foreach (var chunk in Base64Decoder.DecodeFromUtf16Async(source.ReadAllAsync(16, token: TestToken), token: TestToken))
            {
                await destination.WriteAsync(chunk, TestToken);
            }

            await destination.FlushAsync(TestToken);
            Equal(expected, destination.ToArray());
        }
    }

    [Theory]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(63)]
    [InlineData(512)]
    [InlineData(1024)]
    public static async Task EncodeToUtf8Async(int size)
    {
        var expected = RandomBytes(size);
        byte[] base64;

        // encode
        using (var source = new MemoryStream(expected))
        {
            using var destination = new MemoryStream();

            await foreach (var chunk in Base64Encoder.EncodeToUtf8Async(source.ReadAllAsync(16, token: TestToken), token: TestToken))
            {
                await destination.WriteAsync(chunk, TestToken);
            }

            await destination.FlushAsync(TestToken);
            base64 = destination.ToArray();
        }

        // decode
        using (var source = new MemoryStream(base64))
        {
            using var destination = new MemoryStream(expected.Length);

            await foreach (var chunk in Base64Decoder.DecodeFromUtf8Async(source.ReadAllAsync(16, token: TestToken), token: TestToken))
            {
                await destination.WriteAsync(chunk, TestToken);
            }

            await destination.FlushAsync(TestToken);
            Equal(expected, destination.ToArray());
        }
    }

    [Fact]
    public static void CheckEndOfUtf16Data()
    {
        var decoder = new Base64Decoder();
        var owner = decoder.DecodeFromUtf16("AA==");
        owner.Dispose();
        False(decoder.NeedMoreData);

        Throws<FormatException>(() => decoder.DecodeFromUtf16("A=="));
    }

    [Fact]
    public static void CheckEndOfUtf16WithBufferWriter()
    {
        var decoder = new Base64Decoder();
        var writer = new ArrayBufferWriter<byte>();
        decoder.DecodeFromUtf16("AA==", writer);
        False(decoder.NeedMoreData);
        Equal(1, writer.WrittenCount);

        Throws<FormatException>(() => decoder.DecodeFromUtf16("A==", writer));
    }

    [Fact]
    public static void CheckEndOfUtf16DataWithBufferWriterSlim()
    {
        var decoder = new Base64Decoder();
        var writer = new BufferWriterSlim<byte>();
        decoder.DecodeFromUtf16("AA==", ref writer);
        False(decoder.NeedMoreData);
        Equal(1, writer.WrittenCount);

        var thrown = false;
        try
        {
            decoder.DecodeFromUtf16("A==", ref writer);
        }
        catch (FormatException)
        {
            thrown = true;
        }

        True(thrown);
    }

    [Fact]
    public static void CheckEndOfUtf8Data()
    {
        var decoder = new Base64Decoder();
        var owner = decoder.DecodeFromUtf8("AA=="u8);
        owner.Dispose();
        False(decoder.NeedMoreData);

        Throws<FormatException>(() => decoder.DecodeFromUtf8("A=="u8));
    }

    [Fact]
    public static void CheckEndOfUtf8DataWithBufferWriter()
    {
        var decoder = new Base64Decoder();
        var writer = new ArrayBufferWriter<byte>();
        decoder.DecodeFromUtf8("AA=="u8, writer);
        False(decoder.NeedMoreData);
        Equal(1, writer.WrittenCount);

        Throws<FormatException>(() => decoder.DecodeFromUtf8("A=="u8, writer));
    }

    [Fact]
    public static void CheckEndOfUtf8DataWithBufferWriterSlim()
    {
        var decoder = new Base64Decoder();
        var writer = new BufferWriterSlim<byte>();
        decoder.DecodeFromUtf8("AA=="u8, ref writer);
        False(decoder.NeedMoreData);
        Equal(1, writer.WrittenCount);

        var thrown = false;
        try
        {
            decoder.DecodeFromUtf8("A=="u8, ref writer);
        }
        catch (FormatException)
        {
            thrown = true;
        }

        True(thrown);
    }

    [Fact]
    public static void DecodeOneCharAtATimeUtf8()
    {
        var expected = RandomBytes(17);
        var base64 = Encoding.UTF8.GetBytes(Convert.ToBase64String(expected));
        var decoder = new Base64Decoder();
        var writer = new ArrayBufferWriter<byte>();

        foreach (var b in base64)
        {
            decoder.DecodeFromUtf8([b], writer);
            decoder.DecodeFromUtf8([], writer);
        }

        False(decoder.NeedMoreData);
        Equal(expected, writer.WrittenSpan);
    }

    [Fact]
    public static void DecodeOneCharAtATimeUtf16()
    {
        var expected = RandomBytes(17);
        var base64 = Convert.ToBase64String(expected);
        var decoder = new Base64Decoder();
        var writer = new ArrayBufferWriter<byte>();

        foreach (var ch in base64)
        {
            decoder.DecodeFromUtf16([ch], writer);
            decoder.DecodeFromUtf16([], writer);
        }

        False(decoder.NeedMoreData);
        Equal(expected, writer.WrittenSpan);
    }

    [Fact]
    public static void DecodeTwoBytesAtATimeToMemoryOwner()
    {
        var expected = RandomBytes(9);
        var base64 = Convert.ToBase64String(expected);
        var utf8 = Encoding.UTF8.GetBytes(base64);

        var utf8Decoder = new Base64Decoder();
        using var utf8Result = new MemoryStream();
        for (var i = 0; i < utf8.Length; i += 2)
        {
            using var chunk = utf8Decoder.DecodeFromUtf8(utf8.AsSpan(i, Math.Min(2, utf8.Length - i)));
            utf8Result.Write(chunk.Span);
        }

        False(utf8Decoder.NeedMoreData);
        Equal(expected, utf8Result.ToArray());

        var utf16Decoder = new Base64Decoder();
        using var utf16Result = new MemoryStream();
        for (var i = 0; i < base64.Length; i += 2)
        {
            using var chunk = utf16Decoder.DecodeFromUtf16(base64.AsSpan(i, Math.Min(2, base64.Length - i)));
            utf16Result.Write(chunk.Span);
        }

        False(utf16Decoder.NeedMoreData);
        Equal(expected, utf16Result.ToArray());
    }

    [Fact]
    public static void RejectTrailingDataAfterSplitPaddingUtf8()
    {
        var decoder = new Base64Decoder();
        var writer = new ArrayBufferWriter<byte>();
        decoder.DecodeFromUtf8("AA="u8, writer);
        True(decoder.NeedMoreData);

        Throws<FormatException>(() => decoder.DecodeFromUtf8("=AAAA"u8, writer));
    }

    [Fact]
    public static void RejectTrailingDataAfterSplitPaddingUtf16()
    {
        var decoder = new Base64Decoder();
        var writer = new ArrayBufferWriter<byte>();
        decoder.DecodeFromUtf16("AA=", writer);
        True(decoder.NeedMoreData);

        Throws<FormatException>(() => decoder.DecodeFromUtf16("=AAAA", writer));
        Throws<FormatException>(() => new Base64Decoder().DecodeFromUtf16("AA==A"));
    }

    [Theory]
    [InlineData("AAAA\r\nBBBB")]
    [InlineData("AA==    ")]
    [InlineData("    ")]
    [InlineData("A B C D ")]
    public static void RejectWhitespaceUtf16(string malformed)
    {
        var decoder = new Base64Decoder();
        Throws<FormatException>(() => decoder.DecodeFromUtf16(malformed));
    }

    [Fact]
    public static void PreserveDecoderStateOnInvalidUtf16()
    {
        var decoder = new Base64Decoder();
        var writer = new ArrayBufferWriter<byte>();

        var thrown = false;
        try
        {
            decoder.DecodeFromUtf16("!!!!!", writer);
        }
        catch (FormatException)
        {
            thrown = true;
        }

        True(thrown);
        False(decoder.NeedMoreData);

        decoder.DecodeFromUtf16("AAAA", writer);
        False(decoder.NeedMoreData);
        Equal<byte>([0, 0, 0], writer.WrittenSpan);
    }

    [Fact]
    public static void FlushWithInsufficientOutputBuffer()
    {
        var utf8Encoder = new Base64Encoder();
        var utf8Writer = new ArrayBufferWriter<byte>();
        utf8Encoder.EncodeToUtf8([1, 2], utf8Writer, flush: false);
        True(utf8Encoder.HasBufferedData);

        Span<byte> shortUtf8 = stackalloc byte[3];
        Equal(0, utf8Encoder.Flush(shortUtf8));
        True(utf8Encoder.HasBufferedData);

        Span<byte> fullUtf8 = stackalloc byte[Base64Encoder.MaxCharsToFlush];
        Equal(4, utf8Encoder.Flush(fullUtf8));
        False(utf8Encoder.HasBufferedData);
        Equal("AQI="u8, fullUtf8);

        var utf16Encoder = new Base64Encoder();
        var utf16Writer = new ArrayBufferWriter<char>();
        utf16Encoder.EncodeToUtf16([1, 2], utf16Writer, flush: false);
        True(utf16Encoder.HasBufferedData);

        Span<char> shortUtf16 = stackalloc char[3];
        Equal(0, utf16Encoder.Flush(shortUtf16));
        True(utf16Encoder.HasBufferedData);

        Span<char> fullUtf16 = stackalloc char[Base64Encoder.MaxCharsToFlush];
        Equal(4, utf16Encoder.Flush(fullUtf16));
        False(utf16Encoder.HasBufferedData);
        Equal("AQI=", fullUtf16);
    }
}