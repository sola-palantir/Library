using System.Text.Json;
using System.Diagnostics.CodeAnalysis;
using Library.Execution;

namespace Library.Companion;

public sealed record AbandonedReviewedPpsCompletionReview(string Algorithm,
    AbandonedReviewedPpsRecoveryReview RecoveryReview,string ApprovedRecoveryEvidenceSha256,bool ConfirmStagingOnly);
public sealed record AbandonedReviewedPpsCompletionIntent(string Algorithm,string ReviewSha256,
    AbandonedReviewedPpsCompletionReview Review,string RecoveryEvidenceSha256);
public sealed record AbandonedReviewedPpsCompletionVerified(string Algorithm,string ReviewSha256,
    string RecoveryEvidenceSha256,WorkerSource Partial,string OutputProofSha256,
    AbandonedReviewedPpsRecoveryEvidence FreshRecoveryEvidence);
public sealed record AbandonedReviewedPpsCompletionEvidence(string Algorithm,string ReviewSha256,
    AbandonedReviewedPpsCompletionReview Review,string ApprovedRecoveryEvidenceSha256,string FreshRecoveryEvidenceSha256,
    WorkerSource Source,WorkerSource HistoricalCandidate,WorkerSource FinalCandidate,string SourceProofSha256,
    HevcReviewedPpsOutputProof FinalOutputProof,ReviewedPpsDtsFinalPathEvidence Comparison,
    string Origin="abandoned-verified-partial-recovery",bool FullDecodePerformed=true,
    bool TerminalReceiptEligible=false,bool Executable=false,bool ArchiveEligible=false);

public static class AbandonedReviewedPpsCompletionPolicy
{
    public const string Algorithm="reviewed-pps-abandoned-staging-completion-v1";
    const string MaximumEvidenceError="bounded canonical recovery completion evidence required";
    const int MaxBytes=262144;
    static readonly JsonSerializerOptions Json=new(ExecutionContract.Json)
    { UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    static string D<T>(T value)=>AvcUnspecifiedProofPolicy.Digest(value);
    static void Require([DoesNotReturnIf(false)] bool test,string detail)
    {
        if(!test)throw new IOException("Abandoned staging completion refused: "+detail);
    }
    static bool Same<T>(T x,T y)=>ExecutionContract.Serialize(x)==ExecutionContract.Serialize(y);
    static T Freeze<T>(T value) where T:class
    {
        Require(value is not null,MaximumEvidenceError);
        string json=ExecutionContract.Serialize(value);
        Require(System.Text.Encoding.UTF8.GetByteCount(json)<=MaxBytes,MaximumEvidenceError);
        return JsonSerializer.Deserialize<T>(json,Json)??throw new IOException(MaximumEvidenceError);
    }
    internal static (AbandonedReviewedPpsCompletionReview Review,AbandonedReviewedPpsRecoveryEvidence PriorEvidence,string ReviewSha256)
        Validate(AbandonedReviewedPpsCompletionReview input,AbandonedReviewedPpsRecoveryEvidence priorEvidence,IReadOnlySet<string> approvals)
    {
        ArgumentNullException.ThrowIfNull(approvals);
        var review=Freeze(input);var prior=Freeze(priorEvidence);
        string sha=D(review);
        Require(review.Algorithm==Algorithm&&review.ConfirmStagingOnly&&approvals.Contains(sha)&&
            review.RecoveryReview is not null&&review.ApprovedRecoveryEvidenceSha256==D(prior),
            "exact independently approved staging-only review and recovery evidence required");
        ValidateRecovery(review.RecoveryReview,prior);
        return (review,prior,sha);
    }
    // Structural validation only: the caller must independently approve this
    // digest and perform native verification. No authority is issued here.
    public static string ValidateReviewStructure(AbandonedReviewedPpsCompletionReview review,
        AbandonedReviewedPpsRecoveryEvidence prior,string approvedReviewSha256)
        =>Validate(review,prior,new HashSet<string>(StringComparer.Ordinal){approvedReviewSha256}).ReviewSha256;

    public static string ValidateResultStructure(AbandonedReviewedPpsCompletionReview review,
        AbandonedReviewedPpsRecoveryEvidence prior,AbandonedReviewedPpsCompletionEvidence result,string approvedReviewSha256)
    {
        var valid=Validate(review,prior,new HashSet<string>(StringComparer.Ordinal){approvedReviewSha256});
        var intent=CreateIntent(valid.Review,valid.ReviewSha256);
        var verified=VerifyPartial(intent,valid.PriorEvidence,valid.PriorEvidence);
        var frozen=Freeze(result);
        var expected=Complete(intent,verified,valid.PriorEvidence,frozen.FinalOutputProof);
        Require(Same(expected,frozen),"completion result differs from approved prior and final proof");
        return D(frozen);
    }
    static void ValidateRecovery(AbandonedReviewedPpsRecoveryReview review,AbandonedReviewedPpsRecoveryEvidence evidence)
    {
        Require(evidence is not null&&evidence.Review is not null&&evidence.SourceProof is not null&&
            evidence.OutputProof is not null&&evidence.OutputProof.Core is not null,
            "complete recovery proof required");
        var (checkedReview,proof,reviewSha)=WindowsHevcUnspecifiedOutputInspector.ValidateAbandonedRecoveryReview(
            review,evidence.SourceProof,new HashSet<string>(StringComparer.Ordinal){D(review)});
        var cmd=checkedReview.HistoricalCommand;
        Require(evidence.Algorithm==WindowsHevcUnspecifiedOutputInspector.AbandonedRecoveryAlgorithm&&
            evidence.ReviewSha256==reviewSha&&Same(evidence.Review,checkedReview)&&
            evidence.HistoricalInvocationSha256==review.HistoricalInvocationSha256&&
            evidence.HistoricalCommandSha256==review.HistoricalCommandSha256&&evidence.IntentSha256==review.IntentSha256&&
            evidence.Source==cmd.SourceReview.Review.Source&&evidence.Candidate==review.Candidate&&
            evidence.SourceProofSha256==review.SourceProofSha256&&evidence.FullDecodePerformed&&
            !evidence.TerminalReceiptEligible&&!evidence.Executable&&!evidence.ArchiveEligible,
            "historical recovery identity and evidence-only flags differ");
        var output=evidence.OutputProof;
        Require(output.DtsNormalization is not null&&output.DtsNormalizationSha256 is not null&&
            evidence.DtsNormalizationSha256==output.DtsNormalizationSha256&&
            output.DtsNormalizationSha256==D(output.DtsNormalization)&&
            output.Core.Bitstream is not null&&output.Core.Bitstream.ColourTripletEvidence=="explicit-unspecified",
            "exact actual normalized DTS evidence and unspecified colour required");
        HevcUnspecifiedOutputPolicy.MatchReviewedPpsOutput(cmd.SourceReview,proof,review.SourceProofSha256,
            review.Candidate,output,cmd.DtsDurationPolicy);
        ReviewedPpsCandidatePolicy.CheckProfileTiming(cmd.Profile,output.Core.Bitstream);
        ReviewedPpsDtsIntegrationPolicy.ValidateReceipt(cmd.SourceReview,proof,review.SourceProofSha256,
            output.Core,output.DtsNormalization,output.DtsNormalizationSha256);
    }
    internal static AbandonedReviewedPpsCompletionIntent CreateIntent(AbandonedReviewedPpsCompletionReview review,string reviewSha)
    {
        var frozen=Freeze(review);
        Require(frozen.Algorithm==Algorithm&&frozen.ConfirmStagingOnly&&reviewSha==D(frozen),"intent differs from approved review");
        ExecutionContract.Hash(frozen.ApprovedRecoveryEvidenceSha256);
        return new(Algorithm,reviewSha,frozen,frozen.ApprovedRecoveryEvidenceSha256);
    }
    static void CheckIntent(AbandonedReviewedPpsCompletionIntent intent,AbandonedReviewedPpsRecoveryEvidence prior)
    {
        Require(intent is not null&&intent.Review is not null&&intent.Algorithm==Algorithm&&
            intent.ReviewSha256==D(intent.Review)&&intent.RecoveryEvidenceSha256==intent.Review.ApprovedRecoveryEvidenceSha256,
            "invalid completion intent");
        _=Validate(intent.Review,prior,new HashSet<string>(StringComparer.Ordinal){intent.ReviewSha256});
    }
    internal static AbandonedReviewedPpsCompletionVerified VerifyPartial(AbandonedReviewedPpsCompletionIntent intent,
        AbandonedReviewedPpsRecoveryEvidence priorEvidence,AbandonedReviewedPpsRecoveryEvidence freshEvidence)
    {
        CheckIntent(intent,priorEvidence);
        var fresh=Freeze(freshEvidence);
        ValidateRecovery(intent.Review.RecoveryReview,fresh);
        // Neither path nor interpretation changed on the partial: byte-exact
        // proof equality, not an inferred or weakened semantic comparison.
        Require(D(fresh)==intent.RecoveryEvidenceSha256&&Same(priorEvidence,fresh),
            "fresh verified partial differs from approved full recovery evidence");
        return new(Algorithm,intent.ReviewSha256,intent.RecoveryEvidenceSha256,fresh.Candidate,D(fresh.OutputProof),fresh);
    }
    static void CheckVerified(AbandonedReviewedPpsCompletionIntent intent,AbandonedReviewedPpsRecoveryEvidence prior,
        AbandonedReviewedPpsCompletionVerified verified)
    {
        Require(verified is not null&&verified.FreshRecoveryEvidence is not null,"verified partial checkpoint required");
        var expected=VerifyPartial(intent,prior,verified.FreshRecoveryEvidence);
        Require(Same(expected,verified),"verified partial checkpoint differs from exact approved recovery");
    }
    internal static AbandonedReviewedPpsCompletionEvidence Complete(AbandonedReviewedPpsCompletionIntent intent,
        AbandonedReviewedPpsCompletionVerified verified,AbandonedReviewedPpsRecoveryEvidence priorEvidence,
        HevcReviewedPpsOutputProof finalOutputProof)
    {
        CheckVerified(intent,priorEvidence,verified);
        var final=Freeze(finalOutputProof);
        Require(final.Core is not null&&final.Core.Bitstream is not null&&
            final.Core.Bitstream.ColourTripletEvidence=="explicit-unspecified","exact final output proof required");
        var recovery=intent.Review.RecoveryReview;
        var fresh=verified.FreshRecoveryEvidence;
        var comparison=ReviewedPpsDtsFinalPathPolicy.Compare(recovery.HistoricalCommand,
            new HashSet<string>(StringComparer.Ordinal){recovery.HistoricalCommandSha256},fresh.SourceProof,fresh.OutputProof,final);
        return new(Algorithm,intent.ReviewSha256,Freeze(intent.Review),intent.RecoveryEvidenceSha256,D(fresh),
            fresh.Source,fresh.Candidate,final.Core.Candidate,fresh.SourceProofSha256,final,comparison);
    }

    // Pure classification only, no file lookup or publication. Physical
    // callers independently pin and verify the corresponding paths/handles.
    internal static string Classify(AbandonedReviewedPpsCompletionIntent expectedIntent,
        AbandonedReviewedPpsCompletionIntent? storedIntent,AbandonedReviewedPpsCompletionVerified? verified,
        AbandonedReviewedPpsCompletionEvidence? completed,AbandonedReviewedPpsRecoveryEvidence priorEvidence,
        bool partialExists,bool finalExists,bool tornOrLegacyMarkers)
    {
        CheckIntent(expectedIntent,priorEvidence);
        Require(!tornOrLegacyMarkers&&partialExists!=finalExists,"torn/legacy journal, missing candidate or partial/final collision");
        if(storedIntent is null)
        {
            Require(partialExists&&verified is null&&completed is null,"completion checkpoint without matching intent");
            return "new-partial";
        }
        Require(Same(expectedIntent,storedIntent),"conflicting completion intent");
        if(verified is null)
        {
            Require(partialExists&&completed is null,"verified checkpoint missing before publication");
            return "resume-partial";
        }
        CheckVerified(expectedIntent,priorEvidence,verified);
        if(completed is null)return partialExists?"verified-partial":"reconcile-final";
        Require(finalExists,"completed journal cannot refer to retained partial");
        Require(completed.FinalOutputProof is not null,"completed final proof missing");
        var expected=Complete(expectedIntent,verified,priorEvidence,completed.FinalOutputProof);
        Require(Same(expected,completed),"completed evidence does not reconcile exact verified candidate");
        return "completed-final";
    }
}
