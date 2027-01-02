using Library.Execution;

namespace Library.Companion;

// Actual native recovery phase contact only. Repeating the last reported
// phase cannot imply additional work, percent, ETA, proof or renewal.
internal sealed class ManagedRecoveryHeartbeatReporter(ManagedRecoveryStart start,Action<ManagedRecoveryHeartbeat> send,
    CancellationToken cancellation)
{
    internal const int MaximumReports=2048;
    internal static readonly TimeSpan Interval=TimeSpan.FromSeconds(30);
    private readonly object gate=new();
    private ManagedRecoveryHeartbeat? last;
    private bool stopped;
    internal ManagedRecoveryHeartbeat? Last {get{lock(gate)return last;}}
    internal static bool KnownPhase(string? phase)=>phase is
        "recovery-hash-before" or "preflight-inventory" or "preflight-frames" or "preflight-packets" or
        "verify-inventory" or "verify-frames" or "verify-packets" or "verify-dts-packets" or
        "verify-dts-frames" or "verify-decode" or "verify-hashes" or "recovery-hash-after" or "recovery-publishing" or
        "recovery-intent" or "recovery-verified" or "recovery-published" or "recovery-completed";

    void Emit(string phase)
    {
        cancellation.ThrowIfCancellationRequested();
        if(!KnownPhase(phase)||(last is null&&phase!="recovery-hash-before")||(last?.Sequence??0)>=MaximumReports)
            throw new IOException("Recovery phase or bound differs from actual native observation.");
        var heartbeat=new ManagedRecoveryHeartbeat(start.ClaimId,phase,checked((last?.Sequence??0)+1));
        ManagedRecoveryPlanContract.ValidateHeartbeat(start,heartbeat,last?.Sequence??0);
        send(heartbeat);
        last=heartbeat;
    }
    internal void Report(string phase)
    {
        lock(gate)
        {
            if(stopped)throw new IOException("Recovery heartbeat has stopped.");
            Emit(phase);
        }
    }
    internal void Repeat()
    {
        lock(gate)
        {
            if(!stopped&&last is not null)Emit(last.Phase);
        }
    }
    internal async Task RepeatUntilStoppedAsync(CancellationToken stop)
    {
        using var timer=new PeriodicTimer(Interval);
        try
        {
            while(await timer.WaitForNextTickAsync(stop))
            {
                stop.ThrowIfCancellationRequested();
                Repeat();
            }
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested||cancellation.IsCancellationRequested)
        {/* bounded cooperative stop */}
    }
    internal void Stop(){lock(gate)stopped=true;}
}
