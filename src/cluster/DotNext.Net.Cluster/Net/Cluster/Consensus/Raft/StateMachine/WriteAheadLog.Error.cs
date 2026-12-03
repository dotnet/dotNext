using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;

namespace DotNext.Net.Cluster.Consensus.Raft.StateMachine;

using IO.Log;
using Threading;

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
        private InternalException(Exception innerException)
            : base(innerException.Message, innerException)
        {
        }

        internal static void Interrupt(AsyncTrigger trigger, Exception e)
            => trigger.Interrupt(new InternalException(e));

        [StackTraceHidden]
        [DoesNotReturn]
        internal static void Throw(Exception e)
            => throw new InternalException(e);

        [StackTraceHidden]
        private static InternalException CreateWithCurrentStackTrace(Exception e)
        {
            var result = new InternalException(e);
            ExceptionDispatchInfo.SetCurrentStackTrace(result);
            return result;
        }

        [StackTraceHidden]
        private static Exception CreateWithCurrentStackTrace(Exception e, bool asPending)
        {
            e = CreateWithCurrentStackTrace(e);
            return asPending ? new PendingTaskInterruptedException(e.Message, e) : e;
        }

        [StackTraceHidden]
        internal static ValueTask AsTask(Exception e, bool asPending = false)
            => ValueTask.FromException(CreateWithCurrentStackTrace(e, asPending));

        [StackTraceHidden]
        internal static ValueTask<T> AsTask<T>(Exception e, bool asPending = false)
            => ValueTask.FromException<T>(CreateWithCurrentStackTrace(e, asPending));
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