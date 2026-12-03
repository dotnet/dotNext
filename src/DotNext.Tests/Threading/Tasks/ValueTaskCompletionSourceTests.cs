using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using static System.Threading.Timeout;

namespace DotNext.Threading.Tasks;

[Collection(TestCollections.AsyncPrimitives)]
public sealed class ValueTaskCompletionSourceTests : Test
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task SuccessfulCompletion(bool runContinuationsAsynchronously)
    {
        var source = new ValueTaskCompletionSource(runContinuationsAsynchronously);
        var task = source.CreateTask(InfiniteTimeSpan, TestToken);
        False(task.IsCompleted);
        True(source.TrySetResult());
        await task;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task CompleteWithError(bool runContinuationsAsynchronously)
    {
        var source = new ValueTaskCompletionSource(runContinuationsAsynchronously);
        var task = source.CreateTask(InfiniteTimeSpan, TestToken);
        True(source.TrySetException(new ArithmeticException()));
        await ThrowsAsync<ArithmeticException>(task.AsTask);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task Cancellation(bool runContinuationsAsynchronously)
    {
        var source = new ValueTaskCompletionSource(runContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        var task = source.CreateTask(InfiniteTimeSpan, cancellation.Token);
        False(task.IsCompleted);
        await cancellation.CancelAsync();
        await ThrowsAsync<OperationCanceledException>(task.AsTask);
        False(source.TrySetResult());
    }

    [Fact]
    public static async Task CancelImmediately()
    {
        var source = new ValueTaskCompletionSource();
        True(source.TrySetCanceled(new CancellationToken(canceled: true)));

        await ThrowsAsync<OperationCanceledException>(source.CreateTask(InfiniteTimeSpan, new(canceled: false)).AsTask);
    }

    [Fact]
    public static void UseTokenAndCompletionData()
    {
        var source = new ValueTaskCompletionSource();
        var expectedToken = source.Reset();
        True(source.TrySetResult(new ManualResetCompletionSource.ExpectedTokenAndCustomData(expectedToken, string.Empty)));
        Same(string.Empty, source.CompletionData);
    }

    [Fact]
    public static void ResetWhenSubscribed()
    {
        var source = new ValueTaskCompletionSource();
        var task = source.CreateTask(InfiniteTimeSpan, TestToken);

        // attach a consumer without consuming the task
        task.GetAwaiter().OnCompleted(Action.NoOp);

        // abandoning a task with the attached consumer is not allowed: the consumer would hang
        Throws<InvalidOperationException>(() => source.Reset());
    }

    [Fact]
    public static async Task ConsumePendingTask()
    {
        var source = new ValueTaskCompletionSource();
        var task = source.CreateTask(InfiniteTimeSpan, TestToken);

        // sync-over-async on a pending task must throw instead of silently consuming the source
        Throws<InvalidOperationException>(() => task.GetAwaiter().GetResult());

        // the source must stay in a valid state
        True(source.TrySetResult());
        await task;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task ForceTimeout(bool runContinuationsAsynchronously)
    {
        var source = new ValueTaskCompletionSource(runContinuationsAsynchronously);
        var task = source.CreateTask(TimeSpan.FromMilliseconds(20), TestToken);
        await ThrowsAsync<TimeoutException>(task.AsTask);
        False(source.TrySetResult());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task CompleteWithToken(bool runContinuationsAsynchronously)
    {
        var source = new ValueTaskCompletionSource(runContinuationsAsynchronously);
        var completionToken = source.Reset();
        var task = source.CreateTask(InfiniteTimeSpan, TestToken);
        False(source.TrySetResult(new ManualResetCompletionSource.ExpectedToken(short.MaxValue)));
        False(task.IsCompleted);
        True(source.TrySetResult(new ManualResetCompletionSource.ExpectedToken(completionToken)));
        await task;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task Reuse(bool runContinuationsAsynchronously)
    {
        var source = new ValueTaskCompletionSource(runContinuationsAsynchronously);
        var task = source.CreateTask(InfiniteTimeSpan, CancellationToken.None);
        True(source.TrySetResult());
        await task;

        source.Reset();
        task = source.CreateTask(InfiniteTimeSpan, CancellationToken.None);
        True(source.TrySetResult());
        await task;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task AsyncCompletion(bool runContinuationsAsynchronously)
    {
        var source = new ValueTaskCompletionSource(runContinuationsAsynchronously);
        var task = source.CreateTask(InfiniteTimeSpan, TestToken);
        var result = Task.Run(task.AsTask, TestToken);
        await Task.Delay(10, TestToken);
        True(source.TrySetResult());
        await result;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task AsyncLocalAccess(bool runContinuationsAsynchronously)
    {
        var source = new ValueTaskCompletionSource(runContinuationsAsynchronously);
        var task = source.CreateTask(InfiniteTimeSpan, TestToken);
        var local = new AsyncLocal<int> { Value = 56 };
        var result = Task.Run(async () =>
        {
            Equal(56, local.Value);
            await task;
            Equal(56, local.Value);
        }, TestToken);

        await Task.Delay(100, TestToken);
        True(source.TrySetResult());
        await result;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task InteropWithTaskCompletionSourceTimeout(bool runContinuationsAsynchronously)
    {
        var source = new ValueTaskCompletionSource(runContinuationsAsynchronously);
        var task = source.CreateLinkedTaskCompletionSource("Hello, world!", TimeSpan.FromMilliseconds(20), TestToken).Task;

        Equal("Hello, world!", task.AsyncState);
        await ThrowsAsync<TimeoutException>(task);
    }

    [Fact]
    public static async Task ConsumeTwice()
    {
        var source = new ValueTaskCompletionSource();
        var task = source.CreateTask(InfiniteTimeSpan, CancellationToken.None);
        source.TrySetResult();

        await task;
        await ThrowsAsync<InvalidOperationException>(task.AsTask);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public static async Task ContextFlow(bool runContinuationsAsynchronously, bool flowExecutionContext)
    {
        var source = new ValueTaskCompletionSource(runContinuationsAsynchronously);
        var dest = new TaskCompletionSource();
        var awaiter = source.CreateTask(InfiniteTimeSpan, CancellationToken.None)
            .GetAwaiter();

        if (flowExecutionContext)
            awaiter.OnCompleted(dest.SetResult);
        else
            awaiter.UnsafeOnCompleted(dest.SetResult);

        True(source.TrySetResult());
        await dest.Task;
    }

    [Fact]
    public static async Task CanceledToken()
    {
        var source = new ValueTaskCompletionSource();
        var task = source.CreateTask(InfiniteTimeSpan, new(true)).AsTask();
        await ThrowsAsync<OperationCanceledException>(task);
    }

    [Fact]
    public static async Task LazyCompletion()
    {
        var source = new ValueTaskCompletionSource();
        var task = source.CreateTask(InfiniteTimeSpan, CancellationToken.None).AsTask();
        
        True(TrySetResult(source, new ManualResetCompletionSource.CustomCompletionData(string.Empty), dispatchInfo: null, out var resumable));
        True(resumable);
        Same(string.Empty, source.CompletionData);
        False(task.IsCompleted);

        NotifyConsumer(source);
        await task;
        source.Reset();
    }

    [Fact]
    public static async Task AttachContinuationToCompletedSource()
    {
        var source = new ValueTaskCompletionSource();
        True(source.TrySetResult());

        var task = new TaskCompletionSource();
        var awaiter = source.CreateTask(InfiniteTimeSpan, CancellationToken.None).GetAwaiter();
        awaiter.UnsafeOnCompleted(() =>
        {
            try
            {
                awaiter.GetResult();
                task.SetResult();
            }
            catch (Exception e)
            {
                task.SetException(e);
            }
        });

        await task.Task;
    }

    [Fact]
    public static async Task ImmediateTimeout()
    {
        var source = new ValueTaskCompletionSource();
        var task = source.CreateTask(TimeSpan.Zero, TestToken);
        True(task.IsCompleted);
        await ThrowsAsync<TimeoutException>(task.AsTask);
    }

    [Fact]
    public static void ThrowOnInvalidTimeout()
    {
        var source = new ValueTaskCompletionSource();
        Throws<ArgumentOutOfRangeException>(() => source.CreateTask(TimeSpan.MinValue, TestToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task CompleteWithSuppressedFlow(bool runContinuationsAsynchronously)
    {
        var source = new ValueTaskCompletionSource(runContinuationsAsynchronously);
        var task = source.CreateTask(InfiniteTimeSpan, TestToken);
        var local = new AsyncLocal<int>();
        var result = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        // subscribe with the captured synchronization context and execution context
        var consumer = new Thread(() =>
        {
            local.Value = 42;
            SynchronizationContext.SetSynchronizationContext(new PostingSynchronizationContext());
            task.ConfigureAwait(true).GetAwaiter().OnCompleted(() => result.SetResult(local.Value));
        });
        consumer.Start();
        consumer.Join();

        // the completer must remain in its own execution context with suppressed flow
        using (ExecutionContext.SuppressFlow())
        {
            True(source.TrySetResult());
            True(ExecutionContext.IsFlowSuppressed());
            Equal(0, local.Value);
        }

        Equal(42, await result.Task.WaitAsync(DefaultTimeout, TestToken));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public static async Task SubscribeToCompletedSource(bool runContinuationsAsynchronously, bool flowExecutionContext)
    {
        var source = new ValueTaskCompletionSource(runContinuationsAsynchronously);
        var task = source.CreateTask(InfiniteTimeSpan, TestToken);
        True(source.TrySetResult());

        // the awaiter subscribes without checking IsCompleted, as the builder does when it loses the race
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var continuation = () => result.SetResult(insideOnCompleted);
        var awaiter = task.GetAwaiter();
        insideOnCompleted = true;
        try
        {
            if (flowExecutionContext)
                awaiter.OnCompleted(continuation);
            else
                awaiter.UnsafeOnCompleted(continuation);
        }
        finally
        {
            insideOnCompleted = false;
        }

        // the continuation must not be invoked synchronously by OnCompleted
        False(await result.Task.WaitAsync(DefaultTimeout, TestToken));
        await task;
    }

    [Fact]
    public static async Task RestoreSynchronizationContextAfterInlineContinuation() => await Task.Run(async () =>
    {
        var source = new ValueTaskCompletionSource(runContinuationsAsynchronously: false);
        var task = source.CreateTask(InfiniteTimeSpan, TestToken);
        var invoked = false;

        // flows the execution context without capturing the scheduling context, so the continuation runs inline
        task.ConfigureAwait(false).GetAwaiter().OnCompleted(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
            invoked = true;
        });

        await Task.Run(() =>
        {
            Null(SynchronizationContext.Current);
            True(source.TrySetResult());
            True(invoked);

            // the continuation must not leak its synchronization context to the completer
            Null(SynchronizationContext.Current);
        }, TestToken);
    }, TestToken);

    [ThreadStatic]
    private static bool insideOnCompleted;

    [Fact]
    public static async Task DoubleSubscription()
    {
        var source = new ValueTaskCompletionSource();
        var task = source.CreateTask(InfiniteTimeSpan, TestToken);
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var awaiter = task.GetAwaiter();
        awaiter.UnsafeOnCompleted(result.SetResult);
        Throws<InvalidOperationException>(() => awaiter.UnsafeOnCompleted(Action.NoOp));

        // the source is still usable by the first consumer
        True(source.TrySetResult());
        await result.Task.WaitAsync(DefaultTimeout, TestToken);
        await task;
    }

    [Fact]
    public static async Task SubscribeToConsumedSource()
    {
        var source = new ValueTaskCompletionSource();
        var task = source.CreateTask(InfiniteTimeSpan, TestToken);
        True(source.TrySetResult());
        await task;

        Equal(ManualResetCompletionSourceStatus.Consumed, source.Status);
        Throws<InvalidOperationException>(() => task.GetAwaiter().UnsafeOnCompleted(Action.NoOp));
    }

    [Fact]
    public static async Task SubscribeWithInvalidToken()
    {
        var source = new ValueTaskCompletionSource();
        var staleTask = source.CreateTask(InfiniteTimeSpan, TestToken);
        True(source.TrySetResult());
        await staleTask;

        source.Reset();
        Throws<InvalidOperationException>(() => staleTask.GetAwaiter().UnsafeOnCompleted(Action.NoOp));

        var freshTask = source.CreateTask(InfiniteTimeSpan, TestToken);
        Throws<InvalidOperationException>(() => staleTask.GetAwaiter().UnsafeOnCompleted(Action.NoOp));

        True(source.TrySetResult());
        await freshTask;
    }

    [Fact]
    public static void RegressionIssue318()
    {
        var source = new TestCompletionSource();
        var callbackCalled = false;
        var awaiter = source.CreateTask(InfiniteTimeSpan, TestToken).GetAwaiter();
        awaiter.UnsafeOnCompleted(() => callbackCalled = true);

        True(TrySetResult(source, new ManualResetCompletionSource.CustomCompletionData(string.Empty),
            null,
            out var resumable));
        True(resumable);
        False(awaiter.IsCompleted);
        Equal(ManualResetCompletionSourceStatus.Activated, source.Status);
        Throws<InvalidOperationException>(awaiter.GetResult);
        False(callbackCalled);

        NotifyConsumer(source);
        True(callbackCalled);
        True(awaiter.IsCompleted);
        Equal(ManualResetCompletionSourceStatus.WaitForConsumption, source.Status);
        awaiter.GetResult();
        Equal(1, source.ConsumedCount);
        Equal(ManualResetCompletionSourceStatus.Consumed, source.Status);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "NotifyConsumer")]
    private static extern void NotifyConsumer(ManualResetCompletionSource source);
    
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TrySetResult")]
    private static extern bool TrySetResult<TOptions>(ValueTaskCompletionSource source,
        TOptions options,
        ExceptionDispatchInfo dispatchInfo,
        out bool resumable)
        where TOptions : ManualResetCompletionSource.ICompletionOptions, allows ref struct;
}

file sealed class TestCompletionSource() : ValueTaskCompletionSource(runContinuationsAsynchronously: false)
{
    public int ConsumedCount;

    protected override void AfterConsumed()
    {
        ConsumedCount += 1;
        base.AfterConsumed();
    }
}

file sealed class PostingSynchronizationContext : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object state)
        => ThreadPool.QueueUserWorkItem(static args => args.d(args.state), (d, state), preferLocal: false);
}