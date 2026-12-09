using System.Buffers;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Unsafe = System.Runtime.CompilerServices.Unsafe;

namespace DotNext.IO.MemoryMappedFiles;

using IReadOnlySequenceSource = Buffers.IReadOnlySequenceSource<byte>;

/// <summary>
/// Represents factory of <see cref="ReadOnlySequence{T}"/> objects
/// representing memory-mapped file content.
/// </summary>
/// <remarks>
/// A sequence returned by <see cref="Sequence"/> property should not be
/// accessed concurrently. For concurrent access, you need to obtain a new instance of
/// <see cref="ReadOnlySequenceAccessor"/> class.
/// The class uses lazy initialization of memory-mapped file segment
/// every time when <see cref="ReadOnlySequence{T}"/> switching between segments.
/// </remarks>
public sealed class ReadOnlySequenceAccessor : Disposable, IReadOnlySequenceSource
{
    private sealed class MemoryManager(ReadOnlySequenceAccessor cursor, in Segment segment) : MemoryManager<byte>
    {
        private readonly Segment segment = segment;

        public override Span<byte> GetSpan()
            => cursor.GetSpan(in segment);

        public override Memory<byte> Memory => CreateMemory(segment.Length);

        public override MemoryHandle Pin(int elementIndex = 0)
            => cursor.Pin(in segment, elementIndex, this);

        public override void Unpin()
            => cursor.Unpin(in segment);

        protected override void Dispose(bool disposing)
        {
            // nothing to do here
        }
    }

    private sealed class MappedSegment : ReadOnlySequenceSegment<byte>
    {
        internal MappedSegment(ReadOnlySequenceAccessor cursor, in Segment segment, long runningIndex)
        {
            Memory = new MemoryManager(cursor, in segment).Memory;
            RunningIndex = runningIndex;
        }

        internal MappedSegment Append(MappedSegment next)
        {
            Next = next;
            return next;
        }
    }

    private sealed unsafe class PinnedSegment(MemoryMappedViewAccessor accessor, byte* ptr, int pinCount)
    {
        internal MemoryMappedViewAccessor Accessor => accessor;
        internal byte* Pointer => ptr;
        internal int PinCount = pinCount;
    }

    private readonly int segmentLength;
    private readonly long totalLength;
    private readonly MemoryMappedFile mappedFile;
    private readonly bool ownsFile;
    private ReadOnlySequence<byte> sequence;
    private Segment current;
    private MemoryMappedViewAccessor? segment;
    private unsafe byte* ptr;
    private int pinCount;
    private Dictionary<long, PinnedSegment>? pinnedSegments;

    private ReadOnlySequenceAccessor(MemoryMappedFile file, int segmentSize, long size, bool leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(segmentSize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(segmentSize, size);

        mappedFile = file;
        segmentLength = segmentSize;
        totalLength = size;
        ownsFile = !leaveOpen;
    }

    /// <summary>
    /// Initializes a new accessor over memory-mapped file segments represented
    /// as <see cref="System.Buffers.ReadOnlySequence{T}"/>.
    /// </summary>
    /// <param name="file">The memory-mapped file.</param>
    /// <param name="segmentSize">
    /// The size of single segment, in bytes, that can be returned by <see cref="System.Buffers.ReadOnlySequence{T}"/>
    /// as contiguous block of memory. So this parameter defines actual amount of occupied virtual memory.
    /// </param>
    /// <param name="size">The observable length, in bytes, of memory-mapped file.</param>
    /// <exception cref="ArgumentNullException"><paramref name="file"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="segmentSize"/> is less than or equal to zero;
    /// or <paramref name="size"/> is less than or equal to zero;
    /// or <paramref name="segmentSize"/> is greater than <paramref name="size"/>.
    /// </exception>
    public ReadOnlySequenceAccessor(MemoryMappedFile file, int segmentSize, long size)
        : this(file, segmentSize, size, true)
    {
    }

    /// <summary>
    /// Initializes a new accessor over memory-mapped file segments represented
    /// as <see cref="System.Buffers.ReadOnlySequence{T}"/>.
    /// </summary>
    /// <param name="file">The file stream.</param>
    /// <param name="segmentSize">
    /// The size of single segment, in bytes, that can be returned by <see cref="System.Buffers.ReadOnlySequence{T}"/>
    /// as contiguous block of memory. So this parameter defines actual amount of occupied virtual memory.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="file"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="segmentSize"/> is less than or equal to zero; or it's greater than file size.</exception>
    public ReadOnlySequenceAccessor(FileStream file, int segmentSize)
        : this(CreateMemoryMappedFile(file, segmentSize, out var length), segmentSize, length, false)
    {
    }

    private static MemoryMappedFile CreateMemoryMappedFile(FileStream file, int segmentSize, out long length)
    {
        ArgumentNullException.ThrowIfNull(file);
        length = file.Length;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(segmentSize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(segmentSize, length);

        return MemoryMappedFile.CreateFromFile(file, mapName: null, length, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
    }

    private (ReadOnlySequenceSegment<byte> Head, ReadOnlySequenceSegment<byte> Tail) BuildSegments()
    {
        MappedSegment? first = null, last = null;
        var segment = default(Segment);
        for (long remainingLength = totalLength, runningIndex = 0L; remainingLength > 0;)
        {
            var length = int.CreateTruncating(long.Min(segmentLength, remainingLength));
            segment >>= length;
            var node = new MappedSegment(this, in segment, runningIndex);
            last = first is null ? (first = node) : last!.Append(node);
            runningIndex += length;
            remainingLength -= length;
        }

        Debug.Assert(first is not null);
        Debug.Assert(last is not null);
        return (first, last);
    }

    /// <summary>
    /// Gets the sequence of memory-mapped file fragments.
    /// </summary>
    /// <remarks>
    /// The sequence produced by this instance should not be accessed
    /// concurrently.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    public ReadOnlySequence<byte> Sequence
    {
        get
        {
            ObjectDisposedException.ThrowIf(IsDisposingOrDisposed, this);

            if (sequence.IsEmpty)
            {
                var (head, tail) = BuildSegments();
                sequence = new ReadOnlySequence<byte>(head, 0, tail, tail.Memory.Length);
            }

            return sequence;
        }
    }

    private unsafe Span<byte> GetSpan(in Segment window)
    {
        ObjectDisposedException.ThrowIf(IsDisposingOrDisposed, this);

        if (segment is not null && current == window)
            return new(ptr + segment.PointerOffset, window.Length);

        if (pinnedSegments is not null && pinnedSegments.TryGetValue(window.Offset, out var pinned))
            return new(pinned.Pointer + pinned.Accessor.PointerOffset, window.Length);

        var oldSegment = segment;
        var oldPtr = ptr;
        var oldOffset = current.Offset;
        var oldPinCount = pinCount;

        segment = null;
        ptr = null;
        current = default;
        pinCount = 0;

        if (oldSegment is not null)
        {
            if (oldPinCount > 0)
                (pinnedSegments ??= new()).Add(oldOffset, new(oldSegment, oldPtr, oldPinCount));
            else
                oldSegment.ReleasePointerAndDispose();
        }

        var newSegment = mappedFile.CreateViewAccessor(window.Offset, window.Length, MemoryMappedFileAccess.Read);
        byte* newPtr = null;
        try
        {
            newSegment.SafeMemoryMappedViewHandle.AcquirePointer(ref newPtr);
        }
        catch
        {
            newSegment.Dispose();
            throw;
        }

        segment = newSegment;
        ptr = newPtr;
        current = window;
        return new(newPtr + newSegment.PointerOffset, window.Length);
    }

    private unsafe MemoryHandle Pin(in Segment window, int elementIndex, IPinnable pinnable)
    {
        ObjectDisposedException.ThrowIf(IsDisposingOrDisposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(elementIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(elementIndex, window.Length);

        var span = GetSpan(in window);
        if (current == window)
        {
            checked { pinCount++; }
        }
        else
        {
            Debug.Assert(pinnedSegments is not null);
            var pinned = pinnedSegments[window.Offset];
            checked { pinned.PinCount++; }
        }

        return new(Unsafe.Add<byte>(Unsafe.AsPointer(ref MemoryMarshal.GetReference(span)), elementIndex), pinnable: pinnable);
    }

    private void Unpin(in Segment window)
    {
        if (IsDisposingOrDisposed)
            return;

        if (segment is not null && current == window)
        {
            if (pinCount > 0)
                pinCount--;
        }
        else if (pinnedSegments is not null && pinnedSegments.TryGetValue(window.Offset, out var pinned) && --pinned.PinCount <= 0)
        {
            pinnedSegments.Remove(window.Offset);
            pinned.Accessor.ReleasePointerAndDispose();
        }
    }

    /// <inheritdoc/>
    protected override unsafe void Dispose(bool disposing)
    {
        if (disposing)
        {
            var activeSegment = segment;
            segment = null;
            activeSegment?.ReleasePointerAndDispose();

            if (pinnedSegments is { } pinnedMap)
            {
                pinnedSegments = null;
                foreach (var pinned in pinnedMap.Values)
                    pinned.Accessor.ReleasePointerAndDispose();

                pinnedMap.Clear();
            }

            if (ownsFile)
                mappedFile.Dispose();

            sequence = default;
            current = default;
            pinCount = 0;
        }
        else
        {
            if (ptr is not null)
                segment?.SafeMemoryMappedViewHandle.ReleasePointer();

            if (pinnedSegments is not null)
            {
                foreach (var pinned in pinnedSegments.Values)
                {
                    if (pinned.Pointer is not null)
                        pinned.Accessor.SafeMemoryMappedViewHandle.ReleasePointer();
                }
            }
        }

        ptr = null;
        base.Dispose(disposing);
    }

    /// <summary>
    /// Releases acquired unmanaged memory-mapped view pointers.
    /// </summary>
    ~ReadOnlySequenceAccessor() => Dispose(false);
}

file static class MemoryMappedViewAccessorExtensions
{
    internal static void ReleasePointerAndDispose(this MemoryMappedViewAccessor accessor)
    {
        try
        {
            accessor.SafeMemoryMappedViewHandle.ReleasePointer();
        }
        finally
        {
            accessor.Dispose();
        }
    }
}