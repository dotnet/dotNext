using System.Collections.Concurrent;
using System.Net;

namespace DotNext.Net.Cluster.Consensus.Raft.Leases;

using StateMachine;
using Threading.Leases;

[Collection(TestCollections.Raft)]
public sealed class RaftLeaseProviderTests : Test
{
    private const int Port = 3471;

    private static readonly TimeSpan TimeToLive = TimeSpan.FromMinutes(1);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static async Task LeaseLifecycle(bool forceRenewalConfirmation)
    {
        var machine = new LeaseStateMachine();
        await using var cluster = await StartAsync(machine);
        using var provider = new TestRaftLeaseProvider(cluster, machine) { ForceRenewalConfirmation = forceRenewalConfirmation };

        // the lease must be created explicitly
        Guid owner1 = Guid.NewGuid(), owner2 = Guid.NewGuid();
        Null(await provider.TryAcquireAsync("a", owner1, TestToken));
        False(await provider.ObserveAsync("a", TestToken));

        machine.Create("a", TimeToLive, metadata: 1);
        var acquired = NotNull(await provider.TryAcquireAsync("a", owner1, TestToken));
        Equal(1, acquired.State.Metadata);
        Equal(acquired.State.Version, machine.Leases["a"].Version);
        Null(await provider.TryAcquireAsync("a", owner2, TestToken));

        // the renewal without the metadata update is not replicated
        var lastIndex = cluster.AuditTrail.LastEntryIndex;
        var renewed = NotNull(await provider.TryRenewAsync("a", owner1, reacquire: false, TestToken));
        Equal(acquired.State.Version, renewed.State.Version);
        Equal(lastIndex, cluster.AuditTrail.LastEntryIndex);
        Null(await provider.TryRenewAsync("a", owner2, reacquire: false, TestToken));

        // the renewal with the metadata update is replicated
        renewed = NotNull(await provider.TryRenewAsync("a", owner1, reacquire: false, 42,
            static (arg, _, _) => ValueTask.FromResult(arg), TestToken));
        Equal(acquired.State.Version + 1L, renewed.State.Version);
        Equal(42, machine.Leases["a"].Metadata);
        True(cluster.AuditTrail.LastEntryIndex > lastIndex);

        // the release keeps the metadata
        Null(await provider.ReleaseAsync("a", owner1, acquired.State.Version, TestToken));
        NotNull(await provider.ReleaseAsync("a", owner1, renewed.State.Version, TestToken));
        acquired = NotNull(await provider.TryAcquireAsync("a", owner2, TestToken));
        Equal(42, acquired.State.Metadata);

        await cluster.StopAsync(TestToken);
    }

    [Fact]
    public static async Task DeletedLease()
    {
        var machine = new LeaseStateMachine();
        await using var cluster = await StartAsync(machine);
        using var provider = new TestRaftLeaseProvider(cluster, machine);

        var owner = Guid.NewGuid();
        machine.Create("a", TimeToLive, metadata: 0);
        NotNull(await provider.TryAcquireAsync("a", owner, TestToken));

        True(machine.Leases.TryRemove("a", out _));
        await provider.ForgetAsync("a");
        Null(await provider.TryRenewAsync("a", owner, reacquire: false, TestToken));

        // the re-created lease is released
        machine.Create("a", TimeToLive, metadata: 0);
        NotNull(await provider.TryAcquireAsync("a", Guid.NewGuid(), TestToken));
        Null(await provider.TryRenewAsync("a", owner, reacquire: false, TestToken));

        await cluster.StopAsync(TestToken);
    }

    [Fact]
    public static async Task UnknownOutcome()
    {
        var machine = new LeaseStateMachine();
        await using var cluster = await StartAsync(machine);
        using var provider = new TestRaftLeaseProvider(cluster, machine);

        var owner = Guid.NewGuid();
        machine.Create("a", TimeToLive, metadata: 0);
        var acquired = NotNull(await provider.TryAcquireAsync("a", owner, TestToken));

        // the release is applied, but its outcome is reported as unknown
        provider.FailAfterReplication = true;
        await ThrowsAnyAsync<OperationCanceledException>(provider.ReleaseAsync("a", owner, acquired.State.Version, TestToken).AsTask);
        provider.FailAfterReplication = false;

        // the observation resolves the outcome, so the released lease cannot be renewed
        Null(await provider.TryRenewAsync("a", owner, reacquire: false, TestToken));
        NotNull(await provider.TryAcquireAsync("a", Guid.NewGuid(), TestToken));

        await cluster.StopAsync(TestToken);
    }

    [Fact]
    public static async Task FollowerCannotProvideLeases()
    {
        var machine = new LeaseStateMachine();
        await using var wal = new WriteAheadLog(new() { Location = GetTempPath() }, machine);
        await using var cluster = new RaftCluster(new RaftCluster.TcpConfiguration(new IPEndPoint(IPAddress.Loopback, Port)))
        {
            AuditTrail = wal,
        };
        using var provider = new TestRaftLeaseProvider(cluster, machine);

        machine.Create("a", TimeToLive, metadata: 0);
        await ThrowsAsync<NotLeaderException>(provider.TryAcquireAsync("a", Guid.NewGuid(), TestToken).AsTask);
        await ThrowsAsync<NotLeaderException>(provider.ObserveAsync("a", TestToken).AsTask);
    }

    private static async Task<RaftCluster> StartAsync(LeaseStateMachine machine)
    {
        var cluster = new RaftCluster(new RaftCluster.TcpConfiguration(new IPEndPoint(IPAddress.Loopback, Port)))
        {
            ColdStart = true,
            AuditTrail = new WriteAheadLog(new() { Location = GetTempPath() }, machine),
        };

        await cluster.StartAsync(TestToken);
        await cluster.WaitForLeadershipAsync(TestToken);
        return cluster;
    }
}

internal sealed class LeaseStateMachine : NoOpSnapshotManager, IStateMachine
{
    private long version;

    public ConcurrentDictionary<string, LeaseState<int>> Leases { get; } = new();

    // The versions never decrease, even if the lease is deleted and created again
    public void Create(string leaseId, TimeSpan timeToLive, int metadata)
        => Assert.True(Leases.TryAdd(leaseId, new()
        {
            Version = Interlocked.Add(ref version, 2L),
            CreatedAt = default,
            OwnerId = Guid.Empty,
            TimeToLive = timeToLive,
            Metadata = metadata,
        }));

    ValueTask<long> IStateMachine.ApplyAsync(LogEntry entry, CancellationToken token)
    {
        if (entry.Context is Transition transition)
            transition.Apply(Leases);

        return ValueTask.FromResult(entry.Index);
    }
}

file sealed class Transition(string leaseId, long expectedVersion, LeaseState<int> update, bool includesMetadata)
{
    public bool IsApplied { get; private set; }

    public void Apply(ConcurrentDictionary<string, LeaseState<int>> leases)
    {
        // The entries are applied sequentially, so the version check is enough
        if (leases.TryGetValue(leaseId, out var current) && current.Version == expectedVersion)
        {
            leases[leaseId] = includesMetadata ? update : update with { Metadata = current.Metadata };
            IsApplied = true;
        }
    }
}

file sealed class TestRaftLeaseProvider(RaftCluster cluster, LeaseStateMachine machine) : RaftLeaseProvider<string, int>(cluster)
{
    internal bool FailAfterReplication;

    internal ValueTask<bool> ForgetAsync(string leaseId) => ForgetAsync(leaseId, TestContext.Current.CancellationToken);

    protected override ValueTask<LeaseState<int>?> ReadStateAsync<TOperation>(string leaseId, TOperation operation, CancellationToken token)
        => ValueTask.FromResult<LeaseState<int>?>(machine.Leases.TryGetValue(leaseId, out var state)
            ? operation.IncludesMetadata ? state : state with { Metadata = 0 }
            : null);

    protected override async ValueTask<bool> TryReplicateAsync<TOperation>(string leaseId, LeaseState<int> expected,
        LeaseState<int> update, TOperation operation, long term, CancellationToken token)
    {
        var transition = new Transition(leaseId, expected.Version, update, operation.IncludesMetadata);
        // the entry without the payload is not passed to the state machine
        await cluster.ReplicateAsync(new BinaryLogEntry { Content = new byte[] { 1 }, Term = term, Context = transition }, token);

        return FailAfterReplication ? throw new OperationCanceledException() : transition.IsApplied;
    }
}
