using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DotNext.Net.Cluster.Consensus.Raft.ReplicationUtils;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct MemberResult
{
    private readonly long indexOrTerm;
    private readonly Kind kind;

    private MemberResult(long indexOrTerm, Kind kind)
    {
        this.indexOrTerm = indexOrTerm;
        this.kind = kind;
    }

    public int OpaqueValue { get; init; }

    public long? Term => kind is Kind.HigherTerm ? indexOrTerm : null;

    public long? ReplicatedIndex => kind is Kind.Replicated ? indexOrTerm : null;

    public bool IsCanceled => kind is Kind.Canceled;

    public static MemberResult Canceled => new(0L, Kind.Canceled);

    public static MemberResult HigherTermDetected(long term) => new(term, Kind.HigherTerm);

    public static MemberResult Replicated(long index)
    {
        Debug.Assert(index >= 0L);

        return new(index, Kind.Replicated);
    }

    public static MemberResult Touched => Replicated(index: 0L);

    public static MemberResult Unavailable => default;

    internal bool Apply(ref ReplicationState state)
    {
        if (kind is Kind.Unavailable)
        {
            state.Unavailable();
        }
        else if (kind is not Kind.Replicated)
        {
            return false;
        }
        else if (indexOrTerm is 0L)
        {
            state.OnReplicated();
        }
        else
        {
            state.OnCommitted();
        }

        return true;
    }

    private enum Kind : byte
    {
        Unavailable = 0,
        Replicated,
        HigherTerm,
        Canceled,
    }
}