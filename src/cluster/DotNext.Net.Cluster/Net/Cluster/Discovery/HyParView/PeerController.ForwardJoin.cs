using System.Net;

namespace DotNext.Net.Cluster.Discovery.HyParView;

public partial class PeerController
{
    /// <summary>
    /// Sends ForwardJoin request to the peer.
    /// </summary>
    /// <param name="receiver">The receiver of the message.</param>
    /// <param name="joinedPeer">The joined peer.</param>
    /// <param name="timeToLive">TTL value that controlls broadcast of ForwardJoin request.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous result of the operation.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    protected abstract Task ForwardJoinAsync(EndPoint receiver, EndPoint joinedPeer, int timeToLive, CancellationToken token);

    /// <summary>
    /// Must be called by transport layer when ForwardJoin request is received.
    /// </summary>
    /// <param name="sender">The sender of the request.</param>
    /// <param name="joinedPeer">The joined peer.</param>
    /// <param name="timeToLive">The number of hops the request is forwarded.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous result.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ObjectDisposedException">The controller has been disposed.</exception>
    protected ValueTask EnqueueForwardJoinAsync(EndPoint sender, EndPoint joinedPeer, int timeToLive, CancellationToken token = default)
        => IsDisposed ? new(DisposedTask) : EnqueueAsync(Command.ForwardJoin(sender, joinedPeer, timeToLive), token);

    private async Task ProcessForwardJoinAsync(EndPoint sender, EndPoint joinedPeer, int timeToLive)
    {
        if (IsLocalNode(joinedPeer))
            return;

        if (timeToLive <= 0 || activeView.IsEmpty)
        {
            await AddPeerToActiveViewAsync(joinedPeer, highPriority: true).ConfigureAwait(false);
            return;
        }

        if (timeToLive == passiveRandomWalkLength && !activeView.Remove(sender).Remove(joinedPeer).IsEmpty)
            await AddPeerToPassiveViewAsync(joinedPeer).ConfigureAwait(false);

        while (activeView.Remove(sender).Remove(joinedPeer) is { IsEmpty: false } view)
        {
            var randomActivePeer = random.Peek(view);
            try
            {
                await ForwardJoinAsync(randomActivePeer, joinedPeer, timeToLive - 1, LifecycleToken).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException e) when (e.CancellationToken == LifecycleToken)
            {
                return;
            }
            catch (Exception e)
            {
                OnError(randomActivePeer, e);
                await ProcessDisconnectAsync(randomActivePeer, isAlive: false).ConfigureAwait(false);
            }
        }

        await AddPeerToActiveViewAsync(joinedPeer, highPriority: true).ConfigureAwait(false);
    }
}