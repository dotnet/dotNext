using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DotNext.Net.Cluster.Discovery.HyParView.Http;

using Messaging.Gossip;
using HttpPeerClient = Net.Http.HttpPeerClient;

public sealed class HttpPeerControllerTests : Test
{
    private static IHost CreateHost<TStartup>(int port, IDictionary<string, string> configuration, IPeerLifetime lifetime = null)
        where TStartup : class
    {
        return new HostBuilder()
            .ConfigureWebHost(webHost => webHost.UseKestrel(options => options.ListenLocalhost(port))
                .ConfigureServices(services =>
                {
                    if (lifetime is not null)
                        services.AddSingleton(lifetime);
                })
                .UseStartup<TStartup>()
            )
            .ConfigureHostOptions(static options => options.ShutdownTimeout = DefaultTimeout)
            .ConfigureAppConfiguration(builder => builder.AddInMemoryCollection(configuration))
            .ConfigureLogging(static builder => builder.AddDebug().SetMinimumLevel(LogLevel.Debug))
            .JoinMesh()
            .Build();
    }

    [Fact]
    public static async Task ConnectDisconnect()
    {
        var config1 = new Dictionary<string, string>
            {
                {"lowerShufflePeriod", "10"},
                {"upperShufflePeriod", "5"},
                {"requestTimeout", "00:01:00"},
                {"localNode", "http://localhost:3362/"}
            };

        var config2 = new Dictionary<string, string>
            {
                {"lowerShufflePeriod", "10"},
                {"upperShufflePeriod", "5"},
                {"requestTimeout", "00:01:00"},
                {"localNode", "http://localhost:3363/"},
                {"contactNode", "http://localhost:3362/"},
            };

        var listener1 = new MembershipChangeEventListener();
        using var peer1 = CreateHost<Startup>(3362, config1, listener1);
        await peer1.StartAsync(TestToken);

        var listener2 = new MembershipChangeEventListener();
        using var peer2 = CreateHost<Startup>(3363, config2, listener2);
        await peer2.StartAsync(TestToken);

        await Task.WhenAll(listener1.DiscoveryTask, listener2.DiscoveryTask).WaitAsync(TestToken);

        Equal(new UriEndPoint(new("http://localhost:3362/", UriKind.Absolute)), await listener2.DiscoveryTask, UriEndPoint.Comparer);
        Equal(new UriEndPoint(new("http://localhost:3363/", UriKind.Absolute)), await listener1.DiscoveryTask, UriEndPoint.Comparer);

        // shutdown peer gracefully
        await peer2.StopAsync(TestToken);

        Equal(new UriEndPoint(new("http://localhost:3363/", UriKind.Absolute)), await listener1.DisconnectionTask.WaitAsync(TestToken), UriEndPoint.Comparer);

        await peer1.StopAsync(TestToken);
    }

    [Fact]
    public static async Task DependencyInjection()
    {
        var config1 = new Dictionary<string, string>
            {
                {"lowerShufflePeriod", "10"},
                {"upperShufflePeriod", "5"},
                {"requestTimeout", "00:01:00"},
                {"localNode", "http://localhost:3362/"}
            };

        using var peer1 = CreateHost<Startup>(3362, config1);
        await peer1.StartAsync(TestToken);

        NotNull(peer1.Services.GetService<PeerController>());
        NotNull(peer1.Services.GetService<IPeerMesh<HttpPeerClient>>());

        await peer1.StopAsync(TestToken);
    }

    [Fact]
    public static async Task CustomResourcePath()
    {
        var config1 = new Dictionary<string, string>
        {
            {"lowerShufflePeriod", "10"},
            {"upperShufflePeriod", "5"},
            {"requestTimeout", "00:01:00"},
            {"localNode", "http://localhost:3364/custom/path/"}
        };

        var config2 = new Dictionary<string, string>
        {
            {"lowerShufflePeriod", "10"},
            {"upperShufflePeriod", "5"},
            {"requestTimeout", "00:01:00"},
            {"localNode", "http://localhost:3365/custom/path/"},
            {"contactNode", "http://localhost:3364/custom/path/"},
        };

        var listener1 = new MembershipChangeEventListener();
        using var peer1 = CreateHost<Startup>(3364, config1, listener1);
        await peer1.StartAsync(TestToken);

        var listener2 = new MembershipChangeEventListener();
        using var peer2 = CreateHost<Startup>(3365, config2, listener2);
        await peer2.StartAsync(TestToken);

        await Task.WhenAll(listener1.DiscoveryTask, listener2.DiscoveryTask).WaitAsync(TestToken);

        Equal(new UriEndPoint(new("http://localhost:3364/custom/path/", UriKind.Absolute)), await listener2.DiscoveryTask, UriEndPoint.Comparer);
        Equal(new UriEndPoint(new("http://localhost:3365/custom/path/", UriKind.Absolute)), await listener1.DiscoveryTask, UriEndPoint.Comparer);

        await peer2.StopAsync(TestToken);
        Equal(new UriEndPoint(new("http://localhost:3365/custom/path/", UriKind.Absolute)), await listener1.DisconnectionTask.WaitAsync(TestToken), UriEndPoint.Comparer);

        await peer1.StopAsync(TestToken);
    }

    [Fact]
    public static async Task TransportFailureReportsFailedPeer()
    {
        var config1 = new Dictionary<string, string>
        {
            {"lowerShufflePeriod", "10"},
            {"upperShufflePeriod", "5"},
            {"requestTimeout", "00:01:00"},
            {"localNode", "http://localhost:3366/custom/path/"}
        };

        var config2 = new Dictionary<string, string>
        {
            {"lowerShufflePeriod", "10"},
            {"upperShufflePeriod", "5"},
            {"requestTimeout", "00:01:00"},
            {"localNode", "http://localhost:3367/custom/path/"},
            {"contactNode", "http://localhost:3366/custom/path/"},
        };

        var listener1 = new MembershipChangeEventListener();
        using var peer1 = CreateHost<Startup>(3366, config1, listener1);
        await peer1.StartAsync(TestToken);

        var listener2 = new MembershipChangeEventListener();
        using var peer2 = CreateHost<Startup>(3367, config2, listener2);
        await peer2.StartAsync(TestToken);

        await Task.WhenAll(listener1.DiscoveryTask, listener2.DiscoveryTask).WaitAsync(TestToken);

        var peer2Address = new UriEndPoint(new("http://localhost:3367/custom/path/", UriKind.Absolute));
        var mesh = peer1.Services.GetRequiredService<IPeerMesh<HttpPeerClient>>();
        var client = mesh.TryGetPeer(peer2Address);
        NotNull(client);

        // Simulate ungraceful crash of peer2 (no StopAsync)
        peer2.Dispose();

        True(await ThrowsAnyAsync<Exception>(() => client.PostAsync("/broadcast", content: null, TestToken))
            is HttpRequestException or TaskCanceledException);

        await peer1.Services.GetRequiredService<PeerController>().WaitForPendingCommandsAsync(TestToken);
        Equal(peer2Address, await listener1.DisconnectionTask.WaitAsync(TestToken), UriEndPoint.Comparer);
        Null(mesh.TryGetPeer(peer2Address));
        DoesNotContain(peer2Address, mesh.Peers);

        await peer1.StopAsync(TestToken);
    }

    [Fact]
    public static async Task CallerCancellationDoesNotReportFailedPeer()
    {
        var config1 = new Dictionary<string, string>
        {
            {"lowerShufflePeriod", "10"},
            {"upperShufflePeriod", "5"},
            {"requestTimeout", "00:01:00"},
            {"localNode", "http://localhost:3368/"}
        };

        var config2 = new Dictionary<string, string>
        {
            {"lowerShufflePeriod", "10"},
            {"upperShufflePeriod", "5"},
            {"requestTimeout", "00:01:00"},
            {"localNode", "http://localhost:3369/"},
            {"contactNode", "http://localhost:3368/"},
        };

        var listener1 = new MembershipChangeEventListener();
        using var peer1 = CreateHost<Startup>(3368, config1, listener1);
        await peer1.StartAsync(TestToken);

        var listener2 = new MembershipChangeEventListener();
        using var peer2 = CreateHost<Startup>(3369, config2, listener2);
        await peer2.StartAsync(TestToken);

        await Task.WhenAll(listener1.DiscoveryTask, listener2.DiscoveryTask).WaitAsync(TestToken);

        var peer2Address = new UriEndPoint(new("http://localhost:3369/", UriKind.Absolute));
        var mesh = peer1.Services.GetRequiredService<IPeerMesh<HttpPeerClient>>();
        var client = mesh.TryGetPeer(peer2Address);
        NotNull(client);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync("/broadcast", cts.Token));

        // Verify returning false from sender excludes the peer from the returned count.
        var skippedCount = await mesh.BroadcastAsync(
            peer2Address,
            static (peer, excluded, _) => Task.FromResult(peer.BaseAddress != excluded.Uri),
            TestToken);
        Equal(0, skippedCount);

        // Verify peer2 was not evicted and still accepts requests via BroadcastAsync.
        var sentCount = await mesh.BroadcastAsync(
            "/broadcast",
            static async (peer, path, token) =>
            {
                using var response = await peer.GetAsync(path, token).ConfigureAwait(false);
                return true;
            },
            TestToken);
        Equal(1, sentCount);
        False(listener1.DisconnectionTask.IsCompleted);
        NotNull(mesh.TryGetPeer(peer2Address));
        Contains(peer2Address, mesh.Peers);

        await peer2.StopAsync(TestToken);
        await peer1.StopAsync(TestToken);
    }
}