using System.Net;

namespace DotNext.Net.Cluster.Discovery.HyParView;

public partial class PeerController
{
    /// <summary>
    /// Sends Disconnect notification to the peer.
    /// </summary>
    /// <param name="peer">The receiver of the notification.</param>
    /// <param name="isAlive">
    /// <see langword="true"/> if sender remains alive;
    /// <see langword="false"/> if sender is shutting down gracefully.
    /// </param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous result of the operation.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    protected abstract Task DisconnectAsync(EndPoint peer, bool isAlive, CancellationToken token);

    /// <summary>
    /// Must be called by transport layer when Disconnect request is received.
    /// </summary>
    /// <param name="sender">The sender of the request which is about to disconnect.</param>
    /// <param name="isAlive">
    /// <see langword="true"/> if the sender remains alive after disconnect;
    /// <see langword="false"/> if the sender is disconnected gracefully and will no longer available in the cluster.
    /// </param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous result.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ObjectDisposedException">The controller has been disposed.</exception>
    protected ValueTask EnqueueDisconnectAsync(EndPoint sender, bool isAlive, CancellationToken token = default)
        => IsDisposed ? new(DisposedTask) : EnqueueAsync(Command.Disconnect(sender, isAlive), token);

    /// <summary>
    /// Reports failed peer.
    /// </summary>
    /// <param name="failedPeer">The address of the failed peer.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous result.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ObjectDisposedException">The controller has been disposed.</exception>
    protected ValueTask ReportFailedPeerAsync(EndPoint failedPeer, CancellationToken token)
        => EnqueueDisconnectAsync(failedPeer, false, token);

    private async Task ProcessDisconnectAsync(EndPoint sender, bool isAlive)
    {
        // remove disconnected peer from active view
        var activeViewCopy = activeView.Remove(sender);
        if (ReferenceEquals(activeViewCopy, activeView))
        {
            if (!isAlive)
            {
                var passiveViewCopy = passiveView.Remove(sender);
                if (!ReferenceEquals(passiveViewCopy, passiveView))
                    passiveView = passiveViewCopy;

                await DestroyAsync(sender).ConfigureAwait(false);
            }

            return;
        }

        activeView = activeViewCopy;
        try
        {
            await DisconnectAsync(sender).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (e.CancellationToken == LifecycleToken)
        {
            // peer controller is stopping
        }
        catch (Exception e)
        {
            OnError(sender, e);
        }
        finally
        {
            OnPeerGone(sender);
        }

        try
        {
            // move random peer from passive view to active view
            while (!passiveView.IsEmpty && random.Peek(passiveView) is { } candidate)
            {
                try
                {
                    await AddPeerToActiveViewAsync(candidate, activeView.IsEmpty).ConfigureAwait(false);
                }
                catch (OperationCanceledException e) when (e.CancellationToken == LifecycleToken)
                {
                    // peer controller has stopped, leave the loop without further actions
                }
                catch (Exception e)
                {
                    // peer has failed, destroy it and try another one
                    OnError(candidate, e);
                    await DestroyAsync(candidate).ConfigureAwait(false);
                    continue;
                }

                // the node has added successfully to the active view, abort the loop
                break;
            }
        }
        finally
        {
            await (isAlive && !LifecycleToken.IsCancellationRequested
                ? AddPeerToPassiveViewAsync(sender)
                : DestroyAsync(sender)).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Called automatically when the connection to the remote peer can be closed.
    /// </summary>
    /// <remarks>
    /// Calling of this method indicates that the peer is no longer available.
    /// </remarks>
    /// <param name="peer">The peer to disconnect.</param>
    /// <returns>The task representing asynchronous result of the operation.</returns>
    protected virtual ValueTask DisconnectAsync(EndPoint peer) => new();
}