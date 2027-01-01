using System.Security.Cryptography;
using System.Text;
using Library.Companion;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;

// Structural invented proofs only. No media, file handles, or publication is
// involved. The final-path evidence is independently assembled from invented
// rows/observations; Compare is never used to manufacture its own inputs.
public sealed class ReviewedPpsDtsFinalPathPolicyTests
{
    const string DiagnosticAlgorithm = "hevc-reviewed-pps-readonly-mismatch-diagnostic-v1";
    static string H(char value) => new(value,64);
    static string D<T>(T value)=>ReviewedPpsCandidateContract.Digest(value);
    static DtsTrackObservation Track(bool output)=>new(2,1000000,"A_DTS",output?null:10666667UL,output?0UL:null,
        48000,6,H(output?'6':'5'),true,1,"dts","DTS-HD MA","5.1(side)","s32p","1/1000");
    static DtsPacketRow[] Packets(bool output)=>new[]{"0.000000","0.011000","0.021000"}.Select((t,i)=>
        new DtsPacketRow(t,t,output||i==1?"0.010000":"0.011000","1024","SHA256:"+H((char)('7'+i)),"K__",[])).ToArray();
    static DtsFrameRow[] Frames()=>Packets(false).Select(x=>new DtsFrameRow(x.Pts,x.Dts,x.Pts,512,"s32p",6,"5.1(side)",["AVMatrixEncoding"])).ToArray();
    static Rf20StreamProof Raw(DtsPacketRow[] rows)=>new(1,rows.Length,Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Concat(rows.Select(x=>string.Join('|',x.Pts,x.Dts,x.Duration,x.Size,x.PayloadHash)+"\n"))))));

    static AvcReviewedPpsSourceProof Source(AvcReviewedPpsSourceReview review)
    {
        SelectedStream[] selected=[new(0,"video","h264","",[]),new(1,"audio","dts","eng",["default"]),new(2,"subtitle","subrip","eng",["forced"])];
        var core=new AvcUnspecifiedSourceProof(AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm,D(review.Review),review.Review.Source,
            NativeMediaProcessor.FfmpegSha256,NativeMediaProcessor.FfprobeSha256,H('1'),H('2'),0,selected,3,"1:1",
            new(1,1,"V_MPEG4/ISO/AVC",H('c'),H('d'),H('e'),4,1920,1080,"absent","matrix=absent;transfer=absent;primaries=absent",
                H('f'),20,4096,40,100,3,24,2000,H('1'),24,H('2')),
            new(H('3'),2500,27,1,1,24,0,H('4'),"inferred-limited","omitted-unspecified",1920,1080,H('d'),H('e'),24,H('2')),
            new(24,2000,H('7'),H('1')),new(24,H('5'),H('6')),[Raw(Packets(false)),new(2,1,H('9'))]);
        var pps=new AvcReviewedPpsEvidence(core.Container.PpsSha256,2,H('a'),1,H('b'),24,H('c'));
        return new(AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm,D(review),core,pps,pps);
    }
    static HevcMatroskaColourProof Container()=>new(1,1,"V_MPEGH/ISO/HEVC",H('c'),H('d'),H('e'),H('f'),
        4,1920,1080,"broadcast-limited","matrix=absent;transfer=absent;primaries=absent",H('1'),20,2048,40,100,
        3,24,1000,H('2'),24,H('3'),"explicit-left");
    static HevcBitstreamProof Bits()=>new(H('4'),1500,27,1,1,1,24,0,H('5'),"explicit-limited","explicit-unspecified",
        1920,1080,H('d'),H('e'),H('f'),24,H('3'),"inferred-left");
    static HevcReviewedPpsDiagnosticEvidence Strict(ReviewedPpsCandidateCommand command,HevcUnspecifiedOutputProof core)
    {
        // Independent expected strict record formula, not BuildStrictDiagnostic
        // or any of the final policy's rebinding/helper code.
        var review=new HevcReviewedPpsDiagnosticReview(DiagnosticAlgorithm,command.SourceReview,command.SourceProofSha256,core.Candidate);
        return new(DiagnosticAlgorithm,D(review),command.SourceProofSha256,core.Source,core.Candidate,core.FfmpegSha256,
            core.FfprobeSha256,core.ProbeSha256,core.ChapterSha256,core.Container,core.Bitstream,core.VideoPackets,core.Frames,
            core.CopiedPackets,["copiedPackets[0].sha256"]);
    }
    static HevcReviewedPpsOutputProof Wrap(ReviewedPpsCandidateCommand command,AvcReviewedPpsSourceProof source,WorkerSource candidate,
        Func<HevcUnspecifiedOutputProof,HevcUnspecifiedOutputProof>? changeCore=null,
        Func<DtsDurationDiagnostic,DtsDurationDiagnostic>? changeDts=null)
    {
        var container=Container();var bits=Bits();
        if(command.Profile==ReviewedPpsCandidateContract.Gpu)
        {
            // Invented NVENC timing/reference metrics matching the strict
            // already-qualified profile envelope; no actual source clip.
            container=container with {NonConfigNals=48,SeiNals=24,PictureTimingSeiPayloads=24};
            bits=bits with {Nals=51,NonConfigNals=48,Sei=24,PictureTimingSeiPayloads=24,
                PictureTimingAuCpbDelayBits=16,PictureTimingDpbOutputDelayBits=6,ShortTermSpsSets=1,
                ShortTermSpsNegativePictures=5,ShortTermSliceExplicitSets=23,IdrPictures=1};
        }
        var core=new HevcUnspecifiedOutputProof(HevcUnspecifiedOutputPolicy.ReviewedPpsAlgorithm,
            D(new HevcUnspecifiedOutputReview(command.SourceReview.Review,command.SourceProofSha256,candidate)),
            command.SourceProofSha256,source.Core.Source,candidate,NativeMediaProcessor.FfmpegSha256,NativeMediaProcessor.FfprobeSha256,
            H('d'),H('e'),container,bits,new(24,1000,H('a'),H('2')),new(24,H('b'),source.Core.Frames.SemanticSha256),
            [Raw(Packets(true)),source.Core.CopiedPackets[1]]);
        if(changeCore is not null)core=changeCore(core);
        var review=new DtsDurationReview(DtsDefaultDurationNormalizationProof.Algorithm,source.Core.Source,candidate,
            command.SourceProofSha256,D(Strict(command,core)),core.FfmpegSha256,core.FfprobeSha256,1,1,2,2);
        // The pre-existing pure packet/frame comparator independently computes
        // source/candidate semantic hashes. It does not bind a final path to any
        // historical proof, so using it does not manufacture the result under test.
        var dts=DtsDefaultDurationNormalizationProof.Compare(review,new HashSet<string>{D(review)},Track(false),Track(true),
            Raw(Packets(false)),Raw(Packets(true)),Packets(false),Packets(true),Frames(),Frames());
        if(changeDts is not null)dts=changeDts(dts);
        return new(HevcUnspecifiedOutputPolicy.ReviewedPpsAlgorithm,core.ReviewSha256,command.SourceProofSha256,core,
            DtsNormalization:dts,DtsNormalizationSha256:D(dts));
    }
    static (ReviewedPpsCandidateCommand Command,AvcReviewedPpsSourceProof Source,HevcReviewedPpsOutputProof Historic,HevcReviewedPpsOutputProof Fresh) Fixture(string profile=ReviewedPpsCandidateContract.Cpu)
    {
        var review=new AvcReviewedPpsSourceReview(new(new("source","invented.mkv",new(4096,1,"invented-source"),H('b')),
            1,1,["eng"],[new(1,"eng","main"),new(2,"eng","subtitle")],true),ReviewedPpsCandidateContract.SourceAlgorithm);
        var source=Source(review);
        var command=new ReviewedPpsCandidateCommand(review,D(source),new string('1',32),"stage",profile,true,
            DtsDefaultDurationNormalizationProof.Algorithm);
        var final=new WorkerSource("stage",ReviewedPpsCandidateContract.Destination(command),new(2048,2,"invented-output"),H('a'));
        var historic=Wrap(command,source,final with {RelativePath=final.RelativePath+".partial"});
        var fresh=Wrap(command,source,final); // independent comparator and records
        return (command,source,historic,fresh);
    }
    static IReadOnlySet<string> Approve(ReviewedPpsCandidateCommand command)=>new HashSet<string>(StringComparer.Ordinal){D(command)};
    static void Refused(ReviewedPpsCandidateCommand command,AvcReviewedPpsSourceProof source,HevcReviewedPpsOutputProof historic,
        HevcReviewedPpsOutputProof fresh,IReadOnlySet<string>? approvals=null)=>Assert.Throws<IOException>(()=>
            ReviewedPpsDtsFinalPathPolicy.Compare(command,approvals??Approve(command),source,historic,fresh));

    [Theory]
    [InlineData(ReviewedPpsCandidateContract.Cpu)]
    [InlineData(ReviewedPpsCandidateContract.Gpu)]
    public void ExactIndependentFinalPathRebindingRetainsAllRawAndSemanticEvidenceAndAuthorityFlags(string profile)
    {
        var f=Fixture(profile);
        Assert.NotEqual(f.Historic.ReviewSha256,f.Fresh.ReviewSha256);
        Assert.NotEqual(f.Historic.DtsNormalizationSha256,f.Fresh.DtsNormalizationSha256);
        Assert.Equal(f.Historic.Core.CopiedPackets,f.Fresh.Core.CopiedPackets);
        Assert.Equal(f.Historic.DtsNormalization!.PacketSemanticSha256,f.Fresh.DtsNormalization!.PacketSemanticSha256);
        Assert.Equal(f.Historic.DtsNormalization.AudioFrameSemanticSha256,f.Fresh.DtsNormalization.AudioFrameSemanticSha256);
        var proof=ReviewedPpsDtsFinalPathPolicy.Compare(f.Command,Approve(f.Command),f.Source,f.Historic,f.Fresh);
        Assert.Equal(D(f.Command),proof.CommandSha256); Assert.Equal(D(f.Source),proof.SourceProofSha256);
        Assert.Equal(f.Historic.Core.Candidate,proof.HistoricalCandidate);Assert.Equal(f.Fresh.Core.Candidate,proof.FinalCandidate);
        Assert.Equal(D(f.Historic),proof.HistoricalOutputProofSha256);Assert.Equal(D(f.Fresh),proof.FinalOutputProofSha256);
        Assert.Equal(D(Strict(f.Command,f.Historic.Core)),proof.HistoricalStrictDiagnosticSha256);
        Assert.Equal(D(Strict(f.Command,f.Fresh.Core)),proof.FinalStrictDiagnosticSha256);
        Assert.Equal(f.Historic.DtsNormalizationSha256,proof.HistoricalDtsNormalizationSha256);
        Assert.Equal(f.Fresh.DtsNormalizationSha256,proof.FinalDtsNormalizationSha256);
        Assert.True(proof.StructuralComparisonOnly);Assert.False(proof.Executable);Assert.False(proof.ArchiveEligible);
    }

    [Fact] public void ExistingPartialDiagnosticNeverAcceptsFinalWithoutExactExplicitCommand()
    {
        var f=Fixture();
        Assert.Throws<IOException>(()=>ReviewedPpsDtsIntegrationPolicy.BuildStrictDiagnostic(f.Command.SourceReview,
            f.Source,f.Command.SourceProofSha256,f.Fresh.Core));
        Assert.Throws<IOException>(()=>ReviewedPpsDtsIntegrationPolicy.BuildStrictDiagnostic(f.Command.SourceReview,
            f.Source,f.Command.SourceProofSha256,f.Fresh.Core,f.Command with{DtsDurationPolicy=null}));
        Assert.Throws<IOException>(()=>ReviewedPpsDtsIntegrationPolicy.BuildStrictDiagnostic(f.Command.SourceReview,
            f.Source,f.Command.SourceProofSha256,f.Fresh.Core,f.Command with{JobId=new string('2',32)}));
        Assert.Equal(D(Strict(f.Command,f.Fresh.Core)),D(ReviewedPpsDtsIntegrationPolicy.BuildStrictDiagnostic(
            f.Command.SourceReview,f.Source,f.Command.SourceProofSha256,f.Fresh.Core,f.Command)));
    }

    [Fact] public void RefusesMissingApprovalPolicyAndChangedPublicationIdentityEvenWithIndependentlyValidFreshProof()
    {
        var f=Fixture();
        Refused(f.Command,f.Source,f.Historic,f.Fresh,new HashSet<string>());
        Refused(f.Command with {DtsDurationPolicy=null},f.Source,f.Historic,f.Fresh);
        Refused(f.Command with {SourceProofSha256=H('9')},f.Source,f.Historic,f.Fresh);
        Refused(f.Command,f.Source with {Executable=true},f.Historic,f.Fresh);
        Refused(f.Command,f.Source,f.Fresh,f.Fresh);
        Refused(f.Command,f.Source,f.Historic,f.Historic);
        foreach(var changed in new[]{f.Fresh.Core.Candidate with {RelativePath="other.mkv"},
            f.Fresh.Core.Candidate with {RootId="other-stage"},f.Fresh.Core.Candidate with {Sha256=H('9')},
            f.Fresh.Core.Candidate with {Observation=f.Fresh.Core.Candidate.Observation with {Identity="different-identity"}},
            f.Fresh.Core.Candidate with {Observation=f.Fresh.Core.Candidate.Observation with {Bytes=1024}},
            f.Fresh.Core.Candidate with {Observation=f.Fresh.Core.Candidate.Observation with {Ticks=3}}})
            Refused(f.Command,f.Source,f.Historic,Wrap(f.Command,f.Source,changed));
    }

    [Fact] public void RefusesFreshCoreEvidenceChangesEvenIfPathDependentDigestsRecomputed()
    {
        var f=Fixture();
        foreach(var mutate in new Func<HevcUnspecifiedOutputProof,HevcUnspecifiedOutputProof>[] {
            c=>c with {ProbeSha256=H('f')},c=>c with {ChapterSha256=H('f')},
            c=>c with {Container=c.Container with {MetadataSha256=H('f')}},
            c=>c with {Bitstream=c.Bitstream with {AnnexBSha256=H('f')}},
            c=>c with {VideoPackets=c.VideoPackets with {Sha256=H('f')}},
            c=>c with {Frames=c.Frames with {RawSha256=H('f')}},
            c=>c with {CopiedPackets=[c.CopiedPackets[0] with {Sha256=H('f')},c.CopiedPackets[1]]}
        })
        {
            var fresh=Wrap(f.Command,f.Source,f.Fresh.Core.Candidate,mutate);
            if(fresh.Core.CopiedPackets[0]!=f.Fresh.Core.CopiedPackets[0])
            {
                var changed=fresh.DtsNormalization! with {CandidateRawPackets=fresh.Core.CopiedPackets[0]};
                fresh=fresh with {DtsNormalization=changed,DtsNormalizationSha256=D(changed)};
            }
            Refused(f.Command,f.Source,f.Historic,fresh);
        }
    }

    [Fact] public void RefusesChangedDtsDetailsWithRehashedReceiptAndExactReview()
    {
        var f=Fixture();
        foreach(var mutate in new Func<DtsDurationDiagnostic,DtsDurationDiagnostic>[] {
            d=>d with {PacketSemanticSha256=H('a')},d=>d with {AudioFrameSemanticSha256=H('a')},
            d=>d with {PtsDelta10ms=0,PtsDelta11ms=2,LastTimestamp="0.022000"},
            d=>d with {Source10ms=2,Source11ms=1},d=>d with {SamplesPerChannel=1535},
            d=>d with {SourceTrack=d.SourceTrack with {RawMetadataSha256=H('a')}},
            d=>d with {CandidateTrack=d.CandidateTrack with {RawMetadataSha256=H('b')}},
            d=>d with {SourceRawPackets=d.SourceRawPackets with {Sha256=H('a')}},
            d=>d with {CandidateRawPackets=d.CandidateRawPackets with {Count=2}},
            d=>d with {ArchiveEligible=true},d=>d with {Executable=true},d=>d with {ReviewSha256=H('a')}
        })Refused(f.Command,f.Source,f.Historic,Wrap(f.Command,f.Source,f.Fresh.Core.Candidate,changeDts:mutate));
    }

    [Fact] public void RefusesIncompleteForgedOrExecutableWrappersOnEitherPath()
    {
        var f=Fixture();
        foreach(var fresh in new[]{f.Fresh with {DtsNormalization=null},f.Fresh with {DtsNormalizationSha256=null},
            f.Fresh with {DtsNormalization=null,DtsNormalizationSha256=null},f.Fresh with {DtsNormalizationSha256=H('9')},
            f.Fresh with {ReviewSha256=H('9')},f.Fresh with {SourceProofSha256=H('9')},
            f.Fresh with {Executable=true},f.Fresh with {ArchiveEligible=true},
            f.Fresh with {Core=f.Fresh.Core with {Executable=true}},f.Fresh with {Core=f.Fresh.Core with {ArchiveEligible=true}},
            f.Fresh with {Core=f.Fresh.Core with {ReviewSha256=H('9')}},f.Fresh with {Core=f.Fresh.Core with {SourceProofSha256=H('9')}}})
            Refused(f.Command,f.Source,f.Historic,fresh);
        foreach(var historic in new[]{f.Historic with {DtsNormalization=null},f.Historic with {ReviewSha256=H('9')},
            f.Historic with {ArchiveEligible=true},f.Historic with {Core=f.Historic.Core with {Executable=true}}})
            Refused(f.Command,f.Source,historic,f.Fresh);
    }
}
