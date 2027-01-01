using System.Security.Cryptography;
using System.Text;
using Library.Companion;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;

// Pure structural invented proof/lineage tests. Never claim native media verification.
public sealed class AbandonedReviewedPpsCompletionTests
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

    static (AbandonedReviewedPpsCompletionReview Review,AbandonedReviewedPpsRecoveryEvidence Prior,
        HevcReviewedPpsOutputProof Final) CompletionFixture(string profile=ReviewedPpsCandidateContract.Cpu)
    {
        var x=Fixture(profile);
        var historicalPath=Path.Combine(Path.GetTempPath(),"invented-abandoned-invocation.json");
        var historical=new AbandonedReviewedPpsRecoveryReview(WindowsHevcUnspecifiedOutputInspector.AbandonedRecoveryAlgorithm,
            historicalPath,new string('a',40),new string('b',40),H('c'),H('d'),D(x.Command),D(x.Command),x.Command,
            x.Historic.Core.Candidate,D(x.Source));
        historical=historical with{HistoricalInvocationSha256=D(new{
            algorithm="reviewed-pps-local-full-title-invocation-v1",sourceCommit=historical.HistoricalInstallationCommit,
            tree=historical.HistoricalInstallationTree,invocationPath=historical.HistoricalInvocationPath,
            invocationBytesSha256=historical.HistoricalInvocationBytesSha256,commandSha256=historical.HistoricalCommandSha256})};
        var prior=new AbandonedReviewedPpsRecoveryEvidence(WindowsHevcUnspecifiedOutputInspector.AbandonedRecoveryAlgorithm,
            D(historical),historical,historical.HistoricalInvocationSha256,historical.HistoricalCommandSha256,
            historical.IntentSha256,x.Source.Core.Source,historical.Candidate,D(x.Source),x.Source,x.Historic,x.Historic.DtsNormalizationSha256);
        var review=new AbandonedReviewedPpsCompletionReview(AbandonedReviewedPpsCompletionPolicy.Algorithm,historical,D(prior),true);
        return (review,prior,x.Fresh);
    }

    [Theory]
    [InlineData(ReviewedPpsCandidateContract.Cpu)]
    [InlineData(ReviewedPpsCandidateContract.Gpu)]
    public void ExactFreshPartialAndFinalOnlyProduceNonAuthorityRecoveryLineage(string profile)
    {
        var f=CompletionFixture(profile);
        var approved=AbandonedReviewedPpsCompletionPolicy.Validate(f.Review,f.Prior,new HashSet<string>{D(f.Review)});
        Assert.Equal(D(f.Review),approved.ReviewSha256);
        Assert.Equal(D(f.Prior),D(approved.PriorEvidence));
        Assert.NotSame(f.Review.RecoveryReview.HistoricalCommand.SourceReview.Review.Tracks,
            approved.Review.RecoveryReview.HistoricalCommand.SourceReview.Review.Tracks);
        var intent=AbandonedReviewedPpsCompletionPolicy.CreateIntent(approved.Review,approved.ReviewSha256);
        var verified=AbandonedReviewedPpsCompletionPolicy.VerifyPartial(intent,f.Prior,approved.PriorEvidence);
        var result=AbandonedReviewedPpsCompletionPolicy.Complete(intent,verified,f.Prior,f.Final);
        Assert.Equal(D(f.Review),result.ReviewSha256);
        Assert.Equal(D(f.Prior),result.ApprovedRecoveryEvidenceSha256);
        Assert.Equal(D(f.Prior),result.FreshRecoveryEvidenceSha256);
        Assert.Equal(f.Prior.Candidate,result.HistoricalCandidate);
        Assert.Equal(f.Final.Core.Candidate,result.FinalCandidate);
        Assert.Equal("abandoned-verified-partial-recovery",result.Origin);
        Assert.True(result.FullDecodePerformed);
        Assert.False(result.TerminalReceiptEligible);Assert.False(result.Executable);Assert.False(result.ArchiveEligible);
        Assert.DoesNotContain("peakCommittedBytes",ExecutionContract.Serialize(result),StringComparison.OrdinalIgnoreCase);
        Assert.Equal(D(result),AbandonedReviewedPpsCompletionPolicy.ValidateResultStructure(f.Review,f.Prior,result,D(f.Review)));
    }

    [Fact] public void CompletionRequiresExactApprovedRecoveryEvidenceAndNoEscalatedFlags()
    {
        var f=CompletionFixture();
        Assert.Throws<IOException>(()=>AbandonedReviewedPpsCompletionPolicy.ValidateReviewStructure(f.Review,f.Prior,H('e')));
        Assert.Throws<IOException>(()=>AbandonedReviewedPpsCompletionPolicy.ValidateReviewStructure(f.Review with{ConfirmStagingOnly=false},
            f.Prior,D(f.Review with{ConfirmStagingOnly=false})));
        foreach(var changed in new[]{f.Prior with{TerminalReceiptEligible=true},f.Prior with{FullDecodePerformed=false},
            f.Prior with{Executable=true},f.Prior with{ArchiveEligible=true},f.Prior with{IntentSha256=H('e')},
            f.Prior with{HistoricalInvocationSha256=H('e')},f.Prior with{HistoricalCommandSha256=H('e')},
            f.Prior with{DtsNormalizationSha256=H('e')},f.Prior with{Candidate=f.Prior.Candidate with{Sha256=H('e')}},
            f.Prior with{OutputProof=f.Prior.OutputProof with{DtsNormalization=null}}})
        {
            // Merely rehashing invented evidence cannot repair broken lineage
            // or strengthened authority flags.
            var changedReview=f.Review with{ApprovedRecoveryEvidenceSha256=D(changed)};
            Assert.Throws<IOException>(()=>AbandonedReviewedPpsCompletionPolicy.ValidateReviewStructure(changedReview,changed,D(changedReview)));
        }
        var intent=AbandonedReviewedPpsCompletionPolicy.CreateIntent(f.Review,D(f.Review));
        var dts=f.Prior.OutputProof.DtsNormalization! with{PacketSemanticSha256=H('e')};
        var changedProof=f.Prior.OutputProof with{DtsNormalization=dts,DtsNormalizationSha256=D(dts)};
        var changedEvidence=f.Prior with{OutputProof=changedProof,DtsNormalizationSha256=D(dts)};
        Assert.Throws<IOException>(()=>AbandonedReviewedPpsCompletionPolicy.VerifyPartial(intent,f.Prior,changedEvidence));
    }

    [Fact] public void ClassifierRejectsAllUncheckpointedOrConflictingPublicationStates()
    {
        var f=CompletionFixture();
        var i=AbandonedReviewedPpsCompletionPolicy.CreateIntent(f.Review,D(f.Review));
        var v=AbandonedReviewedPpsCompletionPolicy.VerifyPartial(i,f.Prior,f.Prior);
        var c=AbandonedReviewedPpsCompletionPolicy.Complete(i,v,f.Prior,f.Final);
        string Classify(AbandonedReviewedPpsCompletionIntent? j,AbandonedReviewedPpsCompletionVerified? q,
            AbandonedReviewedPpsCompletionEvidence? r,bool partial,bool final,bool torn=false)
            =>AbandonedReviewedPpsCompletionPolicy.Classify(i,j,q,r,f.Prior,partial,final,torn);
        Assert.Equal("new-partial",Classify(null,null,null,true,false));
        Assert.Equal("resume-partial",Classify(i,null,null,true,false));
        Assert.Equal("verified-partial",Classify(i,v,null,true,false));
        Assert.Equal("reconcile-final",Classify(i,v,null,false,true));
        Assert.Equal("completed-final",Classify(i,v,c,false,true));
        Assert.Throws<IOException>(()=>Classify(i,v,null,true,true));
        Assert.Throws<IOException>(()=>Classify(i,v,null,false,false));
        Assert.Throws<IOException>(()=>Classify(null,v,null,true,false));
        Assert.Throws<IOException>(()=>Classify(null,null,null,false,true));
        Assert.Throws<IOException>(()=>Classify(i,null,null,false,true));
        Assert.Throws<IOException>(()=>Classify(i,null,c,false,true));
        Assert.Throws<IOException>(()=>Classify(i,v,c,true,false));
        Assert.Throws<IOException>(()=>Classify(i,v,c,false,true,true));
        Assert.Throws<IOException>(()=>Classify(i with{ReviewSha256=H('e')},v,null,false,true));
        Assert.Throws<IOException>(()=>Classify(i,v with{OutputProofSha256=H('e')},null,false,true));
        Assert.Throws<IOException>(()=>Classify(i,v,c with{Origin="native-worker"},false,true));
        Assert.Throws<IOException>(()=>Classify(i,v,c with{TerminalReceiptEligible=true},false,true));
        Assert.Throws<IOException>(()=>Classify(i,v,c with{Comparison=c.Comparison with{StructuralComparisonOnly=false}},false,true));
    }

    [Fact] public void FinalProofCannotChangeApprovedRawOrSemanticEvidenceOrPhysicalIdentity()
    {
        var f=CompletionFixture();
        var i=AbandonedReviewedPpsCompletionPolicy.CreateIntent(f.Review,D(f.Review));
        var v=AbandonedReviewedPpsCompletionPolicy.VerifyPartial(i,f.Prior,f.Prior);
        var command=f.Review.RecoveryReview.HistoricalCommand;
        var source=f.Prior.SourceProof;
        var final=f.Final.Core.Candidate;
        foreach(var changed in new[]{Wrap(command,source,final with{Sha256=H('e')}),
            Wrap(command,source,final with{Observation=final.Observation with{Identity="different"}}),
            Wrap(command,source,final with{RelativePath="wrong.mkv"}),
            Wrap(command,source,final,changeCore:x=>x with{ProbeSha256=H('e')}),
            Wrap(command,source,final,changeDts:x=>x with{AudioFrameSemanticSha256=H('e')}),
            f.Final with{ArchiveEligible=true},f.Final with{Executable=true}})
            Assert.Throws<IOException>(()=>AbandonedReviewedPpsCompletionPolicy.Complete(i,v,f.Prior,changed));
    }

    [Fact]
    public void ManagedRecoveryWorkerReadsOnlyExactCanonicalReviewedInvocationAndBoundClaim()
    {
        // Pure invented structural proof only; no media, native worker,
        // receipt signature or successful staging operation is fabricated.
        var f=CompletionFixture();
        var cmd=f.Review.RecoveryReview.HistoricalCommand;
        var inv=new ManagedRecoveryWorkerEntry.Invocation(new WindowsWorkerConfiguration(
            Path.Combine(Path.GetTempPath(),"no-recovery-state"),[new("source",Path.Combine(Path.GetTempPath(),"no-source"),"source"),
                new("stage",Path.Combine(Path.GetTempPath(),"no-stage"),"staging")]),f.Review,f.Prior,Path.Combine(Path.GetTempPath(),"no-tools"));
        byte[] raw=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(inv));
        string sha=Convert.ToHexStringLower(SHA256.HashData(raw));
        var now=DateTimeOffset.UtcNow;
        var plan=new ManagedRecoveryPlan(1,new string('a',40),new string('b',40),"invented",sha,D(f.Review),D(f.Prior),
            cmd,D(cmd),f.Review.RecoveryReview.Candidate,"invented-manager",H('c'),"invented-companion",H('d'),
            now.AddMinutes(-1),now.AddMinutes(1),false);
        var typed=ManagedRecoveryWorkerEntry.ReadInvocation(raw,plan);
        Assert.Equal(ExecutionContract.Serialize(inv),ExecutionContract.Serialize(typed));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryWorkerEntry.ReadInvocation(raw,plan with{InvocationBytesSha256=H('e')}));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryWorkerEntry.ReadInvocation(raw,plan with{ReviewSha256=H('e')}));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryWorkerEntry.ReadInvocation(raw,plan with{ApprovedRecoveryEvidenceSha256=H('e')}));
        var changed=Encoding.UTF8.GetBytes(" "+Encoding.UTF8.GetString(raw));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryWorkerEntry.ReadInvocation(changed,plan with
            {InvocationBytesSha256=Convert.ToHexStringLower(SHA256.HashData(changed))}));
        var start=new ManagedRecoveryStart(H('f'),new string('2',32),D(cmd),D(f.Review));
        ManagedRecoveryWorkerEntry.ValidateStart(start,plan,H('f'));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryWorkerEntry.ValidateStart(start with{CommandSha256=H('e')},plan,H('f')));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryWorkerEntry.ValidateStart(start with{ReviewSha256=H('e')},plan,H('f')));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryWorkerEntry.ValidateStart(start,plan,H('e')));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryWorkerEntry.ValidateStart(start,plan with
            {ApprovedFromUtc=now.AddMinutes(-2),ApprovedUntilUtc=now.AddMinutes(-1)},H('f')));
    }
}
