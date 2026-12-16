using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace DotNext.Net.Cluster.Consensus.Raft.ReplicationUtils;

using Diagnostics;
using IO;
using IO.Log;
using Metrics;
using Threading;

internal class ReplicationProcess : Disposable
{
    private protected static readonly Counter<int> LateResponsesMeter = Instrumentation.ServerSide.CreateCounter<int>(
        "post-quorum-responses", description: "Number of replication acknowledgments discarded because the leader had already reached majority consensus");

    public virtual void Replicate(ReplicationBarrier barrier)
        => barrier.SetResult(MemberResult.Replicated(barrier.Checkpoint));

    public virtual Task StopAsync(bool interrupt = false) => Task.CompletedTask;

    public virtual bool IsAvailable => true;
}

internal sealed class ReplicationProcess<TMember> : ReplicationProcess, ILogEntryConsumer<IRaftLogEntry, Result<ReplicationStatus>>
    where TMember : IRaftClusterMember
{
    private readonly TMember member;
    private readonly ChannelReader<ReplicationBarrier> reader;
    private readonly ChannelWriter<ReplicationBarrier> writer;
    private readonly CancellationTokenSource interruption;
    private readonly TagList measurementTags;
    private long replicationIndex, precedingTerm;
    private bool available = true;
    private IFailureDetector? detector;

    public ReplicationProcess(TMember member, int queueSize)
    {
        Debug.Assert(queueSize > 0);
        
        this.member = member;

        var channel = Channel.CreateBounded<ReplicationBarrier>(new BoundedChannelOptions(queueSize)
        {
            // DropWrite makes TryWrite report success (silently discarding the item) even when full;
            // Replicate() below relies on a false return to synchronously report the member as
            // unavailable for this round, which only Wait actually provides.
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false,
            SingleReader = true,
            SingleWriter = true,
        });

        reader = channel.Reader;
        writer = channel.Writer;
        interruption = new();
    }
    
    public required IPersistentState AuditTrail { get; init; }

    public TagList MeasurementTags
    {
        init
        {
            value.Add(IRaftClusterMember.RemoteAddressMeterAttributeName, member.EndPoint.ToString());
            measurementTags = value;
        }
    }

    public override bool IsAvailable => Volatile.Read(ref available);
    
    public required long Term { get; init; }

    public required ILogger Logger { get; init; }
    
    public IFailureDetector? FailureDetector
    {
        init => detector = value;
    }

    public override void Replicate(ReplicationBarrier barrier)
    {
        // If member is too slow and cannot process the queue, we assume that it's temporary unavailable
        if (!writer.TryWrite(barrier))
        {
            barrier.SetResult(MemberResult.Unavailable);
            Logger.SlowMember(member.EndPoint);
        }
    }

    public void Start(CancellationToken token) => _ = ReplicateAsync(token);

    public override Task StopAsync(bool interrupt = false)
    {
        if (interrupt)
            interruption.Cancel(throwOnFirstException: false);

        writer.Complete();
        return reader.Completion;
    }

    private async Task ReplicateAsync(CancellationToken token)
    {
        // There are two cancellation tokens:
        // First one represents leadership token maintained by the Leader state;
        // Second one is a token that can be used to abort any communication with the member. This is useful
        // when the member needs to be removed due to membership changes.
        using var source = CancellationToken.Combine(token, interruption.Token);
        
        // Do not pass the token to WaitToReadAsync(), because we want to read all the signals from the channel
        // even in case of cancellation
        while (await reader.WaitToReadAsync(CancellationToken.None).ConfigureAwait(false))
        {
            for (MemberResult result; reader.TryRead(out var barrier); SetResult(barrier, in result))
            {
                replicationIndex = member.State.PrecedingIndex;
                try
                {
                    precedingTerm = await AuditTrail.GetTermAsync(replicationIndex, source.Token).ConfigureAwait(false);
                    var response = available
                        ? await ReplicateAsync(replicationIndex + 1L, barrier.Checkpoint, source.Token).ConfigureAwait(false)
                        : throw new MemberUnavailableException(member);

                    detector?.ReportHeartbeat();
                    result = ConvertToResult(in response);
                }
                catch (MemberUnavailableException)
                {
                    result = MemberResult.Unavailable;
                }
                catch (OperationCanceledException e) when (e.CausedBy(source, token))
                {
                    result = MemberResult.Canceled;
                    detector = null; // disable failure detection
                    // continue loop to drain the channel
                }
                catch (OperationCanceledException e) when (e.CausedBy(source, interruption.Token))
                {
                    // the process has been interrupted, report this member as unavailable and disable failure detection
                    result = MemberResult.Unavailable;
                    detector = null;
                }
                catch (Exception e)
                {
                    Logger.LogError(e, ExceptionMessages.UnexpectedError);
                    result = MemberResult.Unavailable;
                }

                CheckHealthStatus();
            }
        }
    }

    private ValueTask<Result<ReplicationStatus>> ReplicateAsync(long startIndex, long endIndex, CancellationToken token)
    {
        Logger.ReplicationStarted(member.EndPoint, startIndex, endIndex);
        return AuditTrail
            .ReadAsync(this, startIndex, endIndex, token);
    }

    private void SetResult(ReplicationBarrier barrier, in MemberResult result)
    {
        if (!barrier.SetResult(in result))
            LateResponsesMeter.Add(1, measurementTags);
    }

    private void CheckHealthStatus()
    {
        switch (detector)
        {
            case { IsMonitoring: false }:
                Logger.UnknownHealthStatus(member.EndPoint);
                break;
            case { IsHealthy: false }:
                Volatile.Write(ref available, false);
                detector = null; // disable failure detection
                break;
        }
    }

    private MemberResult ConvertToResult(in Result<ReplicationStatus> result)
    {
        var status = result.Value;
        long index;
        switch (status.Result)
        {
            case HeartbeatResult.ReplicatedWithLeaderTerm:
                OnReplicated();
                index = replicationIndex;
                break;
            case HeartbeatResult.Replicated:
                OnReplicated();
                index = 0L;
                break;
            case HeartbeatResult.Rejected when result.Term > Term:
                return MemberResult.HigherTermDetected(result.Term);
            case HeartbeatResult.UnsupportedVersion:
                // Do not decrement NextIndex
                Logger.UnsupportedVersion(member.EndPoint);
                index = 0L;
                break;
            default:
                ref var currentState = ref member.State;
                Logger.ReplicationFailed(member.EndPoint,
                    currentState.NextIndex = long.Min(currentState.PrecedingIndex, status.LastIndex + 1L));
                index = 0L;
                break;
        }

        return MemberResult.Replicated(index);
    }

    private void OnReplicated()
    {
        Logger.ReplicationSuccessful(member.EndPoint, member.State.NextIndex);
        member.State.NextIndex = replicationIndex + 1L;
    }
    
    ValueTask<Result<ReplicationStatus>> ILogEntryConsumer<IRaftLogEntry, Result<ReplicationStatus>>.
        ReadAsync<TEntryImpl, TList>(TList entries, long? snapshotIndex, CancellationToken token)
        => new(snapshotIndex.HasValue
            ? ReplicateSnapshotAsync(entries[0], snapshotIndex.GetValueOrDefault(), token)
            : ReplicateEntriesAsync<TEntryImpl, TList>(entries, token));

    private Task<Result<ReplicationStatus>> ReplicateEntriesAsync<TEntry, TList>(TList entries, CancellationToken token)
        where TEntry : IRaftLogEntry
        where TList : IReadOnlyList<TEntry>
    {
        Logger.ReplicaSize(member.EndPoint, entries.Count, replicationIndex, precedingTerm);
        var result = member.AppendEntriesAsync<TEntry, TList>(Term, entries, replicationIndex, precedingTerm,
            AuditTrail.LastCommittedEntryIndex, token);
        replicationIndex += entries.Count;
        return result;
    }

    private async Task<Result<ReplicationStatus>> ReplicateSnapshotAsync<TSnapshot>(TSnapshot snapshot,
        long snapshotIndex, CancellationToken token)
        where TSnapshot : IRaftLogEntry
    {
        Debug.Assert(snapshot.IsSnapshot);

        Logger.InstallingSnapshot(member.EndPoint, replicationIndex = snapshotIndex);

        var (config, configVersion) = await LoadConfigurationAsync(token).ConfigureAwait(false);
        var result = await member.InstallSnapshotAsync(Term, snapshot, snapshotIndex, config, configVersion, token)
            .ConfigureAwait(false);

        return new()
        {
            Term = result.Term,
            Value = new()
            {
                LastIndex = snapshotIndex,
                Result = result.Value,
            }
        };
    }

    private ValueTask<(IDataTransferObject, long)> LoadConfigurationAsync(CancellationToken token)
        => AuditTrail.ConfigurationStorage?.LoadConfigurationAsync(token) ??
           ValueTask.FromResult((IDataTransferObject.Empty, 0L));

    public async ValueTask<bool> CatchUpAsync(int rounds, CancellationToken token)
    {
        var watermarkIndex = AuditTrail.LastCommittedEntryIndex;
        Start(token);

        for (var barrier = new ReplicationBarrier(); rounds > 0; rounds--, barrier.Reuse())
        {
            switch (await ReplicateSingleAsync(barrier).ConfigureAwait(false))
            {
                case { IsCanceled: true }:
                    throw new OperationCanceledException(token);
                case { HigherTerm: not null }:
                    rounds = 0;
                    break;
                case { ReplicatedIndex: { } replicatedIndex } when replicatedIndex >= watermarkIndex:
                    writer.Complete();
                    return true;
            }
        }

        writer.Complete();
        return false;
    }

    private ValueTask<ReplicationResult> ReplicateSingleAsync(ReplicationBarrier barrier)
    {
        var task = barrier.WaitAsync(clusterSize: 1, AuditTrail.LastEntryIndex);
        Replicate(barrier);
        return task;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            interruption.Dispose();
            writer.TryComplete(new ObjectDisposedException(GetType().Name));
        }
        
        base.Dispose(disposing);
    }
}