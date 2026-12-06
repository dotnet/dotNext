namespace DotNext.Net.Cluster.Consensus.Raft.ReplicationUtils;

using Buffers;

partial class ReplicationBarrier
{
    public MemberResult Merge(ReplicationResult result)
        => Merge(result.Quorum, result.HasConsensus);

    private MemberResult Merge(int quorum, bool hasConsensus)
    {
        using var indexBuffer = (uint)quorum <= (uint)SpanOwner<long>.StackallocThreshold
            ? stackalloc long[quorum]
            : new SpanOwner<long>(quorum);

        for (var i = 0; i < quorum; i++)
        {
            var result = this[i];
            if (result is { IsCanceled: true } or { Term: not null })
                return result;

            indexBuffer[i] = result.ReplicatedIndex;
        }

        return hasConsensus
            ? MemberResult.Replicated(GetCommitIndex(indexBuffer.Span, counters.Majority))
            : MemberResult.Touched;

        static long GetCommitIndex(Span<long> indices, int majority)
        {
            indices.Sort();
            return indices[^majority];
        }
    }
}