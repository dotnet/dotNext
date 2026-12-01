using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;

namespace DotNext.Threading.Channels;

using IO;

/// <summary>
/// Represents persistent unbounded channel.
/// </summary>
/// <typeparam name="TInput">Specifies the type of data that may be written to the channel.</typeparam>
/// <typeparam name="TOutput">Specifies the type of data that may be read from the channel.</typeparam>
public abstract class PersistentChannel<TInput, TOutput> : Channel<TInput, TOutput>, IChannelWriter<TInput>, IChannelReader<TOutput>, IDisposable
    where TInput : notnull
    where TOutput : notnull
{
    private readonly int maxCount;
    private readonly ChannelSynchronizer sync;
    private readonly int bufferSize;
    private readonly DirectoryInfo location;
    private readonly TaskCompletionSource completionTask;
    private readonly TagList measurementTags;

    /// <summary>
    /// Initializes a new persistent channel with the specified options.
    /// </summary>
    /// <param name="options">The options of the channel.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    protected PersistentChannel(PersistentChannelOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        maxCount = options.PartitionCapacity;
        bufferSize = options.BufferSize;
        location = new(options.Location);
        location.Create();

        var writer = default(PersistentChannelWriter<TInput>);
        var reader = default(PersistentChannelReader<TOutput>);
        try
        {
            writer = new(this, options.SingleWriter, options.InitialPartitionSize);
            reader = new(this, options.SingleReader, options.ReliableEnumeration);
            sync = new(writer.Position - reader.Position);
        }
        catch
        {
            writer?.Dispose();
            reader?.Dispose();
            throw;
        }

        Reader = reader;
        Writer = writer;
        completionTask = new(TaskCreationOptions.RunContinuationsAsynchronously);
        measurementTags = options.MeasurementTags;
        IChannel.SetTags(ref measurementTags, location.FullName);
        IChannelWriter<TInput>.SetTags(ref measurementTags);
        IChannelReader<TOutput>.SetTags(ref measurementTags);
    }

    /// <summary>
    /// Gets ratio between number of consumed and produced messages.
    /// </summary>
    public double Throughput
    {
        get
        {
            var written = (Writer as IChannelInfo)?.Position ?? 0D;
            var read = (Reader as IChannelInfo)?.Position ?? 0D;
            return written <= 0D ? 1D : read / written;
        }
    }

    /// <summary>
    /// Gets the number of unread messages.
    /// </summary>
    /// <value>The number of unread messages.</value>
    public long RemainingCount => ((Writer as IChannelInfo)?.Position ?? 0L) - ((Reader as IChannelInfo)?.Position ?? 0L);

    /// <inheritdoc />
    long IChannelReader<TOutput>.WrittenCount => (Writer as IChannelInfo)?.Position ?? 0L;

    /// <inheritdoc />
    Task IChannel.Completion => completionTask.Task;

    /// <inheritdoc />
    void IChannelReader<TOutput>.RollbackRead() => sync.Signal();

    /// <inheritdoc />
    DirectoryInfo IChannel.Location => location;

    /// <inheritdoc />
    ref readonly TagList IChannel.MeasurementTags => ref measurementTags;

    /// <inheritdoc />
    bool IChannelWriter<TInput>.IsCompleted => sync.IsCompleted;

    /// <inheritdoc />
    bool IChannelWriter<TInput>.TryBeginWrite() => sync.TryBeginWrite();

    /// <inheritdoc />
    void IChannelWriter<TInput>.EndWrite(bool committed)
    {
        sync.EndWrite(committed, out var completeTask, out var completionError);
        if (committed)
            IChannel.WriteRateMeter.Add(1, measurementTags);

        if (completeTask)
            SetCompletion(completionError);
    }

    /// <inheritdoc />
    ValueTask IChannelWriter<TInput>.SerializeAsync(TInput input, Partition output, CancellationToken token)
        => SerializeAsync(input, output.Stream, token);

    /// <inheritdoc />
    bool IChannelWriter<TInput>.TryComplete(Exception? e)
    {
        if (!sync.TryComplete(e, out var completeTask))
            return false;

        if (completeTask)
            SetCompletion(e);

        return true;
    }

    private void SetCompletion(Exception? e)
    {
        if (e is null)
            completionTask.TrySetResult();
        else
            completionTask.TrySetException(e);
    }

    /// <inheritdoc />
    ValueTask<bool> IChannelReader<TOutput>.WaitToReadAsync(CancellationToken token)
        => sync.WaitToReadAsync(token);

    private Partition CreateTopicStream(long partition, in FileStreamFactory factory, out bool created)
        => new(location, partition, in factory, bufferSize, out created);

    /// <inheritdoc />
    void IChannel.GetOrCreatePartition(ChannelCursor state, [NotNull] ref Partition? partition, in FileStreamFactory factory, bool deleteOnDispose)
    {
        var partitionNumber = state.Position / maxCount;
        var p = partition;

        if (p is null)
        {
            if (deleteOnDispose && partitionNumber > 0L)
            {
                var previousFile = Partition.GetFileName(location, partitionNumber - 1L);
                if (File.Exists(previousFile))
                    File.Delete(previousFile);
            }

            p = CreateTopicStream(partitionNumber, in factory, out var created);

            if (created || state.Position % maxCount is 0L)
                state.Reset();
        }
        else if (p.PartitionNumber != partitionNumber)
        {
            // delete previous topic file
            var fileName = p.FileName;
            p.Dispose();
            if (deleteOnDispose)
                File.Delete(fileName);
            p = CreateTopicStream(partitionNumber, in factory, out _);
            state.Reset();
        }

        state.Adjust(p.Stream);
        partition = p;
    }

    /// <summary>
    /// Serializes message to stream asynchronously.
    /// </summary>
    /// <param name="input">The message to serialize.</param>
    /// <param name="output">The stream used to serialize object.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous state of operation.</returns>
    protected abstract ValueTask SerializeAsync(TInput input, Stream output, CancellationToken token);

    /// <summary>
    /// Deserializes message from stream asynchronously.
    /// </summary>
    /// <param name="input">The stream containing serialized message.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>Deserialized message.</returns>
    protected abstract ValueTask<TOutput> DeserializeAsync(Stream input, CancellationToken token);

    /// <inheritdoc />
    ValueTask<TOutput> IChannelReader<TOutput>.DeserializeAsync(Partition input, CancellationToken token)
        => DeserializeAsync(input.Stream, token);

    /// <summary>
    /// Releases managed and, optionally, unmanaged resources associated with this channel.
    /// </summary>
    /// <param name="disposing"><see langword="true"/> to dispose all resources; <see langword="false"/> to release unmanaged resources only.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            sync.Dispose();
            (Reader as IDisposable)?.Dispose();
            (Writer as IDisposable)?.Dispose();
            completionTask.TrySetException(new ObjectDisposedException(GetType().Name));
        }
    }

    /// <summary>
    /// Releases all resources associated with this channel.
    /// </summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }
}