using System.Buffers.Binary;
using System.Net;
using System.Reflection;
using System.Text;

namespace DotNext.Net.Cluster.Consensus.Raft.StateMachine;

using Buffers.Binary;
using Membership;
using Text.Json;
using Threading;
using static IO.DataTransferObject;
using LogEntryConsumer = IO.Log.LogEntryConsumer<IRaftLogEntry, Missing>;
using LogEntryList = IO.Log.LogEntryProducer<IRaftLogEntry>;

[Collection(TestCollections.WriteAheadLog)]
public sealed class WriteAheadLogTests : Test
{
    [Fact]
    public static async Task LockManager()
    {
        await using var lockManager = new WriteAheadLog.LockManager();
        await lockManager.AcquireReadLockAsync(TestToken);

        var readBarrierTask = lockManager.AcquireReadBarrierAsync(TestToken).AsTask();
        lockManager.ReleaseReadLock();

        await readBarrierTask.WaitAsync(TestToken);
    }
    
    [Fact]
    public static async Task StateManipulations()
    {
        IPersistentState state;
        var member = ClusterMemberId.FromEndPoint(new IPEndPoint(IPAddress.IPv6Loopback, 3232));

        var options = new WriteAheadLog.Options
        {
            Location = GetTempPath(),
        };
        
        await using (var wal = new WriteAheadLog(options, IStateMachine.CreateNoOp()))
        {
            state = wal;
            Equal(0, state.Term);
            Equal(1, await state.IncrementTermAsync(default, TestToken));
            True(state.IsVotedFor(default));
            await state.UpdateVotedForAsync(member, TestToken);
            False(state.IsVotedFor(default));
            True(state.IsVotedFor(member));
        }

        //now open state again to check persistence
        await using (var wal = new WriteAheadLog(options, IStateMachine.CreateNoOp()))
        {
            state = wal;
            Equal(1, state.Term);
            False(state.IsVotedFor(default));
            True(state.IsVotedFor(member));
        }
    }
    
    [Fact]
    public static async Task EmptyLogEntry()
    {
        var dir = GetTempPath();
        await using var auditTrail = new WriteAheadLog(new() { Location = dir }, IStateMachine.CreateNoOp());
        await auditTrail.AppendAsync(new EmptyLogEntry { Term = 10 }, TestToken);

        Equal(1, auditTrail.LastEntryIndex);
        Equal(1L, await auditTrail.CommitAsync(1L, TestToken));
        Equal(1, auditTrail.LastCommittedEntryIndex);
        Func<IReadOnlyList<IRaftLogEntry>, long?, CancellationToken, ValueTask<Missing>> checker = static (entries, snapshotIndex, _) =>
        {
            Equal(10, entries[0].Term);
            Equal(0, entries[0].Length);
            True(entries[0].IsReusable);
            False(entries[0].IsSnapshot);
            return default;
        };
        await auditTrail.ReadAsync(new LogEntryConsumer(checker), 1L, auditTrail.LastEntryIndex, TestToken);
        Equal(0L, await auditTrail.CommitAsync(auditTrail.LastEntryIndex, TestToken));
    }

    [Fact]
    public static async Task ContextFlow()
    {
        var dir = GetTempPath();
        var stateMachine = new ContextAwareStateMachine();
        await using var wal = new WriteAheadLog(new() { Location = dir }, stateMachine);

        const string context = "Context";
        Equal(1L, await wal.AppendAsync(new Blittable<long> { Value = 42L }, context, TestToken));
        Equal(2L, await wal.AppendAsync(ReadOnlyMemory<byte>.Empty, context: null, TestToken));

        await wal.CommitAsync(wal.LastEntryIndex, TestToken);
        await wal.WaitForApplyAsync(2L, TestToken);

        Equal(context, Contains(1L, stateMachine.Context));
    }

    [Fact]
    public static async Task ExceptionFlow()
    {
        var dir = GetTempPath();
        var stateMachine = new BrokenStateMachine();
        await using var wal = new WriteAheadLog(new() { Location = dir }, stateMachine);

        Equal(1L, await wal.AppendAsync(RandomBytes(16), context: null, TestToken));

        await wal.CommitAsync(wal.LastEntryIndex, TestToken);
        var e = await ThrowsAsync<PendingTaskInterruptedException>(wal.WaitForApplyAsync(1L, TestToken).AsTask);
        IsType<ArithmeticException>(IsType<WriteAheadLog.InternalException>(e.InnerException).InnerException);

        await ThrowsAsync<WriteAheadLog.InternalException>(wal.CommitAsync(1L, TestToken).AsTask);
    }

    [Fact]
    public static async Task QueryAppendEntries()
    {
        var entry1 = new TestLogEntry("SET X = 0") { Term = 42L };
        var entry2 = new TestLogEntry("SET Y = 1") { Term = 43L };

        var dir = GetTempPath();
        await using var wal = new WriteAheadLog(new() { Location = dir }, IStateMachine.CreateNoOp());

        // entry 1
        Func<IReadOnlyList<IRaftLogEntry>, long?, CancellationToken, ValueTask<Missing>> checker = (entries, snapshotIndex, _) =>
        {
            Null(snapshotIndex);
            Equal(1L, entries.Count);
            Equal(0L, entries[0].Term);
            return default;
        };
        await wal.ReadAsync(new LogEntryConsumer(checker) { LogEntryMetadataOnly = true }, 0L, wal.LastEntryIndex, TestToken);

        Equal(1L, await wal.AppendAsync(entry1, TestToken));
        checker = async (entries, snapshotIndex, token) =>
        {
            Null(snapshotIndex);

            Equal(2, entries.Count);
            Equal(0L, entries.First().Term); // element 0
            Equal(42L, entries.Skip(1).First().Term); // element 1
            Equal(entry1.Content, await entries[1].ToStringAsync(Encoding.UTF8, token: token));
            return Missing.Value;
        };

        await wal.ReadAsync(new LogEntryConsumer(checker), 0L, wal.LastEntryIndex, TestToken);

        // entry 2
        Equal(2L, await wal.AppendAsync(entry2, TestToken));
        checker = async (entries, snapshotIndex, token) =>
        {
            Null(snapshotIndex);
            Single(entries);
            Equal(43L, entries[0].Term);
            Equal(entry2.Content, await entries[0].ToStringAsync(Encoding.UTF8, token: token));
            return Missing.Value;
        };

        await wal.ReadAsync(new LogEntryConsumer(checker), 2L, wal.LastEntryIndex, TestToken);
    }

    [Fact]
    public static async Task ParallelReads()
    {
        ReadOnlyMemory<byte> payload = RandomBytes(64);
        var dir = GetTempPath();
        await using var wal = new WriteAheadLog(new() { Location = dir }, IStateMachine.CreateNoOp());

        Equal(1L, await wal.AppendAsync(payload, token: TestToken));
        Func<IReadOnlyList<IRaftLogEntry>, long?, CancellationToken, ValueTask<Missing>> checker2 = async (entries, snapshotIndex, token) =>
        {
            Null(snapshotIndex);
            Equal(2, entries.Count);
            Equal(0L, entries[0].Term);
            Equal(wal.As<IPersistentState>().Term, entries[1].Term);
            Equal(payload, await entries[1].ToByteArrayAsync(token: token));
            return Missing.Value;
        };
        Func<IReadOnlyList<IRaftLogEntry>, long?, CancellationToken, ValueTask<Missing>> checker1 = async (entries, snapshotIndex, token) =>
        {
            Null(snapshotIndex);
            Equal(2, entries.Count);
            Equal(0L, entries[0].Term);
            Equal(payload, await entries[1].ToByteArrayAsync(token: token));
            
            //execute reader inside another reader which is not possible for ConsensusOnlyState
            return await wal.ReadAsync(new LogEntryConsumer(checker2), 0L, wal.LastEntryIndex, token);
        };
        await wal.ReadAsync(new LogEntryConsumer(checker1), 0L, wal.LastEntryIndex, TestToken);
    }
    
    [Fact]
    public static async Task AppendWhileReading()
    {
        var dir = GetTempPath();
        await using var wal = new WriteAheadLog(new() { Location = dir }, IStateMachine.CreateNoOp());

        ReadOnlyMemory<byte> payload = RandomBytes(64);
        await wal.AppendAsync(payload, token: TestToken);

        Func<IReadOnlyList<IRaftLogEntry>, long?, CancellationToken, ValueTask<long>> checker = async (entries, snapshotIndex, token) =>
        {
            Null(snapshotIndex);
            Equal(2, entries.Count);
            Equal(0L, entries[0].Term);

            Equal(payload, await entries[1].ToByteArrayAsync(token: token));

            // append a new log entry
            return await wal.AppendAsync(RandomBytes(64), token: token);
        };

        var index = await wal.ReadAsync(new IO.Log.LogEntryConsumer<IRaftLogEntry, long>(checker), 0L, wal.LastEntryIndex, TestToken);
        Equal(2L, index);
    }

    [Fact]
    public static async Task AppendLargeEntry()
    {
        var dir = GetTempPath();

        var options = new WriteAheadLog.Options { Location = dir };
        await using var wal = new WriteAheadLog(options, IStateMachine.CreateNoOp());

        var payload = new TestLogEntry(Random.Shared.GetString(Alphabet, options.ChunkSize * 2));
        Equal(1L, await wal.AppendAsync(payload, token: TestToken));

        Func<IReadOnlyList<IRaftLogEntry>, long?, CancellationToken, ValueTask<Missing>> checker = async (entries, snapshotIndex, token) =>
        {
            Null(snapshotIndex);
            
            Equal(payload.Content, await entries[0].ToStringAsync(Encoding.UTF8, token: token));
            return Missing.Value;
        };

        await wal.ReadAsync(new LogEntryConsumer(checker), 1L, 1L, TestToken);
    }

    [Theory]
    [InlineData(WriteAheadLog.MemoryManagementStrategy.PrivateMemory, false)]
    [InlineData(WriteAheadLog.MemoryManagementStrategy.PrivateMemory, true)]
    [InlineData(WriteAheadLog.MemoryManagementStrategy.SharedMemory, false)]
    public static async Task Overwrite(WriteAheadLog.MemoryManagementStrategy strategy, bool noBuffering)
    {
        var entry1 = new TestLogEntry("SET X = 0") { Term = 42L };
        var entry2 = new TestLogEntry("SET Y = 1") { Term = 43L };
        var entry3 = new TestLogEntry("SET Z = 2") { Term = 44L };
        var entry4 = new TestLogEntry("SET U = 3") { Term = 45L };
        var entry5 = new TestLogEntry("SET V = 4") { Term = 46L };
        var dir = GetTempPath();
        await using var wal = new WriteAheadLog(
            new() { Location = dir, MemoryManagement = strategy, NoBuffering = noBuffering },
            IStateMachine.CreateNoOp());

        await wal.AppendAsync(new LogEntryList(entry2, entry3, entry4, entry5), 1L, token: TestToken);
        Equal(4L, wal.LastEntryIndex);
        Equal(0L, wal.LastCommittedEntryIndex);

        await wal.AppendAsync(entry1, 1L, TestToken);
        Equal(1L, wal.LastEntryIndex);
        Equal(0L, wal.LastCommittedEntryIndex);
            
        Func<IReadOnlyList<IRaftLogEntry>, long?, CancellationToken, ValueTask<Missing>> checker = async (entries, snapshotIndex, token) =>
        {
            Null(snapshotIndex);
            Single(entries);
            False(entries[0].IsSnapshot);
            Equal(entry1.Content, await entries[0].ToStringAsync(Encoding.UTF8, token: token));
            return Missing.Value;
        };
        
        await wal.ReadAsync(new LogEntryConsumer(checker), 1L, wal.LastEntryIndex, TestToken);
    }

    [Theory]
    [InlineData(WriteAheadLog.MemoryManagementStrategy.PrivateMemory)]
    [InlineData(WriteAheadLog.MemoryManagementStrategy.SharedMemory)]
    public static async Task Commit(WriteAheadLog.MemoryManagementStrategy strategy)
    {
        var entry1 = new TestLogEntry("SET X = 0") { Term = 42L, Context = 56 };
        var entry2 = new TestLogEntry("SET Y = 1") { Term = 43L };
        var entry3 = new TestLogEntry("SET Z = 2") { Term = 44L };
        var entry4 = new TestLogEntry("SET U = 3") { Term = 45L };
        var entry5 = new TestLogEntry("SET V = 4") { Term = 46L };

        var options = new WriteAheadLog.Options
        {
            Location = GetTempPath(),
            MemoryManagement = strategy,
        };
        
        await using (var wal = new WriteAheadLog(options, IStateMachine.CreateNoOp()))
        {
            Equal(1L, await wal.AppendAsync(entry1, TestToken));
            await wal.AppendAsync(new LogEntryList(entry2, entry3, entry4, entry5), 2L, token: TestToken);

            Equal(1L, await wal.CommitAsync(1L, TestToken));
            Equal(2L, await wal.CommitAsync(3L, TestToken));
            Equal(0L, await wal.CommitAsync(2L, TestToken));
            Equal(3L, wal.LastCommittedEntryIndex);
            Equal(5L, wal.LastEntryIndex);

            await ThrowsAsync<InvalidOperationException>(wal.AppendAsync(entry1, 1L, TestToken).AsTask);
        }

        //read again
        await using (var wal = new WriteAheadLog(options, new ContextAwareStateMachine()))
        {
            Equal(3L, wal.LastCommittedEntryIndex);
            Equal(5L, wal.LastEntryIndex);

            using var reader = await wal.ReadAsync(1L, wal.LastEntryIndex, TestToken);
            False(reader[0].IsSnapshot);
            Equal(entry1.Content, await reader[0].ToStringAsync(Encoding.UTF8, token: TestToken));
            Equal(entry2.Content, await reader[1].ToStringAsync(Encoding.UTF8,  token: TestToken));
            Equal(entry3.Content, await reader[2].ToStringAsync(Encoding.UTF8,  token: TestToken));
        }
    }

    [Fact]
    public static async Task IncrementalState()
    {
        var dir = GetTempPath();
        await using var stateMachine = new SumStateMachine(new(dir));
        await using var wal = new WriteAheadLog(new() { Location = dir }, stateMachine);

        Memory<byte> buffer = new byte[sizeof(long)];
        const long count = 1000L;
        for (var i = 0L; i < count; i++)
        {
            BinaryPrimitives.WriteInt64LittleEndian(buffer.Span, i);

            var index = await wal.AppendAsync(buffer, token: TestToken);
            await wal.CommitAsync(index, TestToken);
            await wal.WaitForApplyAsync(index, TestToken);
        }

        Equal(count * (0L + count - 1L) / 2L, stateMachine.Value);
    }

    [Theory]
    [InlineData(WriteAheadLog.IntegrityHashAlgorithm.None)]
    [InlineData(WriteAheadLog.IntegrityHashAlgorithm.Crc32)]
    [InlineData(WriteAheadLog.IntegrityHashAlgorithm.Crc64)]
    [InlineData(WriteAheadLog.IntegrityHashAlgorithm.XxHash32)]
    [InlineData(WriteAheadLog.IntegrityHashAlgorithm.XxHash64)]
    [InlineData(WriteAheadLog.IntegrityHashAlgorithm.XxHash3)]
    public static async Task StateRecovery(WriteAheadLog.IntegrityHashAlgorithm hashAlg)
    {
        const long count = 1000L;
        var dir = GetTempPath();
        await using (var wal = new WriteAheadLog(new() { Location = dir, HashAlgorithm = hashAlg },
                         IStateMachine.CreateNoOp(snapshotThreshold: count * 2)))
        {
            Memory<byte> buffer = new byte[sizeof(long)];
            var index = 0L;
            for (var i = 0L; i < count; i++)
            {
                BinaryPrimitives.WriteInt64LittleEndian(buffer.Span, i);
                index = await wal.AppendAsync(buffer, token: TestToken);
            }

            await wal.CommitAsync(index, TestToken);
            await wal.WaitForApplyAsync(index, TestToken);
        }

        await using var stateMachine = new SumStateMachine(new(dir));
        await stateMachine.RestoreAsync(TestToken);
        await using (var wal = new WriteAheadLog(new() { Location = dir, HashAlgorithm = hashAlg }, stateMachine))
        {
            await wal.InitializeAsync(TestToken);

            Equal(count * (0L + count - 1L) / 2L, stateMachine.Value);
        }
    }

    [Fact]
    public static void EmptyReader()
    {
        var reader = new WriteAheadLog.LogEntryReader();
        Empty(reader);
    }
    
    [Fact]
    public static async Task JsonSerialization()
    {
        var dir = GetTempPath();
        await using var stateMachine = new JsonStateMachine(new(dir));
        await using var wal = new WriteAheadLog(new() { Location = dir }, stateMachine);
        
        await wal.AppendJsonAsync(new TestJsonObject { StringField = "Entry1" }, token: TestToken);
        var index = await wal.AppendJsonAsync(new TestJsonObject { StringField = "Entry2" },  token: TestToken);
        await wal.CommitAsync(index, TestToken);
        await wal.WaitForApplyAsync(index, TestToken);
        Equal(2, stateMachine.Entries.Count);

        var payload = stateMachine.Entries[0];
        Equal("Entry1", payload.StringField.Value);

        payload = stateMachine.Entries[1];
        Equal("Entry2", payload.StringField.Value);
    }
    
    [Fact]
    public static async Task ImportLog()
    {
        const long count = 1000L;
        await using var source = new WriteAheadLog(new()
            { Location = GetTempPath() }, IStateMachine.CreateNoOp(count * 2));
        
        {
            Memory<byte> buffer = new byte[sizeof(long)];
            var index = 0L;
            for (var i = 0L; i < count; i++)
            {
                BinaryPrimitives.WriteInt64LittleEndian(buffer.Span, i);
                index = await source.AppendAsync(buffer, token: TestToken);
            }

            await source.CommitAsync(index, TestToken);
            await source.WaitForApplyAsync(index, TestToken);
            await source.FlushAsync(TestToken);
        }

        var dir = GetTempPath();
        await using var stateMachine = new SumStateMachine(new(dir));
        await using var destination = new WriteAheadLog(new() { Location = dir, ChunkSize = Environment.SystemPageSize * 2 }, stateMachine);
        
        {
            await destination.InitializeAsync(TestToken);
            await destination.ImportAsync(source, TestToken);

            Equal(count * (0L + count - 1L) / 2L, stateMachine.Value);
        }
    }

    [Fact]
    public static async Task CaptureConfiguration()
    {
        var dir = GetTempPath();
        await using var wal = new WriteAheadLog(new() { Location = dir }, IStateMachine.CreateNoOp(2));
        IClusterConfigurationStorage<EndPoint> storage = new InMemoryClusterConfigurationStorage(EqualityComparer<EndPoint>.Default);
        wal.ConfigurationStorage = storage;

        var config = await storage.LoadConfigurationAsync(TestToken);
        var address = new IPEndPoint(IPAddress.Loopback, 9141);
        config = config.Add(address);
        await wal.AppendAsync(config, TestToken);

        Empty((await storage.LoadConfigurationAsync(TestToken)).Members);

        var configEvent = new TaskCompletionSource<IClusterConfiguration<EndPoint>>();
        storage.ConfigurationChanged += DelegateHelpers.ToAsync<IClusterConfiguration<EndPoint>>(configEvent.SetResult);
        await wal.CommitAsync(1L, TestToken);
        
        config = await configEvent.Task.WaitAsync(TestToken);
        Contains(address, config.Members);
        
        var (_, version) = await storage.As<IClusterConfigurationStorage>().LoadConfigurationAsync(TestToken);
        Equal(1, version);
        
        config = await storage.LoadConfigurationAsync(TestToken);
        Contains(address, config.Members);
    }

    [Fact]
    public static async Task RejectLowerTermOnTailAppend()
    {
        var dir = GetTempPath();
        await using var wal = new WriteAheadLog(new() { Location = dir }, IStateMachine.CreateNoOp());

        Equal(1L, await wal.AppendAsync(new EmptyLogEntry { Term = 10L }, TestToken));

        var ex = await ThrowsAsync<TermViolationException>(wal.AppendAsync(new EmptyLogEntry { Term = 9L }, TestToken).AsTask);
        Equal(9L, ex.ActualTerm);
        Equal(10L, ex.ExpectedTerm);
        Equal(1L, wal.LastEntryIndex);

        ex = await ThrowsAsync<TermViolationException>(wal.AppendAsync(new BinaryLogEntry { Term = 9L, Content = new byte[] { 1 } }, TestToken).AsTask);
        Equal(9L, ex.ActualTerm);
        Equal(10L, ex.ExpectedTerm);

        ex = await ThrowsAsync<TermViolationException>(wal.AppendAsync(new TestLogEntry("stale") { Term = 9L }, TestToken).AsTask);
        Equal(9L, ex.ActualTerm);
        Equal(10L, ex.ExpectedTerm);

        ex = await ThrowsAsync<TermViolationException>(wal.AppendAsync(new EmptyLogEntry { Term = 9L }, 2L, TestToken).AsTask);
        Equal(9L, ex.ActualTerm);
        Equal(10L, ex.ExpectedTerm);

        ex = await ThrowsAsync<TermViolationException>(wal.AppendAsync(new LogEntryList(new EmptyLogEntry { Term = 10L }, new EmptyLogEntry { Term = 9L }), 2L, token: TestToken).AsTask);
        Equal(9L, ex.ActualTerm);
        Equal(10L, ex.ExpectedTerm);

        // Overwrite of uncommitted entry at index 1 with lower term must succeed and update lastTerm
        await wal.AppendAsync(new EmptyLogEntry { Term = 9L }, 1L, TestToken);
        Equal(1L, wal.LastEntryIndex);
        Equal(2L, await wal.AppendAsync(new EmptyLogEntry { Term = 9L }, TestToken));

        ex = await ThrowsAsync<TermViolationException>(wal.AppendAsync(new EmptyLogEntry { Term = 8L }, TestToken).AsTask);
        Equal(8L, ex.ActualTerm);
        Equal(9L, ex.ExpectedTerm);
    }

    [Fact]
    public static async Task RestoreLastTermOnRestart()
    {
        var options = new WriteAheadLog.Options { Location = GetTempPath() };

        await using (var wal = new WriteAheadLog(options, IStateMachine.CreateNoOp()))
        {
            Equal(1L, await wal.AppendAsync(new EmptyLogEntry { Term = 10L }, TestToken));
            Equal(1L, await wal.CommitAsync(1L, TestToken));
            Equal(2L, await wal.AppendAsync(new EmptyLogEntry { Term = 12L }, TestToken));
        }

        // Uncommitted tail term 12 must be restored synchronously
        await using (var wal = new WriteAheadLog(options, IStateMachine.CreateNoOp()))
        {
            var ex = await ThrowsAsync<TermViolationException>(wal.AppendAsync(new EmptyLogEntry { Term = 11L }, TestToken).AsTask);
            Equal(11L, ex.ActualTerm);
            Equal(12L, ex.ExpectedTerm);

            // Overwrite uncommitted index 2 with term 11 and commit
            await wal.AppendAsync(new EmptyLogEntry { Term = 11L }, 2L, TestToken);
            Equal(1L, await wal.CommitAsync(2L, TestToken));
        }

        // Committed tail term 11 must be restored synchronously
        await using (var wal = new WriteAheadLog(options, IStateMachine.CreateNoOp()))
        {
            var ex = await ThrowsAsync<TermViolationException>(wal.AppendAsync(new EmptyLogEntry { Term = 10L }, TestToken).AsTask);
            Equal(10L, ex.ActualTerm);
            Equal(11L, ex.ExpectedTerm);
            Equal(3L, await wal.AppendAsync(new EmptyLogEntry { Term = 11L }, TestToken));
        }
    }

    [Fact]
    public static async Task RestoreLastTermFromSnapshotOnRestart()
    {
        var dir = GetTempPath();
        Memory<byte> buffer = new byte[sizeof(long)];

        await using (var stateMachine = new SumStateMachine(new(dir)))
        await using (var wal = new WriteAheadLog(new() { Location = dir }, stateMachine))
        {
            long index = 0L;
            for (var i = 0L; i < 5L; i++)
            {
                BinaryPrimitives.WriteInt64LittleEndian(buffer.Span, i);
                index = await wal.AppendAsync(new BinaryLogEntry { Term = 15L, Content = buffer }, TestToken);
            }

            await wal.CommitAsync(index, TestToken);
            await wal.WaitForApplyAsync(index, TestToken);
        }

        await using (var stateMachine = new SumStateMachine(new(dir)))
        {
            await stateMachine.RestoreAsync(TestToken);
            await using var wal = new WriteAheadLog(new() { Location = dir }, stateMachine);

            var ex = await ThrowsAsync<TermViolationException>(wal.AppendAsync(new EmptyLogEntry { Term = 14L }, TestToken).AsTask);
            Equal(14L, ex.ActualTerm);
            Equal(15L, ex.ExpectedTerm);

            Equal(6L, await wal.AppendAsync(new EmptyLogEntry { Term = 15L }, TestToken));
        }
    }
}