using System.Diagnostics;

namespace DotNext.Net.Cluster.Consensus.Raft.ReplicationUtils;

using Buffers;

partial class ReplicationBarrier
{
    private ReplicationResult Merge(int quorum, bool hasConsensus)
        => new(hasConsensus ? MergeConsensus(quorum) : MergeNoConsensus(quorum), quorum);

    private MemberResult MergeConsensus(int quorum)
    {
        Debug.Assert((uint)quorum <= (uint)ClusterSize);
        Debug.Assert(quorum >= counters.Majority);

        using var indexBuffer = (uint)quorum <= (uint)SpanOwner<long>.StackallocThreshold
            ? stackalloc long[quorum]
            : new SpanOwner<long>(quorum);

        for (var i = 0; i < quorum; i++)
        {
            ref readonly var result = ref this[i];
            Debug.Assert(result is { IsCanceled: false, Term: null });

            indexBuffer[i] = result.ReplicatedIndex.GetValueOrDefault(0L);
        }

        return MemberResult.Replicated(GetCommitIndex(indexBuffer.Span, counters.Majority));

        static long GetCommitIndex(Span<long> indices, int majority)
        {
            indices.Sort();
            return indices[^majority];
        }
    }

    private MemberResult MergeNoConsensus(int quorum)
    {
        Debug.Assert((uint)quorum <= (uint)ClusterSize);

        for (var i = 0; i < quorum; i++)
        {
            ref readonly var result = ref this[i];
            if (result.IsCanceled || result.Term is not null)
                return result;
        }

        return MemberResult.Unavailable;
    }
}