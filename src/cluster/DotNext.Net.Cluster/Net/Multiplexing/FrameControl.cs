namespace DotNext.Net.Multiplexing;

/// <summary>
/// Controls the fragment behavior.
/// </summary>
internal enum FrameControl : byte
{
    /// <summary>
    /// The fragment contains a data chunk.
    /// </summary>
    DataChunk = 0,
    
    /// <summary>
    /// The fragment contains a final data chunk for the particular stream.
    /// </summary>
    /// <remarks>
    /// Every stream can receive this type of the fragment just once per its lifetime.
    /// </remarks>
    FinalDataChunk = 1,
    
    /// <summary>
    /// The stream is rejected by the server due to backlog overflow.
    /// </summary>
    /// <remarks>
    /// This fragment has no data, only the header.
    /// </remarks>
    StreamRejected = 2,
    
    /// <summary>
    /// The stream is closed.
    /// </summary>
    StreamClosed = 3,
    
    /// <summary>
    /// Advances the window.
    /// </summary>
    AdjustWindow = 4,
    
    /// <summary>
    /// The same as <see cref="DataChunk"/>, but opens the stream initiated by the sender.
    /// </summary>
    /// <remarks>
    /// The receiver ignores the data frames of the unknown stream, because they belong to the stream
    /// that is already closed or rejected. Only this type of the frame opens a new stream.
    /// </remarks>
    InitialDataChunk = 5,

    /// <summary>
    /// The only data chunk of the stream initiated by the sender.
    /// </summary>
    /// <remarks>
    /// Combines <see cref="InitialDataChunk"/> and <see cref="FinalDataChunk"/>: opens the stream
    /// and completes its outbound data in a single fragment.
    /// </remarks>
    SingleDataChunk = 6,

    // System packets. All of them must have stream ID = 0
    
    /// <summary>
    /// Heartbeat system fragment.
    /// </summary>
    Heartbeat = 128,
}

internal static class FrameControlExtensions
{
    extension(FrameControl control)
    {
        public bool IsFinal
            => control is FrameControl.FinalDataChunk or FrameControl.SingleDataChunk;

        public bool IsInitial
            => control is FrameControl.InitialDataChunk or FrameControl.SingleDataChunk;

        public static FrameControl Initial(bool completed)
            => completed ? FrameControl.SingleDataChunk : FrameControl.InitialDataChunk;
    }
}