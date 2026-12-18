using System.Diagnostics;
using System.Net;
using System.Runtime;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNext.Net.Cluster.Consensus.Raft;

using Collections.Specialized;
using Diagnostics;
using Extensions;
using IO;
using IO.Log;
using Replication;
using Threading;
using Threading.Tasks;

/// <summary>
/// Represents transport-independent implementation of Raft protocol.
/// </summary>
/// <typeparam name="TMember">The type implementing communication details with remote nodes.</typeparam>
public abstract partial class RaftCluster<TMember> : Disposable, IUnresponsiveClusterMemberRemovalSupport, IStandbyModeSupport, IRaftStateMachine<TMember>, IAsyncDisposable
    where TMember : class, IRaftClusterMember, IDisposable
{
    private readonly bool standbyNode;
    private readonly ElectionTimeout electionTimeoutProvider;
    private readonly CancellationTokenSource transitionCancellation;
    private readonly Random random;
    private readonly AsyncExclusiveLock transitionLock; // used to synchronize state transitions
    private readonly TagList measurementTags;
    private readonly CancellationTokenMultiplexer cancellationTokens;

    private TaskCompletionSource readinessProbe;
    private RaftState<TMember> state;
    private TaskCompletionSource<TMember> electionEvent;
    private TaskCompletionSource<LeaderState<TMember>> leadershipEvent;
    private InvocationList<Action<RaftCluster<TMember>, TMember?>> leaderChangedHandlers;
    private InvocationList<Action<RaftCluster<TMember>, TMember>> replicationHandlers;
    private volatile int electionTimeout;
    private Timestamp lastUpdated; // volatile

    /// <summary>
    /// Initializes a new cluster manager for the local node.
    /// </summary>
    /// <param name="config">The configuration of the local node.</param>
    [Obsolete("Use init-only properties directly.")]
    protected RaftCluster(IClusterMemberConfiguration config)
        : this(config, default)
    {
    }

    /// <summary>
    /// Initializes a new cluster manager for the local node.
    /// </summary>
    /// <param name="config">The configuration of the local node.</param>
    /// <param name="measurementTags">A tags to be attached to each performance measurement.</param>
    [Obsolete("Use init-only properties directly.")]
    protected RaftCluster(IClusterMemberConfiguration config, in TagList measurementTags)
        : this(measurementTags)
    {
        ArgumentNullException.ThrowIfNull(config);
        
        ElectionTimeoutBoundaries = config.ElectionTimeout;
        MaxReplicationLag = config.MaxReplicationLag;
        IsLeaderLeaseEnabled = config.IsLeaderLeaseEnabled;
        AggressiveLeaderStickiness = config.AggressiveLeaderStickiness;
        ClockDriftBound = config.ClockDriftBound;
        Standby = config.Standby;
        HeartbeatThreshold = config.HeartbeatThreshold;
    }

    /// <summary>
    /// Initializes a new cluster manager for the local node.
    /// </summary>
    /// <param name="measurementTags">A tags to be attached to each performance measurement.</param>
    [CLSCompliant(false)]
    protected RaftCluster(in TagList measurementTags)
    {
        random = new();
        ElectionTimeoutBoundaries = Raft.ElectionTimeout.Recommended;
        members = IMemberList.Empty;
        transitionLock = new LockTypes.TransitionLock { MeasurementTags = measurementTags };
        membershipLock = new LockTypes.MembershipLock { MeasurementTags = measurementTags };
        transitionCancellation = new();
        LifecycleToken = transitionCancellation.Token;
        readinessProbe = new(TaskCreationOptions.RunContinuationsAsynchronously);
        electionEvent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        leadershipEvent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        state = new UnstartedState(this);
        this.measurementTags = measurementTags;
        cancellationTokens = new() { MaximumRetained = Environment.ProcessorCount * 2 };
    }

    /// <summary>
    /// Initializes a new cluster manager for the local node.
    /// </summary>
    protected RaftCluster()
        : this(default(TagList))
    {
    }

    /// <summary>
    /// Gets a value representing the maximum number of replication steps allowed for the follower to be behind the leader.
    /// </summary>
    public int MaxReplicationLag
    {
        get;
        init => field = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    } = 16;

    /// <summary>
    /// Gets or sets a value indicating that the lease-based linearizable read is enabled on the leader node.
    /// </summary>
    public bool IsLeaderLeaseEnabled { get; init; }

    /// <summary>
    /// Gets or sets a value indicating that the GC is turned into <see cref="GCLatencyMode.SustainedLowLatency"/> mode
    /// during the replication caused by the heartbeat timeout.
    /// </summary>
    public bool SuppressGcDuringReplication
    {
        get;
        init;
    }

    /// <summary>
    /// Gets or sets a value indicating that the follower node should not try to upgrade
    /// to the candidate state if the leader is reachable via the network.
    /// </summary>
    public bool AggressiveLeaderStickiness
    {
        get;
        init;
    }

    /// <summary>
    /// Gets or sets threshold of the heartbeat timeout.
    /// </summary>
    /// <remarks>
    /// The threshold should be in range (0, 1). The heartbeat timeout is computed as
    /// <see cref="Raft.ElectionTimeout.LowerValue"/> timeout multiplied by threshold. The default is 0.5.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Attempts to set invalid value.</exception>
    public double HeartbeatThreshold
    {
        get;
        init => field = value is > 0D and < 1D ? value : throw new ArgumentOutOfRangeException(nameof(value));
    } = 0.5D;

    /// <summary>
    /// Gets or sets lower/upper election timeout.
    /// </summary>
    public ElectionTimeout ElectionTimeoutBoundaries
    {
        get => electionTimeoutProvider;
        init
        {
            electionTimeoutProvider = value;
            electionTimeout = value.RandomTimeout(random);
        }
    }

    /// <summary>
    /// A bound on clock drift across servers.
    /// </summary>
    /// <remarks>
    /// Over a given time period, no server’s clock increases more than this bound times any other.
    /// </remarks>
    public double ClockDriftBound
    {
        get;
        init => field = double.IsFinite(value) && value >= 1D ? value : throw new ArgumentOutOfRangeException(nameof(value));
    } = 1D;

    /// <summary>
    /// Combines multiple cancellation tokens.
    /// </summary>
    /// <param name="tokens">The tokens to be combined.</param>
    /// <returns>The lifetime of the combined token.</returns>
    protected CancellationTokenMultiplexer.Scope CombineTokens(params ReadOnlySpan<CancellationToken> tokens)
        => cancellationTokens.Combine(tokens);

    /// <summary>
    /// Gets or sets failure detector to be used by the leader node to detect and remove unresponsive followers.
    /// </summary>
    public Func<TimeSpan, TMember, IFailureDetector>? FailureDetectorFactory
    {
        get;
        init;
    }

    /// <inheritdoc/>
    Func<TimeSpan, IRaftClusterMember, IFailureDetector>? IUnresponsiveClusterMemberRemovalSupport.FailureDetectorFactory
    {
        init => FailureDetectorFactory = value;
    }

    /// <summary>
    /// Gets the comparer for <see cref="EndPoint"/> type.
    /// </summary>
    protected virtual IEqualityComparer<EndPoint> EndPointComparer => EqualityComparer<EndPoint>.Default;

    /// <summary>
    /// Gets logger used by this object.
    /// </summary>
    [CLSCompliant(false)]
    protected virtual ILogger Logger => NullLogger.Instance;

    /// <inheritdoc />
    ILogger IRaftStateMachine.Logger => Logger;

    /// <inheritdoc />
    void IRaftStateMachine.UpdateLeaderStickiness(Timestamp refreshedAt)
        => Timestamp.VolatileWrite(ref lastUpdated, refreshedAt);

    /// <inheritdoc />
    ref readonly TagList IRaftStateMachine.MeasurementTags => ref measurementTags;

    /// <summary>
    /// Gets election timeout used by the local member.
    /// </summary>
    public TimeSpan ElectionTimeout => TimeSpan.FromMilliseconds(electionTimeout);

    /// <summary>
    /// Represents a task indicating that the current node is ready to serve requests.
    /// </summary>
    public Task Readiness => Volatile.Read(in readinessProbe).Task;

    /// <summary>
    /// Gets heartbeat timeout.
    /// </summary>
    protected TimeSpan HeartbeatTimeout => TimeSpan.FromMilliseconds(electionTimeoutProvider.LowerValue * HeartbeatThreshold);

    private TimeSpan LeaderLeaseDuration => TimeSpan.FromMilliseconds(electionTimeoutProvider.LowerValue / ClockDriftBound);

    /// <inheritdoc cref="IRaftCluster.TryGetLeaseToken(in LeadershipTicket, out CancellationToken)"/>
    public bool TryGetLeaseToken(in LeadershipTicket ticket, out CancellationToken token)
    {
        if (ConfirmedLeaderState is { } leaderState
            && IsValid(leaderState, in ticket))
            return leaderState.TryGetLeaseToken(out token);

        token = new(canceled: true);
        return false;
    }

    /// <inheritdoc/>
    public LeadershipTicket? GetLeadershipTicket(out CancellationToken token)
    {
        LeadershipTicket? ticket;
        if (ConfirmedLeaderState is { } leaderState)
        {
            token = leaderState.Token;
            ticket = new(leaderState.Term, leaderState.Stamp);
        }
        else
        {
            token = new(canceled: true);
            ticket = null;
        }

        return ticket;
    }

    /// <inheritdoc cref="IRaftCluster.ConsensusToken"/>
    public CancellationToken ConsensusToken => Volatile.Read(in state) switch
    {
        ConsensusState<TMember> consensusState => consensusState.Token,
        ZombieState zombieState => throw zombieState.CreateException(),
        _ => new(canceled: true),
    };

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private LeaderState<TMember>? ConfirmedLeaderState => Volatile.Read(in state) switch
    {
        LeaderState<TMember> leaderState when AuditTrail.LastCommittedEntryIndex >= leaderState.WriteBarrier => leaderState,
        ZombieState zombieState => throw zombieState.CreateException(),
        _ => null,
    };

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private LeaderState<TMember> LeaderStateOrException
        => Volatile.Read(in state) as LeaderState<TMember> ?? throw new NotLeaderException();

    /// <summary>
    /// Associates audit trail with the current instance.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public required IPersistentState AuditTrail
    {
        get;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// Gets token that can be used for all internal asynchronous operations.
    /// </summary>
    protected CancellationToken LifecycleToken { get; } // cached to avoid ObjectDisposedException that may be caused by CTS.Token

    /// <summary>
    /// Gets members of Raft-based cluster.
    /// </summary>
    /// <returns>A collection of cluster member.</returns>
    public IReadOnlyCollection<TMember> Members => members.Values;

    /// <inheritdoc />
    IReadOnlyCollection<IRaftClusterMember> IRaftCluster.Members => Members;

    /// <summary>
    /// An event raised when leader has been changed.
    /// </summary>
    public event Action<RaftCluster<TMember>, TMember?> LeaderChanged
    {
        add => leaderChangedHandlers += value;
        remove => leaderChangedHandlers -= value;
    }

    /// <inheritdoc />
    event Action<ICluster, IClusterMember?> ICluster.LeaderChanged
    {
        add => leaderChangedHandlers += value;
        remove => leaderChangedHandlers -= value;
    }

    /// <summary>
    /// Represents an event raised when the local node completes its replication with another
    /// node.
    /// </summary>
    public event Action<RaftCluster<TMember>, TMember> ReplicationCompleted
    {
        add => replicationHandlers += value;
        remove => replicationHandlers -= value;
    }

    /// <inheritdoc />
    event Action<IReplicationCluster, IClusterMember> IReplicationCluster.ReplicationCompleted
    {
        add => replicationHandlers += value;
        remove => replicationHandlers -= value;
    }

    /// <inheritdoc/>
    IClusterMember? ICluster.Leader => Leader;

    /// <summary>
    /// Gets leader of the cluster.
    /// </summary>
    public TMember? Leader
    {
        get => Volatile.Read(in electionEvent).Task is { IsCompletedSuccessfully: true } task ? task.Result : null;
        private set
        {
            var electionEventCopy = electionEvent;
            bool raiseEventHandlers;

            switch (electionEventCopy.Task.IsCompleted, value is null)
            {
                case (true, true):
                    TaskCompletionSource<TMember> newEvent = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    raiseEventHandlers = ReferenceEquals(Interlocked.CompareExchange(ref electionEvent, newEvent, electionEventCopy), electionEventCopy);
                    break;
                case (false, false):
                    Debug.Assert(value is not null);
                    raiseEventHandlers = electionEventCopy.TrySetResult(value);
                    break;
                case (true, false) when !ReferenceEquals(electionEventCopy.Task.Result, value):
                    Debug.Assert(value is not null);
                    newEvent = new();
                    newEvent.SetResult(value);
                    raiseEventHandlers = ReferenceEquals(Interlocked.CompareExchange(ref electionEvent, newEvent, electionEventCopy), electionEventCopy);
                    break;
                default:
                    raiseEventHandlers = false;
                    break;
            }

            if (raiseEventHandlers)
                leaderChangedHandlers.Invoke(this, value);
        }
    }

    /// <inheritdoc cref="ICluster.WaitForLeaderAsync(TimeSpan, CancellationToken)"/>
    public Task<TMember> WaitForLeaderAsync(TimeSpan timeout, CancellationToken token = default)
        => electionEvent.Task.WaitAsync(timeout, token);

    /// <inheritdoc />
    ValueTask<IClusterMember> ICluster.WaitForLeaderAsync(TimeSpan timeout, CancellationToken token)
        => new(WaitForLeaderAsync(timeout, token).Convert<TMember, IClusterMember>());

    /// <inheritdoc cref="IRaftCluster.WaitForLeadershipAsync(CancellationToken)"/>
    public async Task<CancellationToken> WaitForLeadershipAsync(CancellationToken token = default)
    {
        var leaderState = await Volatile.Read(in leadershipEvent).Task.WaitAsync(token).ConfigureAwait(false);

        // The write barrier is passed, it's safe to inform the API clients about a new leader.
        // If we inform the client before the barrier, we could have duplicate writes, which is not acceptable:
        // We have two nodes A and B. A is a leader. Client performs write to A. Node A replicates the uncommitted
        // write to B, and gets the successful response from it. Now A can mark the write as committed. But it's committed
        // locally. Now election is triggered, and B becomes a new leader. The client didn't receive ACK. The client
        // reads the value from B. On B, its write is not yet committed, but the node is already elected as a leader.
        // Thus, the client performs duplicate write. The client should not see B as a leader while it's not committed no-op
        // log entry as write barrier.
        await AuditTrail.WaitForApplyAsync(leaderState.WriteBarrier, token).ConfigureAwait(false);
        return leaderState.Token;
    }

    /// <inheritdoc cref="IRaftCluster.EnsureLeadershipAsync"/>
    public ValueTask EnsureLeadershipAsync(LeadershipTicket ticket, CancellationToken token = default)
        => Volatile.Read(in state) is LeaderState<TMember> leaderState && leaderState.Term == ticket.Term
            ? leaderState.WaitForRoundAsync(ticket.Stamp, token) // the leader is elected once per term, so it's the same state
            : ValueTask.FromException(new NotLeaderException());

    /// <inheritdoc cref="IRaftCluster.ForceReplicationAsync(LeadershipTicket, CancellationToken)"/>
    public ValueTask ForceReplicationAsync(LeadershipTicket ticket, CancellationToken token = default)
        => Volatile.Read(in state) is LeaderState<TMember> leaderState && IsValid(leaderState, in ticket)
            ? leaderState.ForceReplicationAsync(token) // the leader is elected once per term, so it's the same state
            : ValueTask.FromException(new NotLeaderException());

    private ValueTask FreezeAsync()
    {
        Debug.Assert(transitionLock.IsLockHeld);

        if (readinessProbe.Task.IsCompletedSuccessfully)
        {
            readinessProbe = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        // local member is removed, but can be added later, so the state is resumable
        return MoveToStandbyState();
    }

    private ValueTask UnfreezeAsync()
    {
        ValueTask result;

        // ensure that local member has been received
        if (readinessProbe.Task.IsCompleted)
        {
            result = ValueTask.CompletedTask;
        }
        else if (standbyNode)
        {
            readinessProbe.TrySetResult();
            result = new(readinessProbe.Task);
        }
        else
        {
            result = UnfreezeCoreAsync();
        }

        return result;

        async ValueTask UnfreezeCoreAsync()
        {
            var newState = new FollowerState<TMember>(this) { ConsensusReached = true };
            await UpdateStateAsync(newState).ConfigureAwait(false);
            newState.StartServing(ElectionTimeout);
            readinessProbe.TrySetResult();
        }
    }

    /// <summary>
    /// Starts serving local member.
    /// </summary>
    /// <param name="token">The token that can be used to cancel the initialization process.</param>
    /// <returns>The task representing asynchronous execution of the method.</returns>
    /// <seealso cref="StartFollowing"/>
    public virtual async Task StartAsync(CancellationToken token = default)
    {
        await AuditTrail.InitializeAsync(token).ConfigureAwait(false);
        InitializeState();
    }

    private void InitializeState()
    {
        if (members.LocalMember is not { } member)
        {
            // Local member is not known. Start in frozen state and wait when the current node will be added to the cluster
            state = new StandbyState<TMember>(this) { ConsensusTimeout = LeaderLeaseDuration };
            Logger.StartedAsFrozen();
        }
        else if (standbyNode)
        {
            // Local member is known, but it's configured as stand-by node
            state = new StandbyState<TMember>(this) { ConsensusTimeout = LeaderLeaseDuration };
            readinessProbe.TrySetResult();
        }
        else if (members.Count is 1)
        {
            // Local member is the only member in the membership list. Start it as a leader
            var newState = NewLeaderState(AuditTrail.Term, AuditTrail.LastEntryIndex);
            Logger.TransitionToLeaderStateStarted(newState.Term);
            Leader = member;
            leadershipEvent.TrySetResult(newState);
            state = newState;

            readinessProbe.TrySetResult();
            Logger.TransitionToLeaderStateCompleted(newState.Term);
        }
        else
        {
            // Local member is known. Turn readiness probe into signaled state and start serving the messages from the cluster
            state = new FollowerState<TMember>(this);
            readinessProbe.TrySetResult();
            Logger.StartedAsFollower(member.EndPoint);
        }
    }

    private LeaderState<TMember> NewLeaderState(long leaderTerm, long writeBarrier) => new(this, MaxReplicationLag)
    {
        MaxLease = LeaderLeaseDuration,
        Term = leaderTerm,
        FailureDetectorFactory = FailureDetectorFactory,
        WriteBarrier = writeBarrier,
        IsLeaseEnabled = IsLeaderLeaseEnabled,
        SuppressGcDuringReplication = SuppressGcDuringReplication,
    };

    /// <summary>
    /// Starts Follower timer.
    /// </summary>
    protected void StartFollowing()
    {
        switch (Volatile.Read(in state))
        {
            case FollowerState<TMember> followerState:
                followerState.StartServing(ElectionTimeout);
                break;
            case LeaderState<TMember> leaderState when members is { Count: 1, LocalMember: { } leaderNode }:
                leaderState.StartLeading(leaderNode, HeartbeatTimeout);
                break;
        }
    }

    /// <inheritdoc cref="IStandbyModeSupport.RevertToNormalModeAsync(CancellationToken)"/>
    public async ValueTask<bool> RevertToNormalModeAsync(CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        if (members.LocalMember is not null && Volatile.Read(in state) is StandbyState<TMember> { Resumable: true } standbyState)
        {
            var tokenSource = CombineTokens(token, LifecycleToken);
            var lockTaken = false;
            try
            {
                await transitionLock.AcquireAsync(tokenSource.Token).ConfigureAwait(false);
                lockTaken = true;

                // ensure that we're trying to update the same state
                if (members.LocalMember is not null && ReferenceEquals(state, standbyState))
                {
                    var newState = new FollowerState<TMember>(this)
                    {
                        ConsensusReached = standbyState is { Token.IsCancellationRequested: false }
                    };
                    await UpdateStateAsync(newState).ConfigureAwait(false);
                    newState.StartServing(ElectionTimeout);
                    return true;
                }
            }
            catch (OperationCanceledException e) when (tokenSource.Token == e.CancellationToken)
            {
                throw new OperationCanceledException(e.Message, e, tokenSource.CancellationOrigin);
            }
            finally
            {
                if (lockTaken)
                    transitionLock.Release();

                await tokenSource.DisposeAsync().ConfigureAwait(false);
            }
        }

        return false;
    }

    /// <inheritdoc cref="IStandbyModeSupport.EnableStandbyModeAsync(CancellationToken)"/>
    public async ValueTask<bool> EnableStandbyModeAsync(CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        RaftState<TMember> currentState;
        if ((currentState = Volatile.Read(in state)) is not StandbyState<TMember> and not ZombieState)
        {
            var tokenSource = CombineTokens(token, LifecycleToken);
            var lockTaken = false;
            try
            {
                await transitionLock.AcquireAsync(tokenSource.Token).ConfigureAwait(false);
                lockTaken = true;

                // ensure that we're trying to update the same state
                if (ReferenceEquals(state, currentState))
                {
                    await UpdateStateAsync(new StandbyState<TMember>(this) { ConsensusTimeout = LeaderLeaseDuration }).ConfigureAwait(false);
                    return true;
                }
            }
            catch (OperationCanceledException e) when (tokenSource.Token == e.CancellationToken)
            {
                throw new OperationCanceledException(e.Message, e, tokenSource.CancellationOrigin);
            }
            finally
            {
                if (lockTaken)
                    transitionLock.Release();
                
                await tokenSource.DisposeAsync().ConfigureAwait(false);
            }
        }

        return false;
    }

    /// <inheritdoc cref="IStandbyModeSupport.Standby"/>
    public bool Standby
    {
        get => Volatile.Read(in state) is StandbyState<TMember>;
        init => standbyNode = value;
    }

    private ValueTask UpdateStateAsync(RaftState<TMember> newState)
    {
        Debug.Assert(transitionLock.IsLockHeld);
        
        if (leadershipEvent is { Task.IsCompletedSuccessfully: true } leadershipEventCopy)
        {
            Interlocked.CompareExchange(ref leadershipEvent, new(TaskCreationOptions.RunContinuationsAsynchronously), leadershipEventCopy);
        }

        return Interlocked.Exchange(ref state, newState).DisposeAsync();
    }

    /// <summary>
    /// Stops serving local member.
    /// </summary>
    /// <param name="token">The token that can be used to cancel shutdown process.</param>
    /// <returns>The task representing asynchronous execution of the method.</returns>
    public virtual Task StopAsync(CancellationToken token = default)
    {
        return LifecycleToken.IsCancellationRequested ? Task.CompletedTask : StopAsync();

        async Task StopAsync()
        {
            transitionCancellation.Cancel(false);
            var lockTaken = false;
            try
            {
                await transitionLock.AcquireAsync(token).ConfigureAwait(false);
                lockTaken = true;

                await MoveToStandbyState(resumable: false).ConfigureAwait(false);
                LocalMemberGone();
            }
            finally
            {
                if (lockTaken)
                    transitionLock.Release();
            }
        }

        void LocalMemberGone()
        {
            if (members.LocalMember is { } localMember)
                OnMemberRemoved(localMember);
        }
    }

    private ValueTask StepDownAsync(long newTerm, bool consensusReached)
        => newTerm > AuditTrail.Term ? UpdateTermAndStepDownAsync(newTerm, consensusReached) : StepDownAsync(consensusReached);

    private async ValueTask UpdateTermAndStepDownAsync(long newTerm, bool consensusReached)
    {
        await AuditTrail.UpdateTermAsync(newTerm, resetLastVote: true, LifecycleToken).ConfigureAwait(false);
        await StepDownAsync(consensusReached).ConfigureAwait(false);
    }

    private async ValueTask StepDownAsync(bool consensusReached)
    {
        Debug.Assert(transitionLock.IsLockHeld);
        
        Logger.DowngradingToFollowerState(AuditTrail.Term);
        switch (state)
        {
            case RefreshableState<TMember> followerOrStandbyState:
                followerOrStandbyState.Refresh();
                break;
            case LeaderState<TMember> or CandidateState<TMember>:
                var newState = new FollowerState<TMember>(this) { ConsensusReached = consensusReached };
                await UpdateStateAsync(newState).ConfigureAwait(false);
                newState.StartServing(ElectionTimeout);
                break;
        }

        Logger.DowngradedToFollowerState(AuditTrail.Term);
    }

    /// <summary>
    /// Installs the cluster configuration.
    /// </summary>
    /// <param name="senderTerm">Term value provided by the message sender.</param>
    /// <param name="configuration">The configuration to install.</param>
    /// <param name="configurationVersion">The configuration version.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <typeparam name="TConfiguration">The type of the configuration.</typeparam>
    protected ValueTask<bool> InstallConfigurationAsync<TConfiguration>(long senderTerm, TConfiguration configuration, long configurationVersion,
        CancellationToken token)
        where TConfiguration : IDataTransferObject
        => senderTerm >= AuditTrail.Term && AuditTrail.ConfigurationStorage is { } configurationStorage
            ? configurationStorage.SaveConfigurationAsync(configuration, configurationVersion, token)
            : ValueTask.FromResult(false);

    /// <summary>
    /// Handles InstallSnapshot message received from remote cluster member.
    /// </summary>
    /// <typeparam name="TSnapshot">The type of snapshot record.</typeparam>
    /// <param name="sender">The sender of the snapshot message.</param>
    /// <param name="senderTerm">Term value provided by InstallSnapshot message sender.</param>
    /// <param name="snapshot">The snapshot to be installed into local audit trail.</param>
    /// <param name="snapshotIndex">The index of the last log entry included in the snapshot.</param>
    /// <param name="stateVersion">The version of the state machine.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns><see langword="true"/> if snapshot is installed successfully; <see langword="null"/> if snapshot is outdated.</returns>
    protected async ValueTask<Result<HeartbeatResult>> InstallSnapshotAsync<TSnapshot>(ClusterMemberId sender, long senderTerm, TSnapshot snapshot,
        long snapshotIndex, int stateVersion, CancellationToken token)
        where TSnapshot : IRaftLogEntry
    {
        Result<HeartbeatResult> result;
        var lockTaken = false;
        var tokenSource = CombineTokens(token, LifecycleToken);
        try
        {
            await transitionLock.AcquireAsync(tokenSource.Token).ConfigureAwait(false);
            lockTaken = true;

            result = new() { Term = AuditTrail.Term, Value = HeartbeatResult.Rejected };
            if (snapshot.IsSnapshot
                && senderTerm >= result.Term
                && snapshotIndex > AuditTrail.LastCommittedEntryIndex)
            {
                Timestamp.Refresh(ref lastUpdated);
                await StepDownAsync(senderTerm, consensusReached: true).ConfigureAwait(false);
                Leader = TryGetMember(sender);
                
                if (stateVersion > AuditTrail.Version)
                {
                    result = result with { Value = HeartbeatResult.UnsupportedVersion };
                }
                else
                {
                    // install snapshot
                    await AuditTrail.AppendAsync(snapshot, snapshotIndex, tokenSource.Token).ConfigureAwait(false);
                    result = result with
                    {
                        Value = senderTerm == snapshot.Term ? HeartbeatResult.ReplicatedWithLeaderTerm : HeartbeatResult.Replicated
                    };
                }
            }
        }
        catch (OperationCanceledException e) when (e.CancellationToken == tokenSource.Token)
        {
            throw new OperationCanceledException(e.Message, e, tokenSource.CancellationOrigin);
        }
        finally
        {
            if (lockTaken)
                transitionLock.Release();

            await tokenSource.DisposeAsync().ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// Handles AppendEntries message received from remote cluster member.
    /// </summary>
    /// <typeparam name="TEntry">The actual type of the log entry returned by the supplier.</typeparam>
    /// <param name="sender">The sender of the replica message.</param>
    /// <param name="senderTerm">Term value provided by Heartbeat message sender.</param>
    /// <param name="entries">The stateful function that provides entries to be committed locally.</param>
    /// <param name="prevLogIndex">Index of log entry immediately preceding new ones.</param>
    /// <param name="prevLogTerm">Term of <paramref name="prevLogIndex"/> entry.</param>
    /// <param name="commitIndex">The last entry known to be committed on the sender side.</param>
    /// <param name="stateVersion">The version of the state machine.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The processing result.</returns>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))] // hot path, avoid allocations
    protected async ValueTask<Result<ReplicationStatus>> AppendEntriesAsync<TEntry>(ClusterMemberId sender, long senderTerm,
        ILogEntryProducer<TEntry> entries, long prevLogIndex, long prevLogTerm, long commitIndex, int stateVersion, CancellationToken token)
        where TEntry : IRaftLogEntry
    {
        Result<ReplicationStatus> result;
        var lockTaken = false;
        var tokenSource = CombineTokens(token, LifecycleToken);
        try
        {
            await transitionLock.AcquireAsync(tokenSource.Token).ConfigureAwait(false);
            lockTaken = true;

            result = new()
            {
                Term = AuditTrail.Term,
                Value = new()
                {
                    Result = HeartbeatResult.Rejected,
                    LastIndex = AuditTrail.LastEntryIndex,
                }
            };
            if (result.Term <= senderTerm)
            {
                Timestamp.Refresh(ref lastUpdated);
                await StepDownAsync(senderTerm, consensusReached: true).ConfigureAwait(false);
                var senderMember = TryGetMember(sender);
                Leader = senderMember;
                if (stateVersion > AuditTrail.Version)
                {
                    result = result with { Value = result.Value with { Result = HeartbeatResult.UnsupportedVersion } };
                }
                else if (await AuditTrail.ContainsAsync(prevLogIndex, prevLogTerm, tokenSource.Token).ConfigureAwait(false))
                {
                    // The sender's commit index must never exceed the index of the last new entry
                    // delivered in this RPC (e.g. the leader batches entries per RPC while its own
                    // commit index is already further ahead), per the Raft commit rule:
                    var lastIndex = prevLogIndex + entries.RemainingCount;
                    commitIndex = long.Min(commitIndex, lastIndex);

                    var isEmpty = !UseTermDetector(ref entries, senderTerm);

                    // prevent Follower state transition during processing of received log entries
                    using (new RefreshableState<TMember>.TransitionSuppressionScope(state as RefreshableState<TMember>))
                    {
                        /*
                         * AppendAsync is called with skipCommitted=true because HTTP response from the previous
                         * replication might fail but the log entry was committed by the local node.
                         * In this case the leader repeat its replication from the same prevLogIndex which is already committed locally.
                         * skipCommitted=true allows to skip the passed committed entry and append uncommitted entries.
                         * If it is 'false' then the method will throw the exception and the node becomes unavailable in each replication cycle.
                         */
                        await AuditTrail.AppendAsync(entries, prevLogIndex + 1L, skipCommitted: true, tokenSource.Token).ConfigureAwait(false);
                        await AuditTrail.CommitAsync(commitIndex, tokenSource.Token).ConfigureAwait(false);
                        result = result with
                        {
                            Value = new()
                            {
                                // an empty request whose preceding entry is of the sender's term proves the log holds the leader's entries of its term too
                                Result = IsReplicatedWithExpectedTerm(entries) || (isEmpty && prevLogTerm == senderTerm)
                                    ? HeartbeatResult.ReplicatedWithLeaderTerm
                                    : HeartbeatResult.Replicated,
                                LastIndex = lastIndex,
                            }
                        };
                    }

                    // This node is in sync with the leader and no entries arrived
                    if (isEmpty && senderMember is not null)
                        replicationHandlers.Invoke(this, senderMember);
                }
            }
        }
        catch (OperationCanceledException e) when (e.CancellationToken == tokenSource.Token)
        {
            throw new OperationCanceledException(e.Message, e, tokenSource.CancellationOrigin);
        }
        finally
        {
            if (lockTaken)
                transitionLock.Release();

            await tokenSource.DisposeAsync().ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// Receives preliminary vote from the potential Candidate in the cluster.
    /// </summary>
    /// <param name="sender">The sender of the replica message.</param>
    /// <param name="nextTerm">Caller's current term + 1.</param>
    /// <param name="lastLogIndex">Index of candidate's last log entry.</param>
    /// <param name="lastLogTerm">Term of candidate's last log entry.</param>
    /// <param name="stateVersion">The version of the state machine.</param>
    /// <param name="token">The token that can be used to cancel asynchronous operation.</param>
    /// <returns>Pre-vote result received from the member.</returns>
    protected async ValueTask<Result<PreVoteResult>> PreVoteAsync(ClusterMemberId sender, long nextTerm, long lastLogIndex, long lastLogTerm, int stateVersion, CancellationToken token)
    {
        Result<PreVoteResult> result;

        // PreVote doesn't cause transition to another Raft state so locking not needed
        var tokenSource = CombineTokens(token, LifecycleToken);
        try
        {
            result = new() { Term = AuditTrail.Term };

            
            if (stateVersion > AuditTrail.Version)
            {
                // reject
            }
            else if (AggressiveLeaderStickiness && Volatile.Read(in state) is LeaderState<TMember>)
            {
                // provide leader stickiness
                result = result with { Value = PreVoteResult.RejectedByLeader };
            }
            else if (members.ContainsKey(sender) && Timestamp.VolatileRead(in lastUpdated).Elapsed >= ElectionTimeout && result.Term <= nextTerm &&
                     await AuditTrail.IsUpToDateAsync(lastLogIndex, lastLogTerm, tokenSource.Token).ConfigureAwait(false))
            {
                result = result with { Value = PreVoteResult.Accepted };
            }
        }
        catch (OperationCanceledException e) when (e.CancellationToken == tokenSource.Token)
        {
            throw new OperationCanceledException(e.Message, e, tokenSource.CancellationOrigin);
        }
        finally
        {
            await tokenSource.DisposeAsync().ConfigureAwait(false);
        }

        return result;
    }

    // pre-vote logic that allow to decide about transition to candidate state
    private async Task<bool> PreVoteAsync(long currentTerm)
    {
        var lastIndex = AuditTrail.LastEntryIndex;
        var lastTerm = await AuditTrail.GetTermAsync(lastIndex, LifecycleToken).ConfigureAwait(false);
        var votes = 0;

        // analyze responses
        await foreach (var response in SendRequestsAsync(members.Values, currentTerm, lastIndex, lastTerm, LifecycleToken).ConfigureAwait(false))
        {
            Debug.Assert(response.IsCompleted);

            try
            {
                switch (response.GetAwaiter().GetResult().Value)
                {
                    case PreVoteResult.Accepted:
                        votes++;
                        break;
                    case PreVoteResult.RejectedByFollower:
                        votes--;
                        break;
                    case PreVoteResult.RejectedByLeader:
                        votes = short.MinValue;
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (MemberUnavailableException)
            {
                votes -= 1;
            }
            finally
            {
                response.Dispose();
            }
        }

        return votes > 0;

        static IAsyncEnumerable<Task<Result<PreVoteResult>>> SendRequestsAsync(IEnumerable<TMember> members, long currentTerm, long lastIndex,
            long lastTerm, CancellationToken token)
            => Task.WhenEach(members.Select(member => member.PreVoteAsync(currentTerm, lastIndex, lastTerm, token)));
    }

    /// <summary>
    /// Votes for the new candidate.
    /// </summary>
    /// <param name="sender">The vote sender.</param>
    /// <param name="senderTerm">Term value provided by sender of the request.</param>
    /// <param name="lastLogIndex">Index of candidate's last log entry.</param>
    /// <param name="lastLogTerm">Term of candidate's last log entry.</param>
    /// <param name="stateVersion">The version of the state machine.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns><see langword="true"/> if local node accepts new leader in the cluster; otherwise, <see langword="false"/>.</returns>
    protected async ValueTask<Result<bool>> VoteAsync(ClusterMemberId sender, long senderTerm, long lastLogIndex, long lastLogTerm, int stateVersion, CancellationToken token)
    {
        var result = new Result<bool> { Term = AuditTrail.Term };

        // provide leader stickiness
        if (result.Term > senderTerm
            || Timestamp.VolatileRead(in lastUpdated).Elapsed < ElectionTimeout || !members.ContainsKey(sender))
            goto exit;

        var tokenSource = CombineTokens(token, LifecycleToken);
        var lockTaken = false;
        try
        {
            await transitionLock.AcquireAsync(tokenSource.Token).ConfigureAwait(false);
            lockTaken = true;

            result = result with { Term = AuditTrail.Term };

            RefreshableState<TMember>? refreshable;
            switch (result.Term.CompareTo(senderTerm))
            {
                case < 0:
                    Leader = null;
                    await StepDownAsync(senderTerm, consensusReached: false).ConfigureAwait(false);
                    refreshable = null;
                    break;
                case 0 when state is RefreshableState<TMember> r:
                    refreshable = r;
                    break;
                default:
                    // Local term is greater than candidate's term, or the local node is not Follower
                    goto exit;
            }

            if (stateVersion <= AuditTrail.Version
                && AuditTrail.IsVotedFor(sender) 
                && await AuditTrail.IsUpToDateAsync(lastLogIndex, lastLogTerm, tokenSource.Token).ConfigureAwait(false))
            {
                await AuditTrail.UpdateVotedForAsync(sender, tokenSource.Token).ConfigureAwait(false);
                result = result with { Value = true };

                refreshable?.Refresh();
            }
        }
        catch (OperationCanceledException e) when (e.CancellationToken == tokenSource.Token)
        {
            throw new OperationCanceledException(e.Message, e, tokenSource.CancellationOrigin);
        }
        finally
        {
            if (lockTaken)
                transitionLock.Release();

            await tokenSource.DisposeAsync().ConfigureAwait(false);
        }

    exit:
        return result;
    }

    /// <summary>
    /// Revokes leadership of the local node.
    /// </summary>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns><see langword="true"/>, if leadership is revoked successfully; otherwise, <see langword="false"/>.</returns>
    protected async ValueTask<bool> ResignAsync(CancellationToken token)
    {
        if (Volatile.Read(in state) is LeaderState<TMember> leaderState)
        {
            var tokenSource = CombineTokens(token, LifecycleToken);
            var lockTaken = false;
            try
            {
                await transitionLock.AcquireAsync(tokenSource.Token).ConfigureAwait(false);
                lockTaken = true;

                if (ReferenceEquals(state, leaderState))
                {
                    Logger.DowngradingToFollowerState(AuditTrail.Term);
                    var newState = new FollowerState<TMember>(this);
                    await UpdateStateAsync(newState).ConfigureAwait(false);
                    Leader = null;
                    newState.StartServing(ElectionTimeout);
                    Logger.DowngradedToFollowerState(AuditTrail.Term);
                    return true;
                }
            }
            catch (OperationCanceledException e) when (tokenSource.Token == e.CancellationToken)
            {
                throw new OperationCanceledException(e.Message, e, tokenSource.CancellationOrigin);
            }
            finally
            {
                if (lockTaken)
                    transitionLock.Release();

                await tokenSource.DisposeAsync().ConfigureAwait(false);
            }
        }

        return false;
    }

    /// <summary>
    /// Processes <see cref="IRaftClusterMember.SynchronizeAsync(long, CancellationToken)"/>
    /// request.
    /// </summary>
    /// <param name="commitIndex">The index of the last committed log entry on the sender side.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <returns>The index of the last committed log entry known by the leader.</returns>
    protected ValueTask<long?> SynchronizeAsync(long commitIndex, CancellationToken token)
    {
        long? result = null;

        // do not execute the next round of heartbeats if the sender is already in sync with the leader
        if (Volatile.Read(in state) is LeaderState<TMember> leaderState)
        {
            var lastCommittedEntryIndex = AuditTrail.LastCommittedEntryIndex;
            if (commitIndex < lastCommittedEntryIndex)
            {
                try
                {
                    leaderState.ForceReplication();
                }
                catch (NotLeaderException)
                {
                    // local node is not a leader
                    goto exit;
                }
                catch (Exception e)
                {
                    return ValueTask.FromException<long?>(e);
                }
            }

            result = lastCommittedEntryIndex;
        }

        exit:
        return new(result);
    }

    /// <inheritdoc cref="IRaftCluster.ApplyReadBarrierAsync(ReadBarrierType, CancellationToken)"/>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public async ValueTask ApplyReadBarrierAsync(ReadBarrierType barrierType, CancellationToken token = default)
    {
        for (long commitIndex; ; token.ThrowIfCancellationRequested())
        {
            if (Volatile.Read(in state) is LeaderState<TMember> leaderState)
            {
                switch (barrierType)
                {
                    case ReadBarrierType.Weak:
                        commitIndex = leaderState.WriteBarrier;
                        break;
                    case ReadBarrierType.Strong:
                        commitIndex = AuditTrail.LastEntryIndex;
                        try
                        {
                            await leaderState.ForceReplicationAsync(token).ConfigureAwait(false);
                        }
                        catch (NotLeaderException)
                        {
                            // local node is not a leader, retry
                            continue;
                        }

                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(barrierType));
                }

                var tokenSource = CombineTokens(token, LifecycleToken, leaderState.Token);
                try
                {
                    await AuditTrail.WaitForApplyAsync(commitIndex, tokenSource.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException e) when (e.CausedBy(tokenSource, LifecycleToken))
                {
                    throw CreateException();
                }
                catch (OperationCanceledException e) when (e.CausedBy(tokenSource, leaderState.Token))
                {
                    // local node is not a leader, retry
                    continue;
                }
                catch (OperationCanceledException e) when (e.CancellationToken == tokenSource.Token)
                {
                    // user-triggered cancellation
                    throw new OperationCanceledException(e.Message, tokenSource.CancellationOrigin);
                }
                finally
                {
                    await tokenSource.DisposeAsync().ConfigureAwait(false);
                }
            }
            else if (Leader is { } leader)
            {
                if (!leader.IsRemote
                    || !(await leader.SynchronizeAsync(AuditTrail.LastCommittedEntryIndex, token).ConfigureAwait(false)).TryGetValue(out commitIndex))
                    continue;

                await AuditTrail.WaitForApplyAsync(commitIndex, token).ConfigureAwait(false);
            }
            else
            {
                throw new QuorumUnreachableException();
            }

            break;
        }
    }

    /// <inheritdoc cref="IRaftCluster.ApplyReadBarrierAsync(LeadershipTicket, ReadBarrierType, CancellationToken)"/>
    public ValueTask ApplyReadBarrierAsync(LeadershipTicket ticket, ReadBarrierType barrierType, CancellationToken token = default)
        => Volatile.Read(in state) is LeaderState<TMember> leaderState && IsValid(leaderState, in ticket)
            ? ApplyReadBarrierAsync(leaderState, barrierType, token)
            : ValueTask.FromException(new NotLeaderException());

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask ApplyReadBarrierAsync(LeaderState<TMember> leaderState, ReadBarrierType barrierType, CancellationToken token)
    {
        long commitIndex;
        switch (barrierType)
        {
            case ReadBarrierType.Weak:
                commitIndex = leaderState.WriteBarrier;
                break;
            case ReadBarrierType.Strong:
                commitIndex = AuditTrail.LastEntryIndex;
                await leaderState.ForceReplicationAsync(token).ConfigureAwait(false);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(barrierType));
        }

        var tokenSource = CombineTokens(token, LifecycleToken, leaderState.Token);
        try
        {
            await AuditTrail.WaitForApplyAsync(commitIndex, tokenSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (e.CausedBy(tokenSource, leaderState.Token))
        {
            throw new NotLeaderException(e);
        }
        catch (OperationCanceledException e) when (e.CausedBy(tokenSource, LifecycleToken))
        {
            throw CreateException();
        }
        catch (OperationCanceledException e) when (e.CancellationToken == tokenSource.Token)
        {
            throw new OperationCanceledException(e.Message, e, tokenSource.CancellationOrigin);
        }
        finally
        {
            await tokenSource.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    async ValueTask<bool> ICluster.ResignAsync(CancellationToken token)
    {
        return await ResignAsync(token).ConfigureAwait(false) ||
            (Leader is { } leader && await leader.ResignAsync(token).ConfigureAwait(false));
    }

    private ValueTask MoveToStandbyState(bool resumable = true)
    {
        Leader = null;

        if (!resumable)
        {
            electionEvent.TrySetException(new QuorumUnreachableException());
            leadershipEvent.TrySetException(new QuorumUnreachableException());
        }
        
        return UpdateStateAsync(new StandbyState<TMember>(this) { ConsensusTimeout = LeaderLeaseDuration, Resumable = resumable });
    }

    private ValueTask MoveToZombieState(Exception innerException)
    {
        Debug.Assert(transitionLock.IsLockHeld);
        
        var newState = new ZombieState(this, innerException);
        Leader = null;
        
        readinessProbe.TrySetException(newState.CreateException());
        electionEvent.TrySetException(newState.CreateException());
        leadershipEvent.TrySetException(newState.CreateException());

        return UpdateStateAsync(newState);
    }

    async Task IRaftStateMachine<TMember>.IncomingHeartbeatTimedOut(IRaftStateMachine.IWeakCallerStateIdentity callerState)
    {
        var lockTaken = false;
        try
        {
            await transitionLock.AcquireAsync(LifecycleToken).ConfigureAwait(false);
            lockTaken = true;

            if (state is StandbyState<TMember> standby && callerState.IsValid(standby))
            {
                if (standby.IsRefreshRequested)
                {
                    standby.Refresh();
                }
                else
                {
                    Leader = null;
                }
            }
        }
        catch (OperationCanceledException) when (lockTaken is false)
        {
            // ignore cancellation of lock acquisition
        }
        catch (ObjectDisposedException) when (lockTaken is false)
        {
            // ignore destroyed lock
        }
        finally
        {
            callerState.Clear();

            if (lockTaken)
                transitionLock.Release();
        }
    }

    /// <inheritdoc />
    async Task IRaftStateMachine<TMember>.MoveToFollowerState(IRaftStateMachine.IWeakCallerStateIdentity callerState, bool randomizeTimeout, long? newTerm)
    {
        var lockTaken = false;
        try
        {
            await transitionLock.AcquireAsync(LifecycleToken).ConfigureAwait(false);
            lockTaken = true;

            if (callerState.IsValid(state))
            {
                if (randomizeTimeout)
                    electionTimeout = electionTimeoutProvider.RandomTimeout(random);

                await (newTerm.HasValue
                    ? StepDownAsync(newTerm.GetValueOrDefault(), consensusReached: false)
                    : StepDownAsync(consensusReached: false)).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (lockTaken is false)
        {
            // ignore cancellation of lock acquisition
        }
        catch (ObjectDisposedException) when (lockTaken is false)
        {
            // ignore destroyed lock
        }
        catch (Exception e)
        {
            Logger.TransitionToFollowerStateFailed(e);
            await MoveToZombieState(e).ConfigureAwait(false);
        }
        finally
        {
            callerState.Clear();

            if (lockTaken)
                transitionLock.Release();
        }
    }

    /// <inheritdoc />
    async Task IRaftStateMachine<TMember>.MoveToCandidateState(IRaftStateMachine.IWeakCallerStateIdentity callerState)
    {
        const byte lockNotTaken = 1;
        const byte lockTaken = 2;

        var lockState = default(byte);
        try
        {
            var currentTerm = AuditTrail.Term;

            // Perf: avoid expensive pre-vote phase if refresh requested due to concurrency between inbound Vote
            // and transition to Candidate
            var readyForTransition = await IsReadyForTransitionAsync(currentTerm).ConfigureAwait(false);

            lockState = lockNotTaken;
            await transitionLock.AcquireAsync(LifecycleToken).ConfigureAwait(false);
            lockState = lockTaken;

            if (state is FollowerState<TMember> { IsExpired: true } followerState && callerState.IsValid(followerState))
            {
                Logger.TransitionToCandidateStateStarted(currentTerm, members.Count);

                if (currentTerm == AuditTrail.Term && !followerState.IsRefreshRequested)
                {
                    Leader = null;
                }
                else
                {
                    // if term changed after lock then assumes that leader will be updated soon, or
                    // handle concurrency with Vote when the current state is Follower and timeout is about to be refreshed
                    readyForTransition = false;
                }

                if (readyForTransition && members.LocalMember?.Id is { } localMemberId)
                {
                    var newState = new CandidateState<TMember>(this)
                    {
                        Term = await AuditTrail.IncrementTermAsync(localMemberId, LifecycleToken).ConfigureAwait(false),
                    };
                    await UpdateStateAsync(newState).ConfigureAwait(false);

                    // vote for self
                    newState.StartVoting(ElectionTimeout);
                    Logger.TransitionToCandidateStateCompleted(currentTerm);
                }
                else
                {
                    // resume follower state
                    followerState.StartServing(ElectionTimeout);
                    Logger.DowngradedToFollowerState(currentTerm);
                }
            }
        }
        catch (OperationCanceledException) when (lockState is lockNotTaken)
        {
            // ignore cancellation of lock acquisition
        }
        catch (ObjectDisposedException) when (lockState is lockNotTaken)
        {
            // ignore destroyed lock
        }
        catch (Exception e)
        {
            Logger.TransitionToCandidateStateFailed(e);
            await MoveToZombieState(e).ConfigureAwait(false);
        }
        finally
        {
            callerState.Clear();

            if (lockState is lockTaken)
                transitionLock.Release();
        }

        Task<bool> IsReadyForTransitionAsync(long currentTerm)
            => Volatile.Read(in state) is FollowerState<TMember> { IsExpired: true, IsRefreshRequested: false } followerState && callerState.IsValid(followerState)
                ? PreVoteAsync(currentTerm)
                : Task.FromResult(false);
    }

    /// <inheritdoc />
    async Task IRaftStateMachine<TMember>.MoveToLeaderState(IRaftStateMachine.IWeakCallerStateIdentity callerState, TMember newLeader, long writeBarrier)
    {
        var lockTaken = false;

        try
        {
            await transitionLock.AcquireAsync(LifecycleToken).ConfigureAwait(false);
            lockTaken = true;

            long currentTerm;
            if (state is CandidateState<TMember> candidateState && callerState.IsValid(candidateState) && candidateState.Term == (currentTerm = AuditTrail.Term))
            {
                Logger.TransitionToLeaderStateStarted(currentTerm);
                var newState = NewLeaderState(currentTerm, writeBarrier);
                await UpdateStateAsync(newState).ConfigureAwait(false);

                // ensure that the leader is visible to the consumers after no-op entry is added to the log (which acts as a write barrier)
                Leader = newLeader;
                leadershipEvent.TrySetResult(newState);

                newState.StartLeading(newLeader, HeartbeatTimeout);
                Logger.TransitionToLeaderStateCompleted(currentTerm);
            }
        }
        catch (OperationCanceledException) when (lockTaken is false)
        {
            // ignore cancellation of lock acquisition
        }
        catch (ObjectDisposedException) when (lockTaken is false)
        {
            // ignore destroyed lock
        }
        catch (Exception e)
        {
            Logger.TransitionToLeaderStateFailed(e);
            await MoveToStandbyState().ConfigureAwait(false);
        }
        finally
        {
            callerState.Clear();

            if (lockTaken)
                transitionLock.Release();
        }
    }

    /// <inheritdoc />
    async Task IRaftStateMachine<TMember>.UnavailableMemberDetected(IRaftStateMachine.IWeakCallerStateIdentity callerState, TMember member,
        long term, CancellationToken token)
    {
        var lockTaken = false;
        try
        {
            await membershipLock.AcquireAsync(token).ConfigureAwait(false);
            lockTaken = true;

            if (callerState.IsValid(state))
            {
                Logger.UnresponsiveMemberDetected(member.EndPoint);
                await UnavailableMemberDetected(member, term, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!lockTaken)
        {
            // ignore cancellation of lock acquisition
        }
        catch (Exception e)
        {
            Logger.FailedToProcessUnresponsiveMember(member.EndPoint, e);
        }
        finally
        {
            callerState.Clear();
        }
    }

    /// <summary>
    /// Forces replication.
    /// </summary>
    /// <remarks>
    /// This method waits for responses from all available cluster members, not from the majority of them.
    /// </remarks>
    /// <param name="token">The token that can be used to cancel waiting.</param>
    /// <returns>The task representing asynchronous result.</returns>
    /// <exception cref="NotLeaderException">The local cluster member is not a leader.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    public ValueTask ForceReplicationAsync(CancellationToken token = default)
        => (Volatile.Read(in state) as LeaderState<TMember>)?.ForceReplicationAsync(token) ?? ValueTask.FromException(new NotLeaderException());

    /// <summary>
    /// Appends a new log entry and ensures that it is replicated and committed.
    /// </summary>
    /// <typeparam name="TEntry">The type of the log entry.</typeparam>
    /// <param name="entry">The log entry to be added.</param>
    /// <param name="token">The token that can be used to cancel the operation.</param>
    /// <exception cref="ObjectDisposedException">This object has been disposed.</exception>
    /// <exception cref="NotLeaderException">The current node is not a leader.</exception>
    /// <exception cref="OperationCanceledException">The operation has been canceled.</exception>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public async ValueTask ReplicateAsync<TEntry>(TEntry entry, CancellationToken token)
        where TEntry : IRaftLogEntry
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        var leaderState = LeaderStateOrException;
        if (entry.Term != leaderState.Term)
            throw new NotLeaderException();

        var tokenSource = CombineTokens(token, leaderState.Token);
        var index = default(long?);
        try
        {
            // 1 - append entry to the log
            index = await AuditTrail.AppendAsync(entry, tokenSource.Token).ConfigureAwait(false);

            // 2 - force replication
            leaderState.ForceReplication();

            // 3 - wait for commit
            await AuditTrail.WaitForApplyAsync(index.GetValueOrDefault(), tokenSource.Token).ConfigureAwait(false);
        }
        catch (TermViolationException e)
        {
            throw new NotLeaderException(e);
        }
        catch (OperationCanceledException e) when (e.CausedBy(tokenSource, leaderState.Token))
        {
            throw new NotLeaderException(e);
        }
        catch (OperationCanceledException e) when (e.CancellationToken == tokenSource.Token)
        {
            throw new ReplicationCanceledException(e, tokenSource.CancellationOrigin) { LogEntryIndex = index };
        }
        finally
        {
            await tokenSource.DisposeAsync().ConfigureAwait(false);
        }
    }

    private TMember? TryGetPeer(EndPoint peer)
    {
        foreach (var member in members.Values)
        {
            if (EndPointComparer.Equals(member.EndPoint, peer))
                return member;
        }

        return null;
    }

    private static bool IsValid(LeaderState<TMember> leaderState, in LeadershipTicket ticket)
        => leaderState.Term == ticket.Term && leaderState.Stamp >= ticket.Stamp;

    /// <inheritdoc />
    IRaftClusterMember? IPeerMesh<IRaftClusterMember>.TryGetPeer(EndPoint peer) => TryGetPeer(peer);

    /// <inheritdoc />
    IClusterMember? IPeerMesh<IClusterMember>.TryGetPeer(EndPoint peer) => TryGetPeer(peer);

    /// <inheritdoc />
    IReadOnlySet<EndPoint> IPeerMesh.Peers => new HashSet<EndPoint>(members.Values.Select(static m => m.EndPoint), EndPointComparer);

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (!LifecycleToken.IsCancellationRequested)
                Logger.StopAsyncWasNotCalled();

            Dispose(Interlocked.Exchange(ref members, IMemberList.Empty).Values);
            transitionCancellation.Dispose();
            membershipLock.Dispose();
            transitionLock.Dispose();
            state.Dispose();
            TrySetDisposedException(readinessProbe);

            memberAddedHandlers = memberRemovedHandlers = default;
            leaderChangedHandlers = default;
            TrySetDisposedException(electionEvent);
            TrySetDisposedException(leadershipEvent);
            cachedTermDetector = null;
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    protected override async ValueTask DisposeAsyncCore()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        Dispose(disposing: true);
    }

    /// <inheritdoc />
    public new ValueTask DisposeAsync() => base.DisposeAsync();

    private sealed class UnstartedState(RaftCluster<TMember> cluster) : RaftState<TMember>(cluster);
    
    private sealed class ZombieState(RaftCluster<TMember> cluster, Exception innerException) : RaftState<TMember>(cluster)
    {
        public new UnreachableException CreateException() => new(innerException.Message, innerException);
    }
}

file static class LockTypes
{
    // The name of this class is correctly reflected in the metrics.
    // Inner class is not a subject of name mangling.
    public sealed class TransitionLock : AsyncExclusiveLock;

    public sealed class MembershipLock : AsyncExclusiveLock;
}