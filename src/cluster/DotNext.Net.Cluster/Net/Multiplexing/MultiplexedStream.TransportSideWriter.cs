using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;

namespace DotNext.Net.Multiplexing;

partial class MultiplexedStream
{
    private readonly long resumeWatermark;
    private long bytesReceived;

    // AdjustWindow controls the outbound data, so it must be applied even if the inbound data is completed
    public ValueTask ReadFrameAsync(FrameControl control, ReadOnlyMemory<byte> payload, CancellationToken token)
        => control is FrameControl.AdjustWindow || !IsTransportOutputCompleted
            ? ReadFrameCoreAsync(control, payload, token)
            : ValueTask.CompletedTask;

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask ReadFrameCoreAsync(FrameControl control, ReadOnlyMemory<byte> payload, CancellationToken token)
    {
        FlushResult result;
        try
        {
            result = await ApplyFrameAsync(control, payload, token).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // on exception, complete input/output and remove the stream
            await CompleteTransportOutputAsync(e).ConfigureAwait(false);
            result = new(isCanceled: true, isCompleted: false);
        }

        if (!result.IsCanceled && (result.IsCompleted || control.IsFinal))
        {
            await CompleteTransportOutputAsync().ConfigureAwait(false);
        }
    }

    private ValueTask<FlushResult> ApplyFrameAsync(FrameControl control, ReadOnlyMemory<byte> payload, CancellationToken token)
    {
        ValueTask<FlushResult> task;
        switch (control)
        {
            case FrameControl.StreamRejected:
                task = RejectAsync();
                break;
            case FrameControl.StreamClosed:
                task = CloseOutputAndCancelInputAsync();
                break;
            case FrameControl.AdjustWindow:
                AdjustWindow(Protocol.ReadAdjustWindow(payload.Span));
                task = ValueTask.FromResult<FlushResult>(new());
                break;
            case FrameControl.Heartbeat:
                Debug.Fail("Unexpected message type");
                goto default;
            default:
                task = transportWriter.WriteAsync(payload, token);
                break;
        }

        return task;
    }

    private async ValueTask<FlushResult> CloseOutputAndCancelInputAsync()
    {
        await CompleteTransportOutputAsync().ConfigureAwait(false);
        transportReader.CancelPendingRead();
        transportSignal.Set();
        return new(isCanceled: false, isCompleted: true);
    }

    // stop sending the data that the remote peer drops anyway
    private async ValueTask<FlushResult> RejectAsync()
    {
        await CompleteTransportOutputAsync(new StreamRejectedException()).ConfigureAwait(false);
        transportReader.CancelPendingRead();
        transportSignal.Set();
        return new(isCanceled: true, isCompleted: false);
    }

    void IApplicationSideStream.Consume(long count)
    {
        var totalReceived = Interlocked.Add(ref bytesReceived, count);
        if (totalReceived > resumeWatermark)
            transportSignal.Set();
    }

    private void AdjustWindowIfNeeded(IBufferWriter<byte> writer, uint streamId)
    {
        var totalReceived = Volatile.Read(in bytesReceived);
        if (totalReceived > resumeWatermark)
        {
            var windowSize = int.CreateSaturating(totalReceived);
            Interlocked.Add(ref bytesReceived, -windowSize);
            Protocol.WriteAdjustWindow(writer, streamId, windowSize);
        }
    }
}