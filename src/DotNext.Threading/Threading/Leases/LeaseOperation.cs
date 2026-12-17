using System.Runtime.InteropServices;

namespace DotNext.Threading.Leases;

/// <summary>
/// Represents the kind of the operation on the lease.
/// </summary>
public enum LeaseOperationKind
{
    /// <summary>
    /// The state of the lease is observed to track its expiration.
    /// </summary>
    Observation = 0,

    /// <summary>
    /// The lease is acquired.
    /// </summary>
    /// <remarks>
    /// The transition always increments <see cref="LeaseState{TMetadata}.Version"/>.
    /// </remarks>
    Acquisition,

    /// <summary>
    /// The lease is renewed by its owner.
    /// </summary>
    /// <remarks>
    /// The transition doesn't change <see cref="LeaseState{TMetadata}.OwnerId"/>. It increments
    /// <see cref="LeaseState{TMetadata}.Version"/> if it changes the metadata (see <see cref="ILeaseOperationContext.IncludesMetadata"/>),
    /// or if the lease doesn't support <see cref="LeaseState{TMetadata}.RenewalStamp"/>. Otherwise, only
    /// <see cref="LeaseState{TMetadata}.CreatedAt"/> and <see cref="LeaseState{TMetadata}.RenewalStamp"/> are changed.
    /// </remarks>
    Renewal,

    /// <summary>
    /// The lease is released.
    /// </summary>
    Release,
}

[StructLayout(LayoutKind.Auto)]
internal readonly struct LeaseOperation<TOperation>(bool includesMetadata) : ILeaseOperationContext
    where TOperation : struct, ILeaseOperation
{
    bool ILeaseOperationContext.IncludesMetadata => includesMetadata;

    static LeaseOperationKind ILeaseOperation.Kind => TOperation.Kind;
}

/// <summary>
/// Describes the operation on the lease.
/// </summary>
/// <remarks>
/// The kind of the operation is exposed as a static property, so the implementation of the generic method
/// that accepts the operation as a struct type argument can be specialized for every kind.
/// </remarks>
public interface ILeaseOperation
{
    /// <summary>
    /// Gets the kind of the operation.
    /// </summary>
    /// <remarks>
    /// It's the requested operation. When the state is updated, it's never <see cref="LeaseOperationKind.Observation"/>.
    /// </remarks>
    static abstract LeaseOperationKind Kind { get; }
}

/// <summary>
/// Describes the operation that reads or updates the state of the lease.
/// </summary>
public interface ILeaseOperationContext : ILeaseOperation
{
    /// <summary>
    /// Gets a value indicating that the operation involves the metadata of the lease.
    /// </summary>
    /// <remarks>
    /// When the state is read, <see langword="false"/> means that the operation doesn't use the metadata, so the provider
    /// can omit it and return <see cref="LeaseState{TMetadata}.Metadata"/> as default value.
    /// When the state is updated, <see langword="false"/> means that the metadata is not changed, so the provider
    /// must not write <see cref="LeaseState{TMetadata}.Metadata"/> of the updated state, which can be omitted by the read.
    /// </remarks>
    bool IncludesMetadata { get; }
}

[StructLayout(LayoutKind.Auto)]
internal readonly struct AcquisitionOperationContext(bool includesMetadata) : ILeaseOperationContext
{
    static LeaseOperationKind ILeaseOperation.Kind => LeaseOperationKind.Acquisition;

    bool ILeaseOperationContext.IncludesMetadata => includesMetadata;
}

[StructLayout(LayoutKind.Auto)]
internal readonly struct ReleaseOperationContext(bool includesMetadata) : ILeaseOperationContext
{
    static LeaseOperationKind ILeaseOperation.Kind => LeaseOperationKind.Release;

    bool ILeaseOperationContext.IncludesMetadata => includesMetadata;
}

/// <summary>
/// Represents observation operation.
/// </summary>
public sealed class ObservationOperationContext : ILeaseOperationContext
{
    internal static readonly ObservationOperationContext Instance = new();

    private ObservationOperationContext()
    {
    }

    /// <inheritdoc/>
    static LeaseOperationKind ILeaseOperation.Kind => LeaseOperationKind.Observation;

    /// <inheritdoc/>
    bool ILeaseOperationContext.IncludesMetadata => false;
}