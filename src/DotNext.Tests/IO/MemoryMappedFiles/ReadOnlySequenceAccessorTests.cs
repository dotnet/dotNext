using System.Buffers;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using DotNext.Buffers;

namespace DotNext.IO.MemoryMappedFiles;

public sealed class ReadOnlySequenceAccessorTests : Test
{
    [Fact]
    public static void IteratingOverSegments()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            var content = RandomBytes(1024);
            using (var fs = new FileStream(tempFile, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                fs.Write(content);
                fs.Flush();
            }

            using var mappedFile = MemoryMappedFile.CreateFromFile(tempFile, FileMode.Open, null, content.Length, MemoryMappedFileAccess.Read);
            using var accessor = new ReadOnlySequenceAccessor(mappedFile, 129, content.Length);
            var sequence = accessor.Sequence;
            Equal(content.Length, sequence.Length);
            False(sequence.IsSingleSegment);

            var offset = 0;
            for (var position = sequence.Start; sequence.TryGet(ref position, out var block) && !block.IsEmpty; offset += block.Length)
            {
                True(block.Length <= 129);
                True(new ReadOnlySpan<byte>(content, offset, block.Length).SequenceEqual(block.Span));
            }
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public static void ContentEquality()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            var content = RandomBytes(1024);
            using (var fs = new FileStream(tempFile, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                fs.Write(content);
                fs.Flush();
            }

            using var mappedFile = MemoryMappedFile.CreateFromFile(tempFile, FileMode.Open, null, content.Length, MemoryMappedFileAccess.Read);
            using var accessor = new ReadOnlySequenceAccessor(mappedFile, 129, content.Length);
            var sequence = accessor.Sequence;
            Equal(content.Length, sequence.Length);
            False(sequence.IsSingleSegment);
            True(sequence.SequenceEqual(content));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public static void FromFileStreamLeavesStreamOpen()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            var content = RandomBytes(512);
            using var fs = new FileStream(tempFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            fs.Write(content);
            fs.Flush();

            using (var accessor = new ReadOnlySequenceAccessor(fs, 128))
            {
                var sequence = accessor.Sequence;
                Equal(content.Length, sequence.Length);
                True(sequence.SequenceEqual(content));
            }

            True(fs.CanRead);
            fs.Position = 0;
            Equal(content[0], fs.ReadByte());
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public static void ArgumentValidation()
    {
        Throws<ArgumentNullException>(() => new ReadOnlySequenceAccessor((MemoryMappedFile)null!, 16, 64));
        Throws<ArgumentNullException>(() => new ReadOnlySequenceAccessor((FileStream)null!, 16));

        var tempFile = Path.GetTempFileName();
        try
        {
            using var emptyFs = new FileStream(tempFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Equal("segmentSize", Throws<ArgumentOutOfRangeException>(() => new ReadOnlySequenceAccessor(emptyFs, 16)).ParamName);

            emptyFs.Write(RandomBytes(64));
            emptyFs.Flush();

            Equal("segmentSize", Throws<ArgumentOutOfRangeException>(() => new ReadOnlySequenceAccessor(emptyFs, 0)).ParamName);
            Equal("segmentSize", Throws<ArgumentOutOfRangeException>(() => new ReadOnlySequenceAccessor(emptyFs, -1)).ParamName);
            Equal("segmentSize", Throws<ArgumentOutOfRangeException>(() => new ReadOnlySequenceAccessor(emptyFs, 128)).ParamName);

            using var mappedFile = MemoryMappedFile.CreateFromFile(emptyFs, null, emptyFs.Length, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
            Equal("size", Throws<ArgumentOutOfRangeException>(() => new ReadOnlySequenceAccessor(mappedFile, 16, 0)).ParamName);
            Equal("size", Throws<ArgumentOutOfRangeException>(() => new ReadOnlySequenceAccessor(mappedFile, 16, -1)).ParamName);
            Equal("segmentSize", Throws<ArgumentOutOfRangeException>(() => new ReadOnlySequenceAccessor(mappedFile, 0, 64)).ParamName);
            Equal("segmentSize", Throws<ArgumentOutOfRangeException>(() => new ReadOnlySequenceAccessor(mappedFile, 128, 64)).ParamName);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public static unsafe void PinAcrossMultipleSegments()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            var content = RandomBytes(512);
            File.WriteAllBytes(tempFile, content);

            using var fs = new FileStream(tempFile, FileMode.Open, FileAccess.Read, FileShare.None);
            using var accessor = new ReadOnlySequenceAccessor(fs, 128);
            var sequence = accessor.Sequence;

            var pos = sequence.Start;
            True(sequence.TryGet(ref pos, out var seg1));
            True(sequence.TryGet(ref pos, out var seg2));
            True(sequence.TryGet(ref pos, out var seg3));

            using (var handle1 = seg1.Pin())
            using (var handle1Duplicate = seg1.Slice(5).Pin())
            {
                // Switching to seg2 and seg3 must not invalidate pinned seg1
                True(seg2.Span.SequenceEqual(content.AsSpan(128, 128)));

                using (var handle2 = seg2.Pin())
                {
                    True(new ReadOnlySpan<byte>(handle1.Pointer, seg1.Length).SequenceEqual(content.AsSpan(0, 128)));
                    True(new ReadOnlySpan<byte>(handle1Duplicate.Pointer, seg1.Length - 5).SequenceEqual(content.AsSpan(5, 123)));
                    True(new ReadOnlySpan<byte>(handle2.Pointer, seg2.Length).SequenceEqual(content.AsSpan(128, 128)));
                    True(seg3.Span.SequenceEqual(content.AsSpan(256, 128)));

                    // Pinned seg1 pointer must still remain valid after reading seg3
                    True(new ReadOnlySpan<byte>(handle1.Pointer, seg1.Length).SequenceEqual(content.AsSpan(0, 128)));
                }

                // seg2 was unpinned; seg1 must still remain valid with one handle disposed and one active
                handle1.Dispose();
                True(new ReadOnlySpan<byte>(handle1Duplicate.Pointer, seg1.Length - 5).SequenceEqual(content.AsSpan(5, 123)));
                True(seg2.Span.SequenceEqual(content.AsSpan(128, 128)));
            }

            // All segments unpinned; normal iteration continues to work
            True(sequence.SequenceEqual(content));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public static void PinAtSegmentEndAndOutOfRange()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            var content = RandomBytes(256);
            File.WriteAllBytes(tempFile, content);

            using var fs = new FileStream(tempFile, FileMode.Open, FileAccess.Read, FileShare.None);
            using var accessor = new ReadOnlySequenceAccessor(fs, 128);
            var firstMemory = accessor.Sequence.First;

            // Pinning an empty slice at the end of the segment (elementIndex == Length) must succeed
            using (var endHandle = firstMemory.Slice(firstMemory.Length).Pin())
            {
                unsafe
                {
                    True(endHandle.Pointer is not null);
                }
            }

            True(MemoryMarshal.TryGetMemoryManager<byte, MemoryManager<byte>>(firstMemory, out var manager));
            Throws<ArgumentOutOfRangeException>(() => manager.Pin(-1));
            Throws<ArgumentOutOfRangeException>(() => manager.Pin(firstMemory.Length + 1));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public static void GetSpanExceptionLeavesAccessorConsistent()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            var content = RandomBytes(128);
            File.WriteAllBytes(tempFile, content);

            using var mappedFile = MemoryMappedFile.CreateFromFile(tempFile, FileMode.Open, null, content.Length, MemoryMappedFileAccess.Read);
            // Observable length intentionally exceeds mapped file capacity
            using var accessor = new ReadOnlySequenceAccessor(mappedFile, 128, 256);
            var sequence = accessor.Sequence;
            var pos = sequence.Start;
            True(sequence.TryGet(ref pos, out var first));
            True(sequence.TryGet(ref pos, out var second));

            True(first.Span.SequenceEqual(content));
            ThrowsAny<SystemException>(() => _ = second.Span);
            // Retry the failing segment and re-read the first segment: state must remain consistent
            ThrowsAny<SystemException>(() => _ = second.Span);
            True(first.Span.SequenceEqual(content));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public static void SequenceCachingAndDisposeBehavior()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            var content = RandomBytes(256);
            File.WriteAllBytes(tempFile, content);

            using var fs = new FileStream(tempFile, FileMode.Open, FileAccess.Read, FileShare.None);
            var accessor = new ReadOnlySequenceAccessor(fs, 128);

            var seq1 = accessor.Sequence;
            var seq2 = accessor.Sequence;
            Same(seq1.Start.GetObject(), seq2.Start.GetObject());

            var pinnedHandle = seq1.First.Pin();
            accessor.Dispose();

            // Unpinning after accessor disposal must be a safe no-op
            pinnedHandle.Dispose();

            Throws<ObjectDisposedException>(() => _ = accessor.Sequence);
            Throws<ObjectDisposedException>(() => _ = seq1.First.Span);
            Throws<ObjectDisposedException>(() => _ = seq1.First.Pin());
        }
        finally
        {
            File.Delete(tempFile);
        }
    }
}