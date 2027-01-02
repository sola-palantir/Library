using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Execution;

// Separate recovery authority: immutable historical command, exact independently
// reviewed proof, one staged-only action. Never normal candidate admission.
public sealed record ManagedRecoveryPlan(int Version,string InstallationCommit,string InstallationTree,
    string InvocationPath,string InvocationBytesSha256,string ReviewSha256,string ApprovedRecoveryEvidenceSha256,
    ReviewedPpsCandidateCommand Command,string CommandSha256,WorkerSource HistoricalCandidate,
    string ManagerExecutable,string ManagerSha256,string CompanionExecutable,string CompanionSha256,
    DateTimeOffset ApprovedFromUtc,DateTimeOffset ApprovedUntilUtc,bool Reconcile);
public sealed record ManagedRecoveryStart(string PlanSha256,string ClaimId,string CommandSha256,string ReviewSha256);
public sealed record ManagedRecoveryHeartbeat(string ClaimId,string Phase,long Sequence);
public sealed record ManagedRecoveryResult(string ClaimId,string PlanSha256,string ResultSha256,JsonElement Result,string ReceiptSignature);
public sealed record ManagedRecoveryFinish(string ClaimId,string ResultSha256);

public static class ManagedRecoveryPlanContract
{
    public const string PlanName="managed-recovery-plan.json";
    public const string ParentPrefix="library-candidate-recovery-";
    public const string InvocationName="recovery-invocation.json";
    public const string Algorithm="reviewed-pps-abandoned-staging-completion-v1";
    public const string HistoricalAlgorithm="reviewed-pps-abandoned-readonly-dts-recovery-v1";
    public const int MaxInvocationBytes=524288;
    public const long MaxReports=32768;
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json)
    {PropertyNameCaseInsensitive=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=64};
    static void Require([DoesNotReturnIf(false)] bool ok,string message){if(!ok)throw new InvalidDataException("Managed staging recovery: "+message);}
    static bool Hex(string? s,int length)=>s is not null&&s.Length==length&&s.All(c=>"0123456789abcdef".Contains(c))&&s.Any(c=>c!='0');
    static bool Id(string? value)=>Guid.TryParseExact(value,"N",out var id)&&id!=Guid.Empty&&value==id.ToString("N");
    static string D<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    static string S(JsonElement o,string key)=>o.GetProperty(key).GetString()??throw new InvalidDataException("Missing exact recovery field.");
    static T Read<T>(JsonElement e)=>e.Deserialize<T>(Strict)??throw new InvalidDataException("Missing exact typed recovery field.");
    static bool Shape(JsonElement o,params string[] names)=>o.ValueKind==JsonValueKind.Object&&o.EnumerateObject().Select(p=>p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(names);
    static bool Flag(JsonElement o,string name,bool value)=>o.GetProperty(name).ValueKind==(value?JsonValueKind.True:JsonValueKind.False);
    static bool Disjoint(string a,string b)=>!ManagedCandidateAppPlanContract.SameOrUnder(a,b)&&!ManagedCandidateAppPlanContract.SameOrUnder(b,a);
    public static TimeSpan Remaining(ManagedRecoveryPlan p,DateTimeOffset now)
    {
        Require(now.Offset==TimeSpan.Zero&&p.ApprovedFromUtc.Offset==TimeSpan.Zero&&p.ApprovedUntilUtc.Offset==TimeSpan.Zero&&
            p.ApprovedFromUtc<=now&&now<p.ApprovedUntilUtc&&p.ApprovedUntilUtc-p.ApprovedFromUtc<=TimeSpan.FromHours(12),
            "explicit active UTC approval within 12 hours required");
        return p.ApprovedUntilUtc-now;
    }
    static byte[] Bytes(FileStream f,int limit)
    {
        Require(f.Length is >0&&f.Length<=limit,"bounded canonical bytes required");f.Position=0;
        var bytes=new byte[checked((int)f.Length)];f.ReadExactly(bytes);Require(f.ReadByte()==-1,"changed file length");f.Position=0;return bytes;
    }
    public static ManagedRecoveryPlan ReadApproved(string planPath,string approvedSha,DateTimeOffset? now=null)
    {
        using var file=ManagedCandidateAppPlanContract.OpenVerifiedFile(planPath,approvedSha);
        var raw=Bytes(file,131072);
        var plan=JsonSerializer.Deserialize<ManagedRecoveryPlan>(raw,Strict)??throw new InvalidDataException("Missing approved recovery plan.");
        Require(raw.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(plan))),"canonical plan bytes required");
        ValidateApprovedPlan(planPath,plan,now??DateTimeOffset.UtcNow);
        return plan;
    }
    public static void ValidateApprovedPlan(string planPath,ManagedRecoveryPlan p,DateTimeOffset now)
    {
        _=Remaining(p,now);
        planPath=ManagedCandidateAppPlanContract.Absolute(planPath);
        var parent=Path.GetDirectoryName(planPath)!;string name=Path.GetFileName(parent);
        Require(Path.GetFileName(planPath)==PlanName&&name.StartsWith(ParentPrefix,StringComparison.Ordinal)&&Id(name[ParentPrefix.Length..]),"dedicated named recovery parent required");
        Require(p.Version==1&&Hex(p.InstallationCommit,40)&&Hex(p.InstallationTree,40)&&
            new[]{p.InvocationBytesSha256,p.ReviewSha256,p.ApprovedRecoveryEvidenceSha256,p.CommandSha256,p.ManagerSha256,p.CompanionSha256}.All(x=>Hex(x,64)),"exact plan/provenance/digests required");
        ReviewedPpsCandidateContract.Validate(p.Command);
        var c=p.Command;var src=c.SourceReview.Review.Source;var partial=p.HistoricalCandidate;
        Require(Id(c.JobId)&&D(c)==p.CommandSha256&&c.DtsDurationPolicy==ReviewedPpsCandidateContract.DtsDurationPolicy&&
            (c.SourceReview.EditorialClockPolicy is null||c.Profile==ReviewedPpsCandidateContract.Gpu)&&partial is not null&&partial.Observation is not null&&
            partial.RootId==c.TargetRootId&&partial.RelativePath==ReviewedPpsCandidateContract.Destination(c)+".partial"&&
            partial.Observation.Bytes>0&&partial.Observation.Bytes<=ReviewedPpsCandidateContract.MaximumSourceBytes&&partial.Observation.Identity!=src.Observation.Identity&&
            Hex(partial.Sha256,64)&&partial.Sha256!=src.Sha256,"exact independently opted-in historical command and retained partial required");
        Require(p.InvocationPath==Path.Combine(parent,InvocationName),"fixed sibling recovery invocation required");
        using var inv=ManagedCandidateAppPlanContract.OpenVerifiedFile(p.InvocationPath,p.InvocationBytesSha256);
        var raw=Bytes(inv,MaxInvocationBytes);
        using var doc=JsonDocument.Parse(raw,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=64});
        var body=doc.RootElement;
        Require(Shape(body,"configuration","review","recovery","toolsRoot"),"exact recovery invocation envelope required");
        var review=body.GetProperty("review");var prior=body.GetProperty("recovery");var h=review.GetProperty("recoveryReview");
        Require(D(review)==p.ReviewSha256&&D(prior)==p.ApprovedRecoveryEvidenceSha256&&S(review,"algorithm")==Algorithm&&Flag(review,"confirmStagingOnly",true)&&
            S(review,"approvedRecoveryEvidenceSha256")==p.ApprovedRecoveryEvidenceSha256&&S(h,"algorithm")==HistoricalAlgorithm&&
            S(h,"historicalCommandSha256")==p.CommandSha256&&S(h,"intentSha256")==p.CommandSha256&&
            D(h.GetProperty("historicalCommand"))==p.CommandSha256&&S(h,"sourceProofSha256")==c.SourceProofSha256&&
            Read<WorkerSource>(h.GetProperty("candidate"))==partial&&S(prior,"algorithm")==HistoricalAlgorithm&&
            S(prior,"reviewSha256")==D(h)&&D(prior.GetProperty("review"))==D(h)&&
            S(prior,"historicalCommandSha256")==p.CommandSha256&&S(prior,"historicalInvocationSha256")==S(h,"historicalInvocationSha256")&&
            S(prior,"intentSha256")==p.CommandSha256&&S(prior,"sourceProofSha256")==c.SourceProofSha256&&
            D(prior.GetProperty("sourceProof"))==c.SourceProofSha256&&Read<WorkerSource>(prior.GetProperty("source"))==src&&
            Read<WorkerSource>(prior.GetProperty("candidate"))==partial&&Flag(prior,"fullDecodePerformed",true)&&
            Flag(prior,"terminalReceiptEligible",false)&&Flag(prior,"executable",false)&&Flag(prior,"archiveEligible",false)&&
            Hex(S(prior,"dtsNormalizationSha256"),64),"exact approved historical evidence and evidence-only scope required");
        // Native worker repeats complete typed structural validation and freshly
        // proves historical invocation, source, retained candidate and final.
        var config=body.GetProperty("configuration");Require(Shape(config,"stateRoot","roots"),"exact worker configuration required");
        string state=ManagedCandidateAppPlanContract.Absolute(S(config,"stateRoot"));
        var roots=config.GetProperty("roots").EnumerateArray().ToArray();
        Require(roots.Length==2&&roots.All(r=>Shape(r,"id","path","role")),"two explicit roots required");
        string source=ManagedCandidateAppPlanContract.Absolute(S(roots.Single(r=>S(r,"id")==src.RootId&&S(r,"role") is "source" or "library"),"path"));
        string stage=ManagedCandidateAppPlanContract.Absolute(S(roots.Single(r=>S(r,"id")==partial.RootId&&S(r,"role")=="staging"),"path"));
        string tools=ManagedCandidateAppPlanContract.Absolute(S(body,"toolsRoot"));
        string historic=ManagedCandidateAppPlanContract.Absolute(S(h,"historicalInvocationPath"));
        if(OperatingSystem.IsWindows())
        {
            NativeCandidatePathBudget.ValidateWorkerPaths(state,stage);
            NativeCandidatePathBudget.ValidateInputs(source,src.RelativePath,tools);
            NativeCandidatePathBudget.ValidateExistingPath(historic,"historical invocation");
        }
        string historicBytes=S(h,"historicalInvocationBytesSha256"),historicCommit=S(h,"historicalInstallationCommit"),historicTree=S(h,"historicalInstallationTree");
        Require(Hex(historicCommit,40)&&Hex(historicTree,40)&&Hex(historicBytes,64)&&
            D(new {algorithm="reviewed-pps-local-full-title-invocation-v1",sourceCommit=historicCommit,tree=historicTree,
                invocationPath=historic,invocationBytesSha256=historicBytes,commandSha256=p.CommandSha256})==S(h,"historicalInvocationSha256"),
                "historical invocation digest differs");
        string manager=ManagedCandidateAppPlanContract.Absolute(p.ManagerExecutable),companion=ManagedCandidateAppPlanContract.Absolute(p.CompanionExecutable);
        string package=Path.GetDirectoryName(Path.GetDirectoryName(manager)!)!;
        Require(manager==Path.Combine(package,"manager","Library.Manager.exe")&&companion==Path.Combine(package,"companion","Library.Companion.exe"),"fixed sibling package apphosts required");
        string[] disjoint=[parent,source,stage,state,tools,package];
        for(int i=0;i<disjoint.Length;i++)for(int j=i+1;j<disjoint.Length;j++)Require(Disjoint(disjoint[i],disjoint[j]),"overlapping reviewed roots refused");
        Require(disjoint.All(r=>!ManagedCandidateAppPlanContract.SameOrUnder(historic,r)),"historical invocation outside reviewed roots required");
        using var managerFile=ManagedCandidateAppPlanContract.OpenVerifiedFile(manager,p.ManagerSha256);
        using var companionFile=ManagedCandidateAppPlanContract.OpenVerifiedFile(companion,p.CompanionSha256);
        if(OperatingSystem.IsWindows())ManagedCandidatePhysicalIsolation.ValidateRecovery(disjoint,Path.GetDirectoryName(historic)!);
    }
    public static void ValidateStart(ManagedRecoveryPlan p,string planSha,ManagedRecoveryStart start)
    {
        Require(Hex(planSha,64)&&start.PlanSha256==planSha&&Id(start.ClaimId)&&start.CommandSha256==p.CommandSha256&&start.ReviewSha256==p.ReviewSha256,"exact immutable recovery claim required");
    }
    public static void ValidateHeartbeat(ManagedRecoveryStart start,ManagedRecoveryHeartbeat heartbeat,long previous)
    {
        Require(heartbeat.ClaimId==start.ClaimId&&previous>=0&&heartbeat.Sequence==previous+1&&heartbeat.Sequence<=MaxReports&&
            heartbeat.Phase is "recovery-hash-before" or "preflight-inventory" or "preflight-frames" or "preflight-packets" or
            "verify-inventory" or "verify-frames" or "verify-packets" or "verify-dts-packets" or "verify-dts-frames" or "verify-decode" or "verify-hashes" or
            "recovery-hash-after" or "recovery-publishing" or "recovery-intent" or "recovery-verified" or "recovery-published" or "recovery-completed", "exact bounded native recovery phase required");
    }
    // Receipt signature is distinct from ordinary signed terminal receipts.
    // The independent receipt key is learned only on the pinned private launch.
    public static byte[] SignatureBytes(ManagedRecoveryResult r)=>Encoding.UTF8.GetBytes(ExecutionContract.Serialize(new {
        algorithm="managed-staging-recovery-receipt-v1",r.ClaimId,r.PlanSha256,r.ResultSha256,r.Result}));
    public static WorkerSource ValidateResult(ManagedRecoveryPlan p,ManagedRecoveryStart start,ManagedRecoveryResult r,byte[] receiptSpki)
    {
        ValidateStart(p,start.PlanSha256,start);
        Require(r.ClaimId==start.ClaimId&&r.PlanSha256==start.PlanSha256&&Hex(r.ResultSha256,64)&&r.ResultSha256==D(r.Result)&&
            Encoding.UTF8.GetByteCount(r.Result.GetRawText())<=262144,"exact claimed result digest required");
        _=NativeReceiptRoundtrip.PublicKeyDigest(receiptSpki);
        using var key=ECDsa.Create();key.ImportSubjectPublicKeyInfo(receiptSpki,out int consumed);
        byte[] sig=Convert.FromBase64String(r.ReceiptSignature);
        Require(consumed==receiptSpki.Length&&sig.Length==64&&Convert.ToBase64String(sig)==r.ReceiptSignature&&
            key.VerifyData(SignatureBytes(r),sig,HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation),"exact authenticated recovery receipt required");
        var e=r.Result;var final=Read<WorkerSource>(e.GetProperty("finalCandidate"));
        Require(S(e,"algorithm")==Algorithm&&S(e,"origin")=="abandoned-verified-partial-recovery"&&S(e,"reviewSha256")==p.ReviewSha256&&D(e.GetProperty("review"))==p.ReviewSha256&&
            S(e,"approvedRecoveryEvidenceSha256")==p.ApprovedRecoveryEvidenceSha256&&S(e,"freshRecoveryEvidenceSha256")==p.ApprovedRecoveryEvidenceSha256&&
            S(e,"sourceProofSha256")==p.Command.SourceProofSha256&&Read<WorkerSource>(e.GetProperty("source"))==p.Command.SourceReview.Review.Source&&
            Read<WorkerSource>(e.GetProperty("historicalCandidate"))==p.HistoricalCandidate&&final.RootId==p.HistoricalCandidate.RootId&&
            final.RelativePath==ReviewedPpsCandidateContract.Destination(p.Command)&&final.Observation==p.HistoricalCandidate.Observation&&final.Sha256==p.HistoricalCandidate.Sha256&&
            Flag(e,"fullDecodePerformed",true)&&Flag(e,"terminalReceiptEligible",false)&&Flag(e,"executable",false)&&Flag(e,"archiveEligible",false),"verified staging-only result identity differs");
        var output=e.GetProperty("finalOutputProof");var core=output.GetProperty("core");
        Require(S(output,"algorithm")=="hevc-unspecified-colour-reviewed-pps-output-proof-v2"&&
            Read<WorkerSource>(core.GetProperty("candidate"))==final&&Read<WorkerSource>(core.GetProperty("source"))==p.Command.SourceReview.Review.Source&&
            S(output,"sourceProofSha256")==p.Command.SourceProofSha256&&
            Flag(output,"archiveEligible",false)&&Flag(output,"executable",false)&&Flag(core,"archiveEligible",false)&&Flag(core,"executable",false)&&
            Hex(S(output,"dtsNormalizationSha256"),64)&&D(output.GetProperty("dtsNormalization"))==S(output,"dtsNormalizationSha256"),"exact final normalized output proof required");
        var comparison=e.GetProperty("comparison");
        Require(S(comparison,"algorithm")=="reviewed-pps-dts-final-path-equivalence-v1"&&S(comparison,"commandSha256")==p.CommandSha256&&
            S(comparison,"sourceProofSha256")==p.Command.SourceProofSha256&&Read<WorkerSource>(comparison.GetProperty("historicalCandidate"))==p.HistoricalCandidate&&
            Read<WorkerSource>(comparison.GetProperty("finalCandidate"))==final&&S(comparison,"finalOutputProofSha256")==D(output)&&
            S(comparison,"finalDtsNormalizationSha256")==S(output,"dtsNormalizationSha256")&&Flag(comparison,"structuralComparisonOnly",true)&&
            Flag(comparison,"executable",false)&&Flag(comparison,"archiveEligible",false),"actual final-path comparison missing or differs");
        return final;
    }
}
