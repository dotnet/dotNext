using System.Runtime.CompilerServices;

namespace DotNext.Net.Cluster.Messaging.Gossip;

/// <summary>
/// Provides extension methods for broadcasting rumors over <see cref="IPeerMesh{TPeer}"/>.
/// </summary>
public static class RumorSender
{
    /// <summary>
    /// Extends <see cref="IPeerMesh{TPeer}"/> interface.
    /// </summary>
    /// <param name="mesh">The peer mesh.</param>
    /// <typeparam name="TPeer">The type of the peer client.</typeparam>
    extension<TPeer>(IPeerMesh<TPeer> mesh)
        where TPeer : class, IPeer
    {
        /// <summary>
        /// Broadcasts a rumor across all visible peers in the mesh.
        /// </summary>
        /// <typeparam name="TRumor">The type of the rumor payload.</typeparam>
        /// <param name="rumor">The rumor to broadcast.</param>
        /// <param name="sender">
        /// The delegate used to send the rumor to an individual peer.
        /// It returns <see langword="true"/> if the rumor was sent;
        /// <see langword="false"/> if the peer was skipped and should not be counted.
        /// </param>
        /// <param name="token">The token that can be used to cancel the operation.</param>
        /// <returns>The number of peers to which the rumor was sent successfully.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="mesh"/> or <paramref name="sender"/> is <see langword="null"/>.</exception>
        public async Task<int> BroadcastAsync<TRumor>(
            TRumor rumor,
            Func<TPeer, TRumor, CancellationToken, Task<bool>> sender,
            CancellationToken token = default)
            where TRumor : notnull
        {
            ArgumentNullException.ThrowIfNull(mesh);
            ArgumentNullException.ThrowIfNull(sender);

            var count = 0;
            await foreach (var response in mesh.BroadcastCoreAsync(rumor, sender, token).ConfigureAwait(false))
            {
                count += Unsafe.BitCast<bool, byte>(response is { IsCompletedSuccessfully: true, Result: true });
                _ = response.Exception; // prevent the task to raise TaskScheduler.UnobservedTaskException
            }

            return count;
        }

        private IAsyncEnumerable<Task<bool>> BroadcastCoreAsync<TRumor>(
            TRumor rumor,
            Func<TPeer, TRumor, CancellationToken, Task<bool>> sender,
            CancellationToken token)
            where TRumor : notnull
            => Task.WhenEach(
                from peer in mesh.Peers
                let client = mesh.TryGetPeer(peer)
                where client is not null
                select sender(client, rumor, token));
    }
}