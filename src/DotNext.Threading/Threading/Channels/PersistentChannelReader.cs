using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace DotNext.Threading.Channels;

using IO;

internal sealed class PersistentChannelReader<T> : ChannelReader<T>, IChannelInfo, IDisposable
    where T : notnull
{
    private const string StateFileName = "reader.state";

    private interface IReadBuffer
    {
        bool HasItem { get; }

        bool TryRead([MaybeNullWhen(false)] out T result);

        void Add(T item);

        void Clear();
    }

    private sealed class SingleReaderBuffer : IReadBuffer
    {
        [AllowNull]
        private T value;

        private volatile bool readyToRead;

        bool IReadBuffer.HasItem => readyToRead;

        void IReadBuffer.Add(T item)
        {
            value = item;
            readyToRead = true;
        }

        bool IReadBuffer.TryRead([MaybeNullWhen(false)] out T result)
        {
            if (readyToRead)
            {
                result = value;
                value = default;
                readyToRead = false;
                return true;
            }

            result = default;
            return false;
        }

        void IReadBuffer.Clear()
        {
            value = default;
            readyToRead = false;
        }
    }

    private sealed class MultipleReadersBuffer : ConcurrentQueue<T>, IReadBuffer
    {
        bool IReadBuffer.HasItem => !IsEmpty;

        void IReadBuffer.Add(T item) => Enqueue(item);

        bool IReadBuffer.TryRead([MaybeNullWhen(false)] out T result) => TryDequeue(out result);
    }

    private readonly IReadBuffer buffer;
    private readonly FileStreamFactory fileFactory;
    private readonly IChannelReader<T> reader;
    private readonly ChannelCursor cursor;
    private readonly bool reliableEnumeration;
    private AsyncLock readLock;
    private Partition? readTopic;

    internal PersistentChannelReader(IChannelReader<T> reader, bool singleReader, bool reliableEnumeration)
    {
        this.reader = reader;
        if (singleReader)
        {
            readLock = default;
            buffer = new SingleReaderBuffer();
        }
        else
        {
            readLock = AsyncLock.Exclusive();
            buffer = new MultipleReadersBuffer();
        }

        fileFactory = new()
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.ReadWrite,
            Optimization = FileOptions.Asynchronous | FileOptions.SequentialScan,
        };

        cursor = new(reader.Location, StateFileName);
        this.reliableEnumeration = reliableEnumeration;
    }

    public override Task Completion => reader.Completion;

    public long Position => cursor.Position;

    public override bool CanCount => true;

    public override int Count
    {
        get
        {
            var remaining = reader.WrittenCount - Position;
            return remaining switch
            {
                <= 0L => 0,
                >= int.MaxValue => int.MaxValue,
                _ => (int)remaining,
            };
        }
    }

    [MemberNotNull(nameof(readTopic))]
    private void GetOrCreatePartition() => reader.GetOrCreatePartition(cursor, ref readTopic, in fileFactory, true);

    public override bool TryRead([MaybeNullWhen(false)] out T item)
    {
        var result = buffer.TryRead(out item);
        if (result)
            IChannel.ReadRateMeter.Add(1, reader.MeasurementTags);

        return result;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public override async ValueTask<T> ReadAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();

        if (buffer.TryRead(out var result))
        {
            IChannel.ReadRateMeter.Add(1, reader.MeasurementTags);
            return result;
        }

        if (!await reader.WaitToReadAsync(token).ConfigureAwait(false))
            throw new ChannelClosedException();

        try
        {
            using (await readLock.AcquireAsync(token).ConfigureAwait(false))
            {
                GetOrCreatePartition();

                // reset file cache
                await readTopic.Stream.FlushAsync(token).ConfigureAwait(false);
                result = await reader.DeserializeAsync(readTopic, token).ConfigureAwait(false);
                await EndReadAsync(readTopic.Stream.Position, token).ConfigureAwait(false);
            }

            IChannel.ReadRateMeter.Add(1, reader.MeasurementTags);
            return result;
        }
        catch
        {
            RollbackRead();
            throw;
        }
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public override async ValueTask<bool> WaitToReadAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();

        if (buffer.HasItem)
            return true;

        if (!await reader.WaitToReadAsync(token).ConfigureAwait(false))
            return false;

        try
        {
            using (await readLock.AcquireAsync(token).ConfigureAwait(false))
            {
                GetOrCreatePartition();

                // reset file cache
                await readTopic.Stream.FlushAsync(token).ConfigureAwait(false);
                var item = await reader.DeserializeAsync(readTopic, token).ConfigureAwait(false);
                await EndReadAsync(readTopic.Stream.Position, token).ConfigureAwait(false);
                buffer.Add(item);
            }

            return true;
        }
        catch
        {
            RollbackRead();
            throw;
        }
    }

    private ValueTask EndReadAsync(long offset, CancellationToken token = default)
        => cursor.AdvanceAsync(offset, token);

    private void RollbackRead() => reader.RollbackRead();

    public override IAsyncEnumerable<T> ReadAllAsync(CancellationToken token = default)
        => reliableEnumeration ? new ReliableReader(this) { ProducerToken = token } : base.ReadAllAsync(token);

    public void Dispose()
    {
        readTopic?.Dispose();
        readTopic = null;
        cursor.Dispose();
        buffer.Clear();
        readLock.Dispose();
    }

    private sealed class ReliableReader : IAsyncEnumerable<T>
    {
        private readonly PersistentChannelReader<T> reader;

        internal ReliableReader(PersistentChannelReader<T> reader)
        {
            Debug.Assert(reader is not null);

            this.reader = reader;
        }

        internal CancellationToken ProducerToken { private get; init; }

        public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken consumerToken)
            => new ReliableAsyncEnumerator(reader, ProducerToken, consumerToken);
    }

    private sealed class ReliableAsyncEnumerator : Disposable, IAsyncEnumerator<T>
    {
        private readonly LinkedCancellationTokenSource? tokenSource;
        private readonly PersistentChannelReader<T> reader;
        private readonly CancellationToken token;
        private AsyncLock.Scope readLock;
        private long offset;
        private Optional<T> current;
        private bool rollbackRead;

        internal ReliableAsyncEnumerator(PersistentChannelReader<T> reader, CancellationToken producerToken, CancellationToken consumerToken)
        {
            Debug.Assert(reader is not null);

            this.reader = reader;
            tokenSource = CancellationToken.Combine(ref producerToken, consumerToken);
            token = producerToken;
            offset = long.MinValue;
        }

        public T Current => current.Value;

        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        public async ValueTask<bool> MoveNextAsync()
        {
            bool result;
            try
            {
                // acquire lock if needed
                if (readLock.IsEmpty)
                    readLock = await reader.readLock.AcquireAsync(token).ConfigureAwait(false);

                // commit previous read
                if (offset >= 0L)
                {
                    await reader.EndReadAsync(offset, CancellationToken.None).ConfigureAwait(false);
                    IChannel.ReadRateMeter.Add(1, reader.reader.MeasurementTags);
                    offset = long.MinValue;
                }

                rollbackRead = false;
                if (reader.buffer.TryRead(out var buffered))
                {
                    IChannel.ReadRateMeter.Add(1, reader.reader.MeasurementTags);
                    current = buffered;
                    result = true;
                }
                else if (!await reader.reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    current = Optional<T>.None;
                    result = false;
                }
                else
                {
                    rollbackRead = true;
                    reader.GetOrCreatePartition();

                    // reset file cache
                    var output = reader.readTopic.Stream;
                    await output.FlushAsync(token).ConfigureAwait(false);
                    current = await reader.reader.DeserializeAsync(reader.readTopic, token).ConfigureAwait(false);
                    offset = output.Position;
                    result = true;
                }
            }
            catch (OperationCanceledException e) when (e.CancellationToken == tokenSource?.Token)
            {
                RollbackIfNeeded();
                throw new OperationCanceledException(tokenSource.CancellationOrigin);
            }
            catch
            {
                RollbackIfNeeded();
                throw;
            }

            return result;
        }

        private void RollbackIfNeeded()
        {
            current = Optional<T>.None;
            if (rollbackRead)
            {
                rollbackRead = false;
                reader.RollbackRead();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try
                {
                    readLock.Dispose();
                }
                catch (ObjectDisposedException)
                {
                    readLock = default;
                }

                tokenSource?.Dispose();
                RollbackIfNeeded();
            }

            base.Dispose(disposing);
        }

        ValueTask IAsyncDisposable.DisposeAsync() => DisposeAsync();
    }
}