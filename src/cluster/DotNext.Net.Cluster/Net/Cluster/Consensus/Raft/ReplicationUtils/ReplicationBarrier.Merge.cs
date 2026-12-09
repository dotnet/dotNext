namespace DotNext.Net.Cluster.Consensus.Raft.ReplicationUtils;

using Buffers;

partial class ReplicationBarrier
{
    public MemberResult Merge(ReplicationResult result)
        => Merge(result.Quorum);

    private MemberResult Merge(int quorum)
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

        return MemberResult.Replicated(GetCommitIndex(indexBuffer.Span, counters.Majority));

        static long GetCommitIndex(Span<long> indices, int majority)
        {
            indices.Sort();
            return indices[^majority];
        }
    }
}