using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotNext.Threading.Leases;

partial class LeaseEngine<TMetadata>
{
    private static ValueTask<bool> TryUpdateStateAsync<TStorage, TOperation>(TStorage storage,
        LeaseState<TMetadata> currentState,
        LeaseState<TMetadata> newState,
        bool includesMetadata,
        out bool completedSynchronously,
        CancellationToken token)
        where TStorage : ILeaseStorage
        where TOperation : struct, ILeaseOperationContext<TOperation>
    {
        var task = TryUpdateStateAsync<TStorage, TOperation>(storage, currentState, newState, includesMetadata, token);
        completedSynchronously = task.IsCompleted;
        return task;
    }

    private static ValueTask<LeaseState<TMetadata>?> TryGetStateAsync<TStorage, TOperation>(TStorage storage, bool includesMetadata,
        CancellationToken token)
        where TStorage : ILeaseStorage
        where TOperation : ILeaseOperationContext<TOperation>
        => storage.TryGetStateAsync(TOperation.Create(includesMetadata), token);

    private static ValueTask<bool> TryUpdateStateAsync<TStorage, TOperation>(TStorage storage, LeaseState<TMetadata> expected,
        LeaseState<TMetadata> update,
        bool includesMetadata, CancellationToken token)
        where TStorage : ILeaseStorage
        where TOperation : struct, ILeaseOperationContext<TOperation>
        => storage.TryUpdateStateAsync(expected, update, TOperation.Create(includesMetadata), token);

    private interface ITransitionCondition : ILeaseOperation
    {
        bool Invoke(in LeaseState<TMetadata> state, bool isExpired);

        Guid OwnerId { get; }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct AcquisitionCondition(in Guid ownerId) : ITransitionCondition
    {
        private readonly Guid ownerId = ownerId;

        bool ITransitionCondition.Invoke(in LeaseState<TMetadata> state, bool isExpired)
            => isExpired || state.IsOwnedBy(ownerId);

        Guid ITransitionCondition.OwnerId => ownerId;

        static LeaseOperationKind ILeaseOperation.Kind => LeaseOperationKind.Acquisition;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct RenewalCondition(in Guid ownerId, bool reacquire) : ITransitionCondition
    {
        private readonly Guid ownerId = ownerId;

        bool ITransitionCondition.Invoke(in LeaseState<TMetadata> state, bool isExpired)
            => state.IsOwnedBy(ownerId) && (reacquire || !isExpired);

        Guid ITransitionCondition.OwnerId => ownerId;

        static LeaseOperationKind ILeaseOperation.Kind => LeaseOperationKind.Renewal;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct Updater<TArg>(TArg arg, Func<TArg, TMetadata, CancellationToken, ValueTask<TMetadata>> updater) : ISupplier<TMetadata, CancellationToken, ValueTask<TMetadata>>
    {
        ValueTask<TMetadata> ISupplier<TMetadata, CancellationToken, ValueTask<TMetadata>>.Invoke(TMetadata metadata, CancellationToken token)
            => updater(arg, metadata, token);
    }

    // Access to the state of the particular lease in the underlying storage, and to its local observation
    internal interface ILeaseStorage
    {
        // Returns null if the lease doesn't exist
        ValueTask<LeaseState<TMetadata>?> TryGetStateAsync<TOperation>(TOperation operation, CancellationToken token)
            where TOperation : ILeaseOperationContext;

        ValueTask<bool> TryUpdateStateAsync<TOperation>(LeaseState<TMetadata> expected, LeaseState<TMetadata> update,
            TOperation operation, CancellationToken token)
            where TOperation : struct, ILeaseOperationContext;

        // Records the observation of the version written by this provider
        Observation Observation { set; }

        // Returns zero for the released lease; otherwise, the remaining time since the first observation of the version.
        // A concurrent observation must not be overwritten. If it has the same version and stamp, reuse it: the timestamp
        // of any observation never precedes the write of the observed version and stamp. Otherwise, use the local one.
        TimeSpan GetRemainingTime(in LeaseState<TMetadata> state, TimeProvider provider);

        /// <summary>
        /// Gets the name of the implementation.
        /// </summary>
        string Name { get; }
    }
}

internal static class LeaseEngine
{
    internal static ArgumentException? CheckArguments(Guid ownerId, [CallerArgumentExpression(nameof(ownerId))] string paramName = "")
        => ownerId == Guid.Empty ? new(ExceptionMessages.EmptyLeaseOwner, paramName) : null;

    internal static ArgumentException? CheckArguments(Guid ownerId, Delegate? updater,
        [CallerArgumentExpression(nameof(ownerId))]
        string idParamName = "",
        [CallerArgumentExpression(nameof(updater))]
        string updaterParamName = "")
        => CheckArguments(ownerId, idParamName) ?? (updater is null ? new ArgumentNullException(updaterParamName) : null);
}