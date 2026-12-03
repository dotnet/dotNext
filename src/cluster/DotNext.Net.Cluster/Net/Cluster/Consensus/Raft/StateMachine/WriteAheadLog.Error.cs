using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace DotNext.Net.Cluster.Consensus.Raft.StateMachine;

using IO.Log;

partial class WriteAheadLog
{
    private volatile Exception? backgroundTaskFailure;

    private void ThrowOnInternalError()
    {
        if (backgroundTaskFailure is { } exception)
            InternalException.Throw(exception);
    }

    /// <summary>
    /// Indicates internal WAL exception.
    /// </summary>
    public sealed class InternalException : IntegrityException
    {
        internal InternalException(Exception innerException)
            : base(innerException.Message, innerException)
        {
        }

        [StackTraceHidden]
        [DoesNotReturn]
        internal static void Throw(Exception e)
            => throw new InternalException(e);
    }

    /// <summary>
    /// Indicates that the hash of the log entry doesn't match.
    /// </summary>
    public sealed class HashMismatchException : IntegrityException
    {
        internal HashMismatchException()
            : base(ExceptionMessages.LogEntryHashMismatch)
        {
        }
    }

    /// <summary>
    /// Indicates that the log doesn't have a page on the disk.
    /// </summary>
    public sealed class MissingPageException : IntegrityException
    {
        internal MissingPageException(uint pageIndex)
            : base(ExceptionMessages.MissingWalPage(pageIndex))
        {
        }
    }
}