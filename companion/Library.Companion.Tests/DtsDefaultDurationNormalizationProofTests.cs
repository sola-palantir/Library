using System.Security.Cryptography;
using System.Text;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;
public sealed class DtsDefaultDurationNormalizationProofTests
{
    static string H(char c)=>new(c,64);
    static DtsDurationReview Review()=>new(DtsDefaultDurationNormalizationProof.Algorithm,
        new("source","invented.mkv",new(10000,1,"source-id"),H('1')),
        new("candidate","invented.mkv",new(5000,2,"candidate-id"),H('2')),
        H('3'),H('4'),NativeMediaProcessor.FfmpegSha256,NativeMediaProcessor.FfprobeSha256,1,1,2,2);
    static DtsTrackObservation Track(bool output)=>new(2,1000000,"A_DTS",output?null:10666667UL,
        output?0UL:null,48000,6,H(output?'6':'5'),true,1,"dts","DTS-HD MA","5.1(side)","s32p","1/1000");
    static DtsPacketRow[] Packets(bool output)=> new[]{"0.000000","0.011000","0.021000"}.Select((t,i)=>
        new DtsPacketRow(t,t,output||i==1?"0.010000":"0.011000","1024","SHA256:"+H((char)('7'+i)),"K__",[])).ToArray();
    static DtsFrameRow[] Frames()=>Packets(false).Select(x=>new DtsFrameRow(x.Pts,x.Dts,x.Pts,512,"s32p",6,"5.1(side)",["AVMatrixEncoding"])).ToArray();
    static Rf20StreamProof Raw(DtsPacketRow[] rows)=>
        new(1,rows.Length,Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(rows.Select(x=>
            string.Join('|',x.Pts,x.Dts,x.Duration,x.Size,x.PayloadHash)+"\n"))))));
    static DtsDurationDiagnostic Check(DtsDurationReview? review=null,DtsTrackObservation? source=null,DtsTrackObservation? candidate=null,
        DtsPacketRow[]? sourcePackets=null,DtsPacketRow[]? candidatePackets=null,DtsFrameRow[]? sourceFrames=null,DtsFrameRow[]? candidateFrames=null,
        Rf20StreamProof? sourceRaw=null,Rf20StreamProof? candidateRaw=null,bool approved=true)
    {
        var r=review??Review();var sp=sourcePackets??Packets(false);var cp=candidatePackets??Packets(true);
        return DtsDefaultDurationNormalizationProof.Compare(r,approved?new HashSet<string>{DtsDefaultDurationNormalizationProof.ReviewDigest(r)}:new HashSet<string>(),
            source??Track(false),candidate??Track(true),sourceRaw??Raw(sp),candidateRaw??Raw(cp),
            sp,cp,sourceFrames??Frames(),candidateFrames??Frames());
    }
    [Fact] public void ExactInventedTransitionPreservesRawHashesAndSeparateEvidence()
    {
        var d=Check();Assert.Equal(3,d.Packets);Assert.Equal(1,d.Source10ms);Assert.Equal(2,d.Source11ms);
        Assert.Equal(1,d.PtsDelta10ms);Assert.Equal(1,d.PtsDelta11ms);Assert.Equal(0,d.PtsDelta12ms);
        Assert.Equal(1536,d.SamplesPerChannel);Assert.Equal("0.000000",d.FirstTimestamp);Assert.Equal("0.021000",d.LastTimestamp);
        Assert.Equal(Raw(Packets(false)),d.SourceRawPackets);Assert.Equal(Raw(Packets(true)),d.CandidateRawPackets);
        Assert.False(d.Executable);Assert.False(d.ArchiveEligible);
    }
    [Fact] public void ExactObserved12msStepMatchesOnBothSidesButNoTimingTolerance()
    {
        var sp=Packets(false);var cp=Packets(true);var sf=Frames();var cf=Frames();
        // The observed sequence 0.159 -> 0.171 has a 12ms step in BOTH
        // files; the test uses invented timestamps with the same delta.
        sp[2]=sp[2] with {Pts="0.023000",Dts="0.023000"};
        cp[2]=cp[2] with {Pts="0.023000",Dts="0.023000"};
        sf[2]=sf[2] with {Pts="0.023000",Dts="0.023000",BestEffort="0.023000"};
        cf[2]=cf[2] with {Pts="0.023000",Dts="0.023000",BestEffort="0.023000"};
        var d=Check(sourcePackets:sp,candidatePackets:cp,sourceFrames:sf,candidateFrames:cf);
        Assert.Equal(1,d.PtsDelta12ms);Assert.Equal(1,d.PtsDelta11ms);Assert.Equal(0,d.PtsDelta10ms);
        Assert.Equal("0.023000",d.LastTimestamp);
        // A step inside the allowed source shape is still refused if the
        // candidate shifts even one tick relative to the exact source.
        Assert.Throws<IOException>(()=>Check(sourcePackets:sp,candidatePackets:Packets(true),sourceFrames:sf,candidateFrames:Frames()));
        foreach(var t in new[]{"0.020000","0.024000"})
        {
            sp[2]=sp[2] with {Pts=t,Dts=t};cp[2]=cp[2] with {Pts=t,Dts=t};
            sf[2]=sf[2] with {Pts=t,Dts=t,BestEffort=t};cf[2]=cf[2] with {Pts=t,Dts=t,BestEffort=t};
            Assert.Throws<IOException>(()=>Check(sourcePackets:sp,candidatePackets:cp,sourceFrames:sf,candidateFrames:cf));
        }
    }
    [Fact] public void RefusesWrongApprovalTrackAndRawEvidence()
    {
        Assert.Throws<IOException>(()=>Check(approved:false));
        Assert.Throws<IOException>(()=>Check(review:Review() with {Policy="other"}));
        Assert.Throws<IOException>(()=>Check(source:Track(false) with {DefaultDuration=10666666}));
        Assert.Throws<IOException>(()=>Check(source:Track(false) with {ExplicitTimestampScale=false}));
        Assert.Throws<IOException>(()=>Check(candidate:Track(true) with {DefaultDuration=10666667}));
        Assert.Throws<IOException>(()=>Check(candidate:Track(true) with {FlagLacing=null}));
        Assert.Throws<IOException>(()=>Check(candidate:Track(true) with {TimestampScale=1000}));
        Assert.Throws<IOException>(()=>Check(source:Track(false) with {TimestampScale=1000}));
        Assert.Throws<IOException>(()=>Check(candidate:Track(true) with {ExplicitTimestampScale=false}));
        Assert.Throws<IOException>(()=>Check(candidate:Track(true) with {Profile="DTS"}));
        Assert.Throws<IOException>(()=>Check(candidate:Track(true) with {SampleRate=44100}));
        Assert.Throws<IOException>(()=>Check(candidate:Track(true) with {StreamIndex=2}));
        Assert.Throws<IOException>(()=>Check(sourceRaw:Raw(Packets(false)) with {Sha256=H('a')}));
    }
    [Fact] public void RefusesEveryUnapprovedPacketOrFrameChange()
    {
        var p=Packets(true);var f=Frames();
        foreach(var bad in new[] {p[0] with {Duration="0.009000"},p[0] with {Duration="0.011000"},
            p[0] with {Pts="0.001000"},p[0] with {Dts="0.001000"},p[0] with {Size="1025"},
            p[0] with {PayloadHash="SHA256:"+H('b')},p[0] with {Flags="___"},p[0] with {SideData=["anything"]}})
        {var q=p.ToArray();q[0]=bad;Assert.Throws<IOException>(()=>Check(candidatePackets:q));}
        foreach(var bad in new[]{f[0] with {Samples=511},f[0] with {Pts="0.001000"},f[0] with {Dts="0.001000"},
            f[0] with {BestEffort="0.001000"},f[0] with {Channels=2},f[0] with {ChannelLayout="5.1"},f[0] with {SampleFormat="s16p"},
            f[0] with {SideData=[]},f[0] with {SideData=["AVMatrixEncoding","other"]}})
        {var q=f.ToArray();q[0]=bad;Assert.Throws<IOException>(()=>Check(candidateFrames:q));}
        Assert.Throws<IOException>(()=>Check(candidateFrames:f[..^1]));
        Assert.Throws<IOException>(()=>Check(sourceFrames:[..f,f[0]]));
    }

    static byte[] E(uint id,params byte[] body)
    {
        var bytes=BitConverter.GetBytes(id).Reverse().SkipWhile(x=>x==0).ToArray();
        if(body.Length>=127)throw new ArgumentException("test element too large");
        return [..bytes,(byte)(128|body.Length),..body];
    }
    static byte[] Cat(params byte[][] parts)=>parts.SelectMany(x=>x).ToArray();
    static MemoryStream Container(bool output,bool duplicate=false,bool omitScale=false,
        byte number=2,byte firstNumber=1,byte type=2)
    {
        var scale=omitScale?[]:E(0x2ad7b1,0x0f,0x42,0x40);
        var audio=E(0xe1,Cat(E(0xb5,0x47,0x3b,0x80,0),E(0x9f,6)));
        var track=E(0xae,Cat(E(0xd7,number),E(0x83,type),E(0x86,"A_DTS"u8.ToArray()),
            output?E(0x9c,0):E(0x23e383,0xa2,0xc2,0xab), duplicate?E(0xd7,number):[],audio));
        return new(Cat(E(0x1a45dfa3,0),E(0x18538067,Cat(E(0x1549a966,scale),
            E(0x1654ae6b,Cat(E(0xae,E(0xd7,firstNumber)),track))))));
    }
    [Fact] public void RawMatroskaReaderDistinguishesDefaultAbsentAndExplicitScaleAndLacing()
    {
        using var a=Container(false);using var b=Container(true);
        var s=DtsRawMatroskaTrackReader.Read(a,1,2);var c=DtsRawMatroskaTrackReader.Read(b,1,2);
        Assert.Equal(1000000UL,s.TimestampScale);Assert.Equal(1000000UL,c.TimestampScale);
        Assert.True(s.ExplicitTimestampScale);Assert.True(c.ExplicitTimestampScale);
        using var omitted=Container(false,omitScale:true);
        var implicitScale=DtsRawMatroskaTrackReader.Read(omitted,1,2);
        Assert.Equal(1000000UL,implicitScale.TimestampScale);Assert.False(implicitScale.ExplicitTimestampScale);
        Assert.Equal(10666667UL,s.DefaultDuration);Assert.Null(c.DefaultDuration);
        Assert.Null(s.FlagLacing);Assert.Equal(0UL,c.FlagLacing);
        Assert.Equal(48000,s.SampleRate);Assert.Equal(6,s.Channels);Assert.Equal("A_DTS",s.CodecId);
        Assert.NotEqual(s.RawMetadataSha256,c.RawMetadataSha256);
        using var dup=Container(false,true);Assert.Throws<IOException>(()=>DtsRawMatroskaTrackReader.Read(dup,1,2));
    }
    [Fact] public void RawMatroskaReaderDerivesExactPositiveTrackNumberWithoutWeakeningOrdinalBinding()
    {
        using var file=Container(false,number:19,firstNumber:7);
        file.Position=5;
        var derived=DtsRawMatroskaTrackReader.Read(file,1);
        Assert.Equal(5,file.Position);
        Assert.Equal(19,derived.Number);
        Assert.Equal(1,derived.Ordinal);
        Assert.Equal(DtsRawMatroskaTrackReader.Read(file,1,19),derived);
        Assert.Throws<IOException>(()=>DtsRawMatroskaTrackReader.Read(file,1,2));
        Assert.Equal(5,file.Position);
        Assert.Throws<IOException>(()=>DtsRawMatroskaTrackReader.Read(file,1,0));
        Assert.Throws<IOException>(()=>DtsRawMatroskaTrackReader.Read(file,-1));
        Assert.Throws<IOException>(()=>DtsRawMatroskaTrackReader.Read(file,2));
        Assert.Equal(5,file.Position);
        using var duplicateNumber=Container(false,number:7,firstNumber:7);
        using var duplicateElement=Container(false,duplicate:true);
        using var zeroNumber=Container(false,number:0);
        using var zeroOtherNumber=Container(false,firstNumber:0);
        using var notAudio=Container(false,type:1);
        foreach(var invalid in new[]{duplicateNumber,duplicateElement,zeroNumber,zeroOtherNumber,notAudio})
        {
            invalid.Position=4;
            Assert.Throws<IOException>(()=>DtsRawMatroskaTrackReader.Read(invalid,1));
            Assert.Equal(4,invalid.Position);
        }
    }

    [Fact] public void NativeCompactParserRejectsUnknownFieldsDuplicateRowsAndWrongTrack()
    {
        string p="packet|stream_index=1|pts_time=0.000000|dts_time=0.000000|duration_time=0.011000|size=1024|data_hash=SHA256:"+H('7')+"|flags=K__";
        Assert.Equal(Packets(false)[0].PayloadHash,DtsNativeProofRows.Packet(p,1).PayloadHash);
        foreach(var bad in new[]{p+"|stream_index=1",p+"|side_data_type=foo",p.Replace("stream_index=1","stream_index=2"),p.Replace("|flags=K__","")})
            Assert.Throws<IOException>(()=>DtsNativeProofRows.Packet(bad,1));
        string f="frame|stream_index=1|pts_time=0.000000|pkt_dts_time=0.000000|best_effort_timestamp_time=0.000000|nb_samples=512|sample_fmt=s32p|channels=6|channel_layout=5.1(side)|side_datum/avmatrixencoding:side_data_type=AVMatrixEncoding";
        Assert.Equal(512,DtsNativeProofRows.Frame(f,1).Samples);
        foreach(var bad in new[]{f+"|side_data_type=foo",f.Replace("512","511"),f.Replace("AVMatrixEncoding","other"),f.Replace("stream_index=1","stream_index=2")})
            Assert.Throws<IOException>(()=>DtsNativeProofRows.Frame(bad,1));
    }
    [Fact] public async Task BoundedSinkRejectsTruncatedRowsAndStreamsAcrossChunkBoundaries()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var sink=new DtsProofRowSink<string>(s=>s,timeout.Token);
        await sink.WriteAsync("row1\nro"u8.ToArray(),timeout.Token);
        await sink.WriteAsync("w2\n"u8.ToArray(),timeout.Token);sink.Complete();
        Assert.Equal(new[]{"row1","row2"},sink.ReadRows());
        using var bad=new DtsProofRowSink<string>(s=>s,timeout.Token);
        await bad.WriteAsync("unterminated"u8.ToArray(),timeout.Token);bad.Complete();
        Assert.ThrowsAny<Exception>(()=>bad.ReadRows().ToArray());
    }
}
