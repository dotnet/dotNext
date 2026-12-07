namespace DotNext.Threading.Leases;

using Tasks;

partial class LeaseConsumer
{
    private static async Task<TResult> WaitAndUnwrapWorkerAsync<TResult>(
        Task<TResult> task,
        Exception? exception,
        LinkedCancellationTokenSource? cts,
        CancellationToken leaseToken)
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (Exception e) when (exception is not null)
        {
            throw new AggregateException(exception, e);
        }
        catch (OperationCanceledException e) when (e.CancellationToken == leaseToken ||
                                                   e.CancellationToken == cts?.Token && cts.CancellationOrigin == leaseToken)
        {
            throw new TimeoutException(ExceptionMessages.LeaseExpired, e);
        }
        catch (OperationCanceledException e) when (cts is not null)
        {
            throw new OperationCanceledException(e.Message, e, cts.CancellationOrigin);
        }
        finally
        {
            cts?.Dispose();
        }
    }

    private sealed class DelayCompletionSource : ValueTaskCompletionSource<bool>
    {
        private DelayCompletionSource()
        {
        }

        public static DelayCompletionSource CreateLinkedCompletionSource(Task task)
        {
            var source = new DelayCompletionSource();
            task.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(source.SetCompleted);
            return source;
        }

        protected override Result<bool> GetTimeoutResult() => false;

        protected override void AfterConsumed() => Reset();

        private void SetCompleted() => TrySetResult(true);
    }
}