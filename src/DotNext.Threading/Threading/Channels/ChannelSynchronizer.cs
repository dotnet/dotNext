using System.Runtime.InteropServices;
using static System.Threading.Timeout;

namespace DotNext.Threading.Channels;

internal sealed class ChannelSynchronizer : QueuedSynchronizer
{
    private long count;
    private int activeWriters;
    private volatile bool completed;
    private Exception? completionException;

    internal ChannelSynchronizer(long initialCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(initialCount);

        count = initialCount;
    }

    internal bool IsCompleted => completed || IsDisposingOrDisposed;

    /// <summary>
    /// Wakes queued readers while <see cref="count"/> permits remain, then falls through to
    /// terminate any remaining waiters if the channel is completed with no active writers.
    /// </summary>
    private protected override void DrainWaitQueue(ref WaitQueueScope queue)
    {
        switch (count)
        {
            case > 0L:
                queue.SignalAll(new StateManager(ref count));
                if (count is 0L)
                    goto case 0L;
                break;
            case 0L:
                if (completed && activeWriters is 0)
                {
                    if (completionException is null)
                    {
                        queue.SignalAll(false);
                    }
                    else
                    {
                        queue.SignalAll(completionException);
                    }
                }

                break;
        }
    }

    /// <summary>
    /// Acquires a read permit asynchronously, or resolves immediately when no items remain
    /// and the channel is completed with no in-flight writes.
    /// </summary>
    internal ValueTask<bool> WaitToReadAsync(CancellationToken token)
    {
        var builder = BeginAcquisition(InfiniteTimeSpan, token);
        if (!builder.IsCompleted && !IsDisposingOrDisposed && count is 0L && completed && activeWriters is 0)
        {
            var error = completionException;
            builder.Dispose();
            return error is null ? ValueTask.FromResult(false) : ValueTask.FromException<bool>(error);
        }

        return EndAcquisition<ValueTask<bool>, TimeoutAndCancellationToken, WaitNode, StateManager>(ref builder, new(ref count));
    }

    /// <summary>
    /// Restores a read permit (for example, on read cancellation/failure or enumerator rollback)
    /// and resumes a queued reader if one is waiting.
    /// </summary>
    internal void Signal()
    {
        if (!IsDisposingOrDisposed)
        {
            var queue = CaptureWaitQueue();
            try
            {
                if (!IsDisposingOrDisposed)
                {
                    count = checked(count + 1L);
                    DrainWaitQueue(ref queue);
                }
            }
            finally
            {
                queue.Dispose();
            }
        }
    }

    /// <summary>
    /// Marks the start of a write operation unless the channel has been completed or disposed.
    /// </summary>
    internal bool TryBeginWrite()
    {
        if (IsDisposingOrDisposed)
            return false;

        using var queue = CaptureWaitQueue();
        if (completed || IsDisposingOrDisposed)
            return false;

        activeWriters++;
        return true;
    }

    /// <summary>
    /// Marks the end of a write operation, publishes a permit if <paramref name="committed"/> is
    /// <see langword="true"/>, and indicates whether pending completion should now finalize.
    /// </summary>
    internal void EndWrite(bool committed, out bool completeTask, out Exception? completionError)
    {
        if (IsDisposingOrDisposed)
        {
            completeTask = false;
            completionError = null;
            return;
        }

        var queue = CaptureWaitQueue();
        try
        {
            if (activeWriters > 0)
                activeWriters--;

            if (committed)
                count = checked(count + 1L);

            if (IsDisposingOrDisposed)
            {
                completeTask = false;
                completionError = null;
            }
            else
            {
                completeTask = completed && activeWriters is 0;
                completionError = completionException;
                DrainWaitQueue(ref queue);
            }
        }
        finally
        {
            queue.Dispose();
        }
    }

    /// <summary>
    /// Transitions the channel to completed state and drains waiting readers immediately unless
    /// an in-flight write is still active.
    /// </summary>
    internal bool TryComplete(Exception? error, out bool completeTask)
    {
        if (IsDisposingOrDisposed)
        {
            completeTask = false;
            return false;
        }

        var queue = CaptureWaitQueue();
        try
        {
            if (completed || IsDisposingOrDisposed)
            {
                completeTask = false;
                return false;
            }

            completed = true;
            completionException = error;
            completeTask = activeWriters is 0;
            if (completeTask)
                DrainWaitQueue(ref queue);

            return true;
        }
        finally
        {
            queue.Dispose();
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct StateManager(ref long counter) : ILockManager<WaitNode>
    {
        private readonly ref long counter = ref counter;

        bool ILockManager.IsLockAllowed => counter > 0L;

        void ILockManager.AcquireLock() => counter--;
    }
}
