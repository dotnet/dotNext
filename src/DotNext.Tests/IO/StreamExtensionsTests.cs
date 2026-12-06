using System.Buffers;
using System.Text;

namespace DotNext.IO;

using Buffers;
using Buffers.Binary;
using Collections.Generic;

public sealed class StreamExtensionsTests : Test
{
    private static async Task ReadWriteStringUsingEncodingAsync(string value, Encoding encoding, int bufferSize, LengthFormat lengthEnc)
    {
        Memory<byte> buffer = new byte[bufferSize];
        using var ms = new MemoryStream();
        await ms.EncodeAsync(value.AsMemory(), encoding, lengthEnc, buffer);
        ms.Position = 0;
        var reader = IAsyncBinaryReader.Create(ms, buffer);
        True(reader.TryGetRemainingBytesCount(out long remainingCount));
        Equal(ms.Length, remainingCount);

        using var result = await reader.DecodeAsync(encoding, lengthEnc);
        Equal(value, result.ToString());
    }

    private static async Task ReadWriteStringUsingEncodingAsync(string value, Encoding encoding, LengthFormat lengthEnc)
    {
        Memory<byte> buffer = new byte[16];
        using var ms = new MemoryStream();
        await ms.EncodeAsync(value.AsMemory(), encoding, lengthEnc, buffer);
        ms.Position = 0;
        using var result = await ms.DecodeAsync(encoding, lengthEnc, buffer);
        Equal(value, result.ToString());
    }

    [Theory]
    [InlineData(LengthFormat.Compressed)]
    [InlineData(LengthFormat.LittleEndian)]
    [InlineData(LengthFormat.BigEndian)]
    public static async Task ReadWriteStringAsync(LengthFormat lengthEnc)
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

    [Theory]
    [InlineData(10, LengthFormat.Compressed)]
    [InlineData(15, LengthFormat.Compressed)]
    [InlineData(1024, LengthFormat.Compressed)]
    [InlineData(10, LengthFormat.LittleEndian)]
    [InlineData(15, LengthFormat.LittleEndian)]
    [InlineData(1024, LengthFormat.LittleEndian)]
    [InlineData(10, LengthFormat.BigEndian)]
    [InlineData(15, LengthFormat.BigEndian)]
    [InlineData(1024, LengthFormat.BigEndian)]
    public static async Task ReadWriteBufferedStringAsync(int bufferSize, LengthFormat lengthEnc)
    {
        const string testString1 = "Hello, world!&*(@&*(fghjwgfwffgw";
        await ReadWriteStringUsingEncodingAsync(testString1, Encoding.UTF8, bufferSize, lengthEnc);
        await ReadWriteStringUsingEncodingAsync(testString1, Encoding.Unicode, bufferSize, lengthEnc);
        await ReadWriteStringUsingEncodingAsync(testString1, Encoding.UTF32, bufferSize, lengthEnc);
        await ReadWriteStringUsingEncodingAsync(testString1, Encoding.ASCII, bufferSize, lengthEnc);
        const string testString2 = "������, ���!";
        await ReadWriteStringUsingEncodingAsync(testString2, Encoding.UTF8, bufferSize, lengthEnc);
        await ReadWriteStringUsingEncodingAsync(testString2, Encoding.Unicode, bufferSize, lengthEnc);
        await ReadWriteStringUsingEncodingAsync(testString2, Encoding.UTF32, bufferSize, lengthEnc);
    }

    [Fact]
    public static async Task ReadWriteMemoryUsingReader()
    {
        using var ms = new MemoryStream();
        ms.Write([1, 5, 7, 9]);
        ms.Position = 0;
        var reader = IAsyncBinaryReader.Create(ms, new byte[128]);
        var memory = new byte[4];
        await reader.ReadAsync(memory, TestToken);
        Equal(1, memory[0]);
        Equal(5, memory[1]);
        Equal(7, memory[2]);
        Equal(9, memory[3]);
    }

    [Fact]
    public static async Task ReadWriteBlittableTypeAsync()
    {
        Memory<byte> buffer = new byte[16];
        using var ms = new MemoryStream();
        await ms.WriteAsync<Blittable<decimal>>(new() { Value = 10M }, buffer, TestToken);
        ms.Position = 0;
        Equal(10M, (await ms.ReadAsync<Blittable<decimal>>(buffer, TestToken)).Value);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(16)]
    [InlineData(0x7F)]
    [InlineData(0x80)]
    public static async Task BinaryReaderInterop(int length)
    {
        var expected = Random.Shared.GetString(Alphabet + AlphabetUpperCase + Numbers, length);
        using var ms = new MemoryStream();
        await ms.EncodeAsync(expected.AsMemory(), Encoding.UTF8, LengthFormat.Compressed, new byte[16], TestToken);
        ms.Position = 0;
        using var reader = new BinaryReader(ms, Encoding.UTF8, true);
        Equal(expected, reader.ReadString());
    }

    [Theory]
    [InlineData(7)]
    [InlineData(16)]
    [InlineData(0x7F)]
    [InlineData(0x80)]
    public static async Task BinaryWriterInterop(int length)
    {
        var expected = Random.Shared.GetString(Alphabet + AlphabetUpperCase + Numbers, length);
        using var ms = new MemoryStream();
        await using (var writer = new BinaryWriter(ms, Encoding.UTF8, true))
        {
            writer.Write(expected);
        }
        ms.Position = 0;

        using var result = await ms.DecodeAsync(Encoding.UTF8, LengthFormat.Compressed, new byte[16], token: TestToken);
        Equal(expected, result.Span);
    }

    [Fact]
    public static void CombineStreams()
    {
        using var ms1 = new MemoryStream([1, 2, 3]);
        using var ms2 = new MemoryStream([4, 5, 6]);
        using var combined = Stream.Combine([ms1, ms2]);
        True(combined.CanRead);
        False(combined.CanWrite);
        False(combined.CanSeek);

        Span<byte> buffer = stackalloc byte[6];
        combined.ReadExactly(buffer);

        Equal<byte>([1, 2, 3, 4, 5, 6], buffer);
    }

    [Fact]
    public static async Task CombineStreamsAsync()
    {
        await using var ms1 = new MemoryStream([1, 2, 3]);
        await using var ms2 = new MemoryStream([4, 5, 6]);
        await using var combined = Stream.Combine([ms1, ms2]);

        var buffer = new byte[6];
        await combined.ReadExactlyAsync(buffer, TestToken);

        Equal([1, 2, 3, 4, 5, 6], buffer);
    }

    [Fact]
    public static void CopyCombinedStreams()
    {
        using var ms1 = new MemoryStream([1, 2, 3]);
        using var ms2 = new MemoryStream([4, 5, 6]);
        using var combined = Stream.Combine(IReadOnlyList<Stream>.Singleton(ms1).Append(ms2));
        using var result = new MemoryStream();

        combined.CopyTo(result, 128);
        Equal([1, 2, 3, 4, 5, 6], result.ToArray());
    }

    [Fact]
    public static async Task CopyCombinedStreamsAsync()
    {
        await using var ms1 = new MemoryStream([1, 2, 3]);
        await using var ms2 = new MemoryStream([4, 5, 6]);
        await using var combined = Stream.Combine([ms1, ms2]);
        await using var result = new MemoryStream();

        await combined.CopyToAsync(result, 128, TestToken);
        Equal([1, 2, 3, 4, 5, 6], result.ToArray());
    }

    [Fact]
    public static void ReadBytesFromCombinedStream()
    {
        using var ms1 = new MemoryStream([1, 2, 3]);
        using var ms2 = new MemoryStream([4, 5, 6]);
        using var combined = Stream.Combine([ms1, ms2]);

        Equal(1, combined.ReadByte());
        Equal(2, combined.ReadByte());
        Equal(3, combined.ReadByte());
        Equal(4, combined.ReadByte());
        Equal(5, combined.ReadByte());
        Equal(6, combined.ReadByte());
        Equal(-1, combined.ReadByte());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    public static void CombineManyStreams(byte streamCount)
    {
        using var stream = Stream.Combine(GetStreams(streamCount), leaveOpen: false);
        Equal(streamCount, stream.Length);
        var actual = new byte[streamCount];
        stream.ReadExactly(actual);
        var expected = Set.Range<byte, EnclosedEndpoint<byte>, DisclosedEndpoint<byte>>(0, streamCount);
        Equal(expected, actual);
        
        static IEnumerable<Stream> GetStreams(byte streamCount)
        {
            for (var i = 0; i < streamCount; i++)
            {
                var ms = new MemoryStream();
                ms.WriteByte((byte)i);
                ms.Seek(0L, SeekOrigin.Begin);
                yield return ms;
            }
        }
    }

    [Fact]
    public static async Task UnsupportedMethodsOfSparseStream()
    {
        await using var ms1 = new MemoryStream([1, 2, 3]);
        await using var ms2 = new MemoryStream([4, 5, 6]);
        await using var combined = Stream.Combine([ms1, ms2]);

        Throws<NotSupportedException>(() => combined.SetLength(0L));
        Throws<NotSupportedException>(() => combined.Seek(0L, default));
        Throws<NotSupportedException>(() => combined.Position.ToString());
        Throws<NotSupportedException>(() => combined.Position = 42L);
        Throws<NotSupportedException>(() => combined.WriteByte(1));
        Throws<NotSupportedException>(() => combined.Write(ReadOnlySpan<byte>.Empty));
        await ThrowsAsync<NotSupportedException>(async () => await combined.WriteAsync(ReadOnlyMemory<byte>.Empty, TestToken));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    public static async Task ZeroByteReadFromCombinedStreams(int streamCount)
    {
        var streams = new MemoryStream[streamCount];
        for (var i = 0; i < streamCount; i++)
            streams[i] = new MemoryStream([(byte)i]);

        await using var combined = Stream.Combine(streams, leaveOpen: false);

        Equal(0, combined.Read(Span<byte>.Empty));
        Equal(0, await combined.ReadAsync(Memory<byte>.Empty, TestToken));

        var actual = new byte[streamCount];
        combined.ReadExactly(actual);

        for (var i = 0; i < streamCount; i++)
            Equal((byte)i, actual[i]);
    }

    [Fact]
    public static void CombineInvalidStreams()
    {
        using var readable = new MemoryStream([1, 2, 3]);
        using var nonReadable = new TrackingStream { Readable = false };

        Throws<ArgumentNullException>("streams", () => Stream.Combine((IEnumerable<Stream>)null!));
        Throws<ArgumentNullException>("streams", () => Stream.Combine([null!]));
        Throws<ArgumentNullException>("streams", () => Stream.Combine([readable, null!]));
        Throws<ArgumentException>("streams", () => Stream.Combine([nonReadable]));
        Throws<ArgumentException>("streams", () => Stream.Combine([readable, nonReadable]));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    public static async Task DisposedSparseStreamThrows(int streamCount)
    {
        var streams = new MemoryStream[streamCount];
        for (var i = 0; i < streamCount; i++)
            streams[i] = new MemoryStream([(byte)i]);

        var combinedSync = Stream.Combine(streams, leaveOpen: true);
        True(combinedSync.CanRead);
        combinedSync.Dispose();
        False(combinedSync.CanRead);

        Throws<ObjectDisposedException>(() => combinedSync.Read(new byte[1]));
        Throws<ObjectDisposedException>(() => combinedSync.CopyTo(Stream.Null));
        Throws<ObjectDisposedException>(() => combinedSync.Length);
        Throws<ObjectDisposedException>(combinedSync.Flush);
        await ThrowsAsync<ObjectDisposedException>(async () => await combinedSync.ReadAsync(new byte[1], TestToken));
        await ThrowsAsync<ObjectDisposedException>(() => combinedSync.CopyToAsync(Stream.Null, TestToken));
        await ThrowsAsync<ObjectDisposedException>(() => combinedSync.FlushAsync(TestToken));

        var combinedAsync = Stream.Combine(streams, leaveOpen: false);
        await combinedAsync.DisposeAsync();
        False(combinedAsync.CanRead);

        Throws<ObjectDisposedException>(() => combinedAsync.Read(new byte[1]));
        await ThrowsAsync<ObjectDisposedException>(async () => await combinedAsync.ReadAsync(new byte[1], TestToken));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    public static async Task DisposeCombinedStreamsIsIdempotent(int streamCount)
    {
        var streams = new TrackingStream[streamCount];
        for (var i = 0; i < streamCount; i++)
            streams[i] = new();

        var combined = Stream.Combine(streams, leaveOpen: false);
        combined.Dispose();
        combined.Dispose();
        await combined.DisposeAsync();

        foreach (var stream in streams)
            Equal(1, stream.DisposeCount);

        for (var i = 0; i < streamCount; i++)
            streams[i] = new();

        combined = Stream.Combine(streams, leaveOpen: false);
        await combined.DisposeAsync();
        await combined.DisposeAsync();
        combined.Dispose();

        foreach (var stream in streams)
            Equal(1, stream.DisposeAsyncCount);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    public static async Task DisposeCombinedStreamsAggregatesExceptions(int streamCount)
    {
        var streams = new TrackingStream[streamCount];
        for (var i = 0; i < streamCount; i++)
            streams[i] = new();

        streams[0].ThrowOnDispose = true;
        var singleSync = Stream.Combine(streams, leaveOpen: false);
        Throws<InvalidOperationException>(singleSync.Dispose);
        foreach (var stream in streams)
            Equal(1, stream.DisposeCount);

        for (var i = 0; i < streamCount; i++)
            streams[i] = new() { ThrowOnDispose = i < 2 };

        var multiSync = Stream.Combine(streams, leaveOpen: false);
        var aggregateSync = Throws<AggregateException>(multiSync.Dispose);
        Equal(2, aggregateSync.InnerExceptions.Count);
        foreach (var stream in streams)
            Equal(1, stream.DisposeCount);

        for (var i = 0; i < streamCount; i++)
            streams[i] = new();

        streams[0].ThrowOnDispose = true;
        var singleAsync = Stream.Combine(streams, leaveOpen: false);
        await ThrowsAsync<InvalidOperationException>(singleAsync.DisposeAsync().AsTask);
        foreach (var stream in streams)
            Equal(1, stream.DisposeAsyncCount);

        for (var i = 0; i < streamCount; i++)
            streams[i] = new() { ThrowOnDispose = i < 2 };

        var multiAsync = Stream.Combine(streams, leaveOpen: false);
        var aggregateAsync = await ThrowsAsync<AggregateException>(multiAsync.DisposeAsync().AsTask);
        Equal(2, aggregateAsync.InnerExceptions.Count);
        foreach (var stream in streams)
            Equal(1, stream.DisposeAsyncCount);
    }

    [Fact]
    public static async Task CancelledOperationsOnCombinedStream()
    {
        await using var ms1 = new MemoryStream([1]);
        await using var ms2 = new MemoryStream([2]);
        await using var combined = Stream.Combine([ms1, ms2]);
        await combined.CopyToAsync(Stream.Null, TestToken);

        var canceledToken = new CancellationToken(canceled: true);
        await ThrowsAnyAsync<OperationCanceledException>(combined.ReadAsync(new byte[1], canceledToken).AsTask);
        await ThrowsAnyAsync<OperationCanceledException>(() => combined.CopyToAsync(Stream.Null, canceledToken));
        await ThrowsAnyAsync<OperationCanceledException>(() => combined.FlushAsync(canceledToken));
        await ThrowsAnyAsync<OperationCanceledException>(combined.WriteAsync(ReadOnlyMemory<byte>.Empty, canceledToken).AsTask);
    }

    [Fact]
    public static void CombinedStreamLengthOverflow()
    {
        using var s1 = new TrackingStream { CustomLength = long.MaxValue };
        using var s2 = new TrackingStream { CustomLength = 1L };
        using var combined = Stream.Combine([s1, s2]);

        Throws<OverflowException>(() => combined.Length);
    }

    [Fact]
    public static async Task ReadEmptyStream()
    {
        Equal(0, await Stream.Null.ReadAllAsync(64, token: TestToken).CountAsync(TestToken));
    }

    [Fact]
    public static async Task ReadEntireStream()
    {
        var bytes = RandomBytes(1024);
        using var source = new MemoryStream(bytes, false);
        using var destination = new MemoryStream(1024);

        await foreach (var chunk in source.ReadAllAsync(64, token: TestToken))
        {
            await destination.WriteAsync(chunk, TestToken);
        }

        Equal(bytes, destination.ToArray());
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    public static async Task DecodeNullTerminatedStringAsync(int bufferSize)
    {
        using var ms = new MemoryStream();
        ms.Write("Привет, \u263A!"u8);
        ms.WriteByte(0);
        ms.WriteByte(0);
        ms.Position = 0L;

        var writer = new ArrayBufferWriter<char>();
        await ms.ReadUtf8Async(new byte[bufferSize], writer, TestToken);
        Equal("Привет, \u263A!", writer.WrittenSpan.ToString());
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    public static async Task DecodeNullTerminatedString2Async(int bufferSize)
    {
        using var ms = new MemoryStream();
        ms.Write("Привет, \u263A!"u8);
        ms.WriteByte(0);
        ms.WriteByte(0);
        ms.Position = 0L;

        var writer = new StringBuilder();
        await ms.ReadUtf8Async(new byte[bufferSize], new char[Encoding.UTF8.GetMaxCharCount(bufferSize)], Write, writer, TestToken);
        Equal("Привет, \u263A!", writer.ToString());

        static ValueTask Write(ReadOnlyMemory<char> input, StringBuilder output, CancellationToken token)
        {
            output.Append(input.Span);
            return ValueTask.CompletedTask;
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    public static void DecodeNullTerminatedString(int bufferSize)
    {
        using var ms = new MemoryStream();
        ms.Write("Привет, \u263A!"u8);
        ms.WriteByte(0);
        ms.WriteByte(0);
        ms.Position = 0L;

        var writer = new ArrayBufferWriter<char>();
        ms.ReadUtf8(stackalloc byte[bufferSize], writer);
        Equal("Привет, \u263A!", writer.WrittenSpan.ToString());
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    public static void DecodeNullTerminatedString2(int bufferSize)
    {
        using var ms = new MemoryStream();
        ms.Write("Привет, \u263A!"u8);
        ms.WriteByte(0);
        ms.WriteByte(0);
        ms.Position = 0L;

        var writer = new StringBuilder();
        ms.ReadUtf8(stackalloc byte[bufferSize], new char[Encoding.UTF8.GetMaxCharCount(bufferSize)], Write, writer);
        Equal("Привет, \u263A!", writer.ToString());

        static void Write(ReadOnlySpan<char> input, StringBuilder output)
            => output.Append(input);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    public static void DecodeNullTerminatedStringNoTrailinigZeroByte(int bufferSize)
    {
        using var ms = new MemoryStream();
        ms.Write("Привет, \u263A!"u8);
        ms.Position = 0L;

        var writer = new ArrayBufferWriter<char>();
        ms.ReadUtf8(stackalloc byte[bufferSize], writer);
        Equal("Привет, \u263A!", writer.WrittenSpan.ToString());
    }

    [Fact]
    public static void DecodeNullTerminatedEmptyString()
    {
        using var ms = new MemoryStream();
        ms.Write("\0"u8);
        ms.WriteByte(0);
        ms.WriteByte(0);
        ms.Position = 0L;

        var writer = new ArrayBufferWriter<char>();
        ms.ReadUtf8(stackalloc byte[8], writer);
        Equal(string.Empty, writer.WrittenSpan.ToString());
    }
    
    [Fact]
    public static async Task ReadBlockAsSequenceAsync()
    {
        var bytes = RandomBytes(1024);
        using var source = new MemoryStream(bytes, false);
        using var destination = new MemoryStream(1024);

        await foreach (var chunk in source.ReadExactlyAsync(512L, 64, token: TestToken))
        {
            await destination.WriteAsync(chunk, TestToken);
        }

        Equal(new ReadOnlySpan<byte>(bytes, 0, 512), destination.ToArray());
    }

    [Fact]
    public static async Task NegativeLength()
    {
        var bytes = new byte[sizeof(int) + 5];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes, -5);
        var buffer = new byte[16];

        await ThrowsAsync<InvalidDataException>(new MemoryStream(bytes).ReadBlockAsync(LengthFormat.LittleEndian, token: TestToken).AsTask);
        await ThrowsAsync<InvalidDataException>(new MemoryStream(bytes).DecodeAsync(Encoding.UTF8, LengthFormat.LittleEndian, buffer, token: TestToken).AsTask);
        await ThrowsAsync<InvalidDataException>(new MemoryStream(bytes).ParseAsync<int>(LengthFormat.LittleEndian, buffer, provider: null, TestToken).AsTask);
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
        await foreach (var chunk in new MemoryStream(WithLengthPrefix(payload)).DecodeAsync(Encoding.UTF8, LengthFormat.LittleEndian, new char[4], new byte[16], TestToken))
            actual.Append(chunk.Span);

        Equal(Encoding.UTF8.GetString(payload), actual.ToString());

        await using var enumerator = new MemoryStream(WithLengthPrefix(payload)).DecodeAsync(Encoding.UTF8, LengthFormat.LittleEndian, new char[1], new byte[16], TestToken).GetAsyncEnumerator(TestToken);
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

    private sealed class NonSeekableStream(Stream stream) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) => stream.ReadAsync(buffer, token);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public static async Task NoAllocationForAbsentData()
    {
        var bytes = new AllocationTracker<byte>();
        var chars = new AllocationTracker<char>();
        var buffer = new byte[16];

        // the size of the seekable stream is known
        await ThrowsAsync<EndOfStreamException>(new MemoryStream(ClaimedLengthOnly()).ReadBlockAsync(LengthFormat.LittleEndian, bytes.Allocator, TestToken).AsTask);
        await ThrowsAsync<EndOfStreamException>(new MemoryStream(ClaimedLengthOnly()).DecodeAsync(Encoding.UTF8, LengthFormat.LittleEndian, buffer, chars.Allocator, TestToken).AsTask);
        True(bytes.MaxLength <= sizeof(int));
        Equal(0, chars.MaxLength);

        // the memory is allocated as the data arrives
        await ThrowsAsync<EndOfStreamException>(new NonSeekableStream(new MemoryStream(ClaimedLengthOnly())).ReadBlockAsync(LengthFormat.LittleEndian, bytes.Allocator, TestToken).AsTask);
        await ThrowsAsync<EndOfStreamException>(new NonSeekableStream(new MemoryStream(ClaimedLengthOnly())).DecodeAsync(Encoding.UTF8, LengthFormat.LittleEndian, buffer, chars.Allocator, TestToken).AsTask);
        True(bytes.MaxLength <= 64 * 1024);
        Equal(0, chars.MaxLength);

        // the default implementation of IAsyncBinaryReader
        await using var reader = new PoolingBufferedStream(new NonSeekableStream(new MemoryStream(ClaimedLengthOnly())));
        await ThrowsAsync<EndOfStreamException>(reader.As<IAsyncBinaryReader>().ReadAsync(LengthFormat.LittleEndian, bytes.Allocator, TestToken).AsTask);
        True(bytes.MaxLength <= 64 * 1024);
    }

    [Fact]
    public static async Task ReadLargeBlockFromNonSeekableStream()
    {
        var expectedString = string.Concat(Enumerable.Repeat("Привет, мир! ", 30_000));
        var expectedBytes = RandomBytes(300_000);
        var content = new MemoryStream();
        content.Write(LengthPrefixed(expectedBytes));
        content.Write(LengthPrefixed(Encoding.UTF8.GetBytes(expectedString)));
        content.Write(LengthPrefixed(expectedBytes));
        content.Write(LengthPrefixed(Encoding.UTF8.GetBytes(expectedString)));
        content.Position = 0L;

        var stream = new NonSeekableStream(content);
        using (var block = await stream.ReadBlockAsync(LengthFormat.LittleEndian, token: TestToken))
            Equal(expectedBytes, block.Span);

        using (var chars = await stream.DecodeAsync(Encoding.UTF8, LengthFormat.LittleEndian, new byte[16], token: TestToken))
            Equal(expectedString, chars.Span.ToString());

        // the default implementation of IAsyncBinaryReader
        await using var reader = new PoolingBufferedStream(stream);
        using (var block = await reader.As<IAsyncBinaryReader>().ReadAsync(LengthFormat.LittleEndian, token: TestToken))
            Equal(expectedBytes, block.Span);

        using (var chars = await reader.As<IAsyncBinaryReader>().DecodeAsync(Encoding.UTF8, LengthFormat.LittleEndian, token: TestToken))
            Equal(expectedString, chars.Span.ToString());
    }

    [Fact]
    public static async Task BufferTooSmallForLength()
    {
        using var stream = new MemoryStream();
        var buffer = new byte[2];

        await ThrowsAsync<ArgumentException>(() => stream.WriteAsync(new byte[10], LengthFormat.LittleEndian, buffer, TestToken).AsTask());
        await ThrowsAsync<ArgumentException>(() => stream.EncodeAsync("hello".AsMemory(), Encoding.Latin1, LengthFormat.LittleEndian, buffer, TestToken).AsTask());
        await ThrowsAsync<ArgumentException>(() => stream.FormatAsync(42, LengthFormat.LittleEndian, buffer, token: TestToken).AsTask());
        Equal(0L, stream.Length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public static async Task WriteSequence(int segmentSize)
    {
        var expected = RandomBytes(1024);
        var sequence = segmentSize > 0 ? ToReadOnlySequence<byte>(expected, segmentSize) : new(expected);
        using var stream = new MemoryStream();

        await stream.WriteAsync(sequence, TestToken);
        Equal(expected, stream.ToArray());
    }

    [Fact]
    public static async Task WriteBytesWithCompressedLengthMinimalBuffer()
    {
        await using var ms = new WriteCountingStream();
        await ms.WriteAsync(new byte[] { 1, 2, 3 }, LengthFormat.Compressed, new byte[1], TestToken);
        Equal(2, ms.WriteCount);

        await using var msSingle = new WriteCountingStream();
        await msSingle.WriteAsync(new byte[] { 1, 2, 3 }, LengthFormat.Compressed, new byte[4], TestToken);
        Equal(1, msSingle.WriteCount);
        Equal(new byte[] { 3, 1, 2, 3 }, msSingle.ToArray());

        await ThrowsAsync<ArgumentException>(() => ms.WriteAsync(new byte[128], LengthFormat.Compressed, new byte[1], TestToken).AsTask());

        await using var ms2 = new WriteCountingStream();
        var payload128 = RandomBytes(128);
        await ms2.WriteAsync(payload128, LengthFormat.Compressed, new byte[2], TestToken);
        Equal(2, ms2.WriteCount);
        ms2.Position = 0L;
        using var decoded = await ms2.ReadBlockAsync(LengthFormat.Compressed, token: TestToken);
        Equal(payload128, decoded.Span);
    }

    [Fact]
    public static async Task EncodeWithTightCompressedBufferAndSingleWrite()
    {
        await using var emptyStream = new WriteCountingStream();
        Equal(1L, await emptyStream.EncodeAsync(ReadOnlyMemory<char>.Empty, Encoding.UTF8, LengthFormat.Compressed, new byte[1], TestToken));
        Equal(1, emptyStream.WriteCount);
        Equal([0], emptyStream.ToArray());

        await using var singleWriteStream = new WriteCountingStream();
        Equal(3L, await singleWriteStream.EncodeAsync("ab".AsMemory(), Encoding.UTF8, LengthFormat.Compressed, new byte[3], TestToken));
        Equal(1, singleWriteStream.WriteCount);
        Equal([2, (byte)'a', (byte)'b'], singleWriteStream.ToArray());

        await using var splitWriteStream = new WriteCountingStream();
        Equal(4L, await splitWriteStream.EncodeAsync("abc".AsMemory(), Encoding.UTF8, LengthFormat.Compressed, new byte[3], TestToken));
        Equal(2, splitWriteStream.WriteCount);
        Equal([3, (byte)'a', (byte)'b', (byte)'c'], splitWriteStream.ToArray());
    }

    [Fact]
    public static async Task EncodeMultiChunkDoesNotFlushMidString()
    {
        await using var ms = new MemoryStream();
        var encoding = new StatefulMarkerEncoding();
        var written = await ms.EncodeAsync("abcdef".AsMemory(), encoding, lengthFormat: null, new byte[2], TestToken);
        Equal(written, ms.Length);
        Equal("abcdef!", Encoding.ASCII.GetString(ms.ToArray()));
    }

    [Fact]
    public static async Task FormatUtf8WithTightCompressedBufferAndShift()
    {
        await using var tightStream = new WriteCountingStream();
        var written = await tightStream.FormatAsync(42, LengthFormat.Compressed, new byte[3], provider: System.Globalization.CultureInfo.InvariantCulture, token: TestToken);
        Equal(3, written);
        Equal(1, tightStream.WriteCount);
        Equal([2, (byte)'4', (byte)'2'], tightStream.ToArray());

        var largeValue = new RepeatedCharUtf8Formattable('x', 130);
        await using var shiftedStream = new WriteCountingStream();
        written = await shiftedStream.FormatAsync(largeValue, LengthFormat.Compressed, new byte[132], token: TestToken);
        Equal(132, written);
        Equal(1, shiftedStream.WriteCount);
        shiftedStream.Position = 0L;
        using var decoded = await shiftedStream.DecodeAsync(Encoding.UTF8, LengthFormat.Compressed, new byte[16], token: TestToken);
        Equal(new string('x', 130), decoded.Span.ToString());

        await ThrowsAsync<ArgumentException>(() => shiftedStream.FormatAsync(largeValue, LengthFormat.Compressed, new byte[131], token: TestToken).AsTask());
    }

    [Fact]
    public static async Task FormatISpanFormattableUsesStackallocFastPathAndAllocator()
    {
        var rented = 0;
        var returned = 0;
        MemoryAllocator<char> charAllocator = length => new(len =>
        {
            rented++;
            return new TrackingCharOwner(len, () => returned++);
        }, length);

        // Fast path with LengthFormat.Compressed -> 0 char allocations, 1 WriteAsync
        await using var ms1 = new WriteCountingStream();
        Equal(3L, await ms1.FormatAsync(42, Encoding.UTF8, LengthFormat.Compressed, new byte[64], provider: System.Globalization.CultureInfo.InvariantCulture, allocator: charAllocator, token: TestToken));
        Equal(0, rented);
        Equal(1, ms1.WriteCount);
        Equal([2, (byte)'4', (byte)'2'], ms1.ToArray());

        // Fast path with lengthFormat: null -> 0 char allocations, 1 WriteAsync, no length prefix
        await using var msNull = new WriteCountingStream();
        Equal(2L, await msNull.FormatAsync(99, Encoding.UTF8, lengthFormat: null, new byte[64], provider: System.Globalization.CultureInfo.InvariantCulture, allocator: charAllocator, token: TestToken));
        Equal(0, rented);
        Equal(1, msNull.WriteCount);
        Equal([(byte)'9', (byte)'9'], msNull.ToArray());

        // Fits in stackalloc, exceeds 6-byte output buffer -> rents char buffer once and disposes it
        await using var ms2 = new WriteCountingStream();
        Equal(9L, await ms2.FormatAsync(12345678, Encoding.UTF8, LengthFormat.Compressed, new byte[6], provider: System.Globalization.CultureInfo.InvariantCulture, allocator: charAllocator, token: TestToken));
        Equal(1, rented);
        Equal(1, returned);
        ms2.Position = 0L;
        Equal(12345678, await ms2.ParseAsync<int>(LengthFormat.Compressed, new byte[16], System.Globalization.CultureInfo.InvariantCulture, TestToken));

        // Exceeds stackalloc threshold (256 chars) -> FormatSlowAsync path with allocator
        rented = returned = 0;
        await using var ms3 = new WriteCountingStream();
        Equal(402L, await ms3.FormatAsync(new LargeSpanFormattable('z', 400), Encoding.UTF8, LengthFormat.Compressed, new byte[64], allocator: charAllocator, token: TestToken));
        True(rented > 0);
        Equal(rented, returned);
        ms3.Position = 0L;
        using var decoded = await ms3.DecodeAsync(Encoding.UTF8, LengthFormat.Compressed, new byte[16], token: TestToken);
        Equal(new string('z', 400), decoded.Span.ToString());

        await ThrowsAsync<ArgumentException>(() => ms3.FormatAsync(42, Encoding.UTF8, LengthFormat.Compressed, Memory<byte>.Empty, token: TestToken).AsTask());
    }

    private sealed class TrackingCharOwner(int length, Action onDispose) : IMemoryOwner<char>
    {
        public Memory<char> Memory { get; } = new char[length];

        public void Dispose() => onDispose();
    }

    private sealed class LargeSpanFormattable(char ch, int count) : ISpanFormattable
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

    private sealed class WriteCountingStream : MemoryStream
    {
        internal int WriteCount;

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WriteCount++;
            return base.WriteAsync(buffer, cancellationToken);
        }
    }

    private sealed class RepeatedCharUtf8Formattable(char ch, int count) : IUtf8SpanFormattable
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

    private sealed class StatefulMarkerEncoding : Encoding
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
                else
                {
                    if (flush && trailerPending && bytes.Length > 0 && toCopy == 0)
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
    }

    private sealed class TrackingStream : Stream
    {
        public bool Readable { get; init; } = true;
        public long CustomLength { get; init; }
        public bool ThrowOnDispose { get; set; }
        public int DisposeCount { get; private set; }
        public int DisposeAsyncCount { get; private set; }

        public override bool CanRead => Readable;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => CustomLength;
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => 0;

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisposeCount++;
                if (ThrowOnDispose)
                    throw new InvalidOperationException("Sync dispose failed");
            }

            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            DisposeAsyncCount++;
            GC.SuppressFinalize(this);
            return ThrowOnDispose
                ? ValueTask.FromException(new InvalidOperationException("Async dispose failed"))
                : ValueTask.CompletedTask;
        }
    }
}