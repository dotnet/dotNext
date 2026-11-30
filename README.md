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
Release Date: 11-30-2026

<a href="https://www.nuget.org/packages/dotnext/6.15.0">DotNext 6.15.0</a>
* Improved performance of `Span.Move` and `Span.Swap` extensions
* Fixed `Span.Swap` edge cases
* `SpanOwner<T>` now respects `DotNext.Buffers.MemoryAllocator.Default.UseArrayPool` feature switch
* Fixed lost writes in `UserDataStorage` when the storage grows to a new type
* Fixed stray thread interruption in synchronous `ValueTask` wait
* Fixed race condition in `BlockingOperations` cancellation via thread interruption

<a href="https://www.nuget.org/packages/dotnext.metaprogramming/6.15.0">DotNext.Metaprogramming 6.15.0</a>
* Updated dependencies

<a href="https://www.nuget.org/packages/dotnext.unsafe/6.15.0">DotNext.Unsafe 6.15.0</a>
* Improved performance of `UnmanagedMemoryPool<T>` when allocation tracking is enabled

<a href="https://www.nuget.org/packages/dotnext.threading/6.15.0">DotNext.Threading 6.15.0</a>
* Added `LeaseProvider<TKey, TMetadata>.Forget` method to cancel the lease tracking

<a href="https://www.nuget.org/packages/dotnext.io/6.15.0">DotNext.IO 6.15.0</a>
* Performance and functional fixes in `FileBufferingWriter` class
* Introduced ReadExactly extension method for [RandomAccess](https://learn.microsoft.com/en-us/dotnet/api/system.io.randomaccess) class
* Fixed incorrect chars decoding + detect incorrect length in the stream
* Optimized `PipeExtensions.ReadAtLeastAsync` method
* Fixed decoding of UTF-8 sequences when a small buffer is supplied
* Don't allocate memory for length-prefixed data before it arrives
* Stop copying from a stream when the pipe reader has completed
* Fixed loss of encoder state when encoding strings without a length prefix
* Report too small buffer consistently in `StreamExtensions` class
* Fixed `PoolingBufferedStream` buffer management
* Fixed `StreamSegment` length management and disposal
* Fixed `IAsyncBinaryWriter` implementation in `FileWriter` class
* Fixed buffer leak in `SequenceReader`, `PipeExtensions`, and `FileReader` classes
* Fix lost cancellation in [PipeReader](https://learn.microsoft.com/en-us/dotnet/api/system.io.pipelines.pipereader) decoding helpers

<a href="https://www.nuget.org/packages/dotnext.net.cluster/6.15.0">DotNext.Net.Cluster 6.15.0</a>
* `WriteAheadLog` recovers correctly from crash if partition file wasn't flushed, so the file on disk is empty
* Fix flow control, stream rejection and connection handling in multiplexing protocol. The change bumps the protocol version:
  *  Window updates (`AdjustWindow`) are sent and applied after one side has
     finished sending
  * `PauseWriterThreshold = 0` is rejected by `MultiplexingOptions.BufferOptions`
  * Full backlog actually rejects the stream on the server side
  * A rejected client stream stops sending its outbound data
  * The protocol drops frames for an unknown or rejected stream correctly

<a href="https://www.nuget.org/packages/dotnext.aspnetcore.cluster/6.15.0">DotNext.AspNetCore.Cluster 6.15.0</a>
* Updated dependencies

<a href="https://www.nuget.org/packages/dotnext.maintenanceservices/1.15.0">DotNext.MaintenanceServices 1.15.0</a>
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