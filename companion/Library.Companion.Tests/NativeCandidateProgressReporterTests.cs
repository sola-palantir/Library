using Library.Companion;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;

public sealed class NativeCandidateProgressReporterTests
{
    const long Maximum=10_000_000;
    static Rf20Progress Phase(string phase,int rank,long bytes=0)=>new(phase,bytes,Maximum,rank,11);
    static Rf20Progress Encode(long? frames,long total=100000,double? fps=null,long bytes=100)=>
        new("encoding",bytes,Maximum,4,11,frames,total,fps,
            fps is >0&&frames is not null?(total-frames.Value)/fps.Value:null);

    [Fact]
    public void PhaseChangesAndMeasuredCompletionAreImmediateButEncodingSamplesAreRateLimited()
    {
        long now=0;var sent=new List<NativeCandidateProgress>();
        var reporter=new NativeCandidateProgressReporter(sent.Add,default,false,Maximum,()=>now);
        reporter.Report(Phase("hashing-source",0));
        reporter.Report(Phase("preflight-inventory",1));
        reporter.Report(Phase("preflight-inventory",1)); // duplicate
        reporter.Report(Phase("preflight-frames",2));
        reporter.Report(Phase("preflight-packets",3));
        reporter.Report(Encode(null,100));
        now=1999;reporter.Report(Encode(20,100,10));
        Assert.Equal(5,reporter.Count);
        now=2000;reporter.Report(Encode(40,100,20));
        Assert.Equal(6,reporter.Count);
        Assert.Equal(3d,sent[^1].EncodeEtaSeconds);
        // The first actual exact last-frame measurement is useful even
        // before the next cadence tick; repeats must not fabricate events.
        now=2001;reporter.Report(Encode(100,100,20));
        Assert.Equal(7,reporter.Count);
        Assert.Equal(100,sent[^1].FramesEncoded);
        Assert.Equal(0d,sent[^1].EncodeEtaSeconds);
        now=4001;reporter.Report(Encode(100,100,20));
        Assert.Equal(7,reporter.Count);
        reporter.Report(Phase("verify-inventory",5,1000));
        reporter.Report(Phase("verify-frames",6,1000));
        reporter.Report(Phase("verify-packets",7,1000));
        reporter.Report(Phase("verify-decode",8,1000));
        reporter.Report(Phase("verify-hashes",9,1000));
        reporter.Report(Phase("publishing",10,1000));
        Assert.Null(sent[^1].EncodeEtaSeconds);
        reporter.Report(Phase("candidate-ready",11,1000));
        Assert.Equal(14,reporter.Count);
        Assert.Equal(Enumerable.Range(1,sent.Count).Select(n=>(long)n),sent.Select(x=>x.Sequence));
        Assert.Equal("hashing-source",reporter.Snapshot()[0].Phase);
        Assert.Equal("candidate-ready",reporter.Snapshot()[^1].Phase);
        Assert.All(sent.Where(p=>p.Phase!="candidate-ready"),p=>Assert.True(p.CompletedMilestones<11));
    }

    [Fact]
    public void TwelveHourCadenceRetainsFirstAndRecentObservationsWithoutLosingTrueSentCount()
    {
        long now=0;long lastSequence=0;int sends=0;
        var reporter=new NativeCandidateProgressReporter(report=>
        {
            Assert.Equal(lastSequence+1,report.Sequence);lastSequence=report.Sequence;sends++;
        },default,false,Maximum,()=>now);
        reporter.Report(Phase("hashing-source",0));
        reporter.Report(Phase("preflight-inventory",1));
        reporter.Report(Phase("preflight-frames",2));
        reporter.Report(Phase("preflight-packets",3));
        reporter.Report(Encode(0));
        for(var tick=1;tick<=21600;tick++)
        {
            now=tick*2000L-1;reporter.Report(Encode(tick*2-1,100000,1));
            now++;reporter.Report(Encode(tick*2,100000,1)); // exact sample cadence
        }
        // Qualification time limits remain unchanged in runtime; this is
        // purely simulated report cadence with a synthetic elapsed provider.
        int lastSample=21605;
        Assert.Equal(lastSample,reporter.Count);
        Assert.Equal(lastSample,sends);
        reporter.Report(Encode(100000,100000,2));
        reporter.Report(Phase("verify-inventory",5,2000));
        reporter.Report(Phase("verify-frames",6,2000));
        reporter.Report(Phase("verify-packets",7,2000));
        reporter.Report(Phase("verify-decode",8,2000));
        reporter.Report(Phase("verify-hashes",9,2000));
        reporter.Report(Phase("publishing",10,2000));
        reporter.Report(Phase("candidate-ready",11,2000));
        Assert.Equal(lastSample+8,reporter.Count);
        Assert.Equal(reporter.Count,lastSequence);
        Assert.Equal(reporter.Count,sends);
        var retained=reporter.Snapshot();
        Assert.Equal(NativeCandidateProgressHistory.RetentionCapacity,retained.Length);
        Assert.Equal(1,retained[0].Sequence);
        Assert.Equal("hashing-source",retained[0].Phase);
        Assert.Equal(reporter.Count-retained.Length+2,retained[1].Sequence);
        Assert.Equal(reporter.Count,retained[^1].Sequence);
        Assert.Equal("candidate-ready",retained[^1].Phase);
        Assert.Equal(Enumerable.Range(0,retained.Length-1).Select(n=>retained[1].Sequence+n),
            retained.Skip(1).Select(p=>p.Sequence));
        Assert.All(retained.Where(p=>p.Phase=="encoding"),p=>
        {
            Assert.NotNull(p.FramesEncoded);Assert.NotNull(p.FramesPerSecond);Assert.NotNull(p.EncodeEtaSeconds);
        });
    }

    [Fact]
    public void BoundaryOnlyModePreservesExactlyTwoObservationsAndRejectsDuplicates()
    {
        var sent=new List<NativeCandidateProgress>();long now=0;
        var reporter=new NativeCandidateProgressReporter(sent.Add,default,true,Maximum,()=>now);
        reporter.Report(Phase("hashing-source",0));
        reporter.Report(Phase("preflight-inventory",1));reporter.Report(Encode(50));reporter.Report(Phase("verify-inventory",5,1000));
        reporter.Report(Phase("candidate-ready",11,1000));
        Assert.Equal(2,reporter.Count);
        Assert.Equal(new[]{"hashing-source","candidate-ready"},sent.Select(x=>x.Phase));
        Assert.Throws<IOException>(()=>reporter.Report(Phase("candidate-ready",11,1000)));
    }

    [Fact]
    public void CancellationIsCheckedEvenWhenEncodingObservationWouldBeThrottled()
    {
        long now=0;using var stop=new CancellationTokenSource();
        var sent=new List<NativeCandidateProgress>();
        var reporter=new NativeCandidateProgressReporter(sent.Add,stop.Token,false,Maximum,()=>now);
        reporter.Report(Phase("hashing-source",0));
        reporter.Report(Encode(0));
        now=1;
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(()=>reporter.Report(Encode(1)));
        Assert.Equal(2,reporter.Count);
        Assert.Equal(2,sent.Count);
    }

    [Fact]
    public void InvalidActualObservationAndFailedSendDoNotAdvanceHistory()
    {
        long now=0;bool fail=false;int sends=0;
        var reporter=new NativeCandidateProgressReporter(_=>{if(fail)throw new IOException("invented send failure");sends++;},
            default,false,Maximum,()=>now);
        reporter.Report(Phase("hashing-source",0));
        fail=true;
        Assert.Throws<IOException>(()=>reporter.Report(Phase("preflight-inventory",1)));
        Assert.Equal(1,reporter.Count);
        fail=false;
        reporter.Report(Phase("preflight-inventory",1));
        Assert.Throws<InvalidDataException>(()=>reporter.Report(Encode(1) with {MaximumBytes=Maximum+1}));
        Assert.Equal(2,reporter.Count);Assert.Equal(2,sends);
        reporter.Report(Encode(1,100000,1));now=2000;
        Assert.Throws<InvalidDataException>(()=>reporter.Report(Encode(0,100000,1)));
        Assert.Equal(3,reporter.Count);
        Assert.Throws<InvalidDataException>(()=>reporter.Report(Phase("preflight-inventory",1)));
        Assert.Equal(3,reporter.Count);
        now=1999;
        Assert.Throws<IOException>(()=>reporter.Report(Encode(2,100000,1)));
        Assert.Equal(3,reporter.Count);
    }
    [Fact]
    public void LongNativeNonEncodingPhaseRepeatsOnlyActualObservationAtBoundedCadence()
    {
        long now=0;var sent=new List<NativeCandidateProgress>();using var stop=new CancellationTokenSource();
        var reporter=new NativeCandidateProgressReporter(sent.Add,stop.Token,false,Maximum,()=>now);
        Assert.False(reporter.RepeatNonEncodingPhase()); // no first actual phase
        reporter.Report(Phase("hashing-source",0));
        now=29999;Assert.False(reporter.RepeatNonEncodingPhase());
        now=30000;Assert.True(reporter.RepeatNonEncodingPhase());
        Assert.Equal(sent[0] with {Sequence=2},sent[1]);
        reporter.Report(Phase("preflight-inventory",1));
        reporter.Report(Phase("preflight-frames",2));
        for(int i=0;i<1440;i++)
        {
            now+=30000;
            Assert.True(reporter.RepeatNonEncodingPhase());
            Assert.Equal("preflight-frames",sent[^1].Phase);
            Assert.Equal(2,sent[^1].CompletedMilestones);
            Assert.Null(sent[^1].FramesPerSecond);Assert.Null(sent[^1].EncodeEtaSeconds);
        }
        reporter.Report(Phase("preflight-packets",3));reporter.Report(Encode(1,48,12));
        now+=30000;Assert.False(reporter.RepeatNonEncodingPhase()); // no stale measured telemetry
        reporter.Report(Phase("verify-inventory",5,1000));reporter.Report(Phase("verify-frames",6,1000));
        reporter.Report(Phase("verify-packets",7,1000));reporter.Report(Phase("verify-decode",8,1000));
        now+=30000;Assert.True(reporter.RepeatNonEncodingPhase());
        Assert.Equal(1000,sent[^1].CandidateBytes);
        reporter.Report(Phase("verify-hashes",9,1000));reporter.Report(Phase("publishing",10,1000));
        reporter.Report(Phase("candidate-ready",11,1000));
        now+=30000;Assert.False(reporter.RepeatNonEncodingPhase());
        Assert.Equal(Enumerable.Range(1,sent.Count).Select(n=>(long)n),sent.Select(x=>x.Sequence));
        Assert.True(reporter.Count<NativeCandidateProgressHistory.MaximumReports);
        stop.Cancel();Assert.Throws<OperationCanceledException>(()=>reporter.RepeatNonEncodingPhase());
    }
    [Fact]
    public void LegacyBoundaryModeCannotEmitPeriodicPhaseObservations()
    {
        long now=0;var sent=new List<NativeCandidateProgress>();
        var reporter=new NativeCandidateProgressReporter(sent.Add,default,true,Maximum,()=>now);
        reporter.Report(Phase("hashing-source",0));now=60000;
        Assert.False(reporter.RepeatNonEncodingPhase());
        reporter.Report(Phase("candidate-ready",11,1000));
        Assert.Equal(2,sent.Count);
    }
}
