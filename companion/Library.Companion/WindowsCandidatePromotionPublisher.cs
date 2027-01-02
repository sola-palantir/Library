using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Execution;

namespace Library.Companion;

// Reusable trusted local publisher, not an HTTP/file-path dispatch endpoint.
// The Manager supplies an independently approved promotion history, plan,
// exact local copy plan, and its separately provisioned private key *after*
// actual explicit catalog approval. No caller-supplied success can be signed.
internal static class WindowsCandidatePromotionPublisher
{
    static void Require(bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Candidate publisher refused: "+reason+".");}
    internal sealed record Published(WindowsCandidatePromotionCopyEvidence NativeEvidence,CatalogPromotionSignedPublication Receipt);
    internal static Published Run(CatalogPromotionHistory history,string approvedHistorySha,
        CatalogPromotionPlan plan,string actualApprovedPlanSha,WindowsCandidatePromotionCopyPlan copyPlan,
        string separatelyApprovedCopySha,string historicalPlanPath,string provisionedPublisherSpki,
        ECDsa localPublisher,CancellationToken cancellation)
    {
        Require(OperatingSystem.IsWindows()&&Environment.Is64BitProcess,"Windows x64 local publisher only");
        ArgumentNullException.ThrowIfNull(localPublisher);
        var now=DateTimeOffset.UtcNow;
        CatalogCandidatePromotionContract.ValidatePlan(plan,history,approvedHistorySha,provisionedPublisherSpki,now);
        Require(CatalogCandidatePromotionContract.Digest(plan)==actualApprovedPlanSha&&
            Convert.ToBase64String(localPublisher.ExportSubjectPublicKeyInfo())==provisionedPublisherSpki,
            "exact locally approved promotion and independently provisioned publisher required");
        var prior=ManagedCandidateAppPlanContract.ReadApproved(historicalPlanPath,history.ApprovedCandidatePlanSha256,history.AcceptedUtc);
        Require(prior.CatalogSelectionSha256==history.SelectionSha256&&prior.InvocationSha256==history.InvocationSha256&&
            prior.CommandSha256==plan.CommandSha256&&prior.Command.JobId==copyPlan.JobId&&prior.Command.SourceReview.Review.Source==plan.Original,
            "historical candidate plan differs from exact accepted review");
        using var pinnedPlan=ManagedCandidateAppPlanContract.OpenVerifiedFile(historicalPlanPath,history.ApprovedCandidatePlanSha256);
        using var invocationFile=ManagedCandidateAppPlanContract.OpenVerifiedFile(prior.InvocationPath,prior.InvocationBytesSha256);
        Require(invocationFile.Length is >0 and <=131072,"bounded historical invocation");
        byte[] bytes=new byte[checked((int)invocationFile.Length)];invocationFile.ReadExactly(bytes);
        var invocation=JsonSerializer.Deserialize<NativeReceiptLocalInvocation>(bytes,ExecutionContract.Json);
        Require(invocation is not null&&Encoding.UTF8.GetBytes(ExecutionContract.Serialize(invocation)).AsSpan().SequenceEqual(bytes)&&
            ReviewedPpsCandidateContract.Digest(invocation.Command)==prior.CommandSha256,
            "exact retained invocation required");
        var sourceRoot=invocation!.Configuration.Roots.Single(r=>r.Id=="source"&&r.Role=="source").Path;
        var stageRoot=invocation.Configuration.Roots.Single(r=>r.Id=="stage"&&r.Role=="staging").Path;
        Require(copyPlan.CatalogPromotionPlanSha256==actualApprovedPlanSha&&copyPlan.PromotionId==plan.PromotionId&&
            copyPlan.Source==plan.Original&&copyPlan.Staged==plan.Staged&&copyPlan.SourceRoot==sourceRoot&&copyPlan.StagedRoot==stageRoot&&
            copyPlan.LibraryRootId==plan.LibraryRootId&&copyPlan.LibraryDirectoryIdentitySha256==plan.LibraryDirectoryIdentitySha256&&
            CatalogCandidatePromotionContract.LibraryRootMapping(copyPlan.LibraryRootId,copyPlan.LibraryRoot)==plan.LibraryRootMappingSha256&&
            WindowsCandidatePromotionCopy.Destination(copyPlan.PromotionId)==plan.Destination&&
            WindowsCandidatePromotionCopy.Digest(copyPlan)==separatelyApprovedCopySha,
            "exact independently reviewed native roots, copy intent and destination differ");
        // Never publish inside the historical controller/journal, retained
        // app package, or tool/state namespace, even through drive aliases.
        // These real directory-chain pins remain live during native copy.
        CatalogPromotionPathBudget.ValidateFreshCopy(copyPlan.LibraryRoot,copyPlan.JournalRoot);
        using var libraryPin=PromotionDirectory.ForPublicationDestination(copyPlan.LibraryRoot,copyPlan.PromotionId);
        if(plan.LibraryDirectoryIdentitySha256 is {} approvedIdentity)libraryPin.RequireDirectoryIdentity(approvedIdentity);
        using var newJournalPin=new PromotionDirectory(copyPlan.JournalRoot);
        if(copyPlan.JournalDirectoryIdentitySha256 is {} approvedJournal)newJournalPin.RequireDirectoryIdentity(approvedJournal);
        using var historicalPin=new PromotionDirectory(Path.GetDirectoryName(historicalPlanPath)!);
        string packagePath=Path.GetDirectoryName(Path.GetDirectoryName(prior.ManagerExecutable)!)!;
        using var packagePin=new PromotionDirectory(packagePath);
        using var toolsPin=new PromotionDirectory(invocation.ToolsRoot);
        string? installedHome=null;
        if(Path.GetFileName(packagePath)=="recovery-workspace"&&
            Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(packagePath)!))=="releases")
            installedHome=Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(packagePath)!));
        using var installPin=installedHome is null?null:new PromotionDirectory(installedHome);
        static bool Disjoint(string a,string b)=>!ManagedCandidateAppPlanContract.SameOrUnder(a,b)&&!ManagedCandidateAppPlanContract.SameOrUnder(b,a);
        var protectedRoots=new[]{historicalPin,packagePin,toolsPin,installPin}.Where(x=>x is not null);
        foreach(var protectedRoot in protectedRoots)
            Require(Disjoint(libraryPin.Physical,protectedRoot!.Physical)&&Disjoint(newJournalPin.Physical,protectedRoot.Physical),
                "library or new publication journal overlaps protected candidate history/installation/tools");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var remaining=plan.ExpiresUtc-DateTimeOffset.UtcNow;
        Require(remaining>TimeSpan.Zero,"expired separately approved publication");
        deadline.CancelAfter(remaining);
        var result=WindowsCandidatePromotionCopy.Run(copyPlan,separatelyApprovedCopySha,actualApprovedPlanSha,deadline.Token);
        libraryPin.AssertDirectories();
        if(plan.LibraryDirectoryIdentitySha256 is {} expectedIdentity)libraryPin.RequireDirectoryIdentity(expectedIdentity);
        Require(result.LibraryDirectoryIdentitySha256==plan.LibraryDirectoryIdentitySha256&&
            result.JournalDirectoryIdentitySha256==copyPlan.JournalDirectoryIdentitySha256,
            "independent native destination or journal directory differs from approved identity");
        if(copyPlan.JournalDirectoryIdentitySha256 is {} expectedJournal)newJournalPin.RequireDirectoryIdentity(expectedJournal);
        newJournalPin.AssertDirectories();historicalPin.AssertDirectories();
        packagePin.AssertDirectories();toolsPin.AssertDirectories();installPin?.AssertDirectories();
        // Only actual native completion and independent final readback from
        // the protected copy implementation reaches the local signing key.
        var publication=new CatalogPromotionPublication(1,actualApprovedPlanSha,approvedHistorySha,history.SelectionSha256,
            history.SignedReceiptSha256,CatalogCandidatePromotionContract.Digest(result),result.Source,result.Staged,result.Final,
            result.IntentSha256,result.VerifiedSha256,result.CompletedSha256,DateTimeOffset.UtcNow,result.IndependentFinalReadback,
            result.OriginalRetained,result.StagedRetained,result.ArchiveEligible,result.Executable,result.LibraryDirectoryIdentitySha256);
        var at=DateTimeOffset.UtcNow;
        CatalogCandidatePromotionContract.ValidatePublication(publication,plan,actualApprovedPlanSha,at);
        deadline.Token.ThrowIfCancellationRequested();
        var signature=localPublisher.SignData(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(publication)),HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var signed=new CatalogPromotionSignedPublication(publication,Convert.ToBase64String(signature));
        CatalogCandidatePromotionContract.VerifyPublication(signed,plan,actualApprovedPlanSha,provisionedPublisherSpki,at);
        return new(result,signed);
        // No catalog import, deletion, archive authority or retry occurs here.
    }
}
