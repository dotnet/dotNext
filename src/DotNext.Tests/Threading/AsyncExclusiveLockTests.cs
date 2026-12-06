using static System.Threading.Timeout;

using System.Diagnostics;

namespace DotNext.Threading;

[Collection(TestCollections.AsyncPrimitives)]
public sealed partial class AsyncExclusiveLockTests : Test
{
    [Fact]
    public static async Task TrivialLock()
    {
        using var @lock = new AsyncExclusiveLock { ConcurrencyLevel = 3 };
        True(await @lock.TryAcquireAsync(TimeSpan.FromMilliseconds(10), TestToken));
        False(await @lock.TryAcquireAsync(TimeSpan.FromMilliseconds(100), TestToken));
        await ThrowsAsync<TimeoutException>(@lock.AcquireAsync(TimeSpan.FromMilliseconds(100), TestToken).AsTask);
        @lock.Release();
        True(await @lock.TryAcquireAsync(TimeSpan.FromMilliseconds(100), TestToken));
    }

    [Fact]
    public static async Task ConcurrentLock()
    {
        var are = new TaskCompletionSource();
        using var @lock = new AsyncExclusiveLock();
        await @lock.AcquireAsync(TimeSpan.Zero, TestToken);
        var task = Task.Run(async () =>
        {
            False(await @lock.TryAcquireAsync(TimeSpan.FromMilliseconds(10), TestToken));
            True(ThreadPool.QueueUserWorkItem(static ev => ev.SetResult(), are, false));
            await @lock.AcquireAsync(InfiniteTimeSpan, TestToken);
            @lock.Release();
            return true;
        }, TestToken);

        await are.Task.WaitAsync(TestToken);
        @lock.Release();
        True(await task);
    }

    [Fact]
    public static void FailFastLock()
    {
        using var @lock = new AsyncExclusiveLock();
        True(@lock.TryAcquire());
        True(@lock.IsLockHeld);
        False(@lock.TryAcquire());
        @lock.Release();
    }

    [Fact]
    public static async Task CancelSuspendedCallers()
    {
        using var @lock = new AsyncExclusiveLock();
        True(@lock.TryAcquire());
        var waitNode = @lock.AcquireAsync(TestToken);
        False(waitNode.IsCompleted);
        Throws<ArgumentOutOfRangeException>(() => @lock.CancelSuspendedCallers(new CancellationToken(false)));
        @lock.CancelSuspendedCallers(new CancellationToken(true));
        await ThrowsAsync<OperationCanceledException>(waitNode.AsTask);
    }

    [Fact]
    public static void CallDisposeTwice()
    {
        var @lock = new AsyncExclusiveLock();
        @lock.Dispose();
        True(@lock.DisposeAsync().IsCompletedSuccessfully);
    }

    [Fact]
    public static void DisposeAsyncCompletedSynchronously()
    {
        using var @lock = new AsyncExclusiveLock();
        True(@lock.DisposeAsync().IsCompletedSuccessfully);
    }

    [Fact]
    public static async Task GracefulShutdown()
    {
        using var @lock = new AsyncExclusiveLock();
        True(@lock.TryAcquire());
        var task = @lock.DisposeAsync();
        False(task.IsCompleted);
        @lock.Release();
        await task;
        Throws<ObjectDisposedException>(() => @lock.TryAcquire());
    }

    [Fact]
    public static async Task GracefulShutdown2()
    {
        using var @lock = new AsyncExclusiveLock();
        True(@lock.TryAcquire());
        var task = @lock.DisposeAsync();
        False(task.IsCompleted);
        await ThrowsAnyAsync<ObjectDisposedException>(@lock.AcquireAsync(CancellationToken.None).AsTask);
    }

    [Fact]
    public static async Task DisposedState()
    {
        var l = new AsyncExclusiveLock();
        l.Dispose();
        var result = l.TryAcquireAsync(InfiniteTimeSpan, TestToken);
        await ThrowsAnyAsync<ObjectDisposedException>(result.AsTask);
    }

    [Fact]
    public static async Task CaptureCallerInfo()
    {
        using var l = new AsyncExclusiveLock();
        Empty(l.GetSuspendedCallers());

        l.TrackSuspendedCallers();
        await l.AcquireAsync(TestToken);
        Empty(l.GetSuspendedCallers());

        using var activity = new Activity("MyOperation").Start();
        var suspendedTask = l.AcquireAsync(TestToken);
        False(suspendedTask.IsCompleted);
        NotEmpty(l.GetSuspendedCallers());
        Equal("MyOperation", l.GetSuspendedCallers()[0] is Activity a ? a.OperationName : string.Empty);

        l.Release();
        await suspendedTask;
    }
    
    [Fact]
    public static async Task CaptureCallerInfo2()
    {
        using var l = new AsyncExclusiveLock();
        Empty(l.GetSuspendedCallers());

        l.TrackSuspendedCallers();
        await l.AcquireAsync(TestToken);
        Empty(l.GetSuspendedCallers());

        const string callerInfo = "MyThread";
        l.SetCallerInformation(callerInfo);
        var suspendedTask = l.AcquireAsync(TestToken);
        False(suspendedTask.IsCompleted);
        NotEmpty(l.GetSuspendedCallers());
        Equal(callerInfo, l.GetSuspendedCallers().FirstOrDefault());

        l.Release();
        await suspendedTask;
    }

    [Fact]
    public static async Task LockStealing()
    {
        const string reason = "Hello, world!";
        using var l = new AsyncExclusiveLock();
        True(await l.TryAcquireAsync(InfiniteTimeSpan, TestToken));

        var task1 = l.TryAcquireAsync(InfiniteTimeSpan, TestToken).AsTask();
        var task2 = l.AcquireAsync(TestToken).AsTask();
        var task3 = l.TryStealAsync(reason, InfiniteTimeSpan, TestToken).AsTask();

        Same(reason, (await ThrowsAsync<PendingTaskInterruptedException>(task1)).Reason);
        Same(reason, (await ThrowsAsync<PendingTaskInterruptedException>(task2)).Reason);

        l.Release();
        True(await task3);
    }

    [Fact]
    public static async Task LockStealing2()
    {
        const string reason = "Hello, world!";
        using var l = new AsyncExclusiveLock();
        True(await l.TryAcquireAsync(InfiniteTimeSpan, TestToken));

        var task1 = l.TryAcquireAsync(InfiniteTimeSpan, TestToken).AsTask();
        var task2 = l.AcquireAsync(TestToken).AsTask();
        var task3 = l.StealAsync(reason, InfiniteTimeSpan, TestToken).AsTask();

        Same(reason, (await ThrowsAsync<PendingTaskInterruptedException>(task1)).Reason);
        Same(reason, (await ThrowsAsync<PendingTaskInterruptedException>(task2)).Reason);

        l.Release();
        await task3;
    }

    [Fact]
    public static void SynchronousLock()
    {
        using var l = new AsyncExclusiveLock();
        True(l.TryAcquire(InfiniteTimeSpan, TestToken));

        False(l.TryAcquire());
    }

    [Fact]
    public static async Task MixedLock()
    {
        await using var l = new AsyncExclusiveLock();
        True(await l.TryAcquireAsync(InfiniteTimeSpan, TestToken));

        var t = Task.Factory.StartNew(() => l.TryAcquire(DefaultTimeout), TaskCreationOptions.LongRunning);
        l.Release();

        True(await t);
        False(l.TryAcquire());
        l.Release();
    }

    [Fact]
    public static async Task DisposedWhenSynchronousLockAcquired()
    {
        var l = new AsyncExclusiveLock();
        True(l.TryAcquire());

        var t = Task.Factory.StartNew(() => l.TryAcquire(DefaultTimeout), TaskCreationOptions.LongRunning);

        l.Dispose();
        await ThrowsAnyAsync<ObjectDisposedException>(t);
    }

    [Fact]
    public static async Task CancelSynchronousLock()
    {
        using var l = new AsyncExclusiveLock();
        using var cts = new CancellationTokenSource();
        True(l.TryAcquire());
        
        var t = Task.Factory.StartNew(() => l.TryAcquire(DefaultTimeout, cts.Token), TaskCreationOptions.LongRunning);
        await cts.CancelAsync();

        False(await t);
    }

    [Fact]
    public static void ReentrantLock()
    {
        using var l = new AsyncExclusiveLock();
        True(l.TryAcquire(TimeSpan.Zero, TestToken));
        False(l.TryAcquire());

        Throws<LockRecursionException>(() => l.TryAcquire(TimeSpan.Zero, TestToken));
        
        l.Release();
        True(l.TryAcquire(TimeSpan.Zero, TestToken));
    }

    [Fact]
    public static async Task HardConcurrencyLimit()
    {
        using var l = new AsyncExclusiveLock()
        {
            ConcurrencyLevel = 1L,
            HasConcurrencyLimit = true,
        };
        
        True(l.TryAcquire());

        var task = l.AcquireAsync(TestToken).AsTask();
        False(task.IsCompleted);
        
        await ThrowsAsync<ConcurrencyLimitReachedException > (l.AcquireAsync(TestToken).AsTask);
    }
    
    [Fact]
    public static void ReleaseInAnotherThread()
    {
        using var l = new AsyncExclusiveLock();
        True(l.TryAcquire());
        var threadId = Environment.CurrentManagedThreadId;

        SpinWait(Task.Run(() =>
            {
                NotEqual(threadId, Environment.CurrentManagedThreadId);
                l.Release();
            }, TestToken),
            TestToken);
        
        True(l.TryAcquire(TimeSpan.Zero, TestToken));
    }

    [Fact]
    public static async Task GracefulShutdownWithCanceledWaiter()
    {
        using var l = new AsyncExclusiveLock();
        True(l.TryAcquire());

        using var cts = new CancellationTokenSource();
        var canceled = l.AcquireAsync(cts.Token);
        await cts.CancelAsync();
        True(canceled.IsCanceled);

        var disposeTask = l.DisposeAsync();
        False(disposeTask.IsCompleted);

        l.Release();
        False(disposeTask.IsCompleted);

        await ThrowsAnyAsync<OperationCanceledException>(canceled.AsTask);
        await disposeTask.AsTask().WaitAsync(DefaultTimeout, TestToken);
    }

    [Fact]
    public static void FailedTryAcquireFromAnotherThreadDoesNotClearOwner()
    {
        using var l = new AsyncExclusiveLock();
        True(l.TryAcquire(TimeSpan.Zero, TestToken));

        SpinWait(Task.Run(() => False(l.TryAcquire(TimeSpan.Zero, TestToken)), TestToken), TestToken);

        Throws<LockRecursionException>(() => l.TryAcquire(TimeSpan.Zero, TestToken));
        l.Release();
    }

    [Fact]
    public static async Task TrackSuspendedCallersWithoutActivityOrCallerInfo()
    {
        using var l = new AsyncExclusiveLock();
        l.TrackSuspendedCallers();
        True(l.TryAcquire());

        var previousActivity = Activity.Current;
        Activity.Current = null;
        ValueTask suspended;
        try
        {
            suspended = l.AcquireAsync(TestToken);
        }
        finally
        {
            Activity.Current = previousActivity;
        }

        False(suspended.IsCompleted);
        Null(Single(l.GetSuspendedCallers()));

        l.Release();
        await suspended;
        l.Release();
    }
}