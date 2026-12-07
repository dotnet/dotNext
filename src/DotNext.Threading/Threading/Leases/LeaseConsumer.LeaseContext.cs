using System.Runtime.ExceptionServices;
using static System.Threading.Timeout;

namespace DotNext.Threading.Leases;

using Tasks;

partial class LeaseConsumer
{
    /// <summary>
    /// Represents an execution context of <see cref="ExecuteAsync{TResult}(Func{LeaseContext, CancellationToken, Task{TResult}}, CancellationToken)"/>
    /// that allows the worker to trigger an immediate lease renewal and wait for its completion.
    /// </summary>
    public sealed class LeaseContext
    {
        private readonly System.Threading.Lock syncRoot = new();
        private readonly WaitSource source;
        private CancellationTokenSource? delaySource;
        private CancellationToken cancelToken;
        private short requestVersion;
        private RequestState state;

        internal LeaseContext() => source = new(this);

        internal bool BeginWait(CancellationToken timerToken, out CancellationToken delayToken)
        {
            CancellationTokenSource? staleSource = null;
            try
            {
                lock (syncRoot)
                {
                    if (state is RequestState.Pending)
                    {
                        delayToken = CancellationToken.None;
                        return false;
                    }

                    if (delaySource is { IsCancellationRequested: true })
                    {
                        staleSource = delaySource;
                        delaySource = null;
                    }

                    delaySource ??= CancellationTokenSource.CreateLinkedTokenSource(timerToken);
                    delayToken = delaySource.Token;
                }
            }
            finally
            {
                staleSource?.Dispose();
            }

            return true;
        }

        internal void EndWait()
        {
            CancellationTokenSource? delayCts = null;
            lock (syncRoot)
            {
                if (delaySource is { IsCancellationRequested: true })
                {
                    delayCts = delaySource;
                    delaySource = null;
                }
            }

            delayCts?.Dispose();
        }

        internal void BeginRenewal()
        {
            lock (syncRoot)
            {
                if (state is RequestState.Pending)
                    state = RequestState.Active;
            }
        }

        internal void EndRenewal()
        {
            short version;
            lock (syncRoot)
            {
                if (state is not RequestState.Active)
                    return;

                state = RequestState.Completed;
                version = requestVersion;
            }

            source.TrySetResult(new ManualResetCompletionSource.ExpectedToken(version));
        }

        internal void Cancel(CancellationToken token)
        {
            WaitSource? target;
            CancellationTokenSource? delayCts;
            short version;
            CancellationToken reason;
            lock (syncRoot)
            {
                if (cancelToken.IsCancellationRequested)
                    return;

                cancelToken = reason = token.IsCancellationRequested ? token : new(canceled: true);
                delayCts = delaySource;
                delaySource = null;

                if (state is RequestState.Pending or RequestState.Active)
                {
                    state = RequestState.Completed;
                    target = source;
                    version = requestVersion;
                }
                else
                {
                    target = null;
                    version = 0;
                }
            }

            delayCts?.Dispose();
            target?.TrySetCanceled(new ManualResetCompletionSource.ExpectedToken(version), reason);
        }

        private void ReleaseSource(WaitSource target)
        {
            target.Reset();
            lock (syncRoot)
            {
                state = RequestState.None;
            }
        }

        /// <summary>
        /// Triggers an immediate lease renewal and waits for its completion.
        /// </summary>
        /// <remarks>
        /// Concurrent calls to this method are not supported; only one renewal request can be awaited at a time.
        /// </remarks>
        /// <param name="token">The token that can be used to cancel waiting for the renewal.</param>
        /// <returns>The task representing the asynchronous renewal operation.</returns>
        /// <exception cref="InvalidOperationException">Another renewal request is already in progress.</exception>
        /// <exception cref="OperationCanceledException">The renewal failed, the execution completed, or <paramref name="token"/> was canceled.</exception>
        public ValueTask RenewAsync(CancellationToken token = default)
        {
            if (token.IsCancellationRequested)
                return ValueTask.FromCanceled(token);

            lock (syncRoot)
            {
                if (cancelToken.IsCancellationRequested)
                    return ValueTask.FromCanceled(cancelToken);

                if (state is not RequestState.None)
                    return ValueTask.FromException(ExceptionDispatchInfo.SetCurrentStackTrace(new InvalidOperationException()));

                delaySource?.Cancel(throwOnFirstException: false);
                state = RequestState.Pending;
                requestVersion = source.CurrentVersion;
            }

            return source.CreateTask(InfiniteTimeSpan, token);
        }

        private enum RequestState : byte
        {
            None = 0,
            Pending,
            Active,
            Completed,
        }

        private sealed class WaitSource(LeaseContext owner) : ValueTaskCompletionSource
        {
            protected override void AfterConsumed()
                => owner.ReleaseSource(this);
        }
    }
}