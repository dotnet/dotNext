using System.Net;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.AspNetCore.Connections;

namespace DotNext.Net.Cluster.Discovery.HyParView.Http;

using Net.Http;
using static Threading.Tasks.Synchronization;

partial class HttpPeerController
{
    private async ValueTask ReportFailedPeerSafeAsync(EndPoint peer)
    {
        try
        {
            await ReportFailedPeerAsync(peer, LifecycleToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or ChannelClosedException)
        {
            // controller is stopping or already disposed
        }
    }

    private sealed class FailureHandler(UriEndPoint peer, HttpPeerController controller, HttpMessageHandler inner) : HttpMessageHandler
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken token)
            => request is ProtocolRequestMessage
                ? Send(inner, request, token)
                : SendWithFailureReporting(request, token);

        private HttpResponseMessage SendWithFailureReporting(HttpRequestMessage request, CancellationToken token)
        {
            var tokenSource = controller.CombineTokens(token, controller.LifecycleToken);
            try
            {
                return Send(inner, request, tokenSource.Token);
            }
            catch (NotSupportedException)
            {
                throw;
            }
            catch (OperationCanceledException e) when (e.CancellationToken == tokenSource.Token)
            {
                throw new OperationCanceledException(e.Message, e, tokenSource.CancellationOrigin);
            }
            catch
            {
                controller.ReportFailedPeerSafeAsync(peer).Wait();
                throw;
            }
            finally
            {
                tokenSource.Dispose();
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => request is ProtocolRequestMessage
                ? SendAsync(inner, request, token)
                : SendWithFailureReportingAsync(request, token);

        private async Task<HttpResponseMessage> SendWithFailureReportingAsync(HttpRequestMessage request, CancellationToken token)
        {
            var tokenSource = controller.CombineTokens(token, controller.LifecycleToken);
            try
            {
                return await SendAsync(inner, request, tokenSource.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException e) when (e.CancellationToken == tokenSource.Token)
            {
                throw new OperationCanceledException(e.Message, e, tokenSource.CancellationOrigin);
            }
            catch
            {
                await controller.ReportFailedPeerSafeAsync(peer).ConfigureAwait(false);
                throw;
            }
            finally
            {
                await tokenSource.DisposeAsync().ConfigureAwait(false);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();

            base.Dispose(disposing);
        }

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = nameof(Send))]
        private static extern HttpResponseMessage Send(HttpMessageHandler handler, HttpRequestMessage request, CancellationToken cancellationToken);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = nameof(SendAsync))]
        private static extern Task<HttpResponseMessage> SendAsync(HttpMessageHandler handler, HttpRequestMessage request,
            CancellationToken cancellationToken);
    }

    private sealed class HyParViewClient(UriEndPoint endPoint, HttpPeerController controller, HttpMessageHandler handler, bool disposeHandler)
        : HttpPeerClient(
            endPoint.Uri,
            new FailureHandler(endPoint, controller, handler),
            disposeHandler);
}