using System.Collections.Immutable;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DotNext.Net.Cluster.Consensus.Raft.Http;

using Messaging;
using Runtime.Serialization;

internal partial class RaftHttpCluster : IOutputChannel
{
    private readonly Lock syncRoot;
    private readonly DuplicateRequestDetector duplicationDetector;
    private volatile ImmutableList<IInputChannel> messageHandlers;
    private volatile MemberMetadata metadata;

    void IMessageBus.AddListener(IInputChannel handler)
    {
        lock (syncRoot)
        {
            messageHandlers = messageHandlers.Add(handler);
        }
    }

    void IMessageBus.RemoveListener(IInputChannel handler)
    {
        lock (syncRoot)
        {
            messageHandlers = messageHandlers.Remove(handler);
        }
    }

    async Task<TResponse> IOutputChannel.SendMessageAsync<TResponse>(IMessage message, MessageReader<TResponse> responseReader, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(responseReader);

        var tokenSource = CombineTokens(LifecycleToken, token);
        try
        {
            do
            {
                var leader = Leader ?? throw new QuorumUnreachableException();
                try
                {
                    return await (leader.IsRemote
                            ? leader.SendMessageAsync(message, responseReader, true, tokenSource.Token)
                            : TryReceiveMessage(leader, message, messageHandlers, responseReader, tokenSource.Token))
                        .ConfigureAwait(false);
                }
                catch (MemberUnavailableException e)
                {
                    Logger.FailedToRouteMessage(message.Name, e);
                }
                catch (UnexpectedStatusCodeException e) when (e.StatusCode is HttpStatusCode.BadRequest)
                {
                    // keep in sync with ReceiveMessage behavior
                    Logger.FailedToRouteMessage(message.Name, e);
                }
                catch (OperationCanceledException e) when (tokenSource.Token == e.CancellationToken)
                {
                    break;
                }
            } while (tokenSource is { Token.IsCancellationRequested: false });

            throw new OperationCanceledException(tokenSource.CancellationOrigin);
        }
        finally
        {
            await tokenSource.DisposeAsync().ConfigureAwait(false);
        }

        static async Task<TResponse> TryReceiveMessage(RaftClusterMember sender, IMessage message, IEnumerable<IInputChannel> handlers, MessageReader<TResponse> responseReader, CancellationToken token)
        {
            var responseMsg = await (handlers.TryReceiveMessage(sender, message, null, token) ?? throw new UnexpectedStatusCodeException(new NotImplementedException())).ConfigureAwait(false);
            return await responseReader(responseMsg, token).ConfigureAwait(false);
        }
    }

    async Task<TResponse> IOutputChannel.SendMessageAsync<TResponse>(IMessage message, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(message);

        var tokenSource = CombineTokens(token, LifecycleToken);
        try
        {
            do
            {
                var leader = Leader ?? throw new QuorumUnreachableException();
                try
                {
                    return await (leader.IsRemote
                            ? leader.SendMessageAsync<TResponse>(message, true, tokenSource.Token)
                            : TryReceiveMessage(leader, message, messageHandlers, tokenSource.Token))
                        .ConfigureAwait(false);
                }
                catch (MemberUnavailableException e)
                {
                    Logger.FailedToRouteMessage(message.Name, e);
                }
                catch (UnexpectedStatusCodeException e) when (e.StatusCode is HttpStatusCode.BadRequest)
                {
                    // keep in sync with ReceiveMessage behavior
                    Logger.FailedToRouteMessage(message.Name, e);
                }
                catch (OperationCanceledException e) when (tokenSource.Token == e.CancellationToken)
                {
                    throw new OperationCanceledException(e.Message, e, tokenSource.CancellationOrigin);
                }
            } while (tokenSource is { Token.IsCancellationRequested: false });

            throw new OperationCanceledException(tokenSource.CancellationOrigin);
        }
        finally
        {
            await tokenSource.DisposeAsync().ConfigureAwait(false);
        }

        static async Task<TResponse> TryReceiveMessage(RaftClusterMember sender, IMessage message, IEnumerable<IInputChannel> handlers, CancellationToken token)
        {
            var responseMsg = await (handlers.TryReceiveMessage(sender, message, null, token) ?? throw new UnexpectedStatusCodeException(new NotImplementedException())).ConfigureAwait(false);
            return await ISerializable<TResponse>.TransformAsync(responseMsg, token).ConfigureAwait(false);
        }
    }

    async Task IOutputChannel.SendSignalAsync(IMessage message, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(message);

        // keep the same message between retries for correct identification of duplicate messages
        var signal = new CustomMessage(LocalMemberId, message, true) { RespectLeadership = true };
        var tokenSource = CombineTokens(token, LifecycleToken);
        try
        {
            do
            {
                var leader = Leader ?? throw new QuorumUnreachableException();
                try
                {
                    var response = leader.IsRemote
                        ? leader.SendSignalAsync(signal, tokenSource.Token)
                        : (messageHandlers.TryReceiveSignal(leader, signal.Message, null, tokenSource.Token) ??
                           throw new UnexpectedStatusCodeException(new NotImplementedException()));
                    await response.ConfigureAwait(false);
                    return;
                }
                catch (MemberUnavailableException e)
                {
                    Logger.FailedToRouteMessage(message.Name, e);
                }
                catch (UnexpectedStatusCodeException e) when (e.StatusCode is HttpStatusCode.ServiceUnavailable)
                {
                    // keep in sync with ReceiveMessage behavior
                    Logger.FailedToRouteMessage(message.Name, e);
                }
                catch (OperationCanceledException e) when (tokenSource.Token == e.CancellationToken)
                {
                    throw new OperationCanceledException(e.Message, e, tokenSource.CancellationOrigin);
                }
            } while (tokenSource is { Token.IsCancellationRequested: false });

            throw new OperationCanceledException(tokenSource.CancellationOrigin);
        }
        finally
        {
            await tokenSource.DisposeAsync().ConfigureAwait(false);
        }
    }

    IOutputChannel IMessageBus.LeaderRouter => this;

    private static async Task ReceiveOneWayMessageFastAckAsync(ISubscriber sender, IMessage message, IEnumerable<IInputChannel> handlers, HttpResponse response, CancellationToken token)
    {
        if (handlers.FirstOrDefault(message.IsSignalSupported) is not { } handler)
            return;
        
        IBufferedMessage buffered = message.Length is < FileMessage.MinSize
            ? new InMemoryMessage(message.Name, message.Type)
            : new FileMessage(message.Name, message.Type);
        await buffered.LoadFromAsync(message, token).ConfigureAwait(false);
        buffered.PrepareForReuse();
        response.OnCompleted(ReceiveSignal);

        // Do not use response.RegisterForDispose() because it is calling earlier than
        // OnCompleted callback
        async Task ReceiveSignal()
        {
            try
            {
                await handler.ReceiveSignal(sender, buffered, null, token).ConfigureAwait(false);
            }
            finally
            {
                await buffered.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static Task ReceiveOneWayMessageAsync(ISubscriber sender, CustomMessage request, IEnumerable<IInputChannel> handlers, bool reliable, HttpResponse response, CancellationToken token)
    {
        response.StatusCode = StatusCodes.Status204NoContent;

        // drop duplicated request
        if (response.HttpContext.Features.Get<DuplicateRequestDetector>()?.IsDuplicated(request) ?? false)
            return Task.CompletedTask;
        
        var task = reliable ?
            handlers.TryReceiveSignal(sender, request.Message, response.HttpContext, token) :
            ReceiveOneWayMessageFastAckAsync(sender, request.Message, handlers, response, token);
        if (task is null)
        {
            response.StatusCode = StatusCodes.Status501NotImplemented;
            task = Task.CompletedTask;
        }

        return task;
    }

    private static async Task ReceiveMessageAsync(ISubscriber sender, CustomMessage request, IEnumerable<IInputChannel> handlers,
        HttpResponse response, CancellationToken token)
    {
        response.StatusCode = StatusCodes.Status200OK;
        if (handlers.TryReceiveMessage(sender, request.Message, response.HttpContext, token) is { } task)
        {
            await CustomMessage.SaveResponseAsync(response, await task.ConfigureAwait(false), token).ConfigureAwait(false);
        }
        else
        {
            response.StatusCode = StatusCodes.Status501NotImplemented;
        }
    }

    private Task ReceiveMessageAsync(CustomMessage message, HttpResponse response, CancellationToken token)
    {
        Task task;
        if (TryGetMember(message.Sender) is not { } sender)
        {
            sender = null;
            response.StatusCode = StatusCodes.Status404NotFound;
            task = Task.CompletedTask;
        }
        else if (!message.RespectLeadership)
        {
            task = ReceiveMessageAsync(sender, message, response, token);
        }
        else if (GetLeadershipTicket(out var leadershipToken) is not null)
        {
            task = ReceiveMessageAsync(sender, message, response, leadershipToken, token);
        }
        else
        {
            response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            task = Task.CompletedTask;
        }

        sender?.Touch();
        return task;
    }

    private async Task ReceiveMessageAsync(RaftClusterMember sender,
        CustomMessage message,
        HttpResponse response,
        CancellationToken leadershipToken,
        CancellationToken token)
    {
        var tokenSource = CombineTokens(token, leadershipToken);
        try
        {
            await ReceiveMessageAsync(sender, message, response, tokenSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        }
        finally
        {
            await tokenSource.DisposeAsync().ConfigureAwait(false);
        }
    }

    private Task ReceiveMessageAsync(RaftClusterMember sender, CustomMessage message, HttpResponse response, CancellationToken token)
    {
        return message.Mode switch
        {
            CustomMessage.DeliveryMode.RequestReply => ReceiveMessageAsync(sender, message, messageHandlers, response, token),
            CustomMessage.DeliveryMode.OneWay => ReceiveOneWayMessageAsync(sender, message, messageHandlers, reliable: true, response, token),
            CustomMessage.DeliveryMode.OneWayNoAck => ReceiveOneWayMessageAsync(sender, message, messageHandlers, reliable: false, response, token),
            _ => BadRequest(response),
        };

        static Task BadRequest(HttpResponse response)
        {
            response.StatusCode = StatusCodes.Status400BadRequest;
            return Task.CompletedTask;
        }
    }

    private async Task VoteAsync(RequestVoteMessage request, HttpResponse response, CancellationToken token)
    {
        Result<bool> result;
        if (TryGetMember(request.Sender) is { } sender)
        {
            sender.Touch();
            result = await VoteAsync(request.Sender, request.ConsensusTerm, request.LastLogIndex, request.LastLogTerm, request.StateVersion, token).ConfigureAwait(false);
        }
        else
        {
            result = new() { Term = AuditTrail.Term };
        }

        await RequestVoteMessage.SaveResponseAsync(response, result, token).ConfigureAwait(false);
    }

    private async Task PreVoteAsync(PreVoteMessage request, HttpResponse response, CancellationToken token)
    {
        TryGetMember(request.Sender)?.Touch();
        await PreVoteMessage.SaveResponseAsync(response,
            await PreVoteAsync(request.Sender, request.ConsensusTerm + 1L, request.LastLogIndex, request.LastLogTerm, request.StateVersion, token)
                .ConfigureAwait(false),
            token).ConfigureAwait(false);
    }

    private async Task ResignAsync(ResignMessage request, HttpResponse response, CancellationToken token)
    {
        TryGetMember(request.Sender)?.Touch();
        await ResignMessage.SaveResponseAsync(response, await ResignAsync(token).ConfigureAwait(false), token).ConfigureAwait(false);
    }

    private Task GetMetadataAsync(MetadataMessage request, HttpResponse response, CancellationToken token)
    {
        TryGetMember(request.Sender)?.Touch();
        return MetadataMessage.SaveResponseAsync(response, metadata, token);
    }

    private async Task AppendEntriesAsync(HttpRequest request, HttpResponse response, CancellationToken token)
    {
        var message = new AppendEntriesMessage(request, out var entries);
        TryGetMember(message.Sender)?.Touch();

        try
        {
            var result = await AppendEntriesAsync(message.Sender, message.ConsensusTerm, entries, message.PrevLogIndex, message.PrevLogTerm,
                message.CommitIndex, message.StateVersion, token).ConfigureAwait(false);
            await AppendEntriesMessage.SaveResponseAsync(response, result, token).ConfigureAwait(false);
        }
        finally
        {
            await entries.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task InstallSnapshotAsync(InstallSnapshotMessage message, HttpResponse response, CancellationToken token)
    {
        TryGetMember(message.Sender)?.Touch();
        
        await InstallConfigurationAsync(
            message.ConsensusTerm,
            message.Configuration,
            message.ConfigurationVersion,
            token).ConfigureAwait(false);
            
        // make sure that the configuration is consumed
        await message.EnsureConfigurationConsumedAsync(token).ConfigureAwait(false);

        // install snapshot
        var result = await InstallSnapshotAsync(
            message.Sender,
            message.ConsensusTerm,
            message.Snapshot,
            message.Index,
            message.StateVersion,
            token).ConfigureAwait(false);
        await InstallSnapshotMessage.SaveResponseAsync(response, result, token).ConfigureAwait(false);
    }

    private async Task SynchronizeAsync(SynchronizeMessage message, HttpResponse response, CancellationToken token)
    {
        TryGetMember(message.Sender)?.Touch();

        var result = await SynchronizeAsync(message.CommitIndex, token).ConfigureAwait(false);
        await SynchronizeMessage.SaveResponseAsync(response, result, token).ConfigureAwait(false);
    }

    internal async Task ProcessRequestAsync(HttpContext context)
    {
        context.Features.Set(duplicationDetector);

        var tokenSource = CombineTokens(context.RequestAborted, context.RequestServices.ApplicationStoppingToken);
        try
        {
            await ProcessRequestAsync(context.Request, context.Response, tokenSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (e.CancellationToken == tokenSource.Token)
        {
            context.Abort();
        }
        finally
        {
            await tokenSource.DisposeAsync().ConfigureAwait(false);
        }
    }

    private Task ProcessRequestAsync(HttpRequest request, HttpResponse response, CancellationToken token)
    {
        // process request
        return HttpMessage.GetMessageType(request) switch
        {
            AppendEntriesMessage.MessageType => AppendEntriesAsync(request, response, token),
            SynchronizeMessage.MessageType => SynchronizeAsync(new SynchronizeMessage(request), response, token),
            RequestVoteMessage.MessageType => VoteAsync(new RequestVoteMessage(request), response, token),
            PreVoteMessage.MessageType => PreVoteAsync(new PreVoteMessage(request), response, token),
            InstallSnapshotMessage.MessageType => InstallSnapshotAsync(new InstallSnapshotMessage(request), response, token),
            CustomMessage.MessageType => ReceiveMessageAsync(new CustomMessage(request), response, token),
            ResignMessage.MessageType => ResignAsync(new ResignMessage(request), response, token),
            MetadataMessage.MessageType => GetMetadataAsync(new MetadataMessage(request), response, token),
            _ => BadRequest(response),
        };

        static Task BadRequest(HttpResponse response)
        {
            response.StatusCode = StatusCodes.Status400BadRequest;
            return Task.CompletedTask;
        }
    }

    private bool TryGetTimeout(Type messageType, out TimeSpan timeout)
    {
        if (typeof(RaftHttpMessage).IsAssignableFrom(messageType))
        {
            timeout = raftRpcTimeout;
            return true;
        }

        timeout = default;
        return false;
    }

    bool IHostingContext.TryGetTimeout<TMessage>(out TimeSpan timeout)
        => TryGetTimeout(typeof(TMessage), out timeout);
}

file static class ServiceProviderExtensions
{
    extension(IServiceProvider provider)
    {
        public CancellationToken ApplicationStoppingToken
            => provider.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None;
    }
}