using System.Numerics;
using System.Threading.Channels;

namespace DotNext.Threading.Channels;

using static IO.StreamExtensions;

public sealed class PersistentChannelTests : Test
{
    private sealed class SerializationChannel<T> : PersistentChannel<T, T>
        where T : notnull, IBinaryInteger<T>
    {
        private readonly byte[] readBuffer = new byte[64];
        private readonly byte[] writeBuffer = new byte[64];

        internal SerializationChannel(PersistentChannelOptions options)
            : base(options)
        {
        }

        protected override ValueTask<T> DeserializeAsync(Stream input, CancellationToken token)
            => input.ReadLittleEndianAsync<T>(readBuffer, token);

        protected override ValueTask SerializeAsync(T input, Stream output, CancellationToken token)
            => output.WriteLittleEndianAsync(input, writeBuffer, token);
    }

    [Theory]
    [InlineData(false, false, 0L)]
    [InlineData(false, true, 0L)]
    [InlineData(true, false, 0L)]
    [InlineData(true, true, 0L)]
    [InlineData(false, false, 10240)]
    [InlineData(false, true, 10240)]
    [InlineData(true, false, 10240)]
    [InlineData(true, true, 10240)]
    public static async Task ReadWrite(bool singleReader, bool singleWriter, long initialSize)
    {
        Int128 g1 = Random.Shared.Next<Int128>(), g2 = Random.Shared.Next<Int128>(), g3 = Random.Shared.Next<Int128>();
        using var channel = new SerializationChannel<Int128>(new PersistentChannelOptions { SingleReader = singleReader, SingleWriter = singleWriter, InitialPartitionSize = initialSize });
        False(channel.Writer.TryWrite(g1));
        await channel.Writer.WriteAsync(g1, TestToken);
        await channel.Writer.WriteAsync(g2, TestToken);
        await channel.Writer.WriteAsync(g3, TestToken);
        Equal(g1, await channel.Reader.ReadAsync(TestToken));
        Equal(g2, await channel.Reader.ReadAsync(TestToken));
        True(await channel.Reader.WaitToReadAsync(TestToken));
        True(channel.Reader.TryRead(out var last));
        Equal(g3, last);
        Equal(1D, channel.Throughput);
    }

    [Fact]
    public static async Task Persistence()
    {
        Int128 g1 = Random.Shared.Next<Int128>(), g2 = Random.Shared.Next<Int128>(), g3 = Random.Shared.Next<Int128>();
        var options = new PersistentChannelOptions { BufferSize = 1024 };
        using (var channel = new SerializationChannel<Int128>(options))
        {
            await channel.Writer.WriteAsync(g1, TestToken);
            await channel.Writer.WriteAsync(g2, TestToken);
            await channel.Writer.WriteAsync(g3, TestToken);
            Equal(g1, await channel.Reader.ReadAsync(TestToken));
        }
        using (var channel = new SerializationChannel<Int128>(options))
        {
            Equal(2L, channel.RemainingCount);
            Equal(g2, await channel.Reader.ReadAsync(TestToken));
            Equal(g3, await channel.Reader.ReadAsync(TestToken));
        }
    }

    [Fact]
    public static async Task PartitionOverflow()
    {
        var options = new PersistentChannelOptions
        {
            SingleReader = true,
            SingleWriter = true,
            PartitionCapacity = 3
        };
        Int128 g1 = Random.Shared.Next<Int128>(), g2 = Random.Shared.Next<Int128>(), g3 = Random.Shared.Next<Int128>(), g4 = Random.Shared.Next<Int128>();
        using var channel = new SerializationChannel<Int128>(options);
        await channel.Writer.WriteAsync(g1, TestToken);
        await channel.Writer.WriteAsync(g2, TestToken);
        await channel.Writer.WriteAsync(g3, TestToken);
        await channel.Writer.WriteAsync(g4, TestToken);
        Equal(g1, await channel.Reader.ReadAsync(TestToken));
        Equal(g2, await channel.Reader.ReadAsync(TestToken));
        Equal(g3, await channel.Reader.ReadAsync(TestToken));
        Equal(g4, await channel.Reader.ReadAsync(TestToken));
    }

    [Fact]
    public static async Task PersistentPartitionOverflow()
    {
        var options = new PersistentChannelOptions
        {
            SingleReader = true,
            SingleWriter = true,
            PartitionCapacity = 3
        };
        Int128 g1 = Random.Shared.Next<Int128>(), g2 = Random.Shared.Next<Int128>(), g3 = Random.Shared.Next<Int128>(), g4 = Random.Shared.Next<Int128>();
        using (var channel = new SerializationChannel<Int128>(options))
        {
            await channel.Writer.WriteAsync(g1, TestToken);
            await channel.Writer.WriteAsync(g2, TestToken);
            await channel.Writer.WriteAsync(g3, TestToken);
            await channel.Writer.WriteAsync(g4, TestToken);
            Equal(0D, channel.Throughput);
            Equal(g1, await channel.Reader.ReadAsync(TestToken));
            Equal(0.25D, channel.Throughput);
        }
        using (var channel = new SerializationChannel<Int128>(options))
        {
            Equal(0.25D, channel.Throughput);
            Equal(g2, await channel.Reader.ReadAsync(TestToken));
            Equal(0.5D, channel.Throughput);
            Equal(g3, await channel.Reader.ReadAsync(TestToken));
            Equal(0.75D, channel.Throughput);
            Equal(g4, await channel.Reader.ReadAsync(TestToken));
            Equal(1D, channel.Throughput);
        }
    }

    private static async Task Produce(ChannelWriter<Int128> writer, Int128 startInclusive, Int128 endExclusive)
    {
        for (Int128 i = startInclusive; i < endExclusive; i++)
            await writer.WriteAsync(i, TestToken);
    }

    private static async Task Consume(ChannelReader<Int128> reader, Int128 startInclusive, Int128 endExclusive)
    {
        for (Int128 i = startInclusive; i < endExclusive; i++)
            Equal(i, await reader.ReadAsync(TestToken));
    }

    private static async Task ConsumeInRange(ChannelReader<Int128> reader)
    {
        Int128 lowerBound = 0;
        Int128 upperBound = 500;
        for (Int128 i = lowerBound; i < upperBound; i++)
            True((await reader.ReadAsync()).IsBetween(lowerBound.Enclosed, upperBound.Disclosed));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(102400L)]
    public static async Task ProduceConsumeConcurrently(long initialSize)
    {
        using var channel = new SerializationChannel<Int128>(new PersistentChannelOptions { SingleReader = true, SingleWriter = true, PartitionCapacity = 100, InitialPartitionSize = initialSize });
        var consumer = Consume(channel.Reader, 0, 500);
        var producer = Produce(channel.Writer, 0, 500);
        await Task.WhenAll(consumer, producer);
    }

    [Theory]
    [InlineData(0L, true)]
    [InlineData(102400L, true)]
    [InlineData(0L, false)]
    [InlineData(102400L, false)]
    public static async Task ProduceConsumeInParallel(long initialSize, bool singleReader)
    {
        using var channel = new SerializationChannel<Int128>(new PersistentChannelOptions { SingleReader = singleReader, SingleWriter = false, PartitionCapacity = 100, InitialPartitionSize = initialSize });
        var consumer = ConsumeInRange(channel.Reader);
        var producer1 = Produce(channel.Writer, 0, 250);
        var producer2 = Produce(channel.Writer, 250, 500);
        await Task.WhenAll(consumer, producer1, producer2);
    }

    [Theory]
    [InlineData(false, false, 0L)]
    [InlineData(false, true, 0L)]
    [InlineData(true, false, 0L)]
    [InlineData(true, true, 0L)]
    [InlineData(false, false, 10240)]
    [InlineData(false, true, 10240)]
    [InlineData(true, false, 10240)]
    [InlineData(true, true, 10240)]
    public static async Task ChannelCompletion(bool singleReader, bool singleWriter, long initialSize)
    {
        Int128 g1 = Random.Shared.Next<Int128>(), g2 = Random.Shared.Next<Int128>(), g3 = Random.Shared.Next<Int128>();
        using var channel = new SerializationChannel<Int128>(new PersistentChannelOptions { SingleReader = singleReader, SingleWriter = singleWriter, InitialPartitionSize = initialSize });
        await channel.Writer.WriteAsync(g1, TestToken);
        await channel.Writer.WriteAsync(g2, TestToken);
        await channel.Writer.WriteAsync(g3, TestToken);
        True(channel.Writer.TryComplete());
        await ThrowsAsync<ChannelClosedException>(channel.Writer.WriteAsync(Int128.Zero, TestToken).AsTask);

        True(channel.Reader.Completion.IsCompletedSuccessfully);
        Equal(g1, await channel.Reader.ReadAsync(TestToken));
        Equal(g2, await channel.Reader.ReadAsync(TestToken));
        True(await channel.Reader.WaitToReadAsync(TestToken));
        True(channel.Reader.TryRead(out var last));
        Equal(g3, last);
        False(await channel.Reader.WaitToReadAsync(TestToken));
        await ThrowsAsync<ChannelClosedException>(channel.Reader.ReadAsync(TestToken).AsTask);
    }

    [Fact]
    public static async Task ReliableEnumeration()
    {
        Int128 g1 = Random.Shared.Next<Int128>(), g2 = Random.Shared.Next<Int128>(), g3 = Random.Shared.Next<Int128>();
        using var channel = new SerializationChannel<Int128>(new PersistentChannelOptions { ReliableEnumeration = true });

        await channel.Writer.WriteAsync(g1, TestToken);
        await channel.Writer.WriteAsync(g2, TestToken);
        await channel.Writer.WriteAsync(g3, TestToken);
        True(channel.Writer.TryComplete());

        await using (var enumerator = channel.Reader.ReadAllAsync(TestToken).GetAsyncEnumerator(TestToken))
        {
            True(await enumerator.MoveNextAsync());
            Equal(g1, enumerator.Current);

            True(await enumerator.MoveNextAsync());
        }

        await using (var enumerator = channel.Reader.ReadAllAsync(TestToken).GetAsyncEnumerator(TestToken))
        {
            True(await enumerator.MoveNextAsync());
            Equal(g2, enumerator.Current);

            True(await enumerator.MoveNextAsync());
            Equal(g3, enumerator.Current);

            False(await enumerator.MoveNextAsync());
        }
    }

    [Fact]
    public static async Task RegressionIssue136()
    {
        var path = GetTempPath();
        using (var channel = new SerializationChannel<Int128>(new PersistentChannelOptions
        { Location = path, PartitionCapacity = 3 }))
        {
            await Produce(channel.Writer, 0, 30);
        }

        using (var channel = new SerializationChannel<Int128>(new PersistentChannelOptions
        { Location = path, PartitionCapacity = 3 }))
        {
            await Produce(channel.Writer, 30, 60);
        }

        using (var channel = new SerializationChannel<Int128>(new PersistentChannelOptions
        { Location = path, PartitionCapacity = 3 }))
        {
            channel.Writer.Complete();
            await Consume(channel.Reader);
        }

        static async Task Produce(ChannelWriter<Int128> writer, Int128 start, Int128 end)
        {
            for (Int128 i = start; i < end; i++)
            {
                await writer.WriteAsync(i);
            }
        }

        static async Task Consume(ChannelReader<Int128> reader)
        {
            var array = await reader.ReadAllAsync().ToArrayAsync();
            Equal(60, array.Length);

            for (var i = 0; i < array.Length; i++)
                Equal(i, array[i]);
        }
    }

    [Fact]
    public static async Task ReentrantConsumption()
    {
        var path = GetTempPath();
        await ProduceTestSet(path, 0, 1000);
        await ProduceTestSet(path, 1000, 2000);
        await ProduceTestSet(path, 2000, 3000);

        await ConsumeTestSet(path, 0, 3000);

        static async Task ProduceTestSet(string path, Int128 startInclusive, Int128 endExclusive)
        {
            using (var channel = new SerializationChannel<Int128>(new PersistentChannelOptions { Location = path }))
            {
                await Produce(channel.Writer, startInclusive, endExclusive);
            }
        }

        static async Task ConsumeTestSet(string path, Int128 startInclusive, Int128 endExclusive)
        {
            using (var channel = new SerializationChannel<Int128>(new PersistentChannelOptions { Location = path }))
            {
                await Consume(channel.Reader, startInclusive, endExclusive);
            }
        }
    }

    private sealed class FaultySerializationChannel : PersistentChannel<Int128, Int128>
    {
        private readonly byte[] readBuffer = new byte[64];
        private readonly byte[] writeBuffer = new byte[64];

        internal FaultySerializationChannel(PersistentChannelOptions options)
            : base(options)
        {
        }

        internal Func<Stream, ValueTask> OnBeforeSerialize { get; set; }

        internal Func<Stream, ValueTask> OnBeforeDeserialize { get; set; }

        protected override async ValueTask<Int128> DeserializeAsync(Stream input, CancellationToken token)
        {
            if (OnBeforeDeserialize is not null)
                await OnBeforeDeserialize(input);

            return await input.ReadLittleEndianAsync<Int128>(readBuffer, token);
        }

        protected override async ValueTask SerializeAsync(Int128 input, Stream output, CancellationToken token)
        {
            if (OnBeforeSerialize is not null)
                await OnBeforeSerialize(output);

            await output.WriteLittleEndianAsync(input, writeBuffer, token);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public static async Task WaitToReadFollowedByReadAsync(bool singleReader)
    {
        Int128 g1 = Random.Shared.Next<Int128>(), g2 = Random.Shared.Next<Int128>();
        using var channel = new SerializationChannel<Int128>(new PersistentChannelOptions { SingleReader = singleReader });
        await channel.Writer.WriteAsync(g1, TestToken);
        await channel.Writer.WriteAsync(g2, TestToken);

        True(await channel.Reader.WaitToReadAsync(TestToken));
        True(await channel.Reader.WaitToReadAsync(TestToken));
        Equal(g1, await channel.Reader.ReadAsync(TestToken));
        Equal(g2, await channel.Reader.ReadAsync(TestToken));
        False(channel.Reader.TryRead(out _));
    }

    [Fact]
    public static async Task WaitToWriteAfterCompletion()
    {
        using var channel = new SerializationChannel<Int128>(new PersistentChannelOptions());
        True(await channel.Writer.WaitToWriteAsync(TestToken));
        True(channel.Writer.TryComplete());
        False(await channel.Writer.WaitToWriteAsync(TestToken));
    }

    [Fact]
    public static async Task ReadAndWriteFailurePreservesStreamPositionAndPermits()
    {
        Int128 g1 = Random.Shared.Next<Int128>(), g2 = Random.Shared.Next<Int128>(), g3 = Random.Shared.Next<Int128>();
        var failWrite = true;
        var failRead = true;

        using var channel = new FaultySerializationChannel(new PersistentChannelOptions { SingleReader = true, SingleWriter = true })
        {
            OnBeforeSerialize = async stream =>
            {
                if (failWrite)
                {
                    await stream.WriteAsync(new byte[] { 1, 2, 3, 4 }, TestToken);
                    throw new IOException("Simulated write failure");
                }
            },
            OnBeforeDeserialize = async stream =>
            {
                if (failRead)
                {
                    await stream.ReadExactlyAsync(new byte[4], TestToken);
                    throw new IOException("Simulated read failure");
                }
            },
        };

        await ThrowsAsync<IOException>(channel.Writer.WriteAsync(g1, TestToken).AsTask);
        Equal(0L, channel.RemainingCount);

        failWrite = false;
        await channel.Writer.WriteAsync(g1, TestToken);
        await channel.Writer.WriteAsync(g2, TestToken);
        await channel.Writer.WriteAsync(g3, TestToken);
        Equal(3L, channel.RemainingCount);

        await ThrowsAsync<IOException>(channel.Reader.ReadAsync(TestToken).AsTask);
        await ThrowsAsync<IOException>(channel.Reader.WaitToReadAsync(TestToken).AsTask);
        Equal(3L, channel.RemainingCount);

        failRead = false;
        Equal(g1, await channel.Reader.ReadAsync(TestToken));
        Equal(g2, await channel.Reader.ReadAsync(TestToken));
        Equal(g3, await channel.Reader.ReadAsync(TestToken));
        Equal(0L, channel.RemainingCount);
    }

    [Fact]
    public static async Task PartitionSwitchFailureWithInitialPartitionSize()
    {
        var path = GetTempPath();
        Int128 g1 = Random.Shared.Next<Int128>(), g2 = Random.Shared.Next<Int128>(), g3 = Random.Shared.Next<Int128>();
        var options = new PersistentChannelOptions
        {
            Location = path,
            PartitionCapacity = 2,
            InitialPartitionSize = 4096,
            SingleReader = true,
            SingleWriter = true,
        };

        using (var channel = new FaultySerializationChannel(options))
        {
            await channel.Writer.WriteAsync(g1, TestToken);
            await channel.Writer.WriteAsync(g2, TestToken);

            channel.OnBeforeSerialize = _ => throw new IOException("Simulated partition switch write failure");
            await ThrowsAsync<IOException>(channel.Writer.WriteAsync(g3, TestToken).AsTask);
        }

        using (var channel = new SerializationChannel<Int128>(options))
        {
            await channel.Writer.WriteAsync(g3, TestToken);
            Equal(3L, channel.RemainingCount);
            Equal(g1, await channel.Reader.ReadAsync(TestToken));
            Equal(g2, await channel.Reader.ReadAsync(TestToken));
            Equal(g3, await channel.Reader.ReadAsync(TestToken));
        }
    }

    [Fact]
    public static async Task ReliableEnumerationRollbackFollowedByReadAsync()
    {
        Int128 g1 = Random.Shared.Next<Int128>(), g2 = Random.Shared.Next<Int128>();
        using var channel = new FaultySerializationChannel(new PersistentChannelOptions { ReliableEnumeration = true });

        await channel.Writer.WriteAsync(g1, TestToken);
        await channel.Writer.WriteAsync(g2, TestToken);

        await using (var enumerator = channel.Reader.ReadAllAsync(TestToken).GetAsyncEnumerator(TestToken))
        {
            True(await enumerator.MoveNextAsync());
            Equal(g1, enumerator.Current);
        }

        Equal(g1, await channel.Reader.ReadAsync(TestToken));

        channel.OnBeforeDeserialize = _ => throw new IOException("Simulated read error");
        await using (var enumerator = channel.Reader.ReadAllAsync(TestToken).GetAsyncEnumerator(TestToken))
        {
            await ThrowsAsync<IOException>(enumerator.MoveNextAsync().AsTask);
        }

        channel.OnBeforeDeserialize = null;
        True(channel.Writer.TryComplete());

        await using (var enumerator = channel.Reader.ReadAllAsync(TestToken).GetAsyncEnumerator(TestToken))
        {
            True(await enumerator.MoveNextAsync());
            Equal(g2, enumerator.Current);
            False(await enumerator.MoveNextAsync());
            Throws<InvalidOperationException>(() => _ = enumerator.Current);
        }
    }

    [Fact]
    public static async Task CompleteWhileWriteInProgress()
    {
        Int128 g1 = Random.Shared.Next<Int128>();
        var serializeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowSerializeFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var channel = new FaultySerializationChannel(new PersistentChannelOptions())
        {
            OnBeforeSerialize = async _ =>
            {
                serializeStarted.TrySetResult();
                await allowSerializeFinish.Task.WaitAsync(TestToken);
            },
        };

        var readTask1 = channel.Reader.ReadAsync(TestToken).AsTask();
        var readTask2 = channel.Reader.WaitToReadAsync(TestToken).AsTask();
        var writeTask = channel.Writer.WriteAsync(g1, TestToken).AsTask();

        await serializeStarted.Task.WaitAsync(TestToken);
        True(channel.Writer.TryComplete());
        False(channel.Reader.Completion.IsCompleted);

        allowSerializeFinish.SetResult();
        await writeTask;

        Equal(g1, await readTask1);
        False(await readTask2);
        await channel.Reader.Completion.WaitAsync(TestToken);
        False(await channel.Reader.WaitToReadAsync(TestToken));
    }

    [Fact]
    public static async Task CompleteWithExceptionDrainsRemainingItems()
    {
        Int128 g1 = Random.Shared.Next<Int128>();
        using var channel = new SerializationChannel<Int128>(new PersistentChannelOptions());

        await channel.Writer.WriteAsync(g1, TestToken);
        True(channel.Writer.TryComplete(new InvalidOperationException("boom")));

        Equal(g1, await channel.Reader.ReadAsync(TestToken));
        await ThrowsAsync<InvalidOperationException>(channel.Reader.WaitToReadAsync(TestToken).AsTask);
        await ThrowsAsync<InvalidOperationException>(channel.Reader.ReadAsync(TestToken).AsTask);
    }

    [Fact]
    public static async Task OrphanedPartitionCleanupOnRestart()
    {
        var path = GetTempPath();
        var options = new PersistentChannelOptions
        {
            Location = path,
            PartitionCapacity = 2,
            SingleReader = true,
            SingleWriter = true,
        };

        using (var channel = new SerializationChannel<Int128>(options))
        {
            await channel.Writer.WriteAsync(1, TestToken);
            await channel.Writer.WriteAsync(2, TestToken);
            Equal((Int128)1, await channel.Reader.ReadAsync(TestToken));
            Equal((Int128)2, await channel.Reader.ReadAsync(TestToken));
        }

        True(File.Exists(Path.Combine(path, "0")));

        using (var channel = new SerializationChannel<Int128>(options))
        {
            await channel.Writer.WriteAsync(3, TestToken);
            Equal((Int128)3, await channel.Reader.ReadAsync(TestToken));
        }

        False(File.Exists(Path.Combine(path, "0")));
    }

    [Fact]
    public static async Task DisposeEnumeratorAfterChannel()
    {
        var channel = new SerializationChannel<Int128>(new PersistentChannelOptions { ReliableEnumeration = true });
        await channel.Writer.WriteAsync(42, TestToken);

        var enumerator = channel.Reader.ReadAllAsync(TestToken).GetAsyncEnumerator(TestToken);
        True(await enumerator.MoveNextAsync());
        Equal((Int128)42, enumerator.Current);

        channel.Dispose();
        await enumerator.DisposeAsync();
    }

    [Fact]
    public static void OptionsValidation()
    {
        Throws<ArgumentNullException>(() => new SerializationChannel<Int128>(null!));
        var options = new PersistentChannelOptions();
        Throws<ArgumentNullException>(() => options.Location = null!);
        Throws<ArgumentException>(() => options.Location = "   ");
        Throws<ArgumentOutOfRangeException>(() => options.InitialPartitionSize = -1L);
    }
}