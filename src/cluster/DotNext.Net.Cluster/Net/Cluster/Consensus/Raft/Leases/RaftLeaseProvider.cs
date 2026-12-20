using System.Diagnostics;

namespace DotNext.Net.Cluster.Consensus.Raft.Leases;

using Threading.Leases;

/// <summary>
/// Represents the provider of the leases stored in the replicated state machine.
/// </summary>
/// <remarks>
/// The state is read from the local copy of the state machine, while the transitions that change the version, the owner,
/// or the metadata are replicated through the Raft log using compare-and-set semantics. Thus, the stale read can only
/// cause the failed transition. The state is observed, and the transitions are performed by the leader only:
/// all the operations fail with <see cref="NotLeaderException"/> on the follower.
/// <para>
/// <see cref="LeaseState{TMetadata}.RenewalStamp"/> is kept in memory by the leader, so the renewal by the same owner
/// that doesn't change the metadata doesn't produce a log entry. The stamps are valid only within the leadership term
/// they are created in. When the local node becomes the leader, the first observation of the lease gets a new stamp.
/// As a result, the new leader waits for the full time-to-live before taking over the lease that was not released explicitly,
/// because it cannot see the in-memory renewals granted by the previous leader. Call
/// <see cref="LeaseProvider{TKey, TMetadata}.ObserveAsync(TKey, CancellationToken)"/> for every held lease as soon as
/// the local node becomes the leader, to start tracking the expiration as early as possible.
/// </para>
/// <para>
/// The in-memory renewal is reported to the owner only after the heartbeat round confirms the leadership of the local node
/// (see <see cref="IRaftCluster.EnsureLeadershipAsync"/> and <see cref="ForceRenewalConfirmation"/>). The confirmation
/// guarantees that no other leader could have been elected before the renewal request was received, so the new leader
/// starts waiting for the full time-to-live later than the owner starts measuring its time-to-live.
/// The deposed leader that is not yet aware of the new leader cannot confirm the renewal.
/// </para>
/// </remarks>
/// <typeparam name="TKey">The type of the lease identifier.</typeparam>
/// <typeparam name="TMetadata">The type of the metadata associated with the lease.</typeparam>
public abstract class RaftLeaseProvider<TKey, TMetadata> : LeaseProvider<TKey, TMetadata>
    where TKey : notnull
{
    // The renewal stamp of the particular version of the lease, created within the leadership term
    private readonly RenewalStampDictionary<TKey> stamps;

    // Shared barrier allocated lazily only when a concurrent caller observes Status.Replicating
    private TaskCompletionSource? replicationBarrier;

    /// <summary>
    /// Initializes a new lease provider.
    /// </summary>
    /// <param name="cluster">The Raft cluster that replicates the state machine.</param>
    /// <param name="comparer">The comparer of the lease identifiers.</param>
    /// <param name="provider">The time provider.</param>
    protected RaftLeaseProvider(IRaftCluster cluster, IEqualityComparer<TKey>? comparer = null, TimeProvider? provider = null)
        : base(comparer, provider)
    {
        ArgumentNullException.ThrowIfNull(cluster);

        LocalNode = cluster;
        stamps = new(comparer);
    }

    /// <summary>
    /// Gets the local Raft node.
    /// </summary>
    protected IRaftCluster LocalNode { get; }

    /// <summary>
    /// Gets a value indicating that the renewal is confirmed by the heartbeat round started immediately.
    /// </summary>
    /// <remarks>
    /// If <see langword="false"/> (default), the renewal waits for the next scheduled heartbeat round
    /// (see <see cref="IRaftCluster.EnsureLeadershipAsync"/>), so the concurrent renewals produce no extra network traffic,
    /// but the latency of the renewal can reach the heartbeat period. If <see langword="true"/>, the renewal starts
    /// the round immediately (see <see cref="IRaftCluster.ForceReplicationAsync(LeadershipTicket, CancellationToken)"/>).
    /// </remarks>
    public bool ForceRenewalConfirmation { get; init; }

    /// <summary>
    /// Gets a value indicating that non-blocking lease operations wait for an in-flight replicated transition
    /// on the same lease to complete instead of failing fast.
    /// </summary>
    /// <remarks>
    /// If <see langword="false"/> (default), <see cref="LeaseProvider{TKey, TMetadata}.TryAcquireAsync(TKey, Guid, CancellationToken)"/>,
    /// <see cref="LeaseProvider{TKey, TMetadata}.TryRenewAsync(TKey, Guid, bool, CancellationToken)"/>,
    /// <see cref="LeaseProvider{TKey, TMetadata}.ReleaseAsync(TKey, Guid, CancellationToken)"/>,
    /// <see cref="LeaseProvider{TKey, TMetadata}.UnsafeTryReleaseAsync(TKey, CancellationToken)"/>, and
    /// <see cref="LeaseProvider{TKey, TMetadata}.ObserveAsync(TKey, CancellationToken)"/> fail fast or return the current
    /// state immediately when a replicated transition is in flight. If <see langword="true"/>, these operations await
    /// completion of the in-flight transition before re-evaluating the state.
    /// Blocking operations (<see cref="LeaseProvider{TKey, TMetadata}.AcquireAsync(TKey, Guid, CancellationToken)"/> and
    /// <see cref="LeaseProvider{TKey, TMetadata}.UnsafeReleaseAsync(TKey, CancellationToken)"/>) always wait.
    /// </remarks>
    public bool WaitForPendingReplication { get; init; }

    private bool WaitOnConflict<TOperation>()
        where TOperation : ILeaseOperation
        => TOperation.WaitOnConflict || WaitForPendingReplication;

    /// <summary>
    /// Reads the state of the lease from the local copy of the state machine.
    /// </summary>
    /// <remarks>
    /// The method is called on the leader only. <see cref="LeaseState{TMetadata}.RenewalStamp"/> of the returned state
    /// is ignored, because the stamps are kept in memory.
    /// </remarks>
    /// <param name="leaseId">The identifier of the lease.</param>
    /// <param name="operation">The operation that requires the state.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <typeparam name="TOperation">The type of the operation.</typeparam>
    /// <returns>The state of the lease; or <see langword="null"/> if the lease doesn't exist.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    protected abstract ValueTask<LeaseState<TMetadata>?> ReadStateAsync<TOperation>(TKey leaseId, TOperation operation,
        CancellationToken token)
        where TOperation : ILeaseOperationContext;

    /// <summary>
    /// Replicates the transition of the lease through the Raft log.
    /// </summary>
    /// <remarks>
    /// The state machine must apply the transition using compare-and-set semantics: save <paramref name="update"/>
    /// only if <see cref="LeaseState{TMetadata}.Version"/> of the stored state is equal to the version of <paramref name="expected"/>.
    /// If <see cref="ILeaseOperationContext.IncludesMetadata"/> is <see langword="false"/>, the metadata must not be saved.
    /// The method must complete after the log entry is applied to the local state machine
    /// (see <see cref="Replication.IReplicationCluster{TEntry}.ReplicateAsync{TEntryImpl}"/>), and the log entry must have
    /// <paramref name="term"/> as its term, so the transition fails if the leadership changes since the observation.
    /// <para>
    /// If the method throws an exception, the outcome of the transition is considered unknown: the log entry can be committed
    /// later. The provider then doesn't renew the lease at the old version until the entry is applied or rejected.
    /// </para>
    /// </remarks>
    /// <param name="leaseId">The identifier of the lease.</param>
    /// <param name="expected">The state previously returned by <see cref="ReadStateAsync{TOperation}(TKey, TOperation, CancellationToken)"/>.</param>
    /// <param name="update">The new state of the lease.</param>
    /// <param name="operation">The transition of the lease.</param>
    /// <param name="term">The term of the log entry.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <typeparam name="TOperation">The type of the transition.</typeparam>
    /// <returns><see langword="true"/> if the transition is applied; <see langword="false"/> if compare-and-set failed.</returns>
    /// <exception cref="NotLeaderException">The local node is not the leader in <paramref name="term"/>.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    protected abstract ValueTask<bool> TryReplicateAsync<TOperation>(TKey leaseId, LeaseState<TMetadata> expected,
        LeaseState<TMetadata> update, TOperation operation, long term, CancellationToken token)
        where TOperation : struct, ILeaseOperationContext;

    /// <inheritdoc/>
    protected sealed override async ValueTask<LeaseState<TMetadata>?> TryGetStateAsync<TOperation>(TKey leaseId,
        TOperation operation, CancellationToken token)
    {
        for (RenewalStamp? resolved = null;;)
        {
            // The state must be observed by the leader only. Otherwise, the stale state of the follower can be reported
            // to the caller (e.g., the lease that is not yet applied is reported as absent). Moreover, if the state is observed
            // before the leadership is confirmed, and the transition is attempted after that, the renewal fails
            // spuriously, because the stamp doesn't belong to the term.
            if (LocalNode.LeadershipTicket is not { } ticket)
                throw new NotLeaderException();

            if (!resolved.HasValue
                && await ReadStateAsync(leaseId, operation, token).ConfigureAwait(false) is { } current
                && stamps.TryGetValue(leaseId, out var entry))
            {
                if (entry.IsReplicating(ticket.Term))
                {
                    if (WaitOnConflict<TOperation>())
                    {
                        await WaitForReplicationAsync(leaseId, ticket.Term, token).ConfigureAwait(false);
                        continue;
                    }

                    // Reuse the existing stamp when the version matches so fail-fast callers don't reset expiration tracking
                    return current with { RenewalStamp = entry.Version == current.Version ? entry.Stamp : Guid.NewGuid() };
                }

                if (entry.TryGetStamp(current.Version, ticket.Term, out var renewalStamp))
                    return current with { RenewalStamp = renewalStamp };
            }

            // The lease is absent, it's observed for the first time within the current term, or the outcome of its last
            // transition is unknown. Make sure that the entries committed by the previous leaders are applied, so the state
            // is not stale. Otherwise, the lease that is not yet applied is reported as absent. The weak barrier waits for
            // the write barrier (the first entry of the term) to be applied, which implies that all the entries of the previous
            // terms are applied. The entries of the current term are not reported to their callers until applied, so observing
            // the state before them is linearizable, unless the outcome of the transition is unknown (see TryUpdateStateAsync).
            // Then the strong barrier is applied, which waits for all the entries appended to the log, including the entry
            // of that transition. The barrier throws NotLeaderException if the leadership is lost.
            await LocalNode.ApplyReadBarrierAsync(ticket, resolved.HasValue ? ReadBarrierType.Strong : ReadBarrierType.Weak, token)
                .ConfigureAwait(false);

            if (await ReadStateAsync(leaseId, operation, token).ConfigureAwait(false) is not { } actual)
            {
                // Deleted lease
                await RemoveStampOfDeletedLeaseAsync(leaseId, token).ConfigureAwait(false);
                return null;
            }

            if (stamps.TryGetValue(leaseId, out var replicatingEntry) && replicatingEntry.IsReplicating(ticket.Term))
            {
                if (WaitOnConflict<TOperation>())
                {
                    await WaitForReplicationAsync(leaseId, ticket.Term, token).ConfigureAwait(false);
                    resolved = null;
                    continue;
                }

                return actual with { RenewalStamp = replicatingEntry.Version == actual.Version ? replicatingEntry.Stamp : Guid.NewGuid() };
            }

            if (stamps.GetOrCreate(leaseId, actual.Version, ticket.Term, in resolved, out var indeterminate) is { } stamp)
                return actual with { RenewalStamp = stamp };

            resolved = indeterminate;
        }
    }

    /// <inheritdoc/>
    protected sealed override ValueTask<bool> TryUpdateStateAsync<TOperation>(TKey leaseId, LeaseState<TMetadata> expected,
        LeaseState<TMetadata> update, TOperation operation, CancellationToken token)
    {
        // The ticket must be captured before the in-memory renewal, so the confirmation round starts after it
        if (LocalNode.LeadershipTicket is not { } ticket)
            return ValueTask.FromException<bool>(new NotLeaderException());

        var expectedStamp = new RenewalStamp(expected.Version, expected.RenewalStamp, ticket.Term);

        // The renewal that doesn't change the metadata changes the stamp only, so it can be done in memory.
        // Any other transition increments the version
        if (TOperation.Kind is LeaseOperationKind.Renewal && !operation.IncludesMetadata)
        {
            Debug.Assert(update.Version == expected.Version);
            return RenewAsync(leaseId, expectedStamp, update.RenewalStamp, ticket, token);
        }

        Debug.Assert(update.Version == expected.Version + 1L);
        return ReplicateAsync(leaseId, expectedStamp, expected, update, operation, token);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The method can be called after the deletion of the lease is applied to the local state machine,
    /// to release the tracking information immediately. Otherwise, it's released on the next observation of the lease.
    /// If the lease exists (e.g., it's created again), the method has no effect on its tracking information.
    /// <para>
    /// The method doesn't require the leadership. The renewal stamp is dropped by any node, while the expiration tracking
    /// is dropped by the leader only, because the state can be observed by the leader only. The expiration tracking kept
    /// by the follower is dropped on its next observation, if the local node becomes the leader again.
    /// </para>
    /// </remarks>
    protected override async ValueTask<bool> ForgetAsync(TKey leaseId, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull<TKey>(leaseId);
        await RemoveStampOfDeletedLeaseAsync(leaseId, token).ConfigureAwait(false);

        try
        {
            return await base.ForgetAsync(leaseId, token).ConfigureAwait(false);
        }
        catch (NotLeaderException)
        {
            return false;
        }
    }

    // Removes the stamp only if the lease is absent after the stamp has been read. Then the stamp belongs to the deleted
    // incarnation, and its transition cannot take effect anymore, even if its outcome is unknown: the entry of the transition
    // is either applied before the deletion, or rejected, because the re-created lease always has a greater version.
    // The entry is removed as a whole, so the stamp of the re-created lease (e.g., the indeterminate one) is never removed
    // by the stale cleanup.
    private async ValueTask RemoveStampOfDeletedLeaseAsync(TKey leaseId, CancellationToken token)
    {
        while (stamps.TryGetValue(leaseId, out var entry)
               && await ReadStateAsync(leaseId, ObservationContext, token).ConfigureAwait(false) is null
               && !stamps.TryRemoveExact(leaseId, entry))
        {
            // The entry has been replaced concurrently, check the new one
        }
    }

    private async ValueTask<bool> RenewAsync(TKey leaseId, RenewalStamp expected, Guid newStamp, LeadershipTicket ticket,
        CancellationToken token)
    {
        if (!stamps.TryUpdateStamp(leaseId, newStamp, expected))
            return false;

        // The renewal is visible to the local observers immediately, but it's reported to the owner only if the leadership
        // is confirmed by the round started after the ticket has been captured. If the confirmation fails, the stamp
        // remains in memory. It's safe, because it belongs to the term of the deposed leader and is never observed
        // by the new leader. If the confirmation is canceled, the owner doesn't rely on the renewal, but the lease is
        // still held by the same owner, so the takeover is delayed only.
        await (ForceRenewalConfirmation
                ? LocalNode.ForceReplicationAsync(ticket, token)
                : LocalNode.EnsureLeadershipAsync(ticket, token))
            .ConfigureAwait(false);

        return true;
    }

    private Task WaitForReplicationAsync(TKey leaseId, long term, CancellationToken token)
    {
        var barrier = EnsureInitialized(ref replicationBarrier);

        // Re-check after publishing the barrier so we never await a replication that already updated stamps
        return stamps.TryGetValue(leaseId, out var entry) && entry.IsReplicating(term)
            ? barrier.Task.WaitAsync(token)
            : Task.CompletedTask;

        static TaskCompletionSource EnsureInitialized(ref TaskCompletionSource? replicationBarrier)
        {
            TaskCompletionSource newSource;
            return Volatile.Read(in replicationBarrier)
                   ?? Interlocked.CompareExchange(ref replicationBarrier, newSource = new(TaskCreationOptions.RunContinuationsAsynchronously), null)
                   ?? newSource;
        }
    }

    private TaskCompletionSource? TryDetachBarrier()
        => Interlocked.Exchange(ref replicationBarrier, null);

    private async ValueTask<bool> ReplicateAsync<TOperation>(TKey leaseId, RenewalStamp expectedStamp,
        LeaseState<TMetadata> expected, LeaseState<TMetadata> update, TOperation operation, CancellationToken token)
        where TOperation : struct, ILeaseOperationContext
    {
        bool result;

        // Mark the stamp as replicating to prevent concurrent transitions. Concurrent observers wait for replication
        // to complete instead of observing a synthetic stamp, and the replicating entry never matches the expected
        // stamp of a renewal, so the lease cannot be renewed in memory while its transition is in flight.
        var replicating = expectedStamp with { State = RenewalStamp.Status.Replicating };
        if (stamps.TryUpdate(leaseId, replicating, expectedStamp))
        {
            try
            {
                result = await TryReplicateAsync(leaseId, expected, update, operation, expectedStamp.Term, token).ConfigureAwait(false);

                // The entry is applied by TryReplicateAsync, so the stamp for the new version is visible after the state.
                // If the transition is rejected by the state machine, the marker is removed, so the next observation gets
                // a new stamp, which restarts the expiration tracking. That's safe, because it delays the takeover only.
                if (result)
                {
                    stamps.TryUpdate(leaseId, expectedStamp with { Version = update.Version, Stamp = update.RenewalStamp }, replicating);
                }
                else
                {
                    stamps.TryRemoveExact(leaseId, replicating);
                }
            }
            catch
            {
                // The outcome is unknown (e.g., the replication is canceled): the entry can be in the log already and committed
                // later. The marker is replaced atomically, so the old version cannot get a new stamp until the next observation
                // applies the strong barrier. Otherwise, the old owner can be renewed right before the transition
                // (e.g., the acquisition by another owner) takes effect.
                stamps.MarkAsIndeterminate(leaseId, replicating);
                throw;
            }
            finally
            {
                TryDetachBarrier()?.TrySetResult();
            }
        }
        else
        {
            result = false;
        }

        return result;
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
        {
            stamps.Clear();
            if (TryDetachBarrier() is { } barrier)
                TrySetDisposedException(barrier);
        }
    }
}