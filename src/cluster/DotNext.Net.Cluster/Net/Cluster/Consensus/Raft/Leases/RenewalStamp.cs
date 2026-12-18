using System.Runtime.InteropServices;

namespace DotNext.Net.Cluster.Consensus.Raft.Leases;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct RenewalStamp(long Version, Guid Stamp, long Term)
{
    public RenewalStamp(long version, long term)
        : this(version, Guid.NewGuid(), term)
    {
    }

    public Status State { get; init; }

    public bool TryGetStamp(long expectedVersion, long expectedTerm, out Guid stamp)
    {
        switch (CompareTo(expectedVersion, expectedTerm))
        {
            case 0:
                stamp = Stamp;
                return true;
            case > 0:
                // The state is stale, or its transition is in flight. The transition attempt must fail
                stamp = Guid.NewGuid();
                return true;
            default:
                stamp = Guid.Empty;
                return false;
        }
    }

    private int CompareTo(long expectedVersion, long expectedTerm)
    {
        var termComparison = Term.CompareTo(expectedTerm);
        if (termComparison is not 0)
            return termComparison;

        return State switch
        {
            Status.Replicating => 1,
            Status.Indeterminate => -1, // the new stamp is required
            _ => Version.CompareTo(expectedVersion),
        };
    }

    public bool IsReplicating(long expectedTerm)
        => State is Status.Replicating && Term == expectedTerm;

    public enum Status
    {
        // The stamp is valid for its version
        Valid = 0,

        // The transition of the lease is in flight. The stamp is not valid until the transition ends
        Replicating,

        // The outcome of the transition is unknown. The new stamp can be created after the strong barrier only
        Indeterminate,
    }
}