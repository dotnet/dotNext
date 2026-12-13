using System.Runtime.InteropServices;

namespace DotNext.Net.Cluster.Consensus.Raft.ReplicationUtils;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct ReplicationResult
{
    public readonly int Quorum;
    private readonly bool hasConsensus;
    private readonly MemberResult result;

    public ReplicationResult(int quorum, bool hasConsensus, MemberResult result)
    {
        Quorum = quorum;
        this.hasConsensus = hasConsensus;
        this.result = result;
    }

    public bool IsCanceled => result.IsCanceled;

    public long? HigherTerm => result.Term;

    public long? ReplicatedIndex => hasConsensus ? result.ReplicatedIndex : null;
}