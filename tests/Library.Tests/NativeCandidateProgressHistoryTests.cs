using Library.Execution;
using Xunit;

namespace Library.Tests;

public sealed class NativeCandidateProgressHistoryTests
{
    const long Max=1000000;
    static NativeCandidateProgress Phase(long sequence,string phase,int milestone,long bytes=0)=>
        new(sequence,phase,bytes,Max,milestone,11);
    static NativeCandidateProgress Encode(long sequence,long frames,long total,double fps,long bytes=100)=>
        new(sequence,"encoding",bytes,Max,4,11,frames,total,fps,(total-frames)/fps);

    [Fact]
    public void TwelveHourEquivalentLongStreamRetainsBoundedFirstAndRecentWithoutReusingSequence()
    {
        var history=new NativeCandidateProgressHistory(Max);
        long next=1;
        history.Append(Phase(next++,"hashing-source",0));
        history.Append(Phase(next++,"preflight-inventory",1));
        history.Append(Phase(next++,"preflight-frames",2));
        history.Append(Phase(next++,"preflight-packets",3));
        const int twoSecondReports=12*60*60/2;
        const long totalFrames=twoSecondReports*20L;
        history.Append(new(next++,"encoding",0,Max,4,11,null,totalFrames));
        for(long i=1;i<=twoSecondReports;i++)
        {
            var newest=Encode(next++,i*20,totalFrames,10,i*10);
            // Controller must validate before any durable mutation. It then
            // records the same actual ordered report after acceptance.
            history.ValidateNext(newest);
            history.Append(newest);
            Assert.Equal(newest,history.Last);
        }
        Assert.Equal(totalFrames,history.Last!.FramesEncoded);
        Assert.Equal(10,history.Last.FramesPerSecond);
        Assert.Equal(0,history.Last.EncodeEtaSeconds);
        // Phase boundary clears encode-only metrics and permits publication
        // evidence, not terminal success/slot release.
        long finalBytes=300000;
        foreach(var (phase,milestone) in new[]{("verify-inventory",5),("verify-frames",6),("verify-packets",7),
            ("verify-dts-packets",7),("verify-dts-frames",7),("verify-dts-packets",7),("verify-dts-frames",7),
            ("verify-decode",8),("verify-hashes",9),("publishing",10),("candidate-ready",11)})
            history.Append(Phase(next++,phase,milestone,finalBytes));
        var retained=history.Snapshot();
        Assert.Equal(next-1,history.Count);
        Assert.Equal(NativeCandidateProgressHistory.RetentionCapacity,retained.Length);
        Assert.Equal(1,retained[0].Sequence);
        Assert.Equal("hashing-source",retained[0].Phase);
        Assert.Equal(history.Count-(retained.Length-2),retained[1].Sequence);
        Assert.Equal(Enumerable.Range(0,retained.Length-1).Select(i=>retained[1].Sequence+i),retained.Skip(1).Select(x=>x.Sequence));
        Assert.Equal("candidate-ready",retained[^1].Phase);
        Assert.Null(retained[^1].FramesEncoded);Assert.Null(retained[^1].FramesPerSecond);Assert.Null(retained[^1].EncodeEtaSeconds);
        Assert.Throws<InvalidDataException>(()=>history.Append(Phase(next,"candidate-ready",11,finalBytes)));
    }

    [Fact]
    public void RejectsMalformedTransportBeforeMutationAndPreservesShortBoundaryHistory()
    {
        var history=new NativeCandidateProgressHistory(Max);
        Assert.Throws<InvalidDataException>(()=>history.ValidateNext(Encode(1,20,100,10)));
        Assert.Empty(history.Snapshot());
        history.Append(Phase(1,"hashing-source",0));
        var sample=Encode(2,20,100,10);
        foreach(var wrong in new[]{sample with{Sequence=1},sample with{Sequence=3},sample with{FramesEncoded=101},
            sample with{EncodeEtaSeconds=999},sample with{FramesPerSecond=double.NaN},sample with{MaximumBytes=Max+1}})
            Assert.Throws<InvalidDataException>(()=>history.ValidateNext(wrong));
        Assert.Equal(1,history.Count);
        history.Append(sample);
        Assert.Throws<InvalidDataException>(()=>history.Append(Encode(3,19,100,10)));
        Assert.Throws<InvalidDataException>(()=>history.Append(Phase(3,"reconciling",10,100)));
        Assert.Equal(new[]{Phase(1,"hashing-source",0),sample},history.Snapshot());
        var boundary=new NativeCandidateProgressHistory(Max);
        boundary.Append(Phase(1,"hashing-source",0));
        boundary.Append(Phase(2,"candidate-ready",11,100));
        Assert.Equal(2,boundary.Count);Assert.Equal(2,boundary.Snapshot().Length);
    }

    [Fact]
    public void MaliciousUnboundedRepeatedReportsRefusedEvenWithEvictedSamples()
    {
        var history=new NativeCandidateProgressHistory(Max);
        for(long i=1;i<=NativeCandidateProgressHistory.MaximumReports;i++)
            history.Append(Phase(i,"hashing-source",0));
        Assert.Equal(NativeCandidateProgressHistory.MaximumReports,history.Count);
        Assert.Equal(NativeCandidateProgressHistory.RetentionCapacity,history.Snapshot().Length);
        Assert.Throws<InvalidDataException>(()=>history.Append(Phase(history.Count+1,"hashing-source",0)));
        Assert.Equal(NativeCandidateProgressHistory.MaximumReports,history.Count);
    }
}
