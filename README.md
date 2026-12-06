.NEXT
====
[![Build Status](https://dev.azure.com/dotnet/dotNext/_apis/build/status/dotnet.dotNext?branchName=master)](https://dev.azure.com/dotnet/dotNext/_build/latest?definitionId=1&branchName=master)
[![License](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/dotnet/dotNext/blob/master/LICENSE)
![Test Coverage](https://img.shields.io/azure-devops/coverage/dotnet/dotnext/160/master)
[![CodeQL](https://github.com/dotnet/dotNext/workflows/CodeQL/badge.svg)](https://github.com/dotnet/dotNext/actions?query=workflow%3ACodeQL)
[![Ask DeepWiki](https://deepwiki.com/badge.svg)](https://deepwiki.com/dotnet/dotNext)

.NEXT (dotNext) is a set of powerful libraries designed for high-performance scenarios when your application expects near zero memory allocation and high flexibility. It is aimed to high-load microservices, database engines, actors, and various types of distributed applications. The feature list includes a rich set of efficient tools with low overhead:
* [Buffer manipulations](https://dotnet.github.io/dotNext/features/io/buffers.html)
* [String building](https://dotnet.github.io/dotNext/features/core/stringb.html)
* Monadic types
* Advanced [GC notifications](https://dotnet.github.io/dotNext/features/core/gcnotif.html)
* Low-level API to work with memory: [alignment detection](https://dotnet.github.io/dotNext/features/core/intrinsics.html), type-safe unmanaged allocators, [Span&lt;T&gt;](https://learn.microsoft.com/en-us/dotnet/api/system.span-1) manipulations
* Base64 streaming [encoder/decoder](https://dotnet.github.io/dotNext/features/core/base64.html)
* Async-friendly [SIEVE cache](https://dotnet.github.io/dotNext/features/cache/index.html)
* [Async locks](https://dotnet.github.io/dotNext/features/threading/index.html)
* Extended LINQ Expression Trees and dynamic code generation tools with async lambdas for [metaprogramming](https://dotnet.github.io/dotNext/features/metaprogramming/index.html)
* [Raft Consensus Algorithm](https://dotnet.github.io/dotNext/features/cluster/raft.html) with extensions such as the failure detection
* Fast general-purpose [Write Ahead Log](https://dotnet.github.io/dotNext/features/cluster/wal.html)
* [TCP multiplexing](https://dotnet.github.io/dotNext/features/cluster/multiplex.html) protocol
* [HyParView protocol](https://dotnet.github.io/dotNext/features/cluster/gossip.html) implementation

All these things are implemented in 100% managed code on top of existing .NET API.

# Quick Links

* [Features](https://dotnet.github.io/dotNext/features/core/index.html)
* [API documentation](https://dotnet.github.io/dotNext/api/DotNext.html)
* [Benchmarks](https://dotnet.github.io/dotNext/benchmarks.html)
* [NuGet Packages](https://www.nuget.org/profiles/rvsakno)

# AI Agent Skills
.NEXT provides [Agent Skills](https://agentskills.io) that teach AI coding agents (Claude Code, Codex, GitHub Copilot, Cursor and others) how to use the libraries efficiently:
* `dotnext-core` - Optional and Result monads, timestamps, type maps, console app lifetime, etc.
* `dotnext-threading` - asynchronous programming, async locks, etc.
* `dotnext-concurrency` - concurrent data structures
* `dotnext-memory` - allocation-free memory routines, buffer writers, memory pooling

To install:

Claude Code:
```sh
/plugin marketplace add dotnet/dotNext
/plugin install dotnext-skills@dotnext
```

Codex:
```sh
codex plugin marketplace add dotnet/dotNext
codex plugin add dotnext-skills@dotnext
```

Any agent supporting Agent Skills, via [skills CLI](https://github.com/vercel-labs/skills):
```sh
npx skills add dotnet/dotNext
```

Alternatively, copy the skill folders from [ai/plugins/dotnext-skills/skills](ai/plugins/dotnext-skills/skills) to the skills directory of your agent, e.g. `.claude/skills/` for Claude Code, or `.agents/skills/` for Codex and GitHub Copilot.

# What's new
Release Date: 12-06-2026

<a href="https://www.nuget.org/packages/dotnext/6.16.0">DotNext 6.16.0</a>
* Validate rented buffer lengths returned by custom `MemoryAllocator<T>` implementations
* Fixed buffer reallocation, bounds checking, disposal, and reference-type clearing edge cases in `BufferWriter<T>`, `PoolingBufferWriter<T>`, `PoolingArrayBufferWriter<T>`, and `InlineBufferWriter<T>`
* Fixed edge cases in `Base64Encoder` and `Base64Decoder` across small chunks, split padding, whitespace, and short output buffers
* Fixed bugs and edge cases in `SparseBufferWriter<T>` and `SparseMemoryStream` (position calculation, growth overflow, `Clear`/`Dispose` state reset, and empty-chunk handling)
* Fixed concurrency, memory-ordering, null-handling, and enumerator bugs in `TypeMap`, `TypeMap<TValue>`, `ConcurrentTypeMap`, `ConcurrentTypeMap<TValue>`, and `ConcurrentGrowableArray<T>`
* Fixed bugs and edge cases in `RangeSet<T>` and `Set.Range`
* Added allocation-free UTF-8 enum formatting in interpolated string handlers
* Supported non-canonical `bool` values, optimized SIMD in `Number.FromBits`, and guarded raw-memory/SIMD fast paths for endianness and custom types
* Fixed length overflow in `BinaryTransformations` bitwise operations
* Fixed `CollectionType.GetItemType` behavior for arrays
* Removed the default finalizer from `Disposable` and avoided unnecessary CAS operations on unexpected disposal states
* Added `Leb128<T>.GetByteCount` and renamed `Leb128<T>.MaxSizeInBytes` to `MaxByteCount`
* Fixed `ReadOnlySequence<T>` comparison bugs, added single-segment fast paths, and introduced `ReadOnlySequence<T>.Copy`
* Added `Atomic<T>.WriteLockScope.IsValid` and handled multiple `Dispose` calls safely

<a href="https://www.nuget.org/packages/dotnext.metaprogramming/6.16.0">DotNext.Metaprogramming 6.16.0</a>
* Fixed `LockExpression` / `LockStatement` validation and added `System.Threading.Lock` support
* Fixed indexer resolution to prefer `this[Index]` over `this[int]` and added support for primitive integer index parameters
* Fixed validation, reduction, `Update`/`VisitChildren` preservation, and type inference issues across expression tree nodes (`AwaitExpression`, `ForEachExpression`, `ForExpression`, `WhileExpression`, `UsingExpression`, `WithExpression`, `NullCoalescingAssignmentExpression`, `NullSafetyExpression`, `MutationExpression`, `InterpolationExpression`, `RangeExpression`, `SliceExpression`, `ItemIndexExpression`, `UnsignedRightShiftExpression`, `RefAnyValExpression`, `WriteLineExpression`, `AsyncResultExpression`, and checked multiply)

<a href="https://www.nuget.org/packages/dotnext.unsafe/6.16.0">DotNext.Unsafe 6.16.0</a>
* Fixed `Pointer<T>` checked arithmetic operators, unsigned address comparison/formatting, and validation
* Added optional `pinned` parameter (default `false`) to `Pointer<T>.ToArray` and `Pointer<T>.ToByteArray`
* Extended `PointerMarshaller<T>` and `OpaqueValueMarshaller<T>` to support `MarshalMode.Default`

<a href="https://www.nuget.org/packages/dotnext.threading/6.16.0">DotNext.Threading 6.16.0</a>
* Fixed deadlock conditions in `QueuedSynchronizer` and derived async synchronization primitives
* Fixed data loss and deadlock bugs in `PersistentChannel`, `PersistentChannelReader`, `PersistentChannelWriter`, and `ChannelCursor`
* Fixed synchronization race and token validation bugs in `ManualResetCompletionSource` ([318](https://github.com/dotnet/dotNext/issues/318))
* Reduced redundant atomic CAS operations in `AsyncBridge`

<a href="https://www.nuget.org/packages/dotnext.io/6.16.0">DotNext.IO 6.16.0</a>
* Optimized buffer allocations and fixed string encoding issues in `BufferWriter`, `IAsyncBinaryWriter`, `FileWriter`, `StreamExtensions`, `PipeExtensions`, and `EncodingContext`
* Added `LengthFormat.MinByteCount` property
* Fixed character decoding and validation in `DecodingTextReader` and `TextStreamExtensions`
* Fixed empty-stream handling and per-stream null validation in `SparseStream` and `StreamExtensions`
* Fixed empty-segment handling in `BufferReader.Append` and `PipeExtensions`

<a href="https://www.nuget.org/packages/dotnext.net.cluster/6.16.0">DotNext.Net.Cluster 6.16.0</a>
* Fixed `ReplicationBarrier` / `LeaderState` commit index calculation and quorum/term handling ([319](https://github.com/dotnet/dotNext/issues/319))
* Added `TermViolationException` and enforced monotonically non-decreasing log entry terms across `WriteAheadLog`, `ConsensusOnlyState`, and `RaftCluster` ([320](https://github.com/dotnet/dotNext/issues/320))
* Improved `WriteAheadLog` exception reporting and checked the data path for direct I/O
* Fixed HyParView bugs where the local node could be added to its own passive view or produce an asymmetric active view on low-priority `Neighbor` rejection
* Replaced `IRumorSender` with `RumorSender` extension methods for `IPeerMesh<TPeer>`
* Added `PeerController.WaitForPendingCommandsAsync` barrier before broadcasting rounds
* Changed `PeerController.ReportFailedPeerAsync` to `protected` and added `protected PeerController.CombineTokens`

<a href="https://www.nuget.org/packages/dotnext.aspnetcore.cluster/6.16.0">DotNext.AspNetCore.Cluster 6.16.0</a>
* Added automatic failure reporting for unavailable HyParView peers on outbound HTTP requests
* Updated HyParView HTTP peer controller for membership view fixes

<a href="https://www.nuget.org/packages/dotnext.maintenanceservices/1.16.0">DotNext.MaintenanceServices 1.16.0</a>
* Updated dependencies

Changelog for previous versions located [here](./CHANGELOG.md).

# Release & Support Policy
The libraries are versioned according to [Semantic Versioning 2.0](https://semver.org/).

| Version | .NET compatibility | Support Level |
| ---- | ---- | ---- |
| 0.x | .NET Standard 2.0 | :x: |
| 1.x | .NET Standard 2.0 | :x: |
| 2.x | .NET Standard 2.1 | :x: |
| 3.x | .NET Standard 2.1, .NET 5 | :x: |
| 4.x | .NET 6 | :x: |
| 5.x | .NET 8 | :x: |
| 6.x | .NET 10 | :heavy_check_mark: |

:x: - unsupported, :white_check_mark: - bug and security fixes only, :heavy_check_mark: - active development

# Development Process
Philosophy of development process:
1. All libraries in .NEXT family are available for various .NET form factors: Mono, WASM, NativeAOT
1. Minimal set of dependencies
1. Provide high-quality documentation
1. Stay cross-platform
1. Provide benchmarks

# Contributing
This project welcomes contributions and suggestions.  Most contributions require you to agree to a
Contributor License Agreement (CLA) declaring that you have the right to, and actually do, grant us
the rights to use your contribution. For details, visit https://cla.microsoft.com.

When you submit a pull request, a CLA-bot will automatically determine whether you need to provide
a CLA and decorate the PR appropriately (e.g., label, comment). Simply follow the instructions
provided by the bot. You will only need to do this once across all repos using our CLA.

This project has adopted the [.NET Foundation Code of Conduct](https://dotnetfoundation.org/code-of-conduct).
For more information see the [Code of Conduct FAQ](https://www.contributor-covenant.org/faq/) or
contact [conduct@dotnetfoundation.org](mailto:conduct@dotnetfoundation.org) with any additional questions or comments.