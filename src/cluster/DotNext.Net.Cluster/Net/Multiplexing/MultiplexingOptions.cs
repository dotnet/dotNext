using System.Diagnostics;
using System.IO.Pipelines;

namespace DotNext.Net.Multiplexing;

using Buffers;

/// <summary>
/// Represents multiplexing protocol options.
/// </summary>
public abstract class MultiplexingOptions
{
    private readonly int backlog = 10;
    private readonly PipeOptions options = PipeOptions.Default;

    /// <summary>
    /// Gets or sets buffering options.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <see cref="PipeOptions.PauseWriterThreshold"/> of <paramref name="value"/> is zero, which disables the flow control.
    /// </exception>
    public PipeOptions BufferOptions
    {
        get => options;
        init
        {
            ArgumentNullException.ThrowIfNull(value);

            // the flow control window is derived from the threshold
            if (value.PauseWriterThreshold is 0L)
                throw new ArgumentException(ExceptionMessages.PauseWriterThresholdRequired, nameof(value));

            options = value;
        }
    }

    internal MemoryAllocator<byte> ToAllocator() => options.Pool.ToAllocator();

    internal int BufferCapacity
    {
        get
        {
            var frameHeaderAndPayloadSize = MultiplexedStream.GetFramePayloadSize(options) + FrameHeader.Size;
            return checked(frameHeaderAndPayloadSize * backlog);
        }
    }

    // The frame size depends on the options of the remote peer, so the buffer must fit the largest possible frame
    internal int ReceiveBufferCapacity => int.Max(BufferCapacity, FrameHeader.MaxFrameSize);

    /// <summary>
    /// Gets or sets measurement tags for metrics.
    /// </summary>
    public TagList MeasurementTags
    {
        get;
        init;
    }
    
    /// <summary>
    /// For the listener, it's the maximum amount of pending streams in the backlog.
    /// For the client, it's the maximum amount of the streams that can be in the batch for sending.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is less than or equal to zero.</exception>
    public int Backlog
    {
        get => backlog;
        init => backlog = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
}