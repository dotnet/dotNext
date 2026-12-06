using System.Runtime.InteropServices;

namespace DotNext.Threading;

partial class QueuedSynchronizer
{
    private protected interface ILockManager
    {
        bool IsLockAllowed { get; }

        void AcquireLock();

        static virtual bool RequiresEmptyQueue => true;
    }

    private protected interface ILockManager<in TNode> : ILockManager
        where TNode : WaitNode
    {
        static virtual void Initialize(TNode node)
        {
        }
    }

    private bool TryAcquire<TLockManager>(TLockManager manager)
        where TLockManager : struct, ILockManager, allows ref struct
    {
        AssertInternalLockState();

        if ((!TLockManager.RequiresEmptyQueue || IsEmptyQueue) && manager.IsLockAllowed)
        {
            manager.AcquireLock();
            return true;
        }

        return false;
    }

    private protected System.Threading.Lock.Scope TryAcquire<TLockManager>(TLockManager manager, out bool acquired)
        where TLockManager : struct, ILockManager, allows ref struct
    {
        var scope = waitQueue.SyncRoot.EnterScope();
        acquired = TryAcquire(manager);
        return scope;
    }

    private protected T EndAcquisition<T, TBuilder, TNode, TLockManager>(ref TBuilder builder, scoped TLockManager manager)
        where T : struct, IEquatable<T>
        where TNode : WaitNode, new()
        where TBuilder : struct, ITaskBuilder<T>, allows ref struct
        where TLockManager : struct, ILockManager<TNode>, allows ref struct
    {
        try
        {
            switch (builder.IsCompleted)
            {
                case true:
                    goto default;
                case false when Acquire<T, TBuilder, TNode>(ref builder, TryAcquire(manager)) is { } node:
                    TLockManager.Initialize(node);
                    goto default;
                default:
                    return builder.Build();
            }
        }
        finally
        {
            builder.Dispose();
        }
    }

    private protected T EndAcquisition<T, TBuilder, TNode, TLockManager>(
        PendingTaskInterruptedException e,
        ref TBuilder builder,
        TLockManager manager)
        where T : struct, IEquatable<T>
        where TNode : WaitNode, new()
        where TBuilder : struct, ITaskBuilder<T>, IWaitQueueProvider, allows ref struct
        where TLockManager : struct, ILockManager<TNode>, allows ref struct
    {
        WaitQueueScope scope = default;
        try
        {
            if (!builder.IsCompleted)
            {
                scope = builder.CaptureWaitQueue();
                scope.SignalAll(e);

                if (Acquire<T, TBuilder, TNode>(ref builder, TryAcquire(manager)) is { } node)
                    TLockManager.Initialize(node);
            }

            return builder.Build();
        }
        finally
        {
            builder.Dispose();
            scope.ResumeSuspendedCallers();
        }
    }

    private protected ValueTask Yield<TNode, TLockManager>(TLockManager manager, CancellationToken token)
        where TNode : WaitNode, new()
        where TLockManager : struct, ILockManager<TNode>, allows ref struct
    {
        var builder = new YieldingAcquisition(token);
        return EndAcquisition<ValueTask, YieldingAcquisition, TNode, YieldingLockManager<TNode, TLockManager>>(ref builder, new(manager));
    }

    [StructLayout(LayoutKind.Auto)]
    private ref struct YieldingLockManager<TNode, TLockManager>(TLockManager manager) : ILockManager<TNode>
        where TNode : WaitNode, new()
        where TLockManager : struct, ILockManager<TNode>, allows ref struct
    {
        private TLockManager manager = manager;

        bool ILockManager.IsLockAllowed => manager.IsLockAllowed;

        void ILockManager.AcquireLock() => manager.AcquireLock();

        static void ILockManager<TNode>.Initialize(TNode node) => TLockManager.Initialize(node);

        // the yielding caller has the highest priority, the queue cannot block it
        static bool ILockManager.RequiresEmptyQueue => false;
    }
}