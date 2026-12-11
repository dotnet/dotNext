using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static System.Threading.Timeout;

namespace DotNext.Net.Cluster.Consensus.Raft.NetworkTransport.ConnectionOriented.Tcp;

using Membership;
using NetworkTransport;
using Replication;
using StateMachine;

[Collection(TestCollections.Raft)]
public sealed partial class TcpTransportTests : TransportTestSuite
{
    private const int Host1Port = 3362;
    private const int Host2Port = 3363;
    private const int Host3Port = 3364;
    
    private static X509Certificate2 LoadCertificate()
    {
        using var rawCertificate = typeof(TcpTransportTests).Assembly.GetManifestResourceStream(typeof(Test), "node.pfx");
        using var ms = new MemoryStream(1024);
        rawCertificate?.CopyTo(ms);
        ms.Seek(0, SeekOrigin.Begin);
        return X509CertificateLoader.LoadPkcs12(ms.ToArray(), "1234");
    }

    private static SslServerAuthenticationOptions CreateServerSslOptions() => new()
    {
        AllowRenegotiation = true,
        EncryptionPolicy = EncryptionPolicy.RequireEncryption,
        ServerCertificate = LoadCertificate()
    };

    private static SslClientAuthenticationOptions CreateClientSslOptions() => new()
    {
        AllowRenegotiation = true,
        TargetHost = "localhost",
        RemoteCertificateValidationCallback = ValidateCert
    };

    private static bool ValidateCert(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors sslPolicyErrors)
        => true;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task RequestResponse(bool useSsl)
    {
        TcpServer CreateServer(ILocalMember member, EndPoint address, TimeSpan timeout) => new(address, 2, member, NullLoggerFactory.Instance)
        {
            ReceiveTimeout = timeout,
            TransmissionBlockSize = 65535,
            GracefulShutdownTimeout = 2000,
            SslOptions = useSsl ? CreateServerSslOptions() : null
        };

        TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            RequestTimeout = timeout,
            ConnectTimeout = timeout,
            TransmissionBlockSize = 65535,
            SslOptions = useSsl ? CreateClientSslOptions() : null,
        };

        return RequestResponseTest(CreateServer, CreateClient);
    }

    [Fact]
    public async Task ConnectionClosedAfterTlsHandshake()
    {
        // backlog 1: the timeout sources come from a pool that keeps one
        var serverAddr = new IPEndPoint(IPAddress.Loopback, 3790);
        await using var server = new TcpServer(serverAddr, 1, CreateLocalMember(), NullLoggerFactory.Instance)
        {
            ReceiveTimeout = TimeSpan.FromMilliseconds(300),
            TransmissionBlockSize = 65535,
            GracefulShutdownTimeout = 2000,
            SslOptions = CreateServerSslOptions()
        };
        await server.StartAsync(TestToken);

        // A completes the TLS handshake and sends nothing: the handshake's timeout source goes back to the pool
        using var a = new System.Net.Sockets.Socket(serverAddr.AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
        await a.ConnectAsync(serverAddr, TestToken);
        await using var tls = new SslStream(new System.Net.Sockets.NetworkStream(a, ownsSocket: false));
        await tls.AuthenticateAsClientAsync(CreateClientSslOptions(), TestToken);

        // B never starts its handshake: it takes the same source from the pool, times out, and the source is disposed
        using var b = new System.Net.Sockets.Socket(serverAddr.AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
        await b.ConnectAsync(serverAddr, TestToken);
        Equal(0, await b.ReceiveAsync(new byte[1], TestToken)); // closed by the server after the timeout

        // A leaves before its first message: the connection must not return the handshake's source to the pool again
        // (it threw ObjectDisposedException from async void HandleConnection, which ended the process)
        a.Shutdown(System.Net.Sockets.SocketShutdown.Both);
        a.Close();
        await Task.Delay(500, TestToken);

        // the server still answers
        using var client = new TcpClient(CreateLocalMember(), serverAddr)
        {
            RequestTimeout = DefaultTimeout,
            ConnectTimeout = DefaultTimeout,
            TransmissionBlockSize = 65535,
            SslOptions = CreateClientSslOptions(),
        };
        True((await client.As<IRaftClusterMember>().VoteAsync(42L, 1L, 56L, TestToken)).Value);
    }

    [Fact]
    public Task StressTest()
    {
        static TcpServer CreateServer(ILocalMember member, EndPoint address, TimeSpan timeout) => new(address, 100, member, NullLoggerFactory.Instance)
        {
            ReceiveTimeout = timeout,
            TransmissionBlockSize = 65535,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            RequestTimeout = timeout,
            ConnectTimeout = timeout,
            TransmissionBlockSize = 65535,
        };

        return StressTestCore(CreateServer, CreateClient);
    }

    [Fact]
    public Task RequestTimeout()
    {
        static TcpServer CreateServer(ILocalMember member, EndPoint address, TimeSpan timeout) => new(address, 2, member, NullLoggerFactory.Instance)
        {
            ReceiveTimeout = timeout,
            TransmissionBlockSize = 65535,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            RequestTimeout = timeout,
            ConnectTimeout = timeout,
            TransmissionBlockSize = 65535,
        };

        return RequestTimeoutTest(CreateServer, CreateClient);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task MetadataRequestResponse(bool smallAmountOfMetadata)
    {
        static TcpServer CreateServer(ILocalMember member, EndPoint address, TimeSpan timeout) => new(address, 100, member, NullLoggerFactory.Instance)
        {
            ReceiveTimeout = timeout,
            TransmissionBlockSize = 300,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            RequestTimeout = timeout,
            ConnectTimeout = timeout,
            TransmissionBlockSize = 300,
        };

        return MetadataRequestResponseTest(CreateServer, CreateClient, smallAmountOfMetadata);
    }

    [Theory]
    [InlineData(0, ReceiveEntriesBehavior.ReceiveAll, false)]
    [InlineData(0, ReceiveEntriesBehavior.ReceiveFirst, false)]
    [InlineData(0, ReceiveEntriesBehavior.DropAll, false)]
    [InlineData(0, ReceiveEntriesBehavior.DropFirst, false)]
    [InlineData(512, ReceiveEntriesBehavior.ReceiveAll, false)]
    [InlineData(512, ReceiveEntriesBehavior.ReceiveFirst, false)]
    [InlineData(512, ReceiveEntriesBehavior.DropAll, false)]
    [InlineData(512, ReceiveEntriesBehavior.DropFirst, false)]
    [InlineData(50, ReceiveEntriesBehavior.ReceiveAll, false)]
    [InlineData(50, ReceiveEntriesBehavior.ReceiveFirst, false)]
    [InlineData(50, ReceiveEntriesBehavior.DropAll, false)]
    [InlineData(50, ReceiveEntriesBehavior.DropFirst, false)]
    [InlineData(0, ReceiveEntriesBehavior.ReceiveAll, true)]
    [InlineData(0, ReceiveEntriesBehavior.ReceiveFirst, true)]
    [InlineData(0, ReceiveEntriesBehavior.DropAll, true)]
    [InlineData(0, ReceiveEntriesBehavior.DropFirst, true)]
    [InlineData(512, ReceiveEntriesBehavior.ReceiveAll, true)]
    [InlineData(512, ReceiveEntriesBehavior.ReceiveFirst, true)]
    [InlineData(512, ReceiveEntriesBehavior.DropAll, true)]
    [InlineData(512, ReceiveEntriesBehavior.DropFirst, true)]
    [InlineData(50, ReceiveEntriesBehavior.ReceiveAll, true)]
    [InlineData(50, ReceiveEntriesBehavior.ReceiveFirst, true)]
    [InlineData(50, ReceiveEntriesBehavior.DropAll, true)]
    [InlineData(50, ReceiveEntriesBehavior.DropFirst, true)]
    public Task SendingLogEntries(int payloadSize, ReceiveEntriesBehavior behavior, bool useEmptyEntry)
    {
        static TcpServer CreateServer(ILocalMember member, EndPoint address, TimeSpan timeout) => new(address, 100, member, NullLoggerFactory.Instance)
        {
            TransmissionBlockSize = 400,
            ReceiveTimeout = timeout,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            TransmissionBlockSize = 400,
            RequestTimeout = timeout,
            ConnectTimeout = timeout,
        };

        return SendingLogEntriesTest(CreateServer, CreateClient, payloadSize, behavior, useEmptyEntry);
    }

    [Fact]
    public Task SendingLogEntriesAcrossFrames()
    {
        static TcpServer CreateServer(ILocalMember member, EndPoint address, TimeSpan timeout) => new(address, 100, member, NullLoggerFactory.Instance)
        {
            TransmissionBlockSize = 400,
            ReceiveTimeout = timeout,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            TransmissionBlockSize = 400,
            RequestTimeout = timeout,
            ConnectTimeout = timeout,
        };

        return SendingLogEntriesAcrossFramesTest(CreateServer, CreateClient, 1000);
    }

    [Theory]
    [InlineData(0, ReceiveEntriesBehavior.ReceiveAll)]
    [InlineData(0, ReceiveEntriesBehavior.ReceiveFirst)]
    [InlineData(0, ReceiveEntriesBehavior.DropAll)]
    [InlineData(0, ReceiveEntriesBehavior.DropFirst)]
    [InlineData(512, ReceiveEntriesBehavior.ReceiveAll)]
    [InlineData(512, ReceiveEntriesBehavior.ReceiveFirst)]
    [InlineData(512, ReceiveEntriesBehavior.DropAll)]
    [InlineData(512, ReceiveEntriesBehavior.DropFirst)]
    [InlineData(50, ReceiveEntriesBehavior.ReceiveAll)]
    [InlineData(50, ReceiveEntriesBehavior.ReceiveFirst)]
    [InlineData(50, ReceiveEntriesBehavior.DropAll)]
    [InlineData(50, ReceiveEntriesBehavior.DropFirst)]
    public Task SendingLogEntriesAndConfigurationAndSnapshot(int payloadSize, ReceiveEntriesBehavior behavior)
    {
        static TcpServer CreateServer(ILocalMember member, EndPoint address, TimeSpan timeout) => new(address, 100, member, NullLoggerFactory.Instance)
        {
            ReceiveTimeout = timeout,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            RequestTimeout = timeout,
            ConnectTimeout = timeout,
        };

        return SendingSnapshotAndEntriesAndConfiguration(CreateServer, CreateClient, payloadSize, behavior);
    }

    [Theory]
    [InlineData(512)]
    [InlineData(50)]
    [InlineData(0)]
    public Task SendingSnapshot(int payloadSize)
    {
        static TcpServer CreateServer(ILocalMember member, EndPoint address, TimeSpan timeout) => new(address, 100, member, NullLoggerFactory.Instance)
        {
            TransmissionBlockSize = 350,
            ReceiveTimeout = timeout,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            RequestTimeout = timeout,
            ConnectTimeout = timeout,
            TransmissionBlockSize = 350,
        };

        return SendingSnapshotTest(CreateServer, CreateClient, payloadSize);
    }

    [Fact]
    public Task Leadership()
    {
        return LeadershipCore(CreateCluster);

        static RaftCluster CreateCluster(int port, bool coldStart,  IPersistentState wal)
        {
            var config = new RaftCluster.TcpConfiguration(new IPEndPoint(IPAddress.Loopback, port));

            return new(config)
            {
                ColdStart = coldStart,
                ConfigurationStorage = null,
                IsLeaderLeaseEnabled = true,
                AuditTrail = wal,
            };
        }
    }

    [Theory]
    [InlineData(2L, HeartbeatResult.ReplicatedWithLeaderTerm)]
    [InlineData(3L, HeartbeatResult.Replicated)]
    public Task EmptyAppendEntriesAfterEntry(long senderTerm, HeartbeatResult expected)
    {
        return EmptyAppendEntriesAfterEntryCore(CreateCluster, senderTerm, expected);

        static RaftCluster CreateCluster(int port, bool coldStart, IPersistentState wal)
        {
            var config = new RaftCluster.TcpConfiguration(new IPEndPoint(IPAddress.Loopback, port));

            return new(config)
            {
                ColdStart = coldStart,
                ConfigurationStorage = null,
                AuditTrail = wal,
            };
        }
    }

    [Fact]
    public Task ClusterRecovery()
    {
        return ClusterRecoveryCore(CreateCluster);

        static RaftCluster CreateCluster(int port, bool coldStart, IPersistentState log)
        {
            var config = new RaftCluster.TcpConfiguration(new IPEndPoint(IPAddress.Loopback, port));

            return new(config)
            {
                ColdStart = coldStart,
                ConfigurationStorage = null,
                AuditTrail = log,
            };
        }
    }

    [Fact]
    public Task RequestSynchronization()
    {
        static TcpServer CreateServer(ILocalMember member, EndPoint address, TimeSpan timeout) => new(address, 100, member, NullLoggerFactory.Instance)
        {
            TransmissionBlockSize = 350,
            ReceiveTimeout = timeout,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            RequestTimeout = timeout,
            ConnectTimeout = timeout,
            TransmissionBlockSize = 350,
        };

        return SendingSynchronizationRequestTest(CreateServer, CreateClient);
    }

    [Fact]
    public static async Task ConcurrentElection() // https://github.com/dotnet/dotNext/issues/168
    {
        await using var host1 = new RaftCluster(CreateConfiguration(Host1Port))
        {
            ColdStart = false,
            AuditTrail = new ConsensusOnlyState()
        };
        AddTestNodes(host1);

        await using var host2 = new RaftCluster(CreateConfiguration(Host2Port))
        {
            ColdStart = false,
            AuditTrail = new ConsensusOnlyState()
        };
        AddTestNodes(host2);
        await using var host3 = new RaftCluster(CreateConfiguration(Host3Port))
        {
            ColdStart = false,
            AuditTrail = new ConsensusOnlyState()
        };
        AddTestNodes(host3);

        // start in parallel
        await Task.WhenAll(
            Task.Run(() => host1.StartAsync(TestToken), TestToken),
            Task.Run(() => host2.StartAsync(TestToken), TestToken),
            Task.Run(() => host3.StartAsync(TestToken), TestToken));

        var leaders = await Task.WhenAll(
            host1.WaitForLeaderAsync(InfiniteTimeSpan, TestToken),
            host2.WaitForLeaderAsync(InfiniteTimeSpan, TestToken),
            host3.WaitForLeaderAsync(InfiniteTimeSpan, TestToken));

        var leader = default(EndPoint);

        foreach (var member in leaders)
        {
            if (leader is null)
            {
                leader = member.EndPoint;
            }
            else
            {
                Equal(leader, member.EndPoint);
            }
        }

        await host1.StopAsync(TestToken);
        await host2.StopAsync(TestToken);
        await host3.StopAsync(TestToken);
    }

    [Fact]
    public static async Task ReplicateLogEntry()
    {
        await using var wal1 = CreateWal();
        await using var host1 = new RaftCluster(CreateConfiguration(Host1Port))
        {
            ColdStart = false,
            AuditTrail = wal1
        };
        AddTestNodes(host1);
        await host1.StartAsync(TestToken);

        await using var wal2 = CreateWal();
        await using var host2 = new RaftCluster(CreateConfiguration(Host2Port))
        {
            ColdStart = false,
            AuditTrail = wal2
        };
        AddTestNodes(host2);
        await host2.StartAsync(TestToken);

        await using var wal3 = CreateWal();
        await using var host3 = new RaftCluster(CreateConfiguration(Host3Port))
        {
            ColdStart = false,
            AuditTrail = wal3
        };
        AddTestNodes(host3);
        await host3.StartAsync(TestToken);

        await AssertLeadershipAsync(EqualityComparer<EndPoint>.Default, host1, host2, host3);
        var leader = await FindLeaderAsync(host1, host2, host3);

        // Expected index is 2, because index 1 is added by the leader as a write barrier
        await leader.ReplicateAsync(new EmptyLogEntry { Term = leader.Term }, TestToken);
        Equal(2L, leader.AuditTrail.LastCommittedEntryIndex);
        Equal(2L, IsAssignableFrom<WriteAheadLog>(leader.AuditTrail).LastAppliedIndex);
        await leader.As<IReplicationCluster<IRaftLogEntry>>().ReplicateAsync(new EmptyLogEntry { Term = leader.Term }, TestToken);

        await host1.StopAsync(TestToken);
        await host2.StopAsync(TestToken);
        await host3.StopAsync(TestToken);
    }

    [Fact]
    public static async Task SingleNodeDeployment()
    {
        await using var wal1 = CreateWal();
        await using var host1 = new RaftCluster(CreateConfiguration(Host1Port))
        {
            ColdStart = true,
            AuditTrail = wal1
        };
        await host1.StartAsync(TestToken);

        var leadershipToken = await host1.WaitForLeadershipAsync(TestToken);
        False(leadershipToken.IsCancellationRequested);
        
        var leader = await host1.WaitForLeaderAsync(InfiniteTimeSpan, TestToken);
        Equal(Host1Port, IsType<IPEndPoint>(leader.EndPoint).Port);
        
        await host1.StopAsync(TestToken);
    }

    [Fact]
    public static async Task RejectEntryWithMismatchedTerm()
    {
        await using var wal1 = CreateWal();
        await using var host1 = new RaftCluster(CreateConfiguration(Host1Port))
        {
            ColdStart = true,
            AuditTrail = wal1
        };
        await host1.StartAsync(TestToken);

        await host1.WaitForLeadershipAsync(TestToken);
        var currentTerm = host1.Term;

        await ThrowsAsync<NotLeaderException>(host1.ReplicateAsync(new EmptyLogEntry { Term = currentTerm + 1L }, TestToken).AsTask);
        await ThrowsAsync<NotLeaderException>(host1.ReplicateAsync(new EmptyLogEntry { Term = currentTerm - 1L }, TestToken).AsTask);
        Equal(0L, wal1.LastEntryIndex);

        // Simulate AuditTrail.Term advancing while LeaderState is still on the previous term
        await wal1.As<IPersistentState>().UpdateTermAsync(currentTerm + 1L, resetLastVote: false, TestToken);
        await ThrowsAsync<NotLeaderException>(host1.ReplicateAsync(ReadOnlyMemory<byte>.Empty, token: TestToken).AsTask);
        Equal(0L, wal1.LastEntryIndex);

        // Simulate a higher-term entry present in AuditTrail while LeaderState is still on the previous term
        await wal1.As<IPersistentState>().AppendAsync(new EmptyLogEntry { Term = currentTerm + 1L }, TestToken);
        var ex = await ThrowsAsync<NotLeaderException>(host1.ReplicateAsync(new EmptyLogEntry { Term = currentTerm }, TestToken).AsTask);
        IsType<TermViolationException>(ex.InnerException);
        Equal(1L, wal1.LastEntryIndex);

        await host1.StopAsync(TestToken);
    }

    [Fact]
    public static async Task WalVersioning()
    {
        await using var wal1 = CreateWal(version: 1);
        await using var host1 = new RaftCluster(CreateConfiguration(Host1Port))
        {
            ColdStart = false,
            AuditTrail = wal1
        };
        AddTestNodes(host1);
        await host1.StartAsync(TestToken);

        await using var wal2 = CreateWal();
        await using var host2 = new RaftCluster(CreateConfiguration(Host2Port))
        {
            ColdStart = false,
            AuditTrail = wal2
        };
        AddTestNodes(host2);
        await host2.StartAsync(TestToken);

        // host1 has higher version, so it cannot be a leader
        await host2.WaitForLeadershipAsync(TestToken);
    }

    private static RaftCluster.TcpConfiguration CreateConfiguration(int port) => new(new IPEndPoint(IPAddress.Loopback, port))
    {
        // LowerElectionTimeout = 1000,
        // UpperElectionTimeout = 2000,
        LoggerFactory = CreateDebugLoggerFactory(port),
    };

    private static void AddTestNodes(RaftCluster cluster)
    {
        False(cluster.ColdStart);
        var configuration = cluster.ConfigurationStorage as InMemoryClusterConfigurationStorage<EndPoint>;
        NotNull(configuration);
        var builder = configuration.CreateInitialConfigurationBuilder();

        builder.Add(new IPEndPoint(IPAddress.Loopback, Host1Port));
        builder.Add(new IPEndPoint(IPAddress.Loopback, Host2Port));
        builder.Add(new IPEndPoint(IPAddress.Loopback, Host3Port));

        builder.Build();
    }

    [Fact]
    public static async Task WeakReadBarrierWaitsForApply()
    {
        using var inner = new ConsensusOnlyState();
        IPersistentState persistentState = inner;
        await persistentState.UpdateTermAsync(1L, resetLastVote: false, TestToken);
        var index = await persistentState.AppendAsync(new EmptyLogEntry { Term = 1L }, TestToken);
        await inner.CommitAsync(index, TestToken);

        var applyGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var auditTrail = new DelayedApplyPersistentState(inner, applyGate);

        await using var host = new RaftCluster(CreateConfiguration(Host1Port))
        {
            ColdStart = true,
            AuditTrail = auditTrail
        };
        await host.StartAsync(TestToken);
        var ticket = NotNull(host.GetLeadershipTicket(out var expectedToken));

        var barrierTask = NotCompletedSynchronously(host.ApplyReadBarrierAsync(ReadBarrierType.Weak, TestToken));
        var barrierTask2 = NotCompletedSynchronously(host.ApplyReadBarrierAsync(ticket, ReadBarrierType.Weak, TestToken));

        applyGate.SetResult();
        await barrierTask;
        await barrierTask2;
        Equal(expectedToken, await host.WaitForLeadershipAsync(TestToken));

        // Subsequent weak barrier completes immediately once applied
        await CompletedSynchronously(host.ApplyReadBarrierAsync(ReadBarrierType.Weak, TestToken));
        await CompletedSynchronously(host.ApplyReadBarrierAsync(ticket, ReadBarrierType.Weak, TestToken));

        await ThrowsAsync<NotLeaderException>(host.ApplyReadBarrierAsync(default, ReadBarrierType.Weak, TestToken).AsTask);

        await host.StopAsync(TestToken);
    }

    [Fact]
    public static async Task ResignLogsFollowerStateTransition()
    {
        using var loggerFactory = new RecordingLoggerFactory();
        var config = new RaftCluster.TcpConfiguration(new IPEndPoint(IPAddress.Loopback, Host1Port))
        {
            LoggerFactory = loggerFactory,
        };

        using var wal = new ConsensusOnlyState();
        await using var host = new RaftCluster(config)
        {
            ColdStart = true,
            AuditTrail = wal,
        };
        await host.StartAsync(TestToken);
        await host.WaitForLeadershipAsync(TestToken);

        loggerFactory.Events.Clear();
        True(await host.As<ICluster>().ResignAsync(TestToken));

        var events = loggerFactory.Events.ToArray();
        var downgradingIndex = Array.FindIndex(events, static e => e.Name is "DotNext.Net.Cluster.DowngradingToFollowerState");
        var downgradedIndex = Array.FindIndex(events, static e => e.Name is "DotNext.Net.Cluster.DowngradedToFollowerState");

        True(downgradingIndex >= 0);
        True(downgradedIndex > downgradingIndex);

        await host.StopAsync(TestToken);
    }
}

file sealed class RecordingLoggerFactory : ILoggerFactory, ILogger
{
    internal ConcurrentQueue<EventId> Events { get; } = new();

    void ILoggerFactory.AddProvider(ILoggerProvider provider)
    {
    }

    ILogger ILoggerFactory.CreateLogger(string categoryName) => this;

    void IDisposable.Dispose()
    {
    }

    IDisposable ILogger.BeginScope<TState>(TState state) => null;

    bool ILogger.IsEnabled(LogLevel logLevel) => true;

    void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
        => Events.Enqueue(eventId);
}

file sealed class DelayedApplyPersistentState(IPersistentState inner, TaskCompletionSource applyGate) : IPersistentState
{
    public bool IsVotedFor(in ClusterMemberId id) => inner.IsVotedFor(in id);

    public long Term => inner.Term;

    public ValueTask<long> IncrementTermAsync(ClusterMemberId member, CancellationToken token)
        => inner.IncrementTermAsync(member, token);

    public ValueTask UpdateTermAsync(long term, bool resetLastVote, CancellationToken token)
        => inner.UpdateTermAsync(term, resetLastVote, token);

    public ValueTask UpdateVotedForAsync(ClusterMemberId member, CancellationToken token)
        => inner.UpdateVotedForAsync(member, token);

    public IClusterConfigurationStorage ConfigurationStorage
    {
        get => inner.ConfigurationStorage;
        set => inner.ConfigurationStorage = value;
    }

    public long LastCommittedEntryIndex => inner.LastCommittedEntryIndex;

    public long LastEntryIndex => inner.LastEntryIndex;

    public ValueTask WaitForApplyAsync(long index, CancellationToken token)
        => applyGate.Task.IsCompletedSuccessfully
            ? inner.WaitForApplyAsync(index, token)
            : new(WaitCoreAsync(index, token));

    private async Task WaitCoreAsync(long index, CancellationToken token)
    {
        await applyGate.Task.WaitAsync(token).ConfigureAwait(false);
        await inner.WaitForApplyAsync(index, token).ConfigureAwait(false);
    }

    public ValueTask WaitForApplyAsync(CancellationToken token)
        => applyGate.Task.IsCompletedSuccessfully
            ? inner.WaitForApplyAsync(token)
            : new(applyGate.Task.WaitAsync(token));

    public ValueTask<long> CommitAsync(long endIndex, CancellationToken token)
        => inner.CommitAsync(endIndex, token);

    public Task InitializeAsync(CancellationToken token)
        => inner.InitializeAsync(token);

    public ValueTask<TResult> ReadAsync<TResult>(IO.Log.ILogEntryConsumer<IRaftLogEntry, TResult> reader, long startIndex, long endIndex, CancellationToken token)
        => inner.ReadAsync(reader, startIndex, endIndex, token);

    public ValueTask AppendAsync<TEntryImpl>(IO.Log.ILogEntryProducer<TEntryImpl> entries, long startIndex, bool skipCommitted, CancellationToken token)
        where TEntryImpl : IRaftLogEntry
        => inner.AppendAsync(entries, startIndex, skipCommitted, token);

    public ValueTask AppendAsync<TEntryImpl>(TEntryImpl entry, long startIndex, CancellationToken token)
        where TEntryImpl : IRaftLogEntry
        => inner.AppendAsync(entry, startIndex, token);

    public ValueTask<long> AppendAsync<TEntryImpl>(TEntryImpl entry, CancellationToken token)
        where TEntryImpl : IRaftLogEntry
        => inner.AppendAsync(entry, token);
}

