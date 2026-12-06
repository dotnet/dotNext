using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BinaryPrimitives = System.Buffers.Binary.BinaryPrimitives;
using SafeFileHandle = Microsoft.Win32.SafeHandles.SafeFileHandle;

namespace DotNext.Threading.Channels;

/*
 * State file format:
 * [8 bytes] = message number
 * [8 bytes] = offset in stream
 */
internal sealed class ChannelCursor : IDisposable
{
    private const int StateFileSize = sizeof(long) + sizeof(long);
    private const int PositionOffset = 0;
    private const int OffsetOffset = PositionOffset + sizeof(long);
    private readonly SafeFileHandle stateFile;
    private readonly byte[] stateBuffer;
    private Atomic<State> state;

    public ChannelCursor(DirectoryInfo location, string stateFileName)
    {
        stateFileName = Path.Combine(location.FullName, stateFileName);
        stateBuffer = GC.AllocateArray<byte>(StateFileSize, pinned: true);
        stateFile = File.OpenHandle(
            stateFileName,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.Read,
            FileOptions.Asynchronous | FileOptions.WriteThrough);
        try
        {
            switch (RandomAccess.GetLength(stateFile))
            {
                case 0L:
                    File.SetAttributes(stateFile, FileAttributes.NotContentIndexed);
                    RandomAccess.Write(stateFile, stateBuffer, 0L);
                    break;
                case < StateFileSize:
                    throw new EndOfStreamException();
                default:
                    for (int bytesRead = 0, count; bytesRead < StateFileSize; bytesRead += count)
                    {
                        count = RandomAccess.Read(stateFile, stateBuffer.AsSpan(bytesRead), bytesRead);
                        if (count is 0)
                            throw new EndOfStreamException();
                    }

                    break;
            }
        }
        catch
        {
            stateFile.Dispose();
            throw;
        }

        state.Value = new()
        {
            Position = BinaryPrimitives.ReadInt64LittleEndian(stateBuffer.AsSpan(PositionOffset)),
            Offset = BinaryPrimitives.ReadInt64LittleEndian(stateBuffer.AsSpan(OffsetOffset)),
        };
    }

    internal long Position => state.Read<long, PositionField>();

    internal void Adjust(Stream stream)
    {
        var offset = state.Read<long, OffsetField>();
        if (stream.Position != offset)
        {
            stream.Position = offset;
        }
    }

    internal void Reset()
    {
        BinaryPrimitives.WriteInt64LittleEndian(stateBuffer.AsSpan(OffsetOffset), 0L);
        using var scope = state.EnterLock();
        scope.Value.Offset = 0L;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    internal async ValueTask AdvanceAsync(long offset, CancellationToken token)
    {
        state.Read(out var current);
        var next = new State { Position = current.Position + 1L, Offset = offset };
        BinaryPrimitives.WriteInt64LittleEndian(stateBuffer.AsSpan(PositionOffset), next.Position);
        BinaryPrimitives.WriteInt64LittleEndian(stateBuffer.AsSpan(OffsetOffset), next.Offset);
        try
        {
            await RandomAccess.WriteAsync(stateFile, stateBuffer, 0L, token).ConfigureAwait(false);
        }
        catch
        {
            BinaryPrimitives.WriteInt64LittleEndian(stateBuffer.AsSpan(PositionOffset), current.Position);
            BinaryPrimitives.WriteInt64LittleEndian(stateBuffer.AsSpan(OffsetOffset), current.Offset);
            throw;
        }

        state.Write(in next);
    }

    public void Dispose() => stateFile.Dispose();

    [StructLayout(LayoutKind.Auto)]
    private struct State
    {
        public long Position, Offset;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct PositionField : Atomic<State>.IFieldReference<long>
    {
        static ref readonly long Atomic<State>.IFieldReference<long>.GetReference(in State value)
            => ref value.Position;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct OffsetField : Atomic<State>.IFieldReference<long>
    {
        static ref readonly long Atomic<State>.IFieldReference<long>.GetReference(in State value)
            => ref value.Offset;
    }
}