namespace DotNext.Net.Multiplexing;

public sealed class FrameHeaderTests : Test
{
    [Fact]
    public static void IncompatibleProtocolVersion()
    {
        var buffer = new byte[FrameHeader.Size];
        new FrameHeader(42U, FrameControl.DataChunk, 0).Format(buffer);

        // version 0 doesn't support the stream opening flag
        buffer[0] = 0;
        Equal(0, Throws<UnsupportedVersionException>(() => FrameHeader.Parse(buffer)).Version);

        buffer[0] = byte.MaxValue;
        Equal(byte.MaxValue, Throws<UnsupportedVersionException>(() => FrameHeader.Parse(buffer)).Version);
    }
    
    [Theory]
    [InlineData((byte)FrameControl.DataChunk, false)]
    [InlineData((byte)FrameControl.FinalDataChunk, false)]
    [InlineData((byte)FrameControl.InitialDataChunk, true)]
    [InlineData((byte)FrameControl.SingleDataChunk, true)]
    [InlineData((byte)FrameControl.Heartbeat, false)]
    public static void FrameHeaderRoundTrip(byte rawControl, bool opensStream)
    {
        var control = (FrameControl)rawControl;
        Span<byte> buffer = stackalloc byte[FrameHeader.Size];
        new FrameHeader(42U, control, 1024).Format(buffer);

        var header = FrameHeader.Parse(buffer);
        Equal(42U, header.Id);
        Equal(control, header.Control);
        Equal(1024, header.Length);
        Equal(opensStream, header.OpensStream);
    }
}