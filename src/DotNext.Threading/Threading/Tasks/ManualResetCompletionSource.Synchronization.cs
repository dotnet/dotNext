using System.Runtime.CompilerServices;

namespace DotNext.Threading.Tasks;

partial class ManualResetCompletionSource
{
    // There are two possible concurrent flows:
    // 1. activation => subscription
    // 2. completion => consumption
    // For instance, the completion can happen simultaneously with activation. But subscription cannot happen simultaneously
    // with activation. The completion can be initiated concurrently.
    private const uint ActivatingState = 0B_0000_0100;
    private const uint ActivatedState = 0B_0000_1100; // this state guarantees that timeout/token trackers are set

    private const uint SubscribingState = 0B_0001_1100;
    private const uint SubscribedState = 0B_0011_1100; // this state guarantees that the continuation is set

    // the bit is set by both SubscribingState and SubscribedState
    private const uint SubscriptionFlag = SubscribingState & ~ActivatedState;

    private const uint CompletingState = 0B_0000_0001;
    private const uint CompletedState = 0B_0000_0011; // this state guarantees that the result is set

    // set by EndCompletion when a consumer is already subscribed and cleared by NotifyConsumer
    private const uint NotifyingState = 0B_0100_0000;
    private const uint ConsumedState = 0B_1000_0000;
    private const uint ConsumptionMask = CompletedState | ConsumedState | NotifyingState;

    // Lower 16 bits are reserved for state transitions
    // Upper 16 bits are reserved for the version
    private const uint VersionMask = (uint)ushort.MaxValue << 16;
    private uint syncState;

    internal short CurrentVersion => GetVersion(syncState);

    private short ResetCore()
    {
        short newVersion;
        for (uint stateCopy = syncState, tmp;; stateCopy = tmp)
        {
            // Reset of a subscribed but unconsumed source is not allowed: it silently wipes
            // the subscription, so the parked consumer is never notified (lost wakeup), and
            // it races the in-flight notifier over the continuation field. The consumer must
            // observe the completed task before the source can be reset.
            if ((stateCopy & (SubscribedState | ConsumedState)) is SubscribedState)
                throw new InvalidOperationException(ExceptionMessages.InvalidSourceState);

            // do not reset if completion, subscription, or activation is in progress
            if ((stateCopy & CompletedState) is CompletingState
                || (stateCopy & ActivatedState) is ActivatingState
                || (stateCopy & SubscribedState) is SubscribingState)
            {
                tmp = Volatile.Read(in syncState);
                continue;
            }

            newVersion = short.CreateTruncating(GetVersion(stateCopy) + 1);
            tmp = Interlocked.CompareExchange(ref syncState, (uint)(ushort)newVersion << 16, stateCopy);

            if (tmp == stateCopy)
                break;
        }

        return newVersion;
    }

    // Activation can happen simultaneously with the completion process.
    // However, if pending completion is detected, we don't want to proceed with the activation
    private bool BeginActivation(out short currentVersion)
    {
        var stateCopy = syncState;
        var expectedToken = currentVersion = GetVersion(stateCopy);
        var expectedState = stateCopy & VersionMask;

        var tmp = Interlocked.CompareExchange(ref syncState, expectedState | ActivatingState, expectedState);
        if (tmp == expectedState)
            return true;

        string message;
        if (GetVersion(tmp) != expectedToken)
        {
            message = ExceptionMessages.InvalidSourceToken;
        }
        else if ((tmp & ~VersionMask) is CompletingState or CompletedState)
        {
            return false;
        }
        else
        {
            // attempt to activate concurrently
            message = ExceptionMessages.InvalidSourceState;
        }

        throw new InvalidOperationException(message);
    }

    private void EndActivation() => Interlocked.Or(ref syncState, ActivatedState);

    private bool BeginCompletion()
    {
        var stateCopy = syncState;
        return BeginCompletion(stateCopy, GetVersion(stateCopy));
    }

    private bool BeginCompletion(short expectedToken)
        => BeginCompletion(OverrideToken(syncState, expectedToken), expectedToken);

    private bool BeginCompletion(uint stateCopy, short expectedToken)
    {
        for (uint tmp;; stateCopy = OverrideToken(tmp, expectedToken))
        {
            var expectedState = stateCopy & ~CompletedState;

            tmp = Interlocked.CompareExchange(ref syncState, expectedState | CompletingState, expectedState);
            if (tmp == expectedState)
                break;

            // compare tokens and check the state to avoid situation when two threads trying
            // to enter the Completing state
            if (GetVersion(tmp) != expectedToken || (tmp & CompletedState) is CompletedState)
                return false;
        }

        return true;
    }

    private bool EndCompletion()
    {
        for (uint stateCopy = Volatile.Read(in syncState), tmp;; stateCopy = tmp)
        {
            var nextState = stateCopy | CompletedState;
            var resumable = (nextState & ~VersionMask) is (SubscribedState | CompletedState);
            if (resumable)
                nextState |= NotifyingState;

            tmp = Interlocked.CompareExchange(ref syncState, nextState, stateCopy);
            if (tmp == stateCopy)
                return resumable;
        }
    }

    private void EndNotification() => Interlocked.And(ref syncState, ~NotifyingState);

    private bool BeginSubscription(short expectedToken)
    {
        for (uint stateCopy = Volatile.Read(in syncState), tmp;; stateCopy = tmp)
        {
            string message;
            if (GetVersion(stateCopy) != expectedToken)
            {
                message = ExceptionMessages.InvalidSourceToken;
            }
            else if ((stateCopy & (SubscriptionFlag | ConsumedState)) is not 0)
            {
                // the continuation is attached already or concurrently, or the task is consumed
                message = ExceptionMessages.InvalidSourceState;
            }
            else if ((stateCopy & CompletedState) is CompletedState)
            {
                return false;
            }
            else
            {
                var expectedState = stateCopy & (VersionMask | ActivatedState);
                tmp = Interlocked.CompareExchange(ref syncState, expectedState | SubscribingState, expectedState);
                if (tmp == expectedState)
                    break;

                continue;
            }

            throw new InvalidOperationException(message);
        }

        return true;
    }

    private bool EndSubscription()
        => (Interlocked.Or(ref syncState, SubscribedState) & CompletedState) is CompletedState;

    private protected void Consume(short expectedToken)
    {
        for (uint stateCopy = Volatile.Read(in syncState), tmp;; stateCopy = tmp)
        {
            string message;
            if (GetVersion(stateCopy) != expectedToken)
            {
                message = ExceptionMessages.InvalidSourceToken;
            }
            else if ((stateCopy & ConsumptionMask) is not CompletedState)
            {
                // the task must be completed and notified, but not yet consumed
                message = ExceptionMessages.InvalidSourceState;
            }
            else
            {
                tmp = Interlocked.CompareExchange(ref syncState, stateCopy | ConsumedState, stateCopy);
                if (tmp == stateCopy)
                    break;

                continue;
            }

            throw new InvalidOperationException(message);
        }

        AfterConsumed();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint OverrideToken(uint state, short expectedToken)
        => ((uint)(ushort)expectedToken << 16) | (state & ushort.MaxValue);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static short GetVersion(uint state)
        => (short)(state >> 16);
}