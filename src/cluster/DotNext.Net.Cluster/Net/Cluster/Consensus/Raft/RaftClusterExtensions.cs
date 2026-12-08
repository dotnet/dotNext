namespace DotNext.Net.Cluster.Consensus.Raft;

using Buffers.Binary;
using Text.Json;

/// <summary>
/// Represents extension methods for <see cref="IRaftCluster"/> interface.
/// </summary>
public static class RaftClusterExtensions
{
    /// <summary>
    /// Extends <see cref="IRaftCluster"/> interface.
    /// </summary>
    /// <param name="cluster">The cluster node.</param>
    extension(IRaftCluster cluster)
    {
        /// <summary>
        /// Appends binary log entry and ensures that it is replicated and committed.
        /// </summary>
        /// <param name="payload">The log entry payload.</param>
        /// <param name="context">The context to be passed to the state machine.</param>
        /// <param name="token">The token that can be used to cancel the operation.</param>
        /// <returns><see langword="true"/> if the appended log entry has been committed by the majority of nodes; <see langword="false"/> if retry is required.</returns>
        /// <exception cref="InvalidOperationException">The current node is not a leader.</exception>
        /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
        public ValueTask ReplicateAsync(ReadOnlyMemory<byte> payload, object? context = null,
            CancellationToken token = default)
            => cluster.ReplicateAsync<BinaryLogEntry>(new() { Content = payload, Term = cluster.Term, Context = context }, token);

        /// <summary>
        /// Appends binary log entry and ensures that it is replicated and committed.
        /// </summary>
        /// <typeparam name="T">The type of the binary formattable log entry.</typeparam>
        /// <param name="payload">The log entry payload.</param>
        /// <param name="context">The context to be passed to the state machine.</param>
        /// <param name="token">The token that can be used to cancel the operation.</param>
        /// <returns><see langword="true"/> if the appended log entry has been committed by the majority of nodes; <see langword="false"/> if retry is required.</returns>
        /// <exception cref="InvalidOperationException">The current node is not a leader.</exception>
        /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
        public ValueTask ReplicateAsync<T>(T payload, object? context = null, CancellationToken token = default)
            where T : IBinaryFormattable<T>
            => cluster.ReplicateAsync<BinaryLogEntry<T>>(new() { Content = payload, Term = cluster.Term, Context = context }, token);

        /// <summary>
        /// Appends JSON log entry and ensures that it is replicated and committed.
        /// </summary>
        /// <typeparam name="T">The type of the JSON log entry.</typeparam>
        /// <param name="payload">The log entry payload.</param>
        /// <param name="context">The context to be passed to the state machine.</param>
        /// <param name="token">The token that can be used to cancel the operation.</param>
        /// <returns><see langword="true"/> if the appended log entry has been committed by the majority of nodes; <see langword="false"/> if retry is required.</returns>
        /// <exception cref="InvalidOperationException">The current node is not a leader.</exception>
        /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
        public ValueTask ReplicateJsonAsync<T>(T payload, object? context = null,
            CancellationToken token = default)
            where T : IJsonSerializable<T>
            => cluster.ReplicateAsync<JsonLogEntry<T>>(new() { Content = payload, Term = cluster.Term, Context = context }, token);

        /// <summary>
        /// Ensures linearizable read from underlying state machine.
        /// </summary>
        /// <param name="token">The token that can be used to cancel the operation.</param>
        /// <returns>The task representing asynchronous result.</returns>
        /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
        /// <exception cref="QuorumUnreachableException">The quorum is not visible to the local node.</exception>
        public ValueTask ApplyReadBarrierAsync(CancellationToken token = default)
            => cluster.ApplyReadBarrierAsync(ReadBarrierType.Strong, token);

        /// <summary>
        /// Gets term number used by Raft algorithm to check the consistency of the cluster.
        /// </summary>
        public long Term => cluster.AuditTrail.Term;

        /// <summary>
        /// Gets the token that can be used to track leader state.
        /// </summary>
        /// <remarks>
        /// The token moves to canceled state if the current node downgrades to the follower state.
        /// </remarks>
        public CancellationToken LeadershipToken
        {
            get
            {
                cluster.GetLeadershipTicket(out var result);
                return result;
            }
        }

        /// <summary>
        /// Gets the ticket that can be passed to <see cref="IRaftCluster.ConfirmLeadershipAsync"/>
        /// to confirm later that the local node is still the leader.
        /// </summary>
        /// <value>
        /// The ticket of the current leadership if the local node is the leader and its write barrier is committed;
        /// otherwise, <see langword="null"/>.
        /// </value>
        public LeadershipTicket? LeadershipTicket => cluster.GetLeadershipTicket(out _);

        /// <summary>
        /// Tries to get the lease that can be used to perform the read with linearizability guarantees.
        /// </summary>
        /// <param name="token">The token representing lease.</param>
        /// <returns><see langword="true"/> if the current node is leader; otherwise, <see langword="false"/>.</returns>
        public bool TryGetLeaseToken(out CancellationToken token)
        {
            if (cluster.GetLeadershipTicket(out _) is { } ticket)
                return cluster.TryGetLeaseToken(in ticket, out token);

            token = new(canceled: true);
            return false;
        }
    }
}