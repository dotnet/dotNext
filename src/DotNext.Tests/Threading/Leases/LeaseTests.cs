using System.Collections.Concurrent;
using DotNext.Diagnostics;

namespace DotNext.Threading.Leases;

[Collection(TestCollections.AdvancedSynchronization)]
public sealed class LeaseTests : Test
{
    [Fact]
    public static async Task InitialState()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);
        Equal(DefaultTimeout, provider.Storage.State.TimeToLive);

        var owner = Guid.NewGuid();
        Null(await provider.TryRenewAsync(owner, true, TestToken));
        Null(await provider.TryRenewAsync(owner, false, TestToken));
        Null(await provider.ReleaseAsync(owner, TestToken));

        var result = NotNull(await provider.TryAcquireAsync(owner, TestToken));
        True(result.State.Version > 0L);
        Equal(owner, result.State.OwnerId);
    }

    [Fact]
    public static async Task AcquireRelease()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);
        var owner = Guid.NewGuid();
        NotNull(await provider.TryAcquireAsync(owner, TestToken));
        NotNull(await provider.ReleaseAsync(owner, TestToken));

        await provider.AcquireAsync(owner, TestToken);
        Null(await provider.TryAcquireAsync(Guid.NewGuid(), TestToken));
        NotNull(await provider.UnsafeTryReleaseAsync(TestToken));
    }

    [Fact]
    public static async Task AcquisitionRenewsOwnedLease()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);
        var owner = Guid.NewGuid();

        // the response is lost
        var result = NotNull(await provider.TryAcquireAsync(owner, TestToken));

        var result2 = NotNull(await provider.TryAcquireAsync(owner, TestToken));
        True(result.State.Version < result2.State.Version);

        var result3 = await provider.AcquireAsync(owner, TestToken).AsTask().WaitAsync(DefaultTimeout, TestToken);
        True(result2.State.Version < result3.State.Version);

        Null(await provider.TryAcquireAsync(Guid.NewGuid(), TestToken));
    }

    [Fact]
    public static async Task RenewAfterRelease()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);
        var owner = Guid.NewGuid();
        await provider.AcquireAsync(owner, TestToken);
        await provider.UnsafeReleaseAsync(TestToken);
        Null(await provider.TryRenewAsync(owner, reacquire: false, TestToken));
        Null(await provider.TryRenewAsync(owner, reacquire: true, TestToken));
        Null(await provider.ReleaseAsync(owner, TestToken));
    }

    [Fact]
    public static async Task RetryRenewal()
    {
        using var provider1 = new TestLeaseProvider(DefaultTimeout);
        using var provider2 = new TestLeaseProvider(DefaultTimeout, provider1.Storage);
        var owner = Guid.NewGuid();

        NotNull(await provider1.TryAcquireAsync(owner, TestToken));

        // the response is lost
        NotNull(await provider1.TryRenewAsync(owner, reacquire: false, TestToken));
        NotNull(await provider1.TryRenewAsync(owner, reacquire: false, TestToken));

        // the provider that never observed the lease
        NotNull(await provider2.TryRenewAsync(owner, reacquire: false, TestToken));

        var anotherOwner = Guid.NewGuid();
        Null(await provider2.TryRenewAsync(anotherOwner, reacquire: true, TestToken));
        Null(await provider2.ReleaseAsync(anotherOwner, TestToken));
    }

    [Fact]
    public static async Task RenewAndReleaseExpiredLease()
    {
        var ttl = TimeSpan.FromMilliseconds(200);
        using var provider = new TestLeaseProvider(ttl);
        var owner = Guid.NewGuid();

        NotNull(await provider.TryAcquireAsync(owner, TestToken));
        await Task.Delay(ttl + TimeSpan.FromMilliseconds(100), TestToken);

        Null(await provider.TryRenewAsync(owner, reacquire: false, TestToken));
        NotNull(await provider.TryRenewAsync(owner, reacquire: true, TestToken));

        await Task.Delay(ttl + TimeSpan.FromMilliseconds(100), TestToken);
        NotNull(await provider.ReleaseAsync(owner, TestToken));
        Null(await provider.ReleaseAsync(owner, TestToken));

        // released lease can be acquired immediately
        NotNull(await provider.TryAcquireAsync(Guid.NewGuid(), TestToken));
    }

    [Fact]
    public static async Task ReleaseSpecificVersion()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);
        var owner = Guid.NewGuid();

        var version = NotNull(await provider.TryAcquireAsync(owner, TestToken)).State.Version;
        Null(await provider.ReleaseAsync(owner, version + 1L, TestToken));
        Equal(version + 1L, await provider.ReleaseAsync(owner, version, TestToken));

        // the repeated request cannot release the lease acquired again by the same owner
        var reacquired = NotNull(await provider.TryAcquireAsync(owner, TestToken)).State.Version;
        Null(await provider.ReleaseAsync(owner, version, TestToken));
        Equal(owner, provider.Storage.State.OwnerId);
        Equal(reacquired + 1L, await provider.ReleaseAsync(owner, reacquired, TestToken));

        // the version doesn't relax the ownership check
        version = NotNull(await provider.TryAcquireAsync(owner, TestToken)).State.Version;
        Null(await provider.ReleaseAsync(Guid.NewGuid(), version, TestToken));
        await ThrowsAsync<ArgumentException>(provider.ReleaseAsync(Guid.Empty, version, TestToken).AsTask);
    }

    [Fact]
    public static async Task ReleaseSpecificVersionWithMetadata()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);
        var owner = Guid.NewGuid();

        var version = NotNull(await provider.TryAcquireAsync(owner, TestToken)).State.Version;
        Null(await provider.ReleaseAsync(owner, version - 1L, 42, Update, TestToken));
        NotEqual(42, provider.Storage.State.Metadata);
        NotNull(await provider.ReleaseAsync(owner, version, 42, Update, TestToken));
        Equal(42, provider.Storage.State.Metadata);

        static ValueTask<int> Update(int arg, int metadata, CancellationToken token) => ValueTask.FromResult(arg);
    }

    [Fact]
    public static async Task KeyedReleaseSpecificVersion()
    {
        using var provider = new TestKeyedLeaseProvider(DefaultTimeout);
        var owner = Guid.NewGuid();

        var version = NotNull(await provider.TryAcquireAsync("a", owner, TestToken)).State.Version;
        NotNull(await provider.ReleaseAsync("a", owner, version, TestToken));

        NotNull(await provider.TryAcquireAsync("a", owner, TestToken));
        Null(await provider.ReleaseAsync("a", owner, version, TestToken));
        NotNull(await provider.TryRenewAsync("a", owner, reacquire: false, TestToken));
        await ThrowsAsync<ArgumentNullException>(provider.ReleaseAsync(null, owner, version, TestToken).AsTask);
    }

    [Fact]
    public static async Task VersionContinuesFromStorageSequence()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);

        // the storage creates the lease with the version from the global sequence
        provider.Storage.State = new() { Version = 100L, CreatedAt = default, OwnerId = Guid.Empty, TimeToLive = DefaultTimeout };

        var owner = Guid.NewGuid();
        Equal(101L, NotNull(await provider.TryAcquireAsync(owner, TestToken)).State.Version);
        Equal(102L, NotNull(await provider.TryRenewAsync(owner, reacquire: false, TestToken)).State.Version);
        Equal(103L, await provider.ReleaseAsync(owner, TestToken));
    }

    [Fact]
    public static async Task RenewalStampKeepsVersion()
    {
        var storage = new LeaseStorage(DefaultTimeout, supportsRenewalStamp: true);
        using var provider = new TestLeaseProvider(DefaultTimeout, storage);
        var owner = Guid.NewGuid();

        var acquired = NotNull(await provider.TryAcquireAsync(owner, TestToken)).State;
        Equal(1L, acquired.Version);
        NotEqual(Guid.Empty, acquired.RenewalStamp);

        // renewal changes the stamp only, so the fencing token remains the same
        var renewed = NotNull(await provider.TryRenewAsync(owner, reacquire: false, TestToken)).State;
        Equal(1L, renewed.Version);
        NotEqual(acquired.RenewalStamp, renewed.RenewalStamp);
        Equal(renewed.RenewalStamp, storage.State.RenewalStamp);

        // acquisition always increments the version
        Equal(2L, NotNull(await provider.TryAcquireAsync(owner, TestToken)).State.Version);
        Equal(3L, await provider.ReleaseAsync(owner, TestToken));
        NotEqual(Guid.Empty, storage.State.RenewalStamp);
    }

    [Fact]
    public static async Task RenewalWithMetadataUpdateIncrementsVersion()
    {
        var storage = new LeaseStorage(DefaultTimeout, supportsRenewalStamp: true);
        using var provider = new TestLeaseProvider(DefaultTimeout, storage);
        var owner = Guid.NewGuid();

        Equal(1L, NotNull(await provider.TryAcquireAsync(owner, TestToken)).State.Version);

        // the metadata update is durable, so it increments the version even if the storage supports renewal stamps
        var renewed = NotNull(await provider.TryRenewAsync(owner, reacquire: false, 42, static (value, _, _) => ValueTask.FromResult(value), TestToken)).State;
        Equal(2L, renewed.Version);
        Equal(42, renewed.Metadata);
        Equal(renewed.Version, storage.State.Version);

        // renewal without the metadata update keeps the version
        Equal(2L, NotNull(await provider.TryRenewAsync(owner, reacquire: false, TestToken)).State.Version);
    }

    [Fact]
    public static async Task ForgetRestartsExpirationTracking()
    {
        var ttl = TimeSpan.FromMilliseconds(300);
        using var provider = new TestKeyedLeaseProvider(ttl);
        Guid owner1 = Guid.NewGuid(), owner2 = Guid.NewGuid();

        NotNull(await provider.TryAcquireAsync("a", owner1, TestToken));
        False(provider.Forget("b"));

        // the lease is expired from the perspective of the provider
        await Task.Delay(ttl + TimeSpan.FromMilliseconds(100), TestToken);

        // the tracking information is dropped, so the next observation restarts the expiration tracking
        True(provider.Forget("a"));
        Null(await provider.TryAcquireAsync("a", owner2, TestToken));
    }

    [Fact]
    public static async Task RenewalStampExtendsLease()
    {
        var ttl = TimeSpan.FromMilliseconds(500);
        var storage = new LeaseStorage(ttl, supportsRenewalStamp: true);
        using var provider1 = new TestLeaseProvider(ttl, storage);
        using var provider2 = new TestLeaseProvider(ttl, storage);
        Guid owner1 = Guid.NewGuid(), owner2 = Guid.NewGuid();

        NotNull(await provider1.TryAcquireAsync(owner1, TestToken));
        True(await provider2.ObserveAsync(TestToken));

        // the renewals keep the version, but the other provider must see them
        for (var i = 0; i < 5; i++)
        {
            await Task.Delay(ttl / 3, TestToken);
            Equal(1L, NotNull(await provider1.TryRenewAsync(owner1, reacquire: false, TestToken)).State.Version);
            True(await provider2.ObserveAsync(TestToken));
        }

        Null(await provider2.TryAcquireAsync(owner2, TestToken));

        // timer resolution is coarser than the monotonic clock used by the provider
        await Task.Delay(ttl + TimeSpan.FromMilliseconds(100), TestToken);
        Equal(2L, NotNull(await provider2.TryAcquireAsync(owner2, TestToken)).State.Version);
    }

    [Fact]
    public static async Task EmptyOwner()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);

        await ThrowsAsync<ArgumentException>(provider.TryAcquireAsync(Guid.Empty, TestToken).AsTask);
        await ThrowsAsync<ArgumentException>(provider.AcquireAsync(Guid.Empty, TestToken).AsTask);
        await ThrowsAsync<ArgumentException>(provider.TryRenewAsync(Guid.Empty, reacquire: true, TestToken).AsTask);
        await ThrowsAsync<ArgumentException>(provider.ReleaseAsync(Guid.Empty, TestToken).AsTask);
        await ThrowsAsync<ArgumentNullException>(provider.TryAcquireAsync<int>(Guid.NewGuid(), 0, null, TestToken).AsTask);
    }

    [Fact]
    public static async Task FightForLease()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);

        var acquisition1 = Task.Run(async () => await provider.TryAcquireAsync(Guid.NewGuid(), TestToken), TestToken);
        var acquisition2 = Task.Run(async () => await provider.TryAcquireAsync(Guid.NewGuid(), TestToken), TestToken);

        var tasks = await Task.WhenAll(acquisition1, acquisition2);

        True(tasks is [null, not null] or [not null, null]);
    }

    [Fact]
    public static async Task FightForLeaseUsingConsumer()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);
        await using var consumer1 = new TestLeaseConsumer(provider);
        await using var consumer2 = new TestLeaseConsumer(provider);

        var acquisition1 = Task.Run(async () => await consumer1.TryAcquireAsync(TestToken), TestToken);
        var acquisition2 = Task.Run(async () => await consumer2.TryAcquireAsync(TestToken), TestToken);

        var tasks = await Task.WhenAll(acquisition1, acquisition2);

        True(tasks is [false, true] or [true, false]);
    }

    [Fact]
    public static async Task ConsumerTokenState()
    {
        using var provider = new TestLeaseProvider(TimeSpan.FromMilliseconds(100));
        await using var consumer = new TestLeaseConsumer(provider);
        True(consumer.Token.IsCancellationRequested);
        True(consumer.Expiration.IsExpired);

        True(await consumer.TryAcquireAsync(TestToken));
        Equal(1L, consumer.Version);
        False(consumer.Token.IsCancellationRequested);
        False(consumer.Expiration.IsExpired);

        await consumer.Token.WaitAsync();
        await provider.UnsafeReleaseAsync(TestToken);

        False(await consumer.ReleaseAsync(TestToken));
    }

    [Fact]
    public static async Task ConsumerRenew()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);
        await using var consumer = new TestLeaseConsumer(provider) { ClockDriftBound = 1 };
        True(await consumer.TryAcquireAsync(TestToken));
        var expected = consumer.Token;

        True(await consumer.TryRenewAsync(TestToken));
        Equal(consumer.Token, expected);
    }

    [Fact]
    public static async Task AcquireUsingConsumer()
    {
        var pause = TimeSpan.FromMilliseconds(100);
        using var provider = new TestLeaseProvider(pause);
        await using var consumer = new TestLeaseConsumer(provider);
        True(await consumer.TryAcquireAsync(TestToken));
        await consumer.AcquireAsync(pause, Random.Shared, TestToken);
    }

    [Fact]
    public static async Task WorkerProtectedWithLease()
    {
        var pause = TimeSpan.FromMilliseconds(500);
        using var provider = new TestLeaseProvider(pause);
        await using var consumer = new TestLeaseConsumer(provider);
        True(await consumer.TryAcquireAsync(TestToken));

        var result = await InvokeAsThread(() => consumer.ExecuteAsync(Worker));
        Equal(42, result);

        static async Task<int> Worker(CancellationToken token)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1_000), token);
            return 42;
        }
    }

    [Fact]
    public static async Task WorkerLeaseExpired()
    {
        using var provider = new TestLeaseProvider(TimeSpan.FromMilliseconds(100));
        await using var consumer = new TestLeaseConsumer(provider);
        True(await consumer.TryAcquireAsync(TestToken));
        await provider.UnsafeReleaseAsync(TestToken);

        await ThrowsAsync<TimeoutException>(() => consumer.ExecuteAsync(Worker, TestToken));

        static async Task<int> Worker(CancellationToken token)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250_000), token);
            return 42;
        }
    }

    [Fact]
    public static async Task DisposeConcurrently()
    {
        Task task;
        CancellationToken token;
        using (var provider = new TestLeaseProvider(DefaultTimeout))
        {
            await provider.AcquireAsync(Guid.NewGuid(), TestToken);
            task = provider.AcquireAsync(Guid.NewGuid(), TestToken).AsTask();
            False(task.IsCompleted);
            token = provider.Token;
        }

        await ThrowsAnyAsync<ObjectDisposedException>(task);
        True(token.IsCancellationRequested);
    }

    [Fact]
    public static async Task AcquireWaitsForRemainingTime()
    {
        var ttl = TimeSpan.FromSeconds(3);
        using var provider = new TestLeaseProvider(ttl);
        await provider.AcquireAsync(Guid.NewGuid(), TestToken);
        await Task.Delay(TimeSpan.FromSeconds(2.5), TestToken);

        // the lease expires in ~0.5 sec, so the acquisition must not wait for the elapsed time (~2.5 sec)
        var ts = new Timestamp();
        await provider.AcquireAsync(Guid.NewGuid(), TestToken);
        True(ts.Elapsed < TimeSpan.FromSeconds(2));
    }

    [Fact]
    public static async Task AcquireWithCreationTimeInFuture()
    {
        var ttl = TimeSpan.FromMilliseconds(100);
        using var provider = new TestLeaseProvider(ttl);
        provider.Storage.State = new()
        {
            TimeToLive = ttl,
            Version = 1L,
            CreatedAt = DateTimeOffset.UtcNow + TimeSpan.FromHours(1), // clock skew
            OwnerId = Guid.NewGuid(),
        };

        // the expiration doesn't depend on the wall clock
        await provider.AcquireAsync(Guid.NewGuid(), TestToken).AsTask().WaitAsync(DefaultTimeout, TestToken);
    }

    [Fact]
    public static async Task NewProviderWaitsForUnreleasedLease()
    {
        var ttl = TimeSpan.FromSeconds(1);
        using var provider = new TestLeaseProvider(ttl);
        provider.Storage.State = new()
        {
            TimeToLive = ttl,
            Version = 1L,
            CreatedAt = DateTimeOffset.UtcNow - TimeSpan.FromHours(1), // expired according to the wall clock
            OwnerId = Guid.NewGuid(),
        };

        var owner = Guid.NewGuid();
        Null(await provider.TryAcquireAsync(owner, TestToken));

        // timer resolution is coarser than the monotonic clock used by the provider
        await Task.Delay(ttl + TimeSpan.FromMilliseconds(100), TestToken);
        NotNull(await provider.TryAcquireAsync(owner, TestToken));
    }

    [Fact]
    public static async Task ObservationAfterInstantiation()
    {
        var ttl = TimeSpan.FromSeconds(1);
        var abandoned = Guid.NewGuid();
        using var provider = new TestLeaseProvider(ttl);
        provider.Storage.State = new()
        {
            TimeToLive = ttl,
            Version = 1L,
            CreatedAt = DateTimeOffset.UtcNow,
            OwnerId = abandoned,
        };

        True(await provider.ObserveAsync(TestToken));

        // the lease is tracked since the observation, not since the first acquisition attempt
        await Task.Delay(ttl + TimeSpan.FromMilliseconds(100), TestToken);
        False(await provider.ObserveAsync(TestToken));

        var owner = Guid.NewGuid();
        NotNull(await provider.TryAcquireAsync(owner, TestToken));
        True(await provider.ObserveAsync(TestToken));

        NotNull(await provider.ReleaseAsync(owner, TestToken));
        False(await provider.ObserveAsync(TestToken));
    }

    [Fact]
    public static async Task ObserveEmptyStorage()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);
        False(await provider.ObserveAsync(TestToken));
    }

    [Fact]
    public static async Task ClockSkewBetweenProviders()
    {
        var ttl = TimeSpan.FromSeconds(2);
        using var provider1 = new TestLeaseProvider(ttl);
        using var provider2 = new TestLeaseProvider(ttl, provider1.Storage, new SkewedTimeProvider(TimeSpan.FromHours(1)));
        Guid owner1 = Guid.NewGuid(), owner2 = Guid.NewGuid();

        NotNull(await provider1.TryAcquireAsync(owner1, TestToken));

        // the wall clock of the second provider is ahead, but the lease is still owned
        Null(await provider2.TryAcquireAsync(owner2, TestToken));
        Null(await provider2.TryAcquireAsync(owner2, TestToken));

        // renewal resets the observation of the second provider
        await Task.Delay(ttl / 2, TestToken);
        NotNull(await provider1.TryRenewAsync(owner1, reacquire: false, TestToken));
        await Task.Delay(ttl / 2 + TimeSpan.FromMilliseconds(200), TestToken);
        Null(await provider2.TryAcquireAsync(owner2, TestToken));

        // released lease can be acquired immediately
        NotNull(await provider1.ReleaseAsync(owner1, TestToken));
        NotNull(await provider2.TryAcquireAsync(owner2, TestToken));
    }

    [Fact]
    public static async Task ProviderTakesOverAbandonedLease()
    {
        var ttl = TimeSpan.FromMilliseconds(500);
        using var provider1 = new TestLeaseProvider(ttl);
        using var provider2 = new TestLeaseProvider(ttl, provider1.Storage);
        Guid owner1 = Guid.NewGuid(), owner2 = Guid.NewGuid();

        NotNull(await provider1.TryAcquireAsync(owner1, TestToken));
        Null(await provider2.TryAcquireAsync(owner2, TestToken));

        await provider2.AcquireAsync(owner2, TestToken).AsTask().WaitAsync(DefaultTimeout, TestToken);
        Null(await provider1.TryAcquireAsync(owner1, TestToken));
        Null(await provider1.TryRenewAsync(owner1, reacquire: true, TestToken));
    }

    [Fact]
    public static async Task ExpirationIncludesUpdaterDuration()
    {
        var ttl = TimeSpan.FromSeconds(5);
        using var provider = new TestLeaseProvider(ttl);
        var result = NotNull(await provider.TryAcquireAsync(Guid.NewGuid(), 0, SlowUpdater, TestToken));

        True(result.Expiration.TryGetRemainingTime(out var reported));
        var actual = ttl - (DateTimeOffset.UtcNow - result.State.CreatedAt);
        True(reported <= actual + TimeSpan.FromMilliseconds(50), $"Reported: {reported}, actual: {actual}");

        static async ValueTask<int> SlowUpdater(int arg, int metadata, CancellationToken token)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), token);
            return metadata + 1;
        }
    }

    [Fact]
    public static async Task WorkerStartedLate()
    {
        using var provider = new TestLeaseProvider(TimeSpan.FromSeconds(2));
        await using var consumer = new TestLeaseConsumer(provider);
        True(await consumer.TryAcquireAsync(TestToken));

        // 70% of the lease is consumed, renewal must be scheduled using the remaining time
        await Task.Delay(TimeSpan.FromSeconds(1.4), TestToken);
        Equal(42, await consumer.ExecuteAsync(Worker, TestToken));

        static async Task<int> Worker(CancellationToken token)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), token);
            return 42;
        }
    }

    [Fact]
    public static async Task WorkerNotStartedWithoutLease()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);
        await using var consumer = new TestLeaseConsumer(provider);

        var started = false;
        await ThrowsAsync<TimeoutException>(() => consumer.ExecuteAsync(Worker, TestToken));
        False(started);

        Task<int> Worker(CancellationToken token)
        {
            started = true;
            return Task.FromResult(42);
        }
    }

    [Fact]
    public static async Task DisposeCancelsLeaseToken()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);
        var consumer = new TestLeaseConsumer(provider);
        True(await consumer.TryAcquireAsync(TestToken));

        var token = consumer.Token;
        False(token.IsCancellationRequested);

        await consumer.DisposeAsync();
        True(token.IsCancellationRequested);
        True(consumer.Token.IsCancellationRequested);
    }

    [Fact]
    public static async Task WorkerUpdatesMetadataWithContext()
    {
        var ttl = TimeSpan.FromMilliseconds(300);
        using var provider = new TestLeaseProvider(ttl, new LeaseStorage(ttl, supportsRenewalStamp: true));
        await using var consumer = new TestLeaseConsumer(provider);
        True(await consumer.TryAcquireAsync(TestToken));
        var initialVersion = consumer.Version;

        var result = await consumer.ExecuteAsync(Worker, TestToken);
        Equal(3, result);
        Equal(3, provider.Storage.State.Metadata);
        True(consumer.Version > initialVersion);

        async Task<int> Worker(LeaseConsumer.LeaseContext context, CancellationToken token)
        {
            for (var i = 1; i <= 3; i++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200), token);
                consumer.Metadata = i;
                await context.RenewAsync(token);
                Equal(i, provider.Storage.State.Metadata);
            }

            return provider.Storage.State.Metadata;
        }
    }

    [Fact]
    public static async Task WorkerRenewalQueuedDuringInFlightBackgroundRenewal()
    {
        var ttl = TimeSpan.FromMilliseconds(200);
        var backgroundStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowBackgroundFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var provider = new TestLeaseProvider(ttl, new LeaseStorage(ttl, supportsRenewalStamp: true));
        await using var consumer = new TestLeaseConsumer(provider)
        {
            OnRenewCoreAsync = async token =>
            {
                backgroundStarted.TrySetResult();
                await allowBackgroundFinish.Task.WaitAsync(token);
            },
        };

        True(await consumer.TryAcquireAsync(TestToken));
        Equal(42, await consumer.ExecuteAsync(Worker, TestToken));
        Equal(99, provider.Storage.State.Metadata);

        async Task<int> Worker(LeaseConsumer.LeaseContext context, CancellationToken token)
        {
            await backgroundStarted.Task.WaitAsync(token);

            consumer.Metadata = 99;
            var renewTask = context.RenewAsync(token).AsTask();
            await Task.Yield();
            False(renewTask.IsCompleted);

            allowBackgroundFinish.TrySetResult();
            await renewTask;
            Equal(99, provider.Storage.State.Metadata);
            return 42;
        }
    }

    [Fact]
    public static async Task WorkerRenewalDetectsLeaseLoss()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);
        await using var consumer = new TestLeaseConsumer(provider);
        True(await consumer.TryAcquireAsync(TestToken));

        await ThrowsAsync<TimeoutException>(() => consumer.ExecuteAsync(Worker, TestToken));

        async Task<int> Worker(LeaseConsumer.LeaseContext context, CancellationToken token)
        {
            await provider.UnsafeReleaseAsync(token);
            consumer.Metadata = 10;
            await ThrowsAnyAsync<OperationCanceledException>(() => context.RenewAsync(CancellationToken.None).AsTask());
            token.ThrowIfCancellationRequested();
            return 0;
        }
    }

    [Fact]
    public static async Task WorkerRenewalExceptionCancelsContext()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);
        await using var consumer = new TestLeaseConsumer(provider)
        {
            OnRenewCoreAsync = static _ => ValueTask.FromException(new InvalidOperationException("renewal failed")),
        };

        True(await consumer.TryAcquireAsync(TestToken));

        var ex = await ThrowsAsync<AggregateException>(() => consumer.ExecuteAsync(Worker, TestToken));
        Contains(ex.InnerExceptions, static e => e is InvalidOperationException);

        async Task<int> Worker(LeaseConsumer.LeaseContext context, CancellationToken token)
        {
            await context.RenewAsync(token);
            return 0;
        }
    }

    [Fact]
    public static async Task WorkerRenewalCallCancellationDoesNotAbortExecution()
    {
        using var provider = new TestLeaseProvider(TimeSpan.FromMilliseconds(300));
        await using var consumer = new TestLeaseConsumer(provider);
        True(await consumer.TryAcquireAsync(TestToken));

        Equal(55, await consumer.ExecuteAsync(Worker, TestToken));
        Equal(55, provider.Storage.State.Metadata);

        async Task<int> Worker(LeaseConsumer.LeaseContext context, CancellationToken token)
        {
            using var callCts = new CancellationTokenSource();
            await callCts.CancelAsync();

            var oce = await ThrowsAnyAsync<OperationCanceledException>(() =>
                context.RenewAsync(callCts.Token).AsTask());
            Equal(callCts.Token, oce.CancellationToken);

            consumer.Metadata = 55;
            await context.RenewAsync(token);
            return provider.Storage.State.Metadata;
        }
    }

    [Fact]
    public static async Task LeaseContextCanceledAfterExecutionCompletes()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);
        await using var consumer = new TestLeaseConsumer(provider);
        True(await consumer.TryAcquireAsync(TestToken));

        LeaseConsumer.LeaseContext capturedContext = null!;
        await consumer.ExecuteAsync((context, _) =>
        {
            capturedContext = context;
            return Task.FromResult(0);
        }, TestToken);

        await ThrowsAnyAsync<OperationCanceledException>(() => capturedContext.RenewAsync(TestToken).AsTask());
    }

    [Fact]
    public static async Task WorkerWithContextNotStartedWithoutLease()
    {
        using var provider = new TestLeaseProvider(DefaultTimeout);
        await using var consumer = new TestLeaseConsumer(provider);

        var started = false;
        await ThrowsAsync<TimeoutException>(() => consumer.ExecuteAsync(Worker, TestToken));
        False(started);

        Task<int> Worker(LeaseConsumer.LeaseContext context, CancellationToken token)
        {
            started = true;
            return Task.FromResult(42);
        }
    }

    [Fact]
    public static async Task ConcurrentWorkerRenewalThrowsInvalidOperationAndSupportsRetryAfterCancellation()
    {
        var ttl = TimeSpan.FromMilliseconds(200);
        var renewalCount = 0;
        var renewal1Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowRenewal1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renewal3Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowRenewal3 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var provider = new TestLeaseProvider(ttl, new LeaseStorage(ttl, supportsRenewalStamp: true));
        await using var consumer = new TestLeaseConsumer(provider)
        {
            OnRenewCoreAsync = async token =>
            {
                switch (Interlocked.Increment(ref renewalCount))
                {
                    case 1:
                        renewal1Entered.TrySetResult();
                        await allowRenewal1.Task.WaitAsync(token);
                        break;
                    case 3:
                        renewal3Entered.TrySetResult();
                        await allowRenewal3.Task.WaitAsync(token);
                        break;
                }
            },
        };

        True(await consumer.TryAcquireAsync(TestToken));
        Equal(77, await consumer.ExecuteAsync(Worker, TestToken));
        Equal(77, provider.Storage.State.Metadata);

        async Task<int> Worker(LeaseConsumer.LeaseContext context, CancellationToken token)
        {
            // Renewal #1 runs in the background and blocks; pending call rejects concurrent caller
            await renewal1Entered.Task.WaitAsync(token);

            using var pendingCancelCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            var pendingCall = context.RenewAsync(pendingCancelCts.Token).AsTask();
            await ThrowsAsync<InvalidOperationException>(() => context.RenewAsync(token).AsTask());

            // Cancel while still Pending, then retry immediately
            await pendingCancelCts.CancelAsync();
            await ThrowsAnyAsync<OperationCanceledException>(() => pendingCall);

            consumer.Metadata = 11;
            var retryAfterPendingCancel = context.RenewAsync(token).AsTask();
            allowRenewal1.TrySetResult();
            await retryAfterPendingCancel;
            Equal(11, provider.Storage.State.Metadata);

            // Trigger renewal #3 and cancel while Active, then retry
            using var activeCancelCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            var activeCall = context.RenewAsync(activeCancelCts.Token).AsTask();
            await renewal3Entered.Task.WaitAsync(token);

            await ThrowsAsync<InvalidOperationException>(() => context.RenewAsync(token).AsTask());
            await activeCancelCts.CancelAsync();
            await ThrowsAnyAsync<OperationCanceledException>(() => activeCall);

            consumer.Metadata = 77;
            allowRenewal3.TrySetResult();
            await context.RenewAsync(token);
            return provider.Storage.State.Metadata;
        }
    }

    [Fact]
    public static async Task WorkerUpdatesMetadataWithContextCustomTimeProvider()
    {
        var ttl = TimeSpan.FromMilliseconds(300);
        var timeProvider = new SkewedTimeProvider(TimeSpan.Zero);
        using var provider = new TestLeaseProvider(ttl, new LeaseStorage(ttl, supportsRenewalStamp: true), timeProvider);
        await using var consumer = new TestLeaseConsumer(provider, timeProvider);
        True(await consumer.TryAcquireAsync(TestToken));
        var initialVersion = consumer.Version;

        var result = await consumer.ExecuteAsync(Worker, TestToken);
        Equal(3, result);
        Equal(3, provider.Storage.State.Metadata);
        True(consumer.Version > initialVersion);

        async Task<int> Worker(LeaseConsumer.LeaseContext context, CancellationToken token)
        {
            for (var i = 1; i <= 3; i++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200), token);
                consumer.Metadata = i;
                await context.RenewAsync(token);
                Equal(i, provider.Storage.State.Metadata);
            }

            return provider.Storage.State.Metadata;
        }
    }

    [Fact]
    public static async Task KeyedLeasesAreIndependent()
    {
        using var provider = new TestKeyedLeaseProvider(DefaultTimeout);
        Guid owner1 = Guid.NewGuid(), owner2 = Guid.NewGuid();

        NotNull(await provider.TryAcquireAsync("a", owner1, TestToken));
        NotNull(await provider.TryAcquireAsync("b", owner2, TestToken));
        Null(await provider.TryAcquireAsync("a", owner2, TestToken));
        Null(await provider.TryRenewAsync("b", owner1, reacquire: true, TestToken));

        NotNull(await provider.ReleaseAsync("a", owner1, TestToken));
        NotNull(await provider.TryAcquireAsync("a", owner2, TestToken));
        NotNull(await provider.TryRenewAsync("b", owner2, reacquire: false, TestToken));
    }

    [Fact]
    public static async Task KeyedLeaseExpiration()
    {
        var ttl = TimeSpan.FromMilliseconds(200);
        using var provider1 = new TestKeyedLeaseProvider(ttl);
        using var provider2 = new TestKeyedLeaseProvider(ttl, provider1.Storages);
        Guid owner1 = Guid.NewGuid(), owner2 = Guid.NewGuid();

        NotNull(await provider1.TryAcquireAsync("a", owner1, TestToken));
        True(await provider2.ObserveAsync("a", TestToken));
        False(await provider2.ObserveAsync("b", TestToken));
        Null(await provider2.TryAcquireAsync("a", owner2, TestToken));

        // timer resolution is coarser than the monotonic clock used by the provider
        await Task.Delay(ttl + TimeSpan.FromMilliseconds(100), TestToken);
        False(await provider2.ObserveAsync("a", TestToken));
        NotNull(await provider2.TryAcquireAsync("a", owner2, TestToken));
        Null(await provider1.TryRenewAsync("a", owner1, reacquire: true, TestToken));
    }

    [Fact]
    public static async Task KeyedUnsafeRelease()
    {
        using var provider = new TestKeyedLeaseProvider(DefaultTimeout);
        Guid owner1 = Guid.NewGuid(), owner2 = Guid.NewGuid();

        Equal(1L, (await provider.AcquireAsync("a", owner1, TestToken)).State.Version);
        Equal(2L, await provider.UnsafeReleaseAsync("a", TestToken));

        // released lease can be acquired immediately
        Equal(3L, NotNull(await provider.TryAcquireAsync("a", owner2, TestToken)).State.Version);
        Equal(4L, await provider.UnsafeTryReleaseAsync("a", TestToken));
        Null(await provider.ReleaseAsync("a", owner2, TestToken));
    }

    [Fact]
    public static async Task KeyedDisposeCancelsAcquisition()
    {
        var provider = new TestKeyedLeaseProvider(DefaultTimeout);
        await provider.AcquireAsync("a", Guid.NewGuid(), TestToken);

        var acquisition = provider.AcquireAsync("a", Guid.NewGuid(), TestToken).AsTask();
        False(acquisition.IsCompleted);

        provider.Dispose();
        await ThrowsAsync<ObjectDisposedException>(() => acquisition);
    }

    [Fact]
    public static async Task KeyedInvalidArguments()
    {
        using var provider = new TestKeyedLeaseProvider(DefaultTimeout);

        await ThrowsAsync<ArgumentNullException>(provider.TryAcquireAsync(null, Guid.NewGuid(), TestToken).AsTask);
        await ThrowsAsync<ArgumentNullException>(provider.AcquireAsync(null, Guid.NewGuid(), TestToken).AsTask);
        await ThrowsAsync<ArgumentNullException>(provider.TryRenewAsync(null, Guid.NewGuid(), reacquire: true, TestToken).AsTask);
        await ThrowsAsync<ArgumentNullException>(provider.ReleaseAsync(null, Guid.NewGuid(), TestToken).AsTask);
        await ThrowsAsync<ArgumentNullException>(provider.UnsafeTryReleaseAsync(null, TestToken).AsTask);
        await ThrowsAsync<ArgumentNullException>(provider.UnsafeReleaseAsync(null, TestToken).AsTask);
        await ThrowsAsync<ArgumentNullException>(provider.ObserveAsync(null, TestToken).AsTask);
        await ThrowsAsync<ArgumentException>(provider.TryAcquireAsync("a", Guid.Empty, TestToken).AsTask);
        await ThrowsAsync<ArgumentNullException>(provider.TryAcquireAsync("a", Guid.NewGuid(), 0, null!, TestToken).AsTask);
    }

    [Fact]
    public static async Task AbsentLease()
    {
        using var provider = new ExplicitLeaseProvider(DefaultTimeout);
        var owner = Guid.NewGuid();

        Null(await provider.TryAcquireAsync("a", owner, TestToken));
        Null(await provider.TryRenewAsync("a", owner, reacquire: true, TestToken));
        Null(await provider.ReleaseAsync("a", owner, TestToken));
        Null(await provider.UnsafeTryReleaseAsync("a", TestToken));
        False(await provider.ObserveAsync("a", TestToken));
        await ThrowsAsync<InvalidOperationException>(provider.AcquireAsync("a", owner, TestToken).AsTask);
        await ThrowsAsync<InvalidOperationException>(provider.UnsafeReleaseAsync("a", TestToken).AsTask);

        // the created lease can be acquired, the deleted one cannot
        provider.Storages["a"] = new(DefaultTimeout, supportsRenewalStamp: true);
        NotNull(await provider.TryAcquireAsync("a", owner, TestToken));
        True(await provider.ObserveAsync("a", TestToken));

        True(provider.Storages.TryRemove("a", out _));
        False(await provider.ObserveAsync("a", TestToken));
        Null(await provider.TryRenewAsync("a", owner, reacquire: false, TestToken));
    }

    [Fact]
    public static async Task ReleaseKeepsObservationOfNextAcquisition()
    {
        var ttl = TimeSpan.FromMilliseconds(200);
        using var provider = new ExplicitLeaseProvider(ttl);
        provider.Storages["a"] = new(ttl, supportsRenewalStamp: true);
        Guid owner1 = Guid.NewGuid(), owner2 = Guid.NewGuid();

        NotNull(await provider.TryAcquireAsync("a", owner1, TestToken));

        // the lease is acquired by another owner before the release completes
        provider.OnReleased = async () => NotNull(await provider.TryAcquireAsync("a", owner2, TestToken));
        NotNull(await provider.ReleaseAsync("a", owner1, TestToken));

        // the expiration is tracked from the acquisition, so the lease expires after its time-to-live.
        // If the observation were dropped by the release, the next observation would restart the tracking
        await Task.Delay(ttl + TimeSpan.FromMilliseconds(100), TestToken);
        NotNull(await provider.TryAcquireAsync("a", Guid.NewGuid(), TestToken));
    }

    [Fact]
    public static async Task ForgetDeletedLease()
    {
        var ttl = TimeSpan.FromMilliseconds(200);
        using var provider = new ExplicitLeaseProvider(ttl);
        provider.Storages["a"] = new(ttl, supportsRenewalStamp: true);

        NotNull(await provider.TryAcquireAsync("a", Guid.NewGuid(), TestToken));
        False(await provider.ForgetAsync("a"));

        True(provider.Storages.TryRemove("a", out _));
        True(await provider.ForgetAsync("a"));
        False(await provider.ForgetAsync("a"));

        // the tracking information of the lease created again is kept
        provider.Storages["a"] = new(ttl, supportsRenewalStamp: true);
        NotNull(await provider.TryAcquireAsync("a", Guid.NewGuid(), TestToken));
        False(await provider.ForgetAsync("a"));

        await Task.Delay(ttl + TimeSpan.FromMilliseconds(100), TestToken);
        NotNull(await provider.TryAcquireAsync("a", Guid.NewGuid(), TestToken));
    }

    [Fact]
    public static async Task OperationContext()
    {
        using var provider = new ExplicitLeaseProvider(DefaultTimeout);
        provider.Storages["a"] = new(DefaultTimeout, supportsRenewalStamp: true);
        var owner = Guid.NewGuid();

        NotNull(await provider.TryAcquireAsync("a", owner, TestToken));
        Equal(new(LeaseOperationKind.Acquisition, true), provider.LastRead);
        Equal(new(LeaseOperationKind.Acquisition, false), provider.LastUpdate);

        // the renewal without the update keeps the version, and doesn't need the metadata
        NotNull(await provider.TryRenewAsync("a", owner, reacquire: false, TestToken));
        Equal(new(LeaseOperationKind.Renewal, false), provider.LastRead);
        Equal(new(LeaseOperationKind.Renewal, false), provider.LastUpdate);

        // the renewal with the update increments the version
        var version = provider.Storages["a"].State.Version;
        NotNull(await provider.TryRenewAsync("a", owner, reacquire: false, 42, static (arg, _, _) => ValueTask.FromResult(arg), TestToken));
        Equal(new(LeaseOperationKind.Renewal, true), provider.LastRead);
        Equal(new(LeaseOperationKind.Renewal, true), provider.LastUpdate);
        Equal(version + 1L, provider.Storages["a"].State.Version);
        Equal(42, provider.Storages["a"].State.Metadata);

        True(await provider.ObserveAsync("a", TestToken));
        Equal(new(LeaseOperationKind.Observation, false), provider.LastRead);

        NotNull(await provider.ReleaseAsync("a", owner, TestToken));
        Equal(new(LeaseOperationKind.Release, false), provider.LastRead);
        Equal(new(LeaseOperationKind.Release, false), provider.LastUpdate);
    }

    [Fact]
    public static async Task SynchronousCasFailureYieldsOnAcquire()
    {
        using var provider = new SynchronousContentionLeaseProvider(DefaultTimeout) { FailUpdate = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestToken);

        var acquireTask = provider.AcquireAsync(Guid.NewGuid(), cts.Token).AsTask();
        False(acquireTask.IsCompleted);

        await cts.CancelAsync();
        await ThrowsAnyAsync<OperationCanceledException>(() => acquireTask);
    }

    [Fact]
    public static async Task SynchronousCasFailureYieldsOnUnsafeRelease()
    {
        using var provider = new SynchronousContentionLeaseProvider(DefaultTimeout) { FailUpdate = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestToken);

        var releaseTask = provider.UnsafeReleaseAsync(cts.Token).AsTask();
        False(releaseTask.IsCompleted);

        await cts.CancelAsync();
        await ThrowsAnyAsync<OperationCanceledException>(() => releaseTask);
    }
}

file sealed class SkewedTimeProvider(TimeSpan offset) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + offset;
}

file sealed class LeaseStorage(TimeSpan ttl, bool supportsRenewalStamp = false)
{
    private readonly System.Threading.Lock syncRoot = new();

    // the storage creates the lease with the configured time-to-live
    private LeaseState<int> state = new()
    {
        Version = 0L,
        CreatedAt = default,
        OwnerId = Guid.Empty,
        TimeToLive = ttl,
        RenewalStamp = supportsRenewalStamp ? Guid.NewGuid() : Guid.Empty,
    };

    internal LeaseState<int> State
    {
        get
        {
            lock (syncRoot)
            {
                return state;
            }
        }

        set
        {
            lock (syncRoot)
            {
                state = value;
            }
        }
    }

    internal bool TryUpdate(in LeaseState<int> expected, in LeaseState<int> newState)
    {
        lock (syncRoot)
        {
            if (state.Version == expected.Version && state.RenewalStamp == expected.RenewalStamp)
            {
                Assert.Equal(supportsRenewalStamp, newState.RenewalStamp != Guid.Empty);
                state = newState;
                return true;
            }
        }

        return false;
    }
}

file sealed class TestLeaseProvider(TimeSpan ttl, LeaseStorage storage = null, TimeProvider provider = null) : LeaseProvider<int>(provider)
{
    internal LeaseStorage Storage { get; } = storage ?? new(ttl);

    internal CancellationToken Token => LifetimeToken;

    protected override async ValueTask<LeaseState<int>?> TryGetStateAsync<TOperation>(TOperation operation, CancellationToken token)
    {
        await Task.Yield();
        return Storage.State;
    }

    protected override async ValueTask<bool> TryUpdateStateAsync<TOperation>(LeaseState<int> expected, LeaseState<int> update,
        TOperation operation, CancellationToken token)
    {
        await Task.Yield();
        return Storage.TryUpdate(in expected, in update);
    }
}

file sealed class TestKeyedLeaseProvider(TimeSpan ttl, ConcurrentDictionary<string, LeaseStorage> storages = null) : LeaseProvider<string, int>
{
    internal new bool Forget(string leaseId) => base.Forget(leaseId);

    internal ConcurrentDictionary<string, LeaseStorage> Storages { get; } = storages ?? new();

    private LeaseStorage GetStorage(string leaseId) => Storages.GetOrAdd(leaseId, _ => new(ttl));

    protected override async ValueTask<LeaseState<int>?> TryGetStateAsync<TOperation>(string leaseId, TOperation operation,
        CancellationToken token)
    {
        await Task.Yield();
        return GetStorage(leaseId).State;
    }

    protected override async ValueTask<bool> TryUpdateStateAsync<TOperation>(string leaseId, LeaseState<int> expected,
        LeaseState<int> update, TOperation operation, CancellationToken token)
    {
        await Task.Yield();
        return GetStorage(leaseId).TryUpdate(in expected, in update);
    }
}

file readonly record struct RecordedOperation(LeaseOperationKind Kind, bool IncludesMetadata);

// The lease must be created explicitly
file sealed class ExplicitLeaseProvider(TimeSpan ttl) : LeaseProvider<string, int>
{
    internal ConcurrentDictionary<string, LeaseStorage> Storages { get; } = new();

    internal RecordedOperation LastRead { get; private set; }

    internal RecordedOperation LastUpdate { get; private set; }

    // Called after the release is saved, but before the provider completes the release
    internal Func<ValueTask> OnReleased { get; set; }

    internal ValueTask<bool> ForgetAsync(string leaseId) => ForgetAsync(leaseId, TestContext.Current.CancellationToken);

    protected override async ValueTask<LeaseState<int>?> TryGetStateAsync<TOperation>(string leaseId, TOperation operation,
        CancellationToken token)
    {
        await Task.Yield();
        LastRead = new(TOperation.Kind, operation.IncludesMetadata);
        return Storages.TryGetValue(leaseId, out var storage) ? storage.State : null;
    }

    protected override async ValueTask<bool> TryUpdateStateAsync<TOperation>(string leaseId, LeaseState<int> expected,
        LeaseState<int> update, TOperation operation, CancellationToken token)
    {
        await Task.Yield();
        LastUpdate = new(TOperation.Kind, operation.IncludesMetadata);
        Assert.Equal(ttl, update.TimeToLive);
        if (!Storages.TryGetValue(leaseId, out var storage) || !storage.TryUpdate(in expected, in update))
            return false;

        if (TOperation.Kind is LeaseOperationKind.Release && OnReleased is { } callback)
        {
            OnReleased = null;
            await callback();
        }

        return true;
    }
}

file sealed class TestLeaseConsumer(TestLeaseProvider provider, TimeProvider timeProvider = null) : LeaseConsumer(timeProvider)
{
    private readonly Guid owner = Guid.NewGuid();
    private readonly System.Threading.Lock syncRoot = new();
    private int pendingMetadata;
    private bool hasPendingMetadata;

    internal int Metadata
    {
        set
        {
            lock (syncRoot)
            {
                pendingMetadata = value;
                hasPendingMetadata = true;
            }
        }
    }

    internal Func<CancellationToken, ValueTask> OnRenewCoreAsync { get; init; }

    protected override async ValueTask<AcquisitionResult?> TryAcquireCoreAsync(CancellationToken token = default)
    {
        return await provider.TryAcquireAsync(owner, token) is { } result
            ? new AcquisitionResult { Version = result.State.Version, TimeToLive = result.Expiration.Value }
            : null;
    }

    protected override async ValueTask<AcquisitionResult?> TryRenewCoreAsync(CancellationToken token)
    {
        if (OnRenewCoreAsync is { } hook)
            await hook(token);

        int metadata;
        bool updateMetadata;
        lock (syncRoot)
        {
            updateMetadata = hasPendingMetadata;
            metadata = pendingMetadata;
            hasPendingMetadata = false;
        }

        var renewal = updateMetadata
            ? await provider.TryRenewAsync(owner, reacquire: false, metadata, static (m, _, _) => ValueTask.FromResult(m), token)
            : await provider.TryRenewAsync(owner, reacquire: false, token);

        return renewal is { } result
            ? new AcquisitionResult { Version = result.State.Version, TimeToLive = result.Expiration.Value }
            : null;
    }

    protected override ValueTask<long?> ReleaseCoreAsync(CancellationToken token)
        => provider.ReleaseAsync(owner, Version, token);

    protected override ValueTask DisposeAsyncCore()
    {
        provider.Dispose();
        return base.DisposeAsyncCore();
    }
}

file sealed class SynchronousContentionLeaseProvider(TimeSpan ttl) : LeaseProvider<int>
{
    private readonly LeaseStorage storage = new(ttl);

    internal volatile bool FailUpdate;

    protected override ValueTask<LeaseState<int>?> TryGetStateAsync<TOperation>(TOperation operation, CancellationToken token)
        => ValueTask.FromResult<LeaseState<int>?>(storage.State);

    protected override ValueTask<bool> TryUpdateStateAsync<TOperation>(LeaseState<int> expected, LeaseState<int> update,
        TOperation operation, CancellationToken token)
        => ValueTask.FromResult(!FailUpdate && storage.TryUpdate(in expected, in update));
}