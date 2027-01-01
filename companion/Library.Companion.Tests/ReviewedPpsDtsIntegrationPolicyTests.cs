using System.Text;
using System.Text.Json;
using Library.Companion;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;

public sealed class ReviewedPpsDtsIntegrationPolicyTests
{
    static string H(char c) => new(c, 64);
    static WorkerSource Candidate() => new("stage", "invented-hevc.mkv", new(2048, 1, "invented-output"), H('a'));
    static AvcUnspecifiedSourceReview Review() => new(new("source", "invented.mkv", new(4096, 1, "invented-source"), H('b')),
        1, 1, ["eng"], [new(1, "eng", "main"), new(2, "eng", "subtitle")], true);
    static JsonElement Probe(bool output, string color = "unknown", string range = "tv", string chroma = "left",
        string sar = "1:1", string chapterTitle = "invented", string audioCodec = "dts", int forced = 1,
        string audioLanguage = "eng") =>
        JsonSerializer.SerializeToElement(new
        {
            @format = new { format_name = "matroska,webm", duration = "1.000000" },
            streams = new object[]
            {
                new { index = 0, codec_type = "video", codec_name = output ? "hevc" : "h264", profile = output ? "Main" : "High",
                    pix_fmt = "yuv420p", field_order = "progressive", width = 1920, height = 1080,
                    sample_aspect_ratio = sar, r_frame_rate = "24/1", color_range = range, color_primaries = color,
                    color_transfer = color, color_space = color, chroma_location = chroma, extradata_hash = "SHA256:" + H('c'),
                    disposition = new { @default = 0 } },
                new { index = 1, codec_type = "audio", codec_name = audioCodec, sample_rate = "48000", channels = 2,
                    sample_fmt = "s16", disposition = new { @default = 1 }, tags = new { language = audioLanguage } },
                new { index = 2, codec_type = "subtitle", codec_name = "subrip", disposition = new { forced },
                    tags = new { language = "eng" } }
            },
            chapters = new[] { new { start_time = "0.000000", end_time = "1.000000", tags = new { title = chapterTitle } } }
        });
    static AvcUnspecifiedSourceProof Source(JsonElement probe)
    {
        var review = Review();
        SelectedStream[] selected = [new(0, "video", "h264", "", []), new(1, "audio", "dts", "eng", ["default"]),
            new(2, "subtitle", "subrip", "eng", ["forced"])];
        return new(AvcUnspecifiedProofPolicy.Algorithm, AvcUnspecifiedProofPolicy.Digest(review), review.Source,
            NativeMediaProcessor.FfmpegSha256, NativeMediaProcessor.FfprobeSha256, AvcUnspecifiedProofPolicy.Digest(probe), H('2'),
            0, selected, 3, "1:1",
            new(1,1,"V_MPEG4/ISO/AVC",H('c'),H('d'),H('e'),4,1920,1080,"absent","matrix=absent;transfer=absent;primaries=absent",
                H('f'),20,4096,40,100,3,24,2000,H('1'),24,H('2')),
            new(H('3'),2500,27,1,1,24,0,H('4'),"inferred-limited","omitted-unspecified",1920,1080,H('d'),H('e'),24,H('2')),
            new(24,2000,H('7'),H('1')),new(24,H('5'),H('6')),[new(1,20,H('8')),new(2,1,H('9'))]);
    }

    static HevcMatroskaColourProof Container() => new(1,1,"V_MPEGH/ISO/HEVC",H('c'),H('d'),H('e'),H('f'),
        4,1920,1080,"broadcast-limited","matrix=absent;transfer=absent;primaries=absent",H('1'),20,2048,40,100,
        3,24,1000,H('2'),24,H('3'),"explicit-left");
    static HevcBitstreamProof Bits() => new(H('4'),1500,27,1,1,1,24,0,H('5'),"explicit-limited","explicit-unspecified",
        1920,1080,H('d'),H('e'),H('f'),24,H('3'),"inferred-left");


    static (AvcReviewedPpsSourceReview Review, AvcReviewedPpsSourceProof Source, string Sha,
        HevcUnspecifiedOutputProof Output, DtsDurationDiagnostic Dts) Fixture()
    {
        var sr = new AvcReviewedPpsSourceReview(Review(), AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm);
        var source = Source(Probe(false)) with { Algorithm = AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm };
        var pps = new AvcReviewedPpsEvidence(source.Container.PpsSha256, 2, H('a'), 1, H('b'), 24, H('c'));
        var proof = new AvcReviewedPpsSourceProof(AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm,
            AvcUnspecifiedProofPolicy.Digest(sr), source, pps, pps);
        var sha = AvcUnspecifiedProofPolicy.Digest(proof);
        var candidate = Candidate() with { RelativePath = "invented-hevc.mkv.partial" };
        var output = new HevcUnspecifiedOutputProof(HevcUnspecifiedOutputPolicy.ReviewedPpsAlgorithm,
            AvcUnspecifiedProofPolicy.Digest(new HevcUnspecifiedOutputReview(sr.Review, sha, candidate)),
            sha, source.Source, candidate, NativeMediaProcessor.FfmpegSha256, NativeMediaProcessor.FfprobeSha256,
            H('d'), H('e'), Container(), Bits(), new(24,1000,H('a'),H('2')),
            new(24,H('b'),source.Frames.SemanticSha256), [source.CopiedPackets[0] with { Sha256 = H('7') },source.CopiedPackets[1]]);
        var strict = ReviewedPpsDtsIntegrationPolicy.BuildStrictDiagnostic(sr, proof, sha, output);
        var review = new DtsDurationReview(DtsDefaultDurationNormalizationProof.Algorithm, source.Source, candidate,
            sha, AvcUnspecifiedProofPolicy.Digest(strict), output.FfmpegSha256, output.FfprobeSha256, 1, 1, 2, 2);
        DtsTrackObservation Track(bool dst) => new(2,1000000,"A_DTS",dst?null:10666667UL,dst?0UL:null,
            48000,6,H(dst?'6':'5'),true,1,"dts","DTS-HD MA","5.1(side)","s32p","1/1000");
        var dts = new DtsDurationDiagnostic(review.Policy,DtsDefaultDurationNormalizationProof.ReviewDigest(review),review,
            source.Source,candidate,Track(false),Track(true),source.CopiedPackets[0],output.CopiedPackets[0],
            H('4'),20,10,10,20,8,10,1,H('5'),20,10240,"0.000000","0.202000");
        return (sr,proof,sha,output,dts);
    }

    [Fact] public void SoleMappedDtsMismatchRequiresExactBoundReceipt()
    {
        var f=Fixture();
        Assert.Equal((0,1,1),ReviewedPpsDtsIntegrationPolicy.SelectMismatch(f.Source.Core,f.Output.Candidate,
            f.Output.Container,f.Output.Bitstream,f.Output.VideoPackets,f.Output.Frames,f.Output.CopiedPackets));
        var strict=ReviewedPpsDtsIntegrationPolicy.BuildStrictDiagnostic(f.Review,f.Source,f.Sha,f.Output);
        Assert.Equal(new[]{"copiedPackets[0].sha256"},strict.Mismatches);
        Assert.False(strict.FullDecodePerformed);
        ReviewedPpsDtsIntegrationPolicy.ValidateReceipt(f.Review,f.Source,f.Sha,f.Output,f.Dts,AvcUnspecifiedProofPolicy.Digest(f.Dts));
        Assert.Throws<IOException>(()=>HevcUnspecifiedOutputPolicy.Match(f.Source.Core,f.Output.Candidate,f.Output.Container,
            f.Output.Bitstream,f.Output.VideoPackets,f.Output.Frames,f.Output.CopiedPackets));
    }

    [Fact] public void ImmutableOptInAndWrapperBindingNeverChangesLegacyDigestOrAuthorizesOtherMismatches()
    {
        var f=Fixture();
        var historic=new ReviewedPpsCandidateCommand(f.Review,f.Sha,Guid.NewGuid().ToString("N"),"stage",ReviewedPpsCandidatePolicy.Cpu,true);
        var historicJson=ExecutionContract.Serialize(historic);
        Assert.DoesNotContain("dtsDurationPolicy",historicJson);
        Assert.Equal(ExecutionContract.Serialize(new { sourceReview=historic.SourceReview,sourceProofSha256=historic.SourceProofSha256,
            jobId=historic.JobId,targetRootId=historic.TargetRootId,profile=historic.Profile,confirmFullTitle=historic.ConfirmFullTitle }),historicJson);
        var opted=historic with { DtsDurationPolicy=DtsDefaultDurationNormalizationProof.Algorithm };
        var oldApproval=new HashSet<string>{ReviewedPpsCandidatePolicy.Digest(historic)};
        var newApproval=new HashSet<string>{ReviewedPpsCandidatePolicy.Digest(opted)};
        Assert.NotEqual(ReviewedPpsCandidatePolicy.Digest(historic),ReviewedPpsCandidatePolicy.Digest(opted));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.Validate(opted,oldApproval));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.Validate(historic,newApproval));
        ReviewedPpsCandidatePolicy.Validate(opted,newApproval);
        var unknown=opted with { DtsDurationPolicy="invented-duration-tolerance" };
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.Validate(unknown,new HashSet<string>{ReviewedPpsCandidatePolicy.Digest(unknown)}));

        var wrapper=new HevcReviewedPpsOutputProof(HevcUnspecifiedOutputPolicy.ReviewedPpsAlgorithm,
            f.Output.ReviewSha256,f.Sha,f.Output);
        Assert.DoesNotContain("dtsNormalization",ExecutionContract.Serialize(wrapper));
        var qualified=wrapper with { DtsNormalization=f.Dts,DtsNormalizationSha256=AvcUnspecifiedProofPolicy.Digest(f.Dts) };
        void Match(HevcReviewedPpsOutputProof proof,string? policy)=>
            HevcUnspecifiedOutputPolicy.MatchReviewedPpsOutput(f.Review,f.Source,f.Sha,f.Output.Candidate,proof,policy);
        Assert.Throws<IOException>(()=>Match(wrapper,null));
        Assert.Throws<IOException>(()=>Match(wrapper,DtsDefaultDurationNormalizationProof.Algorithm));
        Assert.Throws<IOException>(()=>Match(qualified,null));
        Assert.Throws<IOException>(()=>Match(qualified,"invented-duration-tolerance"));
        Match(qualified,DtsDefaultDurationNormalizationProof.Algorithm);
        Assert.Throws<IOException>(()=>Match(qualified with { DtsNormalizationSha256=H('0') },DtsDefaultDurationNormalizationProof.Algorithm));
        Assert.Throws<IOException>(()=>Match(qualified with { DtsNormalization=null },DtsDefaultDurationNormalizationProof.Algorithm));
        Assert.Throws<IOException>(()=>Match(qualified with { Core=f.Output with
            {Frames=f.Output.Frames with {SemanticSha256=H('0')}} },DtsDefaultDurationNormalizationProof.Algorithm));
    }

    [Fact] public void RejectsChangedDigestsMetadataCountersAndIdentityEvenWithFreshEvidenceDigest()
    {
        var f=Fixture();
        void Check(DtsDurationDiagnostic d,string? sha=null)=>ReviewedPpsDtsIntegrationPolicy.ValidateReceipt(
            f.Review,f.Source,f.Sha,f.Output,d,sha??AvcUnspecifiedProofPolicy.Digest(d));
        Assert.Throws<IOException>(()=>Check(f.Dts,H('0')));
        foreach(var bad in new[]{
            f.Dts with { ReviewSha256=H('0') }, f.Dts with { ArchiveEligible=true }, f.Dts with { Executable=true },
            f.Dts with { Candidate=f.Dts.Candidate with { Sha256=H('0') } },
            f.Dts with { SourceTrack=f.Dts.SourceTrack with { DefaultDuration=10666666 } },
            f.Dts with { SourceTrack=f.Dts.SourceTrack with { FlagLacing=1 } },
            f.Dts with { CandidateTrack=f.Dts.CandidateTrack with { DefaultDuration=10666667 } },
            f.Dts with { CandidateTrack=f.Dts.CandidateTrack with { Profile="DTS" } },
            f.Dts with { CandidateTrack=f.Dts.CandidateTrack with { TimestampScale=1000 } },
            f.Dts with { CandidateTrack=f.Dts.CandidateTrack with { RawMetadataSha256=f.Dts.SourceTrack.RawMetadataSha256 } },
            f.Dts with { SourceRawPackets=f.Dts.SourceRawPackets with { Sha256=H('0') } },
            f.Dts with { CandidateRawPackets=f.Dts.CandidateRawPackets with { Count=19 } },
            f.Dts with { Source10ms=11 }, f.Dts with { PtsDelta12ms=2 },
            f.Dts with { AudioFrames=19 }, f.Dts with { SamplesPerChannel=512 }, f.Dts with { LastTimestamp="0.203000" },
            f.Dts with { FirstTimestamp="0.000001" }
        }) Assert.Throws<IOException>(()=>Check(bad));
        var changed=f.Dts.Review with { DiagnosticSha256=H('0') };
        Assert.Throws<IOException>(()=>Check(f.Dts with { Review=changed,ReviewSha256=DtsDefaultDurationNormalizationProof.ReviewDigest(changed) }));
        changed=f.Dts.Review with { CandidateIndex=2 };
        Assert.Throws<IOException>(()=>Check(f.Dts with { Review=changed,ReviewSha256=DtsDefaultDurationNormalizationProof.ReviewDigest(changed) }));
        Assert.Throws<ArgumentException>(()=>Check(f.Dts with { PacketSemanticSha256="bad" }));
    }

    [Fact] public async Task RetainedReviewRefusesChangedHistoryAndEvidenceBeforeAnyRootAccess()
    {
        var f=Fixture();
        var historic=new ReviewedPpsCandidateCommand(f.Review,f.Sha,Guid.NewGuid().ToString("N"),"stage",
            ReviewedPpsCandidatePolicy.Cpu,true);
        var candidate=f.Output.Candidate with { RelativePath=ReviewedPpsCandidatePolicy.Destination(historic)+".partial" };
        var core=f.Output with { Candidate=candidate,ReviewSha256=AvcUnspecifiedProofPolicy.Digest(
            new HevcUnspecifiedOutputReview(f.Review.Review,f.Sha,candidate)) };
        var strict=ReviewedPpsDtsIntegrationPolicy.BuildStrictDiagnostic(f.Review,f.Source,f.Sha,core);
        string strictSha=AvcUnspecifiedProofPolicy.Digest(strict);
        var dtsReview=f.Dts.Review with { Candidate=candidate,DiagnosticSha256=strictSha };
        var dts=f.Dts with { Candidate=candidate,Review=dtsReview,ReviewSha256=DtsDefaultDurationNormalizationProof.ReviewDigest(dtsReview) };
        var review=new RetainedReviewedPpsRequalificationReview(WindowsHevcUnspecifiedOutputInspector.RetainedRequalificationAlgorithm,
            historic,ReviewedPpsCandidatePolicy.Digest(historic),candidate,f.Sha,strictSha,AvcUnspecifiedProofPolicy.Digest(dts),
            DtsDefaultDurationNormalizationProof.Algorithm);
        string absent=Path.Combine(Path.GetTempPath(),"invented-never-create-"+Guid.NewGuid().ToString("N"));
        var configuration=new WindowsWorkerConfiguration(Path.Combine(absent,"state"),
            [new("source",Path.Combine(absent,"source"),"source"),new("stage",Path.Combine(absent,"stage"),"staging")]);
        var inspector=new WindowsHevcUnspecifiedOutputInspector(configuration,Path.Combine(absent,"tools"));
        Task Check(RetainedReviewedPpsRequalificationReview r,AvcReviewedPpsSourceProof p,HevcReviewedPpsDiagnosticEvidence s,
            DtsDurationDiagnostic d,IReadOnlySet<string>? approvals=null)=>inspector.RequalifyRetainedReviewedPpsAsync(
                r,p,s,d,approvals??new HashSet<string>{AvcUnspecifiedProofPolicy.Digest(r)},CancellationToken.None);
        await Assert.ThrowsAsync<IOException>(()=>Check(review,f.Source,strict,dts,new HashSet<string>{H('0')}));
        await Assert.ThrowsAsync<IOException>(()=>Check(review with {Algorithm="unqualified"},f.Source,strict,dts));
        await Assert.ThrowsAsync<IOException>(()=>Check(review with {Candidate=candidate with {RelativePath="different.mkv.partial"}},f.Source,strict,dts));
        await Assert.ThrowsAsync<IOException>(()=>Check(review with {HistoricalCommandSha256=H('0')},f.Source,strict,dts));
        var opted=historic with {DtsDurationPolicy=DtsDefaultDurationNormalizationProof.Algorithm};
        await Assert.ThrowsAsync<IOException>(()=>Check(review with {HistoricalCommand=opted,
            HistoricalCommandSha256=ReviewedPpsCandidatePolicy.Digest(opted)},f.Source,strict,dts));
        await Assert.ThrowsAsync<IOException>(()=>Check(review,f.Source with {Executable=true},strict,dts));
        await Assert.ThrowsAsync<IOException>(()=>Check(review,f.Source,strict with {FullDecodePerformed=true},dts));
        await Assert.ThrowsAsync<IOException>(()=>Check(review,f.Source,strict,dts with {SamplesPerChannel=1}));
        var forgedStrict=strict with {Mismatches=["copiedPackets[1].sha256"]};
        var forgedSha=AvcUnspecifiedProofPolicy.Digest(forgedStrict);
        var forgedReview=dtsReview with {DiagnosticSha256=forgedSha};
        var forgedDts=dts with {Review=forgedReview,ReviewSha256=DtsDefaultDurationNormalizationProof.ReviewDigest(forgedReview)};
        await Assert.ThrowsAsync<IOException>(()=>Check(review with {StrictDiagnosticSha256=forgedSha,
            DtsNormalizationSha256=AvcUnspecifiedProofPolicy.Digest(forgedDts)},f.Source,forgedStrict,forgedDts));
        Assert.False(Directory.Exists(absent));
    }

    [Fact] public void RejectsNonDtsAndAdditionalMismatches()
    {
        var f=Fixture();
        void Check(AvcUnspecifiedSourceProof s,HevcUnspecifiedOutputProof o)=>ReviewedPpsDtsIntegrationPolicy.SelectMismatch(
            s,o.Candidate,o.Container,o.Bitstream,o.VideoPackets,o.Frames,o.CopiedPackets);
        Assert.Throws<IOException>(()=>Check(f.Source.Core with {SelectedStreams=f.Source.Core.SelectedStreams.Select(
            x=>x.Type=="audio"?x with {Codec="aac"}:x).ToArray()},f.Output));
        foreach(var bad in new[]{
            f.Output with { CopiedPackets=f.Source.Core.CopiedPackets },
            f.Output with { CopiedPackets=[f.Output.CopiedPackets[0] with {Count=19},f.Output.CopiedPackets[1]] },
            f.Output with { CopiedPackets=[f.Output.CopiedPackets[0],f.Output.CopiedPackets[1] with {Sha256=H('0')}] },
            f.Output with { CopiedPackets=[f.Source.Core.CopiedPackets[0],f.Output.CopiedPackets[1] with {Sha256=H('0')}] },
            f.Output with { Frames=f.Output.Frames with {SemanticSha256=H('0')} },
            f.Output with { Bitstream=f.Output.Bitstream with {RangeEvidence="full"} },
            f.Output with { Container=f.Output.Container with {VideoBlockCount=23} }
        }) Assert.Throws<IOException>(()=>Check(f.Source.Core,bad));
    }
}
