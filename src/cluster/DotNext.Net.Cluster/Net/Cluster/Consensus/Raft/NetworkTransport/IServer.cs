namespace DotNext.Net.Cluster.Consensus.Raft.NetworkTransport;

/// <summary>
/// Represents server-side interface of the network transport.
/// </summary>
internal interface IServer : INetworkTransport, IAsyncDisposable
{
    ValueTask StartAsync(CancellationToken token);
}