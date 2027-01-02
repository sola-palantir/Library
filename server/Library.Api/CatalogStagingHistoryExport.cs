using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;

namespace Library.Api;

// Explicit local, read-only historical bridge. Never launches the server,
// neither publishes nor registers media, issues a grant/key/claim, searches
// for a ledger, repairs a witness, or accepts caller-selected database paths.
internal static class CatalogStagingHistoryExport
{
    internal const string Option="--export-catalog-promotion-history";
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,MaxDepth=64
    };
    static void Require(bool ok,string detail)
    {if(!ok)throw new InvalidDataException("Historical staging export refused: "+detail+".");}
    internal static (string Parent,string Database,string Witness) HistoricalPaths(string planPath)
    {
        string exact=ManagedCandidateAppPlanContract.Absolute(planPath);
        string parent=Path.GetDirectoryName(exact)!;
        string name=Path.GetFileName(parent);
        const string prefix=ManagedCandidateAppPlanContract.FullTitleParentPrefix;
        Require(Path.GetFileName(exact)==ManagedCandidateAppPlanContract.PlanName&&
            name.StartsWith(prefix,StringComparison.Ordinal)&&Guid.TryParseExact(name[prefix.Length..],"N",out var uuid)&&
            uuid!=Guid.Empty&&name==prefix+uuid.ToString("N"),"exact named historical full-title plan required");
        return (parent,Path.Combine(parent,"controller-state","queue.sqlite"),Path.Combine(parent,"admin-witness","witness.json"));
    }
    static byte[] Read(FileStream file,int maximum)
    {
        Require(file.CanRead&&file.CanSeek&&file.Length is >0&&file.Length<=maximum,"bounded pinned canonical input required");
        file.Position=0;var bytes=new byte[checked((int)file.Length)];file.ReadExactly(bytes);
        Require(file.ReadByte()==-1,"pinned input length changed");file.Position=0;return bytes;
    }
    internal static ManagedCandidateAppPlan ReadHistoricalPlan(byte[] bytes,CatalogStagingReview review)
    {
        Require(bytes is {Length:>0 and <=131072}&&
            Convert.ToHexStringLower(SHA256.HashData(bytes))==review.ApprovedCandidatePlanSha256,
            "exact approved historical plan bytes differ");
        var plan=JsonSerializer.Deserialize<ManagedCandidateAppPlan>(bytes,Strict)
            ??throw new InvalidDataException("Missing historical plan.");
        Require(bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(plan))),
            "canonical historical plan required");
        CatalogStagingReviewContract.MatchPlan(review,plan);
        Require(plan.ApprovedFromUtc is not null,"historical approval window required");
        return plan;
    }
    internal static CatalogPromotionHistory Read(string reviewPath,string reviewSha,string historicalPlanPath)
    {
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("Historical staging export requires Windows x64.");
        var paths=HistoricalPaths(historicalPlanPath);
        var exactReview=ManagedCandidateAppPlanContract.Absolute(reviewPath);
        var reviewName=CatalogStagingReviewContract.FileName(reviewSha);
        Require(Path.GetFileName(exactReview)==reviewName&&
            !ManagedCandidateAppPlanContract.SameOrUnder(exactReview,paths.Parent),
            "exact reviewed download must remain outside prior candidate workspace");

        // Hold the actual physical parents and read-only single-link file
        // handles through all hash/plan/terminal evidence validation.
        using var reviewScope=new WindowsRecoveryControllerScope(Path.GetDirectoryName(exactReview)!);
        using var historyScope=new WindowsRecoveryControllerScope(paths.Parent);
        using var reviewFile=reviewScope.OpenHistoryParentRead(reviewName);
        using var planFile=historyScope.OpenHistoryParentRead(ManagedCandidateAppPlanContract.PlanName);
        var reviewBytes=Read(reviewFile,CatalogStagingReviewContract.MaximumBytes);
        var review=CatalogStagingReviewContract.ReadApproved(reviewBytes,reviewSha);
        var planBytes=Read(planFile,131072);
        var plan=ReadHistoricalPlan(planBytes,review);
        // Historical approval may be expired today. Validate the immutable
        // plan at its recorded issue time; the terminal reader independently
        // revalidates it at actual accepted-receipt time.
        var approved=ManagedCandidateAppPlanContract.ReadApproved(historicalPlanPath,
            review.ApprovedCandidatePlanSha256,plan.ApprovedFromUtc!.Value);
        Require(ExecutionContract.Serialize(approved)==ExecutionContract.Serialize(plan),"historical plan changed while pinned");
        var expected=new NativeCandidateTerminalEvidenceReview(review.QueueInstanceId,review.JobId,review.CommandSha256,review.SignedReceiptSha256);
        var history=NativeCandidateQueueStore.ReadCatalogPromotionHistory(paths.Database,paths.Witness,expected,
            historicalPlanPath,review.ApprovedCandidatePlanSha256);
        CatalogStagingReviewContract.MatchHistory(review,history);

        reviewScope.AssertHistoryParentFile(reviewName,reviewFile);
        historyScope.AssertHistoryParentFile(ManagedCandidateAppPlanContract.PlanName,planFile);
        Require(reviewBytes.AsSpan().SequenceEqual(Read(reviewFile,CatalogStagingReviewContract.MaximumBytes))&&
            planBytes.AsSpan().SequenceEqual(Read(planFile,131072)),"pinned reviewed input changed");
        return history;
    }
    internal static int Command(string[] args,TextWriter output,TextWriter error)
    {
        try
        {
            Require(args.Length==4&&args[0]==Option,"exact explicit local review arguments required");
            var history=Read(args[1],args[2],args[3]);
            var canonical=ExecutionContract.Serialize(history);
            Require(Encoding.UTF8.GetByteCount(canonical)<=CatalogCandidatePromotionContract.MaximumHistoryBytes,
                "bounded canonical history required");
            // Output only the exact canonical trusted local evidence, with no
            // trailing newline, progress text or unverified payload.
            output.Write(canonical);return 0;
        }
        catch(Exception)
        {
            error.WriteLine("Historical staging export refused; no publication or catalog mutation was authorized.");
            return 2;
        }
    }
}
