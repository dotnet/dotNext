using System.Runtime.InteropServices;

namespace DotNext.Numerics;

public sealed class BitVectorTests : Test
{
    private static ReadOnlySpan<bool> CreateVector(int size, bool value)
    {
        var result = new bool[size];
        Array.Fill(result, value);
        return result;
    }

    [Fact]
    public static void BitsToByte()
    {
        Equal(0, byte.FromBits([]));
        Equal(3, byte.FromBits([true, true]));
        Equal(8, byte.FromBits([false, false, false, true]));
        Equal(byte.MaxValue, byte.FromBits(CreateVector(8, true)));
    }

    [Fact]
    public static void ByteToBits()
    {
        var value = byte.MaxValue;
        var buffer = new bool[8];

        value.GetBits(buffer);
        True(Array.TrueForAll(buffer, static bit => bit));

        value = 3;
        Array.Clear(buffer);
        value.GetBits(buffer);
        True(buffer[0]);
        True(buffer[1]);
        False(buffer[2]);

        value = 8;
        Array.Clear(buffer);
        value.GetBits(buffer);
        False(buffer[0]);
        False(buffer[1]);
        False(buffer[2]);
        True(buffer[3]);
    }

    [Fact]
    public static void BitsToInt16()
    {
        Equal(0, short.FromBits([]));
        Equal(3, short.FromBits([true, true]));
        Equal(8, short.FromBits([false, false, false, true]));
        Equal(short.MaxValue, short.FromBits(CreateVector(15, true)));
        Equal(-1, short.FromBits(CreateVector(16, true)));
    }

    [Fact]
    public static void StressTest()
    {
        Span<bool> bits = stackalloc bool[32];
        Random.Shared.GetItems([true, false], bits);
        Equal(FromBitsSlow(bits), int.FromBits(bits));

        static int FromBitsSlow(ReadOnlySpan<bool> bits)
        {
            var result = 0;
            for (var position = 0; position < bits.Length; position++)
            {
                if (bits[position])
                    result |= 1 << position;
            }

            return result;
        }
    }

    [Fact]
    public static void Int16ToBits()
    {
        short value = -1;
        var buffer = new bool[16];

        value.GetBits(buffer);
        True(Array.TrueForAll(buffer, static bit => bit));

        value = 3;
        Array.Clear(buffer);
        value.GetBits(buffer);
        True(buffer[0]);
        True(buffer[1]);
        False(buffer[2]);

        value = 8;
        Array.Clear(buffer);
        value.GetBits(buffer);
        False(buffer[0]);
        False(buffer[1]);
        False(buffer[2]);
        True(buffer[3]);
    }

    [Fact]
    public static void BitsToInt32()
    {
        Equal(0, int.FromBits([]));
        Equal(3, int.FromBits([true, true]));
        Equal(8, int.FromBits([false, false, false, true]));
        Equal(int.MaxValue, int.FromBits(CreateVector(31, true)));
        Equal(-1, int.FromBits(CreateVector(32, true)));
    }

    [Fact]
    public static void Int32ToBits()
    {
        int value = -1;
        var buffer = new bool[32];

        value.GetBits(buffer);
        True(Array.TrueForAll(buffer, static bit => bit));

        value = 3;
        Array.Clear(buffer);
        value.GetBits(buffer);
        True(buffer[0]);
        True(buffer[1]);
        False(buffer[2]);

        value = 8;
        Array.Clear(buffer);
        value.GetBits(buffer);
        False(buffer[0]);
        False(buffer[1]);
        False(buffer[2]);
        True(buffer[3]);
    }

    [Fact]
    public static void BitsToInt64()
    {
        Equal(0L, long.FromBits([]));
        Equal(3L, long.FromBits([true, true]));
        Equal(8L, long.FromBits([false, false, false, true]));
        Equal(long.MaxValue, long.FromBits(CreateVector(63, true)));
        Equal(-1L, long.FromBits(CreateVector(64, true)));
    }

    [Fact]
    public static void Int64ToBits()
    {
        long value = -1;
        var buffer = new bool[64];

        value.GetBits(buffer);
        True(Array.TrueForAll(buffer, static bit => bit));

        value = 3;
        Array.Clear(buffer);
        value.GetBits(buffer);
        True(buffer[0]);
        True(buffer[1]);
        False(buffer[2]);

        value = 8;
        Array.Clear(buffer);
        value.GetBits(buffer);
        False(buffer[0]);
        False(buffer[1]);
        False(buffer[2]);
        True(buffer[3]);

        value = 1L << 62;
        Array.Clear(buffer);
        value.GetBits(buffer);
        True(buffer[62]);
    }

    [Fact]
    public static void SingleBitManipulation()
    {
        var value = 0.SetBit(1, true);
        Equal(2, value);
        
        True(value.IsBitSet(1));
        False(value.IsBitSet(0));

        value = value.SetBit(1, false);
        False(value.IsBitSet(1));
    }

    [Fact]
    public static void FromBitsIgnoresExtraBits()
    {
        var bits = new bool[70];
        bits[0] = false;
        bits[1] = true;
        bits[8] = true;
        bits[16] = true;
        bits[32] = true;
        bits[64] = true;

        Equal((byte)2, byte.FromBits(bits));
        Equal((short)0x0102, short.FromBits(bits));
        Equal(0x0001_0102, int.FromBits(bits));
        Equal(0x0000_0001_0001_0102L, long.FromBits(bits));
    }

    [Fact]
    public static void FromBitsNonCanonicalBool()
    {
        Span<byte> raw =
        [
            0, 2, 0xFF, 0x80, 0, 4, 0, 0xFE,
            0, 0, 0, 0, 0, 0, 0, 0x10,
            0x20, 0, 0, 0, 0, 0, 0, 0x40,
            0, 0, 0, 0, 0, 0, 0, 0x80,
        ];
        ReadOnlySpan<bool> boolSpan = MemoryMarshal.Cast<byte, bool>(raw);

        Equal(0b_1010_1110, byte.FromBits(boolSpan[..8]));
        Equal((ushort)0b_1000_0000_1010_1110, ushort.FromBits(boolSpan[..16]));
        Equal(unchecked((int)0x8081_80AE), int.FromBits(boolSpan));
    }

    [Fact]
    public static void GetBitsShortAndLongBuffers()
    {
        const int value = 0b_1010_0101;
        Span<bool> empty = [];
        value.GetBits(empty);

        Span<bool> partial = stackalloc bool[4];
        value.GetBits(partial);
        Equal([true, false, true, false], partial.ToArray());

        Span<bool> oversized = stackalloc bool[40];
        oversized.Fill(true);
        value.GetBits(oversized);
        False(oversized[1]);
        True(oversized[2]);
        False(oversized[8]);
        True(oversized[32]);
        True(oversized[39]);
    }

    [Fact]
    public static void BitsAndInt128()
    {
        var expected = new Int128(0x1234_5678_9ABC_DEF0UL, 0x0FED_CBA9_8765_4321UL);
        Span<bool> bits = stackalloc bool[129];
        bits[128] = true;
        expected.GetBits(bits);
        True(bits[128]);
        Equal(expected, Int128.FromBits(bits));

        var uexpected = (UInt128)expected;
        Span<bool> ubits = stackalloc bool[128];
        uexpected.GetBits(ubits);
        Equal(uexpected, UInt128.FromBits(ubits));
    }

    private enum ByteFlags : byte
    {
        None = 0,
        A = 1,
        B = 2,
        C = 4,
    }

    [Fact]
    public static void SoftwareFallbackCustomInteger()
    {
        Span<bool> bits = new bool[40];
        bits[0] = true;
        bits[2] = true;
        bits[32] = true; // Must not wrap around to bit 0 in SoftwareFallback

        var restored = Enum<ByteFlags>.FromBits(bits);
        Equal((Enum<ByteFlags>)(ByteFlags.A | ByteFlags.C), restored);

        Span<bool> outBits = stackalloc bool[10];
        outBits.Fill(true);
        restored.GetBits(outBits);
        True(outBits[0]);
        False(outBits[1]);
        True(outBits[2]);
        False(outBits[3]);
        True(outBits[8]);
        True(outBits[9]);
    }
}