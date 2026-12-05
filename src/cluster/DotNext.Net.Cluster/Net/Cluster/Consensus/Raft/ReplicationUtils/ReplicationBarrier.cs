using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace DotNext.Net.Cluster.Consensus.Raft.ReplicationUtils;

/// <summary>
/// Represents the replication barrier that collects the replication results
/// from the individual cluster members.
/// </summary>
internal partial class ReplicationBarrier
{
    // This number must be reasonable to hold realistic number of cluster member responses.
    // For Raft, the typical number of nodes is 3, 5 or 7.
    private const int InlineBufferSize = 9;

    private readonly Lock syncRoot = new();
    private InlineArray9<MemberResult> inlineResults;
    private MemberResult[]? extraResults;
    private int writePos;
    private ReplicationState counters;
    private Status status;

    public ValueTask<ReplicationResult> WaitAsync(int clusterSize, long checkpointIndex)
    {
        Debug.Assert(clusterSize > 0);

        counters = new(clusterSize);
        writePos = 0;
        Checkpoint = checkpointIndex;

        if (clusterSize > InlineBufferSize)
        {
            clusterSize -= InlineBufferSize;

            if (extraResults is null || extraResults.Length < clusterSize)
                extraResults = new MemberResult[clusterSize];
        }

        return new(this, completion.Version);
    }

    private int ClusterSize => counters.ClusterSize;

    public long Checkpoint { get; private set; }

    public bool IsCompleted
    {
        get
        {
            var result = status;
            Volatile.ReadBarrier();

            return result >= Status.Completed;
        }
    }

    /// <summary>
    /// Contributes the member response to the quorum.
    /// </summary>
    /// <param name="result">The member result; or <see cref="MemberResult.Unavailable"/> if the member is not available.</param>
    /// <returns>
    /// <see langword="true"/> if a response is a contribution to the quorum;
    /// <see langword="false"/> if the response is discarded.
    /// </returns>
    public bool SetResult(in MemberResult? result)
    {
        bool consensusReached;
        int writtenCount;
        lock (syncRoot)
        {
            GetResultSlot(writePos++) = result ?? MemberResult.Touched;

            switch (status)
            {
                case Status.Active:
                    if (!result.Analyze(ref counters))
                    {
                        consensusReached = false;
                    }
                    else if (!counters.TryGetConsensus(out consensusReached))
                    {
                        return true;
                    }

                    status = Status.Completed;
                    writtenCount = writePos;
                    break;
                case Status.CompletedAndConsumed when writePos == ClusterSize:
                    Reset();
                    goto reused;
                default:
                    return false;
            }
        }

        completion.SetResult(new(writtenCount, consensusReached));
        return true;

        reused:
        ReuseCore();
        return false;
    }

    private void Reset()
    {
        Debug.Assert(syncRoot.IsHeldByCurrentThread);
        
        completion.Reset();
        status = Status.Active;
        ClearResults();
    }

    private void ClearResults()
    {
        Span<MemberResult> results = inlineResults;
        Span<MemberResult> extra;
        if (counters.ClusterSize <= InlineBufferSize)
        {
            results = results.Slice(0, ClusterSize);
            extra = default;
        }
        else
        {
            extra = extraResults.AsSpan(0, ClusterSize - InlineBufferSize);
        }

        results.Clear();
        extra.Clear();
    }

    protected virtual void ReuseCore()
    {
    }

    public void Reuse()
    {
        bool canBeReused;
        lock (syncRoot)
        {
            status = Status.CompletedAndConsumed;
            canBeReused = writePos == ClusterSize;
            if (canBeReused)
            {
                Reset();
            }
        }

        if (canBeReused)
            ReuseCore();
    }

    private ref MemberResult GetResultSlot(int index)
    {
        Debug.Assert((uint)index < (uint)ClusterSize);

        Span<MemberResult> results;
        if (index < InlineBufferSize)
        {
            results = inlineResults;
        }
        else
        {
            index -= InlineBufferSize;
            results = extraResults;
        }

        return ref results[index];
    }

    public ref readonly MemberResult this[int index] => ref GetResultSlot(index);

    private enum Status : byte
    {
        Active = 0,
        Completed = 1,
        CompletedAndConsumed = 2,
    }
}

file static class MemberResultExtensions
{
    public static bool Analyze(this in MemberResult? result, ref ReplicationState state)
    {
        if (result.HasValue)
            return Nullable.GetValueRefOrDefaultRef(in result).Apply(ref state);

        state.Unavailable();
        return true;
    }
}