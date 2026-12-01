using static System.Threading.Timeout;

namespace DotNext.Threading;

using Diagnostics;

[Collection(TestCollections.AsyncPrimitives)]
public sealed class AsyncResetEventTests : Test
{
    [Fact]
    public static async Task ManualResetEvent()
    {
        using IAsyncResetEvent resetEvent = new AsyncManualResetEvent(false);
        Equal(EventResetMode.ManualReset, resetEvent.ResetMode);
        False(resetEvent.IsSet);
        var t = Task.Run(async () =>
        {
            True(await resetEvent.WaitAsync(InfiniteTimeSpan, TestToken));
        }, TestToken);

        True(resetEvent.Signal());
        await t;
        True(resetEvent.Reset());
        False(resetEvent.IsSet);

        t = Task.Run(async () =>
        {
            True(await resetEvent.WaitAsync(InfiniteTimeSpan, TestToken));
        }, TestToken);

        True(resetEvent.Signal());
        await t;
        True(resetEvent.IsSet);
    }

    [Fact]
    public static async Task SetResetForManualEvent()
    {
        using IAsyncResetEvent mre = new AsyncManualResetEvent(false);
        False(await mre.WaitAsync(TimeSpan.Zero, TestToken));
        True(mre.Signal());
        True(await mre.WaitAsync(TimeSpan.Zero, TestToken));
        True(await mre.WaitAsync(TimeSpan.Zero, TestToken));
        False(mre.Signal());
        True(await mre.WaitAsync(TimeSpan.Zero, TestToken));
        True(mre.Reset());
        False(await mre.WaitAsync(TimeSpan.Zero, TestToken));
    }

    [Fact]
    public static async Task AutoresetForManualEvent()
    {
        using var resetEvent = new AsyncManualResetEvent(false) { ConcurrencyLevel = 3 };
        False(resetEvent.IsSet);
        var t = resetEvent.WaitAsync(TestToken);

        True(resetEvent.Set(true));
        await t;

        False(resetEvent.IsSet);
        False(await resetEvent.WaitAsync(TimeSpan.Zero, TestToken));
    }

    [Fact]
    public static void AutoresetOfSignaledManualEvent()
    {
        using var resetEvent = new AsyncManualResetEvent(true);
        True(resetEvent.IsSet);
        False(resetEvent.Set());
        False(resetEvent.Set(true));
        False(resetEvent.IsSet);
    }

    [Fact]
    public static async Task SetResetForAutoEvent()
    {
        using IAsyncResetEvent are = new AsyncAutoResetEvent(false);
        Equal(EventResetMode.AutoReset, are.ResetMode);
        False(await are.WaitAsync(TimeSpan.Zero, TestToken));
        True(are.Signal());
        True(await are.WaitAsync(TimeSpan.Zero, TestToken));
        False(await are.WaitAsync(TimeSpan.Zero, TestToken));
        True(are.Signal());
        True(are.Reset());
        False(await are.WaitAsync(TimeSpan.FromMilliseconds(100), TestToken));
    }

    [Fact]
    public static async Task RegressionIssue82()
    {
        using var ev = new AsyncAutoResetEvent(false);
        var start = new Timestamp();

        var producer = Task.Run(() =>
        {
            while (start.Elapsed < TimeSpan.FromSeconds(1))
                ev.Set();
        }, TestToken);

        var consumer = Task.Run(async () =>
        {
            while (!producer.IsCompleted)
                await ev.WaitAsync(TimeSpan.FromMilliseconds(1), TestToken);
        }, TestToken);

        await producer;
        ev.Set();
        await consumer;
    }

    public static TheoryData<IAsyncResetEvent> GetResetEvents() => new()
    {
        new AsyncAutoResetEvent(false),
        new AsyncManualResetEvent(false),
    };

    [Theory]
    [MemberData(nameof(GetResetEvents))]
    public static async Task ManualResetEventSynchronousCompletion(IAsyncResetEvent resetEvent)
    {
        using (resetEvent)
        {
            False(resetEvent.IsSet);

            var t = Task.Factory.StartNew(() => resetEvent.Wait(DefaultTimeout), TaskCreationOptions.LongRunning);
            
            True(resetEvent.Signal());
            True(await t);
            Equal(resetEvent.ResetMode is EventResetMode.ManualReset, resetEvent.IsSet);
        }
    }

    [Theory]
    [MemberData(nameof(GetResetEvents))]
    public static void AlreadySignaledEvents(IAsyncResetEvent resetEvent)
    {
        using (resetEvent)
        {
            True(resetEvent.Signal());
            True(resetEvent.Wait(DefaultTimeout));
        }
    }
    
    [Fact]
    public static async Task AutoResetOnSyncWait()
    {
        using IAsyncEvent are = new AsyncAutoResetEvent(false);
        var t = Task.Factory.StartNew(() => are.Wait(DefaultTimeout), TaskCreationOptions.LongRunning);
        True(are.Signal());

        True(await t);
        False(are.IsSet);
    }

    [Fact]
    public static async Task ResumeSuspendedCallersSequentially()
    {
        using IAsyncEvent are = new AsyncAutoResetEvent(false);
        var t1 = Task.Factory.StartNew(Wait, TaskCreationOptions.LongRunning);
        var t2 = Task.Factory.StartNew(Wait, TaskCreationOptions.LongRunning);
        
        True(are.Signal());

        True(await Task.WhenAny(t1, t2).Unwrap());
        
        True(are.Signal());
        Equal(new[] { true, true }, await Task.WhenAll(t1, t2));

        bool Wait() => are.Wait(DefaultTimeout);
    }

    [Fact]
    public static async Task RegressionIssue304()
    {
        using var are = new AsyncAutoResetEvent(false);
        using var cts = new CancellationTokenSource();

        // the canceled task is not consumed, so its node remains in the queue
        var canceled = are.WaitAsync(cts.Token);
        await cts.CancelAsync();
        True(canceled.IsCanceled);

        True(are.Set());
        True(are.IsSet);

        // the queue is not empty, so the waiter cannot consume the signal
        var waiter = are.WaitAsync(TestToken).AsTask();
        False(waiter.IsCompleted);

        // removal of the canceled node passes the signal to the waiter
        await ThrowsAnyAsync<OperationCanceledException>(canceled.AsTask);
        await waiter.WaitAsync(DefaultTimeout, TestToken);
        False(are.IsSet);
    }

    [Fact]
    public static async Task ManualResetCanceledNodeDoesNotBlockWaiter()
    {
        using var mre = new AsyncManualResetEvent(false);
        using var cts = new CancellationTokenSource();

        var canceled = mre.WaitAsync(cts.Token);
        await cts.CancelAsync();
        True(canceled.IsCanceled);

        True(mre.Set());

        var waiter = mre.WaitAsync(TestToken).AsTask();
        False(waiter.IsCompleted);

        await ThrowsAnyAsync<OperationCanceledException>(canceled.AsTask);
        await waiter.WaitAsync(DefaultTimeout, TestToken);
        True(mre.IsSet);
    }
}