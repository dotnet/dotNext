using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.Logging;
using LingerOption = System.Net.Sockets.LingerOption;
using NullLoggerFactory = Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory;

namespace DotNext.Net.Cluster.Consensus.Raft;

using Buffers;
using Membership;
using Security;
using NetworkTransport;
using NetworkTransport.ConnectionOriented.Custom;
using NetworkTransport.ConnectionOriented.Tcp;

public partial class RaftCluster
{
    /// <summary>
    /// Represents transport-agnostic configuration of cluster member.
    /// </summary>
    public abstract class NodeConfiguration : INodeConfiguration,
#pragma warning disable CS0618 // Type or member is obsolete
        IClusterMemberConfiguration
#pragma warning restore CS0618 // Type or member is obsolete
    {
        private readonly ElectionTimeout electionTimeout;
        private readonly TimeSpan? requestTimeout;

        private protected NodeConfiguration()
            => electionTimeout = Raft.ElectionTimeout.Recommended;

        internal TagList MeasurementTags => new()
        {
            { IRaftCluster.LocalAddressMeterAttributeName, PublicEndPoint.ToString() },
        };

        /// <summary>
        /// Gets the address used for hosting local member.
        /// </summary>
        protected abstract EndPoint HostEndPoint { get; }

        /// <summary>
        /// Gets the address of the local member visible to other members.
        /// </summary>
        [AllowNull]
        public EndPoint PublicEndPoint
        {
            get => field ?? HostEndPoint;
            init;
        }

        /// <summary>
        /// Gets or sets the storage for cluster configuration.
        /// </summary>
        /// <remarks>
        /// <see langword="null"/> value means in-memory configuration storage.
        /// </remarks>
        [AllowNull]
        [Obsolete("Use RaftCluster.ConfigurationStorage property directly.")]
        public IClusterConfigurationStorage<EndPoint> ConfigurationStorage
        {
            get => field ??= new InMemoryClusterConfigurationStorage(this.As<INodeConfiguration>().EndPointComparer)
            {
                MemoryAllocator = MemoryAllocator,
            };
            init;
        }

        IEqualityComparer<EndPoint> INodeConfiguration.EndPointComparer => EqualityComparer<EndPoint>.Default;

        /// <summary>
        /// Gets or sets threshold of the heartbeat timeout.
        /// </summary>
        /// <remarks>
        /// The threshold should be in range (0, 1). The heartbeat timeout is computed as
        /// <see cref="LowerElectionTimeout"/> timeout multiplied by threshold. The default is 0.5.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">Attempts to set invalid value.</exception>
        [Obsolete("Use RaftCluster.HeartbeatThreshold property directly.")]
        public double HeartbeatThreshold
        {
            get;
            init => field = value is > 0D and < 1D ? value : throw new ArgumentOutOfRangeException(nameof(value));
        } = 0.5D;

        /// <summary>
        /// Gets lower possible value of leader election timeout, in milliseconds.
        /// </summary>
        [Obsolete("Use RaftCluster.ElectionTimeoutBoundaries property directly.")]
        public int LowerElectionTimeout
        {
            get => electionTimeout.LowerValue;
            init => electionTimeout = electionTimeout with { LowerValue = value };
        }

        /// <summary>
        /// Gets or sets memory allocator to be used for network I/O.
        /// </summary>
        [AllowNull]
        [Obsolete("Use RaftCluster.MemoryAllocator property directly.")]
        public MemoryAllocator<byte> MemoryAllocator
        {
            get => field ?? MemoryAllocator<byte>.Default;
            init;
        }

        /// <summary>
        /// Gets or sets the delegate that can be used to announce the node to the cluster
        /// if <see cref="ColdStart"/> is <see langword="false"/>.
        /// </summary>
        [Obsolete("Use RaftCluster.Announcer property directly.")]
        public ClusterMemberAnnouncer<EndPoint>? Announcer
        {
            get;
            init;
        }

        /// <summary>
        /// Gets or sets the numbers of rounds used to warm up a fresh node which wants to join the cluster.
        /// </summary>
        [Obsolete("Use RaftCluster.WarmupRounds property directly.")]
        public int WarmupRounds
        {
            get;
            init => field = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
        } = 10;

        /// <summary>
        /// Gets or sets a value indicating that the initial node in the cluster is starting.
        /// </summary>
        [Obsolete("Use RaftCluster.ColdStart property directly.")]
        public bool ColdStart { get; init; } = true;

        /// <summary>
        /// Gets or sets request processing timeout.
        /// </summary>
        [Obsolete("Use RaftCluster.RequestTimeout property directly.")]
        public TimeSpan RequestTimeout
        {
            get => requestTimeout ?? TimeSpan.FromMilliseconds(LowerElectionTimeout);
            init => requestTimeout = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }

        internal bool HasRequestTimeout => requestTimeout.HasValue;

        /// <summary>
        /// Gets upper possible value of leader election timeout, in milliseconds.
        /// </summary>
        [Obsolete("Use RaftCluster.ElectionTimeoutBoundaries property directly.")]
        public int UpperElectionTimeout
        {
            get => electionTimeout.UpperValue;
            init => electionTimeout = electionTimeout with { UpperValue = value };
        }

        /// <summary>
        /// Gets or sets logger factory using for internal logging.
        /// </summary>
        [AllowNull]
        [CLSCompliant(false)]
        public ILoggerFactory LoggerFactory
        {
            get => field ?? NullLoggerFactory.Instance;
            init;
        }

        /// <inheritdoc/>
        ElectionTimeout IClusterMemberConfiguration.ElectionTimeout => electionTimeout;

        /// <summary>
        /// Gets metadata associated with local cluster member.
        /// </summary>
        [Obsolete("Use RaftCluster.Metadata property directly.")]
        public IDictionary<string, string> Metadata { get; } = new Dictionary<string, string>();

        /// <inheritdoc cref="RaftCluster{TMember}.Standby"/>
        [Obsolete("Use RaftCluster.Standby property directly.")]
        public bool Standby { get; init; }

        /// <inheritdoc cref="RaftCluster{TMember}.AggressiveLeaderStickiness"/>
        [Obsolete("Use RaftCluster.AggressiveLeaderStickiness property directly.")]
        public bool AggressiveLeaderStickiness { get; init; }

        /// <inheritdoc cref="RaftCluster{TMember}.MaxReplicationLag"/>
        [Obsolete("Use RaftCluster.MaxReplicationLag property directly.")]
        public int MaxReplicationLag
        {
            get;
            init => field = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
        } = 16;

        /// <inheritdoc cref="RaftCluster{TMember}.IsLeaderLeaseEnabled"/>
        [Obsolete("Use RaftCluster.IsLeaderLeaseEnabled property directly.")]
        public bool IsLeaderLeaseEnabled { get; init; }

        internal abstract RaftClusterMember CreateClient(ILocalMember localMember, EndPoint endPoint);

        internal abstract IServer CreateServer(ILocalMember localMember);
    }

    /// <summary>
    /// Provides configuration of cluster node whose communication is based on custom network transport.
    /// </summary>
    [CLSCompliant(false)]
    public sealed class CustomTransportConfiguration : NodeConfiguration, IConnectionOrientedTransportConfiguration
    {
        private readonly IConnectionListenerFactory serverFactory;
        private readonly IConnectionFactory clientFactory;
        private readonly TimeSpan? connectTimeout;

        /// <summary>
        /// Initializes a new custom transport settings.
        /// </summary>
        /// <param name="localNodeHostAddress">The address used to listen requests to the local node.</param>
        /// <param name="serverConnFactory">The connection factory that is used to listen incoming connections.</param>
        /// <param name="clientConnFactory">The connection factory that is used to produce outbound connections.</param>
        /// <exception cref="ArgumentNullException"><paramref name="localNodeHostAddress"/> or <paramref name="serverConnFactory"/> or <paramref name="clientConnFactory"/> is <see langword="null"/>.</exception>
        public CustomTransportConfiguration(EndPoint localNodeHostAddress, IConnectionListenerFactory serverConnFactory,
            IConnectionFactory clientConnFactory)
        {
            ArgumentNullException.ThrowIfNull(localNodeHostAddress);
            ArgumentNullException.ThrowIfNull(serverConnFactory);
            ArgumentNullException.ThrowIfNull(clientConnFactory);

            serverFactory = serverConnFactory;
            clientFactory = clientConnFactory;
            HostEndPoint = localNodeHostAddress;
        }

        /// <summary>
        /// Gets or sets the connection timeout, in milliseconds.
        /// </summary>
        public TimeSpan ConnectTimeout
        {
#pragma warning disable CS0618 // Type or member is obsolete
            get => connectTimeout ?? TimeSpan.FromMilliseconds(LowerElectionTimeout * HeartbeatThreshold);
#pragma warning restore CS0618 // Type or member is obsolete
            init => connectTimeout = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }

        /// <inheritdoc />
        protected override EndPoint HostEndPoint { get; }

        /// <summary>
        /// Gets or sets a comparer for <see cref="EndPoint"/> data type.
        /// </summary>
        [AllowNull]
        public IEqualityComparer<EndPoint> EndPointComparer
        {
            get => field ?? EqualityComparer<EndPoint>.Default;
            init;
        }

        IEqualityComparer<EndPoint> INodeConfiguration.EndPointComparer => EndPointComparer;

        internal override GenericClient CreateClient(ILocalMember localMember, EndPoint endPoint) => new(localMember, endPoint)
        {
            RequestTimeout = localMember[TimeoutType.RequestTimeout],
            ConnectTimeout = connectTimeout.GetValueOrDefault(localMember[TimeoutType.HeartbeatTimeout]),
            ConnectionFactory = clientFactory,
        };

        internal override GenericServer CreateServer(ILocalMember localMember)
            => new(HostEndPoint, localMember, LoggerFactory)
            {
                ReceiveTimeout = localMember[TimeoutType.RequestTimeout],
                ListenerFactory = serverFactory,
            };
    }

    /// <summary>
    /// Provides configuration of cluster node whose communication is based on network
    /// transport implemented by .NEXT library.
    /// </summary>
    public abstract class BuiltInTransportConfiguration : NodeConfiguration
    {
        private protected BuiltInTransportConfiguration(IPEndPoint hostAddress)
        {
            HostEndPoint = hostAddress ?? throw new ArgumentNullException(nameof(hostAddress));
            TimeToLive = 64;
        }

        /// <inheritdoc />
        protected sealed override IPEndPoint HostEndPoint { get; }

        /// <summary>
        /// Gets or sets the maximum number of parallel requests that can be handled simultaneously.
        /// </summary>
        /// <remarks>
        /// By default, it is 10.
        /// </remarks>
        /// <exception cref="ArgumentOutOfRangeException">Supplied value is equal to or less than zero.</exception>
        public int ServerBacklog
        {
            get;
            init => field = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
        } = 10;

        /// <summary>
        /// Gets or sets a value that specifies the Time To Live (TTL) value of Internet Protocol (IP) packets.
        /// </summary>
        public byte TimeToLive
        {
            get;
            init;
        }
    }

    /// <summary>
    /// Represents configuration of the local cluster node that relies on TCP transport.
    /// </summary>
    public sealed class TcpConfiguration : BuiltInTransportConfiguration, IConnectionOrientedTransportConfiguration
    {
        private readonly TimeSpan? gracefulShutdown, connectTimeout;

        /// <summary>
        /// Initializes a new TCP transport settings.
        /// </summary>
        /// <param name="localNodeHostAddress">The address used to listen requests to the local node.</param>
        public TcpConfiguration(IPEndPoint localNodeHostAddress)
            : base(localNodeHostAddress)
        {
        }

        /// <summary>
        /// Gets configuration that specifies whether a TCP socket will
        /// delay its closing in an attempt to send all pending data.
        /// </summary>
        public LingerOption LingerOption { get; } = ITcpTransport.CreateDefaultLingerOption();

        /// <summary>
        /// Gets or sets timeout used for graceful shutdown of the server.
        /// </summary>
        public TimeSpan GracefulShutdownTimeout
        {
#pragma warning disable CS0618 // Type or member is obsolete
            get => gracefulShutdown ?? RequestTimeout;
#pragma warning restore CS0618 // Type or member is obsolete
            init => gracefulShutdown = value;
        }

        /// <summary>
        /// Gets or sets the size of logical block that can be transmitted
        /// to the remote host without requesting the next block.
        /// </summary>
        /// <remarks>
        /// This property allows to reduce signal traffic between endpoints
        /// and affects performance of <see cref="IRaftClusterMember.AppendEntriesAsync{TEntry, TList}"/>,
        /// <see cref="IRaftClusterMember.InstallSnapshotAsync"/> and
        /// <see cref="IClusterMember.GetMetadataAsync"/> methods. Ideally, the value
        /// must be equal to average size of single log entry.
        /// </remarks>
        public int TransmissionBlockSize
        {
            get;
            init => field = ITcpTransport.ValidateTransmissionBlockSize(value);
        } = ushort.MaxValue;

        /// <summary>
        /// Gets or sets transport-level encryption options.
        /// </summary>
        /// <value><see langword="null"/> to disable transport-level encryption.</value>
        public SslOptions? SslOptions
        {
            get;
            init;
        }

        /// <summary>
        /// Gets or sets TCP connection timeout, in milliseconds.
        /// </summary>
        public TimeSpan ConnectTimeout
        {
#pragma warning disable CS0618 // Type or member is obsolete
            get => connectTimeout ?? TimeSpan.FromMilliseconds(LowerElectionTimeout * HeartbeatThreshold);
#pragma warning restore CS0618 // Type or member is obsolete
            init => connectTimeout = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }

        internal override TcpClient CreateClient(ILocalMember localMember, EndPoint endPoint)
            => new(localMember, endPoint)
            {
                RequestTimeout = localMember[TimeoutType.RequestTimeout],
                TransmissionBlockSize = TransmissionBlockSize,
                LingerOption = LingerOption,
                Ttl = TimeToLive,
                SslOptions = SslOptions?.CreateClientOptions(endPoint),
                ConnectTimeout = connectTimeout.GetValueOrDefault(localMember[TimeoutType.HeartbeatTimeout]),
            };

        internal override TcpServer CreateServer(ILocalMember localMember)
            => new(HostEndPoint, ServerBacklog, localMember, LoggerFactory)
            {
                ReceiveTimeout = localMember[TimeoutType.RequestTimeout],
                TransmissionBlockSize = TransmissionBlockSize,
                LingerOption = LingerOption,
                GracefulShutdownTimeout = (int)gracefulShutdown.GetValueOrDefault(localMember[TimeoutType.RequestTimeout]).TotalMilliseconds,
                Ttl = TimeToLive,
                SslOptions = SslOptions?.ServerOptions,
            };
    }

    private interface IConnectionOrientedTransportConfiguration : INodeConfiguration
    {
        TimeSpan ConnectTimeout { get; init; }
    }

    private interface INodeConfiguration
    {
        IEqualityComparer<EndPoint> EndPointComparer { get; }
    }
}