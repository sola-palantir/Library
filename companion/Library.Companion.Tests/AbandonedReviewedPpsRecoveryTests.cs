using Library.Companion;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;

// Pure invented structural proof validation; no native verification result or
// generated media. These tests never create a worker journal or access a root.
public sealed class AbandonedReviewedPpsRecoveryTests
{
    static string H(char value)=>new(value,64);
    static string D<T>(T value)=>ReviewedPpsCandidateContract.Digest(value);
    static AbandonedReviewedPpsRecoveryReview BindInvocation(AbandonedReviewedPpsRecoveryReview r)=>r with{
        HistoricalInvocationSha256=D(new{algorithm="reviewed-pps-local-full-title-invocation-v1",
            sourceCommit=r.HistoricalInstallationCommit,tree=r.HistoricalInstallationTree,invocationPath=r.HistoricalInvocationPath,
            invocationBytesSha256=r.HistoricalInvocationBytesSha256,commandSha256=r.HistoricalCommandSha256})};
    static (AbandonedReviewedPpsRecoveryReview Review,AvcReviewedPpsSourceProof Proof) Fixture()
    {
        var source=new WorkerSource("source","invented.mkv",new(4096,1,"invented-source"),H('b'));
        var review=new AvcReviewedPpsSourceReview(new(source,1,1,["eng"],[new(1,"eng","main"),new(2,"eng","subtitle")],true),
            ReviewedPpsCandidateContract.SourceAlgorithm);
        SelectedStream[] selected=[new(0,"video","h264","",[]),new(1,"audio","dts","eng",["default"]),new(2,"subtitle","subrip","eng",["forced"])];
        var core=new AvcUnspecifiedSourceProof(AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm,D(review.Review),source,
            NativeMediaProcessor.FfmpegSha256,NativeMediaProcessor.FfprobeSha256,H('1'),H('2'),0,selected,3,"1:1",
            new(1,1,"V_MPEG4/ISO/AVC",H('c'),H('d'),H('e'),4,1920,1080,"absent","matrix=absent;transfer=absent;primaries=absent",
                H('f'),20,4096,40,100,3,24,2000,H('1'),24,H('2')),
            new(H('3'),2500,27,1,1,24,0,H('4'),"inferred-limited","omitted-unspecified",1920,1080,H('d'),H('e'),24,H('2')),
            new(24,2000,H('7'),H('1')),new(24,H('5'),H('6')),[new(1,20,H('8')),new(2,1,H('9'))]);
        var pps=new AvcReviewedPpsEvidence(core.Container.PpsSha256,2,H('a'),1,H('b'),24,H('c'));
        var proof=new AvcReviewedPpsSourceProof(AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm,D(review),core,pps,pps);
        var command=new ReviewedPpsCandidateCommand(review,D(proof),new string('1',32),"stage",ReviewedPpsCandidateContract.Cpu,true,ReviewedPpsCandidateContract.DtsDurationPolicy);
        var candidate=new WorkerSource("stage",ReviewedPpsCandidateContract.Destination(command)+".partial",new(2048,2,"invented-output"),H('a'));
        string path=Path.Combine(Path.GetTempPath(),"never-create-invented-abandoned-"+Guid.NewGuid().ToString("N"),"historical.json");
        var input=new AbandonedReviewedPpsRecoveryReview(WindowsHevcUnspecifiedOutputInspector.AbandonedRecoveryAlgorithm,path,
            new string('a',40),new string('b',40),H('c'),H('d'),D(command),D(command),command,candidate,D(proof));
        return (BindInvocation(input),proof);
    }
    static void Refuse(AbandonedReviewedPpsRecoveryReview input,AvcReviewedPpsSourceProof proof,IReadOnlySet<string>? approvals=null)
    {
        var error=Record.Exception(()=>WindowsHevcUnspecifiedOutputInspector.ValidateAbandonedRecoveryReview(input,proof,approvals??new HashSet<string>{D(input)}));
        Assert.True(error is IOException or ArgumentException or InvalidDataException,"Expected exact review refusal, got "+error?.GetType().Name);
    }
    [Fact] public void ExactApprovedHistoricalCommandAndRetainedPartialCanOnlyPassPureReviewValidation()
    {
        var f=Fixture();
        var checkedReview=WindowsHevcUnspecifiedOutputInspector.ValidateAbandonedRecoveryReview(f.Review,f.Proof,new HashSet<string>{D(f.Review)});
        Assert.Equal(D(f.Review),checkedReview.ReviewSha256);
        Assert.Equal(ExecutionContract.Serialize(f.Review),ExecutionContract.Serialize(checkedReview.Review));
        Assert.Equal(ExecutionContract.Serialize(f.Proof),ExecutionContract.Serialize(checkedReview.SourceProof));
        // Frozen copies protect the approval from later mutable caller arrays.
        Assert.NotSame(f.Review.HistoricalCommand.SourceReview.Review.Tracks,checkedReview.Review.HistoricalCommand.SourceReview.Review.Tracks);
        Assert.False(Directory.Exists(Path.GetDirectoryName(f.Review.HistoricalInvocationPath)));
    }
    [Fact] public void MissingApprovalWrongHistoricalInvocationOrIntentCannotBeReboundByReviewApproval()
    {
        var f=Fixture();var r=f.Review;
        Refuse(r,f.Proof,new HashSet<string>());
        foreach(var bad in new[]{r with{Algorithm="invented-recovery"},r with{HistoricalInvocationSha256=H('e')},
            r with{HistoricalInstallationCommit=new string('0',40)},r with{HistoricalInstallationTree="wrong"},
            r with{HistoricalInvocationPath=r.HistoricalInvocationPath+".different"},r with{HistoricalInvocationBytesSha256=H('e')},
            r with{IntentSha256=H('e')},r with{HistoricalCommandSha256=H('e')},r with{SourceProofSha256=H('e')}})
            Refuse(bad,f.Proof);
        var strict=r.HistoricalCommand with{DtsDurationPolicy=null};
        Refuse(BindInvocation(r with{HistoricalCommand=strict,HistoricalCommandSha256=D(strict),IntentSha256=D(strict)}),f.Proof);
        var wrong=r.HistoricalCommand with{DtsDurationPolicy="invented-policy"};
        Refuse(BindInvocation(r with{HistoricalCommand=wrong,HistoricalCommandSha256=D(wrong),IntentSha256=D(wrong)}),f.Proof);
        var other=r.HistoricalCommand with{ConfirmFullTitle=false};
        Refuse(BindInvocation(r with{HistoricalCommand=other,HistoricalCommandSha256=D(other),IntentSha256=D(other)}),f.Proof);
    }
    [Fact] public void WrongPartialPathRootBoundsAndSourceIdentityCannotPassStructuralReview()
    {
        var f=Fixture();var r=f.Review;var c=r.Candidate;
        foreach(var bad in new[]{c with{RelativePath=ReviewedPpsCandidateContract.Destination(r.HistoricalCommand)},
            c with{RelativePath="other.mkv.partial"},c with{RootId="other-stage"},c with{Sha256=r.HistoricalCommand.SourceReview.Review.Source.Sha256},
            c with{Observation=c.Observation with{Bytes=0}},c with{Observation=c.Observation with{Bytes=5000}},
            c with{Observation=c.Observation with{Identity=r.HistoricalCommand.SourceReview.Review.Source.Observation.Identity}}})
            Refuse(r with{Candidate=bad},f.Proof);
        // A different otherwise well-formed physical observation or SHA is
        // only a different review, and cannot reuse the exact prior approval.
        foreach(var changed in new[]{c with{Sha256=H('e')},c with{Observation=c.Observation with{Identity="other-unique-identity"}},
            c with{Observation=c.Observation with{Ticks=3}}})
            Refuse(r with{Candidate=changed},f.Proof,new HashSet<string>{D(r)});
    }
    [Fact] public void ForgedOrExecutablePriorSourceProofCannotBecomeRecoveryAuthority()
    {
        var f=Fixture();var r=f.Review;
        foreach(var proof in new[]{f.Proof with{Executable=true},f.Proof with{ArchiveEligible=true},
            f.Proof with{ReviewSha256=H('e')},f.Proof with{ContainerPps=f.Proof.ContainerPps with{VariantCount=3}},
            f.Proof with{Core=f.Proof.Core with{ProbeSha256=H('e')}}})
            Refuse(r,proof);
        var changed=f.Proof with{Executable=true};
        var cmd=r.HistoricalCommand with{SourceProofSha256=D(changed)};
        Refuse(BindInvocation(r with{HistoricalCommand=cmd,HistoricalCommandSha256=D(cmd),IntentSha256=D(cmd),SourceProofSha256=D(changed)}),changed);
    }
}
