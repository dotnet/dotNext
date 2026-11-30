using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Connections;

namespace DotNext.Net.Multiplexing;

using Buffers;
using Threading;

partial class MultiplexedClient
{
    [SuppressMessage("Usage", "CA2213", Justification = "False positive")]
    private readonly AsyncAutoResetEvent writeSignal;

    [SuppressMessage("Usage", "CA2213", Justification = "False positive")]
    private readonly BufferWriter<byte> framingBuffer;
    private readonly PipeOptions options;
    
    [SuppressMessage("Usage", "CA2213", Justification = "False positive")]
    private readonly InputMultiplexer<MultiplexedClient> input;
    
    [SuppressMessage("Usage", "CA2213", Justification = "False positive")]
    private readonly OutputMultiplexer<MultiplexedClient> output;

    private readonly ReconnectManager reconnectManager;
    private uint streamId;

    private void ReportConnected()
        => Interlocked.Exchange(ref readiness, null)?.TrySetResult();

    private void ReportDisconnected()
    {
        if (readiness is null)
        {
            var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.CompareExchange(ref readiness, source, null);
        }
    }

    private void ReportDisposed()
    {
        var e = new ObjectDisposedException(GetType().Name);
        ExceptionDispatchInfo.SetCurrentStackTrace(e);
        if (readiness?.TrySetException(e) is null)
        {
            var source = new TaskCompletionSource();
            source.SetException(e);
            Interlocked.CompareExchange(ref readiness, source, null);
        }
    }

    private async Task DispatchAsync()
    {
        var socket = default(Socket);
        var receiveLoop = Task.CompletedTask;
        var failedConnectAttempts = 0;

        // send loop
        while (true)
        {
            try
            {
                // rethrow exception from the receiving loop
                if (receiveLoop.IsCompleted)
                    await receiveLoop.ConfigureAwait(false);

                // connect if needed
                if (socket is null)
                {
                    if (failedConnectAttempts > 0)
                        await Task.Delay(reconnectManager.GetReconnectDelay(failedConnectAttempts), input.RootToken).ConfigureAwait(false);

                    socket = await ConnectAsync(input.RootToken).ConfigureAwait(false);
                    failedConnectAttempts = 0;
                    receiveLoop = output.ProcessAsync(socket);
                    ReportConnected();
                }

                // send data
                await input.ProcessAsync(receiveLoop.IsNotCompleted, socket).ConfigureAwait(false);
            }
            catch (OperationCanceledException e) when (e.CancellationToken == input.RootToken)
            {
                await receiveLoop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                await input.CompleteAllAsync(new ConnectionResetException(ExceptionMessages.ConnectionClosed, e))
                    .ConfigureAwait(false);

                break;
            }
            catch (Exception e)
            {
                if (socket is null)
                {
                    // the connection cannot be established
                    failedConnectAttempts++;
                }
                else
                {
                    socket.Dispose();
                    socket = null;
                }
                await receiveLoop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                receiveLoop = Task.CompletedTask;

                ReportDisconnected();
                await input.CompleteAllAsync(e).ConfigureAwait(false);
            }
        }

        if (socket is not null)
            await socket.DisconnectAsync(input.Timeout).ConfigureAwait(false);
    }
    
    [StructLayout(LayoutKind.Auto)]
    internal readonly struct ReconnectManager(TimeSpan reconnectDelay, int reconnectBackoffLimit)
    {
        public TimeSpan GetReconnectDelay(int failedAttempts)
        {
            Debug.Assert(failedAttempts > 0);

            // exponential backoff: the delay doubles on every failed attempt until the backoff limit is reached
            var ticks = double.Min(reconnectDelay.Ticks * (double)(1L << int.Min(failedAttempts - 1, reconnectBackoffLimit)),
                Timeout.MaxTimeoutParameterTicks);
            return TimeSpan.FromTicks((long)ticks);
        }
    }
}