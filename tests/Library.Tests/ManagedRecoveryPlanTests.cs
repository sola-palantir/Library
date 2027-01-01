using System.Security.Cryptography;
using System.Text.Json;
using Library.Execution;
using Xunit;

namespace Library.Tests;

// Deliberately invented structural contract evidence. This is never a native
// verified recovery result and never creates or runs a media file or process.
public sealed class ManagedRecoveryPlanTests
{
    static string D<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    static string Hash(string file)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
    static string H(char c)=>new(c,64);
    static JsonElement E<T>(T v)=>JsonSerializer.SerializeToElement(v,ExecutionContract.Json);
    sealed class Scratch:IDisposable
    {
        public string Home {get;}=Path.Combine(Path.GetTempPath(),"recovery-plan-test-"+Guid.NewGuid().ToString("N"));
        public string Parent {get;}
        public string PlanPath=>Path.Combine(Parent,ManagedRecoveryPlanContract.PlanName);
        public DateTimeOffset Now {get;}=new(2027,1,1,12,0,0,TimeSpan.Zero);
        public ManagedRecoveryPlan Plan {get;}
        public JsonElement Review {get;}
        public Scratch()
        {
            string Dir(string name)=>Directory.CreateDirectory(Path.Combine(Home,name)).FullName;
            Parent=Dir(ManagedRecoveryPlanContract.ParentPrefix+Guid.NewGuid().ToString("N"));
            var sourceRoot=Dir("source");var stage=Dir("staging");var state=Dir("state");var tools=Dir("tools");var history=Dir("historical");
            var manager=Path.Combine(Dir("package/manager"),"Library.Manager.exe");File.WriteAllText(manager,"invented non-executable fixture");
            var companion=Path.Combine(Dir("package/companion"),"Library.Companion.exe");File.WriteAllText(companion,"invented non-executable companion");
            var src=new WorkerSource("source","invented.mkv",new(20000,123,"invented-original"),H('a'));
            var sr=new AvcReviewedPpsSourceReview(new(src,1,1,["eng"],[new(1,"eng","main")],true),ReviewedPpsCandidateContract.SourceAlgorithm);
            // Only native proof code may accept genuine DTS evidence. These
            // structural test bytes intentionally do not establish media proof.
            var sourceProof=new{algorithm=ReviewedPpsCandidateContract.SourceAlgorithm,core=new{source=src},executable=false,archiveEligible=false};
            var cmd=new ReviewedPpsCandidateCommand(sr,D(sourceProof),Guid.NewGuid().ToString("N"),"stage",ReviewedPpsCandidateContract.Gpu,true,ReviewedPpsCandidateContract.DtsDurationPolicy);
            var partial=new WorkerSource("stage",ReviewedPpsCandidateContract.Destination(cmd)+".partial",new(10000,456,"invented-stage"),H('b'));
            var config=new {stateRoot=state,roots=new[]{new{id="source",path=sourceRoot,role="source"},new{id="stage",path=stage,role="staging"}}};
            var historicalPath=Path.Combine(history,"old.json");File.WriteAllText(historicalPath,ExecutionContract.Serialize(new{configuration=config,command=cmd,toolsRoot=tools}));
            var commit=new string('c',40);var tree=new string('d',40);var bytes=Hash(historicalPath);
            var historicalSha=D(new{algorithm="reviewed-pps-local-full-title-invocation-v1",sourceCommit=commit,tree,invocationPath=historicalPath,invocationBytesSha256=bytes,commandSha256=D(cmd)});
            var hist=new{algorithm=ManagedRecoveryPlanContract.HistoricalAlgorithm,historicalInvocationPath=historicalPath,
                historicalInstallationCommit=commit,historicalInstallationTree=tree,historicalInvocationBytesSha256=bytes,historicalInvocationSha256=historicalSha,
                historicalCommandSha256=D(cmd),intentSha256=D(cmd),historicalCommand=cmd,candidate=partial,sourceProofSha256=D(sourceProof)};
            var prior=new{algorithm=ManagedRecoveryPlanContract.HistoricalAlgorithm,reviewSha256=D(hist),review=hist,historicalInvocationSha256=historicalSha,
                historicalCommandSha256=D(cmd),intentSha256=D(cmd),source=src,candidate=partial,sourceProofSha256=D(sourceProof),sourceProof,
                outputProof=new{invented="contract-only"},dtsNormalizationSha256=H('c'),fullDecodePerformed=true,terminalReceiptEligible=false,executable=false,archiveEligible=false};
            Review=E(new{algorithm=ManagedRecoveryPlanContract.Algorithm,recoveryReview=hist,approvedRecoveryEvidenceSha256=D(prior),confirmStagingOnly=true});
            var invocation=Path.Combine(Parent,ManagedRecoveryPlanContract.InvocationName);
            File.WriteAllText(invocation,ExecutionContract.Serialize(new{configuration=config,review=Review,recovery=prior,toolsRoot=tools}));
            Plan=new(1,commit,tree,invocation,Hash(invocation),D(Review),D(prior),cmd,D(cmd),partial,manager,Hash(manager),companion,Hash(companion),Now.AddMinutes(-1),Now.AddHours(2),false);
        }
        public string Write(ManagedRecoveryPlan p){File.WriteAllText(PlanPath,ExecutionContract.Serialize(p));return Hash(PlanPath);}
        public void Dispose()=>Directory.Delete(Home,true);
        public JsonElement Result(bool archive=false,bool wrongIdentity=false)
        {
            var cmd=Plan.Command;var source=cmd.SourceReview.Review.Source;
            var final=Plan.HistoricalCandidate with{RelativePath=ReviewedPpsCandidateContract.Destination(cmd),Sha256=wrongIdentity?H('e'):Plan.HistoricalCandidate.Sha256};
            var norm=new{invented="not genuine DTS"};
            var output=new{algorithm="hevc-unspecified-colour-reviewed-pps-output-proof-v2",sourceProofSha256=cmd.SourceProofSha256,
                core=new{source,candidate=final,archiveEligible=false,executable=false},archiveEligible=false,executable=false,dtsNormalization=norm,dtsNormalizationSha256=D(norm)};
            var compare=new{algorithm="reviewed-pps-dts-final-path-equivalence-v1",commandSha256=Plan.CommandSha256,sourceProofSha256=cmd.SourceProofSha256,
                historicalCandidate=Plan.HistoricalCandidate,finalCandidate=final,finalOutputProofSha256=D(output),finalDtsNormalizationSha256=D(norm),structuralComparisonOnly=true,executable=false,archiveEligible=false};
            return E(new{algorithm=ManagedRecoveryPlanContract.Algorithm,reviewSha256=Plan.ReviewSha256,review=Review,
                approvedRecoveryEvidenceSha256=Plan.ApprovedRecoveryEvidenceSha256,freshRecoveryEvidenceSha256=Plan.ApprovedRecoveryEvidenceSha256,
                source,historicalCandidate=Plan.HistoricalCandidate,finalCandidate=final,sourceProofSha256=cmd.SourceProofSha256,finalOutputProof=output,comparison=compare,
                origin="abandoned-verified-partial-recovery",fullDecodePerformed=true,terminalReceiptEligible=false,executable=false,archiveEligible=archive});
        }
    }
    static ManagedRecoveryResult Sign(ECDsa key,ManagedRecoveryStart start,JsonElement result)
    {
        var r=new ManagedRecoveryResult(start.ClaimId,start.PlanSha256,D(result),result,"");
        return r with{ReceiptSignature=Convert.ToBase64String(key.SignData(ManagedRecoveryPlanContract.SignatureBytes(r),HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation))};
    }
    [Fact]
    public void ExactImmutablePlanOnlyAndStrictCandidateAdmissionUnchanged()
    {
        using var s=new Scratch();var p=s.Plan;
        Assert.Equal(ExecutionContract.Serialize(p),ExecutionContract.Serialize(ManagedRecoveryPlanContract.ReadApproved(s.PlanPath,s.Write(p),s.Now)));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryPlanContract.ReadApproved(s.PlanPath,H('e'),s.Now));
        foreach(var changed in new[]{p with{ReviewSha256=H('e')},p with{ApprovedRecoveryEvidenceSha256=H('e')},p with{ApprovedUntilUtc=s.Now},p with{ApprovedUntilUtc=s.Now.AddHours(13)},
            p with{HistoricalCandidate=p.HistoricalCandidate with{RelativePath="different.mkv.partial"}},p with{ManagerSha256=H('e')},p with{InvocationBytesSha256=H('e')},
            p with{Command=p.Command with{DtsDurationPolicy=null},CommandSha256=D(p.Command with{DtsDurationPolicy=null})}})
            Assert.Throws<InvalidDataException>(()=>ManagedRecoveryPlanContract.ReadApproved(s.PlanPath,s.Write(changed),s.Now));
    }
    [Fact]
    public void SignedRecoveryReceiptCorrelatesExactClaimAndFinalStagingIdentity()
    {
        using var s=new Scratch();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);using var other=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var start=new ManagedRecoveryStart(D(s.Plan),Guid.NewGuid().ToString("N"),s.Plan.CommandSha256,s.Plan.ReviewSha256);var r=Sign(key,start,s.Result());var spki=key.ExportSubjectPublicKeyInfo();
        Assert.Equal(s.Plan.HistoricalCandidate.Sha256,ManagedRecoveryPlanContract.ValidateResult(s.Plan,start,r,spki).Sha256);
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryPlanContract.ValidateResult(s.Plan,start,r,other.ExportSubjectPublicKeyInfo()));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryPlanContract.ValidateResult(s.Plan,start with{ClaimId=Guid.NewGuid().ToString("N")},r,spki));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryPlanContract.ValidateResult(s.Plan,start,r with{ResultSha256=H('e')},spki));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryPlanContract.ValidateResult(s.Plan,start,Sign(key,start,s.Result(archive:true)),spki));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryPlanContract.ValidateResult(s.Plan,start,Sign(key,start,s.Result(wrongIdentity:true)),spki));
    }
    [Fact]
    public void RecoveryProgressIsActualBoundedPhaseNotEncodeTelemetry()
    {
        using var s=new Scratch();var start=new ManagedRecoveryStart(D(s.Plan),Guid.NewGuid().ToString("N"),s.Plan.CommandSha256,s.Plan.ReviewSha256);
        var hb=new ManagedRecoveryHeartbeat(start.ClaimId,"recovery-hash-before",1);
        ManagedRecoveryPlanContract.ValidateHeartbeat(start,hb,0);
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryPlanContract.ValidateHeartbeat(start,hb,1));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryPlanContract.ValidateHeartbeat(start,hb with{Phase="encoding"},0));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryPlanContract.ValidateHeartbeat(start,hb with{Sequence=ManagedRecoveryPlanContract.MaxReports+1},ManagedRecoveryPlanContract.MaxReports));
    }
}
