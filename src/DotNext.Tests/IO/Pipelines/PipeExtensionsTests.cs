using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Text;

namespace DotNext.IO.Pipelines;

using Buffers;
using Buffers.Binary;
using Text;

public sealed class PipeExtensionsTests : Test
{
    [Fact]
    public static async Task EncodeDecodeIntegers()
    {
        static async void WriteValuesAsync(PipeWriter writer)
        {
            writer.WriteLittleEndian(42L);
            writer.WriteLittleEndian(43UL);
            writer.WriteLittleEndian(44);
            writer.WriteBigEndian(45U);
            writer.WriteBigEndian<short>(46);
            writer.WriteBigEndian<ushort>(47);
            await writer.FlushAsync();
            await writer.CompleteAsync();
        }

        var pipe = new Pipe();
        WriteValuesAsync(pipe.Writer);
        Equal(42L, await pipe.Reader.ReadLittleEndianAsync<long>(TestToken));
        Equal(43UL, await pipe.Reader.ReadLittleEndianAsync<ulong>(TestToken));
        Equal(44, await pipe.Reader.ReadLittleEndianAsync<int>(TestToken));
        Equal(45U, await pipe.Reader.ReadBigEndianAsync<uint>(TestToken));
        Equal(46, await pipe.Reader.ReadBigEndianAsync<short>(TestToken));
        Equal(47, await pipe.Reader.ReadBigEndianAsync<ushort>(TestToken));
    }

    [Fact]
    public static async Task EncodeDecodeMemory()
    {
        static async void WriteValueAsync(Memory<byte> memory, PipeWriter writer)
        {
            await writer.WriteAsync(memory);
            await writer.CompleteAsync();
        }

        var pipe = new Pipe();
        WriteValueAsync(new byte[] { 1, 5, 8, 9, 10 }, pipe.Writer);
        var portion1 = new byte[3];
        var portion2 = new byte[2];
        await pipe.Reader.ReadExactlyAsync(portion1, TestToken);
        await pipe.Reader.ReadExactlyAsync(portion2, TestToken);
        Equal(1, portion1[0]);
        Equal(5, portion1[1]);
        Equal(8, portion1[2]);
        Equal(9, portion2[0]);
        Equal(10, portion2[1]);
    }

    [Fact]
    public static async Task EndOfMemory()
    {
        static async void WriteValueAsync(Memory<byte> memory, PipeWriter writer)
        {
            await writer.WriteAsync(memory);
            await writer.CompleteAsync();
        }

        var pipe = new Pipe();
        WriteValueAsync(new byte[] { 1, 5, 8, 9, 10 }, pipe.Writer);
        Memory<byte> result = new byte[124];
        await ThrowsAsync<EndOfStreamException>(() => pipe.Reader.ReadExactlyAsync(result, TestToken).AsTask());
    }

    [Fact]
    public static async Task EncodeDecodeMemory2()
    {
        static async void WriteValueAsync(Memory<byte> memory, PipeWriter writer)
        {
            await writer.WriteAsync(memory);
            await writer.CompleteAsync();
        }

        var pipe = new Pipe();
        WriteValueAsync(new byte[] { 1, 5, 8, 9, 10 }, pipe.Writer);
        var portion1 = new byte[3];
        var portion2 = new byte[2];
        Equal(3, await pipe.Reader.ReadAsync(portion1, TestToken));
        Equal(2, await pipe.Reader.ReadAsync(portion2, TestToken));
        Equal(1, portion1[0]);
        Equal(5, portion1[1]);
        Equal(8, portion1[2]);
        Equal(9, portion2[0]);
        Equal(10, portion2[1]);
    }

    [Fact]
    public static async Task EndOfMemory2()
    {
        static async void WriteValueAsync(Memory<byte> memory, PipeWriter writer)
        {
            await writer.WriteAsync(memory, TestToken);
            await writer.CompleteAsync();
        }

        var pipe = new Pipe();
        WriteValueAsync(new byte[] { 1, 5, 8, 9, 10 }, pipe.Writer);
        Memory<byte> result = new byte[124];
        Equal(5, await pipe.Reader.ReadAsync(result, TestToken));
    }

    [Fact]
    public static async Task EncodeDecodeValue2()
    {
        static async void WriteValueAsync(PipeWriter writer)
        {
            writer.WriteLittleEndian(20L);
            writer.WriteLittleEndian(0L);
            await writer.FlushAsync(TestToken);
            await writer.CompleteAsync();
        }

        var pipe = new Pipe();
        WriteValueAsync(pipe.Writer);
        Equal(20, await pipe.Reader.ReadLittleEndianAsync<Int128>(TestToken));
    }

    [Fact]
    public static async Task EndOfStream()
    {
        static async void WriteValueAsync(PipeWriter writer)
        {
            writer.WriteLittleEndian(0L);
            await writer.FlushAsync();
            await writer.CompleteAsync();
        }

        var pipe = new Pipe();
        WriteValueAsync(pipe.Writer);
        await ThrowsAsync<EndOfStreamException>(pipe.Reader.ReadLittleEndianAsync<Int128>(TestToken).AsTask);
    }

    private static async Task EncodeDecodeStringAsync(Encoding encoding, string value, LengthFormat lengthEnc)
    {
        var pipe = new Pipe();
        pipe.Writer.Encode(value.AsSpan(), encoding, lengthEnc);
        await pipe.Writer.FlushAsync();

        using var result = await pipe.Reader.DecodeAsync(encoding, lengthEnc);
        Equal(value, result.ToString());
    }

    [Theory]
    [InlineData(LengthFormat.Compressed)]
    [InlineData(LengthFormat.LittleEndian)]
    [InlineData(LengthFormat.BigEndian)]
    public static async Task EncodeDecodeString(LengthFormat lengthEnc)
    {
        const string testString = "abc^$&@^$&@)(_+~";
        await EncodeDecodeStringAsync(Encoding.UTF8, testString, lengthEnc);
        await EncodeDecodeStringAsync(Encoding.Unicode, testString, lengthEnc);
        await EncodeDecodeStringAsync(Encoding.UTF32, testString, lengthEnc);
        await EncodeDecodeStringAsync(Encoding.ASCII, testString, lengthEnc);
    }

    [Fact]
    public static async Task CopyToBuffer()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(new byte[] { 10, 20, 30 }, TestToken);
        await pipe.Writer.CompleteAsync();
        var buffer = new ArrayBufferWriter<byte>();
        await pipe.Reader.CopyToAsync<BufferConsumer<byte>>(new(buffer), TestToken);
        Equal<byte>([10, 20, 30], buffer.WrittenSpan);
    }

    [Fact]
    public static async Task ReadBlockUsingCallback()
    {
        static async void WriteValuesAsync(PipeWriter writer)
        {
            writer.WriteLittleEndian(42L);
            writer.WriteLittleEndian(43UL);
            writer.WriteLittleEndian(44);
            writer.WriteLittleEndian(45U);
            writer.WriteLittleEndian<short>(46);
            writer.WriteLittleEndian<ushort>(47);
            await writer.FlushAsync();
            await writer.CompleteAsync();
        }

        var pipe = new Pipe();
        WriteValuesAsync(pipe.Writer);
        var buffer = new ArrayBufferWriter<byte>();
        await pipe.Reader.CopyToAsync<BufferConsumer<byte>>(new(buffer), TestToken);

        var reader = new SequenceReader(buffer.WrittenMemory);
        Equal(42L, reader.ReadLittleEndian<long>());
        Equal(43UL, reader.ReadLittleEndian<ulong>());
        Equal(44, reader.ReadLittleEndian<int>());
        Equal(45U, reader.ReadLittleEndian<uint>());
        Equal(46, reader.ReadLittleEndian<short>());
        Equal(47, reader.ReadLittleEndian<ushort>());
    }

    [Fact]
    public static async Task ReadToEndUsingAsyncCallback()
    {
        static async void WriteValuesAsync(PipeWriter writer)
        {
            writer.WriteLittleEndian(42L);
            writer.WriteLittleEndian(43UL);
            writer.WriteLittleEndian(44);
            writer.WriteLittleEndian(45U);
            writer.WriteLittleEndian<short>(46);
            writer.WriteLittleEndian<ushort>(47);
            await writer.FlushAsync();
            await writer.CompleteAsync();
        }

        var pipe = new Pipe();
        WriteValuesAsync(pipe.Writer);
        var buffer = new ArrayBufferWriter<byte>();
        await pipe.Reader.CopyToAsync<BufferConsumer<byte>>(new(buffer), TestToken);
        Equal(28, buffer.WrittenCount);
        var reader = new SequenceReader(buffer.WrittenMemory);
        Equal(42L, reader.ReadLittleEndian<long>());
        Equal(43UL, reader.ReadLittleEndian<ulong>());
        Equal(44, reader.ReadLittleEndian<int>());
        Equal(45U, reader.ReadLittleEndian<uint>());
        Equal(46, reader.ReadLittleEndian<short>());
        Equal(47, reader.ReadLittleEndian<ushort>());
    }

    [Fact]
    public static async Task ReadToEndUsingCallback()
    {
        static async void WriteValuesAsync(PipeWriter writer)
        {
            writer.WriteLittleEndian(42L);
            writer.WriteLittleEndian(43UL);
            writer.WriteLittleEndian(44);
            writer.WriteLittleEndian(45U);
            writer.WriteLittleEndian<short>(46);
            writer.WriteLittleEndian<ushort>(47);
            await writer.FlushAsync();
            await writer.CompleteAsync();
        }

        var pipe = new Pipe();
        WriteValuesAsync(pipe.Writer);
        var buffer = new ArrayBufferWriter<byte>();
        await pipe.Reader.CopyToAsync<BufferConsumer<byte>>(new(buffer), TestToken);
        Equal(28, buffer.WrittenCount);
        var reader = new SequenceReader(buffer.WrittenMemory);
        Equal(42L, reader.ReadLittleEndian<long>());
        Equal(43UL, reader.ReadLittleEndian<ulong>());
        Equal(44, reader.ReadLittleEndian<int>());
        Equal(45U, reader.ReadLittleEndian<uint>());
        Equal(46, reader.ReadLittleEndian<short>());
        Equal(47, reader.ReadLittleEndian<ushort>());
    }

    [Fact]
    public static void ReadBlockSynchronously()
    {
        var pipe = new Pipe();
        pipe.Writer.Write(new byte[] { 10, 20, 30 });
        False(pipe.Reader.TryReadExactly(10L, out var result));
        True(result.Buffer.IsEmpty);
        False(result.IsCanceled);
        False(result.IsCompleted);

        pipe.Writer.Complete();
        True(pipe.Reader.TryReadExactly(3L, out result));
        True(result.IsCompleted);
        False(result.Buffer.IsEmpty);
        Equal(3L, result.Buffer.Length);
        Equal(10, result.Buffer.FirstSpan[0]);
        Equal(20, result.Buffer.FirstSpan[1]);
        Equal(30, result.Buffer.FirstSpan[2]);
    }

    [Fact]
    public static async Task ReadPortionAsync()
    {
        var portion1 = RandomBytes(64);
        var portion2 = RandomBytes(64);

        var reader = PipeReader.Create(ReadOnlyMemory<byte>.Concat(new ReadOnlyMemory<byte>(portion1), portion2));

        await using (var enumerator = reader.ReadAllAsync(TestToken).GetAsyncEnumerator(TestToken))
        {
            True(await enumerator.MoveNextAsync());
            Equal(portion1, enumerator.Current);
            True(await enumerator.MoveNextAsync());
        }

        await using (var enumerator = reader.ReadAllAsync(TestToken).GetAsyncEnumerator(TestToken))
        {
            True(await enumerator.MoveNextAsync());
            Equal(portion2, enumerator.Current);
            False(await enumerator.MoveNextAsync());
        }
    }

    [Fact]
    public static async Task ReadBlockExactlyAsync()
    {
        var bytes = RandomBytes(128);

        var reader = PipeReader.Create(new(bytes));

        using var destination = new MemoryStream();
        await foreach (var chunk in reader.ReadExactlyAsync(64L, TestToken))
        {
            await destination.WriteAsync(chunk, TestToken);
        }

        Equal(new ReadOnlySpan<byte>(bytes, 0, 64), destination.ToArray());
    }

    [Fact]
    public static void ReadEmptyBlockAsync()
    {
        var reader = PipeReader.Create(ReadOnlySequence<byte>.Empty);

        Empty(reader.ReadExactlyAsync(0L, TestToken));
    }

    [Fact]
    public static async Task ReadInvalidSizedBlockAsync()
    {
        var reader = PipeReader.Create(ReadOnlySequence<byte>.Empty);

        await using var enumerator = reader.ReadExactlyAsync(-1L, TestToken).GetAsyncEnumerator(TestToken);
        await ThrowsAsync<ArgumentOutOfRangeException>(enumerator.MoveNextAsync().AsTask);
    }

    [Fact]
    public static async Task DecodeNullTerminatedStringAsync()
    {
        var pipe = new Pipe();
        pipe.Writer.Write("Привет, мир!"u8);
        pipe.Writer.Write(stackalloc byte[] { 0, 0 });
        await pipe.Writer.CompleteAsync();

        var writer = new ArrayBufferWriter<char>();
        await pipe.Reader.ReadUtf8Async(writer, TestToken);
        Equal("Привет, мир!", writer.WrittenSpan.ToString());
    }

    [Fact]
    public static async Task WriteLargeData()
    {
        var pipe = new Pipe();
        var expectedData = RandomBytes(1024 * 1024);
        
        await Task.WhenAll(WriteAsync(), ReadAsync());

        async Task WriteAsync()
        {
            await pipe.Writer.WriteAsync(expectedData);
            await pipe.Writer.CompleteAsync();
        }

        async Task ReadAsync()
        {
            var offset = 0;
            await foreach (var block in pipe.Reader.ReadAllAsync())
            {
                Equal(expectedData.AsSpan(offset, block.Length), block.Span);
                offset += block.Length;
            }
        }
    }

    private static byte[] EncodeWithLength(ReadOnlySpan<byte> payload, byte trailer)
    {
        var result = new byte[sizeof(int) + payload.Length + 1];
        BinaryPrimitives.WriteInt32LittleEndian(result, payload.Length);
        payload.CopyTo(result.AsSpan(sizeof(int)));
        result[^1] = trailer;
        return result;
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(3, 4)]
    [InlineData(7, 16)]
    [InlineData(1024, 16)]
    public static async Task DecodeStringInChunksFromSegments(int segmentSize, int bufferSize)
    {
        const string expected = "Привет, мир! Hello, world!";
        var reader = PipeReader.Create(ToReadOnlySequence<byte>(EncodeWithLength(Encoding.UTF8.GetBytes(expected), trailer: 42), segmentSize));

        var actual = new StringBuilder();
        await foreach (var chunk in reader.DecodeAsync(Encoding.UTF8, LengthFormat.LittleEndian, new char[bufferSize], TestToken))
            actual.Append(chunk.Span);

        Equal(expected, actual.ToString());

        // the string is consumed exactly
        Equal(42, await reader.ReadLittleEndianAsync<byte>(TestToken));
    }

    [Fact]
    public static async Task ReadBlockExactlyFromIncompletePipe()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 }, TestToken);

        using var destination = new MemoryStream();
        await foreach (var chunk in pipe.Reader.ReadExactlyAsync(4L, TestToken).WithCancellation(TestToken))
            await destination.WriteAsync(chunk, TestToken);

        Equal<byte>([1, 2, 3, 4], destination.ToArray());

        // the rest of the data stays in the pipe
        var rest = new byte[16];
        Equal(6, await pipe.Reader.ReadAsync(rest.AsMemory(), TestToken));
        Equal<byte>([5, 6, 7, 8, 9, 10], rest.AsSpan(0, 6));
    }

    [Fact]
    public static async Task ReadBlockExactlyFromCompletedPipe()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(new byte[] { 1, 2, 3 }, TestToken);
        await pipe.Writer.CompleteAsync();

        await using var enumerator = pipe.Reader.ReadExactlyAsync(4L, TestToken).GetAsyncEnumerator(TestToken);
        True(await enumerator.MoveNextAsync());
        await ThrowsAsync<EndOfStreamException>(enumerator.MoveNextAsync().AsTask);
    }

    [Fact]
    public static async Task DecodeNullTerminatedStringAfterCancellation()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync("abc\0"u8.ToArray(), TestToken);

        var writer = new ArrayBufferWriter<char>();
        pipe.Reader.CancelPendingRead();
        await ThrowsAnyAsync<OperationCanceledException>(pipe.Reader.ReadUtf8Async(writer, TestToken).AsTask);
        Equal(0, writer.WrittenCount);

        await pipe.Reader.ReadUtf8Async(writer, TestToken);
        Equal("abc", writer.WrittenSpan.ToString());
    }

    [Fact]
    public static async Task NegativeLength()
    {
        var bytes = EncodeWithLength("hello"u8, trailer: 0);
        BinaryPrimitives.WriteInt32LittleEndian(bytes, -5);

        await ThrowsAsync<InvalidDataException>(PipeReader.Create(new(bytes)).DecodeAsync(Encoding.UTF8, LengthFormat.LittleEndian, token: TestToken).AsTask);
        await ThrowsAsync<InvalidDataException>(PipeReader.Create(new(bytes)).ReadAsync(LengthFormat.LittleEndian, token: TestToken).AsTask);
    }

    [Fact]
    public static async Task ReuseDecoderAfterFailure()
    {
        var context = new DecodingContext(Encoding.UTF8, reuseDecoder: true);

        // the string is truncated in the middle of the 3-byte character
        var truncated = EncodeWithLength([0xE2, 0x82, 0xAC], trailer: 0).AsSpan(0, sizeof(int) + 2).ToArray();
        await ThrowsAsync<EndOfStreamException>(PipeReader.Create(new(truncated)).DecodeAsync(context, LengthFormat.LittleEndian, token: TestToken).AsTask);

        using var result = await PipeReader.Create(new(EncodeWithLength("abc"u8, trailer: 0))).DecodeAsync(context, LengthFormat.LittleEndian, token: TestToken);
        Equal("abc", result.Span.ToString());
    }

    [Fact]
    public static async Task ReadAtLeastWithZeroMinimum()
    {
        var pipe = new Pipe();
        var task = pipe.Reader.ReadAtLeastAsync(new byte[4], minimumSize: 0, TestToken);
        True(task.IsCompletedSuccessfully);
        Equal(0, await task);
    }

    [Fact]
    public static async Task ReadAtLeastSynchronously()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(new byte[] { 1, 2, 3, 4, 5, 6 }, TestToken);

        var destination = new byte[4];
        var task = pipe.Reader.ReadAtLeastAsync(destination, minimumSize: 2, TestToken);
        True(task.IsCompletedSuccessfully);
        Equal(4, await task);
        Equal<byte>([1, 2, 3, 4], destination);

        // the rest of the data stays in the pipe
        Equal(2, await pipe.Reader.ReadAtLeastAsync(destination, minimumSize: 2, TestToken));
        Equal<byte>([5, 6], destination.AsSpan(0, 2));
    }

    [Fact]
    public static async Task ReadAtLeastWaitsForData()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(new byte[] { 1 }, TestToken);

        var destination = new byte[4];
        var task = pipe.Reader.ReadAtLeastAsync(destination, minimumSize: 2, TestToken);
        False(task.IsCompleted);

        await pipe.Writer.WriteAsync(new byte[] { 2 }, TestToken);
        Equal(2, await task.AsTask().WaitAsync(DefaultTimeout, TestToken));
        Equal<byte>([1, 2], destination.AsSpan(0, 2));
    }

    [Fact]
    public static async Task ReadAtLeastFromCompletedPipe()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(new byte[] { 1, 2 }, TestToken);
        await pipe.Writer.CompleteAsync();

        await ThrowsAsync<EndOfStreamException>(pipe.Reader.ReadAtLeastAsync(new byte[4], minimumSize: 3, TestToken).AsTask);
    }

    [Fact]
    public static async Task ReadAtLeastCanceled()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(new byte[] { 1, 2 }, TestToken);

        await ThrowsAnyAsync<OperationCanceledException>(pipe.Reader.ReadAtLeastAsync(new byte[4], minimumSize: 1, new CancellationToken(canceled: true)).AsTask);

        pipe.Reader.CancelPendingRead();
        await ThrowsAnyAsync<OperationCanceledException>(pipe.Reader.ReadAtLeastAsync(new byte[4], minimumSize: 1, TestToken).AsTask);

        // the data is not consumed
        var destination = new byte[4];
        Equal(2, await pipe.Reader.ReadAtLeastAsync(destination, minimumSize: 2, TestToken));
        Equal<byte>([1, 2], destination.AsSpan(0, 2));
    }

    [Fact]
    public static async Task ReadAtLeastInvalidMinimum()
    {
        var pipe = new Pipe();
        await ThrowsAsync<ArgumentOutOfRangeException>(pipe.Reader.ReadAtLeastAsync(new byte[4], minimumSize: 5, TestToken).AsTask);
        await ThrowsAsync<ArgumentOutOfRangeException>(pipe.Reader.ReadAtLeastAsync(new byte[4], minimumSize: -1, TestToken).AsTask);
    }

    // a😀bcd: the 4-byte char split 3 + 1 between chunks produces a surrogate pair from 1 byte;
    // abc?defg: the dangling lead byte produces a replacement char in addition to the next chunk
    public static TheoryData<byte[]> ChunkBoundaryPayloads => new()
    {
        new byte[] { 0x61, 0xF0, 0x9F, 0x98, 0x80, 0x62, 0x63, 0x64 },
        new byte[] { 0x61, 0x62, 0x63, 0xE2, 0x64, 0x65, 0x66, 0x67 },
    };

    private static byte[] WithLengthPrefix(byte[] payload)
    {
        var result = new byte[sizeof(int) + payload.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(result, payload.Length);
        payload.CopyTo(result, sizeof(int));
        return result;
    }

    [Theory]
    [MemberData(nameof(ChunkBoundaryPayloads))]
    public static async Task DecodeInChunksAtCharBoundary(byte[] payload)
    {
        var actual = new StringBuilder();
        await foreach (var chunk in PipeReader.Create(new(WithLengthPrefix(payload))).DecodeAsync(Encoding.UTF8, LengthFormat.LittleEndian, new char[4], TestToken))
            actual.Append(chunk.Span);

        Equal(Encoding.UTF8.GetString(payload), actual.ToString());

        await using var enumerator = PipeReader.Create(new(WithLengthPrefix(payload))).DecodeAsync(Encoding.UTF8, LengthFormat.LittleEndian, new char[1], TestToken).GetAsyncEnumerator(TestToken);
        await ThrowsAsync<ArgumentException>(enumerator.MoveNextAsync().AsTask);
    }

    // the length prefix claims 500 MB, but the data is absent
    private static byte[] ClaimedLengthOnly()
    {
        var result = new byte[sizeof(int)];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(result, 500_000_000);
        return result;
    }

    private static byte[] LengthPrefixed(ReadOnlySpan<byte> payload)
    {
        var result = new byte[sizeof(int) + payload.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(result, payload.Length);
        payload.CopyTo(result.AsSpan(sizeof(int)));
        return result;
    }

    private sealed class AllocationTracker<T>
    {
        internal int MaxLength;

        internal MemoryAllocator<T> Allocator => length =>
        {
            MaxLength = int.Max(MaxLength, length);
            return MemoryAllocator<T>.Default(length);
        };
    }

    [Fact]
    public static async Task NoAllocationForAbsentData()
    {
        var bytes = new AllocationTracker<byte>();
        var chars = new AllocationTracker<char>();

        await ThrowsAsync<EndOfStreamException>(PipeReader.Create(new(ClaimedLengthOnly())).ReadAsync(LengthFormat.LittleEndian, bytes.Allocator, TestToken).AsTask);
        await ThrowsAsync<EndOfStreamException>(PipeReader.Create(new(ClaimedLengthOnly())).DecodeAsync(Encoding.UTF8, LengthFormat.LittleEndian, chars.Allocator, TestToken).AsTask);
        Equal(0, bytes.MaxLength);
        Equal(0, chars.MaxLength);
    }

    [Fact]
    public static async Task ReadLargeBlockFromConcurrentWriter()
    {
        var expectedString = string.Concat(Enumerable.Repeat("Привет, мир! ", 30_000));
        var expectedBytes = RandomBytes(300_000);

        var pipe = new Pipe();
        var writer = Task.Run(async () =>
        {
            foreach (var payload in new[] { LengthPrefixed(expectedBytes), LengthPrefixed(Encoding.UTF8.GetBytes(expectedString)) })
            {
                for (var offset = 0; offset < payload.Length; offset += 4096)
                    await pipe.Writer.WriteAsync(payload.AsMemory(offset, int.Min(4096, payload.Length - offset)), TestToken);
            }

            await pipe.Writer.CompleteAsync();
        }, TestToken);

        using (var block = await pipe.Reader.ReadAsync(LengthFormat.LittleEndian, token: TestToken))
            Equal(expectedBytes, block.Span);

        using (var chars = await pipe.Reader.DecodeAsync(Encoding.UTF8, LengthFormat.LittleEndian, token: TestToken))
            Equal(expectedString, chars.Span.ToString());

        await writer;
    }

    [Fact]
    public static async Task CopyFromStreamStopsWhenReaderCompleted()
    {
        using var source = new MemoryStream(new byte[1024 * 1024]);
        var pipe = new Pipe();
        await pipe.Reader.CompleteAsync();

        await pipe.Writer.CopyFromAsync(source, source.Length, TestToken);
        True(source.Position < source.Length);
    }

    [Theory]
    [InlineData(0, 1024)]
    [InlineData(1024, 1024)]
    [InlineData(100, 1024)]
    public static async Task WriteSequence(int segmentSize, int length)
    {
        var expected = RandomBytes(length);
        var sequence = segmentSize > 0 ? ToReadOnlySequence<byte>(expected, segmentSize) : new(expected);
        var pipe = new Pipe();

        await pipe.Writer.WriteAsync(sequence, TestToken);
        await pipe.Writer.CompleteAsync();

        var result = await pipe.Reader.ReadAtLeastAsync(length + 1, TestToken);
        Equal(expected, result.Buffer.ToArray());
        pipe.Reader.AdvanceTo(result.Buffer.End);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public static async Task WriteSequenceCanceledFlush(int segmentSize)
    {
        var bytes = RandomBytes(1024);
        var sequence = segmentSize > 0 ? ToReadOnlySequence<byte>(bytes, segmentSize) : new(bytes);
        var pipe = new Pipe();
        pipe.Writer.CancelPendingFlush();

        await ThrowsAnyAsync<OperationCanceledException>(pipe.Writer.WriteAsync(sequence, TestToken).AsTask);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public static async Task CancelPendingReadKeepsBufferedData(int bufferedBytes)
    {
        var bytes = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, 42L);
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(bytes.AsMemory(0, bufferedBytes), TestToken);
        pipe.Reader.CancelPendingRead();

        await ThrowsAnyAsync<OperationCanceledException>(() => pipe.Reader.ReadLittleEndianAsync<long>(TestToken).AsTask().WaitAsync(DefaultTimeout, TestToken));

        await pipe.Writer.WriteAsync(bytes.AsMemory(bufferedBytes), TestToken);
        Equal(42L, await pipe.Reader.ReadLittleEndianAsync<long>(TestToken).AsTask().WaitAsync(DefaultTimeout, TestToken));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public static async Task CancelPendingReadExactlyKeepsBufferedData(int bufferedBytes)
    {
        var bytes = RandomBytes(8);
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(bytes.AsMemory(0, bufferedBytes), TestToken);
        pipe.Reader.CancelPendingRead();

        var actual = new byte[bytes.Length];
        await ThrowsAnyAsync<OperationCanceledException>(() => pipe.Reader.ReadExactlyAsync(actual, TestToken).AsTask().WaitAsync(DefaultTimeout, TestToken));

        await pipe.Writer.WriteAsync(bytes.AsMemory(bufferedBytes), TestToken);
        await pipe.Reader.ReadExactlyAsync(actual, TestToken).AsTask().WaitAsync(DefaultTimeout, TestToken);
        Equal(bytes, actual);
    }
}