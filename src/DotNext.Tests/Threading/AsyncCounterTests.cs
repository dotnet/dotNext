namespace DotNext.Threading;

[Collection(TestCollections.AsyncPrimitives)]
public sealed class AsyncCounterTests : Test
{
    [Fact]
    public static async Task SignalAndWait()
    {
        using (var counter = new AsyncCounter())
        {
            Equal(0, counter.Value);
            counter.Increment(2L);
            counter.Increment(0L);
            Equal(2, counter.Value);
            True(await counter.WaitAsync(TimeSpan.Zero, TestToken));
            True(await counter.WaitAsync(TimeSpan.Zero, TestToken));
            False(await counter.WaitAsync(TimeSpan.Zero, TestToken));
            Equal(0, counter.Value);
            False(counter.As<IAsyncEvent>().Reset());
        }
        using (IAsyncEvent counter = new AsyncCounter())
        {
            False(counter.IsSet);
            True(counter.Signal());
            True(counter.Signal());
            True(counter.IsSet);
            True(await counter.WaitAsync(TimeSpan.Zero, TestToken));
            True(await counter.WaitAsync(TimeSpan.Zero, TestToken));
            False(await counter.WaitAsync(TimeSpan.Zero, TestToken));
            False(counter.IsSet);
        }
    }

    [Fact]
    public static void InvalidDeltaValue()
    {
        using var counter = new AsyncCounter();

        Throws<ArgumentOutOfRangeException>(() => counter.Increment(-1L));
    }

    [Fact]
    public static void CounterOverflow()
    {
        using var counter = new AsyncCounter(initialValue: long.MaxValue);

        Throws<OverflowException>(counter.Increment);
    }

    [Fact]
    public static void DecrementSynchronously()
    {
        using (var counter = new AsyncCounter())
        {
            False(counter.TryDecrement());
            
            counter.Increment();
            True(counter.TryDecrement());
        }
    }

    [Fact]
    public static async Task DecrementTwice()
    {
        using var counter = new AsyncCounter(0);
        var task1 = counter.WaitAsync(TestToken).AsTask();
        var task2 = counter.WaitAsync(TestToken).AsTask();

        counter.Increment();
        var t = await Task.WhenAny(task1, task2);
        True(task1.IsCompleted ^ task2.IsCompleted);

        Equal(0L, counter.Value);
    }

    [Fact]
    public static void IncrementWithUpperBound()
    {
        const long maxValue = 2L;
        using var counter = new AsyncCounter();
        True(counter.TryIncrement(maxValue));
        True(counter.TryIncrement(maxValue));
        False(counter.TryIncrement(maxValue));
    }

    [Fact]
    public static async Task CanceledNodeDoesNotBlockWaiter()
    {
        using var counter = new AsyncCounter();
        using var cts = new CancellationTokenSource();

        var canceled = counter.WaitAsync(cts.Token);
        await cts.CancelAsync();
        True(canceled.IsCanceled);

        counter.Increment();
        Equal(1L, counter.Value);

        var waiter = counter.WaitAsync(TestToken).AsTask();
        False(waiter.IsCompleted);

        await ThrowsAnyAsync<OperationCanceledException>(canceled.AsTask);
        await waiter.WaitAsync(DefaultTimeout, TestToken);
        Equal(0L, counter.Value);
    }

    [Fact]
    public static void TryIncrementWhenDisposedThrows()
    {
        var counter = new AsyncCounter();
        counter.Dispose();

        Throws<ObjectDisposedException>(() => counter.TryIncrement(10L));
    }
}