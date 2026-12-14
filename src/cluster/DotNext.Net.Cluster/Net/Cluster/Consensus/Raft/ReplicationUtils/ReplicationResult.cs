using System.Runtime.InteropServices;

namespace DotNext.Net.Cluster.Consensus.Raft.ReplicationUtils;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct ReplicationResult
{
    private readonly MemberResult result;

    public ReplicationResult(MemberResult result, int quorum)
        => this.result = result with { OpaqueValue = quorum };

    public int Quorum => result.OpaqueValue;

    public bool IsCanceled => result.IsCanceled;

    public long? HigherTerm => result.Term;

    public long? ReplicatedIndex => result.ReplicatedIndex;
}