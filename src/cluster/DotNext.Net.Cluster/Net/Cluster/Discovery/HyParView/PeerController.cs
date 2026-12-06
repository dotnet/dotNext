using System.Collections.Immutable;
using System.Net;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNext.Net.Cluster.Discovery.HyParView;

using Buffers;
using Collections.Specialized;
using Runtime.CompilerServices;
using Threading;

/// <summary>
/// Represents local peer supporting HyParView membership
/// protocol for Gossip-based broadcast.
/// </summary>
/// <remarks>
/// This controller implements core logic of HyParView algorithm without transport-specific details.
/// </remarks>
/// <seealso href="https://asc.di.fct.unl.pt/~jleitao/pdf/dsn07-leitao.pdf">HyParView: a membership protocol for reliable gossip-based broadcast</seealso>
public abstract partial class PeerController : Disposable, IPeerMesh, IAsyncDisposable
{
    private readonly int activeViewCapacity, passiveViewCapacity;
    private readonly int activeRandomWalkLength, passiveRandomWalkLength, shuffleRandomWalkLength;
    private readonly int shuffleActiveViewCount, shufflePassiveViewCount;
    private readonly TimeSpan? shufflePeriod;
    private readonly Random random;
    private readonly CancellationTokenSource lifecycleTokenSource;
    private readonly Channel<Command> queue;
    private readonly CancellationTokenMultiplexer cancellationTokens;
    private readonly PoolingArrayBufferWriter<EndPoint> endPointBuffer;
    private readonly PoolingArrayBufferWriter<Task> taskBuffer;
    private ImmutableHashSet<EndPoint> activeView, passiveView;
    private InvocationList<Action<PeerController, PeerEventArgs>> peerDiscoveredHandlers, peerGoneHandlers;
    private Task queueLoopTask;

    /// <summary>
    /// Initializes a new HyParView protocol controller.
    /// </summary>
    /// <param name="configuration">The configuration of the algorithm.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see name="IPeerConfiguration.ActiveViewCapacity"/> is less than or equal to 1;
    /// or <see name="IPeerConfiguration.PassiveViewCapacity"/> is less than <see name="IPeerConfiguration.ActiveViewCapacity"/>;
    /// or <see name="IPeerConfiguration.ActiveRandomWalkLength"/> is less than or equal to zero;
    /// or <see name="IPeerConfiguration.PassiveRandomWalkLength"/> is greater than <see name="IPeerConfiguration.ActiveRandomWalkLength"/>;
    /// or <see name="IPeerConfiguration.PassiveRandomWalkLength"/> is negative;
    /// or <see name="IPeerConfiguration.ShuffleActiveViewCount"/> is less than or equal to zero;
    /// or <see name="IPeerConfiguration.ShufflePassiveViewCount"/> is less than or equal to zero;
    /// or <see name="IPeerConfiguration.ShuffleRandomWalkLength"/> is negative;
    /// or <see name="IPeerConfiguration.QueueCapacity"/> is less than or equal to zero.
    /// </exception>
    protected PeerController(IPeerConfiguration configuration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(configuration.ActiveViewCapacity, 1, nameof(configuration));
        ArgumentOutOfRangeException.ThrowIfLessThan(configuration.PassiveViewCapacity, configuration.ActiveViewCapacity, nameof(configuration));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(configuration.ActiveRandomWalkLength, nameof(configuration));
        ArgumentOutOfRangeException.ThrowIfNegative(configuration.PassiveRandomWalkLength, nameof(configuration));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(configuration.PassiveRandomWalkLength, configuration.ActiveRandomWalkLength, nameof(configuration));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(configuration.ShuffleActiveViewCount, nameof(configuration));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(configuration.ShufflePassiveViewCount, nameof(configuration));
        ArgumentOutOfRangeException.ThrowIfNegative(configuration.ShuffleRandomWalkLength, nameof(configuration));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(configuration.QueueCapacity, nameof(configuration));

        activeViewCapacity = configuration.ActiveViewCapacity;
        passiveViewCapacity = configuration.PassiveViewCapacity;
        activeRandomWalkLength = configuration.ActiveRandomWalkLength;
        passiveRandomWalkLength = configuration.PassiveRandomWalkLength;
        shuffleActiveViewCount = configuration.ShuffleActiveViewCount;
        shufflePassiveViewCount = configuration.ShufflePassiveViewCount;
        shuffleRandomWalkLength = configuration.ShuffleRandomWalkLength;
        shufflePeriod = configuration.ShufflePeriod;
        random = new();
        cancellationTokens = new() { MaximumRetained = 100 };
        queue = Channel.CreateBounded<Command>(new BoundedChannelOptions(configuration.QueueCapacity) { FullMode = BoundedChannelFullMode.Wait });
        endPointBuffer = new();
        taskBuffer = new();
        PeerComparer = configuration.EndPointComparer;
        activeView = ImmutableHashSet.Create(PeerComparer);
        passiveView = ImmutableHashSet.Create(PeerComparer);
        lifecycleTokenSource = new();
        LifecycleToken = lifecycleTokenSource.Token;
        shuffleTask = Task.CompletedTask;
        queueLoopTask = Task.CompletedTask;
    }

    /// <summary>
    /// Gets peer address comparer.
    /// </summary>
    protected IEqualityComparer<EndPoint> PeerComparer { get; }

    /// <summary>
    /// Gets the logger associated with this controller.
    /// </summary>
    [CLSCompliant(false)]
    protected virtual ILogger Logger => NullLogger.Instance;

    /// <summary>
    /// Gets the token associated with the lifecycle of this object.
    /// </summary>
    protected CancellationToken LifecycleToken { get; }

    /// <summary>
    /// Gets a collection of discovered peers.
    /// </summary>
    public IReadOnlySet<EndPoint> Neighbors => activeView;

    /// <inheritdoc />
    IReadOnlySet<EndPoint> IPeerMesh.Peers => Neighbors;

    /// <summary>
    /// Starts serving HyParView messages and join to the cluster.
    /// </summary>
    /// <param name="contactNode">The contact node used to announce the current peer.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous result of the operation.</returns>
    public async Task StartAsync(EndPoint? contactNode, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        if (contactNode is not null && !IsLocalNode(contactNode))
            await JoinAsync(contactNode, token).ConfigureAwait(false);

        queueLoopTask = CommandLoop();

        if (shufflePeriod is { } period)
            shuffleTask = ShuffleLoopAsync(period);
    }

    /// <summary>
    /// Combines multiple cancellation tokens into a single multiplexed token scope.
    /// </summary>
    /// <param name="tokens">The tokens to combine.</param>
    /// <returns>The scope that controls the lifetime of the multiplexed token.</returns>
    protected CancellationTokenMultiplexer.Scope CombineTokens(params ReadOnlySpan<CancellationToken> tokens)
        => cancellationTokens.Combine(tokens);

    private async ValueTask EnqueueAsync(Command command, CancellationToken token)
    {
        var tokenSource = CombineTokens(token, LifecycleToken);
        try
        {
            await queue.Writer.WriteAsync(command, tokenSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (e.CausedBy(tokenSource, LifecycleToken))
        {
            throw CreateException();
        }
        catch (OperationCanceledException e) when (tokenSource.Token == e.CancellationToken)
        {
            throw new OperationCanceledException(e.Message, e, tokenSource.CancellationOrigin);
        }
        finally
        {
            await tokenSource.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Waits until all pending membership commands queued before this call have been processed.
    /// </summary>
    /// <remarks>
    /// Invoke this method when a broadcast reaches no peers to ensure that reported peer failures
    /// and passive-view promotions have been applied to <see cref="Neighbors"/>.
    /// </remarks>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous result of the operation.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ObjectDisposedException">The controller has been disposed.</exception>
    public ValueTask WaitForPendingCommandsAsync(CancellationToken token = default)
        => IsDisposed ? new(DisposedTask) : WaitForPendingCommandsCoreAsync(token);

    private async ValueTask WaitForPendingCommandsCoreAsync(CancellationToken token)
    {
        await YieldAsync(out var task, token).ConfigureAwait(false);
        await task.WaitAsync(token).ConfigureAwait(false);
    }

    private ValueTask YieldAsync(out Task task, CancellationToken token)
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        task = source.Task;
        return EnqueueAsync(Command.Sync(source), token);
    }

    private async Task CommandLoop()
    {
        var reader = queue.Reader;

        try
        {
            while (await reader.WaitToReadAsync(LifecycleToken).ConfigureAwait(false))
            {
                while (reader.TryRead(out var command))
                {
                    try
                    {
                        await ExecuteCommandAsync(in command).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException e) when (e.CancellationToken == LifecycleToken)
                    {
                        return;
                    }
                    catch (Exception e)
                    {
                        Logger.FailedToProcessCommand((int)command.Type, e);
                    }
                }
            }
        }
        catch (OperationCanceledException e) when (e.CancellationToken == LifecycleToken)
        {
            // expected on cancellation
        }
        catch (ObjectDisposedException) when (IsDisposingOrDisposed)
        {
            // expected on disposal
        }
        finally
        {
            DrainPendingBarriers(reader, IsDisposingOrDisposed);
        }
    }

    private void DrainPendingBarriers(ChannelReader<Command> reader, bool disposed)
    {
        while (reader.TryRead(out var command))
        {
            if (command.Type is CommandType.Sync)
            {
                var source = command.Sync();
                if (disposed)
                    TrySetDisposedException(source);
                else
                    source.TrySetCanceled(LifecycleToken);
            }
        }
    }

    private Task ExecuteCommandAsync(in Command command)
    {
        Task result;

        switch (command.Type)
        {
            default:
                result = Task.CompletedTask;
                break;
            case CommandType.Join:
                var sender = command.Join();
                result = ProcessJoinAsync(sender);
                break;
            case CommandType.ForwardJoin:
                command.ForwardJoin(out sender, out var origin, out var ttl);
                result = ProcessForwardJoinAsync(sender, origin, ttl);
                break;
            case CommandType.Neighbor:
                command.Neighbor(out sender, out var highPriority);
                result = ProcessNeighborAsync(sender, highPriority);
                break;
            case CommandType.Disconnect:
                command.Disconnect(out sender, out var isAlive);
                result = ProcessDisconnectAsync(sender, isAlive);
                break;
            case CommandType.ShuffleReply:
                var peers = command.ShuffleReply();
                result = ProcessShuffleReply(peers);
                break;
            case CommandType.Shuffle:
                command.Shuffle(out sender, out origin, out peers, out ttl);
                result = ProcessShuffleAsync(sender, origin, peers, ttl);
                break;
            case CommandType.ForceShuffle:
                result = ProcessShuffleAsync();
                break;
            case CommandType.Sync:
                command.Sync().TrySetResult();
                result = Task.CompletedTask;
                break;
        }

        return result;
    }

    /// <summary>
    /// An event raised when the visible neighbor becomes unavailable.
    /// </summary>
    public event Action<PeerController, PeerEventArgs> PeerGone
    {
        add => peerGoneHandlers += value;
        remove => peerGoneHandlers -= value;
    }

    /// <inheritdoc />
    event Action<IPeerMesh, PeerEventArgs> IPeerMesh.PeerGone
    {
        add => peerGoneHandlers += value;
        remove => peerGoneHandlers -= value;
    }

    private void OnPeerGone(EndPoint peer)
    {
        var handlers = peerGoneHandlers;
        if (!handlers.IsEmpty)
            handlers.Invoke(this, PeerEventArgs.Create(peer));
    }

    /// <summary>
    /// Releases all local resources associated with the remote peer.
    /// </summary>
    /// <remarks>
    /// By default, this method does nothing.
    /// </remarks>
    /// <param name="peer">The peer to dispose.</param>
    /// <returns>The task representing asynchronous result of the operation.</returns>
    protected virtual ValueTask DestroyAsync(EndPoint peer) => new();

    /// <summary>
    /// Releases all local resources associated with the remote peer.
    /// </summary>
    /// <remarks>
    /// By default, this method does nothing.
    /// </remarks>
    /// <param name="peer">The peer to destroy.</param>
    protected virtual void Destroy(EndPoint peer)
    {
    }

    private ValueTask AddPeerToPassiveViewAsync(EndPoint peer)
    {
        var result = Optional.None<EndPoint>();
        if (activeView.Contains(peer) || passiveView.Contains(peer) || IsLocalNode(peer))
            goto exit;

        if (passiveView.Count >= passiveViewCapacity && random.Peek(passiveView) is { } removedPeer)
        {
            passiveView = passiveView.Remove(removedPeer);
            result = removedPeer;
        }

        passiveView = passiveView.Add(peer);
    exit:
        return result.TryGet(out var peerToDestroy) ? DestroyAsync(peerToDestroy) : new();
    }

    private async ValueTask AddPeersToPassiveViewAsync(IEnumerable<EndPoint> peers)
    {
        var passiveViewCopy = passiveView.ToBuilder();

        try
        {
            foreach (var peer in peers)
            {
                if (activeView.Contains(peer) || passiveViewCopy.Contains(peer) || IsLocalNode(peer))
                    continue;

                if (passiveViewCopy.Count >= passiveViewCapacity && random.Peek(passiveViewCopy) is { } removedPeer)
                {
                    passiveViewCopy.Remove(removedPeer);
                    await DestroyAsync(removedPeer).ConfigureAwait(false);
                }

                passiveViewCopy.Add(peer);
            }
        }
        finally
        {
            passiveView = passiveViewCopy.ToImmutable();
        }
    }

    /// <summary>
    /// An event raised when a new remote peer has been discovered.
    /// </summary>
    public event Action<PeerController, PeerEventArgs> PeerDiscovered
    {
        add => peerDiscoveredHandlers += value;
        remove => peerDiscoveredHandlers -= value;
    }

    /// <inheritdoc />
    event Action<IPeerMesh, PeerEventArgs> IPeerMesh.PeerDiscovered
    {
        add => peerDiscoveredHandlers += value;
        remove => peerDiscoveredHandlers -= value;
    }

    private void OnPeerDiscovered(EndPoint discoveredPeer)
    {
        var handlers = peerDiscoveredHandlers;
        if (!handlers.IsEmpty)
            handlers.Invoke(this, PeerEventArgs.Create(discoveredPeer));
    }

    /// <summary>
    /// Determines whether the address of the local node is equal to the specified address.
    /// </summary>
    /// <param name="peer">The peer address to compare.</param>
    /// <returns><see langword="true"/> if <paramref name="peer"/> is a local node; otherwise, <see langword="false"/>.</returns>
    protected abstract bool IsLocalNode(EndPoint peer);

    private Task AddPeerToActiveViewAsync(EndPoint peer, bool highPriority)
        => AddPeerToActiveViewAsync(peer, highPriority, sendNeighbor: true);

    private async Task AddPeerToActiveViewAsync(EndPoint peer, bool highPriority, bool sendNeighbor)
    {
        if (activeView.Contains(peer) || IsLocalNode(peer))
            return;

        passiveView = passiveView.Remove(peer);

        if (sendNeighbor)
        {
            try
            {
                await NeighborAsync(peer, highPriority, LifecycleToken).ConfigureAwait(false);
            }
            catch
            {
                await DestroyAsync(peer).ConfigureAwait(false);
                throw;
            }
        }

        // allocate space in active view if it is full
        if (activeView.Count >= activeViewCapacity && random.Peek(activeView) is { } removedPeer)
        {
            activeView = activeView.Remove(removedPeer);
            var removedPeerAlive = true;
            try
            {
                await DisconnectAsync(removedPeer, true, LifecycleToken).ConfigureAwait(false);
                await DisconnectAsync(removedPeer).ConfigureAwait(false);
            }
            catch (OperationCanceledException e) when (e.CancellationToken == LifecycleToken)
            {
                removedPeerAlive = false;
                await DestroyAsync(peer).ConfigureAwait(false);
                throw;
            }
            catch (Exception e)
            {
                removedPeerAlive = false;
                OnError(removedPeer, e);
            }
            finally
            {
                OnPeerGone(removedPeer);

                if (removedPeerAlive)
                    await AddPeerToPassiveViewAsync(removedPeer).ConfigureAwait(false);
                else
                    await DestroyAsync(removedPeer).ConfigureAwait(false);
            }
        }

        activeView = activeView.Add(peer);
        OnPeerDiscovered(peer);
    }

    /// <summary>
    /// Gracefully shutdowns this peer.
    /// </summary>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous result of the operation.</returns>
    public virtual async Task StopAsync(CancellationToken token)
    {
        if (IsDisposed)
            return;

        // terminate loops
        queue.Writer.TryComplete();

        var registration = token.Register(static s => ((CancellationTokenSource)s!).Cancel(), lifecycleTokenSource);
        try
        {
            // wait for command loop completion
            await queueLoopTask.ConfigureAwait(false);
        }
        finally
        {
            await registration.DisposeAsync().ConfigureAwait(false);
        }

        await lifecycleTokenSource.CancelAsync().ConfigureAwait(false);
        await shuffleTask.ConfigureAwait(false);

        try
        {
            // notify all neighbors from active view
            foreach (var peer in Interlocked.Exchange(ref activeView, ImmutableHashSet<EndPoint>.Empty))
            {
                taskBuffer.Add(DisconnectOnStopAsync(peer, token));
            }

            // destroy all peers from passive view
            taskBuffer.Add(DisconnectPassiveView());

            await Task.WhenAll(taskBuffer.WrittenMemory.Span).ConfigureAwait(false);
        }
        finally
        {
            taskBuffer.Clear(reuseBuffer: false);
            endPointBuffer.Clear(reuseBuffer: false);
        }
    }

    [AsyncMethodBuilder(typeof(SpawningAsyncTaskMethodBuilder))]
    private async Task DisconnectOnStopAsync(EndPoint peer, CancellationToken token)
    {
        try
        {
            await DisconnectAsync(peer, isAlive: false, token).ConfigureAwait(false);
            await DisconnectAsync(peer).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException canceledEx || canceledEx.CancellationToken != token)
        {
            OnError(peer, e);
        }
        finally
        {
            await DestroyAsync(peer).ConfigureAwait(false);
        }
    }

    [AsyncMethodBuilder(typeof(SpawningAsyncTaskMethodBuilder))]
    private async Task DisconnectPassiveView()
    {
        foreach (var peer in Interlocked.Exchange(ref passiveView, ImmutableHashSet<EndPoint>.Empty))
            await DestroyAsync(peer).ConfigureAwait(false);
    }

    /// <summary>
    /// Reports communication error associated with the peer.
    /// </summary>
    /// <param name="peer">The unavailable peer.</param>
    /// <param name="e">The exception describing communication issue.</param>
    protected virtual void OnError(EndPoint peer, Exception e) => Logger.PeerCommunicationFailed(peer, e);

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            queue.Writer.TryComplete(CreateException());
            lifecycleTokenSource.Cancel();
            DrainPendingBarriers(queue.Reader, disposed: true);

            // releases all local resources associated with the peer
            foreach (var peer in Interlocked.Exchange(ref activeView, ImmutableHashSet<EndPoint>.Empty))
                Destroy(peer);

            foreach (var peer in Interlocked.Exchange(ref passiveView, ImmutableHashSet<EndPoint>.Empty))
                Destroy(peer);

            lifecycleTokenSource.Dispose();
            endPointBuffer.Dispose();
            taskBuffer.Dispose();
            peerDiscoveredHandlers = default;
            peerGoneHandlers = default;
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    protected override async ValueTask DisposeAsyncCore()
    {
        queue.Writer.TryComplete(CreateException());
        await lifecycleTokenSource.CancelAsync().ConfigureAwait(false);

        await shuffleTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await queueLoopTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        DrainPendingBarriers(queue.Reader, disposed: true);

        // releases all local resources associated with the peer
        foreach (var peer in Interlocked.Exchange(ref activeView, ImmutableHashSet<EndPoint>.Empty))
            await DestroyAsync(peer).ConfigureAwait(false);

        foreach (var peer in Interlocked.Exchange(ref passiveView, ImmutableHashSet<EndPoint>.Empty))
            await DestroyAsync(peer).ConfigureAwait(false);

        lifecycleTokenSource.Dispose();
        endPointBuffer.Dispose();
        taskBuffer.Dispose();

        peerGoneHandlers = default;
        peerDiscoveredHandlers = default;
    }

    /// <inheritdoc />
    public new ValueTask DisposeAsync() => base.DisposeAsync();
}