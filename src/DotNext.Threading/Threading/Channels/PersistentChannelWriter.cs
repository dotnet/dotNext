using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace DotNext.Threading.Channels;

using IO;

internal sealed class PersistentChannelWriter<T> : ChannelWriter<T>, IChannelInfo, IDisposable
    where T : notnull
{
    private const string StateFileName = "writer.state";
    private readonly IChannelWriter<T> writer;
    private readonly FileStreamFactory fileFactory;
    private readonly ChannelCursor cursor;
    private AsyncLock writeLock;
    private Partition? writeTopic;

    internal PersistentChannelWriter(IChannelWriter<T> writer, bool singleWriter, long initialSize)
    {
        writeLock = singleWriter ? default : AsyncLock.Exclusive();
        this.writer = writer;
        fileFactory = new()
        {
            Mode = FileMode.OpenOrCreate,
            Access = FileAccess.ReadWrite,
            Share = FileShare.Read,
            Optimization = FileOptions.Asynchronous | FileOptions.WriteThrough,
            InitialSize = initialSize,
        };

        cursor = new(writer.Location, StateFileName);
    }

    public long Position => cursor.Position;

    public override bool TryComplete(Exception? error = null) => writer.TryComplete(error);

    public override bool TryWrite(T item) => false;

    public override ValueTask<bool> WaitToWriteAsync(CancellationToken token = default)
        => token.IsCancellationRequested
            ? ValueTask.FromCanceled<bool>(token)
            : ValueTask.FromResult(!writer.IsCompleted);

    [MemberNotNull(nameof(writeTopic))]
    private void GetOrCreatePartition() => writer.GetOrCreatePartition(cursor, ref writeTopic, in fileFactory, false);

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public override async ValueTask WriteAsync(T item, CancellationToken token)
    {
        var scope = await writeLock.AcquireAsync(token).ConfigureAwait(false);
        var committed = false;
        var started = false;
        try
        {
            if (!(started = writer.TryBeginWrite()))
                throw new ChannelClosedException();

            GetOrCreatePartition();
            await writer.SerializeAsync(item, writeTopic, token).ConfigureAwait(false);
            await writeTopic.Stream.FlushAsync(token).ConfigureAwait(false);
            await cursor.AdvanceAsync(writeTopic.Stream.Position, token).ConfigureAwait(false);
            committed = true;
        }
        finally
        {
            scope.Dispose();
            if (started)
                writer.EndWrite(committed);
        }
    }

    public void Dispose()
    {
        writeTopic?.Dispose();
        writeTopic = null;
        cursor.Dispose();
        writeLock.Dispose();
    }
}