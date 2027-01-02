using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Execution;

// Seven exact historical review identifiers exported by the installed
// Candidate Jobs page. This record is deliberately neither a receipt nor a
// promotion authority, and contains no paths, keys, grants or executable data.
public sealed record CatalogStagingReview(int Version,string QueueInstanceId,string JobId,
    string CommandSha256,string SignedReceiptSha256,string ApprovedCandidatePlanSha256,
    string CatalogSelectionSha256);

public static class CatalogStagingReviewContract
{
    public const int Version=1;
    public const int MaximumBytes=4096;
    const string FilePrefix="library-staging-review-";
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,MaxDepth=8
    };
    static void Require([DoesNotReturnIf(false)] bool ok,string detail)
    {if(!ok)throw new InvalidDataException("Staging review refused: "+detail+".");}
    static bool Id(string? value)=>Guid.TryParseExact(value,"N",out var id)&&id!=Guid.Empty&&value==id.ToString("N");
    static bool Hash(string? value)=>value is {Length:64}&&value.All(c=>"0123456789abcdef".Contains(c))&&value.Any(c=>c!='0');
    public static string FileName(string approvedSha)
    {
        Require(Hash(approvedSha),"independently reviewed digest required");
        return FilePrefix+approvedSha+".json";
    }
    public static bool IsCanonicalFileName(string value)=>
        value is not null&&value.Length==FilePrefix.Length+64+5&&value.StartsWith(FilePrefix,StringComparison.Ordinal)&&
        value.EndsWith(".json",StringComparison.Ordinal)&&Hash(value[FilePrefix.Length..^5]);
    public static void Validate(CatalogStagingReview value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Require(value.Version==Version&&Id(value.QueueInstanceId)&&Id(value.JobId)&&
            Hash(value.CommandSha256)&&Hash(value.SignedReceiptSha256)&&
            Hash(value.ApprovedCandidatePlanSha256)&&Hash(value.CatalogSelectionSha256),
            "exact canonical historical review identifiers required");
    }
    public static CatalogStagingReview ReadApproved(byte[] bytes,string approvedSha)
    {
        Require(bytes is {Length:>0 and <=MaximumBytes}&&Hash(approvedSha)&&
            Convert.ToHexStringLower(SHA256.HashData(bytes))==approvedSha,"bounded exact independently reviewed bytes required");
        var review=JsonSerializer.Deserialize<CatalogStagingReview>(bytes,Strict)??throw new InvalidDataException("Missing staging review.");
        Validate(review);
        Require(bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(review))),
            "canonical staging review JSON required");
        return review;
    }
    public static void MatchPlan(CatalogStagingReview review,ManagedCandidateAppPlan plan)
    {
        Validate(review);ArgumentNullException.ThrowIfNull(plan);
        Require(ManagedCandidateAppPlanContract.IsFullTitle(plan)&&plan.CatalogSelectionSha256==review.CatalogSelectionSha256&&
            ManagedCandidateAppPlanContract.Digest(plan)==review.ApprovedCandidatePlanSha256&&
            plan.CommandSha256==review.CommandSha256&&plan.Command is not null&&plan.Command.JobId==review.JobId&&
            ManagedCandidateAppPlanContract.Digest(plan.Command)==review.CommandSha256&&
            plan.Command.SourceReview is not null&&plan.Command.DtsDurationPolicy is null&&plan.Command.SourceReview.EditorialClockPolicy is null,
            "exact prior strict catalog-bound candidate plan differs");
        ReviewedPpsCandidateContract.Validate(plan.Command);
    }
    // Structural cross-binding after the caller independently reads the
    // actual trusted stopped witnessed ledger. Not a stand-alone history
    // approval or replacement for the read-only terminal evidence reader.
    public static void MatchHistory(CatalogStagingReview review,CatalogPromotionHistory history)
    {
        Validate(review);ArgumentNullException.ThrowIfNull(history);
        Require(history.QueueInstanceId==review.QueueInstanceId&&history.ApprovedCandidatePlanSha256==review.ApprovedCandidatePlanSha256&&
            history.SelectionSha256==review.CatalogSelectionSha256&&history.SignedReceiptSha256==review.SignedReceiptSha256,
            "exact historical ledger identifiers differ");
        var signed=CatalogCandidatePromotionContract.ValidateHistory(history,CatalogCandidatePromotionContract.Digest(history));
        var proposal=signed.Payload.Proposal;
        Require(proposal.JobId==review.JobId&&proposal.CommandSha256==review.CommandSha256&&
            proposal.QueueInstanceId==review.QueueInstanceId,"exact previously accepted command or receipt differs");
    }
}
