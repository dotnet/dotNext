using System.Collections.Concurrent;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;

namespace DotNext.Net.Multiplexing;

using Threading;

internal sealed class OutputMultiplexer<T>(
    ConcurrentDictionary<uint, MultiplexedStream> streams,
    IProducerConsumerCollection<ProtocolCommand> commands): Multiplexer<T>(streams, commands)
    where T : IStreamMetrics
{
    private readonly Memory<byte> framingBuffer;
    private readonly MultiplexedStreamFactory? factory;
    
    public required AsyncAutoResetEvent TransportSignal { private get; init; }

    public required Memory<byte> FramingBuffer
    {
        init => framingBuffer = value;
    }

    public required TimeSpan Timeout { private get; init; }

    public MultiplexedStreamFactory Factory
    {
        init => factory = value;
    }

    public async Task ProcessAsync(Socket socket)
    {
        try
        {
            FrameHeader header;
            for (var bufferedBytes = 0;; AdjustFramingBuffer(ref bufferedBytes, header, framingBuffer.Span))
            {
                var timeoutScope = TokenMultiplexer.Combine(Timeout, RootToken); // resumed by heartbeat
                try
                {
                    // read at least header
                    while (bufferedBytes < FrameHeader.Size)
                    {
                        bufferedBytes += EnsureReceived(await socket.ReceiveAsync(framingBuffer.Slice(bufferedBytes), timeoutScope.Token)
                            .ConfigureAwait(false));
                    }

                    header = FrameHeader.Parse(framingBuffer.Span);

                    // read the fragment
                    while (bufferedBytes < header.Length + FrameHeader.Size)
                    {
                        bufferedBytes += EnsureReceived(await socket.ReceiveAsync(framingBuffer.Slice(bufferedBytes), timeoutScope.Token)
                            .ConfigureAwait(false));
                    }
                }
                catch (OperationCanceledException e) when (e.CausedByTimeout(timeoutScope))
                {
                    throw new TimeoutException(ExceptionMessages.ConnectionTimedOut, e);
                }
                catch (OperationCanceledException e) when (e.CausedBy(timeoutScope, RootToken))
                {
                    throw new OperationCanceledException(ExceptionMessages.ConnectionClosed, e, RootToken);
                }
                finally
                {
                    await timeoutScope.DisposeAsync().ConfigureAwait(false);
                }

                await ReadFrameAsync(header).ConfigureAwait(false);
            }
        }
        finally
        {
            // if output multiplexer is completed due to exception, we need to trigger
            // the input multiplexer to handle the error
            TransportSignal.Set();
        }

        // zero means that the remote peer has closed the connection
        static int EnsureReceived(int bytesReceived)
            => bytesReceived > 0 ? bytesReceived : throw new ConnectionResetException(ExceptionMessages.ConnectionClosed);
    }

    private ValueTask ReadFrameAsync(FrameHeader header)
        => GetOrCreateStream(header) is { } stream
            ? stream.ReadFrameAsync(header.Control, framingBuffer.Slice(FrameHeader.Size, header.Length), RootToken)
            : ValueTask.CompletedTask;

    private MultiplexedStream? GetOrCreateStream(FrameHeader header)
    {
        if (header.Control is FrameControl.Heartbeat)
            return null;

        if (Streams.TryGetValue(header.Id, out var stream))
            return stream;

        // The frame of the unknown stream without the flag is a late frame of the closed or rejected stream.
        // The remote peer can send such frames before it receives the rejection or the closing frame
        if (factory is null || !header.OpensStream)
            return null;
        
        if ((stream = factory(TransportSignal, in MeasurementTags)) is null)
        {
            Commands.TryAdd(new StreamRejectedCommand(header.Id));
            TransportSignal.Set();
        }
        else
        {
            Streams[header.Id] = stream;
            ChangeStreamCount();
        }

        return stream;
    }

    private static void AdjustFramingBuffer(ref int bufferedBytes, FrameHeader header, Span<byte> framingBuffer)
    {
        var bytesWritten = header.Length + FrameHeader.Size;
        framingBuffer
            .Slice(bytesWritten, bufferedBytes -= bytesWritten)
            .CopyTo(framingBuffer);
    }
}