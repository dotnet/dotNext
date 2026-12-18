using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotNext.Threading.Leases;

using Diagnostics;

// The lease algorithm shared by all the lease providers
internal sealed partial class LeaseEngine<TMetadata> : IDisposable
{
    private readonly TimeProvider provider;
    private readonly CancellationTokenMultiplexer cancellationTokens;

    [SuppressMessage("Usage", "CA2213", Justification = "Disposed using Dispose() method")]
    private volatile CancellationTokenSource? lifetimeTokenSource;

    public LeaseEngine(TimeProvider? provider)
    {
        this.provider = provider ?? TimeProvider.System;
        lifetimeTokenSource = new();
        LifetimeToken = lifetimeTokenSource.Token;
        cancellationTokens = new() { MaximumRetained = 100 };
    }

    public CancellationToken LifetimeToken { get; } // cached to avoid ObjectDisposedException

    public ValueTask<LeaseAcquisitionResult<TMetadata>?> TryAcquireAsync<TStorage, TArg>(TStorage storage,
        Guid ownerId, TArg arg, Func<TArg, TMetadata, CancellationToken, ValueTask<TMetadata>> updater,
        CancellationToken token)
        where TStorage : ILeaseStorage
        => TryChangeStateAsync<TStorage, AcquisitionCondition, Updater<TArg>>(
            storage,
            new(in ownerId),
            new(arg, updater),
            token);

    public ValueTask<LeaseAcquisitionResult<TMetadata>?> TryAcquireAsync<TStorage>(TStorage storage,
        Guid ownerId, CancellationToken token)
        where TStorage : ILeaseStorage
        => TryChangeStateAsync<TStorage, AcquisitionCondition, ISupplier<TMetadata, CancellationToken, ValueTask<TMetadata>>>(
            storage,
            new(in ownerId),
            updater: null,
            token);

    public ValueTask<LeaseAcquisitionResult<TMetadata>?> TryRenewAsync<TStorage, TArg>(TStorage storage, Guid ownerId, bool reacquire, TArg arg,
        Func<TArg, TMetadata, CancellationToken, ValueTask<TMetadata>> updater, CancellationToken token)
        where TStorage : ILeaseStorage
        => TryChangeStateAsync<TStorage, RenewalCondition, Updater<TArg>>(storage,
            new(in ownerId, reacquire),
            new(arg, updater), token);

    public ValueTask<LeaseAcquisitionResult<TMetadata>?> TryRenewAsync<TStorage>(TStorage storage, Guid ownerId, bool reacquire,
        CancellationToken token)
        where TStorage : ILeaseStorage
        => TryChangeStateAsync<TStorage, RenewalCondition, ISupplier<TMetadata, CancellationToken, ValueTask<TMetadata>>>(storage,
            new(in ownerId, reacquire),
            updater: null, token);

    private async ValueTask<LeaseAcquisitionResult<TMetadata>?> TryChangeStateAsync<TStorage, TCondition, TUpdater>(TStorage storage,
        TCondition condition, TUpdater? updater, CancellationToken token)
        where TStorage : ILeaseStorage
        where TCondition : struct, ITransitionCondition
        where TUpdater : ISupplier<TMetadata, CancellationToken, ValueTask<TMetadata>>
    {
        var cts = cancellationTokens.Combine(token, LifetimeToken);
        try
        {
            // The metadata is read if it's passed to the updater, or reported to the new owner.
            // It's written only if it's changed by the updater
            if (await TryGetStateAsync<TStorage, LeaseOperation<TCondition>>(storage,
                    TCondition.Kind is LeaseOperationKind.Acquisition || updater is not null,
                    cts.Token).ConfigureAwait(false) is not { } currentState
                || !condition.Invoke(in currentState, storage.GetRemainingTime(in currentState, provider) <= TimeSpan.Zero))
                return null;

            var metadata = updater is not null
                ? await updater.Invoke(currentState.Metadata, cts.Token).ConfigureAwait(false)
                : currentState.Metadata;

            // the timestamp must precede CreatedAt, so the reported remaining time never exceeds the stored one
            var ts = new Timestamp(provider);
            var newState = currentState with
            {
                // The metadata update is a durable change of the state, so the renewal with the update increments the version
                Version = TCondition.Kind is LeaseOperationKind.Acquisition || updater is not null || !currentState.HasRenewalStamp
                    ? currentState.Version + 1L
                    : currentState.Version,
                CreatedAt = provider.GetUtcNow(),
                Metadata = metadata,
                OwnerId = condition.OwnerId,
                RenewalStamp = currentState.NewRenewalStamp(),
            };

            if (!await TryUpdateStateAsync<TStorage, LeaseOperation<TCondition>>(storage,
                    currentState,
                    newState,
                    updater is not null,
                    cts.Token).ConfigureAwait(false))
                return null;

            storage.Observation = newState.ObserveAt(ts);
            var remainingTime = newState.TimeToLive - ts.GetElapsedTime(provider);
            return remainingTime > TimeSpan.Zero
                ? new(in newState, remainingTime, provider)
                : null;
        }
        catch (OperationCanceledException e) when (e.CausedBy(cts, LifetimeToken))
        {
            throw new ObjectDisposedException(storage.Name);
        }
        catch (OperationCanceledException e) when (e.CancellationToken == cts.Token)
        {
            throw new OperationCanceledException(e.Message, e, cts.CancellationOrigin);
        }
        finally
        {
            await cts.DisposeAsync().ConfigureAwait(false);
        }
    }

    public ValueTask<LeaseAcquisitionResult<TMetadata>> AcquireAsync<TStorage, TArg>(TStorage storage, Guid ownerId, TArg arg,
        Func<TArg, TMetadata, CancellationToken, ValueTask<TMetadata>> updater, CancellationToken token)
        where TStorage : ILeaseStorage
        => AcquireAsync<TStorage, Updater<TArg>>(storage, ownerId, new(arg, updater), token);

    public ValueTask<LeaseAcquisitionResult<TMetadata>> AcquireAsync<TStorage>(TStorage storage, Guid ownerId, CancellationToken token)
        where TStorage : ILeaseStorage
        => AcquireAsync<TStorage, ISupplier<TMetadata, CancellationToken, ValueTask<TMetadata>>>(storage, ownerId, updater: null, token);

    private async ValueTask<LeaseAcquisitionResult<TMetadata>> AcquireAsync<TStorage, TUpdater>(TStorage storage,
        Guid ownerId, TUpdater? updater, CancellationToken token)
        where TStorage : ILeaseStorage
        where TUpdater : ISupplier<TMetadata, CancellationToken, ValueTask<TMetadata>>
    {
        var cts = cancellationTokens.Combine(token, LifetimeToken);
        try
        {
            while (true)
            {
                // The metadata is reported to the new owner
                var currentState = await TryGetStateAsync<TStorage, AcquisitionOperationContext>(storage, includesMetadata: true, cts.Token)
                                       .ConfigureAwait(false)
                                   ?? throw new InvalidOperationException(ExceptionMessages.LeaseNotFound);

                var remainingTime = storage.GetRemainingTime(in currentState, provider);
                if (remainingTime <= TimeSpan.Zero || currentState.IsOwnedBy(ownerId))
                {
                    var metadata = updater is not null
                        ? await updater.Invoke(currentState.Metadata, cts.Token).ConfigureAwait(false)
                        : currentState.Metadata;

                    // the timestamp must precede CreatedAt, so the reported remaining time never exceeds the stored one
                    var ts = new Timestamp(provider);
                    var newState = currentState with
                    {
                        CreatedAt = provider.GetUtcNow(),
                        Version = currentState.Version + 1L,
                        Metadata = metadata,
                        OwnerId = ownerId,
                        RenewalStamp = currentState.NewRenewalStamp(),
                    };

                    if (await TryUpdateStateAsync<TStorage, AcquisitionOperationContext>(storage,
                            currentState,
                            newState,
                            updater is not null,
                            out var completedSynchronously,
                            cts.Token).ConfigureAwait(false))
                    {
                        storage.Observation = newState.ObserveAt(ts);
                        remainingTime = newState.TimeToLive - ts.GetElapsedTime(provider);

                        if (remainingTime > TimeSpan.Zero)
                            return new(in newState, remainingTime, provider);
                    }

                    if (completedSynchronously)
                        await Task.YieldToThreadPool(cts.Token);
                }
                else
                {
                    await Task.Delay(remainingTime, provider, cts.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException e) when (e.CausedBy(cts, LifetimeToken))
        {
            throw new ObjectDisposedException(storage.Name);
        }
        catch (OperationCanceledException e) when (e.CancellationToken == cts.Token)
        {
            throw new OperationCanceledException(e.Message, e, cts.CancellationOrigin);
        }
        finally
        {
            await cts.DisposeAsync().ConfigureAwait(false);
        }
    }

    public ValueTask<long?> TryReleaseAsync<TStorage, TArg>(TStorage storage, Guid ownerId, long? expectedVersion, TArg arg,
        Func<TArg, TMetadata, CancellationToken, ValueTask<TMetadata>> updater, CancellationToken token)
        where TStorage : ILeaseStorage
        => TryReleaseAsync<TStorage, Updater<TArg>>(storage, ownerId, expectedVersion, new(arg, updater), token);

    public ValueTask<long?> TryReleaseAsync<TStorage>(TStorage storage, Guid ownerId, long? expectedVersion, CancellationToken token)
        where TStorage : ILeaseStorage
        => TryReleaseAsync<TStorage, ISupplier<TMetadata, CancellationToken, ValueTask<TMetadata>>>(storage, ownerId, expectedVersion, updater: null, token);

    // Guid.Empty owner means unsafe release.
    // The expected version restricts the release to the specific ownership epoch, so the repeated request
    // cannot release the lease acquired again by the same owner after the original request has been completed
    private async ValueTask<long?> TryReleaseAsync<TStorage, TUpdater>(TStorage storage, Guid ownerId, long? expectedVersion,
        TUpdater? updater, CancellationToken token)
        where TStorage : ILeaseStorage
        where TUpdater : ISupplier<TMetadata, CancellationToken, ValueTask<TMetadata>>
    {
        var cts = cancellationTokens.Combine(token, LifetimeToken);
        try
        {
            // The metadata is read and written only if it's changed by the updater;
            // or, the expired lease can be released, because it's not taken by another owner
            if (await TryGetStateAsync<TStorage, ReleaseOperationContext>(storage, updater is not null, cts.Token)
                    .ConfigureAwait(false) is not { } currentState
                || (ownerId != LeaseState<TMetadata>.NoOwner && !currentState.IsOwnedBy(ownerId))
                || (expectedVersion.HasValue && currentState.Version != expectedVersion.GetValueOrDefault()))
                return null;

            var newState = currentState with
            {
                CreatedAt = default,
                Version = currentState.Version + 1L,
                Metadata = updater is not null
                    ? await updater.Invoke(currentState.Metadata, cts.Token).ConfigureAwait(false)
                    : currentState.Metadata,
                OwnerId = LeaseState<TMetadata>.NoOwner,
                RenewalStamp = currentState.NewRenewalStamp(),
            };

            return await TryUpdateStateAsync<TStorage, ReleaseOperationContext>(storage, currentState, newState, updater is not null, cts.Token)
                .ConfigureAwait(false)
                ? newState.Version
                : null;
        }
        catch (OperationCanceledException e) when (e.CausedBy(cts, LifetimeToken))
        {
            throw new ObjectDisposedException(storage.Name);
        }
        catch (OperationCanceledException e) when (e.CancellationToken == cts.Token)
        {
            throw new OperationCanceledException(e.Message, e, cts.CancellationOrigin);
        }
        finally
        {
            await cts.DisposeAsync().ConfigureAwait(false);
        }
    }

    public ValueTask<long> UnsafeReleaseAsync<TStorage, TArg>(TStorage storage, TArg arg,
        Func<TArg, TMetadata, CancellationToken, ValueTask<TMetadata>> updater, CancellationToken token)
        where TStorage : ILeaseStorage
        => UnsafeReleaseAsync<TStorage, Updater<TArg>>(storage, new(arg, updater), token);

    public ValueTask<long> UnsafeReleaseAsync<TStorage>(TStorage storage, CancellationToken token)
        where TStorage : ILeaseStorage
        => UnsafeReleaseAsync<TStorage, ISupplier<TMetadata, CancellationToken, ValueTask<TMetadata>>>(storage, updater: null, token);

    private async ValueTask<long> UnsafeReleaseAsync<TStorage, TUpdater>(TStorage storage, TUpdater? updater, CancellationToken token)
        where TStorage : ILeaseStorage
        where TUpdater : ISupplier<TMetadata, CancellationToken, ValueTask<TMetadata>>
    {
        var cts = cancellationTokens.Combine(token, LifetimeToken);
        try
        {
            LeaseState<TMetadata> newState;
            for (;;)
            {
                var currentState = await TryGetStateAsync<TStorage, UnsafeReleaseOperationContext>(storage, updater is not null, cts.Token)
                                       .ConfigureAwait(false)
                                   ?? throw new InvalidOperationException(ExceptionMessages.LeaseNotFound);

                newState = currentState with
                {
                    CreatedAt = default,
                    Version = currentState.Version + 1L,
                    Metadata = updater is not null
                        ? await updater.Invoke(currentState.Metadata, cts.Token).ConfigureAwait(false)
                        : currentState.Metadata,
                    OwnerId = LeaseState<TMetadata>.NoOwner,
                    RenewalStamp = currentState.NewRenewalStamp(),
                };

                if (await TryUpdateStateAsync<TStorage, UnsafeReleaseOperationContext>(storage,
                        currentState,
                        newState,
                        updater is not null,
                        out var completedSynchronously,
                        cts.Token).ConfigureAwait(false))
                    break;

                if (completedSynchronously)
                    await Task.YieldToThreadPool(cts.Token);
            }

            return newState.Version;
        }
        catch (OperationCanceledException e) when (e.CausedBy(cts, LifetimeToken))
        {
            throw new ObjectDisposedException(storage.Name);
        }
        catch (OperationCanceledException e) when (e.CancellationToken == cts.Token)
        {
            throw new OperationCanceledException(e.Message, e, cts.CancellationOrigin);
        }
        finally
        {
            await cts.DisposeAsync().ConfigureAwait(false);
        }
    }

    // The version is null if the lease is absent
    public async ValueTask<(bool IsAlive, bool IsReleased, long? Version)> ObserveAsync<TStorage>(TStorage storage, CancellationToken token)
        where TStorage : ILeaseStorage
    {
        var cts = cancellationTokens.Combine(token, LifetimeToken);
        try
        {
            // the absent lease is reported as released, so its observation is dropped
            return await storage.TryGetStateAsync(ObservationOperationContext.Instance, cts.Token).ConfigureAwait(false) is { } state
                ? new()
                {
                    IsAlive = storage.GetRemainingTime(in state, provider) > TimeSpan.Zero,
                    IsReleased = state.IsReleased,
                    Version = state.Version,
                }
                : new() { IsAlive = false, IsReleased = true, Version = null };
        }
        catch (OperationCanceledException e) when (e.CausedBy(cts, LifetimeToken))
        {
            throw new ObjectDisposedException(storage.Name);
        }
        catch (OperationCanceledException e) when (e.CancellationToken == cts.Token)
        {
            throw new OperationCanceledException(e.Message, e, cts.CancellationOrigin);
        }
        finally
        {
            await cts.DisposeAsync().ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref lifetimeTokenSource, null) is { } cts)
        {
            try
            {
                cts.Cancel(throwOnFirstException: false);
            }
            finally
            {
                cts.Dispose();
            }
        }
    }
}

[StructLayout(LayoutKind.Auto)]
file readonly struct AcquisitionOperationContext(bool includesMetadata) : ILeaseOperationContext<AcquisitionOperationContext>
{
    static LeaseOperationKind ILeaseOperation.Kind => LeaseOperationKind.Acquisition;

    static bool ILeaseOperation.WaitOnConflict => true;

    bool ILeaseOperationContext.IncludesMetadata => includesMetadata;
    
    static AcquisitionOperationContext ILeaseOperationContext<AcquisitionOperationContext>.Create(bool includesMetadata)
        => new(includesMetadata);
}

[StructLayout(LayoutKind.Auto)]
file readonly struct ReleaseOperationContext(bool includesMetadata) : ILeaseOperationContext<ReleaseOperationContext>
{
    static LeaseOperationKind ILeaseOperation.Kind => LeaseOperationKind.Release;

    bool ILeaseOperationContext.IncludesMetadata => includesMetadata;
    
    static ReleaseOperationContext ILeaseOperationContext<ReleaseOperationContext>.Create(bool includesMetadata)
        => new(includesMetadata);
}

[StructLayout(LayoutKind.Auto)]
file readonly struct UnsafeReleaseOperationContext(bool includesMetadata) : ILeaseOperationContext<UnsafeReleaseOperationContext>
{
    static LeaseOperationKind ILeaseOperation.Kind => LeaseOperationKind.Release;

    static bool ILeaseOperation.WaitOnConflict => true;

    bool ILeaseOperationContext.IncludesMetadata => includesMetadata;

    static UnsafeReleaseOperationContext ILeaseOperationContext<UnsafeReleaseOperationContext>.Create(bool includesMetadata)
        => new(includesMetadata);
}

[StructLayout(LayoutKind.Auto)]
file readonly struct LeaseOperation<TOperation>(bool includesMetadata) : ILeaseOperationContext<LeaseOperation<TOperation>>
    where TOperation : struct, ILeaseOperation
{
    bool ILeaseOperationContext.IncludesMetadata => includesMetadata;

    static LeaseOperationKind ILeaseOperation.Kind => TOperation.Kind;
    
    static LeaseOperation<TOperation> ILeaseOperationContext<LeaseOperation<TOperation>>.Create(bool includesMetadata)
        => new(includesMetadata);
}

file static class TaskExtensions
{
    extension(Task)
    {
        public static ConfiguredTaskAwaitable YieldToThreadPool(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.YieldToThreadPool();
        }
    }
}