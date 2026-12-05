using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DotNext.Net;
using DotNext.Net.Cluster.Discovery.HyParView;
using DotNext.Net.Cluster.Discovery.HyParView.Http;
using DotNext.Net.Cluster.Messaging.Gossip;
using DotNext.Net.Http;
using HyParViewPeer;
using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.Options;

int port;
int? contactNodePort = null;

switch (args.Length)
{
    default:
        Console.WriteLine("Port number is not specified");
        return;
    case 1:
        port = int.Parse(args[0]);
        break;
    case 2:
        port = int.Parse(args[0]);
        contactNodePort = int.Parse(args[1]);
        break;
}

Console.WriteLine("Starting node...");

var configuration = new Dictionary<string, string?>
{
    {"lowerShufflePeriod", "1000"},
    {"upperShufflePeriod", "5000"},
    {"activeViewCapacity", "3"},
    {"passiveViewCapacity", "6"},
    {"requestTimeout", "00:00:30"},
    {"localNode", $"https://localhost:{port}/"}
};

if (contactNodePort.HasValue)
    configuration.Add("contactNode", $"https://localhost:{contactNodePort.GetValueOrDefault()}");

var builder = WebApplication.CreateSlimBuilder();
builder.Configuration.AddInMemoryCollection(configuration);

// web server
builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenLocalhost(port, static listener => listener.UseHttps(LoadCertificate()));
});

// services
builder.Services
    .AddSingleton<RumorSpreadingManager>(static _ => new RumorSpreadingManager(UriEndPoint.Comparer))
    .AddSingleton<IPeerLifetime, HyParViewPeerLifetime>()
    .AddSingleton<IHttpMessageHandlerFactory, HyParViewClientHandlerFactory>();

// misc
builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Debug);
builder.JoinMesh();

await using var app = builder.Build();

// endpoints
app.UseHyParViewProtocolHandler().UseRouting().UseEndpoints(static endpoints =>
{
    endpoints.MapGet(Rumor.RumorResource, SendRumourAsync);
    endpoints.MapGet(Rumor.NeighborsResource, PrintNeighborsAsync);
    endpoints.MapPost(Rumor.BroadcastResource, BroadcastAsync);
});

await app.RunAsync();

static X509Certificate2 LoadCertificate()
{
    using var rawCertificate = Assembly.GetCallingAssembly().GetManifestResourceStream(typeof(Program), "node.pfx");
    using var ms = new MemoryStream(1024);
    rawCertificate?.CopyTo(ms);
    ms.Seek(0, SeekOrigin.Begin);
    return X509CertificateLoader.LoadPkcs12(ms.ToArray(), "1234");
}

static Rumor PrepareMessageId(IServiceProvider sp)
{
    var config = sp.GetRequiredService<IOptions<HttpPeerConfiguration>>().Value;
    var manager = sp.GetRequiredService<RumorSpreadingManager>();
    return new(new(config.LocalNode!), manager.Tick());
}

static Task BroadcastAsync(HttpContext context)
{
    var rumor = Rumor.Parse(context.Request);

    var spreadingManager = context.RequestServices.GetRequiredService<RumorSpreadingManager>();
    if (!spreadingManager.CheckOrder(rumor.SenderAddress, rumor.Id))
        return Task.CompletedTask;

    Console.WriteLine($"Spreading rumor from {rumor.SenderAddress.Uri} with sequence number = {rumor.Id}");

    return context.RequestServices
        .GetRequiredService<IPeerMesh<HttpPeerClient>>()
        .BroadcastAsync(rumor, SendAsync, context.RequestAborted);
}

static Task SendRumourAsync(HttpContext context)
{
    var rumor = PrepareMessageId(context.RequestServices);

    return context.RequestServices
        .GetRequiredService<IPeerMesh<HttpPeerClient>>()
        .BroadcastAsync(rumor, SendAsync, context.RequestAborted);
}

static Task PrintNeighborsAsync(HttpContext context)
{
    var mesh = context.RequestServices.GetRequiredService<IPeerMesh<HttpPeerClient>>();
    var sb = new StringBuilder();

    foreach (var peer in mesh.Peers)
        sb.AppendLine(peer.ToString());

    return context.Response.WriteAsync(sb.ToString(), context.RequestAborted);
}

static Task<bool> SendAsync(HttpPeerClient client, Rumor rumor, CancellationToken token)
    => rumor.SendAsync(client, token);

file readonly record struct Rumor(UriEndPoint SenderAddress, RumorTimestamp Id)
{
    private const string SenderAddressHeader = "X-Sender-Address";
    private const string SenderIdHeader = "X-Rumor-ID";

    internal const string RumorResource = "/rumor";
    internal const string BroadcastResource = "/broadcast";
    internal const string NeighborsResource = "/neighbors";

    internal Task<bool> SendAsync(HttpPeerClient client, CancellationToken token)
        => Equals(client.BaseAddress, SenderAddress.Uri)
            ? Task.FromResult(false)
            : SendCoreAsync(client, token);

    private async Task<bool> SendCoreAsync(HttpPeerClient client, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, BroadcastResource);
        AddSenderAddress(request.Headers, SenderAddress.Uri);
        AddRumorId(request.Headers, Id);
        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return true;
    }

    private static void AddSenderAddress(HttpRequestHeaders headers, Uri address)
        => headers.Add(SenderAddressHeader, address.ToString());

    private static Uri ParseSenderAddress(HttpRequest request)
        => new(request.Headers[SenderAddressHeader]!, UriKind.Absolute);

    private static void AddRumorId(HttpRequestHeaders headers, in RumorTimestamp id)
        => headers.Add(SenderIdHeader, id.ToString());

    private static RumorTimestamp ParseRumorId(HttpRequest request)
        => RumorTimestamp.TryParse(request.Headers[SenderIdHeader], out var result)
            ? result
            : throw new FormatException("Invalid rumor ID");

    internal static Rumor Parse(HttpRequest request)
        => new(new(ParseSenderAddress(request)), ParseRumorId(request));
}