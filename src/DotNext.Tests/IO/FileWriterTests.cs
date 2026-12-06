using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DotNext.IO;

using Buffers;
using Buffers.Binary;

public sealed class FileWriterTests : Test
{
    [Fact]
    public static async Task WriteWithoutOverflowAsync()
    {
        var path = GetTempPath();
        using var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        using var writer = new FileWriter(handle) { MaxBufferSize = 64 };
        False(writer.HasBufferedData);
        Equal(0L, writer.FilePosition);
        Equal(0L, writer.WritePosition);

        var expected = RandomBytes(32);
        await writer.WriteAsync(expected, TestToken);
        True(writer.HasBufferedData);
        Equal(0L, writer.FilePosition);
        Equal(expected.Length, writer.WritePosition);

        await writer.As<IFlushable>().FlushAsync(TestToken);
        Equal(expected.Length, writer.FilePosition);

        var actual = new byte[expected.Length];
        await RandomAccess.ReadAsync(handle, actual, 0L, TestToken);

        Equal(expected, actual);
    }

    [Fact]
    public static async Task WriteWithOverflowAsync()
    {
        var path = GetTempPath();
        using var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        using var writer = new FileWriter(handle) { MaxBufferSize = 64 };

        var expected = RandomBytes(writer.Buffer.Length + 10);
        await writer.WriteAsync(expected, TestToken);
        False(writer.HasBufferedData);
        Equal(expected.Length, writer.FilePosition);

        var actual = new byte[expected.Length];
        await RandomAccess.ReadAsync(handle, actual, 0L, TestToken);

        Equal(expected, actual);
    }

    [Fact]
    public static async Task WritDirectAsync()
    {
        var path = GetTempPath();
        using var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        using var writer = new FileWriter(handle) { MaxBufferSize = 64 };

        var expected = RandomBytes(writer.Buffer.Length << 2);
        await writer.WriteAsync(expected.AsMemory(0, 63), TestToken);
        await writer.WriteAsync(expected.AsMemory(63), TestToken);
        False(writer.HasBufferedData);
        Equal(expected.Length, writer.FilePosition);

        var actual = new byte[expected.Length];
        await RandomAccess.ReadAsync(handle, actual, 0L, TestToken);

        Equal(expected, actual);
    }

    [Fact]
    public static void WriteWithoutOverflow()
    {
        var path = GetTempPath();
        using var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, FileOptions.DeleteOnClose);
        using var writer = new FileWriter(handle) { MaxBufferSize = 64 };
        False(writer.HasBufferedData);
        Equal(0L, writer.FilePosition);

        var expected = RandomBytes(32);
        writer.Write(expected);
        True(writer.HasBufferedData);
        Equal(0L, writer.FilePosition);

        writer.As<IFlushable>().Flush();
        Equal(expected.Length, writer.FilePosition);

        var actual = new byte[expected.Length];
        RandomAccess.Read(handle, actual, 0L);

        Equal(expected, actual);
    }

    [Fact]
    public static void WriteWithOverflow()
    {
        var path = GetTempPath();
        using var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, FileOptions.DeleteOnClose);
        using var writer = new FileWriter(handle) { MaxBufferSize = 64 };

        var expected = RandomBytes(writer.Buffer.Length + 10);
        writer.Write(expected);
        False(writer.HasBufferedData);
        Equal(expected.Length, writer.FilePosition);

        var actual = new byte[expected.Length];
        RandomAccess.Read(handle, actual, 0L);

        Equal(expected, actual);
    }

    [Fact]
    public static async Task FlushWithOffsetAsync()
    {
        var path = GetTempPath();
        using var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        using var writer = new FileWriter(handle) { FilePosition = 100L, MaxBufferSize = 64 };
        writer.Buffer.Span[0] = 1;
        writer.Buffer.Span[1] = 2;
        writer.Produce(2);
        await writer.WriteAsync(TestToken);

        var actual = new byte[102];
        await RandomAccess.ReadAsync(handle, actual, 0L, TestToken);
        Equal(2, actual[101]);
        Equal(1, actual[100]);
    }

    [Fact]
    public static async Task WriteDirect()
    {
        var path = GetTempPath();
        using var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        using var writer = new FileWriter(handle) { MaxBufferSize = 64 };
        await writer.WriteAsync(new Blittable<Buffer512> { Value = default }, TestToken);
        False(writer.HasBufferedData);
        Equal(writer.FilePosition, Unsafe.SizeOf<Buffer512>());
    }

    [Fact]
    public static async Task BufferOverflow()
    {
        var path = GetTempPath();
        using var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        using var writer = new FileWriter(handle) { MaxBufferSize = 64 };
        await writer.WriteAsync(new byte[2], TestToken);
        await writer.WriteAsync(new Blittable<Buffer512> { Value = default }, TestToken);
        False(writer.HasBufferedData);
        Equal(writer.FilePosition, Unsafe.SizeOf<Buffer512>() + 2);
    }

    [Fact]
    public static void TryWrite()
    {
        var path = GetTempPath();
        using var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, FileOptions.DeleteOnClose);
        using var writer = new FileWriter(handle) { MaxBufferSize = 64 };

        True(writer.TryWrite(new byte[2]));
        True(writer.HasBufferedData);
        Equal("\0\0"u8, writer.WrittenBuffer.Span);
    }

    private static FileWriter CreateWriter(out SafeFileHandle handle, MemoryAllocator<byte> allocator = null)
    {
        handle = File.OpenHandle(GetTempPath(), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        return new(handle) { MaxBufferSize = 16, Allocator = allocator };
    }

    private static byte[] ReadAll(SafeFileHandle handle)
    {
        var result = new byte[RandomAccess.GetLength(handle)];
        RandomAccess.ReadExactly(handle, result, 0L);
        return result;
    }

    [Fact]
    public static async Task FormatUtf8WhenBufferIsAlmostFull()
    {
        using var writer = CreateWriter(out var handle);
        using (handle)
        {
            writer.Write(new byte[14]);
            Equal(6, await writer.FormatAsync(42, LengthFormat.LittleEndian, token: TestToken));
            await writer.WriteAsync(TestToken);

            Equal([.. new byte[14], 2, 0, 0, 0, (byte)'4', (byte)'2'], ReadAll(handle));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(LengthFormat.LittleEndian)]
    [InlineData(LengthFormat.Compressed)]
    public static async Task FormatUtf8LargerThanBuffer(LengthFormat? lengthFormat)
    {
        var maxAllocation = 0;
        MemoryAllocator<byte> allocator = length =>
        {
            maxAllocation = int.Max(maxAllocation, length);
            return new(new byte[length]);
        };

        var value = Guid.NewGuid();
        using var writer = CreateWriter(out var handle, allocator);
        using (handle)
        {
            var bytesWritten = await writer.FormatAsync(value, lengthFormat, "N", token: TestToken);
            await writer.WriteAsync(TestToken);

            var actual = ReadAll(handle);
            Equal(actual.Length, bytesWritten);
            Equal(Encoding.UTF8.GetBytes(value.ToString("N")), actual.AsSpan(actual.Length - 32).ToArray());
            InRange(maxAllocation, 0, 1024);
        }
    }

    [Fact]
    public static async Task EncodeCharLargerThanBuffer()
    {
        const string value = "ab\uD800cd";
        var encoding = Encoding.GetEncoding("utf-8", new EncoderReplacementFallback("???"), DecoderFallback.ReplacementFallback);
        True(encoding.GetMaxByteCount(1) > 16);

        using var writer = CreateWriter(out var handle);
        using (handle)
        {
            var bytesWritten = await writer.EncodeAsync(value.AsMemory(), new(encoding, reuseEncoder: true), LengthFormat.Compressed, TestToken)
                .AsTask()
                .WaitAsync(DefaultTimeout, TestToken);
            await writer.WriteAsync(TestToken);

            var expected = encoding.GetBytes(value);
            Equal([(byte)expected.Length, .. expected], ReadAll(handle));
            Equal(expected.Length + 1L, bytesWritten);
        }
    }

    [Fact]
    public static async Task FormatUtf8UsingInterface()
    {
        using var writer = CreateWriter(out var handle);
        using (handle)
        {
            IAsyncBinaryWriter binaryWriter = writer;
            Equal(6, await binaryWriter.FormatAsync(12345, LengthFormat.Compressed, token: TestToken));
            Equal([5, .. "12345"u8], writer.WrittenBuffer.ToArray());
        }
    }

    [Fact]
    public static async Task AdvanceWritesFullBufferOnly()
    {
        using var writer = CreateWriter(out var handle);
        using (handle)
        {
            IAsyncBinaryWriter binaryWriter = writer;
            binaryWriter.Buffer.Span[0] = 1;
            await binaryWriter.AdvanceAsync(1, TestToken);
            True(writer.HasBufferedData);
            Equal(0L, RandomAccess.GetLength(handle));

            await binaryWriter.AdvanceAsync(binaryWriter.Buffer.Length, TestToken);
            False(writer.HasBufferedData);
            Equal(16L, RandomAccess.GetLength(handle));
            Equal(16L, writer.FilePosition);
        }
    }

    [Fact]
    public static async Task WriteAndFormatCompressedWithoutUnnecessaryFlush()
    {
        using var writer = CreateWriter(out var handle);
        using (handle)
        {
            // Fill 15 of 16 bytes -> FreeCapacity == 1 (< MaxByteCount 5, == GetLengthSize(0) 1)
            writer.Write(new byte[15]);
            await writer.WriteAsync(new byte[] { 1, 2 }, LengthFormat.Compressed, TestToken);
            // Length byte fit before flush; payload overflowed and flushed+copied [2, 1, 2] -> total 18 bytes
            Equal(18L, writer.WritePosition);

            await writer.WriteAsync(TestToken);
            Equal([.. new byte[15], 2, 1, 2], ReadAll(handle));
        }

        using var writer2 = CreateWriter(out var handle2);
        using (handle2)
        {
            // Fill 13 of 16 bytes -> FreeCapacity == 3; Compressed "42" takes 1 + 2 = 3 bytes, fits without flushing
            writer2.Write(new byte[13]);
            Equal(3, await writer2.FormatAsync(42, LengthFormat.Compressed, provider: System.Globalization.CultureInfo.InvariantCulture, token: TestToken));
            Equal(0L, writer2.FilePosition);
            Equal(16L, writer2.WritePosition);

            await writer2.WriteAsync(TestToken);
            Equal([.. new byte[13], 2, (byte)'4', (byte)'2'], ReadAll(handle2));
        }
    }

    [Fact]
    public static async Task FormatUtf8CompressedRightShiftAndEncodeStateful()
    {
        using var handle = File.OpenHandle(GetTempPath(), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        using var writer = new FileWriter(handle) { MaxBufferSize = 256 };

        var written = await writer.FormatAsync(new RepeatedUtf8Formattable('k', 130), LengthFormat.Compressed, token: TestToken);
        Equal(132, written);
        Equal(0L, writer.FilePosition);
        await writer.WriteAsync(TestToken);

        var bytes = ReadAll(handle);
        Equal(132, bytes.Length);
        var reader = new SequenceReader(bytes);
        using var decoded = reader.Decode(Encoding.UTF8, LengthFormat.Compressed);
        Equal(new string('k', 130), decoded.Span.ToString());
    }

    [Fact]
    public static async Task EncodeMultiChunkAndExtraBufferDoNotFlushMidString()
    {
        // Stateful encoding where GetMaxByteCount(1) <= MaxBufferSize (chunked BufferSpan path)
        using var handle1 = File.OpenHandle(GetTempPath(), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        using (var writer1 = new FileWriter(handle1) { MaxBufferSize = 16 })
        {
            var encoding = new StatefulEncoding(maxPerChar: 2);
            var written = await writer1.EncodeAsync(new string('a', 30).AsMemory(), encoding, lengthFormat: null, TestToken);
            Equal(31L, written);
            await writer1.WriteAsync(TestToken);
            Equal(new string('a', 30) + "!", Encoding.ASCII.GetString(ReadAll(handle1)));
        }

        // Stateful encoding where GetMaxByteCount(1) > MaxBufferSize (extraBuffer path)
        using var handle2 = File.OpenHandle(GetTempPath(), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        using (var writer2 = new FileWriter(handle2) { MaxBufferSize = 16 })
        {
            var encoding = new StatefulEncoding(maxPerChar: 20);
            var written = await writer2.EncodeAsync("abcdef".AsMemory(), encoding, LengthFormat.Compressed, TestToken);
            Equal(8L, written);
            await writer2.WriteAsync(TestToken);
            Equal([(byte)7, .. "abcdef!"u8], ReadAll(handle2));
        }
    }

    [Fact]
    public static async Task FormatISpanFormattableUsesStackallocFastPathAndAllocator()
    {
        var charAllocations = 0;
        var returned = 0;
        MemoryAllocator<char> charAllocator = length => new(len =>
        {
            charAllocations++;
            return new TrackingCharOwner(len, () => returned++);
        }, length);

        using var writer = CreateWriter(out var handle);
        using (handle)
        {
            // Small value fits in stackalloc + BufferSpan -> 0 char allocations
            Equal(3L, await writer.FormatAsync(42, Encoding.UTF8, LengthFormat.Compressed, provider: System.Globalization.CultureInfo.InvariantCulture, allocator: charAllocator, token: TestToken));
            Equal(0, charAllocations);

            // Small value with lengthFormat: null fits in stackalloc + BufferSpan -> 0 char allocations
            Equal(2L, await writer.FormatAsync(99, Encoding.UTF8, lengthFormat: null, provider: System.Globalization.CultureInfo.InvariantCulture, allocator: charAllocator, token: TestToken));
            Equal(0, charAllocations);

            // Large value > 256 chars -> uses custom allocator and disposes owner
            var written = await writer.FormatAsync(new LargeSpanFormattable('q', 300), Encoding.UTF8, LengthFormat.Compressed, allocator: charAllocator, token: TestToken);
            Equal(302L, written);
            True(charAllocations > 0);
            Equal(charAllocations, returned);
            await writer.WriteAsync(TestToken);

            var data = ReadAll(handle);
            var reader = new SequenceReader(data);
            Equal("42", reader.Decode(Encoding.UTF8, LengthFormat.Compressed).Span.ToString());
            Equal("99", Encoding.UTF8.GetString(reader.Read(2).FirstSpan));
            Equal(new string('q', 300), reader.Decode(Encoding.UTF8, LengthFormat.Compressed).Span.ToString());
        }
    }

    [Fact]
    public static async Task DisposedFileWriterDoesNotAllocateBuffer()
    {
        var allocations = 0;
        var writer = CreateWriter(out var handle, length =>
        {
            allocations++;
            return new(new byte[length]);
        });

        using (handle)
        {
            writer.Dispose();
            await ThrowsAsync<ObjectDisposedException>(() => writer.WriteAsync(new byte[] { 1, 2 }, LengthFormat.Compressed, TestToken).AsTask());
            await ThrowsAsync<ObjectDisposedException>(() => writer.EncodeAsync("ab".AsMemory(), Encoding.UTF8, LengthFormat.Compressed, TestToken).AsTask());
            await ThrowsAsync<ObjectDisposedException>(() => writer.FormatAsync(42, Encoding.UTF8, LengthFormat.Compressed, token: TestToken).AsTask());
            await ThrowsAsync<ObjectDisposedException>(() => writer.FormatAsync(42, LengthFormat.Compressed, token: TestToken).AsTask());
            Equal(0, allocations);
        }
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

    private sealed class RepeatedUtf8Formattable(char ch, int count) : IUtf8SpanFormattable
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

    private sealed class StatefulEncoding(int maxPerChar) : Encoding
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

        public override int GetMaxByteCount(int charCount) => checked(charCount * maxPerChar + 1);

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

    [InlineArray(512)]
    private struct Buffer512
    {
        private byte element0;
    }
}