using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotNext.IO;

using Buffers;
using Runtime.ExceptionServices;

/// <summary>
/// Represents multiple streams as a single stream.
/// </summary>
/// <remarks>
/// The stream is available for read-only operations.
/// </remarks>
internal abstract class SparseStream(bool leaveOpen) : ModernStream
{
    private int runningIndex;
    private bool disposed;

    protected abstract ReadOnlySpan<Stream> Streams { get; }

    private Stream? Current
    {
        get
        {
            var streams = Streams;

            return (uint)runningIndex < (uint)streams.Length ? streams[runningIndex] : null;
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);

    /// <inheritdoc />
    public sealed override int Read(Span<byte> buffer)
    {
        ThrowIfDisposed();

        if (buffer.IsEmpty)
            return Current?.Read(buffer) ?? 0;

        int count;
        for (count = 0; Current is { } current; runningIndex++)
        {
            count = current.Read(buffer);

            if (count > 0)
                break;
        }

        return count;
    }

    /// <inheritdoc />
    public sealed override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        if (disposed)
            return ValueTask.FromException<int>(new ObjectDisposedException(GetType().Name));

        if (token.IsCancellationRequested)
            return ValueTask.FromCanceled<int>(token);

        return ReadCoreAsync(buffer, token);
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> ReadCoreAsync(Memory<byte> buffer, CancellationToken token)
    {
        if (buffer.IsEmpty)
            return Current is { } current ? await current.ReadAsync(buffer, token).ConfigureAwait(false) : 0;

        int count;
        for (count = 0; Current is { } current; runningIndex++)
        {
            count = await current.ReadAsync(buffer, token).ConfigureAwait(false);

            if (count > 0)
                break;
        }

        return count;
    }

    /// <inheritdoc />
    public sealed override void CopyTo(Stream destination, int bufferSize)
    {
        ValidateCopyToArguments(destination, bufferSize);
        ThrowIfDisposed();

        for (; Current is { } current; runningIndex++)
            current.CopyTo(destination, bufferSize);
    }

    /// <inheritdoc />
    public sealed override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken token)
    {
        ValidateCopyToArguments(destination, bufferSize);
        ThrowIfDisposed();
        token.ThrowIfCancellationRequested();

        for (; Current is { } current; runningIndex++)
            await current.CopyToAsync(destination, bufferSize, token).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public sealed override bool CanRead => !disposed;

    /// <inheritdoc />
    public sealed override bool CanWrite => false;

    /// <inheritdoc />
    public sealed override bool CanSeek => false;

    /// <inheritdoc />
    public sealed override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <inheritdoc cref="Stream.Flush"/>
    public sealed override void Flush() => ThrowIfDisposed();

    /// <inheritdoc cref="Stream.FlushAsync(CancellationToken)"/>
    public sealed override Task FlushAsync(CancellationToken token)
    {
        if (disposed)
            return Task.FromException(new ObjectDisposedException(GetType().Name));

        return token.IsCancellationRequested ? Task.FromCanceled(token) : Task.CompletedTask;
    }

    /// <inheritdoc />
    public sealed override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public sealed override long Length
    {
        get
        {
            ThrowIfDisposed();

            var length = 0L;

            foreach (var stream in Streams)
            {
                checked
                {
                    length += stream.Length;
                }
            }

            return length;
        }
    }

    /// <inheritdoc />
    public sealed override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc/>
    public sealed override void Write(ReadOnlySpan<byte> buffer) => throw new NotSupportedException();

    /// <inheritdoc/>
    public sealed override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        => cancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled(cancellationToken)
            : ValueTask.FromException(new NotSupportedException());

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;

            if (!leaveOpen)
            {
                var aggregator = new ExceptionAggregator();

                foreach (var stream in Streams)
                {
                    try
                    {
                        stream.Dispose();
                    }
                    catch (Exception e)
                    {
                        aggregator += e;
                    }
                }

                aggregator.ThrowIfNeeded();
            }
        }

        base.Dispose(disposing);
    }

    public override ValueTask DisposeAsync()
    {
        ValueTask result;
        if (disposed)
        {
            result = ValueTask.CompletedTask;
        }
        else
        {
            disposed = true;
            result = leaveOpen ? ValueTask.CompletedTask : DisposeStreamsAsync();
        }

        GC.SuppressFinalize(this);
        return result;
    }

    private async ValueTask DisposeStreamsAsync()
    {
        var aggregator = new ExceptionAggregator();

        for (var i = 0; i < Streams.Length; i++)
        {
            try
            {
                await Streams[i].DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                aggregator += e;
            }
        }

        aggregator.ThrowIfNeeded();
    }

    public static SparseStream Create<T>(T streams, bool leaveOpen)
        where T : struct, ITuple
        => new SparseStream<T>(streams, leaveOpen);

    public static SparseStream Create(ReadOnlySpan<Stream> streams, bool leaveOpen)
        => new UnboundedSparseStream(streams, leaveOpen);
}

file sealed class SparseStream<T>(T streams, bool leaveOpen) : SparseStream(leaveOpen)
    where T : struct, ITuple
{
    protected override ReadOnlySpan<Stream> Streams
        => MemoryMarshal.CreateReadOnlySpan(in Unsafe.As<T, Stream>(ref Unsafe.AsRef(in streams)), streams.Length);
}

file sealed class UnboundedSparseStream : SparseStream
{
    private MemoryOwner<Stream> streams;

    internal UnboundedSparseStream(ReadOnlySpan<Stream> streams, bool leaveOpen)
        : base(leaveOpen)
        => this.streams = streams.Copy();

    protected override ReadOnlySpan<Stream> Streams => streams.Span;

    protected override void Dispose(bool disposing)
    {
        try
        {
            base.Dispose(disposing);
        }
        finally
        {
            if (disposing)
                streams.Dispose();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        try
        {
            await base.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            streams.Dispose();
        }
    }
}