using System.Buffers;
using System.Globalization;
using System.Text;

namespace DotNext.Text;

using Buffers;

public sealed class StringInterpolationTests : Test
{
    [Fact]
    public static void AllocateString()
    {
        const int x = 10;
        const int y = 20;
        using var actual = string.Interpolate(MemoryAllocator<char>.Default, $"{x} + {y} = {x + y}");
        Equal($"{x} + {y} = {x + y}", actual.Span.ToString());
    }

    [Fact]
    public static void InterpolateEnums()
    {
        const NumberStyles x = NumberStyles.AllowTrailingWhite;
        const NumberStyles y = NumberStyles.AllowDecimalPoint;
        using var actual = string.Interpolate(MemoryAllocator<char>.Default, $"{x} | {y} = {x | y}");
        Equal($"{x} | {y} = {x | y}", actual.Span.ToString());
    }

    [Fact]
    public static void InterpolateEnumsUsingAlignment()
    {
        const NumberStyles x = NumberStyles.AllowTrailingWhite;
        const NumberStyles y = NumberStyles.AllowDecimalPoint;
        using var actual = string.Interpolate(MemoryAllocator<char>.Default, $"{x} | {y} = {x | y,8}");
        Equal($"{x} | {y} = {x | y,8}", actual.Span.ToString());
    }

    [Theory]
    [InlineData(4)]
    [InlineData(16)]
    public static void InterpolateStringOnStack(int bufferSize)
    {
        Span<char> buffer = stackalloc char[bufferSize];
        int x = 10, y = 20;
        using var actual = string.Interpolate(buffer, provider: null, $"{x} + {y} = {x + y}");
        Equal($"{x} + {y} = {x + y}", actual.Span);
    }
    
    [Theory]
    [InlineData(10, 10)]
    [InlineData(int.MaxValue, int.MinValue)]
    public static void WriteInterpolatedStringToBufferWriter(int x, int y)
    {
        using var buffer = new PoolingArrayBufferWriter<char>();

        buffer.Interpolate($"{x,4:X} = {y,-3:X}");
        Equal($"{x,4:X} = {y,-3:X}", buffer.ToString());
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(int.MaxValue, int.MinValue)]
    public static async Task WriteInterpolatedStringToBufferWriterAsync(int x, int y)
    {
        var xt = Task.FromResult(x);
        var yt = Task.FromResult(y);

        using var buffer = new PoolingArrayBufferWriter<char>();
        var actualCount = buffer.Interpolate($"{await xt,4:X} = {await yt,-3:X}");
        Equal(buffer.WrittenCount, actualCount);
        Equal($"{x,4:X} = {y,-3:X}", buffer.ToString());
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(int.MaxValue, int.MinValue)]
    public static void WriteInterpolatedStringToBufferWriterSlim(int x, int y)
    {
        var buffer = new BufferWriterSlim<char>(stackalloc char[4]);
        
        buffer.Interpolate($"{x,4:X} = {y,-3:X}");
        try
        {
            Equal($"{x,4:X} = {y,-3:X}", buffer.ToString());
        }
        finally
        {
            buffer.Dispose();
        }
    }

    [Theory]
    [InlineData(0, "UTF-8", 10, 10)]
    [InlineData(0, "UTF-8", int.MaxValue, int.MinValue)]
    [InlineData(0, "UTF-16LE", 10, 10)]
    [InlineData(0, "UTF-16BE", int.MaxValue, int.MinValue)]
    [InlineData(0, "UTF-32LE", 10, 10)]
    [InlineData(0, "UTF-32BE", int.MaxValue, int.MinValue)]
    [InlineData(8, "UTF-8", 10, 10)]
    [InlineData(8, "UTF-8", int.MaxValue, int.MinValue)]
    [InlineData(8, "UTF-16LE", 10, 10)]
    [InlineData(8, "UTF-16BE", int.MaxValue, int.MinValue)]
    [InlineData(8, "UTF-32LE", 10, 10)]
    [InlineData(8, "UTF-32BE", int.MaxValue, int.MinValue)]
    public static void EncodeInterpolatedStringUsingBufferWriter(int bufferSize, string encoding, int x, int y)
    {
        var writer = new ArrayBufferWriter<byte>();
        Span<char> buffer = stackalloc char[bufferSize];

        var e = Encoding.GetEncoding(encoding);
        var encoder = e.GetEncoder();
        True(writer.Interpolate(encoder, buffer, $"{x,4:X} = {y,-3:X}") > 0);

        Equal($"{x,4:X} = {y,-3:X}", e.GetString(writer.WrittenSpan));
    }
    
    [Theory]
    [InlineData(0, "UTF-8", 10, 10)]
    [InlineData(0, "UTF-8", int.MaxValue, int.MinValue)]
    [InlineData(0, "UTF-16LE", 10, 10)]
    [InlineData(0, "UTF-16BE", int.MaxValue, int.MinValue)]
    [InlineData(0, "UTF-32LE", 10, 10)]
    [InlineData(0, "UTF-32BE", int.MaxValue, int.MinValue)]
    [InlineData(8, "UTF-8", 10, 10)]
    [InlineData(8, "UTF-8", int.MaxValue, int.MinValue)]
    [InlineData(8, "UTF-16LE", 10, 10)]
    [InlineData(8, "UTF-16BE", int.MaxValue, int.MinValue)]
    [InlineData(8, "UTF-32LE", 10, 10)]
    [InlineData(8, "UTF-32BE", int.MaxValue, int.MinValue)]
    public static void EncodeInterpolatedStringUsingBufferWriterSlim(int bufferSize, string encoding, int x, int y)
    {
        var writer = new BufferWriterSlim<byte>(stackalloc byte[32]);
        Span<char> buffer = stackalloc char[bufferSize];

        var e = Encoding.GetEncoding(encoding);
        var encoder = e.GetEncoder();
        True(writer.Interpolate(encoder, buffer, $"{x,4:X} = {y,-3:X}") > 0);

        Equal($"{x,4:X} = {y,-3:X}", e.GetString(writer.WrittenSpan));
    }
    
    [Theory]
    [InlineData(0, "UTF-8", 10, 10)]
    [InlineData(0, "UTF-8", int.MaxValue, int.MinValue)]
    [InlineData(0, "UTF-16LE", 10, 10)]
    [InlineData(0, "UTF-16BE", int.MaxValue, int.MinValue)]
    [InlineData(0, "UTF-32LE", 10, 10)]
    [InlineData(0, "UTF-32BE", int.MaxValue, int.MinValue)]
    [InlineData(8, "UTF-8", 10, 10)]
    [InlineData(8, "UTF-8", int.MaxValue, int.MinValue)]
    [InlineData(8, "UTF-16LE", 10, 10)]
    [InlineData(8, "UTF-16BE", int.MaxValue, int.MinValue)]
    [InlineData(8, "UTF-32LE", 10, 10)]
    [InlineData(8, "UTF-32BE", int.MaxValue, int.MinValue)]
    public static void EncodeInterpolatedStringInline(int bufferSize, string encoding, int x, int y)
    {
        Span<char> buffer = stackalloc char[bufferSize];

        var e = Encoding.GetEncoding(encoding);
        var encoder = e.GetEncoder();
        using var actual = StringInterpolation.Interpolate(MemoryAllocator<byte>.Default, encoder, buffer, $"{x,4:X} = {y,-3:X}");

        Equal($"{x,4:X} = {y,-3:X}", e.GetString(actual.Span));
    }

    [Theory]
    [InlineData(0, "UTF-8")]
    [InlineData(4, "UTF-8")]
    [InlineData(0, "UTF-16LE")]
    [InlineData(4, "UTF-16LE")]
    public static void EncodeUnalignedInterpolatedValues(int bufferSize, string encoding)
    {
        Span<char> buffer = stackalloc char[bufferSize];
        var writer = new ArrayBufferWriter<byte>();
        var e = Encoding.GetEncoding(encoding);
        var encoder = e.GetEncoder();

        var guid = Guid.Parse("12345678-1234-1234-1234-1234567890ab");
        var styles = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
        const int number = 123456789;
        var dt = new DateTime(2026, 11, 30, 12, 34, 56, DateTimeKind.Utc);

        writer.Interpolate(encoder, buffer, CultureInfo.InvariantCulture, $"{number} | {guid} | {styles} | {dt:O}");
        Equal($"{number} | {guid} | {styles} | {dt:O}".ToString(CultureInfo.InvariantCulture), e.GetString(writer.WrittenSpan));

        using var owner = StringInterpolation.Interpolate(MemoryAllocator<byte>.Default, encoder, buffer, CultureInfo.InvariantCulture, $"{number} | {guid} | {styles}");
        Equal($"{number} | {guid} | {styles}".ToString(CultureInfo.InvariantCulture), e.GetString(owner.Span));
    }

    [Fact]
    public static void InterpolateNullableAndBoxedEnums()
    {
        NumberStyles? nullableSet = NumberStyles.AllowLeadingWhite;
        NumberStyles? nullableNull = null;
        Enum baseEnum = NumberStyles.AllowTrailingWhite;
        object boxedEnum = NumberStyles.AllowDecimalPoint;

        var charWriter = new ArrayBufferWriter<char>();
        charWriter.Interpolate($"{nullableSet} | {nullableNull} | {baseEnum} | {boxedEnum} | {nullableSet,18}");
        Equal($"{nullableSet} | {nullableNull} | {baseEnum} | {boxedEnum} | {nullableSet,18}", charWriter.WrittenSpan.ToString());

        var byteWriter = new ArrayBufferWriter<byte>();
        byteWriter.Interpolate(Encoding.UTF8.GetEncoder(), [], $"{nullableSet} | {nullableNull} | {baseEnum} | {boxedEnum} | {nullableSet,18}");
        Equal($"{nullableSet} | {nullableNull} | {baseEnum} | {boxedEnum} | {nullableSet,18}", Encoding.UTF8.GetString(byteWriter.WrittenSpan));
    }

    [Fact]
    public static void InterpolateZeroAndMinAlignment()
    {
        var charWriter = new ArrayBufferWriter<char>();
        charWriter.Interpolate($"{12345,0}|{NumberStyles.AllowLeadingWhite,0}");
        Equal("12345|AllowLeadingWhite", charWriter.WrittenSpan.ToString());

        var byteWriter = new ArrayBufferWriter<byte>();
        byteWriter.Interpolate(Encoding.UTF8.GetEncoder(), [], $"{12345,0}|{NumberStyles.AllowLeadingWhite,0}");
        Equal("12345|AllowLeadingWhite", Encoding.UTF8.GetString(byteWriter.WrittenSpan));

        var utf16Writer = new ArrayBufferWriter<byte>();
        utf16Writer.Interpolate(Encoding.Unicode.GetEncoder(), [], $"{12345,0}|{NumberStyles.AllowLeadingWhite,0}");
        Equal("12345|AllowLeadingWhite", Encoding.Unicode.GetString(utf16Writer.WrittenSpan));

        Throws<OverflowException>(() =>
        {
            var handler = new BufferWriterInterpolatedStringHandler(0, 1, new ArrayBufferWriter<char>());
            handler.AppendFormatted(1, int.MinValue);
        });

        Throws<OverflowException>(() =>
        {
            var handler = new BufferWriterEncodingInterpolatedStringHandler(0, 1, new ArrayBufferWriter<byte>(), Encoding.UTF8.GetEncoder());
            handler.AppendFormatted(1, int.MinValue);
        });
    }

    [Fact]
    public static void Utf8EncoderDetectionAndNonAsciiAlignment()
    {
        var culture = CultureInfo.GetCultureInfo("fr-FR");
        const double value = 1234.5;
        var expected = string.Create(culture, $"{value,10:N1}|{value,-10:N1}");

        // UTF8, UTF8NoBom, and strict UTF8Encoding should all produce identical output
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.UTF8NoBom, new UTF8Encoding(false, true), Encoding.Unicode })
        {
            var writer = new ArrayBufferWriter<byte>();
            writer.Interpolate(encoding.GetEncoder(), [], culture, $"{value,10:N1}|{value,-10:N1}");
            Equal(expected, encoding.GetString(writer.WrittenSpan));
        }
    }

    [Fact]
    public static void BoundedBufferWriterSlimInterpolation()
    {
        var charBuffer = new BufferWriterSlim<char>(stackalloc char[16]) { IsBounded = true };
        charBuffer.Interpolate($"x={42}");
        Equal("x=42", charBuffer.ToString());

        var byteBuffer = new BufferWriterSlim<byte>(stackalloc byte[16]) { IsBounded = true };
        byteBuffer.Interpolate(Encoding.UTF8.GetEncoder(), [], $"x={42}");
        Equal("x=42", Encoding.UTF8.GetString(byteBuffer.WrittenSpan));
    }

    [Fact]
    public static void SmallAndEmptyInitialSpanBufferWriter()
    {
        var charWriter = new SmallInitialSpanWriter<char>(initialSpanSize: 1);
        charWriter.Interpolate($"{12345678}|{NumberStyles.AllowLeadingWhite}");
        Equal("12345678|AllowLeadingWhite", charWriter.WrittenSpan.ToString());

        var byteWriter = new SmallInitialSpanWriter<byte>(initialSpanSize: 1);
        byteWriter.Interpolate(Encoding.UTF8.GetEncoder(), [], $"{12345678}|{NumberStyles.AllowLeadingWhite}");
        Equal("12345678|AllowLeadingWhite", Encoding.UTF8.GetString(byteWriter.WrittenSpan));

        var emptyCharWriter = new SmallInitialSpanWriter<char>(initialSpanSize: 0);
        var charHandler = new BufferWriterInterpolatedStringHandler(0, 2, emptyCharWriter);
        charHandler.AppendFormatted(12345678);
        charHandler.AppendFormatted(NumberStyles.AllowLeadingWhite);
        Equal("12345678AllowLeadingWhite", emptyCharWriter.WrittenSpan.ToString());

        var emptyByteWriter = new SmallInitialSpanWriter<byte>(initialSpanSize: 0);
        var byteHandler = new BufferWriterEncodingInterpolatedStringHandler(0, 2, emptyByteWriter, Encoding.UTF8.GetEncoder());
        byteHandler.AppendFormatted(12345678);
        byteHandler.AppendFormatted(NumberStyles.AllowLeadingWhite);
        Equal("12345678AllowLeadingWhite", Encoding.UTF8.GetString(emptyByteWriter.WrittenSpan));
    }

    private sealed class SmallInitialSpanWriter<T>(int initialSpanSize) : IBufferWriter<T>
    {
        private readonly ArrayBufferWriter<T> inner = new();

        public ReadOnlySpan<T> WrittenSpan => inner.WrittenSpan;

        public void Advance(int count) => inner.Advance(count);

        public Memory<T> GetMemory(int sizeHint = 0)
            => sizeHint is 0 ? inner.GetMemory(1).Slice(0, initialSpanSize) : inner.GetMemory(sizeHint);

        public Span<T> GetSpan(int sizeHint = 0)
            => sizeHint is 0 ? inner.GetSpan(1).Slice(0, initialSpanSize) : inner.GetSpan(sizeHint);
    }
}