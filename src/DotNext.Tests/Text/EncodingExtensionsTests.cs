using System.Text;

namespace DotNext.Text;

public sealed class EncodingExtensionsTests : Test
{
    public static TheoryData<Encoding, Encoding> NoBomEncodings => new()
    {
        { Encoding.UTF8, Encoding.UTF8NoBom },
        { Encoding.UTF8, Encoding.UTF8.WithoutPreamble },
        { Encoding.Unicode, Encoding.Unicode.WithoutPreamble },
        { Encoding.BigEndianUnicode, Encoding.BigEndianUnicode.WithoutPreamble },
        { Encoding.UTF32, Encoding.UTF32.WithoutPreamble }
    };

    [Theory]
    [MemberData(nameof(NoBomEncodings))]
    public static void ByteOrderMark(Encoding encoding, Encoding withoutPreamble)
    {
        Empty(withoutPreamble.GetPreamble());
        Equal(encoding.BodyName, withoutPreamble.BodyName);
        Equal(encoding.IsAlwaysNormalized(), withoutPreamble.IsAlwaysNormalized());
        Equal(encoding.EncodingName, withoutPreamble.EncodingName);
        Equal(encoding.WebName, withoutPreamble.WebName);
        Equal(encoding.GetByteCount("Hello"), withoutPreamble.GetByteCount("Hello"));
        Equal(0, withoutPreamble.Preamble.Length);
        Equal(encoding.IsBrowserDisplay, withoutPreamble.IsBrowserDisplay);
        Equal(encoding.IsBrowserSave, withoutPreamble.IsBrowserSave);
        Equal(encoding.IsSingleByte, withoutPreamble.IsSingleByte);
        Equal(encoding.IsMailNewsSave, withoutPreamble.IsMailNewsSave);
    }

    [Theory]
    [InlineData("UTF-8")]
    [InlineData("UTF-32LE")]
    [InlineData("UTF-32BE")]
    [InlineData("UTF-16LE")]
    [InlineData("UTF-16BE")]
    public static void EncodeDecode(string encodingName)
    {
        const string text = "Hello, world! Привет, мир! #@%^&*()";

        Encoding enc = Encoding.GetEncoding(encodingName);
        using var bytes = enc.GetBytes(text.AsSpan());
        False(bytes.IsEmpty);

        using var chars = enc.GetChars(bytes.Memory.Span);
        False(chars.IsEmpty);
        Equal(text, new string(chars.Memory.Span));
    }
}