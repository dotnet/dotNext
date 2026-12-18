---
name: dotnext-concurrency
description: Concurrent data structures and allocation-free async building blocks from the
  DotNext.Threading NuGet package - AsyncLazy, TaskCompletionPipe, reusable
  ValueTaskCompletionSource, CancellationTokenMultiplexer, AsyncCounter (throttling),
  AsyncStateTracker, distributed leases, BoundedObjectPool and the SIEVE-based RandomAccessCache
  (managed and unmanaged-memory variants). Use when replacing Lazy<T> or Lazy<Task<T>> with async
  initialization; when reducing allocations of TaskCompletionSource, linked CancellationTokenSource
  or Task.WhenEach in hot paths; when implementing rate limiting, change notification streams, an
  object pool, an LRU/concurrent cache (including a large cache that puts pressure on GC), or a
  distributed lease.
license: MIT
metadata:
  dotnext-version: "6.x"
---

# Before you start

1. Check which version of `DotNext.Threading` the project references (`.csproj` or
   `Directory.Packages.props`). This skill describes 6.x. For older versions, verify each
   member you use against the XML docs/IntelliSense of the referenced version. The lease storage API
   (`TryGetStateAsync`, `TryUpdateStateAsync` and `ILeaseOperationContext`) and `RaftLeaseProvider` require 6.18.0 or later.
2. The types below are in several namespaces. Each type is given either with its namespace
   (e.g. `DotNext.Threading.AsyncLazy<T>`) or with the namespace in parentheses next to it
   (e.g. `AsyncCounter` (`DotNext.Threading`)). Add the `using` for that namespace and use the short type name in code.
3. If this skill doesn't cover what you need (API details, more examples), find the relevant article
   in the documentation index: https://dotnet.github.io/dotNext/llms.txt

# Use Cases

- Consider `DotNext.Threading.AsyncLazy<T>` as async-friendly replacement of `System.Lazy<T>` class:
  - Failures are cached unless `resettable: true`, and the first caller's token cancels the computation for everyone
- Consider `DotNext.Threading.Tasks.TaskCompletionPipe<T>` as alternative to `Task.WhenEach` method call in the following cases
  - There is no way to supply a list of tasks to be awaited in the form of the list. Pipe supports adding new tasks dynamically via `Add` method
  - To reuse the same pipe between enumerations (which leads to reduced memory allocation) by calling `Reset` method
  - Ability to attach user data to every task to be tracked
- Consider `ValueTaskCompletionSource` or `ValueTaskCompletionSource<T>` (`DotNext.Threading.Tasks`) as alternative to `System.Threading.Tasks.TaskCompletionSource` or `System.Threading.Tasks.TaskCompletionSource<T>` classes in cases when the source can be reused between completions to reduce memory allocation
  -  Each `ValueTask` or `ValueTask<T>` it produces must be awaited exactly once and never after `Reset()`, or the consumer sees the next completion or an exception.
- Consider `DotNext.Threading.CancellationTokenMultiplexer` when multiple cancellation tokens need to be linked with each other and/or with the timeout in hot execution paths to replace memory allocation with pooling
- Consider `AsyncCounter` (`DotNext.Threading`) to organize rate limiting or throttling. Back-pressure is controlled by `HasConcurrencyLimit` and `ConcurrencyLevel` properties inherited from `QueuedSynchronizer` base class
- Consider `AsyncStateTracker` (`DotNext.Threading`) to track object changes asynchronously. It can be used to implement `System.Collections.Generic.IAsyncEnumerable<T>` interface to supply changed versions of the object. The producer calls `TryAdvance()` on each change and `TryComplete()` at the end. The consumer takes `CurrentState` and awaits `WaitNextAsync(state, token)`. That returns **false** once the tracker is completed. After it returns **true**, read the resource and take `CurrentState` again.
- Consider `LeaseConsumer` and `LeaseProvider<TMetadata>` (`DotNext.Threading.Leases`) abstract types for client-side and server-side distributed leases accordingly
  - Use `LeaseProvider<TKey, TMetadata>` instead of `LeaseProvider<TMetadata>` to maintain many leases identified by `TKey` in one provider. Its operations and storage methods take the lease ID as the first parameter.
  - `LeaseProvider<TMetadata>` needs `TryGetStateAsync<TOperation>(operation, token)` and `TryUpdateStateAsync<TOperation>(expected, update, operation, token)` implemented over the shared storage (DB, blob, etc.). The storage must persist `LeaseState<TMetadata>.OwnerId` and `TimeToLive` along with `Version`. The storage must not decrease `TimeToLive` of an acquired lease. `Version` must never decrease: the storage must create a lease (including re-creation after deletion) with the version taken from a global sequence, e.g., a database sequence. Then the version can be used as a fencing token (`LeaseConsumer.Version`).
  - For a missing lease, `TryGetStateAsync` returns either the initial (released) state, so the first acquisition creates the lease implicitly, or `null` if leases must be created explicitly. For an absent lease, the `Try*` operations return `null`, `AcquireAsync` and `UnsafeReleaseAsync` throw `InvalidOperationException`, and `ObserveAsync` reports it as released and drops its expiration tracking. After deleting a lease from the storage, a `LeaseProvider<TKey, TMetadata>` subclass can call `ForgetAsync(leaseId, token)`, which drops the tracking only if the lease is still absent.
  - `TryUpdateStateAsync` is a compare-and-set: store `update` only if the stored `Version` and `RenewalStamp` equal those of `expected` (or the lease is still absent). Don't compare other properties.
  - The `operation` argument (`ILeaseOperationContext`) describes the request. `TOperation.Kind` (`LeaseOperationKind`: `Observation`, `Acquisition`, `Renewal` or `Release`) is a static property, so the implementation can branch on it without runtime cost. `operation.IncludesMetadata` is `false` when the metadata is not involved: a read can skip loading it and return `default`, and an update must not write it (the in-memory value can be a placeholder from such a read).
  - Optionally, support `LeaseState<TMetadata>.RenewalStamp`: return a non-empty stamp for every state and store the stamp of `update`. Then renewal that doesn't change the metadata keeps `Version` (a stable fencing token) and doesn't need to be durable: the stamp can live in memory, but if it's lost, generate a new one with `Guid.NewGuid()` and never return a replaced or lost stamp again. Return `Guid.Empty` if not supported; then every renewal increments `Version`. Acquisition, release and renewal with a metadata update always increment `Version`.
  - Every `LeaseProvider<TMetadata>` operation except the unsafe release takes a `Guid owner`, unique per consumer. Acquisition and renewal by the owner don't require the actual lease version, so they can be retried safely after a lost response. Acquiring an already owned lease renews it. For release, prefer the `ReleaseAsync` overloads taking `expectedVersion` when the same owner can re-acquire the lease, so a delayed or retried release cannot release a newer lease epoch.
  - `LeaseProvider<TMetadata>` instances don't need synchronized wall clocks: each one measures expiration locally from when it first observes a lease version. A new instance waits a full TTL before taking over a lease that wasn't released, so release leases explicitly on graceful shutdown.
  - For leases stored in a Raft state machine, derive from `RaftLeaseProvider<TKey, TMetadata>` (`DotNext.Net.Cluster.Consensus.Raft.Leases`, `DotNext.Net.Cluster` package) instead. Implement `ReadStateAsync` (read the local state machine; return `null` for a missing lease) and `TryReplicateAsync` (replicate a log entry with the given `term` that applies the transition only if the stored `Version` equals `expected.Version`, and return whether it was applied). Only the leader provides leases; on a follower the operations throw `NotLeaderException`. Renewal stamps are kept in leader memory, so a renewal without a metadata update writes no log entry and is confirmed by a heartbeat round (`ForceRenewalConfirmation` starts the round immediately). While a replicated transition of a lease is in flight, `AcquireAsync` and `UnsafeReleaseAsync` wait for it to complete; the other operations fail fast (`Try*` returns `null`, `ObserveAsync` reports the current state) unless `WaitForPendingReplication` is set, which makes them wait too. After a leader change, call `ObserveAsync` for every lease to start tracking expiration early.
  - `LeaseConsumer` needs `TryAcquireCoreAsync`, `TryRenewCoreAsync` and `ReleaseCoreAsync(CancellationToken)`, usually as calls to the provider. Release the version known by the consumer (`Version`). The derived class generates its owner ID (e.g., `Guid.NewGuid()` per instance) and passes it to the provider.
- Object pooling can be organized with `DotNext.Collections.Concurrent.BoundedObjectPool<T>` instead of a custom pool implementation
  - `TryGet()` returns null when the pool is empty, so the caller creates the object itself.
  - `TryReturn()` returns false when the pool is full, so the caller must dispose or drop the object.
  - The capacity is rounded to a power of 2.
- Replace LRU cache with async-friendly SIEVE algorithm implementation exposed by `DotNext.Runtime.Caching.RandomAccessCache<TKey, TValue>` class
  - SIEVE has no contention over concurrent readers
  - SIEVE is not scan resistant: enumerating the cache doesn't update the recency of entries
  - It doesn't behave like dictionary. Instead, it exposes read or write session, which guarantee liveness of the cache entry during read or modification in case of concurrent eviction.
  - Use [this example](https://github.com/dotnet/dotNext/blob/master/src/examples/RandomAccessCacheBenchmark/Program.cs) to see how to consume its API.
- Consider `DotNext.Runtime.Caching.RandomAccessCache<TValue>` (where `TValue : unmanaged`) instead of `RandomAccessCache<TKey, TValue>` for large caches. It keeps the keys, the values and the SIEVE structures in unmanaged memory, so the cache size doesn't add GC mark work and GC pauses.
  - Prefer it when the cache holds a very large number of entries (hundreds of thousands to millions) and GC pauses or GC CPU time matter, the value is an unmanaged struct, and the key can be represented as bytes.
  - Prefer `RandomAccessCache<TKey, TValue>` when the value is or contains a reference type, the value must be updated in place, the cache must be enumerated, entries need weights or the cache must grow (`RandomAccessCache<TKey, TValue, TWeight>`), the key needs a custom `IEqualityComparer<TKey>`, or the cache is small enough that GC cost doesn't matter.
  - The key is a sequence of bytes copied to the entry. Wrap it with `RandomAccessCache.AsKey(ReadOnlyMemory<byte>)` or `RandomAccessCache.AsKey(string)` for `ChangeAsync`, `ReplaceAsync`, `TryRemoveAsync` and `InvalidateAsync`. These wrappers convert implicitly to `ReadOnlySpan<byte>` for `TryRead` and `Contains`, so use the same wrapper for reading and writing: `AsKey(string)` uses the UTF-16 bytes of the string, not UTF-8.
  - The value cannot be modified after insertion. Use `ReplaceAsync` to put a new value under the same key.
  - Capacity is fixed: there is no resize and no weights.
  - Use the `Eviction` callback to clean up after the removed value. It is called once per record, after all the sessions of the record are closed. The key passed to the callback is valid only during the call.
  - `MeasurementTags` sets the tags for its metrics (number of entries and allocated unmanaged memory).
  - Use [this benchmark](https://github.com/dotnet/dotNext/blob/master/src/DotNext.Benchmarks/Runtime/Caching/RandomAccessCacheReadBenchmark.cs) to see how to insert and read a record.
- Consider `ReferenceCounted<T>` and `ReferenceCountedOwner<T>` classes (`DotNext.Threading`) to replace handwritten reference counting mechanism
- Consider `DotNext.Threading.Atomic<T>` container type for synchronized access to the custom struct instead classic monitor lock. This type has no contention between concurrent readers, so multiple threads can read the value in parallel. But all writers are serialized.
  - It is a spin-based seqlock: readers retry while a write is in progress, and contended writers spin instead of blocking on a monitor. Use it for small structs and short updates, not for long critical sections.

# Pitfalls
- Every session of the unmanaged `RandomAccessCache<TValue>` (returned by `TryRead`, `ChangeAsync`, `ReplaceAsync`, `TryRemoveAsync` and their synchronous overloads) must be disposed. An undisposed session leaks the unmanaged memory of its entry, and an undisposed write session holds the bucket lock and blocks the disposal of the cache. Don't use `ReadSession.Value`, `ValueRef` or `Key` after disposing the session.
- Dispose the unmanaged `RandomAccessCache<TValue>` explicitly. The finalizer of an abandoned cache releases the memory, but it doesn't call the `Eviction` callback.
- The key wrapped by `RandomAccessCache.AsKey` must not change until the session is disposed, because the key is read twice: to find the bucket and to copy it to the entry.
- `Atomic<T>` is a mutable struct. Store it in a non-**readonly** field and access it by reference. A copy is an independent value with no synchronization with the original.