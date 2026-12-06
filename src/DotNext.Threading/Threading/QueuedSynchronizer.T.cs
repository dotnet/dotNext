using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace DotNext.Threading;

using Patterns;

/// <summary>
/// Provides low-level infrastructure for writing custom synchronization primitives.
/// </summary>
/// <typeparam name="TContext">The context to be associated with each suspended caller.</typeparam>
public abstract class QueuedSynchronizer<TContext> : QueuedSynchronizer
{
    private new sealed class WaitNode :
        QueuedSynchronizer.WaitNode,
        IWaitNodeFeature<TContext>
    {
        internal TContext? Context;

        protected override void CleanUp()
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<TContext>())
                Context = default;

            base.CleanUp();
        }

        TContext IWaitNodeFeature<TContext>.Feature => Context!;
    }

    private readonly bool fair;

    /// <summary>
    /// Initializes a new synchronization primitive.
    /// </summary>
    protected QueuedSynchronizer() => fair = true;

    /// <summary>
    /// Tests whether the lock acquisition can be done successfully before calling <see cref="AcquireCore(TContext)"/>.
    /// </summary>
    /// <param name="context">The context associated with the suspended caller or supplied externally.</param>
    /// <returns><see langword="true"/> if acquisition is allowed; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="Exception">A custom exception is thrown.</exception>
    protected abstract bool CanAcquire(TContext context);

    /// <summary>
    /// Returns an optional exception if <see cref="CanAcquire"/> returns <see langword="false"/>.
    /// </summary>
    /// <param name="context">The acquisition context.</param>
    /// <returns>The exception; or <see langword="null"/>.</returns>
    protected virtual ExceptionFactory? GetAcquisitionException(TContext context) => null;

    /// <summary>
    /// Modifies the internal state according to acquisition semantics.
    /// </summary>
    /// <remarks>
    /// By default, this method does nothing.
    /// </remarks>
    /// <param name="context">The context associated with the suspended caller or supplied externally.</param>
    protected virtual void AcquireCore(TContext context)
    {
    }

    /// <summary>
    /// Modifies the internal state according to release semantics.
    /// </summary>
    /// <remarks>
    /// This method is called by <see cref="Release(TContext)"/> method.
    /// </remarks>
    /// <param name="context">The context associated with the suspended caller or supplied externally.</param>
    protected virtual void ReleaseCore(TContext context)
    {
    }

    /// <summary>
    /// Gets or initializes a value indicating whether the suspended callers are resumed in FIFO order.
    /// </summary>
    /// <remarks>
    /// If <see langword="true"/>, the release stops at the first suspended caller that cannot acquire
    /// the synchronization primitive. Otherwise, all suspended callers in the queue are examined on every release,
    /// which costs O(n) per release.
    /// </remarks>
    /// <value>The default value is <see langword="true"/>.</value>
    protected bool IsFair
    {
        get => fair;
        init => fair = value;
    }

    private protected sealed override void DrainWaitQueue(ref WaitQueueScope queue)
    {
        for (; !queue.IsEndOfQueue<WaitNode, TContext>(out var context); queue.Advance())
        {
            switch (CanAcquire(context))
            {
                case false when GetAcquisitionException(context) is { } factory:
                    queue.SignalCurrent(factory.CreateException());
                    goto default;
                case false when fair:
                    return;
                case true when queue.SignalCurrent():
                    AcquireCore(context);
                    goto default;
                default:
                    // includes 'false' for the unfair queue: skip the caller and examine the next one
                    continue;
            }
        }
    }

    private protected sealed override bool IsReadyToDispose => IsEmptyQueue;

    /// <summary>
    /// Implements release semantics: attempts to resume the suspended callers.
    /// </summary>
    /// <remarks>
    /// This method doesn't invoke <see cref="ReleaseCore(TContext)"/> method and trying to resume
    /// suspended callers.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    protected void Release()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        var queue = CaptureWaitQueue();
        try
        {
            DrainWaitQueue(ref queue);

            if (IsDisposing && IsReadyToDispose)
                Dispose(true);
        }
        finally
        {
            queue.Dispose();
        }
    }

    /// <summary>
    /// Implements release semantics: attempts to resume the suspended callers.
    /// </summary>
    /// <remarks>
    /// This method invokes <se cref="ReleaseCore(TContext)"/> to modify the internal state
    /// before resuming all suspended callers.
    /// </remarks>
    /// <param name="context">The argument to be passed to <see cref="ReleaseCore(TContext)"/>.</param>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    protected void Release(TContext context)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        var queue = CaptureWaitQueue();
        try
        {
            ReleaseCore(context);
            DrainWaitQueue(ref queue);

            if (IsDisposing && IsReadyToDispose)
                Dispose(true);
        }
        finally
        {
            queue.Dispose();
        }
    }

    /// <summary>
    /// Implements acquire semantics: attempts to move this object to acquired state synchronously.
    /// </summary>
    /// <remarks>
    /// This method invokes <see cref="CanAcquire(TContext)"/>, and if it returns <see langword="true"/>,
    /// invokes <see cref="AcquireCore(TContext)"/> to modify the internal state.
    /// </remarks>
    /// <param name="context">The context to be passed to <see cref="CanAcquire(TContext)"/>.</param>
    /// <returns><see langword="true"/> if this primitive is in acquired state; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    protected bool TryAcquire(TContext context)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        using (CaptureWaitQueue())
        {
            return TryAcquireCore(context);
        }
    }

    /// <summary>
    /// Implements acquire semantics: attempts to move this object to acquired state asynchronously.
    /// </summary>
    /// <param name="context">The context to be passed to <see cref="CanAcquire(TContext)"/>.</param>
    /// <param name="timeout">The time to wait for the acquisition.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns><see langword="true"/> if acquisition is successful; <see langword="false"/> if timeout occurred.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    protected ValueTask<bool> TryAcquireAsync(TContext context, TimeSpan timeout, CancellationToken token)
    {
        var builder = BeginAcquisition(timeout, token);
        return AcquireAsync<ValueTask<bool>, TimeoutAndCancellationToken>(context, ref builder);
    }

    /// <summary>
    /// Implements acquire semantics: attempts to move this object to acquired state asynchronously.
    /// </summary>
    /// <param name="context">The context to be passed to <see cref="CanAcquire(TContext)"/>.</param>
    /// <param name="timeout">The time to wait for the acquisition.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns><see langword="true"/> if acquisition is successful; <see langword="false"/> if timeout occurred.</returns>
    /// <exception cref="TimeoutException">The operation cannot be completed within the specified amount of time.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    protected ValueTask AcquireAsync(TContext context, TimeSpan timeout, CancellationToken token)
    {
        var builder = BeginAcquisition(timeout, token);
        return AcquireAsync<ValueTask, TimeoutAndCancellationToken>(context, ref builder);
    }

    /// <summary>
    /// Implements acquire semantics: attempts to move this object to acquired state asynchronously.
    /// </summary>
    /// <param name="context">The context to be passed to <see cref="CanAcquire(TContext)"/>.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous execution of this method.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    protected ValueTask AcquireAsync(TContext context, CancellationToken token)
    {
        var builder = BeginAcquisition(token);
        return AcquireAsync<ValueTask, CancellationTokenOnly>(context, ref builder);
    }

    private T AcquireAsync<T, TBuilder>(TContext context, ref TBuilder builder)
        where T : struct, IEquatable<T>
        where TBuilder : struct, ITaskBuilder<T>, allows ref struct
    {
        try
        {
            bool acquired;
            if (builder.IsCompleted)
            {
                // nothing to do
            }
            else if (IsDisposingOrDisposed)
            {
                builder.CompleteAsDisposed(GetType().Name);
            }
            else if (!(acquired = TryAcquireCore(context)) && GetAcquisitionException(context) is { } factory)
            {
                factory.As<ITaskBuilderConsumer>().Complete(ref builder);
            }
            else if (Acquire<T, TBuilder, WaitNode>(ref builder, acquired) is { } node)
            {
                node.Context = context;
            }

            return builder.Build();
        }
        finally
        {
            builder.Dispose();
        }
    }

    private bool TryAcquireCore(TContext context)
    {
        var acquired = (!fair || IsEmptyQueue) && CanAcquire(context);
        if (acquired)
        {
            AcquireCore(context);
        }

        return acquired;
    }
    
    private interface ITaskBuilderConsumer
    {
        void Complete<TBuilder>(ref TBuilder builder)
            where TBuilder : struct, ITaskBuilder, allows ref struct;
    }
    
    /// <summary>
    /// Represents the exception factory.
    /// </summary>
    protected abstract class ExceptionFactory : ITaskBuilderConsumer
    {
        private protected ExceptionFactory()
        {
        }

        void ITaskBuilderConsumer.Complete<TBuilder>(ref TBuilder builder)
            => Debug.Fail("Must not be called.");

        internal abstract Exception CreateException();

        /// <summary>
        /// Gets a factory for the specified exception type.
        /// </summary>
        /// <typeparam name="TException">The type of the provided exception.</typeparam>
        /// <returns>The exception factory.</returns>
        public static ExceptionFactory Of<TException>()
            where TException : Exception, new()
            => ExceptionFactory<TException>.Instance;
    }

    private sealed class ExceptionFactory<TException> : ExceptionFactory, ISingleton<ExceptionFactory<TException>>, ITaskBuilderConsumer
        where TException : Exception, new()
    {
        public static ExceptionFactory<TException> Instance { get; } = new();
        
        private ExceptionFactory()
        {
            
        }

        void ITaskBuilderConsumer.Complete<TBuilder>(ref TBuilder builder)
            => builder.Complete<DefaultExceptionFactory<TException>>();

        internal override TException CreateException() => new();
    }
}