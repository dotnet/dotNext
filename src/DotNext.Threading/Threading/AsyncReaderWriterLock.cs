using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace DotNext.Threading;

using Tasks;

/// <summary>
/// Represents asynchronous version of <see cref="ReaderWriterLockSlim"/>.
/// </summary>
/// <remarks>
/// This lock doesn't support recursion.
/// </remarks>
[DebuggerDisplay($"Readers = {{{nameof(CurrentReadCount)}}}, WriteLockHeld = {{{nameof(IsWriteLockHeld)}}}")]
public partial class AsyncReaderWriterLock : QueuedSynchronizer, IAsyncDisposable
{
    private State state;
    private ThreadLocal<bool>? lockOwnerState;

    /// <summary>
    /// Initializes a new reader/writer lock.
    /// </summary>
    public AsyncReaderWriterLock() => state = new();

    private bool IsLockHeldByCurrentThread
    {
        get => lockOwnerState?.Value ?? false;
        set
        {
            if (value && lockOwnerState is null)
                InitializeLockOwner(ref lockOwnerState);

            lockOwnerState?.Value = value;

            static void InitializeLockOwner([NotNull] ref ThreadLocal<bool>? lockOwnerState)
            {
                var newState = new ThreadLocal<bool>();
                if (Interlocked.CompareExchange(ref lockOwnerState, newState, null) is not null)
                    newState.Dispose();
            }
        }
    }

    private bool Signal(ref WaitQueueScope queue, bool isWriteLock) => isWriteLock
        ? queue.SignalCurrent<WriteLockManager>(new(ref state))
        : queue.SignalCurrent<ReadLockManager>(new(ref state));

    private protected sealed override void DrainWaitQueue(ref WaitQueueScope queue)
    {
        while (!queue.IsEndOfQueue<WaitNode, bool>(out var isWriteLock) && Signal(ref queue, isWriteLock))
        {
            queue.Advance();
        }
    }

    /// <summary>
    /// Gets the total number of unique readers.
    /// </summary>
    public long CurrentReadCount => state.ReadLocks;

    /// <summary>
    /// Gets a value that indicates whether the read lock taken.
    /// </summary>
    public bool IsReadLockHeld => CurrentReadCount is not 0L;

    /// <summary>
    /// Gets a value that indicates whether the write lock taken.
    /// </summary>
    public bool IsWriteLockHeld => state.IsWriteLockHeld;

    /// <inheritdoc cref="OptimisticRead()"/>
    [Obsolete("Use OptimisticRead() instead.")]
    public LockStamp TryOptimisticRead()
        => OptimisticRead();

    /// <summary>
    /// Returns a stamp that can be validated later.
    /// </summary>
    /// <returns>Optimistic read stamp.</returns>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    public LockStamp OptimisticRead()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        return state.Stamp;
    }

    /// <summary>
    /// Returns <see langword="true"/> if the lock has not been exclusively acquired since issuance of the given stamp.
    /// </summary>
    /// <param name="stamp">A stamp to check.</param>
    /// <returns><see langword="true"/> if the lock has not been exclusively acquired since issuance of the given stamp; else <see langword="false"/>.</returns>
    public bool Validate(LockStamp stamp) => state.Validate(stamp);

    /// <summary>
    /// Tries to obtain reader lock synchronously without blocking caller thread.
    /// </summary>
    /// <remarks>
    /// This method doesn't set thread ownership for this lock. Use <see cref="TryEnterReadLock(TimeSpan, CancellationToken)"/>
    /// with <see cref="TimeSpan.Zero"/> argument instead.
    /// </remarks>
    /// <returns><see langword="true"/> if lock is taken successfully; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    public bool TryEnterReadLock()
    {
        ObjectDisposedException.ThrowIf(IsDisposingOrDisposed, this);
        TryAcquire(new ReadLockManager(ref state), out var lockTaken).Dispose();
        return lockTaken;
    }

    /// <summary>
    /// Tries to obtain reader lock synchronously.
    /// </summary>
    /// <remarks>
    /// Do not release the lock acquired by this method in another thread.
    /// </remarks>
    /// <param name="timeout">The time to wait.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns><see langword="true"/> if reader lock is acquired in timely manner; <see langword="false"/> if timed out or canceled.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is negative.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="LockRecursionException">The lock is already acquired by the current thread.</exception>
    public bool TryEnterReadLock(TimeSpan timeout, CancellationToken token = default)
        => TryEnter<ReadLockManager>(new(ref state), timeout, token);

    private bool TryEnter<TLockManager>(TLockManager manager, TimeSpan timeout, CancellationToken token)
        where TLockManager : struct, ILockManager<WaitNode>, allows ref struct
    {
        ObjectDisposedException.ThrowIf(IsDisposingOrDisposed, this);

        if (IsLockHeldByCurrentThread)
            throw new LockRecursionException();

        bool result;
        try
        {
            var builder = BeginAcquisition(timeout, token);
            result = EndAcquisition<ValueTask<bool>, TimeoutAndCancellationToken, WaitNode, TLockManager>(ref builder, manager)
                .Wait();
        }
        catch (OperationCanceledException e) when (e.CancellationToken == token)
        {
            result = false;
        }

        if (result)
            IsLockHeldByCurrentThread = true;

        return result;
    }

    /// <summary>
    /// Tries to enter the lock in read mode asynchronously, with an optional time-out.
    /// </summary>
    /// <param name="timeout">The interval to wait for the lock.</param>
    /// <param name="token">The token that can be used to abort lock acquisition.</param>
    /// <returns><see langword="true"/> if the caller entered read mode; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Time-out value is negative.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="PendingTaskInterruptedException">The operation has been interrupted manually.</exception>
    public ValueTask<bool> TryEnterReadLockAsync(TimeSpan timeout, CancellationToken token = default)
    {
        var builder = BeginAcquisition(timeout, token);
        return EndAcquisition<ValueTask<bool>, TimeoutAndCancellationToken, WaitNode, ReadLockManager>(ref builder, new(ref state));
    }

    /// <summary>
    /// Enters the lock in read mode asynchronously.
    /// </summary>
    /// <param name="timeout">The interval to wait for the lock.</param>
    /// <param name="token">The token that can be used to abort lock acquisition.</param>
    /// <returns>The task representing asynchronous result.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Time-out value is negative.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="TimeoutException">The lock cannot be acquired during the specified amount of time.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="PendingTaskInterruptedException">The operation has been interrupted manually.</exception>
    public ValueTask EnterReadLockAsync(TimeSpan timeout, CancellationToken token = default)
    {
        var builder = BeginAcquisition(timeout, token);
        return EndAcquisition<ValueTask, TimeoutAndCancellationToken, WaitNode, ReadLockManager>(ref builder, new(ref state));
    }

    /// <summary>
    /// Enters the lock in read mode asynchronously.
    /// </summary>
    /// <param name="token">The token that can be used to abort lock acquisition.</param>
    /// <returns>The task representing acquisition operation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Time-out value is negative.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="PendingTaskInterruptedException">The operation has been interrupted manually.</exception>
    public ValueTask EnterReadLockAsync(CancellationToken token = default)
    {
        var builder = BeginAcquisition(token);
        return EndAcquisition<ValueTask, CancellationTokenOnly, WaitNode, ReadLockManager>(ref builder, new(ref state));
    }

    /// <summary>
    /// Attempts to acquire write lock without blocking.
    /// </summary>
    /// <remarks>
    /// This method doesn't set thread ownership for this lock.
    /// </remarks>
    /// <param name="stamp">The stamp of the read lock.</param>
    /// <returns><see langword="true"/> if lock is acquired successfully; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    public bool TryEnterWriteLock(LockStamp stamp)
    {
        ObjectDisposedException.ThrowIf(IsDisposingOrDisposed, this);

        TryAcquire(new ProtectedWriteLockManager(ref state, stamp), out var acquired).Dispose();
        return acquired;
    }

    /// <summary>
    /// Attempts to obtain writer lock synchronously without blocking caller thread.
    /// </summary>
    /// <remarks>
    /// This method doesn't set thread ownership for this lock. Use <see cref="TryEnterWriteLock(TimeSpan, CancellationToken)"/>
    /// with <see cref="TimeSpan.Zero"/> argument instead.
    /// </remarks>
    /// <returns><see langword="true"/> if lock is taken successfully; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    public bool TryEnterWriteLock()
    {
        ObjectDisposedException.ThrowIf(IsDisposingOrDisposed, this);
        TryAcquire(new WriteLockManager(ref state), out var lockTaken).Dispose();
        return lockTaken;
    }

    /// <summary>
    /// Tries to obtain writer lock synchronously.
    /// </summary>
    /// <remarks>
    /// Do not release the lock acquired by this method in another thread.
    /// </remarks>
    /// <param name="timeout">The time to wait.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns><see langword="true"/> if writer lock is acquired in timely manner; <see langword="false"/> if timed out or canceled.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is negative.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="LockRecursionException">The lock is already acquired by the current thread.</exception>
    public bool TryEnterWriteLock(TimeSpan timeout, CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposingOrDisposed, this);
        return TryEnter<WriteLockManager>(new(ref state), timeout, token);
    }

    /// <summary>
    /// Tries to enter the lock in write mode asynchronously, with an optional time-out.
    /// </summary>
    /// <param name="timeout">The interval to wait for the lock.</param>
    /// <param name="token">The token that can be used to abort lock acquisition.</param>
    /// <returns><see langword="true"/> if the caller entered write mode; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Time-out value is negative.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="PendingTaskInterruptedException">The operation has been interrupted manually.</exception>
    public ValueTask<bool> TryEnterWriteLockAsync(TimeSpan timeout, CancellationToken token = default)
    {
        var builder = BeginAcquisition(timeout, token);
        return EndAcquisition<ValueTask<bool>, TimeoutAndCancellationToken, WaitNode, WriteLockManager>(ref builder, new(ref state));
    }

    /// <summary>
    /// Enters the lock in write mode asynchronously.
    /// </summary>
    /// <param name="token">The token that can be used to abort lock acquisition.</param>
    /// <returns>The task representing lock acquisition operation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Time-out value is negative.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="PendingTaskInterruptedException">The operation has been interrupted manually.</exception>
    public ValueTask EnterWriteLockAsync(CancellationToken token = default)
    {
        var builder = BeginAcquisition(token);
        return EndAcquisition<ValueTask, CancellationTokenOnly, WaitNode, WriteLockManager>(ref builder, new(ref state));
    }

    /// <summary>
    /// Enters the lock in write mode asynchronously.
    /// </summary>
    /// <param name="timeout">The interval to wait for the lock.</param>
    /// <param name="token">The token that can be used to abort lock acquisition.</param>
    /// <returns>The task representing lock acquisition operation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Time-out value is negative.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="TimeoutException">The lock cannot be acquired during the specified amount of time.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="PendingTaskInterruptedException">The operation has been interrupted manually.</exception>
    public ValueTask EnterWriteLockAsync(TimeSpan timeout, CancellationToken token = default)
    {
        var builder = BeginAcquisition(timeout, token);
        return EndAcquisition<ValueTask, TimeoutAndCancellationToken, WaitNode, WriteLockManager>(ref builder, new(ref state));
    }

    /// <summary>
    /// Tries to upgrade the read lock to the write lock synchronously without blocking of the caller.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When this method is called, the reader lock is released, and the caller goes to the end of the queue for the writer lock.
    /// Thus, other callers might write to the resource before the caller that requested the upgrade is granted the writer lock.
    /// If this method returns <see langword="false"/>, it doesn't reacquire the reader lock.
    /// </para>
    /// </remarks>
    /// <example>
    /// See example for <see cref="UpgradeToWriteLockAsync(CancellationToken)"/>
    /// </example>
    /// <returns><see langword="true"/> if lock is taken successfully; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="SynchronizationLockException">The caller wasn't acquire the reader lock.</exception>
    public bool TryUpgradeToWriteLock()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        bool upgraded;
        var queue = CaptureWaitQueue();
        try
        {
            if (state.HasNoReadLocks)
                throw new SynchronizationLockException();

            upgraded = TryUpgradeToWriteLock(ref queue);
        }
        finally
        {
            queue.Dispose();
        }

        return upgraded;
    }

    private bool TryUpgradeToWriteLock(ref WaitQueueScope queue)
    {
        Debug.Assert(state.ReadLocks > 0L);

        state.ExitReadLock();

        DrainWaitQueue(ref queue);
        var acquired = state.IsWriteLockAllowed();
        if (acquired)
        {
            state.AcquireWriteLock();
        }
        else
        {
            // Read lock is lost, erase information about the ownership
            IsLockHeldByCurrentThread = false;
        }

        return acquired;
    }

    private T UpgradeToWriteLockAsync<T, TBuilder>(ref TBuilder builder)
        where T : struct, IEquatable<T>
        where TBuilder : struct, ITaskBuilder<T>, IWaitQueueProvider, allows ref struct
    {
        var queue = default(WaitQueueScope);
        try
        {
            if (builder.IsCompleted)
            {
                // nothing to do
            }
            else if (IsDisposingOrDisposed)
            {
                if (IsDisposing && !state.HasNoReadLocks)
                {
                    queue = builder.CaptureWaitQueue();
                    state.ExitReadLock();
                    IsLockHeldByCurrentThread = false;
                    DrainWaitQueue(ref queue);

                    if (IsReadyToDispose)
                        Dispose(true);
                }

                builder.CompleteAsDisposed(GetType().Name);
            }
            else if (state.HasNoReadLocks)
            {
                builder.Complete<DefaultExceptionFactory<SynchronizationLockException>>();
            }
            else
            {
                queue = builder.CaptureWaitQueue();
                if (Acquire<T, TBuilder, WaitNode>(ref builder, TryUpgradeToWriteLock(ref queue)) is { } node)
                    WriteLockManager.Initialize(node);
            }

            return builder.Build();
        }
        finally
        {
            builder.Dispose();
            queue.ResumeSuspendedCallers();
        }
    }

    /// <summary>
    /// Tries to upgrade the read lock to the write lock asynchronously.
    /// </summary>
    /// <remarks>
    /// When this method is called, the reader lock is released, and the caller goes to the end of the queue for the writer lock.
    /// Thus, other callers might write to the resource before the caller that requested the upgrade is granted the writer lock.
    /// If this method fails or returns <see langword="false"/>, it doesn't reacquire the reader lock.
    /// </remarks>
    /// <example>
    /// See example for <see cref="UpgradeToWriteLockAsync(CancellationToken)"/>
    /// </example>
    /// <param name="timeout">The interval to wait for the lock.</param>
    /// <param name="token">The token that can be used to abort lock acquisition.</param>
    /// <returns><see langword="true"/> if the caller entered upgradeable mode; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Time-out value is negative.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="PendingTaskInterruptedException">The operation has been interrupted manually.</exception>
    /// <exception cref="SynchronizationLockException">The caller wasn't acquire the reader lock.</exception>
    public ValueTask<bool> TryUpgradeToWriteLockAsync(TimeSpan timeout, CancellationToken token = default)
    {
        var builder = BeginAcquisition(timeout, token);
        return UpgradeToWriteLockAsync<ValueTask<bool>, TimeoutAndCancellationToken>(ref builder);
    }

    /// <summary>
    /// Upgrades the read lock to the write lock asynchronously.
    /// </summary>
    /// <remarks>
    /// When this method is called, the reader lock is released, and the caller goes to the end of the queue for the writer lock.
    /// Thus, other callers might write to the resource before the caller that requested the upgrade is granted the writer lock.
    /// If this method fails, it doesn't reacquire the reader lock.
    /// </remarks>
    /// <example>
    /// The recommended pattern for upgrade is the following:
    /// <code>
    /// AsyncReaderWriterLock rwl;
    /// var lockTaken = false;
    /// await rwl.EnterReadLockAsync(token);
    /// lockTaken = true;
    /// try
    /// {
    ///   // do read-only stuff ...
    ///   // now upgrade the lock
    ///   lockTaken = false;
    ///   await rwl.UpgradeToWriteLockAsync(token);
    ///   lockTaken = true;
    ///   try
    ///   {
    ///     // do write
    ///   }
    ///   finally
    ///   {
    ///     rwl.DowngradeFromWriteLock();
    ///   }
    /// }
    /// finally
    /// {
    ///   if (lockTaken)
    ///     rwl.Release();
    /// }
    /// </code>
    /// <c>lockTaken</c> is needed here because <see cref="UpgradeToWriteLockAsync(CancellationToken)"/> could throw, but
    /// it always releases the reader lock. In that case, <c>finally</c> block should not release the reader lock twice.
    /// </example>
    /// <param name="token">The token that can be used to abort lock acquisition.</param>
    /// <returns>The task representing lock acquisition operation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Time-out value is negative.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="PendingTaskInterruptedException">The operation has been interrupted manually.</exception>
    /// <exception cref="SynchronizationLockException">The caller wasn't acquire the reader lock.</exception>
    public ValueTask UpgradeToWriteLockAsync(CancellationToken token = default)
    {
        var builder = BeginAcquisition(token);
        return UpgradeToWriteLockAsync<ValueTask, CancellationTokenOnly>(ref builder);
    }

    /// <summary>
    /// Upgrades the read lock to the write lock asynchronously.
    /// </summary>
    /// <remarks>
    /// When this method is called, the reader lock is released, and the caller goes to the end of the queue for the writer lock.
    /// Thus, other callers might write to the resource before the caller that requested the upgrade is granted the writer lock.
    /// If this method fails, it doesn't reacquire the reader lock.
    /// </remarks>
    /// <example>
    /// See example for <see cref="UpgradeToWriteLockAsync(CancellationToken)"/>
    /// </example>
    /// <param name="timeout">The interval to wait for the lock.</param>
    /// <param name="token">The token that can be used to abort lock acquisition.</param>
    /// <returns>The task representing lock acquisition operation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Time-out value is negative.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="TimeoutException">The lock cannot be acquired during the specified amount of time.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="PendingTaskInterruptedException">The operation has been interrupted manually.</exception>
    /// <exception cref="SynchronizationLockException">The caller wasn't acquire the reader lock.</exception>
    public ValueTask UpgradeToWriteLockAsync(TimeSpan timeout, CancellationToken token = default)
    {
        var builder = BeginAcquisition(timeout, token);
        return UpgradeToWriteLockAsync<ValueTask, TimeoutAndCancellationToken>(ref builder);
    }

    /// <summary>
    /// Interrupts all pending callers in the queue and acquires write lock.
    /// </summary>
    /// <param name="reason">The reason for lock steal.</param>
    /// <param name="timeout">The interval to wait for the lock.</param>
    /// <param name="token">The token that can be used to abort lock acquisition.</param>
    /// <returns><see langword="true"/> if the caller entered write mode; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Time-out value is negative.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <seealso cref="PendingTaskInterruptedException"/>
    public ValueTask<bool> TryStealWriteLockAsync(object? reason, TimeSpan timeout, CancellationToken token = default)
    {
        var e = PendingTaskInterruptedException.CreateAndFillStackTrace(reason);
        var builder = BeginAcquisition(timeout, token);
        return EndAcquisition<ValueTask<bool>, TimeoutAndCancellationToken, WaitNode, WriteLockManager>(e, ref builder, new(ref state));
    }

    /// <summary>
    /// Interrupts all pending callers in the queue and acquires write lock.
    /// </summary>
    /// <param name="reason">The reason for lock steal.</param>
    /// <param name="timeout">The interval to wait for the lock.</param>
    /// <param name="token">The token that can be used to abort lock acquisition.</param>
    /// <returns>The task representing lock acquisition operation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Time-out value is negative.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="TimeoutException">The lock cannot be acquired during the specified amount of time.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <seealso cref="PendingTaskInterruptedException"/>
    public ValueTask StealWriteLockAsync(object? reason, TimeSpan timeout, CancellationToken token = default)
    {
        var e = PendingTaskInterruptedException.CreateAndFillStackTrace(reason);
        var builder = BeginAcquisition(timeout, token);
        return EndAcquisition<ValueTask, TimeoutAndCancellationToken, WaitNode, WriteLockManager>(e, ref builder, new(ref state));
    }

    /// <summary>
    /// Interrupts all pending callers in the queue and acquires write lock.
    /// </summary>
    /// <param name="reason">The reason for lock steal.</param>
    /// <param name="token">The token that can be used to abort lock acquisition.</param>
    /// <returns>The task representing lock acquisition operation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Time-out value is negative.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <seealso cref="PendingTaskInterruptedException"/>
    public ValueTask StealWriteLockAsync(object? reason = null, CancellationToken token = default)
    {
        var e = PendingTaskInterruptedException.CreateAndFillStackTrace(reason);
        var builder = BeginAcquisition(token);
        return EndAcquisition<ValueTask, CancellationTokenOnly, WaitNode, WriteLockManager>(e, ref builder, new(ref state));
    }

    /// <summary>
    /// Exits previously acquired mode.
    /// </summary>
    /// <remarks>
    /// Exiting from the lock is synchronous non-blocking operation.
    /// Lock acquisition is an asynchronous operation.
    /// </remarks>
    /// <exception cref="SynchronizationLockException">The caller has not entered the lock in write mode.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    public void Release()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        var queue = CaptureWaitQueue();
        try
        {
            if (state.IsWriteLockAllowed())
                throw new SynchronizationLockException(ExceptionMessages.NotInLock);

            state.ExitLock();
            IsLockHeldByCurrentThread = false;
            DrainWaitQueue(ref queue);

            if (IsDisposing && IsReadyToDispose)
            {
                Dispose(true);
            }
        }
        finally
        {
            queue.Dispose();
        }
    }

    /// <summary>
    /// Downgrades the write lock to the read lock.
    /// </summary>
    /// <remarks>
    /// Exiting from the lock is synchronous non-blocking operation.
    /// Lock acquisition is an asynchronous operation.
    /// </remarks>
    /// <exception cref="SynchronizationLockException">The caller has not entered the lock in write mode.</exception>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    public void DowngradeFromWriteLock()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        var queue = CaptureWaitQueue();
        try
        {
            if (!state.IsWriteLockHeld)
                throw new SynchronizationLockException(ExceptionMessages.NotInLock);

            state.DowngradeFromWriteLock();
            DrainWaitQueue(ref queue);
        }
        finally
        {
            queue.Dispose();
        }
    }

    /// <summary>
    /// Temporarily releases the write lock to let the suspended callers in, and then reacquires it.
    /// </summary>
    /// <remarks>
    /// If there are no suspended callers, the method completes synchronously and the write lock remains held by the caller.
    /// Otherwise, the lock is passed to the suspended callers at the head of the queue (a writer, or a group of readers),
    /// and the current caller is placed at the head of the wait queue. Thus, it reacquires the write lock ahead of the callers
    /// suspended by <see cref="EnterReadLockAsync(CancellationToken)"/>, <see cref="EnterWriteLockAsync(CancellationToken)"/>
    /// and similar methods.
    /// Callers that keep yielding to each other in a loop can starve the callers suspended by regular acquisition methods.
    /// <br/>
    /// The caller must restore the invariants of the protected state before calling this method, because
    /// other callers can observe and modify that state while the lock is yielded. Reacquisition of the write lock
    /// invalidates the stamps returned by <see cref="OptimisticRead()"/>.
    /// <br/>
    /// If reacquisition is canceled or interrupted, the method throws an exception, and the lock is no longer
    /// held by the caller. In this case, the caller must not call <see cref="Release"/>: the lock might be already
    /// acquired by another caller. Track the lock state explicitly to release the lock correctly:
    /// <code>
    /// var lockTaken = false;
    /// await rwLock.EnterWriteLockAsync(token);
    /// lockTaken = true;
    /// try
    /// {
    ///     // ...
    ///     lockTaken = false;
    ///     await rwLock.YieldAsync(token);
    ///     lockTaken = true;
    ///     // ...
    /// }
    /// finally
    /// {
    ///     if (lockTaken)
    ///         rwLock.Release();
    /// }
    /// </code>
    /// </remarks>
    /// <param name="token">The token that can be used to abort lock reacquisition.</param>
    /// <returns>The task representing lock reacquisition.</returns>
    /// <exception cref="SynchronizationLockException">The caller has not entered the lock in write mode.</exception>
    /// <exception cref="InvalidOperationException">
    /// The lock is acquired synchronously by <see cref="TryEnterWriteLock(TimeSpan, CancellationToken)"/>.
    /// In this case, the lock remains held by the caller.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// This object has been disposed. If the object is being disposed gracefully with <see cref="QueuedSynchronizer.DisposeAsync"/>,
    /// the lock is released and not held by the caller.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The operation has been canceled. The lock is not held by the caller.
    /// </exception>
    /// <exception cref="PendingTaskInterruptedException">
    /// The operation has been interrupted manually. The lock is not held by the caller.
    /// </exception>
    public ValueTask YieldAsync(CancellationToken token = default)
    {
        if (!IsDisposed)
        {
            var queue = CaptureWaitQueue();
            try
            {
                if (!state.IsWriteLockHeld)
                    return ValueTask.FromException(new SynchronizationLockException(ExceptionMessages.NotInLock));

                if (IsLockHeldByCurrentThread)
                    return ValueTask.FromException(new InvalidOperationException(ExceptionMessages.LockAcquiredSynchronously));

                state.ExitLock();
                DrainWaitQueue(ref queue);

                if (!IsDisposing)
                    return Yield<WaitNode, WriteLockManager>(new(ref state), token);

                // graceful disposal is in progress: give up the lock, as Release does
                if (IsReadyToDispose)
                    Dispose(true);
            }
            finally
            {
                queue.Dispose();
            }
        }

        return new(DisposedTask);
    }

    private protected sealed override bool IsReadyToDispose => state.IsWriteLockAllowed() && IsEmptyQueue;

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lockOwnerState?.Dispose();
        }

        base.Dispose(disposing);
    }
    
    private new sealed class WaitNode :
        QueuedSynchronizer.WaitNode,
        IWaitNodeFeature<bool>
    {
        internal bool IsWriteLock;

        bool IWaitNodeFeature<bool>.Feature => IsWriteLock;
    }

    // describes internal state of reader/writer lock
    [StructLayout(LayoutKind.Auto)]
    [SuppressMessage("Usage", "CA1001", Justification = "The disposable field is disposed in the Dispose() method")]
    internal struct State()
    {
        private ulong version = 2UL; // even = stable, odd = write in progress

        // number of acquired read locks
        private long readLocks; // volatile

        internal readonly bool IsWriteLockHeld => ulong.IsOddInteger(Version);

        internal void DowngradeFromWriteLock()
        {
            readLocks = 1L;
            version++;

            Debug.Assert(ulong.IsEvenInteger(version));
        }

        internal void ExitLock()
        {
            if (ulong.IsOddInteger(version))
            {
                ExitWriteLock();
            }
            else
            {
                ExitReadLock();
            }
        }

        private void ExitWriteLock()
        {
            version++;

            Debug.Assert(ulong.IsEvenInteger(version));
            readLocks = 0L;
        }

        internal void ExitReadLock() => readLocks--;

        internal readonly long ReadLocks => Volatile.Read(in readLocks);

        private readonly ulong Version => Volatile.Read(in version);

        internal readonly LockStamp Stamp => new(Version & ~1UL);

        internal readonly bool Validate(LockStamp stamp)
        {
            Volatile.ReadBarrier();
            return stamp.Version == version;
        }

        internal readonly bool IsWriteLockAllowed() => IsReadLockAllowed && HasNoReadLocks;

        internal readonly bool IsWriteLockAllowed(LockStamp stamp)
            => stamp.Version == version && IsWriteLockAllowed();

        internal readonly bool HasNoReadLocks => readLocks is 0L;

        internal void AcquireWriteLock()
        {
            readLocks = 0L;
            version++;

            Debug.Assert(ulong.IsOddInteger(version));
        }

        internal readonly bool IsReadLockAllowed => ulong.IsEvenInteger(version);

        internal void AcquireReadLock() => readLocks++;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct ReadLockManager(ref State state) : ILockManager<WaitNode>
    {
        private readonly ref State state = ref state;

        bool ILockManager.IsLockAllowed => state.IsReadLockAllowed;

        void ILockManager.AcquireLock() => state.AcquireReadLock();

        static void ILockManager<WaitNode>.Initialize(WaitNode node)
            => node.IsWriteLock = false;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct ProtectedWriteLockManager(ref State state, LockStamp stamp) : ILockManager
    {
        private readonly ref State state = ref state;

        bool ILockManager.IsLockAllowed => state.IsWriteLockAllowed(stamp);

        void ILockManager.AcquireLock() => state.AcquireWriteLock();
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct WriteLockManager(ref State state) : ILockManager<WaitNode>
    {
        private readonly ref State state = ref state;

        bool ILockManager.IsLockAllowed
            => state.IsWriteLockAllowed();

        void ILockManager.AcquireLock() => state.AcquireWriteLock();

        public static void Initialize(WaitNode node)
            => node.IsWriteLock = true;
    }
}