using Microsoft.AspNetCore.Connections;
using System.Net;

namespace DotNext.Net.Cluster.Discovery.HyParView;

using HttpPeerConfiguration = Http.HttpPeerConfiguration;

public sealed class HyParViewControllerTests : Test
{
    private abstract class TestPeerControllerBase : PeerController
    {
        internal readonly UriEndPoint Address;

        protected TestPeerControllerBase(HttpPeerConfiguration configuration)
            : base(configuration)
            => Address = new(configuration.LocalNode);

        protected sealed override bool IsLocalNode(EndPoint peer) => PeerComparer.Equals(peer, Address);

        internal new ValueTask EnqueueJoinAsync(EndPoint joinedPeer, CancellationToken token)
            => base.EnqueueJoinAsync(joinedPeer, token);

        internal new ValueTask EnqueueNeighborAsync(EndPoint sender, bool highPriority, CancellationToken token)
            => base.EnqueueNeighborAsync(sender, highPriority, token);

        internal new ValueTask EnqueueForwardJoinAsync(EndPoint sender, EndPoint joinedPeer, int timeToLive, CancellationToken token)
            => base.EnqueueForwardJoinAsync(sender, joinedPeer, timeToLive, token);

        internal new ValueTask EnqueueDisconnectAsync(EndPoint sender, bool isAlive, CancellationToken token)
            => base.EnqueueDisconnectAsync(sender, isAlive, token);

        internal new ValueTask EnqueueShuffleAsync(EndPoint sender, EndPoint origin, IReadOnlyCollection<EndPoint> peers, int timeToLive, CancellationToken token)
            => base.EnqueueShuffleAsync(sender, origin, peers, timeToLive, token);

        internal new ValueTask EnqueueShuffleReplyAsync(IReadOnlyCollection<EndPoint> peers, CancellationToken token)
            => base.EnqueueShuffleReplyAsync(peers, token);

        internal new ValueTask ReportFailedPeerAsync(EndPoint failedPeer, CancellationToken token)
            => base.ReportFailedPeerAsync(failedPeer, token);
    }

    private sealed class TransportLayer : Dictionary<EndPoint, TestPeerControllerBase>
    {
        internal TransportLayer()
            : base(UriEndPoint.Comparer)
        {
        }
    }

    private sealed class TestPeerController : TestPeerControllerBase
    {
        private readonly UriEndPoint contactNode;
        private readonly TransportLayer transport;
        internal readonly HashSet<EndPoint> DestroyedPeers = new(UriEndPoint.Comparer);
        internal readonly TaskCompletionSource<(EndPoint Receiver, EndPoint JoinedPeer)> FirstForwardJoin =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Action<EndPoint> PeerDestroyed;

        internal TestPeerController(HttpPeerConfiguration configuration, TransportLayer transport)
            : base(configuration)
        {
            this.transport = transport;
            contactNode = configuration.ContactNode is not null ? new(configuration.ContactNode) : null;
        }

        public Task StartAsync(CancellationToken token = default)
        {
            transport.Add(Address, this);
            return StartAsync(contactNode, token);
        }

        public override async Task StopAsync(CancellationToken token = default)
        {
            await base.StopAsync(token);
            transport.Remove(Address);
        }

        protected override ValueTask DestroyAsync(EndPoint peer)
        {
            lock (DestroyedPeers)
                DestroyedPeers.Add(peer);
            PeerDestroyed?.Invoke(peer);
            return ValueTask.CompletedTask;
        }

        protected override void Destroy(EndPoint peer)
        {
            lock (DestroyedPeers)
                DestroyedPeers.Add(peer);
            PeerDestroyed?.Invoke(peer);
        }

        protected override Task JoinAsync(EndPoint contactNode, CancellationToken token)
            => transport[contactNode].EnqueueJoinAsync(Address, token).AsTask();

        protected override Task NeighborAsync(EndPoint neighbor, bool highPriority, CancellationToken token)
            => transport[neighbor].EnqueueNeighborAsync(Address, highPriority, token).AsTask();

        protected override Task ForwardJoinAsync(EndPoint receiver, EndPoint joinedPeer, int timeToLive, CancellationToken token)
        {
            FirstForwardJoin.TrySetResult((receiver, joinedPeer));
            return transport[receiver].EnqueueForwardJoinAsync(Address, joinedPeer, timeToLive, token).AsTask();
        }

        protected override Task DisconnectAsync(EndPoint peer, bool isAlive, CancellationToken token)
            => transport.TryGetValue(peer, out var client) ? client.EnqueueDisconnectAsync(Address, isAlive, token).AsTask() : Task.CompletedTask;

        internal Action<EndPoint, EndPoint[]> ShuffleSent;
        internal Action<EndPoint, EndPoint[]> ShuffleReplySent;

        protected override async Task ShuffleAsync(EndPoint receiver, EndPoint origin, IReadOnlyCollection<EndPoint> peers, int timeToLive, CancellationToken token)
        {
            var copy = peers.ToArray();
            await transport[receiver].EnqueueShuffleAsync(Address, origin ?? Address, copy, timeToLive, token).ConfigureAwait(false);
            ShuffleSent?.Invoke(receiver, copy);
        }

        protected override async Task ShuffleReplyAsync(EndPoint receiver, IReadOnlyCollection<EndPoint> peers, CancellationToken token)
        {
            var copy = peers.ToArray();
            await transport[receiver].EnqueueShuffleReplyAsync(copy, token).ConfigureAwait(false);
            ShuffleReplySent?.Invoke(receiver, copy);
        }
    }

    private static async Task WaitForPeer(PeerController controller, UriEndPoint peer)
    {
        var listener = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<PeerController, PeerEventArgs> handler = (c, a) =>
        {
            if (UriEndPoint.Comparer.Equals(peer, a.PeerAddress))
                listener.TrySetResult();
        };
        controller.PeerDiscovered += handler;
        try
        {
            if (!controller.Neighbors.Contains(peer))
                await listener.Task.WaitAsync(DefaultTimeout);
        }
        finally
        {
            controller.PeerDiscovered -= handler;
        }
    }

    private static async Task WaitForPeerGone(PeerController controller, UriEndPoint peer)
    {
        var listener = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<PeerController, PeerEventArgs> handler = (c, a) =>
        {
            if (UriEndPoint.Comparer.Equals(peer, a.PeerAddress))
                listener.TrySetResult();
        };
        controller.PeerGone += handler;
        try
        {
            if (controller.Neighbors.Contains(peer))
                await listener.Task.WaitAsync(DefaultTimeout);
        }
        finally
        {
            controller.PeerGone -= handler;
        }
    }

    [Fact]
    public static async Task JoinIsForwardedToExistingNeighbor()
    {
        var transport = new TransportLayer();
        using var contact = CreatePeer(3262);
        using var neighbor = CreatePeer(3263, 3262);
        using var joined = CreatePeer(3264, 3262);

        try
        {
            await contact.StartAsync(TestToken);
            var connected = WaitForPeer(neighbor, contact.Address);
            await neighbor.StartAsync(TestToken);
            await connected.WaitAsync(TestToken);

            await joined.StartAsync(TestToken);
            var request = await contact.FirstForwardJoin.Task.WaitAsync(DefaultTimeout, TestToken);

            Equal(neighbor.Address, request.Receiver);
            Equal(joined.Address, request.JoinedPeer);
        }
        finally
        {
            await joined.StopAsync(TestToken);
            await neighbor.StopAsync(TestToken);
            await contact.StopAsync(TestToken);
        }

        TestPeerController CreatePeer(int port, int? contactPort = null)
            => new(new HttpPeerConfiguration
            {
                ActiveViewCapacity = 3,
                PassiveViewCapacity = 6,
                LocalNode = new($"http://localhost:{port}"),
                ContactNode = contactPort is { } value ? new($"http://localhost:{value}") : null,
            }, transport);
    }

    [Fact]
    public static async Task ActiveViewOverflow()
    {
        var transport = new TransportLayer();
        using var peer1 = new TestPeerController(new HttpPeerConfiguration
        {
            ActiveViewCapacity = 3,
            PassiveViewCapacity = 6,
            LowerShufflePeriod = 10,
            UpperShufflePeriod = 5,
            LocalNode = new("http://localhost:3262", UriKind.Absolute)
        },
        transport);

        await peer1.StartAsync(TestToken);

        using var peer2 = new TestPeerController(new HttpPeerConfiguration
        {
            ActiveViewCapacity = 3,
            PassiveViewCapacity = 6,
            LowerShufflePeriod = 10,
            UpperShufflePeriod = 5,
            ContactNode = new("http://localhost:3262"),
            LocalNode = new("http://localhost:3263")
        },
        transport);

        var task = WaitForPeer(peer2, new UriEndPoint(new("http://localhost:3262")));
        await peer2.StartAsync(TestToken);
        await task.WaitAsync(TestToken);

        using var peer3 = new TestPeerController(new HttpPeerConfiguration
        {
            ActiveViewCapacity = 3,
            PassiveViewCapacity = 6,
            LowerShufflePeriod = 10,
            UpperShufflePeriod = 5,
            ContactNode = new("http://localhost:3262"),
            LocalNode = new("http://localhost:3264")
        },
        transport);

        task = WaitForPeer(peer3, new UriEndPoint(new("http://localhost:3262")));
        await peer3.StartAsync(TestToken);
        await task.WaitAsync(TestToken);

        using var peer4 = new TestPeerController(new HttpPeerConfiguration
        {
            ActiveViewCapacity = 3,
            PassiveViewCapacity = 6,
            LowerShufflePeriod = 10,
            UpperShufflePeriod = 5,
            ContactNode = new("http://localhost:3262"),
            LocalNode = new("http://localhost:3265")
        },
        transport);

        task = WaitForPeer(peer4, new UriEndPoint(new("http://localhost:3262")));
        await peer4.StartAsync(TestToken);
        await task.WaitAsync(TestToken);

        using var peer5 = new TestPeerController(new HttpPeerConfiguration
        {
            ActiveViewCapacity = 3,
            PassiveViewCapacity = 6,
            LowerShufflePeriod = 10,
            UpperShufflePeriod = 5,
            ContactNode = new("http://localhost:3262"),
            LocalNode = new("http://localhost:3266")
        },
        transport);

        task = WaitForPeer(peer5, new UriEndPoint(new("http://localhost:3262")));
        await peer5.StartAsync(TestToken);
        await task.WaitAsync(TestToken);

        await peer5.StopAsync(TestToken);
        await peer4.StopAsync(TestToken);
        await peer3.StopAsync(TestToken);
        await peer2.StopAsync(TestToken);
        await peer1.StopAsync(TestToken);
    }

    [Fact]
    public static async Task LowPriorityNeighborRejectionMaintainsSymmetry()
    {
        var transport = new TransportLayer();
        using var peer1 = CreatePeer(3272);
        using var peer2 = CreatePeer(3273, 3272);
        using var peer3 = CreatePeer(3274, 3272);
        using var peer4 = CreatePeer(3275);
        using var peer5 = CreatePeer(3276, 3275);
        using var peer6 = CreatePeer(3277, 3275);

        try
        {
            // Fill peer1 active view: {peer2, peer3}
            await peer1.StartAsync(TestToken);
            await peer2.StartAsync(TestToken);
            await WaitForPeer(peer1, peer2.Address);
            await peer3.StartAsync(TestToken);
            await WaitForPeer(peer1, peer3.Address);

            // Give peer4 two active neighbors {peer5, peer6} and put peer1 in peer4 passive view
            await peer4.StartAsync(TestToken);
            await peer5.StartAsync(TestToken);
            await WaitForPeer(peer4, peer5.Address);
            await peer6.StartAsync(TestToken);
            await WaitForPeer(peer4, peer6.Address);
            await peer4.EnqueueShuffleReplyAsync([peer1.Address], TestToken);

            // Disconnect peer5 from peer4; peer4 is still non-empty ({peer6}) so it sends low-priority Neighbor to peer1.
            // peer1's active view is full so peer1 rejects with Disconnect(isAlive: true), preserving symmetry.
            var discovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            peer4.PeerDiscovered += (_, args) =>
            {
                if (UriEndPoint.Comparer.Equals(peer1.Address, args.PeerAddress))
                    discovered.TrySetResult();
            };
            peer4.PeerGone += (_, args) =>
            {
                if (UriEndPoint.Comparer.Equals(peer1.Address, args.PeerAddress))
                    gone.TrySetResult();
            };

            await peer4.EnqueueDisconnectAsync(peer5.Address, isAlive: false, TestToken);
            await Task.WhenAll(discovered.Task, gone.Task).WaitAsync(DefaultTimeout, TestToken);

            DoesNotContain(peer1.Address, peer4.Neighbors);
            DoesNotContain(peer4.Address, peer1.Neighbors);
        }
        finally
        {
            await peer6.StopAsync(TestToken);
            await peer5.StopAsync(TestToken);
            await peer4.StopAsync(TestToken);
            await peer3.StopAsync(TestToken);
            await peer2.StopAsync(TestToken);
            await peer1.StopAsync(TestToken);
        }

        TestPeerController CreatePeer(int port, int? contactPort = null)
            => new(new HttpPeerConfiguration
            {
                ActiveViewCapacity = 2,
                PassiveViewCapacity = 4,
                LowerShufflePeriod = 10,
                UpperShufflePeriod = 5,
                LocalNode = new($"http://localhost:{port}"),
                ContactNode = contactPort is { } value ? new($"http://localhost:{value}") : null,
            }, transport);
    }

    [Fact]
    public static async Task ShuffleExcludesLocalNode()
    {
        var transport = new TransportLayer();
        using var peer1 = CreatePeer(3282);
        using var peer2 = CreatePeer(3283, 3282);
        using var peer3 = CreatePeer(3284);

        try
        {
            await peer1.StartAsync(TestToken);
            await peer2.StartAsync(TestToken);
            await WaitForPeer(peer1, peer2.Address);
            await peer3.StartAsync(TestToken);

            // Include peer1's own address in shuffle reply alongside peer3; peer1 must not add itself to passive view.
            await peer1.EnqueueShuffleReplyAsync([peer1.Address, peer3.Address], TestToken);

            var discoveredPeer3 = WaitForPeer(peer1, peer3.Address);
            await peer1.ReportFailedPeerAsync(peer2.Address, TestToken);
            await discoveredPeer3.WaitAsync(TestToken);

            Contains(peer3.Address, peer1.Neighbors);
            DoesNotContain(peer1.Address, peer1.Neighbors);
        }
        finally
        {
            await peer3.StopAsync(TestToken);
            await peer2.StopAsync(TestToken);
            await peer1.StopAsync(TestToken);
        }

        TestPeerController CreatePeer(int port, int? contactPort = null)
            => new(new HttpPeerConfiguration
            {
                ActiveViewCapacity = 2,
                PassiveViewCapacity = 4,
                LowerShufflePeriod = 10,
                UpperShufflePeriod = 5,
                LocalNode = new($"http://localhost:{port}"),
                ContactNode = contactPort is { } value ? new($"http://localhost:{value}") : null,
            }, transport);
    }

    [Fact]
    public static async Task ForwardJoinRetriesWhenNeighborFails()
    {
        var transport = new TransportLayer();
        using var peer1 = CreatePeer(3292);
        using var peer2 = CreatePeer(3293, 3292);
        using var peer3 = CreatePeer(3294, 3292);

        try
        {
            await peer1.StartAsync(TestToken);
            await peer2.StartAsync(TestToken);
            await WaitForPeer(peer1, peer2.Address);
            await WaitForPeer(peer2, peer1.Address);

            // Simulate sudden crash of peer2 without graceful StopAsync
            transport.Remove(peer2.Address);
            await peer2.DisposeAsync();

            var peer2Gone = WaitForPeerGone(peer1, peer2.Address);
            var peer3Discovered = WaitForPeer(peer3, peer1.Address);
            await peer3.StartAsync(TestToken);

            await Task.WhenAll(peer2Gone, peer3Discovered).WaitAsync(TestToken);
            DoesNotContain(peer2.Address, peer1.Neighbors);
            Contains(peer3.Address, peer1.Neighbors);
        }
        finally
        {
            await peer3.StopAsync(TestToken);
            await peer1.StopAsync(TestToken);
        }

        TestPeerController CreatePeer(int port, int? contactPort = null)
            => new(new HttpPeerConfiguration
            {
                ActiveViewCapacity = 3,
                PassiveViewCapacity = 6,
                LowerShufflePeriod = 10,
                UpperShufflePeriod = 5,
                LocalNode = new($"http://localhost:{port}"),
                ContactNode = contactPort is { } value ? new($"http://localhost:{value}") : null,
            }, transport);
    }

    [Fact]
    public static async Task ReportFailedPeerDestroysPassivePeer()
    {
        var transport = new TransportLayer();
        using var peer1 = new TestPeerController(new HttpPeerConfiguration
        {
            ActiveViewCapacity = 2,
            PassiveViewCapacity = 4,
            LowerShufflePeriod = 10,
            UpperShufflePeriod = 5,
            LocalNode = new("http://localhost:3302"),
        }, transport);

        var deadPeer = new UriEndPoint(new("http://localhost:3303"));
        var destroyed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer1.PeerDestroyed = peer =>
        {
            if (UriEndPoint.Comparer.Equals(deadPeer, peer))
                destroyed.TrySetResult();
        };

        try
        {
            await peer1.StartAsync(TestToken);
            await peer1.EnqueueShuffleReplyAsync([deadPeer], TestToken);
            await peer1.ReportFailedPeerAsync(deadPeer, TestToken);

            await destroyed.Task.WaitAsync(DefaultTimeout, TestToken);
        }
        finally
        {
            await peer1.StopAsync(TestToken);
        }
    }

    [Fact]
    public static async Task DisposeAsyncWithoutStopAsyncCleansUpPeers()
    {
        var transport = new TransportLayer();
        var peer1 = new TestPeerController(new HttpPeerConfiguration
        {
            ActiveViewCapacity = 2,
            PassiveViewCapacity = 4,
            LowerShufflePeriod = 10,
            UpperShufflePeriod = 20,
            LocalNode = new("http://localhost:3312"),
        }, transport);
        using var peer2 = new TestPeerController(new HttpPeerConfiguration
        {
            ActiveViewCapacity = 2,
            PassiveViewCapacity = 4,
            LowerShufflePeriod = 10,
            UpperShufflePeriod = 5,
            LocalNode = new("http://localhost:3313"),
            ContactNode = new("http://localhost:3312"),
        }, transport);

        await peer1.StartAsync(TestToken);
        await peer2.StartAsync(TestToken);
        await WaitForPeer(peer1, peer2.Address);

        await peer1.DisposeAsync();
        Contains(peer2.Address, peer1.DestroyedPeers);

        await peer2.StopAsync(TestToken);
    }

    [Fact]
    public static async Task ShuffleExchangesPassiveViewPeers()
    {
        var transport = new TransportLayer();
        using var peer1 = CreatePeer(3322);
        using var peer2 = CreatePeer(3323, 3322);
        using var peer3 = CreatePeer(3324);

        try
        {
            await peer1.StartAsync(TestToken);
            var peer1Connected = WaitForPeer(peer1, peer2.Address);
            var peer2Connected = WaitForPeer(peer2, peer1.Address);
            await peer2.StartAsync(TestToken);
            await peer3.StartAsync(TestToken);
            await Task.WhenAll(peer1Connected, peer2Connected).WaitAsync(TestToken);

            // Seed peer2's passive view with peer3.
            await peer2.EnqueueShuffleReplyAsync([peer3.Address], TestToken);

            var replySent = new TaskCompletionSource<EndPoint[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            peer2.ShuffleReplySent = (_, peers) => replySent.TrySetResult(peers);

            // First shuffle: peer1 learns peer3 from peer2's passive view.
            await peer1.EnqueueShuffleAsync(TestToken);
            var firstReply = await replySent.Task.WaitAsync(DefaultTimeout, TestToken);
            Single(firstReply);
            True(UriEndPoint.Comparer.Equals(peer3.Address, firstReply[0]));

            // Second shuffle: exercises endPointBuffer reuse on both peer1 (sender) and peer2 (receiver).
            var secondShuffleSent = new TaskCompletionSource<EndPoint[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            peer1.ShuffleSent = (_, peers) => secondShuffleSent.TrySetResult(peers);
            replySent = new TaskCompletionSource<EndPoint[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            peer2.ShuffleReplySent = (_, peers) => replySent.TrySetResult(peers);

            await peer1.EnqueueShuffleAsync(TestToken);
            var secondAnnouncement = await secondShuffleSent.Task.WaitAsync(DefaultTimeout, TestToken);
            Single(secondAnnouncement);
            True(UriEndPoint.Comparer.Equals(peer3.Address, secondAnnouncement[0]));
            await replySent.Task.WaitAsync(DefaultTimeout, TestToken);

            // Failing peer2 triggers promotion of peer3 from peer1's passive view.
            var peer3Discovered = WaitForPeer(peer1, peer3.Address);
            await peer1.ReportFailedPeerAsync(peer2.Address, TestToken);
            await peer3Discovered.WaitAsync(TestToken);

            Contains(peer3.Address, peer1.Neighbors);
        }
        finally
        {
            await peer3.StopAsync(TestToken);
            await peer2.StopAsync(TestToken);
            await peer1.StopAsync(TestToken);
        }

        TestPeerController CreatePeer(int port, int? contactPort = null)
            => new(new HttpPeerConfiguration
            {
                ActiveViewCapacity = 2,
                PassiveViewCapacity = 4,
                LowerShufflePeriod = 10,
                UpperShufflePeriod = 5,
                LocalNode = new($"http://localhost:{port}"),
                ContactNode = contactPort is { } value ? new($"http://localhost:{value}") : null,
            }, transport);
    }

    [Fact]
    public static async Task WaitForPendingCommandsCompletesAfterViewRepair()
    {
        var transport = new TransportLayer();
        using var peer1 = CreatePeer(3332);
        using var peer2 = CreatePeer(3333, 3332);
        using var peer3 = CreatePeer(3334);

        try
        {
            await peer1.StartAsync(TestToken);
            await peer2.StartAsync(TestToken);
            await WaitForPeer(peer1, peer2.Address);
            await peer3.StartAsync(TestToken);

            // Enqueue passive peer addition and neighbor failure without waiting on discovery events.
            await peer1.EnqueueShuffleReplyAsync([peer3.Address], TestToken);
            await peer1.ReportFailedPeerAsync(peer2.Address, TestToken);

            // Once the barrier completes, peer2 must be evicted and peer3 promoted into active view.
            await peer1.WaitForPendingCommandsAsync(TestToken);

            DoesNotContain(peer2.Address, peer1.Neighbors);
            Contains(peer3.Address, peer1.Neighbors);
        }
        finally
        {
            await peer3.StopAsync(TestToken);
            await peer2.StopAsync(TestToken);
            await peer1.StopAsync(TestToken);
        }

        await peer1.DisposeAsync();
        await ThrowsAsync<ObjectDisposedException>(() => peer1.WaitForPendingCommandsAsync(TestToken).AsTask());

        TestPeerController CreatePeer(int port, int? contactPort = null)
            => new(new HttpPeerConfiguration
            {
                ActiveViewCapacity = 2,
                PassiveViewCapacity = 4,
                LowerShufflePeriod = 10,
                UpperShufflePeriod = 5,
                LocalNode = new($"http://localhost:{port}"),
                ContactNode = contactPort is { } value ? new($"http://localhost:{value}") : null,
            }, transport);
    }
}