namespace DotNext.Net.Cluster.Consensus.Raft.ReplicationUtils;

public sealed class MemberResultTests : Test
{
    [Theory]
    [InlineData(long.MinValue)]
    [InlineData(-1L)]
    [InlineData(0L)]
    [InlineData(20L)]
    [InlineData(long.MaxValue)]
    public static void HigherTermResult(long term)
    {
        var result = MemberResult.HigherTermDetected(term);
        Equal(term, result.Term);
        Null(result.ReplicatedIndex);
        False(result.IsCanceled);
    }

    [Fact]
    public static void CanceledResult()
    {
        var result = MemberResult.Canceled;
        Null(result.Term);
        Null(result.ReplicatedIndex);
        True(result.IsCanceled);
    }

    [Fact]
    public static void CommitIndexResult()
    {
        var result = MemberResult.Replicated(20L);
        Null(result.Term);
        Equal(20L, result.ReplicatedIndex);
        False(result.IsCanceled);
    }

    [Fact]
    public static void TouchedResult()
    {
        var result = MemberResult.Touched;
        Null(result.Term);
        Equal(0L, result.ReplicatedIndex);
        False(result.IsCanceled);
        Equal(result, MemberResult.Replicated(0L));
    }

    [Fact]
    public static void UnavailableResult()
    {
        var result = MemberResult.Unavailable;
        Null(result.Term);
        Null(result.ReplicatedIndex);
        False(result.IsCanceled);
        Equal(default, result);
    }
}