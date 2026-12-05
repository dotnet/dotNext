using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotNext.Net.Cluster.Consensus.Raft.ReplicationUtils;

[StructLayout(LayoutKind.Auto)]
internal struct ReplicationState(int clusterSize)
{
    private readonly int majority = (clusterSize >>> 1) + 1;
    private int replicated, committed, unavailable;

    // true if the majority can no longer be reached; unavailable >= majority is not enough for even count
    private readonly bool IsUnavailable => clusterSize - unavailable < majority;

    private readonly bool IsCommitted => committed >= majority;

    // true only if we have a majority of successful responses, but we have not enough slots to place the majority of the committed responses
    private readonly bool IsReplicated => replicated + committed >= majority && clusterSize - replicated - unavailable < majority;

    public readonly int ClusterSize => clusterSize;

    public readonly int Majority => majority;

    public readonly bool TryGetConsensus(out bool consensusReached)
    {
        if (IsUnavailable)
        {
            consensusReached = false;
        }
        else if (IsCommitted || IsReplicated)
        {
            consensusReached = true;
        }
        else
        {
            Unsafe.SkipInit(out consensusReached);
            return false;
        }

        return true;
    }

    public void OnReplicated() => replicated++;

    public void OnCommitted() => committed++;

    public void Unavailable() => unavailable++;
}