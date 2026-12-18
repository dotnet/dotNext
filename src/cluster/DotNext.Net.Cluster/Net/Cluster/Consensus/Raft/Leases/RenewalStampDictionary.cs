using System.Collections.Concurrent;

namespace DotNext.Net.Cluster.Consensus.Raft.Leases;

internal sealed class RenewalStampDictionary<TKey>(IEqualityComparer<TKey>? comparer) : ConcurrentDictionary<TKey, RenewalStamp>(comparer)
    where TKey : notnull
{
    // Returns null if the outcome of the last transition is unknown, and the strong barrier has not been applied after
    // the transition has failed. The caller must apply the strong barrier, observe the state again, and pass the returned
    // entry as resolved. Only that entry can be replaced, because the newer one can be created by another transition
    // failed after the barrier.
    public Guid? GetOrCreate(TKey leaseId, long version, long term, in RenewalStamp? resolved, out RenewalStamp indeterminate)
    {
        indeterminate = default;
        for (var newEntry = new RenewalStamp(version, term);;)
        {
            // The entry must be checked and replaced as a whole. Otherwise, the stamp created concurrently
            // for the newer version or within the newer term can be replaced by the stale observation.
            if (!TryGetValue(leaseId, out var entry))
            {
                if (TryAdd(leaseId, newEntry))
                    return newEntry.Stamp;
            }
            else if (entry.State is RenewalStamp.Status.Indeterminate && entry.Term == term && entry != resolved)
            {
                // The entries of the previous terms are applied by the weak barrier, so the indeterminate entry
                // within the older term can be replaced
                indeterminate = entry;
                return null;
            }
            else if (entry.TryGetStamp(version, term, out var stamp))
            {
                return stamp;
            }
            else if (TryUpdate(leaseId, newEntry, entry))
            {
                // The stamp is created for the older version, within the older term, or after the resolution
                return newEntry.Stamp;
            }
        }
    }

    public void MarkAsIndeterminate(TKey leaseId, RenewalStamp stamp)
        => TryUpdate(leaseId, stamp with { State = RenewalStamp.Status.Indeterminate }, stamp);

    public bool TryUpdateStamp(TKey leaseId, Guid newStamp, RenewalStamp stamp)
        => TryUpdate(leaseId, stamp with { Stamp = newStamp }, stamp);

    public bool TryRemoveExact(TKey leaseId, RenewalStamp stamp)
        => TryRemove(new(leaseId, stamp));
}