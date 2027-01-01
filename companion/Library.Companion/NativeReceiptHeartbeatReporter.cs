using Library.Execution;

namespace Library.Companion;

// Emits actual exporter phases and bounded repeated observations of the last
// reported phase. A heartbeat is contact, not progress percent, receipt proof,
// successful completion or extension of any approval/challenge deadline.
internal sealed class NativeReceiptHeartbeatReporter
{
    internal static readonly TimeSpan Interval=TimeSpan.FromSeconds(30);
    private readonly object gate=new();
    private readonly NativeReceiptChallenge challenge;
    private readonly Action<DispatchHeartbeat> send;
    private readonly CancellationToken cancellation;
    private DispatchHeartbeat? last;
    private bool stopped;

    internal NativeReceiptHeartbeatReporter(NativeReceiptChallenge challenge,Action<DispatchHeartbeat> send,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        ArgumentNullException.ThrowIfNull(send);
        this.challenge=challenge;this.send=send;this.cancellation=cancellation;
    }

    internal DispatchHeartbeat? Last {get{lock(gate)return last;}}

    private void EmitLocked(string phase)
    {
        cancellation.ThrowIfCancellationRequested();
        var heartbeat=new DispatchHeartbeat(challenge.Binding.ClaimId,
            ReviewedPpsCandidateContract.Digest(challenge.Binding.Command),phase,
            challenge.SessionId,checked((last?.Sequence??0)+1));
        NativeReceiptVerificationContract.Validate(heartbeat,last,challenge);
        send(heartbeat); // a failed transport send never consumes a sequence
        last=heartbeat;
    }

    internal void ReportPhase(string actualPhase)
    {
        lock(gate)
        {
            if(stopped)throw new IOException("Receipt verification reporter already stopped.");
            EmitLocked(actualPhase);
        }
    }

    // Called only on a periodic tick while the exporter is active. No phase
    // is invented before the first real callback; a repeat cannot advance it.
    internal void RepeatCurrent()
    {
        lock(gate)
        {
            if(stopped||last is null)return;
            EmitLocked(last.Phase);
        }
    }

    internal async Task RepeatUntilStoppedAsync(CancellationToken timerCancellation)
    {
        using var timer=new PeriodicTimer(Interval);
        try
        {
            while(await timer.WaitForNextTickAsync(timerCancellation))
            {
                timerCancellation.ThrowIfCancellationRequested();
                RepeatCurrent();
            }
        }
        catch(OperationCanceledException) when(timerCancellation.IsCancellationRequested||cancellation.IsCancellationRequested)
        { /* normal bounded cancellation; no further observations */ }
    }

    internal void Stop()
    {
        lock(gate)stopped=true;
    }
}
