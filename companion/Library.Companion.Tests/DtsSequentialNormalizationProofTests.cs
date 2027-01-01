using System.Security.Cryptography;
using System.Text;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;

// Invented compact rows; no real media, file paths, tool launch or native handles.
public sealed class DtsSequentialNormalizationProofTests
{
    static string H(char c)=>new(c,64);
    static DtsDurationReview Review()=>new(DtsDefaultDurationNormalizationProof.Algorithm,
        new("source","invented.mkv",new(10000,1,"source-id"),H('1')),
        new("candidate","invented.mkv",new(5000,2,"candidate-id"),H('2')),
        H('3'),H('4'),NativeMediaProcessor.FfmpegSha256,NativeMediaProcessor.FfprobeSha256,1,2,2,3);
    static DtsTrackObservation Track(bool output)=>new(output?3:2,1000000,"A_DTS",output?null:10666667UL,
        output?0UL:null,48000,6,H(output?'6':'5'),true,output?2:1,"dts","DTS-HD MA","5.1(side)","s32p","1/1000");
    static DtsPacketRow[] Packets(bool output)=>new[]{"0.000000","0.010000","0.021000","0.033000"}.Select((t,i)=>
        new DtsPacketRow(t,t,output||i%2==0?"0.010000":"0.011000","1024","SHA256:"+H("789a"[i]),"K__",[])).ToArray();
    static DtsFrameRow[] Frames(DtsPacketRow[] rows)=>rows.Select(x=>new DtsFrameRow(x.Pts,x.Dts,x.Pts,512,"s32p",6,"5.1(side)",["AVMatrixEncoding"])).ToArray();
    static Rf20StreamProof Raw(DtsPacketRow[] rows)=>new(1,rows.Length,Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Concat(rows.Select(x=>string.Join('|',x.Pts,x.Dts,x.Duration,x.Size,x.PayloadHash)+"\n"))))));
    static HashSet<string> Approve(DtsDurationReview review)=>[DtsDefaultDurationNormalizationProof.ReviewDigest(review)];
    static DtsSequentialSideEvidence Build(bool output,DtsPacketRow[]? packets=null,DtsFrameRow[]? frames=null,
        DtsTrackObservation? track=null,Rf20StreamProof? strictRaw=null)
    {
        var rows=packets??Packets(output);
        using var side=new DtsSequentialSideBuilder(track??Track(output),strictRaw??Raw(rows),output);
        // All packet rows are completed before any frame rows, as required by the
        // exclusive native reservation handle. No materialized row history in collector.
        foreach(var row in rows) side.ObservePacket(row);
        foreach(var row in frames??Frames(rows)) side.ObserveFrame(row);
        return side.Complete();
    }
    static DtsDurationDiagnostic Compare(DtsSequentialSideEvidence? source=null,DtsSequentialSideEvidence? candidate=null,DtsDurationReview? review=null)
    {
        var r=review??Review();
        return DtsSequentialNormalizationProof.Compare(r,Approve(r),source??Build(false),candidate??Build(true));
    }

    [Fact] public void SequentialDiagnosticExactlyMatchesPairwiseProofWithMappedStreamAndAllThreeCadences()
    {
        var review=Review();var sp=Packets(false);var cp=Packets(true);var sf=Frames(sp);var cf=Frames(cp);
        var source=Build(false,sp,sf);var candidate=Build(true,cp,cf);
        var expected=DtsDefaultDurationNormalizationProof.Compare(review,Approve(review),Track(false),Track(true),Raw(sp),Raw(cp),sp,cp,sf,cf);
        var actual=DtsSequentialNormalizationProof.Compare(review,Approve(review),Raw(sp),Raw(cp),source,candidate);
        Assert.Equal(expected,actual);
        Assert.Equal(ExecutionContract.Serialize(expected),ExecutionContract.Serialize(actual));
        Assert.Equal(1,actual.PtsDelta10ms);Assert.Equal(1,actual.PtsDelta11ms);Assert.Equal(1,actual.PtsDelta12ms);
        Assert.Equal(2,actual.Source10ms);Assert.Equal(2,actual.Source11ms);Assert.Equal(4,actual.Candidate10ms);
        Assert.Equal(Raw(sp),actual.SourceRawPackets);Assert.Equal(Raw(cp),actual.CandidateRawPackets);
        Assert.Equal(source.PacketPtsSha256,source.FramePtsSha256);Assert.Equal(source.PacketPtsSha256,candidate.PacketPtsSha256);
        Assert.Equal("0.000000",actual.FirstTimestamp);Assert.Equal("0.033000",actual.LastTimestamp);
        Assert.Equal(2048,actual.SamplesPerChannel);Assert.False(actual.Executable);Assert.False(actual.ArchiveEligible);
    }

    [Fact] public void RefusesInvalidRowsAndIncompleteOrUnmatchedFrameHistory()
    {
        var packets=Packets(true);var frames=Frames(packets);
        foreach(var bad in new[] {packets[0] with {Duration="0.011000"},packets[0] with {Pts="0",Dts="0"},
            packets[0] with {Dts="0.001000"},packets[0] with {Size="01024"},packets[0] with {PayloadHash="SHA256:"+H('A')},
            packets[0] with {Flags="___"},packets[0] with {SideData=["other"]}})
        {
            var rows=packets.ToArray();rows[0]=bad;
            Assert.ThrowsAny<Exception>(()=>Build(true,rows));
        }
        foreach(var bad in new[] {frames[0] with {Samples=511},frames[0] with {Dts="0.001000"},
            frames[0] with {BestEffort="0.001000"},frames[0] with {SampleFormat="s16p"},
            frames[0] with {Channels=2},frames[0] with {ChannelLayout="5.1"},frames[0] with {SideData=[]},
            frames[0] with {SideData=["AVMatrixEncoding","other"]}})
        {
            var rows=frames.ToArray();rows[0]=bad;
            Assert.Throws<IOException>(()=>Build(true,packets,rows));
        }
        // Same first/last and 10/11/12ms histogram, but the exact intermediate
        // frame timestamp differs. The per-side sequence digest refuses it.
        var changed=frames.ToArray();
        changed[1]=changed[1] with {Pts="0.011000",Dts="0.011000",BestEffort="0.011000"};
        Assert.Throws<IOException>(()=>Build(true,packets,changed));
        var badCadence=packets.ToArray();badCadence[3]=badCadence[3] with {Pts="0.034000",Dts="0.034000"};
        Assert.Throws<IOException>(()=>Build(true,badCadence));
        Assert.Throws<IOException>(()=>Build(true,packets,frames[..^1]));
        Assert.Throws<IOException>(()=>Build(true,packets,[..frames,frames[0]]));
        Assert.Throws<IOException>(()=>Build(true,packets,frames,strictRaw:Raw(packets) with {Sha256=H('f')}));
        Assert.Throws<IOException>(()=>Build(false,Packets(true)));
        using var closed=new DtsSequentialSideBuilder(Track(true),Raw(packets),true);
        Assert.Throws<IOException>(()=>closed.ObservePacket(packets[0] with {Flags="___"}));
        Assert.Throws<InvalidOperationException>(()=>closed.ObservePacket(packets[0]));
        Assert.Throws<InvalidOperationException>(()=>closed.Complete());
    }

    [Fact] public void RefusesCrossSideHashTimestampTrackAndApprovalChanges()
    {
        var source=Build(false);var candidate=Build(true);
        // Two internally valid sides with identical cadence histograms but shifted
        // intermediate PTS on one side must not be treated as equal.
        var shifted=Packets(true);
        shifted[1]=shifted[1] with {Pts="0.011000",Dts="0.011000"};
        Assert.Throws<IOException>(()=>Compare(source,Build(true,shifted)));
        var payload=Packets(true);payload[0]=payload[0] with {PayloadHash="SHA256:"+H('f')};
        Assert.Throws<IOException>(()=>Compare(source,Build(true,payload)));
        Assert.Throws<IOException>(()=>Compare(source,candidate with {AudioFrameSemanticSha256=H('f')}));
        Assert.Throws<IOException>(()=>Compare(source,candidate with {FramePtsSha256=H('f')}));
        Assert.Throws<IOException>(()=>Compare(source,candidate with {AudioFrames=3}));
        Assert.Throws<IOException>(()=>Compare(source,candidate with {Duration10ms=3,Duration11ms=1}));
        Assert.Throws<IOException>(()=>Compare(source,candidate with {PtsDelta10ms=2}));
        Assert.Throws<IOException>(()=>Compare(source,candidate with {Track=candidate.Track with {DefaultDuration=10666667}}));
        Assert.Throws<IOException>(()=>Compare(source,candidate with {Track=candidate.Track with {FlagLacing=null}}));
        Assert.Throws<IOException>(()=>Compare(source,candidate with {Track=candidate.Track with {TrackNumber=2}}));
        Assert.Throws<IOException>(()=>Compare(source,candidate with {Track=candidate.Track with {StreamIndex=1}}));
        Assert.Throws<IOException>(()=>Compare(source,candidate with {Track=candidate.Track with {ExplicitTimestampScale=false}}));
        Assert.Throws<IOException>(()=>Compare(source,candidate with {RawPackets=candidate.RawPackets with {Index=2}}));
        Assert.Throws<IOException>(()=>Compare(source,candidate with {RawPackets=source.RawPackets}));
        Assert.Throws<IOException>(()=>Compare(source,candidate,Review() with {Policy="other"}));
        var r=Review();
        Assert.Throws<IOException>(()=>DtsSequentialNormalizationProof.Compare(r,new HashSet<string>(),source,candidate));
        Assert.Throws<IOException>(()=>DtsSequentialNormalizationProof.Compare(r,Approve(r),
            source.RawPackets,candidate.RawPackets with {Sha256=H('f')},source,candidate));
        Assert.Throws<IOException>(()=>Build(true,track:Track(true) with {TimestampScale=1000}));
        Assert.Throws<IOException>(()=>Build(false,track:Track(false) with {DefaultDuration=10666666}));
    }
}
