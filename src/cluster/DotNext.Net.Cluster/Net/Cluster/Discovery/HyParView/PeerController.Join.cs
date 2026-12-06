using System.Net;

namespace DotNext.Net.Cluster.Discovery.HyParView;

public partial class PeerController
{
    /// <summary>
    /// Sends Join request to contact node.
    /// </summary>
    /// <param name="contactNode">The address of the contact node.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing communication operation.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    protected abstract Task JoinAsync(EndPoint contactNode, CancellationToken token);

    /// <summary>
    /// Must be called by transport layer when Join request is received.
    /// </summary>
    /// <param name="joinedPeer">The joined peer.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The task representing asynchronous result.</returns>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    /// <exception cref="ObjectDisposedException">The controller has been disposed.</exception>
    protected ValueTask EnqueueJoinAsync(EndPoint joinedPeer, CancellationToken token = default)
        => IsDisposed ? new(DisposedTask) : EnqueueAsync(Command.Join(joinedPeer), token);

    private async Task ProcessJoinAsync(EndPoint joinedPeer)
    {
        try
        {
            await AddPeerToActiveViewAsync(joinedPeer, highPriority: true).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (e.CancellationToken == LifecycleToken)
        {
            return;
        }
        catch (Exception e)
        {
            OnError(joinedPeer, e);
            return;
        }

        try
        {
            // forwards JOIN request to all neighbors excluding joined peer
            foreach (var neighbor in activeView.Remove(joinedPeer))
            {
                endPointBuffer.Add(neighbor);
                taskBuffer.Add(ForwardJoinSafeAsync(neighbor, joinedPeer));
            }

            for (var i = 0; i < taskBuffer.WrittenCount; i++)
            {
                try
                {
                    await taskBuffer[i].ConfigureAwait(false);
                }
                catch (OperationCanceledException e) when (e.CancellationToken == LifecycleToken)
                {
                    // controller is stopping; continue awaiting remaining tasks to avoid unobserved exceptions
                }
                catch (Exception e)
                {
                    var failedNeighbor = endPointBuffer[i];
                    OnError(failedNeighbor, e);

                    if (!LifecycleToken.IsCancellationRequested)
                        await ProcessDisconnectAsync(failedNeighbor, isAlive: false).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            taskBuffer.Clear(reuseBuffer: true);
            endPointBuffer.Clear(reuseBuffer: true);
        }
    }

    private async Task ForwardJoinSafeAsync(EndPoint neighbor, EndPoint joinedPeer)
        => await ForwardJoinAsync(neighbor, joinedPeer, activeRandomWalkLength, LifecycleToken).ConfigureAwait(false);
}