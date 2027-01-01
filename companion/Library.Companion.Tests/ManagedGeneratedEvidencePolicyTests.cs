using System.Text;
using Library.Companion;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;

public sealed class ManagedGeneratedEvidencePolicyTests
{
    static string H(char c)=>new(c,64);
    static string Digest<T>(T x)=>AvcUnspecifiedProofPolicy.Digest(x);
    sealed record Bound(ManagedCandidateAppPlan Plan,AvcReviewedPpsSourceProof Proof,byte[] Bytes);
    static Bound Fixture(long frames=48,int variants=2,string audioCodec="pcm_s16le",bool synthetic=true,
        bool candidateExecution=false,bool archive=false,string? commit=null)
    {
        const string algorithm=ReviewedPpsCandidateContract.SourceAlgorithm;
        var source=new WorkerSource("source","invented.mkv",new(4096,7,"invented-source"),H('a'));
        var review=new AvcUnspecifiedSourceReview(source,1,1,["eng"],[new(1,"eng","main"),new(2,"eng","subtitle")],true);
        var v2=new AvcReviewedPpsSourceReview(review,algorithm);
        SelectedStream[] selected=[new(0,"video","h264","",[]),new(1,"audio",audioCodec,"eng",["default"]),
            new(2,"subtitle","subrip","eng",["forced"])];
        var core=new AvcUnspecifiedSourceProof(algorithm,Digest(review),source,
            NativeMediaProcessor.FfmpegSha256,NativeMediaProcessor.FfprobeSha256,H('b'),H('c'),0,selected,3,"1:1",
            new(1,1,"V_MPEG4/ISO/AVC",H('c'),H('d'),H('e'),4,1920,1080,"absent","matrix=absent;transfer=absent;primaries=absent",
                H('f'),20,4096,40,100,3,frames,2000,H('1'),frames,H('2')),
            new(H('3'),2500,frames+4,2,2,frames,0,H('4'),"inferred-limited","omitted-unspecified",1920,1080,H('d'),H('e'),frames,H('2')),
            new(frames,2000,H('7'),H('1')),new(frames,H('5'),H('6')),[new(1,94,H('8')),new(2,1,H('9'))]);
        var pps=new AvcReviewedPpsEvidence(core.Container.PpsSha256,variants,H('a'),variants-1,H('b'),frames,H('c'));
        var proof=new AvcReviewedPpsSourceProof(algorithm,Digest(v2),core,pps,pps);
        var cmd=new ReviewedPpsCandidateCommand(v2,Digest(proof),"0123456789abcdef0123456789abcdef","stage",ReviewedPpsCandidateContract.Cpu,true);
        string sourceCommit=new('a',40),tree=new('b',40);
        byte[] bytes=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(new{passed=true,sourceCommit=commit??sourceCommit,tree,
            syntheticOnly=synthetic,candidateExecution,archiveEligible=archive,checks=new[]{"invented check"},proof}));
        var plan=new ManagedCandidateAppPlan(1,sourceCommit,tree,"invented-invocation",H('b'),H('c'),Digest(cmd),
            cmd,"invented-manager",H('d'),"invented-companion",H('e'),
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
        return new(plan,proof,bytes);
    }

    [Fact]
    public void ExactTypedGeneratedEvidenceAndFreshProofMatch()
    {
        var f=Fixture();
        ManagedCandidateAppPlanContract.ValidateGeneratedEvidence(f.Bytes,f.Plan);
        var returned=ManagedGeneratedEvidencePolicy.Read(f.Bytes,f.Plan);
        Assert.Equal(ExecutionContract.Serialize(f.Proof),ExecutionContract.Serialize(returned));
        ManagedGeneratedEvidencePolicy.MatchFresh(f.Plan.Command,f.Proof,returned);
    }

    [Theory]
    [InlineData(false,false,false)]
    [InlineData(true,true,false)]
    [InlineData(true,false,true)]
    public void FreshEvidenceDigestCannotAuthorizeWrongGeneratedDisposition(bool synthetic,bool execute,bool archive)
    {
        var f=Fixture(synthetic:synthetic,candidateExecution:execute,archive:archive);
        Assert.Throws<InvalidDataException>(()=>ManagedGeneratedEvidencePolicy.Read(f.Bytes,f.Plan));
    }

    [Fact]
    public void RejectsWrongBytesAndProvenanceAndNoncanonicalEvidence()
    {
        var f=Fixture();
        Assert.Throws<InvalidDataException>(()=>ManagedGeneratedEvidencePolicy.Read(f.Bytes,f.Plan with {GeneratedEvidenceSha256=H('f')}));
        var wrong=Fixture(commit:new string('c',40));
        Assert.Throws<InvalidDataException>(()=>ManagedGeneratedEvidencePolicy.Read(wrong.Bytes,wrong.Plan));
        byte[] changed=Encoding.UTF8.GetBytes(" "+Encoding.UTF8.GetString(f.Bytes));
        Assert.Throws<InvalidDataException>(()=>ManagedGeneratedEvidencePolicy.Read(changed,f.Plan with
            {GeneratedEvidenceSha256=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(changed))}));
        changed=Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(f.Bytes).Replace("\"passed\":true","\"passed\":true,\"unexpected\":true",StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(()=>ManagedGeneratedEvidencePolicy.Read(changed,f.Plan with
            {GeneratedEvidenceSha256=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(changed))}));
    }

    [Theory]
    [InlineData(24,2,"pcm_s16le")]
    [InlineData(48,1,"pcm_s16le")]
    [InlineData(48,2,"aac")]
    public void GenericValidNativeProofStillRefusedOutsideExactGeneratedShape(long frames,int variants,string codec)
    {
        var f=Fixture(frames,variants,codec);
        // These are internally consistent, separately digest-bound source
        // receipts. The extra generated-only shape gate must refuse them.
        ReviewedPpsCandidatePolicy.MatchSource(f.Plan.Command,f.Proof);
        Assert.Throws<InvalidDataException>(()=>ManagedGeneratedEvidencePolicy.Read(f.Bytes,f.Plan));
    }

    static ReviewedPpsCandidateResult Result(Bound f)
    {
        var cmd=f.Plan.Command;var source=f.Proof.Core.Source;string final=ReviewedPpsCandidatePolicy.Destination(cmd);
        var candidate=new WorkerSource("stage",final+".partial",new(2048,8,"invented-output"),H('b'));
        var review=new HevcUnspecifiedOutputReview(cmd.SourceReview.Review,cmd.SourceProofSha256,candidate);
        var reviewSha=Digest(review);const string algorithm=HevcUnspecifiedOutputPolicy.ReviewedPpsAlgorithm;
        var core=new HevcUnspecifiedOutputProof(algorithm,reviewSha,cmd.SourceProofSha256,source,candidate,
            NativeMediaProcessor.FfmpegSha256,NativeMediaProcessor.FfprobeSha256,H('d'),H('e'),
            new(1,1,"V_MPEGH/ISO/HEVC",H('c'),H('d'),H('e'),H('f'),4,1920,1080,"broadcast-limited",
                "matrix=absent;transfer=absent;primaries=absent",H('1'),20,2048,40,100,3,48,1000,H('2'),48,H('3'),"explicit-left"),
            new(H('4'),1500,51,1,1,1,48,0,H('5'),"explicit-limited","explicit-unspecified",1920,1080,H('d'),H('e'),H('f'),48,H('3'),"inferred-left"),
            new(48,1000,H('a'),H('2')),new(48,H('b'),f.Proof.Core.Frames.SemanticSha256),f.Proof.Core.CopiedPackets);
        var wrapper=new HevcReviewedPpsOutputProof(algorithm,reviewSha,cmd.SourceProofSha256,core);
        return new(Digest(cmd),cmd.Profile,source,cmd.TargetRootId,final,candidate.Observation,candidate.Sha256,
            f.Proof,wrapper,1000);
    }

    [Fact]
    public void CandidateMustRetainExactGeneratedSourceAndStrictOutputProof()
    {
        var f=Fixture();var result=Result(f);
        ManagedGeneratedEvidencePolicy.MatchResult(f.Plan.Command,f.Proof,result);
        var changed=result with {OutputProof=result.OutputProof with {Core=result.OutputProof.Core with
            {Frames=result.OutputProof.Core.Frames with {Count=47}}}};
        Assert.Throws<IOException>(()=>ManagedGeneratedEvidencePolicy.MatchResult(f.Plan.Command,f.Proof,changed));
        Assert.Throws<IOException>(()=>ManagedGeneratedEvidencePolicy.MatchResult(f.Plan.Command,f.Proof,result with {ArchiveEligible=true}));
        var modified=f.Proof with {Core=f.Proof.Core with {ProbeSha256=H('f')}};
        Assert.Throws<IOException>(()=>ManagedGeneratedEvidencePolicy.MatchFresh(f.Plan.Command,f.Proof,modified));
    }

    [Fact]
    public void ApprovedFullTitleProofAcceptsOnlyExactCanonicalStrictTypedEvidence()
    {
        var f=Fixture(frames:24,variants:1,audioCodec:"aac");
        byte[] bytes=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(f.Proof));
        var plan=f.Plan with {Scope="admin-reviewed-strict-full-title-v1",
            GeneratedEvidenceSha256=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes))};
        ManagedCandidateAppPlanContract.ValidateFullTitleProof(bytes,plan);
        var parsed=ManagedFullTitleEvidencePolicy.Read(bytes,plan);
        Assert.Equal(ExecutionContract.Serialize(f.Proof),ExecutionContract.Serialize(parsed));
        Assert.Throws<InvalidDataException>(()=>ManagedFullTitleEvidencePolicy.Read(bytes,plan with {Scope=null}));
        Assert.Throws<InvalidDataException>(()=>ManagedFullTitleEvidencePolicy.Read(bytes,plan with {GeneratedEvidenceSha256=H('f')}));
        var changed=Encoding.UTF8.GetBytes(" "+Encoding.UTF8.GetString(bytes));
        Assert.Throws<InvalidDataException>(()=>ManagedFullTitleEvidencePolicy.Read(changed,plan with
            {GeneratedEvidenceSha256=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(changed))}));
        Assert.ThrowsAny<Exception>(()=>ManagedFullTitleEvidencePolicy.MatchSource(plan.Command with
            {SourceProofSha256=H('f')},parsed));
        Assert.Throws<InvalidDataException>(()=>ManagedFullTitleEvidencePolicy.MatchSource(plan.Command with
            {DtsDurationPolicy=ReviewedPpsCandidateContract.DtsDurationPolicy},parsed));
        Assert.Throws<InvalidDataException>(()=>ManagedFullTitleEvidencePolicy.MatchSource(plan.Command with
            {SourceReview=plan.Command.SourceReview with {EditorialClockPolicy=ReviewedPpsCandidateContract.OptionalEditorialClockPolicy}},parsed));
        Assert.Throws<InvalidDataException>(()=>ManagedFullTitleEvidencePolicy.MatchSource(plan.Command,parsed with {Executable=true}));
    }

    [Fact]
    public void FullTitleResultMustMatchReviewedProofAndRemainStrictCandidateOnly()
    {
        var f=Fixture();var result=Result(f);
        ManagedFullTitleEvidencePolicy.MatchResult(f.Plan.Command,f.Proof,result);
        var modified=f.Proof with {Core=f.Proof.Core with {ProbeSha256=H('f')}};
        Assert.Throws<InvalidDataException>(()=>ManagedFullTitleEvidencePolicy.MatchResult(f.Plan.Command,modified,result));
        Assert.Throws<IOException>(()=>ManagedFullTitleEvidencePolicy.MatchResult(f.Plan.Command,f.Proof,result with {ArchiveEligible=true}));
    }
}
