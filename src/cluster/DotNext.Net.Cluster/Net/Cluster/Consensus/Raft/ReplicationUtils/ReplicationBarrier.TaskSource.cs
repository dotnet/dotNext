using System.Threading.Tasks.Sources;

namespace DotNext.Net.Cluster.Consensus.Raft.ReplicationUtils;

partial class ReplicationBarrier : IValueTaskSource<ReplicationResult>
{
    private ManualResetValueTaskSourceCore<ReplicationResult> completion = new() { RunContinuationsAsynchronously = true };

    ReplicationResult IValueTaskSource<ReplicationResult>.GetResult(short token) => completion.GetResult(token);

    ValueTaskSourceStatus IValueTaskSource<ReplicationResult>.GetStatus(short token)
        => completion.GetStatus(token);

    void IValueTaskSource<ReplicationResult>.OnCompleted(Action<object?> continuation, object? obj, short token,
        ValueTaskSourceOnCompletedFlags flags)
        => completion.OnCompleted(continuation, obj, token, flags);
}