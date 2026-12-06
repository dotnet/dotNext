using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using DotNext.Text;

namespace DotNext.IO;

using Buffers;

/// <summary>
/// Represents various extension methods for <see cref="TextWriter"/> and <see cref="TextReader"/> classes.
/// </summary>
public static class TextStreamExtensions
{
    /// <summary>
    /// Adds static factory methods to <see cref="TextWriter"/> type.
    /// </summary>
    /// <param name="receiver">The stream to write into.</param>
    extension(TextWriter receiver)
    {
        /// <summary>
        /// Creates text writer backed by the char buffer writer.
        /// </summary>
        /// <param name="writer">The buffer writer.</param>
        /// <param name="provider">The object that controls formatting.</param>
        /// <param name="flush">The optional implementation of <see cref="TextWriter.Flush"/> method.</param>
        /// <param name="flushAsync">The optional implementation of <see cref="TextWriter.FlushAsync(CancellationToken)"/> method.</param>
        /// <typeparam name="TWriter">The type of the char buffer writer.</typeparam>
        /// <returns>The text writer backed by the buffer writer.</returns>
        public static TextWriter Create<TWriter>(TWriter writer, IFormatProvider? provider = null, Action<TWriter>? flush = null, Func<TWriter, CancellationToken, Task>? flushAsync = null)
            where TWriter : class, IBufferWriter<char>
        {
            IFlushable.DiscoverFlushMethods(writer, ref flush, ref flushAsync);
            return new CharBufferWriter<TWriter>(writer, provider, flush, flushAsync);
        }
        
        /// <summary>
        /// Creates text writer backed by the byte buffer writer.
        /// </summary>
        /// <param name="writer">The buffer writer.</param>
        /// <param name="encoding">The encoding used to converts chars to bytes.</param>
        /// <param name="provider">The object that controls formatting.</param>
        /// <param name="flush">The optional implementation of <see cref="TextWriter.Flush"/> method.</param>
        /// <param name="flushAsync">The optional implementation of <see cref="TextWriter.FlushAsync(CancellationToken)"/> method.</param>
        /// <typeparam name="TWriter">The type of the char buffer writer.</typeparam>
        /// <returns>The text writer backed by the buffer writer.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="encoding"/> is <see langword="null"/>.</exception>
        public static TextWriter Create<TWriter>(TWriter writer, Encoding encoding, IFormatProvider? provider = null, Action<TWriter>? flush = null, Func<TWriter, CancellationToken, Task>? flushAsync = null)
            where TWriter : class, IBufferWriter<byte>
        {
            IFlushable.DiscoverFlushMethods(writer, ref flush, ref flushAsync);
            return new EncodingTextWriter<TWriter>(writer, encoding, provider, flush, flushAsync);
        }
        
        /// <summary>
        /// Asynchronously writes a linked regions of characters to the text stream.
        /// </summary>
        /// <param name="chars">The linked regions of characters.</param>
        /// <param name="token">The token that can be used to cancel the operation.</param>
        /// <returns>The task representing asynchronous execution of this method.</returns>
        /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
        public async ValueTask WriteAsync(ReadOnlySequence<char> chars, CancellationToken token = default)
        {
            foreach (var segment in chars)
                await receiver.WriteAsync(segment, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Writes interpolated string.
        /// </summary>
        /// <param name="allocator">The allocator for the buffer used by string interpolation handler.</param>
        /// <param name="provider">Optional formatting provider to be applied for each interpolated string argument.</param>
        /// <param name="handler">The interpolated string handler.</param>
        /// <param name="token">The token that can be used to cancel the operation.</param>
        /// <returns>A task that represents the asynchronous write operation.</returns>
        public ValueTask WriteAsync(MemoryAllocator<char>? allocator, IFormatProvider? provider,
            [InterpolatedStringHandlerArgument(nameof(allocator), nameof(provider))] ref PoolingInterpolatedStringHandler handler,
            CancellationToken token = default)
            => receiver.WriteAsync(string.Interpolate(allocator, provider, ref handler), token);
        
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
        private async ValueTask WriteAsync(MemoryOwner<char> buffer, CancellationToken token)
        {
            try
            {
                await receiver.WriteAsync(buffer.Memory, token).ConfigureAwait(false);
            }
            finally
            {
                buffer.Dispose();
            }
        }

        /// <summary>
        /// Writes interpolated string.
        /// </summary>
        /// <param name="allocator">The allocator for the buffer used by string interpolation handler.</param>
        /// <param name="handler">The interpolated string handler.</param>
        /// <param name="token">The token that can be used to cancel the operation.</param>
        /// <returns>A task that represents the asynchronous write operation.</returns>
        public ValueTask WriteAsync(MemoryAllocator<char>? allocator, [InterpolatedStringHandlerArgument(nameof(allocator))] ref PoolingInterpolatedStringHandler handler, CancellationToken token = default)
            => WriteAsync(receiver, allocator, null, ref handler, token);

        /// <summary>
        /// Writes interpolated string and appends a new line after it.
        /// </summary>
        /// <param name="allocator">The allocator for the buffer used by string interpolation handler.</param>
        /// <param name="provider">Optional formatting provider to be applied for each interpolated string argument.</param>
        /// <param name="handler">The interpolated string handler.</param>
        /// <param name="token">The token that can be used to cancel the operation.</param>
        /// <returns>A task that represents the asynchronous write operation.</returns>
        public ValueTask WriteLineAsync(MemoryAllocator<char>? allocator, IFormatProvider? provider, [InterpolatedStringHandlerArgument(nameof(allocator), nameof(provider))] ref PoolingInterpolatedStringHandler handler, CancellationToken token = default)
        {
            handler.AppendLiteral(Environment.NewLine);
            return WriteAsync(receiver, allocator, provider, ref handler, token);
        }

        /// <summary>
        /// Writes interpolated string and appends a new line after it.
        /// </summary>
        /// <param name="allocator">The allocator for the buffer used by string interpolation handler.</param>
        /// <param name="handler">The interpolated string handler.</param>
        /// <param name="token">The token that can be used to cancel the operation.</param>
        /// <returns>A task that represents the asynchronous write operation.</returns>
        public ValueTask WriteLineAsync(MemoryAllocator<char>? allocator, [InterpolatedStringHandlerArgument(nameof(allocator))] ref PoolingInterpolatedStringHandler handler, CancellationToken token = default)
            => WriteLineAsync(receiver, allocator, null, ref handler, token);

        /// <summary>
        /// Writes interpolated string and appends a new line after it.
        /// </summary>
        /// <param name="allocator">The allocator for the buffer used by string interpolation handler.</param>
        /// <param name="provider">Optional formatting provider to be applied for each interpolated string argument.</param>
        /// <param name="handler">The interpolated string handler.</param>
        public void Write(MemoryAllocator<char>? allocator, IFormatProvider? provider, [InterpolatedStringHandlerArgument(nameof(allocator))] ref PoolingInterpolatedStringHandler handler)
        {
            using var buffer = string.Interpolate(allocator, provider, ref handler);
            receiver.Write(buffer.Span);
        }

        /// <summary>
        /// Writes interpolated string and appends a new line after it.
        /// </summary>
        /// <param name="allocator">The allocator for the buffer used by string interpolation handler.</param>
        /// <param name="handler">The interpolated string handler.</param>
        public void Write(MemoryAllocator<char>? allocator, [InterpolatedStringHandlerArgument(nameof(allocator))] ref PoolingInterpolatedStringHandler handler)
            => Write(receiver, allocator, null, ref handler);

        /// <summary>
        /// Writes interpolated string and appends a new line after it.
        /// </summary>
        /// <param name="initialBuffer">The initial buffer.</param>
        /// <param name="provider">Optional formatting provider to be applied for each interpolated string argument.</param>
        /// <param name="handler">The interpolated string handler.</param>
        public void Write(Span<char> initialBuffer, IFormatProvider? provider,
            [InterpolatedStringHandlerArgument(nameof(provider), nameof(initialBuffer))]
            scoped ref DefaultInterpolatedStringHandler handler)
        {
            using var owner = string.Interpolate(initialBuffer, provider, ref handler);
            receiver.Write(owner.Span);
        }

        /// <summary>
        /// Writes interpolated string and appends a new line after it.
        /// </summary>
        /// <param name="allocator">The allocator for the buffer used by string interpolation handler.</param>
        /// <param name="provider">Optional formatting provider to be applied for each interpolated string argument.</param>
        /// <param name="handler">The interpolated string handler.</param>
        public void WriteLine(MemoryAllocator<char>? allocator, IFormatProvider? provider, [InterpolatedStringHandlerArgument(nameof(allocator))] ref PoolingInterpolatedStringHandler handler)
        {
            Write(receiver, allocator, provider, ref handler);
            receiver.WriteLine();
        }

        /// <summary>
        /// Writes interpolated string and appends a new line after it.
        /// </summary>
        /// <param name="allocator">The allocator for the buffer used by string interpolation handler.</param>
        /// <param name="handler">The interpolated string handler.</param>
        public void WriteLine(MemoryAllocator<char>? allocator, [InterpolatedStringHandlerArgument(nameof(allocator))] ref PoolingInterpolatedStringHandler handler)
            => WriteLine(receiver, allocator, null, ref handler);

        /// <summary>
        /// Writes interpolated string and appends a new line after it.
        /// </summary>
        /// <param name="initialBuffer">The initial buffer.</param>
        /// <param name="provider">Optional formatting provider to be applied for each interpolated string argument.</param>
        /// <param name="handler">The interpolated string handler.</param>
        public void WriteLine(Span<char> initialBuffer, IFormatProvider? provider,
            [InterpolatedStringHandlerArgument(nameof(provider), nameof(initialBuffer))]
            scoped ref DefaultInterpolatedStringHandler handler)
        {
            Write(receiver, initialBuffer, provider, ref handler);
            receiver.WriteLine();
        }
    }

    /// <summary>
    /// Adds static factory methods to <see cref="TextReader"/> type.
    /// </summary>
    /// <param name="receiver">Readable stream.</param>
    extension(TextReader receiver)
    {
        /// <summary>
        /// Creates <see cref="TextReader"/> over the sequence of characters.
        /// </summary>
        /// <param name="sequence">The sequence of characters.</param>
        /// <returns>The reader over the sequence of characters.</returns>
        public static TextReader Create(ReadOnlySequence<char> sequence)
            => sequence.IsEmpty ? TextReader.Null : new CharBufferReader(sequence);

        /// <summary>
        /// Creates <see cref="TextReader"/> over the sequence of encoded characters.
        /// </summary>
        /// <param name="sequence">The sequence of bytes representing encoded characters.</param>
        /// <param name="encoding">The encoding of the characters in the sequence.</param>
        /// <param name="bufferSize">The size of the internal <see cref="char"/> buffer used to decode characters.</param>
        /// <param name="allocator">The allocator of the internal buffer.</param>
        /// <returns>The reader over the sequence of encoded characters.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="encoding"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="bufferSize"/> is less than or equal to zero.</exception>
        public static TextReader Create(ReadOnlySequence<byte> sequence, Encoding encoding, int bufferSize = 1024,
            MemoryAllocator<char>? allocator = null)
        {
            ArgumentNullException.ThrowIfNull(encoding);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSize);

            return sequence.IsEmpty ? TextReader.Null : new DecodingTextReader(sequence, encoding, bufferSize, allocator);
        }
        
        /// <summary>
        /// Reads text stream sequentially.
        /// </summary>
        /// <remarks>
        /// The returned memory block should not be used between iterations.
        /// </remarks>
        /// <param name="bufferSize">The buffer size.</param>
        /// <param name="allocator">The allocator of the buffer.</param>
        /// <param name="token">The token that can be used to cancel the enumeration.</param>
        /// <returns>A collection of memory blocks that can be obtained sequentially to read a whole stream.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="bufferSize"/> is less than 1.</exception>
        public async IAsyncEnumerable<ReadOnlyMemory<char>> ReadAllAsync(int bufferSize, MemoryAllocator<char>? allocator = null, [EnumeratorCancellation] CancellationToken token = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSize);

            using var buffer = allocator.DefaultIfNull.AllocateAtLeast(bufferSize);

            for (int count; (count = await receiver.ReadAsync(buffer.Memory, token).ConfigureAwait(false)) > 0;)
                yield return buffer.Memory.Slice(0, count);
        }
    }
}