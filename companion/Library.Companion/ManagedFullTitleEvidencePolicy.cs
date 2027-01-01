using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;

namespace Library.Companion;

// Typed proof binding for the explicitly administratively reviewed strict
// full-title path. Native execution independently re-hashes and recomputes
// the whole-title proof under pinned source and tool handles.
internal static class ManagedFullTitleEvidencePolicy
{
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false, AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow, MaxDepth=64
    };
    static void Require(bool ok)
    {
        if(!ok)throw new InvalidDataException("Exact reviewed strict full-title proof required.");
    }
    internal static AvcReviewedPpsSourceProof Read(byte[] bytes, ManagedCandidateAppPlan plan)
    {
        Require(ManagedCandidateAppPlanContract.IsFullTitle(plan)&&bytes is {Length:>0 and <=131072}&&
            Convert.ToHexStringLower(SHA256.HashData(bytes))==plan.GeneratedEvidenceSha256);
        var proof=JsonSerializer.Deserialize<AvcReviewedPpsSourceProof>(bytes,Strict)
            ??throw new InvalidDataException("Missing exact reviewed source proof.");
        Require(bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(proof))));
        MatchSource(plan.Command,proof);
        return proof;
    }
    internal static void MatchSource(ReviewedPpsCandidateCommand command,AvcReviewedPpsSourceProof proof)
    {
        Require(command.SourceReview.EditorialClockPolicy is null&&command.DtsDurationPolicy is null&&
            !proof.ArchiveEligible&&!proof.Executable);
        ReviewedPpsCandidatePolicy.MatchSource(command,proof);
    }
    internal static void MatchResult(ReviewedPpsCandidateCommand command,AvcReviewedPpsSourceProof expected,ReviewedPpsCandidateResult result)
    {
        ReviewedPpsCandidatePolicy.Match(command,result);
        MatchSource(command,result.SourceProof);
        Require(ExecutionContract.Serialize(expected)==ExecutionContract.Serialize(result.SourceProof)&&
            !result.ArchiveEligible&&!result.OutputProof.ArchiveEligible&&!result.OutputProof.Executable&&
            result.OutputProof.DtsNormalization is null&&result.OutputProof.DtsNormalizationSha256 is null);
    }
}
