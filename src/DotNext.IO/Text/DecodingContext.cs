using System.Runtime.InteropServices;
using System.Text;

namespace DotNext.Text;

using Buffers;

/// <summary>
/// Represents text decoding context.
/// </summary>
/// <remarks>
/// The context represents a decoding cache to avoid memory allocations for each round of string decoding caused by methods of <see cref="IO.StreamExtensions"/> class.
/// It cannot be shared across parallel flows or threads. However, you can call <see cref="Copy"/> method to create
/// an independent copy of this context for separated async flow or thread.
/// </remarks>
/// <remarks>
/// Initializes a new decoding context.
/// </remarks>
/// <param name="encoding">The encoding to be used for converting bytes into string.</param>
/// <param name="reuseDecoder"><see langword="true"/> to reuse the decoder between decoding operations; <see langword="false"/> to create separated encoder for each encoding operation.</param>
/// <exception cref="ArgumentNullException"><paramref name="encoding"/> is <see langword="null"/>.</exception>
[StructLayout(LayoutKind.Auto)]
public readonly struct DecodingContext(Encoding encoding, bool reuseDecoder) : ICloneable, IResettable
{
    internal const byte Utf8NullChar = 0;

    private readonly Decoder? decoder = reuseDecoder ? encoding.GetDecoder() : null;

    /// <summary>
    /// Creates independent copy of this context that can be used
    /// in separated async flow or thread.
    /// </summary>
    /// <returns>The independent copy of this context.</returns>
    public DecodingContext Copy() => new(encoding, decoder is not null);

    /// <inheritdoc/>
    object ICloneable.Clone() => Copy();

    /// <summary>
    /// Sets the encapsulated decoder to its initial state.
    /// </summary>
    public void Reset() => decoder?.Reset();

    /// <summary>
    /// Gets encoding associated with this context.
    /// </summary>
    public Encoding Encoding => encoding ?? Encoding.Default;

    // Gets the maximum number of bytes that are guaranteed to be decoded into the buffer of the specified size,
    // including the bytes kept by the decoder from the previous chunk. 0 means the buffer is too small.
    internal int GetMaxChunkSize(int bufferSize)
    {
        var enc = Encoding;
        var low = 0;
        for (var high = int.Min(bufferSize, Array.MaxLength); low < high;)
        {
            var middle = low + (high - low + 1) / 2;
            if (enc.GetMaxCharCount(middle) <= bufferSize)
                low = middle;
            else
                high = middle - 1;
        }

        return low;
    }

    // the reused decoder can keep the state of the previous decoding that has failed
    internal Decoder GetDecoder()
    {
        if (decoder is { } result)
        {
            result.Reset();
        }
        else
        {
            result = encoding.GetDecoder();
        }

        return result;
    }

    private int Decode(ReadOnlySpan<byte> bytes, Span<char> chars)
    {
        if (decoder is null)
            return encoding.GetChars(bytes, chars);

        decoder.Reset();
        return decoder.GetChars(bytes, chars, flush: true);
    }

    // decodes the bytes that are already received
    internal MemoryOwner<char> Decode(ReadOnlySpan<byte> bytes, MemoryAllocator<char> allocator)
    {
        var result = allocator.AllocateExactly(Encoding.GetMaxCharCount(bytes.Length));
        try
        {
            result.TryResize(Decode(bytes, result.Span));
        }
        catch
        {
            result.Dispose();
            throw;
        }

        return result;
    }

    /// <summary>
    /// Creates decoding context.
    /// </summary>
    /// <param name="encoding">The text encoding.</param>
    public static implicit operator DecodingContext(Encoding encoding) => new(encoding, false);
}