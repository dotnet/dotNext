namespace DotNext.Net.Cluster.Consensus.Raft;

/// <summary>
/// Indicates that <see cref="Replication.IReplicationCluster{IRaftLogEntry}.ReplicateAsync"/> is canceled.
/// </summary>
public sealed class ReplicationCanceledException : OperationCanceledException
{
    internal ReplicationCanceledException(OperationCanceledException e, CancellationToken token)
        : base(e.Message, e, token)
    {
    }

    /// <summary>
    /// Gets or sets an index of the added log entry, if any.
    /// </summary>
    public long? LogEntryIndex
    {
        get;
        internal init;
    }
}