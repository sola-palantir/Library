using System.Diagnostics;
using Library.Execution;

namespace Library.Companion;

// Actual native callback sampling, independent of transport. Every emitted
// observation uses the exact validated source bound and a contiguous sequence;
// only successfully sent reports enter history, retained first+recent samples.
internal sealed class NativeCandidateProgressReporter : IProgress<Rf20Progress>
{
    internal const long EncodingIntervalMilliseconds=2000;
    private readonly object gate=new();
    private readonly Action<NativeCandidateProgress> send;
    private readonly CancellationToken cancellation;
    private readonly bool boundaryOnly;
    private readonly NativeCandidateProgressHistory history;
    private readonly Func<long> elapsed;
    private long lastSent;
    private long lastObserved;
    private bool completionSent;

    internal NativeCandidateProgressReporter(Action<NativeCandidateProgress> send,CancellationToken cancellation,
        bool boundaryOnly,long maximumBytes,Func<long>? elapsedMilliseconds=null)
    {
        ArgumentNullException.ThrowIfNull(send);
        this.send=send;this.cancellation=cancellation;this.boundaryOnly=boundaryOnly;
        history=new NativeCandidateProgressHistory(maximumBytes);
        if(elapsedMilliseconds is not null)elapsed=elapsedMilliseconds;
        else
        {
            var clock=Stopwatch.StartNew();
            elapsed=()=>clock.ElapsedMilliseconds;
        }
    }

    internal long Count {get{lock(gate)return history.Count;}}
    internal NativeCandidateProgress[] Snapshot(){lock(gate)return history.Snapshot();}

    // Only the explicitly approved full-title worker runs this timer and
    // only while its real native execution task is pending. Repeat the last
    // actual non-encoding phase as contact, not an estimate of progress.
    // Never replay stale FPS/ETA, invent a phase, or repeat candidate-ready.
    internal const long NonEncodingContactIntervalMilliseconds=30000;
    internal bool RepeatNonEncodingPhase()
    {
        lock(gate)
        {
            cancellation.ThrowIfCancellationRequested();
            long now=elapsed();
            if(now<0||now<lastObserved)
                throw new IOException("Managed native progress elapsed clock regressed.");
            lastObserved=now;
            if(boundaryOnly||history.Last is not { } last||last.Phase is "encoding" or "candidate-ready"||
                now-lastSent<NonEncodingContactIntervalMilliseconds)return false;
            var observation=last with {Sequence=checked(history.Count+1)};
            history.ValidateNext(observation);
            send(observation);
            history.Append(observation);
            lastSent=now;
            return true;
        }
    }
    internal async Task RepeatNonEncodingContactAsync(CancellationToken stop)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(NonEncodingContactIntervalMilliseconds));
        while(await timer.WaitForNextTickAsync(stop))
            RepeatNonEncodingPhase();
    }

    public void Report(Rf20Progress actual)
    {
        // The older synthetic qualification wrapper deliberately sampled two
        // native boundaries only. Keep its exact behavior and count.
        if(boundaryOnly&&actual.Phase is not ("hashing-source" or "candidate-ready"))return;
        lock(gate)
        {
            cancellation.ThrowIfCancellationRequested();
            long now=elapsed();
            if(now<0||now<lastObserved)
                throw new IOException("Managed native progress elapsed clock regressed.");
            lastObserved=now;
            var previous=history.Last;
            bool changed=previous?.Phase!=actual.Phase;
            bool exactCompletion=actual.Phase=="encoding"&&actual.TotalFrames is >0&&
                actual.FramesEncoded==actual.TotalFrames;
            if(!boundaryOnly&&!changed)
            {
                // Send the first exact last-frame measurement even inside the
                // sampling interval. Later duplicate completion callbacks add
                // no information; the verification phase carries final bytes.
                if(exactCompletion&&completionSent)return;
                if(!exactCompletion&&(actual.Phase!="encoding"||now-lastSent<EncodingIntervalMilliseconds))return;
            }
            if(history.Count==0&&actual.Phase!="hashing-source"||
                boundaryOnly&&(history.Count>=2||history.Count!=0&&actual.Phase!="candidate-ready"))
                throw new IOException("Managed native progress boundary differs from exact fresh execution.");
            var progress=new NativeCandidateProgress(checked(history.Count+1),actual.Phase,actual.CandidateBytes,
                actual.MaximumBytes,actual.CompletedMilestones,actual.TotalMilestones,actual.FramesEncoded,actual.TotalFrames,
                actual.FramesPerSecond,actual.EncodeEtaSeconds);
            history.ValidateNext(progress);
            send(progress);
            history.Append(progress);
            lastSent=now;
            if(exactCompletion)completionSent=true;
        }
    }
}
