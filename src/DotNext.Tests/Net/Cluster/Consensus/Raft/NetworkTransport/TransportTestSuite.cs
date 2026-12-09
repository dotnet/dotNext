using System.Collections.Immutable;
using System.Net;

namespace DotNext.Net.Cluster.Consensus.Raft.NetworkTransport;

using Buffers;
using Diagnostics;
using IO;
using IO.Log;
using StateMachine;

public abstract class TransportTestSuite : RaftTest
{
    private sealed class BufferedEntry : TestTransferObject, IRaftLogEntry
    {
        internal BufferedEntry(long term, bool isSnapshot, byte[] content)
            : base(content)
        {
            Term = term;
            IsSnapshot = isSnapshot;
        }

        public long Term { get; }

        public bool IsSnapshot { get; }

    }

    public enum ReceiveEntriesBehavior
    {
        ReceiveAll = 0,
        ReceiveFirst,
        DropAll,
        DropFirst
    }

    private sealed class LocalMember : Assert, ILocalMember
    {
        internal readonly IList<BufferedEntry> ReceivedEntries = new List<BufferedEntry>();
        internal ReceiveEntriesBehavior Behavior;
        internal byte[] ReceivedConfiguration = [];
        internal long ReceivedConfigurationVersion = -1L;
        internal TimeSpan VoteDelay;
        private readonly ClusterMemberId localId = Random.Shared.Next<ClusterMemberId>();

        internal LocalMember(bool smallAmountOfMetadata = false)
        {
            var metadata = ImmutableDictionary.CreateBuilder<string, string>();
            if (smallAmountOfMetadata)
                metadata.Add("a", "b");
            else
            {
                const string allowedChars = Alphabet + Numbers;
                for (var i = 0; i < 20; i++)
                    metadata.Add(string.Concat("key", i.ToString()), Random.Shared.GetString(allowedChars, 20));
            }
            Metadata = metadata.ToImmutableDictionary();
        }

        ref readonly ClusterMemberId ILocalMember.Id => ref localId;

        bool ILocalMember.IsLeader(IRaftClusterMember member) => throw new NotImplementedException();

        ValueTask<bool> ILocalMember.ResignAsync(CancellationToken token) => ValueTask.FromResult(true);

        async ValueTask<Result<ReplicationStatus>> ILocalMember.AppendEntriesAsync<TEntry>(ClusterMemberId sender, long senderTerm, ILogEntryProducer<TEntry> entries, long prevLogIndex, long prevLogTerm, long commitIndex, int stateVersion, CancellationToken token)
        {
            Equal(0, stateVersion);
            Equal(42L, senderTerm);
            Equal(1, prevLogIndex);
            Equal(56L, prevLogTerm);
            Equal(10, commitIndex);

            byte[] buffer;
            var lastIndex = prevLogIndex + entries.RemainingCount;
            switch (Behavior)
            {
                case ReceiveEntriesBehavior.ReceiveAll:
                    while (await entries.MoveNextAsync())
                    {
                        True(entries.Current.Length.HasValue);
                        buffer = await entries.Current.ToByteArrayAsync(null, token);
                        ReceivedEntries.Add(new BufferedEntry(entries.Current.Term, entries.Current.IsSnapshot, buffer));
                    }
                    break;
                case ReceiveEntriesBehavior.DropAll:
                    break;
                case ReceiveEntriesBehavior.ReceiveFirst:
                    True(await entries.MoveNextAsync());
                    buffer = await entries.Current.ToByteArrayAsync(null, token);
                    ReceivedEntries.Add(new BufferedEntry(entries.Current.Term, entries.Current.IsSnapshot, buffer));
                    break;
                case ReceiveEntriesBehavior.DropFirst:
                    True(await entries.MoveNextAsync());
                    True(await entries.MoveNextAsync());
                    buffer = await entries.Current.ToByteArrayAsync(null, token);
                    ReceivedEntries.Add(new BufferedEntry(entries.Current.Term, entries.Current.IsSnapshot, buffer));
                    break;
            }

            return new()
            {
                Term = 43L,
                Value = new()
                {
                    Result = HeartbeatResult.ReplicatedWithLeaderTerm,
                    LastIndex = lastIndex,
                }
            };
        }

        async ValueTask<Result<HeartbeatResult>> ILocalMember.InstallSnapshotAsync<TSnapshot>(ClusterMemberId sender, long senderTerm, TSnapshot snapshot,
            long snapshotIndex, int stateVersion, CancellationToken token)
        {
            Equal(0, stateVersion);
            Equal(42L, senderTerm);
            Equal(10, snapshotIndex);
            True(snapshot.IsSnapshot);
            
            var buffer = await snapshot.ToByteArrayAsync(null, token);
            ReceivedEntries.Add(new BufferedEntry(snapshot.Term, snapshot.IsSnapshot, buffer));
            
            return new()
            {
                Term = 43L,
                Value = HeartbeatResult.ReplicatedWithLeaderTerm,
            };
        }

        async ValueTask<bool> ILocalMember.InstallConfigurationAsync<TConfiguration>(long senderTerm, TConfiguration configuration,
            long configurationVersion, CancellationToken token)
        {
            ReceivedConfigurationVersion = configurationVersion;
            ReceivedConfiguration = await configuration.ToByteArrayAsync(token: token).ConfigureAwait(false);
            return true;
        }

        async ValueTask<Result<bool>> ILocalMember.VoteAsync(ClusterMemberId sender, long term, long lastLogIndex, long lastLogTerm, int stateVersion, CancellationToken token)
        {
            True(token.CanBeCanceled);
            Equal(42L, term);
            Equal(1L, lastLogIndex);
            Equal(56L, lastLogTerm);
            Equal(0, stateVersion);

            if (VoteDelay > TimeSpan.Zero)
                await Task.Delay(VoteDelay, token);

            return new() { Term = 43L, Value = true };
        }

        ValueTask<Result<PreVoteResult>> ILocalMember.PreVoteAsync(ClusterMemberId sender, long term, long lastLogIndex, long lastLogTerm, int stateVersion, CancellationToken token)
        {
            True(token.CanBeCanceled);
            Equal(10L, term);
            Equal(2L, lastLogIndex);
            Equal(99L, lastLogTerm);
            Equal(0, stateVersion);
            return ValueTask.FromResult<Result<PreVoteResult>>(new() { Term = 44L, Value = PreVoteResult.Accepted });
        }

        ValueTask<long?> ILocalMember.SynchronizeAsync(long commitIndex, CancellationToken token)
        {
            Equal(long.MaxValue, commitIndex);
            return ValueTask.FromResult<long?>(42L);
        }

        public IReadOnlyDictionary<string, string> Metadata { get; }

        int ILocalMember.Version => 0;

        MemoryAllocator<byte> ILocalMember.MemoryAllocator => MemoryAllocator<byte>.ArrayPool;

        TimeSpan ILocalMember.this[TimeoutType timeout] => DefaultTimeout;
    }

    private protected static ILocalMember CreateLocalMember() => new LocalMember();

    private protected delegate IServer ServerFactory(ILocalMember localMember, EndPoint address, TimeSpan timeout);
    private protected delegate RaftClusterMember ClientFactory(EndPoint address, ILocalMember localMember, TimeSpan timeout);

    private protected async Task RequestResponseTest(ServerFactory serverFactory, ClientFactory clientFactory)
    {
        var timeout = DefaultTimeout;
        //prepare server
        var serverAddr = new IPEndPoint(IPAddress.Loopback, 3789);
        var member = new LocalMember();
        await using var server = serverFactory(member, serverAddr, timeout);
        await server.StartAsync(TestToken);

        //prepare client
        using var client = clientFactory(serverAddr, member, timeout);

        //Vote request
        var result = await client.As<IRaftClusterMember>().VoteAsync(42L, 1L, 56L, TestToken);
        True(result.Value);
        Equal(43L, result.Term);

        // PreVote request
        var preVote = await client.As<IRaftClusterMember>().PreVoteAsync(10L, 2L, 99L, TestToken);
        Equal(PreVoteResult.Accepted, preVote.Value);
        Equal(44L, preVote.Term);

        //Resign request
        True(await client.ResignAsync(TestToken));

        //Heartbeat request
        var appendEntries = await client.As<IRaftClusterMember>().AppendEntriesAsync<BufferedEntry, BufferedEntry[]>(42L, Array.Empty<BufferedEntry>(), 1L, 56L, 10L, TestToken);
        Equal(HeartbeatResult.ReplicatedWithLeaderTerm, appendEntries.Value.Result);
        Equal(43L, appendEntries.Term);
    }

    private protected async Task StressTestCore(ServerFactory serverFactory, ClientFactory clientFactory)
    {
        var timeout = DefaultTimeout;
        //prepare server
        var serverAddr = new IPEndPoint(IPAddress.Loopback, 3789);
        var member = new LocalMember();
        await using var server = serverFactory(member, serverAddr, timeout);
        await server.StartAsync(TestToken);
        //prepare client
        using var client = clientFactory(serverAddr, member, timeout);
        ICollection<Task<Result<bool>>> tasks = new LinkedList<Task<Result<bool>>>();
        for (var i = 0; i < 100; i++)
        {
            var task = client.As<IRaftClusterMember>().VoteAsync(42L, 1L, 56L, TestToken);
            tasks.Add(task);
        }

        await Task.WhenAll(tasks);

        All(tasks, static task =>
        {
            True(task.Result.Value);
            Equal(43L, task.Result.Term);
        });
    }

    private protected async Task RequestTimeoutTest(ServerFactory serverFactory, ClientFactory clientFactory)
    {
        var serverAddr = new IPEndPoint(IPAddress.Loopback, 3789);
        var serverTimeout = TimeSpan.FromMilliseconds(50D);
        var member = new LocalMember { VoteDelay = DefaultTimeout };
        await using var server = serverFactory(member, serverAddr, serverTimeout);
        await server.StartAsync(TestToken);

        using (var client = clientFactory(serverAddr, member, DefaultTimeout))
        {
            await ThrowsAsync<MemberUnavailableException>(
                () => client.As<IRaftClusterMember>().VoteAsync(42L, 1L, 56L, TestToken));
        }

        member.VoteDelay = TimeSpan.Zero;
        using var nextClient = clientFactory(serverAddr, member, DefaultTimeout);
        var result = await nextClient.As<IRaftClusterMember>().VoteAsync(42L, 1L, 56L, TestToken);
        True(result.Value);
        Equal(43L, result.Term);
    }

    private protected async Task MetadataRequestResponseTest(ServerFactory serverFactory, ClientFactory clientFactory, bool smallAmountOfMetadata)
    {
        var timeout = DefaultTimeout;
        //prepare server
        var member = new LocalMember(smallAmountOfMetadata);
        var serverAddr = new IPEndPoint(IPAddress.Loopback, 3789);
        await using var server = serverFactory(member, serverAddr, timeout);
        await server.StartAsync(TestToken);

        //prepare client
        using var client = clientFactory(serverAddr, member, timeout);
        Equal(member.Metadata, await client.GetMetadataAsync(refresh: true, TestToken));
        Equal(member.Metadata, client.TryGetMetadata());
    }

    private static void Equal(in BufferedEntry x, in BufferedEntry y)
    {
        Equal(x.Term, y.Term);
        Equal(x.IsSnapshot, y.IsSnapshot);
        Equal(x.Content.Span, y.Content.Span);
    }

    private protected async Task SendingLogEntriesTest(ServerFactory serverFactory, ClientFactory clientFactory, int payloadSize, ReceiveEntriesBehavior behavior, bool useEmptyEntry)
    {
        var timeout = DefaultTimeout;
        var member = new LocalMember(false) { Behavior = behavior };

        //prepare server
        var serverAddr = new IPEndPoint(IPAddress.Loopback, 3789);
        await using var server = serverFactory(member, serverAddr, timeout);
        await server.StartAsync(TestToken);

        //prepare client
        using var client = clientFactory(serverAddr, member, timeout);
        byte[] buffer;
        if (useEmptyEntry)
        {
            buffer = [];
        }
        else
        {
            Random.Shared.NextBytes(buffer = new byte[533]);
        }

        var entry1 = new BufferedEntry(10L, false, buffer);
        buffer = new byte[payloadSize];
        Random.Shared.NextBytes(buffer);
        var entry2 = new BufferedEntry(11L, true, buffer);

        var result = await client.As<IRaftClusterMember>().AppendEntriesAsync<BufferedEntry, BufferedEntry[]>(42L, [entry1, entry2], 1, 56, 10, TestToken);
        Equal(43L, result.Term);
        Equal(HeartbeatResult.ReplicatedWithLeaderTerm, result.Value.Result);
        switch (behavior)
        {
            case ReceiveEntriesBehavior.ReceiveAll:
                Equal(2, member.ReceivedEntries.Count);
                Equal(entry1, member.ReceivedEntries[0]);
                Equal(entry2, member.ReceivedEntries[1]);
                break;
            case ReceiveEntriesBehavior.ReceiveFirst:
                Single(member.ReceivedEntries);
                Equal(entry1, member.ReceivedEntries[0]);
                break;
            case ReceiveEntriesBehavior.DropFirst:
                Single(member.ReceivedEntries);
                Equal(entry2, member.ReceivedEntries[0]);
                break;
            case ReceiveEntriesBehavior.DropAll:
                Empty(member.ReceivedEntries);
                break;
        }
    }

    private protected async Task SendingLogEntriesAcrossFramesTest(ServerFactory serverFactory, ClientFactory clientFactory, int maxPayloadSize)
    {
        var timeout = DefaultTimeout;
        var member = new LocalMember(false);

        //prepare server
        var serverAddr = new IPEndPoint(IPAddress.Loopback, 3789);
        await using var server = serverFactory(member, serverAddr, timeout);
        await server.StartAsync(TestToken);

        //prepare client
        using var client = clientFactory(serverAddr, member, timeout);

        // One of the sizes ends the first entry's payload exactly where the client's buffer ends: the frame goes out
        // full and not final, followed by an empty final frame, which the server must read before the next entry.
        var entry2 = new BufferedEntry(11L, false, RandomBytes(100));
        for (var payloadSize = 1; payloadSize <= maxPayloadSize; payloadSize++)
        {
            member.ReceivedEntries.Clear();
            var entry1 = new BufferedEntry(10L, false, RandomBytes(payloadSize));
            var result = await client.As<IRaftClusterMember>().AppendEntriesAsync<BufferedEntry, BufferedEntry[]>(42L, [entry1, entry2], 1, 56, 10, TestToken);
            Equal(HeartbeatResult.ReplicatedWithLeaderTerm, result.Value.Result);
            Equal(2, member.ReceivedEntries.Count);
            Equal(entry1, member.ReceivedEntries[0]);
            Equal(entry2, member.ReceivedEntries[1]);
        }
    }

    private protected async Task SendingSnapshotTest(ServerFactory serverFactory, ClientFactory clientFactory, int payloadSize)
    {
        var timeout = DefaultTimeout;
        var member = new LocalMember(false);

        //prepare server
        var serverAddr = new IPEndPoint(IPAddress.Loopback, 3789);
        await using var server = serverFactory(member, serverAddr, timeout);
        await server.StartAsync(TestToken);

        //prepare client
        using var client = clientFactory(serverAddr, member, timeout);

        var payload = new byte[payloadSize];
        Random.Shared.NextBytes(payload);
        var snapshot = new BufferedEntry(10L, true, payload);

        var configuration = new BinaryTransferObject(ReadOnlyMemory<byte>.Empty);
        
        var result = await client.As<IRaftClusterMember>().InstallSnapshotAsync(42L, snapshot, 10L, configuration, 1L, TestToken);
        Equal(43L, result.Term);
        Equal(HeartbeatResult.ReplicatedWithLeaderTerm, result.Value);
        NotEmpty(member.ReceivedEntries);
        Equal(snapshot, member.ReceivedEntries[0]);

        Equal(1L, member.ReceivedConfigurationVersion);
        Equal(configuration.Content, member.ReceivedConfiguration);
    }

    private protected async Task SendingSnapshotAndEntriesAndConfiguration(ServerFactory serverFactory, ClientFactory clientFactory, int payloadSize, ReceiveEntriesBehavior behavior)
    {
        var timeout = DefaultTimeout;
        var member = new LocalMember(false) { Behavior = behavior };

        //prepare server
        var serverAddr = new IPEndPoint(IPAddress.Loopback, 3789);
        await using var server = serverFactory(member, serverAddr, timeout);
        await server.StartAsync(TestToken);

        //prepare client
        using var client = clientFactory(serverAddr, member, timeout);
        var payload = new byte[payloadSize];
        Random.Shared.NextBytes(payload);
        var entry1 = new BufferedEntry(10L, false, payload);
        payload = new byte[payloadSize];
        Random.Shared.NextBytes(payload);
        var entry2 = new BufferedEntry(11L, false, payload);

        var snapshot = new BufferedEntry(10L, true, payload);
        payload = new byte[payloadSize];
        Random.Shared.NextBytes(payload);
        var configuration = new BinaryTransferObject(payload);

        for (var i = 0; i < 100; i++)
        {
            // process snapshot
            var snapshotResult = await client.As<IRaftClusterMember>().InstallSnapshotAsync(42L, snapshot, 10L, configuration, 2L, TestToken);
            Equal(43L, snapshotResult.Term);
            Equal(HeartbeatResult.ReplicatedWithLeaderTerm, snapshotResult.Value);
            NotEmpty(member.ReceivedEntries);
            Equal(snapshot, member.ReceivedEntries[0]);
            member.ReceivedEntries.Clear();

            // process entries
            var replicationResult = await client.As<IRaftClusterMember>().AppendEntriesAsync<BufferedEntry, BufferedEntry[]>(42L, [entry1, entry2], 1, 56, 10, TestToken);
            Equal(43L, replicationResult.Term);
            Equal(HeartbeatResult.ReplicatedWithLeaderTerm, replicationResult.Value.Result);
            Equal(1 + 2, replicationResult.Value.LastIndex); // prevLogIndex + count(entries)
            switch (behavior)
            {
                case ReceiveEntriesBehavior.ReceiveAll:
                    Equal(2, member.ReceivedEntries.Count);
                    Equal(entry1, member.ReceivedEntries[0]);
                    Equal(entry2, member.ReceivedEntries[1]);
                    break;
                case ReceiveEntriesBehavior.ReceiveFirst:
                    Single(member.ReceivedEntries);
                    Equal(entry1, member.ReceivedEntries[0]);
                    break;
                case ReceiveEntriesBehavior.DropFirst:
                    Single(member.ReceivedEntries);
                    Equal(entry2, member.ReceivedEntries[0]);
                    break;
                case ReceiveEntriesBehavior.DropAll:
                    Empty(member.ReceivedEntries);
                    break;
            }

            Equal(configuration.Content, member.ReceivedConfiguration);
            Equal(2L, member.ReceivedConfigurationVersion);
            member.ReceivedEntries.Clear();
            member.ReceivedConfiguration = [];
            member.ReceivedConfigurationVersion = -1L;
        }
    }

    private protected async Task SendingSynchronizationRequestTest(ServerFactory serverFactory, ClientFactory clientFactory)
    {
        var timeout = DefaultTimeout;
        var member = new LocalMember(false);

        //prepare server
        var serverAddr = new IPEndPoint(IPAddress.Loopback, 3789);
        await using var server = serverFactory(member, serverAddr, timeout);
        await server.StartAsync(TestToken);

        //prepare client
        using var client = clientFactory(serverAddr, member, timeout);
        Equal(42L, await client.As<IRaftClusterMember>().SynchronizeAsync(long.MaxValue, TestToken));
    }

    private protected async Task ClusterRecoveryCore(Func<int, bool, IPersistentState, RaftCluster> clusterFactory)
    {
        await using var wal2 = CreateWal();
        await using var host2 = clusterFactory(3271, false, wal2);
        
        await using var wal3 = CreateWal();
        await using var host3 = clusterFactory(3272, false, wal3);

        IClusterMember leader2, leader3;
        EndPoint oldLeader;
        await using (var wal1 = CreateWal())
        await using (var host1 = clusterFactory(3270, true, wal1))
        {
            await host1.StartAsync();
            True(host1.Readiness.IsCompletedSuccessfully);

            await host2.StartAsync();
            await host3.StartAsync();

            Equal(host1.LocalMemberAddress, (await host1.WaitForLeaderAsync(DefaultTimeout)).EndPoint);

            // add two nodes to the cluster
            await host1.AddMemberAsync(host2.LocalMemberAddress);
            await host2.Readiness.WaitAsync(DefaultTimeout);

            await host1.AddMemberAsync(host3.LocalMemberAddress);
            await host3.Readiness.WaitAsync(DefaultTimeout);

            oldLeader = await AssertLeadershipAsync(EqualityComparer<EndPoint>.Default, host1, host2, host3);

            // stop the leader
            await host1.StopAsync();
        }

        // wait for new election
        do
        {
            leader2 = await host2.WaitForLeaderAsync(DefaultTimeout);
            leader3 = await host3.WaitForLeaderAsync(DefaultTimeout);
        }
        while (object.Equals(oldLeader, leader2.EndPoint) || object.Equals(oldLeader, leader3.EndPoint));

        await host2.StopAsync();
        await host3.StopAsync();
    }

    private protected async Task EmptyAppendEntriesAfterEntryCore(Func<int, bool, IPersistentState, RaftCluster> clusterFactory, long senderTerm, HeartbeatResult expected)
    {
        // the follower's last entry is of term 2
        await using var wal = CreateWal();
        Equal(1L, await wal.AppendAsync(new BufferedEntry(2L, false, RandomBytes(16)), TestToken));
        await using var follower = clusterFactory(3398, false, wal);
        await follower.StartAsync(TestToken);

        // a heartbeat with no entries after it: the follower's log holds an entry of the sender's term only if that one is
        var result = await follower.As<ILocalMember>().AppendEntriesAsync(Random.Shared.Next<ClusterMemberId>(), senderTerm,
            new LogEntryProducer<BufferedEntry>(), prevLogIndex: 1L, prevLogTerm: 2L, commitIndex: 1L, stateVersion: 0, TestToken);
        Equal(expected, result.Value.Result);
        Equal(1L, result.Value.LastIndex);

        await follower.StopAsync(TestToken);
    }

    private protected async Task LeadershipCore(Func<int, bool, IPersistentState, RaftCluster> clusterFactory)
    {
        // first node - cold start
        await using var wal1 = CreateWal();
        await using var host1 = clusterFactory(3267, true, wal1);
        var listener1 = new LeaderChangedEvent();
        host1.LeaderChanged += listener1.OnLeaderChanged;
        await host1.StartAsync();
        True(host1.Readiness.IsCompletedSuccessfully);

        // two nodes in frozen state
        await using var wal2 = CreateWal();
        await using var host2 = clusterFactory(3268, false, wal2);
        await host2.StartAsync();
        
        await using var wal3 = CreateWal();
        await using var host3 = clusterFactory(3269, false, wal3);
        await host3.StartAsync();

        await listener1.Task.WaitAsync(DefaultTimeout);
        Equal(host1.LocalMemberAddress, listener1.Task.Result.EndPoint);

        NotNull(host1.Leader);

        // force replication to renew the lease
        await host1.ForceReplicationAsync();
        True(host1.TryGetLeaseToken(out var leaseToken));
        False(leaseToken.IsCancellationRequested);
        False(host1.LeadershipToken.IsCancellationRequested);

        // add two nodes to the cluster
        True(await host1.AddMemberAsync(host2.LocalMemberAddress));
        await host2.Readiness.WaitAsync(DefaultTimeout);

        True(await host1.AddMemberAsync(host3.LocalMemberAddress));
        await host3.Readiness.WaitAsync(DefaultTimeout);

        await AssertLeadershipAsync(EqualityComparer<EndPoint>.Default, host1, host2, host3);

        // a single slow heartbeat marks the member as unavailable until the next successful one
        foreach (var member in host1.Members)
        {
            var timer = new Timestamp();
            ClusterMemberStatus status;
            while ((status = member.Status) is not ClusterMemberStatus.Available)
            {
                if (timer.Elapsed > DefaultTimeout)
                    Fail($"Member {member.EndPoint} has unexpected status {status}");

                await Task.Delay(50, TestToken);
            }
        }

        await host3.StopAsync();
        await host2.StopAsync();
        await host1.StopAsync();
    }

    protected static WriteAheadLog CreateWal(int version = 0)
        => new TestWriteAheadLog(new() { Location = GetTempPath() }, IStateMachine.CreateNoOp(), version);
}

file sealed class TestWriteAheadLog(WriteAheadLog.Options options, IStateMachine stateMachine, int version)
    : WriteAheadLog(options, stateMachine), IPersistentState
{
    int IPersistentState.Version => version;
}
