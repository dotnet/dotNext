using System.Buffers;

namespace DotNext;

using Buffers;

public sealed class SpanTests : Test
{
    [Fact]
    public static void BitwiseEquality()
    {
        Span<Guid> array1 = [Guid.Empty, Guid.NewGuid(), Guid.NewGuid()];
        Span<Guid> array2 = [Guid.Empty, array1[1], array1[2]];
        True(array1.SequenceEqual(array2));
        True(array1.BitwiseEquals(array2));
        array2[1] = Guid.Empty;
        False(array1.SequenceEqual(array2));
        False(array1.BitwiseEquals(array2));
    }

    [Fact]
    public static void BitwiseComparison()
    {
        Span<Guid> array1 = [Guid.Empty, Guid.NewGuid(), Guid.NewGuid()];
        Span<Guid> array2 = [Guid.Empty, array1[1], array1[2]];
        Equal(0, array1.BitwiseCompare(array2));
        array2[1] = Guid.Empty;
        True(array1.BitwiseCompare(array2) > 0);
    }

    [Fact]
    public static unsafe void SortingUsingPointer()
    {
        Span<ulong> span = [3, 2, 6, 4];
        span.Sort(&Sort);
        Equal(6UL, span[0]);
        Equal(4UL, span[1]);
        Equal(3UL, span[2]);
        Equal(2UL, span[3]);

        static int Sort(ulong x, ulong y) => (int)(y - x);
    }

    [Fact]
    public static unsafe void IndexOf()
    {
        ReadOnlySpan<ulong> span = [3, 2, 6, 4];
        Equal(1, span.IndexOf(2UL, 0, EqualityComparer<ulong>.Default.Equals));
        Equal(3, span.IndexOf(4UL, 0, EqualityComparer<ulong>.Default.Equals));
        Equal(2, span.IndexOf(6UL, 0, &AreEqual));
        Equal(3UL, span[0]);
        Equal(2UL, span[1]);

        static bool AreEqual(ulong x, ulong y) => x == y;
    }

    [Fact]
    public static void ForEach()
    {
        Span<long> span = [3, 2, 6, 4];
        span.ForEach(static (reference, index) => reference.Value += index);
        Equal(3, span[0]);
        Equal(3, span[1]);
        Equal(8, span[2]);
        Equal(7, span[3]);
    }

    [Fact]
    public static void TrimByLength1()
    {
        Span<int> span = [1, 2, 3];
        span %= 4;
        Equal(3, span.Length);
        span = span.TrimLength(2);
        Equal(2, span.Length);
        Equal(1, span[0]);
        Equal(2, span[1]);
    }

    [Fact]
    public static void TrimByLength2()
    {
        ReadOnlySpan<int> span = [1, 2, 3];
        span %= 4;
        Equal(3, span.Length);
        span = span.TrimLength(2);
        Equal(2, span.Length);
        Equal(1, span[0]);
        Equal(2, span[1]);
    }

    public static TheoryData<MemoryAllocator<char>> TestAllocators =>
    [
        null,
        MemoryAllocator<char>.Array,
        MemoryAllocator<char>.Pinned,
        MemoryAllocator<char>.ArrayPool,
        MemoryAllocator<char>.ByteArrayPool,
        ArrayPool<char>.Shared.ToAllocator()
    ];

    [Theory]
    [MemberData(nameof(TestAllocators))]
    public static void Concatenation(MemoryAllocator<char> allocator)
    {
        var owner = ReadOnlySpan<char>.Concat(string.Empty, string.Empty, allocator);
        True(owner.IsEmpty);
        True(owner.Memory.IsEmpty);
        owner.Dispose();

        owner = ReadOnlySpan<char>.Concat("Hello, ", "world!", allocator);
        False(owner.IsEmpty);
        False(owner.Memory.IsEmpty);
        Equal("Hello, world!", new string(owner.Span));
        owner.Dispose();

        owner = ReadOnlySpan<char>.Concat("Hello, ", "world", "!", allocator);
        False(owner.IsEmpty);
        False(owner.Memory.IsEmpty);
        Equal("Hello, world!", new string(owner.Span));
        owner.Dispose();
    }

    [Theory]
    [InlineData(new[] { 10, 20, 30 }, new[] { 0, 0, 0 })]
    [InlineData(new[] { 10, 20, 30 }, new[] { 0, 0 })]
    [InlineData(new[] { 10, 20, 30 }, new[] { 0, 0, 0, 0 })]
    public static void Copy(int[] source, int[] destination)
    {
        ReadOnlySpan<int> src = source;
        Span<int> dst = destination;
        var writtenCount = src >>> dst;
        Equal(int.Min(src.Length, dst.Length), writtenCount);

        for (var i = 0; i < writtenCount; i++)
            Equal(src[i], dst[i]);
    }

    [Fact]
    public static void BufferizeSpan()
    {
        var owner = ReadOnlySpan<byte>.Empty.Copy();
        True(owner.IsEmpty);

        owner = new ReadOnlySpan<byte>([10, 20, 30]).Copy();
        Equal(3, owner.Length);
        Equal(10, owner[0]);
        Equal(20, owner[1]);
        Equal(30, owner[2]);
        owner.Dispose();
    }

    [Fact]
    public static void Tuple0ToSpan()
    {
        var tuple = new ValueTuple();
        True(tuple.AsSpan<int>().IsEmpty);
    }

    [Fact]
    public static void Tuple0ToReadOnlySpan()
    {
        var tuple = new ValueTuple();
        True(tuple.AsReadOnlySpan<int>().IsEmpty);
    }

    [Fact]
    public static void Tuple1ToSpan()
    {
        var tuple = new ValueTuple<int>(42);
        var span = tuple.AsSpan();
        False(span.IsEmpty);
        Equal(1, span.Length);
        Equal(42, span[0]);

        span[0] = 52;
        Equal(52, tuple.Item1);
    }

    [Fact]
    public static void Tuple1ToReadOnlySpan()
    {
        var tuple = new ValueTuple<int>(42);
        var span = tuple.AsReadOnlySpan();
        False(span.IsEmpty);
        Equal(1, span.Length);
        Equal(42, span[0]);
    }

    [Fact]
    public static void Tuple2ToSpan()
    {
        var tuple = (42, 43);
        var span = tuple.AsSpan();
        False(span.IsEmpty);
        Equal(2, span.Length);
        Equal(42, span[0]);
        Equal(43, span[1]);

        span[0] = 52;
        span[1] = 53;
        Equal(52, tuple.Item1);
        Equal(53, tuple.Item2);
    }

    [Fact]
    public static void Tuple2ToReadOnlySpan()
    {
        var tuple = (42, 43);
        var span = tuple.AsReadOnlySpan();
        False(span.IsEmpty);
        Equal(2, span.Length);
        Equal(42, span[0]);
        Equal(43, span[1]);
    }

    [Fact]
    public static void Tuple3ToSpan()
    {
        var tuple = (42, 43, 44);
        var span = tuple.AsSpan();
        False(span.IsEmpty);
        Equal(3, span.Length);
        Equal(42, span[0]);
        Equal(43, span[1]);
        Equal(44, span[2]);

        span[0] = 52;
        span[1] = 53;
        span[2] = 54;
        Equal(52, tuple.Item1);
        Equal(53, tuple.Item2);
        Equal(54, tuple.Item3);
    }

    [Fact]
    public static void Tuple3ToReadOnlySpan()
    {
        var tuple = (42, 43, 44);
        var span = tuple.AsReadOnlySpan();
        False(span.IsEmpty);
        Equal(3, span.Length);
        Equal(42, span[0]);
        Equal(43, span[1]);
        Equal(44, span[2]);
    }

    [Fact]
    public static void Tuple4ToSpan()
    {
        var tuple = (42, 43, 44, 45);
        var span = tuple.AsSpan();
        False(span.IsEmpty);
        Equal(4, span.Length);
        Equal(42, span[0]);
        Equal(43, span[1]);
        Equal(44, span[2]);
        Equal(45, span[3]);

        span[0] = 52;
        span[1] = 53;
        span[2] = 54;
        span[3] = 55;
        Equal(52, tuple.Item1);
        Equal(53, tuple.Item2);
        Equal(54, tuple.Item3);
        Equal(55, tuple.Item4);
    }

    [Fact]
    public static void Tuple4ToReadOnlySpan()
    {
        var tuple = (42, 43, 44, 45);
        var span = tuple.AsReadOnlySpan();
        False(span.IsEmpty);
        Equal(4, span.Length);
        Equal(42, span[0]);
        Equal(43, span[1]);
        Equal(44, span[2]);
        Equal(45, span[3]);
    }

    [Fact]
    public static void Tuple5ToSpan()
    {
        var tuple = (42, 43, 44, 45, 46);
        var span = tuple.AsSpan();
        False(span.IsEmpty);
        Equal(5, span.Length);
        Equal(42, span[0]);
        Equal(43, span[1]);
        Equal(44, span[2]);
        Equal(45, span[3]);
        Equal(46, span[4]);

        span[0] = 52;
        span[1] = 53;
        span[2] = 54;
        span[3] = 55;
        span[4] = 56;
        Equal(52, tuple.Item1);
        Equal(53, tuple.Item2);
        Equal(54, tuple.Item3);
        Equal(55, tuple.Item4);
        Equal(56, tuple.Item5);
    }

    [Fact]
    public static void Tuple5ToReadOnlySpan()
    {
        var tuple = (42, 43, 44, 45, 46);
        var span = tuple.AsReadOnlySpan();
        False(span.IsEmpty);
        Equal(5, span.Length);
        Equal(42, span[0]);
        Equal(43, span[1]);
        Equal(44, span[2]);
        Equal(45, span[3]);
        Equal(46, span[4]);
    }

    [Fact]
    public static void Tuple6ToSpan()
    {
        var tuple = (42, 43, 44, 45, 46, 47);
        var span = tuple.AsSpan();
        False(span.IsEmpty);
        Equal(6, span.Length);
        Equal(42, span[0]);
        Equal(43, span[1]);
        Equal(44, span[2]);
        Equal(45, span[3]);
        Equal(46, span[4]);
        Equal(47, span[5]);

        span[0] = 52;
        span[1] = 53;
        span[2] = 54;
        span[3] = 55;
        span[4] = 56;
        span[5] = 57;
        Equal(52, tuple.Item1);
        Equal(53, tuple.Item2);
        Equal(54, tuple.Item3);
        Equal(55, tuple.Item4);
        Equal(56, tuple.Item5);
        Equal(57, tuple.Item6);
    }

    [Fact]
    public static void Tuple6ToReadOnlySpan()
    {
        var tuple = (42, 43, 44, 45, 46, 47);
        var span = tuple.AsReadOnlySpan();
        False(span.IsEmpty);
        Equal(6, span.Length);
        Equal(42, span[0]);
        Equal(43, span[1]);
        Equal(44, span[2]);
        Equal(45, span[3]);
        Equal(46, span[4]);
        Equal(47, span[5]);
    }

    [Fact]
    public static void Tuple7ToSpan()
    {
        var tuple = (42, 43, 44, 45, 46, 47, 48);
        var span = tuple.AsSpan();
        False(span.IsEmpty);
        Equal(7, span.Length);
        Equal(42, span[0]);
        Equal(43, span[1]);
        Equal(44, span[2]);
        Equal(45, span[3]);
        Equal(46, span[4]);
        Equal(47, span[5]);
        Equal(48, span[6]);

        span[0] = 52;
        span[1] = 53;
        span[2] = 54;
        span[3] = 55;
        span[4] = 56;
        span[5] = 57;
        span[6] = 58;
        Equal(52, tuple.Item1);
        Equal(53, tuple.Item2);
        Equal(54, tuple.Item3);
        Equal(55, tuple.Item4);
        Equal(56, tuple.Item5);
        Equal(57, tuple.Item6);
        Equal(58, tuple.Item7);
    }

    [Fact]
    public static void Tuple7ToReadOnlySpan()
    {
        var tuple = (42, 43, 44, 45, 46, 47, 48);
        var span = tuple.AsReadOnlySpan();
        False(span.IsEmpty);
        Equal(7, span.Length);
        Equal(42, span[0]);
        Equal(43, span[1]);
        Equal(44, span[2]);
        Equal(45, span[3]);
        Equal(46, span[4]);
        Equal(47, span[5]);
        Equal(48, span[6]);
    }

    [Fact]
    public static unsafe void ForEachUsingPointer()
    {
        int[] array = { 1, 2, 3 };
        array.ForEach(&Exists, array);

        static void Exists(ref int item, int[] array) => Contains(item, array);
    }

    [Fact]
    public static void ConcatStrings()
    {
        using (var buffer = string.Concat([string.Empty], allocator: null))
        {
            Empty(buffer.Span.ToString());
        }

        var tuple1 = new ValueTuple<string>("Hello, world!");
        using (var buffer = string.Concat(tuple1.AsReadOnlySpan(), allocator: null))
        {
            Equal("Hello, world!", buffer.Span.ToString());
        }

        var tuple2 = ("Hello, ", "world!");
        using (var buffer = string.Concat(tuple2.AsReadOnlySpan(), allocator: null))
        {
            Equal("Hello, world!", buffer.Span.ToString());
        }
    }

    [Fact]
    public static void SplitSpanByLength()
    {
        Span<char> chars = ['a', 'b', 'c', 'd'];
        var head = chars.TrimLength(2, out var rest);
        Equal("ab", head.ToString());
        Equal("cd", rest.ToString());

        head = chars.TrimLength(0, out rest);
        Equal(string.Empty, head.ToString());
        Equal(chars.ToString(), rest.ToString());

        head = chars.TrimLength(chars.Length, out rest);
        Equal(chars.ToString(), head.ToString());
        Equal(string.Empty, rest.ToString());
    }

    [Fact]
    public static void SwapElements()
    {
        Span<byte> expected = RandomBytes(SpanOwner<byte>.StackallocThreshold * 4 + 2);
        Span<byte> actual = expected.ToArray();
        var midpoint = actual.Length >> 1;
        actual.Slice(0, midpoint).Swap(actual.Slice(midpoint));
        Equal(expected.Slice(midpoint), actual.Slice(0, midpoint));
        Equal(expected.Slice(0, midpoint), actual.Slice(midpoint));
    }

    [Fact]
    public static void TransformElements()
    {
        // left < right
        Span<int> input = [1, 2, 3, 4, 5, 6];
        input.Swap(0..2, 3..6);
        Equal(stackalloc int[] { 4, 5, 6, 3, 1, 2 }, input);

        // left > right
        input = [1, 2, 3, 4, 5, 6];
        input.Swap(0..3, 4..6);
        Equal(stackalloc int[] { 5, 6, 4, 1, 2, 3 }, input);

        // left is zero length
        input = [1, 2, 3, 4, 5, 6];
        input.Swap(1..1, 3..6);
        Equal(stackalloc int[] { 1, 4, 5, 6, 2, 3 }, input);

        // right is zero length
        input = [1, 2, 3, 4, 5, 6];
        input.Swap(..2, 3..3);
        Equal(stackalloc int[] { 3, 1, 2, 4, 5, 6 }, input);

        // no space between ranges
        input = [1, 2, 3, 4, 5, 6];
        input.Swap(..2, 2..6);
        Equal(stackalloc int[] { 3, 4, 5, 6, 1, 2 }, input);

        // left == right
        input = [1, 2, 3, 4, 5, 6];
        input.Swap(..3, 3..6);
        Equal(stackalloc int[] { 4, 5, 6, 1, 2, 3 }, input);

        // left and right are empty
        input = [1, 2, 3, 4, 5, 6];
        input.Swap(1..1, 5..5);
        Equal(stackalloc int[] { 1, 2, 3, 4, 5, 6 }, input);

        // both ranges start at the same index
        input = [1, 2, 3, 4, 5, 6];
        input.Swap(2..2, 2..4);
        Equal(stackalloc int[] { 1, 2, 3, 4, 5, 6 }, input);
        input.Swap(2..4, 2..2);
        Equal(stackalloc int[] { 1, 2, 3, 4, 5, 6 }, input);

        // overlapping
        Throws<ArgumentException>(() => new[] { 1, 2, 3, 4, 5, 6 }.AsSpan().Swap(..2, 1..3));
    }

    [Theory]
    [InlineData(1, 0, 1000)]
    [InlineData(1000, 3, 1)]
    [InlineData(700, 0, 300)]
    [InlineData(1000, 1000, 1000)]
    [InlineData(3, 1000, 5)]
    [InlineData(5, 1000, 3)]
    public static void SwapLargeRanges(int length1, int gapLength, int length2)
    {
        var expected = Enumerable.Range(0, length1 + gapLength + length2 + 2).ToArray();
        var actual = expected.AsSpan().ToArray().AsSpan();
        actual.Swap(1..(length1 + 1), (length1 + gapLength + 1)..^1);

        var range1 = expected.AsSpan(1, length1);
        var gap = expected.AsSpan(length1 + 1, gapLength);
        var range2 = expected.AsSpan(length1 + gapLength + 1, length2);
        Equal(expected[0], actual[0]);
        Equal(range2, actual.Slice(1, length2));
        Equal(gap, actual.Slice(length2 + 1, gapLength));
        Equal(range1, actual.Slice(length2 + gapLength + 1, length1));
        Equal(expected[^1], actual[^1]);
    }

    [Fact]
    public static void SwapReferenceElements()
    {
        var expected = Enumerable.Range(0, SpanOwner<string>.StackallocThreshold * 4 + 3).Select(static i => i.ToString()).ToArray();
        Span<string> actual = expected.AsSpan().ToArray();
        var midpoint = actual.Length >> 1;
        actual.Slice(0, midpoint).Swap(actual.Slice(midpoint, midpoint));
        Equal(expected.AsSpan(midpoint, midpoint), actual.Slice(0, midpoint));
        Equal(expected.AsSpan(0, midpoint), actual.Slice(midpoint, midpoint));
        Equal(expected[^1], actual[^1]);
    }

    private record struct LargeStruct(string Value, long A = 0L, long B = 0L, long C = 0L, long D = 0L);

    [Fact]
    public static void SwapLargeStructElements()
    {
        // the struct is too large to be buffered in InlineArray16<T>
        True(SpanOwner<LargeStruct>.StackallocThreshold < 16);

        var expected = Enumerable.Range(0, 37).Select(static i => new LargeStruct(i.ToString(), i)).ToArray();
        Span<LargeStruct> actual = expected.AsSpan().ToArray();
        var midpoint = actual.Length >> 1;
        actual.Slice(0, midpoint).Swap(actual.Slice(midpoint, midpoint));
        Equal(expected.AsSpan(midpoint, midpoint), actual.Slice(0, midpoint));
        Equal(expected.AsSpan(0, midpoint), actual.Slice(midpoint, midpoint));
        Equal(expected[^1], actual[^1]);
    }

    [Fact]
    public static void SwapOverlappedSpans()
    {
        var array = new int[10];
        Throws<ArgumentException>(() => array.AsSpan(0, 5).Swap(array.AsSpan(4, 5)));
        Throws<ArgumentException>(() => array.AsSpan(2, 5).Swap(array.AsSpan(2, 5)));

        // empty spans never overlap
        array.AsSpan(3, 0).Swap(array.AsSpan(3, 0));
    }

    [Fact]
    public static void MoveRange()
    {
        // move from left to right
        Span<int> input = [1, 2, 3, 4, 5, 6];
        input.Move(..2, 3);
        Equal(stackalloc int[] { 3, 1, 2, 4, 5, 6 }, input);

        // move from left to right
        input = [1, 2, 3, 4, 5, 6];
        input.Move(1..3, 6);
        Equal(stackalloc int[] { 1, 4, 5, 6, 2, 3 }, input);

        // move from right to left
        input.Move(4..6, 1);
        Equal(stackalloc int[] { 1, 2, 3, 4, 5, 6 }, input);

        // destination is the start or the end of the range
        input.Move(2..4, 2);
        Equal(stackalloc int[] { 1, 2, 3, 4, 5, 6 }, input);
        input.Move(2..4, 4);
        Equal(stackalloc int[] { 1, 2, 3, 4, 5, 6 }, input);

        // empty range
        input.Move(1..1, 5);
        Equal(stackalloc int[] { 1, 2, 3, 4, 5, 6 }, input);

        // out of range
        Throws<ArgumentOutOfRangeException>(() => new[] { 1, 2, 3, 4, 5, 6 }.AsSpan().Move(..2, 1));
        Throws<ArgumentOutOfRangeException>(() => new[] { 1, 2, 3, 4, 5, 6 }.AsSpan().Move(..2, 7));
        Throws<ArgumentOutOfRangeException>(() => new[] { 1, 2, 3, 4, 5, 6 }.AsSpan().Move(1..1, 7));
        Throws<ArgumentOutOfRangeException>(() => new[] { 1, 2, 3, 4, 5, 6 }.AsSpan().Move(..2, ^7));
    }

    [Theory]
    [InlineData(1, 1000)]
    [InlineData(1000, 1)]
    [InlineData(700, 300)]
    [InlineData(1000, 1000)]
    public static void MoveLargeRange(int length, int gapLength)
    {
        // move from left to right
        var expected = Enumerable.Range(0, length + gapLength + 2).ToArray();
        var actual = expected.AsSpan().ToArray().AsSpan();
        actual.Move(1..(length + 1), length + gapLength + 1);
        Equal(expected[0], actual[0]);
        Equal(expected.AsSpan(length + 1, gapLength), actual.Slice(1, gapLength));
        Equal(expected.AsSpan(1, length), actual.Slice(gapLength + 1, length));
        Equal(expected[^1], actual[^1]);

        // move back
        actual.Move((gapLength + 1)..(gapLength + length + 1), 1);
        Equal(expected, actual);

        // reference type
        var expectedStrings = Array.ConvertAll(expected, static i => i.ToString());
        var actualStrings = expectedStrings.AsSpan().ToArray().AsSpan();
        actualStrings.Move(1..(length + 1), length + gapLength + 1);
        Equal(expectedStrings.AsSpan(length + 1, gapLength), actualStrings.Slice(1, gapLength));
        Equal(expectedStrings.AsSpan(1, length), actualStrings.Slice(gapLength + 1, length));
        actualStrings.Move((gapLength + 1)..(gapLength + length + 1), 1);
        Equal(expectedStrings, actualStrings);
    }

    [Fact]
    public static void AdvanceReadOnlySpan()
    {
        ReadOnlySpan<int> array = [10, 20, 30];
        Equal(10, array.Advance());
        Equal([20, 30], array.Advance(2));
    }

    [Fact]
    public static void AdvanceSpan()
    {
        Span<int> array = [10, 20, 30];
        Equal(10, array.Advance());
        Equal([20, 30], array.Advance(2));
    }
    
    [Fact]
    public static void CheckMask()
    {
        ReadOnlySpan<byte> value = [1, 1, 0];
        
        True(value.CheckMask<byte>([0, 1, 0]));
        True(value.CheckMask<byte>([1, 1, 0]));
        False(value.CheckMask<byte>([0, 0, 1]));
    }

    [Fact]
    public static void CheckLargeMask()
    {
        var value = RandomBytes(1024);
        if (value[0] is byte.MaxValue)
            value[0] = byte.MaxValue - 1;
        
        var mask = value.AsSpan().ToArray();
        mask.AsSpan(0, 512).Clear();

        True(new ReadOnlySpan<byte>(value).CheckMask(mask));
        mask[0] = (byte)~value[0];

        False(new ReadOnlySpan<byte>(value).CheckMask(mask));
    }

    [Fact]
    public static void IsBitwiseAndNonZero()
    {
        ReadOnlySpan<byte> value = [1, 1, 0];

        True(value.IsBitwiseAndNonZero<byte>([0, 1, 1]));
        True(value.IsBitwiseAndNonZero<byte>([1, 1, 1]));
        False(value & (ReadOnlySpan<byte>)[0, 0, 1]);
    }
    
    [Fact]
    public static void IsBitwiseAndNonZeroLargeMask()
    {
        var value = RandomBytes(1024);
        var mask = new byte[value.Length];

        for (var i = 0; i < value.Length; i++)
        {
            var b = value[i];
            if ((b & 1) is 1)
            {
                mask[i] = b;
                break;
            }
        }

        True(new ReadOnlySpan<byte>(value).IsBitwiseAndNonZero(mask));
        
        Array.Clear(mask);
        False(new ReadOnlySpan<byte>(value).IsBitwiseAndNonZero(mask));
    }

    [Fact]
    public static void IsZeroedChecksEveryByte()
    {
        var buffer = new byte[259];
        buffer[0] = 1;
        for (var length = 0; length <= 257; length++)
        {
            var span = buffer.AsSpan(1, length);
            buffer[length + 1] = 1;
            True(span.IsZeroed);
            foreach (ref var b in span)
            {
                b = 0x80;
                False(span.IsZeroed);
                b = 0;
            }

            buffer[length + 1] = 0;
        }
    }

    [Fact]
    public static void IsMemZero()
    {
        Span<int> span = [10, 20, 30, 40];
        False(span.IsZeroed);
        
        span.Clear();
        True(span.IsZeroed);
    }
}