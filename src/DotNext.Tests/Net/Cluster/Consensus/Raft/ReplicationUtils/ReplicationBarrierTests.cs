namespace DotNext.Net.Cluster.Consensus.Raft.ReplicationUtils;

public class ReplicationBarrierTests : Test
{
    [Fact]
    public static async Task CheckMixedResponses()
    {
        var barrier = new ReplicationBarrier();
        var task = barrier.WaitAsync(7, 0L).AsTask();

        True(barrier.SetResult(MemberResult.Replicated(10)));
        True(barrier.SetResult(MemberResult.Replicated(10)));
        True(barrier.SetResult(MemberResult.Replicated(0)));
        True(barrier.SetResult(MemberResult.Replicated(0)));
        False(barrier.IsCompleted);

        True(barrier.SetResult(MemberResult.Replicated(10)));
        True(barrier.SetResult(MemberResult.Replicated(0)));
        True(barrier.SetResult(MemberResult.Replicated(0)));
        True(barrier.IsCompleted);

        Equal(new(MemberResult.Replicated(0), 7), await task.WaitAsync(TestToken));
    }

    [Fact]
    public static async Task CheckReplicatedMajority()
    {
        var barrier = new ReplicationBarrier();
        var task = barrier.WaitAsync(7, 0L).AsTask();

        True(barrier.SetResult(MemberResult.Replicated(0)));
        True(barrier.SetResult(MemberResult.Replicated(0)));
        True(barrier.SetResult(MemberResult.Replicated(0)));
        True(barrier.SetResult(MemberResult.Replicated(0)));
        True(barrier.IsCompleted);

        False(barrier.SetResult(MemberResult.Replicated(0)));

        Equal(new(MemberResult.Replicated(0), 4), await task.WaitAsync(TestToken));
    }

    [Fact]
    public static async Task CheckNoResponseMajority()
    {
        var barrier = new ReplicationBarrier();
        var task = barrier.WaitAsync(7, 0L).AsTask();

        True(barrier.SetResult(MemberResult.Unavailable));
        True(barrier.SetResult(MemberResult.Unavailable));
        True(barrier.SetResult(MemberResult.Unavailable));
        True(barrier.SetResult(MemberResult.Unavailable));
        False(barrier.SetResult(MemberResult.Unavailable));
        True(barrier.IsCompleted);

        Equal(new(MemberResult.Unavailable, 4), await task.WaitAsync(TestToken));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(100)]
    public static async Task Overflow(int expectedCount)
    {
        var barrier = new ReplicationBarrier();
        var task = barrier.WaitAsync(expectedCount, 0L).AsTask();

        for (var i = 0; i < expectedCount; i++)
        {
            barrier.SetResult(MemberResult.Replicated(0));
        }

        var result = await task.WaitAsync(TestToken);
        Equal(expectedCount / 2 + 1, result.Quorum);
        NotNull(result.ReplicatedIndex);
    }

    [Fact]
    public static async Task ConsensusFor3()
    {
        var barrier = new ReplicationBarrier();
        var task = barrier.WaitAsync(clusterSize: 3, 0L).AsTask();
        True(barrier.SetResult(MemberResult.Unavailable));
        True(barrier.SetResult(MemberResult.Replicated(0)));
        True(barrier.SetResult(MemberResult.Replicated(2L)));

        var result = await task.WaitAsync(TestToken);
        NotNull(result.ReplicatedIndex);
    }

    [Fact]
    public static async Task NoConsensusFor3()
    {
        var barrier = new ReplicationBarrier();
        var task = barrier.WaitAsync(clusterSize: 3, 0L).AsTask();
        True(barrier.SetResult(MemberResult.Unavailable));
        True(barrier.SetResult(MemberResult.Replicated(2L)));
        True(barrier.SetResult(MemberResult.Unavailable));

        var result = await task.WaitAsync(TestToken);
        Null(result.ReplicatedIndex);
    }

    [Fact]
    public static async Task ConsensusFor2()
    {
        var barrier = new ReplicationBarrier();
        var task = barrier.WaitAsync(clusterSize: 2, 0L).AsTask();
        True(barrier.SetResult(MemberResult.Replicated(0)));
        True(barrier.SetResult(MemberResult.Replicated(2L)));

        var result = await task.WaitAsync(TestToken);
        NotNull(result.ReplicatedIndex);
    }

    [Fact]
    public static async Task NoConsensusFor2()
    {
        var barrier = new ReplicationBarrier();
        var task = barrier.WaitAsync(clusterSize: 2, 0L).AsTask();
        True(barrier.SetResult(MemberResult.Replicated(2L)));
        True(barrier.SetResult(MemberResult.Unavailable));

        var result = await task.WaitAsync(TestToken);
        Null(result.ReplicatedIndex);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(6)]
    public static async Task EarlyNoConsensusForEvenCluster(int clusterSize)
    {
        var barrier = new ReplicationBarrier();
        var task = barrier.WaitAsync(clusterSize, 0L).AsTask();
        for (var i = 0; i < clusterSize / 2; i++)
        {
            False(barrier.IsCompleted);
            True(barrier.SetResult(MemberResult.Unavailable));
        }

        True(barrier.IsCompleted);

        var result = await task.WaitAsync(TestToken);
        Null(result.ReplicatedIndex);
        Null(result.HigherTerm);
        False(result.IsCanceled);
        Equal(clusterSize / 2, result.Quorum);
    }

    [Fact]
    public static async Task NoConsensusFor4()
    {
        var barrier = new ReplicationBarrier();
        var task = barrier.WaitAsync(clusterSize: 4, 0L).AsTask();
        True(barrier.SetResult(MemberResult.Replicated(2L)));
        True(barrier.SetResult(MemberResult.Unavailable));
        True(barrier.SetResult(MemberResult.Replicated(0)));
        False(barrier.IsCompleted);
        True(barrier.SetResult(MemberResult.Unavailable));

        var result = await task.WaitAsync(TestToken);
        Null(result.ReplicatedIndex);
    }

    // 0 means a response without the replicated index (Touched)
    [Theory]
    [InlineData(5, new[] { 14L, 14L, 10L }, 10L)]
    [InlineData(5, new[] { 14L, 14L, 14L }, 14L)]
    [InlineData(5, new[] { 14L, 14L, 0L, 10L }, 10L)]
    [InlineData(5, new[] { 14L, 14L, 0L, 14L }, 14L)]
    [InlineData(5, new[] { 14L, 14L, 0L, 0L, 0L }, 0L)]
    [InlineData(5, new[] { 14L, 13L, 12L }, 12L)]
    [InlineData(6, new[] { 14L, 14L, 14L, 10L }, 10L)]
    [InlineData(6, new[] { 14L, 14L, 14L, 14L }, 14L)]
    [InlineData(6, new[] { 14L, 14L, 14L, 0L, 14L }, 14L)]
    [InlineData(4, new[] { 14L, 14L, 10L }, 10L)]
    [InlineData(4, new[] { 14L, 0L, 14L, 14L }, 14L)]
    [InlineData(3, new[] { 14L, 10L }, 10L)]
    [InlineData(3, new[] { 14L, 14L }, 14L)]
    [InlineData(3, new[] { 14L, 0L, 14L }, 14L)]
    [InlineData(2, new[] { 14L, 10L }, 10L)]
    [InlineData(1, new[] { 14L }, 14L)]
    [InlineData(7, new[] { 14L, 14L, 14L, 10L }, 10L)]
    [InlineData(7, new[] { 14L, 14L, 14L, 14L }, 14L)]
    public static async Task MergeCommitIndex(int clusterSize, long[] indices, long expected)
    {
        var barrier = new ReplicationBarrier();
        var task = barrier.WaitAsync(clusterSize, 0L).AsTask();

        // every response must contribute, i.e. the round completes exactly on the last one
        foreach (var index in indices)
        {
            False(barrier.IsCompleted);
            True(barrier.SetResult(index > 0L ? MemberResult.Replicated(index) : MemberResult.Replicated(0)));
        }

        var result = await task.WaitAsync(TestToken);
        Equal(indices.Length, result.Quorum);
        Equal(expected, result.ReplicatedIndex);
    }

    [Fact]
    public static async Task RegressionIssue319()
    {
        // leader and one follower hold 14, the follower that received the snapshot holds 10
        var barrier = new ReplicationBarrier();
        var task = barrier.WaitAsync(clusterSize: 5, checkpointIndex: 14L).AsTask();

        True(barrier.SetResult(MemberResult.Replicated(14L)));
        True(barrier.SetResult(MemberResult.Replicated(14L)));
        True(barrier.SetResult(MemberResult.Replicated(10L)));
        True(barrier.IsCompleted);

        var result = await task.WaitAsync(TestToken);
        Equal(3, result.Quorum);

        // only 2 of 5 members hold 14
        Equal(10L, result.ReplicatedIndex);
    }

    [Fact]
    public static async Task MergeHigherTerm()
    {
        var barrier = new ReplicationBarrier();
        var task = barrier.WaitAsync(clusterSize: 3, 0L).AsTask();

        True(barrier.SetResult(MemberResult.Replicated(2L)));
        True(barrier.SetResult(MemberResult.HigherTermDetected(42L)));

        var result = await task.WaitAsync(TestToken);
        Null(result.ReplicatedIndex);
        Equal(42L, result.HigherTerm);
        False(result.IsCanceled);
    }

    [Fact]
    public static async Task MergeCanceled()
    {
        var barrier = new ReplicationBarrier();
        var task = barrier.WaitAsync(clusterSize: 3, 0L).AsTask();

        True(barrier.SetResult(MemberResult.Replicated(2L)));
        True(barrier.SetResult(MemberResult.Canceled));

        var result = await task.WaitAsync(TestToken);
        Null(result.ReplicatedIndex);
        Null(result.HigherTerm);
        True(result.IsCanceled);
    }

    [Fact]
    public static async Task MergeNoConsensus()
    {
        var barrier = new ReplicationBarrier();
        var task = barrier.WaitAsync(clusterSize: 3, 0L).AsTask();

        True(barrier.SetResult(MemberResult.Replicated(2L)));
        True(barrier.SetResult(MemberResult.Unavailable));
        True(barrier.SetResult(MemberResult.Unavailable));

        var result = await task.WaitAsync(TestToken);
        Null(result.ReplicatedIndex);
        Null(result.HigherTerm);
        False(result.IsCanceled);
    }

    [Fact]
    public static async Task MergeSingleMember()
    {
        var barrier = new ReplicationBarrier();

        // Unavailable
        var task = barrier.WaitAsync(clusterSize: 1, 0L).AsTask();
        True(barrier.SetResult(MemberResult.Unavailable));
        var result = await task.WaitAsync(TestToken);
        Null(result.ReplicatedIndex);
        Null(result.HigherTerm);
        False(result.IsCanceled);
        barrier.Reuse();

        // Touched
        task = barrier.WaitAsync(clusterSize: 1, 0L).AsTask();
        True(barrier.SetResult(MemberResult.Replicated(0)));
        result = await task.WaitAsync(TestToken);
        Equal(0L, result.ReplicatedIndex);
        Null(result.HigherTerm);
        False(result.IsCanceled);
        barrier.Reuse();

        // Higher term
        task = barrier.WaitAsync(clusterSize: 1, 0L).AsTask();
        True(barrier.SetResult(MemberResult.HigherTermDetected(10L)));
        result = await task.WaitAsync(TestToken);
        Null(result.ReplicatedIndex);
        Equal(10L, result.HigherTerm);
        False(result.IsCanceled);
        barrier.Reuse();

        // Canceled
        task = barrier.WaitAsync(clusterSize: 1, 0L).AsTask();
        True(barrier.SetResult(MemberResult.Canceled));
        result = await task.WaitAsync(TestToken);
        Null(result.ReplicatedIndex);
        Null(result.HigherTerm);
        True(result.IsCanceled);
    }
}