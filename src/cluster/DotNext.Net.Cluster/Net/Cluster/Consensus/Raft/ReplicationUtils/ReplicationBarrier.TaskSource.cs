using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks.Sources;

namespace DotNext.Net.Cluster.Consensus.Raft.ReplicationUtils;

partial class ReplicationBarrier : IValueTaskSource<ReplicationResult>
{
    private ManualResetValueTaskSourceCore<int> completion = new() { RunContinuationsAsynchronously = true };

    ReplicationResult IValueTaskSource<ReplicationResult>.GetResult(short token)
    {
        var (quorum, hasConsensus) = GetResult(token);
        return Merge(quorum, hasConsensus);
    }

    ValueTaskSourceStatus IValueTaskSource<ReplicationResult>.GetStatus(short token)
        => completion.GetStatus(token);

    void IValueTaskSource<ReplicationResult>.OnCompleted(Action<object?> continuation, object? obj, short token,
        ValueTaskSourceOnCompletedFlags flags)
        => completion.OnCompleted(continuation, obj, token, flags);

    private void SetResult(int replicatedCount, bool hasConsensus)
    {
        Debug.Assert(replicatedCount >= 0);

        completion.SetResult(replicatedCount | Unsafe.BitCast<bool, byte>(hasConsensus) << 31);
    }

    private (int Quorum, bool HasConsensus) GetResult(short token)
    {
        var result = completion.GetResult(token);
        return new()
        {
            Quorum = result & int.MaxValue,
            HasConsensus = result < 0,
        };
    }
}