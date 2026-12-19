Distributed Leases
====

[RaftLeaseProvider&lt;TKey, TMetadata&gt;](xref:DotNext.Net.Cluster.Consensus.Raft.Leases.RaftLeaseProvider`2) provides distributed lease management backed by a Raft-replicated state machine. It builds on [LeaseProvider&lt;TKey, TMetadata&gt;](xref:DotNext.Threading.Leases.LeaseProvider`2) from the `DotNext.Threading.Leases` namespace and integrates with [IRaftCluster](xref:DotNext.Net.Cluster.Consensus.Raft.IRaftCluster) so that lease ownership, metadata, and fencing tokens are strongly consistent across the cluster without writing lease renewals to the Write-Ahead Log (WAL).

# Benefits

In a naive Raft-backed lease service, every lease transition—including periodic heartbeats from active owners—is appended to the WAL, replicated to a quorum, committed, and applied to the state machine. Because active clients typically renew leases at half of their `TimeToLive`, renewals quickly become the dominant source of write traffic, increasing disk I/O, log growth, replication bandwidth, and snapshot compaction pressure.

`RaftLeaseProvider<TKey, TMetadata>` avoids this overhead by separating durable state changes from ephemeral renewals:

* **Zero WAL writes on normal renewals**: When the current owner renews a lease without modifying its metadata (`TryRenewAsync`, `TryAcquireAsync`, or `AcquireAsync` without a metadata updater), `RaftLeaseProvider` updates only an in-memory [RenewalStamp](xref:DotNext.Threading.Leases.LeaseState`1.RenewalStamp) on the leader. No log entry is appended to the [Write-Ahead Log](./wal.md) or replicated to followers.
* **Stable fencing token (`Version`)**: `LeaseState<TMetadata>.Version` increments only on durable transitions (acquisition, release, and renewals that update metadata). Normal renewals preserve the same `Version`, so downstream resources continue accepting the owner's existing fencing token.
* **Quorum-backed safety without log entries**: An in-memory renewal is confirmed to the owner only after a Raft heartbeat round verifies that the local node is still the leader in the same term, preventing a deposed leader from extending a lease after a split-brain or leadership change.
* **No synchronized wall clocks required**: Inherited from [LeaseProvider&lt;TKey, TMetadata&gt;](xref:DotNext.Threading.Leases.LeaseProvider`2), expiration is measured locally using a monotonic `TimeProvider` from the moment the provider first observes a lease's `(Version, RenewalStamp)` pair. Cluster nodes do not need synchronized wall clocks.
* **Bounded failover takeover**: Because renewal stamps are scoped to the leader's term in memory, a newly elected leader conservatively waits for a full `TimeToLive` before allowing another owner to take over a lease that was not explicitly released, while explicit releases take effect immediately across failover.

> [!NOTE]
> Renewals that pass a metadata updater (`TryRenewAsync` with an `updater` delegate) are durable state changes. They increment `LeaseState<TMetadata>.Version`, issue a new fencing token, and replicate a log entry through the WAL.

# How It Works

## Leader-Only Execution

All lease observations and transitions are served exclusively by the Raft leader. Calling any lease method (`TryAcquireAsync`, `AcquireAsync`, `TryRenewAsync`, `ReleaseAsync`, `UnsafeTryReleaseAsync`, `UnsafeReleaseAsync`, or `ObserveAsync`) on a follower or candidate fails with [NotLeaderException](xref:DotNext.Net.Cluster.Consensus.Raft.NotLeaderException).

When the leader observes a lease for the first time in a leadership term, it applies a read barrier (`IRaftCluster.ApplyReadBarrierAsync` with `ReadBarrierType.Weak`) to guarantee that all entries committed by previous leaders have been applied to the local state machine before reading the lease state.

## Durable Transitions vs. In-Memory Renewals

`RaftLeaseProvider<TKey, TMetadata>` tracks an in-memory renewal stamp per lease key, bound to the current leadership `Term`:

| Operation | Touches WAL? | Increments `Version`? | Confirmation Mechanism |
| ---- | ---- | ---- | ---- |
| Acquisition (`AcquireAsync` / `TryAcquireAsync` by new owner) | Yes | Yes | Replicated log entry (`TryReplicateAsync`) |
| Renewal without metadata update | **No** | **No** | Leader heartbeat round (`EnsureLeadershipAsync` / `ForceReplicationAsync`) |
| Renewal with metadata update | Yes | Yes | Replicated log entry (`TryReplicateAsync`) |
| Release (`ReleaseAsync` / `UnsafeReleaseAsync` / `UnsafeTryReleaseAsync`) | Yes | Yes | Replicated log entry (`TryReplicateAsync`) |

When `ReadStateAsync` returns the stored [LeaseState&lt;TMetadata&gt;](xref:DotNext.Threading.Leases.LeaseState`1), any `RenewalStamp` value stored in the state machine is ignored. `RaftLeaseProvider` supplies the active in-memory stamp for the current term automatically.

## Heartbeat Confirmation and `ForceRenewalConfirmation`

In-memory renewals remain safe across leader elections because of how confirmation interacts with [LeadershipTicket](xref:DotNext.Net.Cluster.Consensus.Raft.LeadershipTicket) and lease expiration:

1. Before updating the in-memory stamp, the leader captures the current `cluster.LeadershipTicket`.
2. It updates the stamp in memory so local observers immediately reset their expiration tracking for the lease.
3. Before reporting success to the owner, it waits for a Raft heartbeat round that starts *after* the ticket was captured.

When the heartbeat round succeeds, no other node could have been elected leader in a newer term before the renewal was recorded. Any subsequent leader will observe the lease in its new term and wait for the full `TimeToLive` *after* the owner began counting its renewed `TimeToLive`. A deposed leader that is not yet aware of the new leader cannot complete the heartbeat round and therefore cannot confirm the renewal.

You can trade latency for network efficiency using the `ForceRenewalConfirmation` init property:

* **`false` (default)**: Awaits `IRaftCluster.EnsureLeadershipAsync(ticket, token)`. The renewal waits for the next scheduled heartbeat round. Concurrent renewals share the same heartbeat round and generate zero extra network traffic, though renewal latency can reach one heartbeat period plus one round-trip.
* **`true`**: Calls `IRaftCluster.ForceReplicationAsync(ticket, token)` to trigger a heartbeat round immediately (unless one is already requested), minimizing renewal latency at the cost of potential extra network rounds.

## Leader Failover and `ObserveAsync`

Because in-memory renewal stamps are valid only within the leadership term in which they were created, a newly elected leader cannot observe renewals granted by the previous leader. When a node becomes the leader, its first observation of an active lease assigns a new `RenewalStamp` and starts measuring `TimeToLive` from that moment.

If a client crashes without releasing its lease right around a leadership change, the new leader waits for the full `TimeToLive` from its first observation before allowing another owner to acquire the lease. To start expiration tracking as early as possible after a node becomes the leader, call `ObserveAsync` for each active lease immediately upon leadership election:

```csharp
foreach (var leaseId in activeLeaseIds)
{
    try
    {
        await leaseProvider.ObserveAsync(leaseId, cluster.LeadershipToken);
    }
    catch (NotLeaderException)
    {
        break;
    }
}
```

## Concurrent Transitions and Failure Handling

### Waiting for In-Flight Replication (`WaitForPendingReplication`)

While a durable transition (acquisition, release, or metadata-updating renewal) is replicating through the Raft log, `RaftLeaseProvider` marks the lease's in-memory entry as replicating. Concurrent renewals cannot update the old version in memory while the transition is in flight.

* **Blocking operations** (`AcquireAsync`, `UnsafeReleaseAsync`) always wait for the in-flight transition to finish before re-evaluating the lease state.
* **Non-blocking operations** (`TryAcquireAsync`, `TryRenewAsync`, `ReleaseAsync`, `UnsafeTryReleaseAsync`, `ObserveAsync`) depend on `WaitForPendingReplication`:
  * When **`false` (default)**, they fail fast or return the current state immediately without resetting expiration tracking.
  * When **`true`**, they await completion of the in-flight transition on the same lease and then re-evaluate the state.

### Unknown Replication Outcomes

If `TryReplicateAsync` throws an exception (for example, due to cancellation or timeout), the log entry might already be in the Raft log and get committed later. `RaftLeaseProvider` marks the lease's stamp as indeterminate so the old version cannot be renewed in memory. On the next observation, `RaftLeaseProvider` applies a strong read barrier (`ReadBarrierType.Strong`) to wait for all appended log entries to be applied before resolving the state and issuing a fresh stamp.

### Explicit Lease Deletion (`ForgetAsync`)

If your state machine allows deleting leases completely, call the protected `ForgetAsync(leaseId, token)` method after the deletion has been applied to drop both the in-memory renewal stamp and expiration tracking immediately. Otherwise, the tracking entry is cleaned up automatically on the next observation of the deleted lease. `ForgetAsync` is safe to invoke on followers as well: it removes any local renewal stamp and ignores `NotLeaderException` when clearing expiration tracking.

# Implementing a Raft Lease Provider

To implement a lease provider, derive from [RaftLeaseProvider&lt;TKey, TMetadata&gt;](xref:DotNext.Net.Cluster.Consensus.Raft.Leases.RaftLeaseProvider`2) and implement two abstract methods:

* **`ReadStateAsync<TOperation>`**: Reads the lease state from the local copy of the state machine.
  * Return `null` if leases must be created explicitly and the lease does not exist, or return a released `LeaseState<TMetadata>` with a monotonically increasing initial `Version` if leases are created implicitly on first acquisition.
  * If `operation.IncludesMetadata` is `false`, you may omit reading metadata and return `default`.
  * If leases can be deleted and re-created, obtain initial versions from a globally monotonic sequence so a re-created lease never reuses an older version.
  * Never decrease `TimeToLive` while a lease is held (decreasing is safe only while the lease is released; increasing is always safe).
* **`TryReplicateAsync<TOperation>`**: Replicates a log entry carrying the transition and `term`, and waits for it to be applied to the local state machine.
  * Use `term` as the log entry's `Term` so replication fails with `NotLeaderException` if leadership changed since observation.
  * In your state machine's `ApplyAsync`, apply `update` with **compare-and-set semantics**: update the stored state only if its current `Version` equals `expected.Version`.
  * If `operation.IncludesMetadata` is `false`, preserve the existing `Metadata` stored in the state machine instead of writing `update.Metadata`.
  * Return `true` if the transition was applied, or `false` if the compare-and-set version check failed.

The following example shows a complete setup using [SimpleStateMachine](xref:DotNext.Net.Cluster.Consensus.Raft.StateMachine.SimpleStateMachine) and [JsonLogEntry&lt;T&gt;](xref:DotNext.Net.Cluster.Consensus.Raft.JsonLogEntry`1):

```csharp
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using DotNext.Net.Cluster.Consensus.Raft;
using DotNext.Net.Cluster.Consensus.Raft.Leases;
using DotNext.Net.Cluster.Consensus.Raft.StateMachine;
using DotNext.Text.Json;
using DotNext.Threading.Leases;

// 1. Define a JSON-serializable transition command for durable lease updates.
public sealed class LeaseTransitionCommand : IJsonSerializable<LeaseTransitionCommand>
{
    public required string LeaseId { get; init; }
    public required long ExpectedVersion { get; init; }
    public required long NewVersion { get; init; }
    public required Guid OwnerId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required TimeSpan TimeToLive { get; init; }
    public required int Metadata { get; init; }
    public required bool IncludesMetadata { get; init; }

    static JsonTypeInfo<LeaseTransitionCommand> IJsonSerializable<LeaseTransitionCommand>.TypeInfo
        => LeaseJsonContext.Default.LeaseTransitionCommand;
}

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(LeaseTransitionCommand))]
public partial class LeaseJsonContext : JsonSerializerContext
{
}

// 2. Store leases in the Raft state machine with compare-and-set application.
public sealed class LeaseStateMachine(DirectoryInfo location) : SimpleStateMachine(location)
{
    private long nextVersion;
    public ConcurrentDictionary<string, LeaseState<int>> Leases { get; } = new();

    public void CreateLease(string leaseId, TimeSpan timeToLive, int metadata = 0)
    {
        Leases.TryAdd(leaseId, new()
        {
            Version = Interlocked.Increment(ref nextVersion),
            CreatedAt = default,
            OwnerId = Guid.Empty,
            TimeToLive = timeToLive,
            Metadata = metadata,
        });
    }

    protected override async ValueTask<bool> ApplyAsync(LogEntry entry, CancellationToken token)
    {
        var command = await JsonSerializable<LeaseTransitionCommand>.TransformAsync(entry, token);
        var applied = false;

        if (Leases.TryGetValue(command.LeaseId, out var current)
            && current.Version == command.ExpectedVersion)
        {
            Leases[command.LeaseId] = new()
            {
                Version = command.NewVersion,
                CreatedAt = command.CreatedAt,
                OwnerId = command.OwnerId,
                TimeToLive = command.TimeToLive,
                Metadata = command.IncludesMetadata ? command.Metadata : current.Metadata,
            };
            applied = true;
        }

        if (entry.Context is StrongBox<bool> outcome)
            outcome.Value = applied;

        return false; // snapshot policy omitted for brevity
    }

    protected override ValueTask PersistAsync(DotNext.IO.IAsyncBinaryWriter writer, CancellationToken token)
        => ValueTask.CompletedTask;

    protected override ValueTask RestoreAsync(FileInfo snapshotFile, CancellationToken token)
        => ValueTask.CompletedTask;
}

// 3. Implement RaftLeaseProvider on top of the cluster and state machine.
public sealed class ClusterLeaseProvider(IRaftCluster cluster, LeaseStateMachine stateMachine)
    : RaftLeaseProvider<string, int>(cluster)
{
    protected override ValueTask<LeaseState<int>?> ReadStateAsync<TOperation>(
        string leaseId,
        TOperation operation,
        CancellationToken token)
    {
        if (!stateMachine.Leases.TryGetValue(leaseId, out var state))
            return ValueTask.FromResult<LeaseState<int>?>(null);

        return ValueTask.FromResult<LeaseState<int>?>(
            operation.IncludesMetadata ? state : state with { Metadata = default });
    }

    protected override async ValueTask<bool> TryReplicateAsync<TOperation>(
        string leaseId,
        LeaseState<int> expected,
        LeaseState<int> update,
        TOperation operation,
        long term,
        CancellationToken token)
    {
        var outcome = new StrongBox<bool>();
        var entry = new JsonLogEntry<LeaseTransitionCommand>
        {
            Term = term,
            Context = outcome,
            Content = new()
            {
                LeaseId = leaseId,
                ExpectedVersion = expected.Version,
                NewVersion = update.Version,
                OwnerId = update.OwnerId,
                CreatedAt = update.CreatedAt,
                TimeToLive = update.TimeToLive,
                Metadata = update.Metadata,
                IncludesMetadata = operation.IncludesMetadata,
            },
        };

        await cluster.ReplicateAsync(entry, token);
        return outcome.Value;
    }
}
```

> [!TIP]
> Notice how `LeaseStateMachine.ApplyAsync` uses `entry.Context` (`StrongBox<bool>`) only on the leader that initiated the call so `TryReplicateAsync` receives the compare-and-set outcome, while followers and WAL recovery deserialize the `LeaseTransitionCommand` payload from the log entry directly.

# Usage

Each lease consumer identifies itself with a unique non-empty `Guid` (`ownerId`). Acquisition and renewal by the owner do not require passing the current `Version`, so lost responses can be retried safely. When releasing a lease, prefer the `ReleaseAsync` overload that accepts `expectedVersion` so a delayed or retried release cannot accidentally revoke a newer lease acquired later by the same owner.

```csharp
var ownerId = Guid.NewGuid();

// Acquire the lease (appends a log entry to the WAL)
if (await leaseProvider.TryAcquireAsync("worker-lock", ownerId, token) is { } lease)
{
    var fencingToken = lease.State.Version;

    // Renew without changing metadata: confirmed by heartbeat, does NOT touch the WAL
    if (await leaseProvider.TryRenewAsync("worker-lock", ownerId, reacquire: false, token) is { } renewed)
    {
        // fencingToken remains equal to renewed.State.Version
    }

    // Release the specific ownership epoch (appends a log entry to the WAL)
    await leaseProvider.ReleaseAsync("worker-lock", ownerId, fencingToken, token);
}
```

On the client side, you can pair `RaftLeaseProvider<TKey, TMetadata>` (exposed over RPC, HTTP, or gRPC) with [LeaseConsumer](xref:DotNext.Threading.Leases.LeaseConsumer) to automate background renewals and bind long-running work to a `CancellationToken` that cancels automatically if the lease expires.
