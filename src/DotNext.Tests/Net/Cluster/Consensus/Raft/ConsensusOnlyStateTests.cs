using System.Reflection;

namespace DotNext.Net.Cluster.Consensus.Raft;

using LogEntryConsumer = IO.Log.LogEntryConsumer<IRaftLogEntry, Missing>;
using LogEntryList = IO.Log.LogEntryProducer<IRaftLogEntry>;

public sealed class ConsensusOnlyStateTests : Test
{
    [Fact]
    public static async Task RaftPersistentState()
    {
        IPersistentState auditTrail = new ConsensusOnlyState();
        await auditTrail.UpdateTermAsync(10, false, TestToken);
        Equal(10, auditTrail.Term);
        await auditTrail.IncrementTermAsync(default, TestToken);
        Equal(11, auditTrail.Term);
    }

    [Fact]
    public static async Task EmptyLogEntry()
    {
        IPersistentState auditTrail = new ConsensusOnlyState();
        await auditTrail.AppendAsync(new EmptyLogEntry { Term = 10 }, TestToken);
        Equal(1, auditTrail.LastEntryIndex);
        await auditTrail.CommitAsync(1L, TestToken);
        Equal(1, auditTrail.LastCommittedEntryIndex);
        Func<IReadOnlyList<IRaftLogEntry>, long?, CancellationToken, ValueTask<Missing>> checker = static (entries, snapshotIndex, token) =>
        {
            Equal(1, snapshotIndex);
            Equal(10, entries[0].Term);
            Equal(0, entries[0].Length);
            True(entries[0].IsReusable);
            True(entries[0].IsSnapshot);
            return default;
        };
        await auditTrail.ReadAsync(new LogEntryConsumer(checker), 1L, auditTrail.LastEntryIndex, TestToken);
    }

    [Fact]
    public static async Task Appending()
    {
        IPersistentState auditTrail = new ConsensusOnlyState();
        Equal(0, auditTrail.LastEntryIndex);
        Equal(0, auditTrail.LastCommittedEntryIndex);
        var entry1 = new EmptyLogEntry { Term = 41 };
        var entry2 = new EmptyLogEntry { Term = 42 };
        Equal(1L, await auditTrail.AppendAsync(entry1, TestToken));
        Equal(2L, await auditTrail.AppendAsync(entry2, TestToken));
        Equal(0, auditTrail.LastCommittedEntryIndex);
        Equal(2, auditTrail.LastEntryIndex);
        Func<IReadOnlyList<IRaftLogEntry>, long?, CancellationToken, ValueTask<Missing>> checker = static (entries, snapshotIndex, _) =>
        {
            Null(snapshotIndex);
            Equal(2, entries.Count);
            Equal(41, entries[0].Term);
            False(entries[0].IsSnapshot);
            Equal(42, entries[1].Term);
            False(entries[1].IsSnapshot);
            return default;
        };
        await auditTrail.ReadAsync(new LogEntryConsumer(checker), 1, 2, CancellationToken.None);
        //now replace entry at index 2 with new entry
        entry2 = new EmptyLogEntry { Term = 43 };
        await auditTrail.AppendAsync(entry2, 2, TestToken);
        checker = static (entries, snapshotIndex, _) =>
        {
            Null(snapshotIndex);
            Equal(2, entries.Count);
            Equal(41, entries[0].Term);
            False(entries[0].IsSnapshot);
            Equal(43, entries[1].Term);
            False(entries[1].IsSnapshot);
            return default;
        };
        await auditTrail.ReadAsync(new LogEntryConsumer(checker), 1, 2, CancellationToken.None);
        Equal(2, auditTrail.LastEntryIndex);
        Equal(0, auditTrail.LastCommittedEntryIndex);
        //commit all entries
        Equal(2, await auditTrail.CommitAsync(auditTrail.LastEntryIndex, CancellationToken.None));
        await auditTrail.WaitForApplyAsync(2, TestToken);
        Equal(2, auditTrail.LastCommittedEntryIndex);
        //check overlapping with committed entries
        await ThrowsAsync<InvalidOperationException>(() => auditTrail.AppendAsync(new LogEntryList(entry1, entry2), 2, token: TestToken).AsTask());
        await auditTrail.AppendAsync(new LogEntryList(entry1, entry2), 2, true, TestToken);
        Equal(3, auditTrail.LastEntryIndex);
        Equal(2, auditTrail.LastCommittedEntryIndex);
        checker = static (entries, snapshotIndex, _) =>
        {
            NotNull(snapshotIndex);
            Equal(2, snapshotIndex);
            Equal(2, entries.Count);
            Equal(2, entries.Count());
            Equal(43, entries[0].Term);
            True(entries[0].IsSnapshot);
            Equal(43, entries[1].Term);
            False(entries[1].IsSnapshot);
            return default;
        };
        await auditTrail.ReadAsync(new LogEntryConsumer(checker), 1, 3, TestToken);
    }

    // last entry is at index 3, term 2
    private static async ValueTask<IPersistentState> CreateAuditTrailAsync(CancellationToken token)
    {
        IPersistentState auditTrail = new ConsensusOnlyState();
        await auditTrail.AppendAsync(new EmptyLogEntry { Term = 1L }, token);
        await auditTrail.AppendAsync(new EmptyLogEntry { Term = 1L }, token);
        await auditTrail.AppendAsync(new EmptyLogEntry { Term = 2L }, token);

        Equal(3L, auditTrail.LastEntryIndex);
        Equal(2L, await auditTrail.GetTermAsync(auditTrail.LastEntryIndex, token));
        return auditTrail;
    }

    [Fact]
    public static async Task HigherTermShorterLogIsUpToDate()
    {
        var auditTrail = await CreateAuditTrailAsync(TestToken);

        True(await auditTrail.IsUpToDateAsync(2L, 3L, TestToken));
    }

    [Fact]
    public static async Task StaleCandidateIsRejected()
    {
        var auditTrail = await CreateAuditTrailAsync(TestToken);

        False(await auditTrail.IsUpToDateAsync(8L, 1L, TestToken));
    }

    [Theory]
    [InlineData(3L, 2L, true)]  // same term, same length
    [InlineData(4L, 2L, true)]  // same term, longer log
    [InlineData(2L, 2L, false)] // same term, shorter log
    [InlineData(3L, 3L, true)]  // higher term, same length
    [InlineData(2L, 3L, true)]  // higher term, shorter log
    [InlineData(100L, 1L, false)] // lower term, longer log
    [InlineData(0L, 0L, false)] // empty candidate vs non-empty log
    public static async Task UpToDateMatchesRaftLexicographicRule(long lastLogIndex, long lastLogTerm, bool expected)
    {
        var auditTrail = await CreateAuditTrailAsync(TestToken);

        Equal(expected, await auditTrail.IsUpToDateAsync(lastLogIndex, lastLogTerm, TestToken));
    }

    [Fact]
    public static async Task EmptyLocalLogIsUpToDate()
    {
        IPersistentState auditTrail = new ConsensusOnlyState();

        Equal(0L, auditTrail.LastEntryIndex);
        Equal(0L, await auditTrail.GetTermAsync(0L, TestToken));

        True(await auditTrail.IsUpToDateAsync(0L, 0L, TestToken));
        True(await auditTrail.IsUpToDateAsync(1L, 0L, TestToken));
        True(await auditTrail.IsUpToDateAsync(0L, 1L, TestToken));
        False(await auditTrail.IsUpToDateAsync(0L, -1L, TestToken));
    }

    [Fact]
    public static async Task RejectLowerTermOnTailAppend()
    {
        IPersistentState auditTrail = new ConsensusOnlyState();

        Equal(1L, await auditTrail.AppendAsync(new EmptyLogEntry { Term = 10L }, TestToken));

        var ex = await ThrowsAsync<TermViolationException>(auditTrail.AppendAsync(new EmptyLogEntry { Term = 9L }, TestToken).AsTask);
        Equal(9L, ex.ActualTerm);
        Equal(10L, ex.ExpectedTerm);
        Equal(1L, auditTrail.LastEntryIndex);

        ex = await ThrowsAsync<TermViolationException>(auditTrail.AppendAsync(new EmptyLogEntry { Term = 9L }, 2L, TestToken).AsTask);
        Equal(9L, ex.ActualTerm);
        Equal(10L, ex.ExpectedTerm);

        ex = await ThrowsAsync<TermViolationException>(auditTrail.AppendAsync(new LogEntryList(new EmptyLogEntry { Term = 10L }, new EmptyLogEntry { Term = 9L }), 2L, token: TestToken).AsTask);
        Equal(9L, ex.ActualTerm);
        Equal(10L, ex.ExpectedTerm);
        Equal(1L, auditTrail.LastEntryIndex);

        // Overwrite uncommitted index 1 with lower term
        await auditTrail.AppendAsync(new EmptyLogEntry { Term = 9L }, 1L, TestToken);
        Equal(1L, auditTrail.LastEntryIndex);
        Equal(2L, await auditTrail.AppendAsync(new EmptyLogEntry { Term = 9L }, TestToken));
        Equal(2L, await auditTrail.CommitAsync(2L, TestToken));

        // Committed tail term must still be enforced
        ex = await ThrowsAsync<TermViolationException>(auditTrail.AppendAsync(new EmptyLogEntry { Term = 8L }, TestToken).AsTask);
        Equal(8L, ex.ActualTerm);
        Equal(9L, ex.ExpectedTerm);

        // Snapshot updates lastTerm
        await auditTrail.AppendAsync(new EmptyLogEntry { Term = 12L, IsSnapshot = true }, 5L, TestToken);
        ex = await ThrowsAsync<TermViolationException>(auditTrail.AppendAsync(new EmptyLogEntry { Term = 11L }, TestToken).AsTask);
        Equal(11L, ex.ActualTerm);
        Equal(12L, ex.ExpectedTerm);
        Equal(6L, await auditTrail.AppendAsync(new EmptyLogEntry { Term = 12L }, TestToken));
    }
}