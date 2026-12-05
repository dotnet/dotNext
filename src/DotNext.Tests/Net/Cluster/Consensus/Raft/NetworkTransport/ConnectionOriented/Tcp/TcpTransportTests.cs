using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging.Abstractions;
using static System.Threading.Timeout;

namespace DotNext.Net.Cluster.Consensus.Raft.NetworkTransport.ConnectionOriented.Tcp;

using Buffers;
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
            MemoryAllocator = MemoryAllocator<byte>.Default,
            TransmissionBlockSize = 65535,
            GracefulShutdownTimeout = 2000,
            SslOptions = useSsl ? CreateServerSslOptions() : null
        };

        TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            MemoryAllocator = MemoryAllocator<byte>.Default,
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
            MemoryAllocator = MemoryAllocator<byte>.Default,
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
            MemoryAllocator = MemoryAllocator<byte>.Default,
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
            MemoryAllocator = MemoryAllocator<byte>.Default,
            ReceiveTimeout = timeout,
            TransmissionBlockSize = 65535,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            MemoryAllocator = MemoryAllocator<byte>.Default,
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
            MemoryAllocator = MemoryAllocator<byte>.Default,
            ReceiveTimeout = timeout,
            TransmissionBlockSize = 65535,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            MemoryAllocator = MemoryAllocator<byte>.Default,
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
            MemoryAllocator = MemoryAllocator<byte>.Default,
            ReceiveTimeout = timeout,
            TransmissionBlockSize = 300,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            MemoryAllocator = MemoryAllocator<byte>.Default,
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
            MemoryAllocator = MemoryAllocator<byte>.Default,
            TransmissionBlockSize = 400,
            ReceiveTimeout = timeout,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            MemoryAllocator = MemoryAllocator<byte>.Default,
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
            MemoryAllocator = MemoryAllocator<byte>.Default,
            TransmissionBlockSize = 400,
            ReceiveTimeout = timeout,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            MemoryAllocator = MemoryAllocator<byte>.Default,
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
            MemoryAllocator = MemoryAllocator<byte>.Default,
            ReceiveTimeout = timeout,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            MemoryAllocator = MemoryAllocator<byte>.Default,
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
            MemoryAllocator = MemoryAllocator<byte>.Default,
            TransmissionBlockSize = 350,
            ReceiveTimeout = timeout,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            MemoryAllocator = MemoryAllocator<byte>.Default,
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
            var config = new RaftCluster.TcpConfiguration(new IPEndPoint(IPAddress.Loopback, port))
            {
                ColdStart = coldStart,
                ConfigurationStorage = null,
                IsLeaderLeaseEnabled = true,
            };

            return new(config)
            {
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
            var config = new RaftCluster.TcpConfiguration(new IPEndPoint(IPAddress.Loopback, port))
            {
                ColdStart = coldStart,
                ConfigurationStorage = null,
            };

            return new(config)
            {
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
            var config = new RaftCluster.TcpConfiguration(new IPEndPoint(IPAddress.Loopback, port))
            {
                ColdStart = coldStart,
                ConfigurationStorage = null,
            };
            return new(config)
            {
                AuditTrail = log,
            };
        }
    }

    [Fact]
    public Task RequestSynchronization()
    {
        static TcpServer CreateServer(ILocalMember member, EndPoint address, TimeSpan timeout) => new(address, 100, member, NullLoggerFactory.Instance)
        {
            MemoryAllocator = MemoryAllocator<byte>.Default,
            TransmissionBlockSize = 350,
            ReceiveTimeout = timeout,
            GracefulShutdownTimeout = 2000
        };

        static TcpClient CreateClient(EndPoint address, ILocalMember member, TimeSpan timeout) => new(member, address)
        {
            MemoryAllocator = MemoryAllocator<byte>.Default,
            RequestTimeout = timeout,
            ConnectTimeout = timeout,
            TransmissionBlockSize = 350,
        };

        return SendingSynchronizationRequestTest(CreateServer, CreateClient);
    }

    [Fact]
    public static async Task ConcurrentElection()   // https://github.com/dotnet/dotNext/issues/168
    {
        await using var host1 = new RaftCluster(CreateConfiguration(Host1Port)) { AuditTrail = new ConsensusOnlyState() };
        await using var host2 = new RaftCluster(CreateConfiguration(Host2Port)) { AuditTrail = new ConsensusOnlyState() };
        await using var host3 = new RaftCluster(CreateConfiguration(Host3Port)) { AuditTrail = new ConsensusOnlyState() };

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
        await using var host1 = new RaftCluster(CreateConfiguration(Host1Port)) { AuditTrail = wal1 };
        await host1.StartAsync(TestToken);
        
        await using var wal2 = CreateWal();
        await using var host2 = new RaftCluster(CreateConfiguration(Host2Port)) { AuditTrail = wal2 };
        await host2.StartAsync(TestToken);
        
        await using var wal3 = CreateWal();
        await using var host3 = new RaftCluster(CreateConfiguration(Host3Port)) { AuditTrail = wal3 };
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
        await using var host1 = new RaftCluster(CreateConfiguration(Host1Port, coldStart: true)) { AuditTrail = wal1 };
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
        await using var host1 = new RaftCluster(CreateConfiguration(Host1Port, coldStart: true)) { AuditTrail = wal1 };
        await host1.StartAsync(TestToken);

        await host1.WaitForLeadershipAsync(TestToken);
        var currentTerm = host1.Term;

        await ThrowsAsync<NotLeaderException>(host1.ReplicateAsync(new EmptyLogEntry { Term = currentTerm + 1L }, TestToken).AsTask);
        await ThrowsAsync<NotLeaderException>(host1.ReplicateAsync(new EmptyLogEntry { Term = currentTerm - 1L }, TestToken).AsTask);
        Equal(0L, wal1.LastEntryIndex);

        // Simulate AuditTrail.Term advancing while LeaderState is still on the previous term
        await ((IPersistentState)wal1).UpdateTermAsync(currentTerm + 1L, resetLastVote: false, TestToken);
        await ThrowsAsync<NotLeaderException>(host1.ReplicateAsync(ReadOnlyMemory<byte>.Empty, token: TestToken).AsTask);
        Equal(0L, wal1.LastEntryIndex);

        // Simulate a higher-term entry present in AuditTrail while LeaderState is still on the previous term
        await ((IPersistentState)wal1).AppendAsync(new EmptyLogEntry { Term = currentTerm + 1L }, TestToken);
        var ex = await ThrowsAsync<NotLeaderException>(host1.ReplicateAsync(new EmptyLogEntry { Term = currentTerm }, TestToken).AsTask);
        IsType<TermViolationException>(ex.InnerException);
        Equal(1L, wal1.LastEntryIndex);

        await host1.StopAsync(TestToken);
    }

    [Fact]
    public static async Task WalVersioning()
    {
        await using var wal1 = CreateWal(version: 1);
        await using var host1 = new RaftCluster(CreateConfiguration(Host1Port)) { AuditTrail = wal1 };
        await host1.StartAsync(TestToken);

        await using var wal2 = CreateWal();
        await using var host2 = new RaftCluster(CreateConfiguration(Host2Port)) { AuditTrail = wal2 };
        await host2.StartAsync(TestToken);

        // host1 has higher version, so it cannot be a leader
        await host2.WaitForLeadershipAsync(TestToken);
    }
    
    private static RaftCluster.TcpConfiguration CreateConfiguration(int port, bool coldStart = false)
    {
        var result = new RaftCluster.TcpConfiguration(new IPEndPoint(IPAddress.Loopback, port))
        {
            // LowerElectionTimeout = 1000,
            // UpperElectionTimeout = 2000,
            ColdStart = coldStart,
            LoggerFactory = CreateDebugLoggerFactory(port),
            ConfigurationStorage = null,
        };

        if (!coldStart)
        {
            var configuration = result.ConfigurationStorage as InMemoryClusterConfigurationStorage<EndPoint>;
            NotNull(configuration);
            var builder = configuration.CreateInitialConfigurationBuilder();

            builder.Add(new IPEndPoint(IPAddress.Loopback, Host1Port));
            builder.Add(new IPEndPoint(IPAddress.Loopback, Host2Port));
            builder.Add(new IPEndPoint(IPAddress.Loopback, Host3Port));

            builder.Build();
        }

        return result;
    }
}
