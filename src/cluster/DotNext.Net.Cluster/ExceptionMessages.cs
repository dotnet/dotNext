using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Resources;

namespace DotNext;

using static Resources.ResourceManagerExtensions;

[ExcludeFromCodeCoverage]
internal static class ExceptionMessages
{
    private static readonly ResourceManager Resources = new("DotNext.ExceptionMessages", Assembly.GetExecutingAssembly());

    internal static string LocalNodeNotLeader => (string)Resources.Get();

    internal static string InvalidAppendIndex => (string)Resources.Get();

    internal static string SnapshotDetected => (string)Resources.Get();

    internal static string RangeTooBig => (string)Resources.Get();

    internal static string UnexpectedError => (string)Resources.Get();

    internal static string UnsupportedAddressFamily => (string)Resources.Get();

    internal static string UnavailableMember => (string)Resources.Get();

    internal static string UnknownCommand(int id) => Resources.Get().Format(id);

    internal static string MissingCommandId => (string)Resources.Get();

    internal static string MissingMessageName => (string)Resources.Get();

    internal static string LeaderIsUnavailable => (string)Resources.Get();

    internal static string UnknownRaftMessageType<T>(T messageType)
        where T : struct, Enum
        => Resources.Get().Format(messageType.ToString());

    internal static string ConcurrentMembershipUpdate => (string)Resources.Get();

    internal static string StreamRejected => (string)Resources.Get();

    internal static string ConnectionClosed => (string)Resources.Get();

    internal static string ConnectionTimedOut => (string)Resources.Get();

    internal static string PauseWriterThresholdRequired => (string)Resources.Get();

    internal static string BadProtocolVersion(byte version) => Resources.Get().Format(version);

    internal static string BadCheckpointVersion(uint version) => Resources.Get().Format(version);

    internal static string LogEntryHashMismatch => (string)Resources.Get();

    internal static string MissingWalPage(uint pageIndex) => Resources.Get().Format(pageIndex);

    internal static string StateMachineIsNotRestored => (string)Resources.Get();

    internal static string InvalidEntryTerm(long actualTerm, long expectedTerm) => Resources.Get().Format(actualTerm, expectedTerm);
}