using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Library.Companion;
using Library.Execution;

namespace Library.Manager;

// Foreground Windows-only operator workflow. The browser can approve the
// already provisioned plan; it cannot choose a root, launch the publisher,
// supply a key or import a receipt. No source replacement or archive action.
internal interface IPromotionWizardInteraction
{
    bool Confirm(string text);
    string? File(string title);
    string? Folder(string title);
    ICandidateWizardProgress Progress(string operation,string detail);
    void Info(string text);
}
[SupportedOSPlatform("windows")]
internal sealed class NativePromotionWizardInteraction:IPromotionWizardInteraction
{
    internal const string Title="Library · Staging promotion";
    public bool Confirm(string text)=>CandidateWizardDialogs.Confirm(text,Title);
    public string? File(string title)=>CandidateWizardDialogs.Selection(title);
    public string? Folder(string title)=>CandidateWizardDialogs.Folder(title);
    public ICandidateWizardProgress Progress(string operation,string detail)=>new CandidateWizardDialogs.Progress(operation,detail,Title);
    public void Info(string text)=>CandidateWizardDialogs.Info(text,Title);
}

internal static class InstalledPromotionWizard
{
    internal const string HistoryFile="promotion-history.json",ReviewFile="promotion-review.json",AuthorityFile="promotion-authority.json",
        NativeStartFile="promotion-native-start.json",CancelFile="promotion-cancelled-before-start.json";
    internal const int MaximumReviewBytes=CatalogPromotionProvisionContract.MaximumRequestBytes+8192;
    const int MaximumReceiptBytes=256*1024;
    const int MaximumAdmissionEvidenceBytes=CatalogPromotionNativeAdmissionContract.MaximumRequestBytes+CatalogPromotionNativeAdmissionContract.MaximumReceiptBytes+1024;
    static void Require(bool ok,string reason){if(!ok)throw new InvalidDataException("Local promotion wizard refused: "+reason+".");}
    static string D<T>(T value)=>CatalogCandidatePromotionContract.Digest(value);
    static string Sha(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
    static string Absolute(string? path)=>ManagedCandidateAppPlanContract.Absolute(path??throw new OperationCanceledException());
    static string Id()=>Guid.NewGuid().ToString("N");
    static bool Disjoint(string a,string b)=>!RecoveryPinnedNamespace.Under(a,b)&&!RecoveryPinnedNamespace.Under(b,a);
    static string ShowTime(DateTimeOffset value)=>value.ToLocalTime().ToString("g",CultureInfo.CurrentCulture);
    internal static void CheckRoots(string destination,string scratch,IEnumerable<string> protectedRoots)
    {
        Require(Disjoint(destination,scratch),"destination and promotion scratch overlap");
        foreach(string other in protectedRoots)Require(Disjoint(destination,other)&&Disjoint(scratch,other),
            "destination or promotion scratch overlaps protected source, staging, tools, history or installation");
    }
    internal static CatalogStagingReview ReadStagingReview(string name,byte[] raw,out string sha)
    {
        sha=Sha(raw);
        Require(CatalogStagingReviewContract.IsCanonicalFileName(name)&&name==CatalogStagingReviewContract.FileName(sha),
            "choose the exact unchanged downloaded staging review filename");
        return CatalogStagingReviewContract.ReadApproved(raw,sha);
    }
    static byte[] Read(FileStream stream,int maximum)
    {
        Require(stream.Length>0&&stream.Length<=maximum,"bounded exact file required");
        stream.Position=0;var raw=new byte[checked((int)stream.Length)];stream.ReadExactly(raw);
        Require(stream.ReadByte()==-1,"exact file length changed");stream.Position=0;return raw;
    }
    static (byte[] Bytes,string Sha) PinRead(RecoveryPinnedNamespace pinned,string path,int maximum)
    {
        using var read=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        var raw=Read(read,maximum);string sha=Sha(raw);
        var held=pinned.PinFile(path,sha,raw.Length);
        Require(Read(held,maximum).AsSpan().SequenceEqual(raw),"staging review or retained metadata changed");
        return(raw,sha);
    }
    static string Retain<T>(RecoveryPinnedNamespace pinned,PromotionDirectory owner,string lexical,string name,T value,int limit)
    {
        Require(name is HistoryFile or ReviewFile or AuthorityFile or NativeStartFile or CancelFile,"fixed local promotion evidence leaf only");
        byte[] raw=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(value));string sha=Sha(raw);
        Require(raw.Length>0&&raw.Length<=limit,"bounded promotion evidence");
        using(var file=owner.Create(name,false))
        {
            file.Write(raw);file.Flush(true);Require(Read(file,limit).AsSpan().SequenceEqual(raw),"retained exact evidence readback differs");
            owner.AssertRegular(name,file);
        }
        var held=pinned.PinFile(Path.Combine(lexical,name),sha,raw.Length);
        Require(Read(held,limit).AsSpan().SequenceEqual(raw),"retained evidence was replaced");return sha;
    }
    [SupportedOSPlatform("windows")]
    static string PinnedDirectoryIdentity(RecoveryPinnedNamespace.DirectoryPin pin)
    {
        using var independent=new PromotionDirectory(pin.Lexical);
        string expected=CatalogCandidatePromotionContract.LibraryDirectoryIdentity(pin.Physical,pin.Id.Volume,pin.Id.IndexHigh,pin.Id.IndexLow);
        independent.RequireDirectoryIdentity(expected);return independent.LibraryDirectoryIdentitySha256;
    }
    internal static CatalogPromotionAdminReview PrepareLocalReview(CatalogStagingReview staging,CatalogPromotionHistory history,
        ManagedCandidateAppPlan historical,string historicalPath,NativeReceiptLocalInvocation invocation,
        string library,string journal,string receipts,string promotionId,string publisherSpki,DateTimeOffset now,string libraryDirectoryIdentitySha256,string journalDirectoryIdentitySha256,string receiptDirectoryIdentitySha256)
    {
        CatalogStagingReviewContract.MatchPlan(staging,historical);
        CatalogStagingReviewContract.MatchHistory(staging,history);
        CatalogPromotionPathBudget.ValidateFreshCopy(library,journal);
        CatalogPromotionPathBudget.ValidateFreshReceipt(receipts);
        Require(historical.InvocationSha256==history.InvocationSha256&&D(invocation)==historical.InvocationBytesSha256&&D(invocation.Command)==historical.CommandSha256,
            "exact historical invocation differs");
        var source=invocation.Configuration.Roots.Single(x=>x.Id=="source"&&x.Role=="source").Path;
        var stage=invocation.Configuration.Roots.Single(x=>x.Id=="stage"&&x.Role=="staging").Path;
        string rootId=CatalogPromotionProvisionContract.LibraryRootId(library),historySha=D(history);
        var plan=CatalogCandidatePromotionContract.Prepare(history,historySha,promotionId,rootId,
            CatalogCandidatePromotionContract.LibraryRootMapping(rootId,library),publisherSpki,now,now.AddHours(12),libraryDirectoryIdentitySha256);
        string planSha=D(plan);
        var copy=new CatalogPromotionLocalCopyPlan(1,promotionId,staging.JobId,planSha,plan.Original,plan.Staged,
            source,stage,rootId,library,journal,libraryDirectoryIdentitySha256,journalDirectoryIdentitySha256);
        var result=new CatalogPromotionAdminReview(history,historySha,plan,planSha,publisherSpki,historicalPath,copy,D(copy),receipts,receiptDirectoryIdentitySha256);
        CatalogPromotionAdminService.ValidateReview(result,D(result),now);
        return result;
    }
    internal static string ReviewSummary(CatalogPromotionAdminReview review,string reviewSha)=>
        "Source retained: "+Path.Combine(review.CopyPlan.SourceRoot,review.Plan.Original.RelativePath)+
        "\nStaging retained: "+Path.Combine(review.CopyPlan.StagedRoot,review.Plan.Staged.RelativePath)+
        "\nNew library copy (no overwrite): "+Path.Combine(review.CopyPlan.LibraryRoot,review.Plan.Destination)+
        "\nStaged bytes: "+review.Plan.Staged.Observation.Bytes.ToString("N0",CultureInfo.InvariantCulture)+
        "\nStaged SHA-256:\n"+review.Plan.Staged.Sha256+
        "\nCandidate receipt SHA-256:\n"+review.Plan.CandidateReceiptSha256+
        "\nHistorical witnessed evidence SHA-256:\n"+review.HistorySha256+
        "\nDestination mapping SHA-256:\n"+review.Plan.LibraryRootMappingSha256+
        "\nPhysical destination directory identity SHA-256:\n"+review.Plan.LibraryDirectoryIdentitySha256+
        "\nPhysical journal directory identity SHA-256:\n"+review.CopyPlan.JournalDirectoryIdentitySha256+
        "\nPhysical receipt directory identity SHA-256:\n"+review.ReceiptDirectoryIdentitySha256+
        "\nPublic publisher key SHA-256:\n"+review.Plan.PublisherKeySha256+
        "\nCatalog plan SHA-256:\n"+review.PlanSha256+
        "\nLocal review SHA-256:\n"+reviewSha+
        "\nApproval expires: "+ShowTime(review.Plan.ExpiresUtc);

    [SupportedOSPlatform("windows")]
    sealed class InstallationContext:IDisposable
    {
        internal readonly RecoveryPinnedNamespace Pinned=new();
        internal readonly StateStore Store;
        internal readonly RecoveryPinnedNamespace.DirectoryPin Home;
        internal readonly RecoveryPinnedNamespace.Identity Lease;
        internal readonly string Api;
        internal InstallationContext(string managerPath)
        {
            StateStore? store=null;
            try
            {
                Require(Environment.Is64BitProcess,"Windows x64 only");
                string manager=Absolute(managerPath),home=InstalledCandidateWizard.InstalledHome(manager);
                Home=Pinned.PinDirectory(home);store=new StateStore(home,requireExistingLease:true);Store=store;
                Lease=Pinned.AssertLease(Home,Store.HeldLease);
                var installed=Store.Read()??throw new IOException("No installed release.");
                Require(installed.Phase=="Ready","current Ready installation required");
                string release=InstalledRecoveryLauncher.Lexical(home,installed.Candidate.Directory);
                Pinned.PinFile(Path.Combine(release,"release.json"),installed.Candidate.ManifestSha256);
                var manifest=Bundle.Read(release,installed.Candidate.ManifestSha256);
                Require(Bundle.HasRecoveryWorkspace(manifest)&&manifest.Version==ReleaseInfo.Version&&
                    manifest.CatalogSchema==ReleaseInfo.CatalogSchema&&manifest.CatalogSchema>=7&&
                    manager==InstalledRecoveryLauncher.Lexical(release,InstalledRecoveryLauncher.Manager),
                    "exact current retained promotion-capable Manager required");
                var artifacts=manifest.Files.Where(f=>f.Path.StartsWith(InstalledRecoveryLauncher.Prefix,StringComparison.Ordinal))
                    .Select(f=>f with{Path=f.Path[InstalledRecoveryLauncher.Prefix.Length..]}).ToArray();
                Pinned.PinInventory(Path.Combine(release,"recovery-workspace"),artifacts);
                Api=InstalledRecoveryLauncher.Lexical(release,InstalledRecoveryLauncher.Api);
            }
            catch{store?.Dispose();Pinned.Dispose();throw;}
        }
        internal void Assert(){Pinned.AssertAll(rehash:true);Require(Pinned.AssertLease(Home,Store.HeldLease)==Lease,"installation maintenance lease changed");}
        public void Dispose(){Store.Dispose();Pinned.Dispose();}
    }
    [SupportedOSPlatform("windows")]
    static Dictionary<string,string> EnvironmentFor(string runtime)
    {
        string windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows),profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Require(!string.IsNullOrEmpty(windows)&&!string.IsNullOrEmpty(profile),"local Windows profile required");
        return new(StringComparer.OrdinalIgnoreCase){["SystemRoot"]=windows,["WINDIR"]=windows,
            ["PATH"]=Path.Combine(windows,"System32")+";"+windows,["USERPROFILE"]=profile,
            ["TEMP"]=runtime,["TMP"]=runtime,["DOTNET_BUNDLE_EXTRACT_BASE_DIR"]=runtime,
            ["DOTNET_CLI_TELEMETRY_OPTOUT"]="1",["DOTNET_GENERATE_ASPNET_CERTIFICATE"]="false"};
    }
    [SupportedOSPlatform("windows")]
    static byte[] ExportHistory(InstallationContext installed,string runtime,string reviewPath,string reviewSha,string planPath,IPromotionWizardInteraction ui)
    {
        installed.Assert();var pinned=installed.Pinned;var image=pinned.VerifiedLaunchImage(installed.Api);
        using var progress=ui.Progress("Read-only stopped candidate history","Verifying exact historical ledger. No media or catalog writes.");
        using var child=RecoveryContainedProcess.Start(image.Lexical,pinned.PinDirectory(Path.GetDirectoryName(installed.Api)!).Physical,
            ["--export-catalog-promotion-history",reviewPath,reviewSha,planPath],EnvironmentFor(runtime),image.Native,
            ()=>Require(pinned.VerifiedLaunchImage(installed.Api)==image,"exact API image changed"),captureStagingHistory:true);
        var output=child.ReadHistoryOutputAsync();var until=DateTimeOffset.UtcNow.AddMinutes(5);
        while(!child.Exited||!output.IsCompleted)
        {
            if(progress.Cancelled)throw new OperationCanceledException();
            Require(DateTimeOffset.UtcNow<until,"read-only history export deadline");
            if(output.IsFaulted)output.GetAwaiter().GetResult();
            if(child.Exited)Thread.Sleep(50);else child.Wait(TimeSpan.FromMilliseconds(200));
        }
        Require(child.ExitCode==0&&child.NoActiveChildren(),"read-only history export refused or did not stop cleanly");
        byte[] raw=output.GetAwaiter().GetResult();installed.Assert();return raw;
    }
    [SupportedOSPlatform("windows")]
    static T Operation<T>(IPromotionWizardInteraction ui,string operation,DateTimeOffset expiry,Func<CancellationToken,Task<T>> run)
    {
        var remaining=expiry-DateTimeOffset.UtcNow;Require(remaining>TimeSpan.Zero,"approval expired");
        using var progress=ui.Progress(operation,"No automatic retry. Any interrupted or uncertain evidence is retained.");
        using var cancel=new CancellationTokenSource(remaining);
        if(progress.Cancelled)throw new OperationCanceledException();
        var task=Task.Run(()=>run(cancel.Token));
        while(!task.IsCompleted)
        {if(progress.Cancelled)cancel.Cancel();Thread.Sleep(150);}
        return task.GetAwaiter().GetResult();
    }
    [SupportedOSPlatform("windows")]
    static void FinishImport(InstallationContext installed,IPromotionWizardInteraction ui,CatalogPromotionAdminReview review,string reviewSha,
        CatalogPromotionProvisionAuthority authority,string authoritySha,string receiptSha,string admissionReceiptSha)
    {
        var now=DateTimeOffset.UtcNow;bool expired=now>=review.Plan.ExpiresUtc;
        string consent=expired
            ? "Verify an already completed historical registration only? The approval has expired. No fresh registration or renewal is authorized; an unregistered row will refuse."
            : "Separately approve catalog registration of this exact already verified distinct copy? No new media copy, archive, deletion or Plex action.";
        if(!ui.Confirm(ReviewSummary(review,reviewSha)+"\nRetained signed publication receipt SHA-256:\n"+receiptSha+"\n\n"+consent))
        {ui.Info("The verified distinct copy and signed receipt remain retained; no catalog action was authorized.");return;}
        installed.Assert();
        var completed=Operation(ui,expired?"Historical registration verification only":"Independent final readback and catalog registration",
            expired?now.AddHours(12):review.Plan.ExpiresUtc,
            ct=>CatalogPromotionAdminService.ImportAsync(installed.Store,review,reviewSha,authority,authoritySha,receiptSha,ct));
        CatalogPromotionAdminService.MatchView(completed,review,true,authority.ReviewAccessRequestSha256,admissionReceiptSha);
        ui.Info((expired?"Previously registered separate library copy revalidated.":"Registered verified separate library copy.")+"\nAsset: "+completed.OutputAssetId+" · Copy: "+completed.OutputCopyId+
            "\nOriginal and staging files retained. Archive and Plex remain separate.");
    }
    [SupportedOSPlatform("windows")]
    internal static void PrepareAndPublish(string managerPath,IPromotionWizardInteraction ui)
    {
        using var installed=new InstallationContext(managerPath);var pinned=installed.Pinned;
        if(!ui.Confirm("Prepare a separately approved library copy from a stopped, signed staging candidate?\n\nNothing is published or registered until separate local and browser approvals."))return;
        string reviewPath=Absolute(ui.File("Choose exact exported library-staging-review-<sha>.json"));
        var reviewBytes=PinRead(pinned,reviewPath,CatalogStagingReviewContract.MaximumBytes);
        var staging=ReadStagingReview(Path.GetFileName(reviewPath),reviewBytes.Bytes,out string reviewFileSha);
        Require(reviewFileSha==reviewBytes.Sha,"exact staging review hash differs");
        string planPath=Absolute(ui.File("Choose the prior managed-candidate-plan.json for that exact candidate"));
        var planBytes=PinRead(pinned,planPath,131072);
        Require(planBytes.Sha==staging.ApprovedCandidatePlanSha256,"historical plan differs from exported review");
        var historicShape=CatalogPromotionProvisionContract.Parse<ManagedCandidateAppPlan>(planBytes.Bytes,131072);
        CatalogStagingReviewContract.MatchPlan(staging,historicShape);
        var prior=ManagedCandidateAppPlanContract.ReadApproved(planPath,planBytes.Sha,historicShape.ApprovedFromUtc);
        Require(prior==historicShape||D(prior)==D(historicShape),"historical plan readback differs");
        var invBytes=PinRead(pinned,prior.InvocationPath,131072);
        Require(invBytes.Sha==prior.InvocationBytesSha256,"historical invocation differs");
        var invocation=CatalogPromotionProvisionContract.Parse<NativeReceiptLocalInvocation>(invBytes.Bytes,131072);
        Require(D(invocation.Command)==prior.CommandSha256,"historical invocation command differs");
        string historicalPackage=Path.GetDirectoryName(Path.GetDirectoryName(prior.ManagerExecutable)!)!;
        string historicalRelease=Path.GetDirectoryName(historicalPackage)!;
        Require(Path.GetFileName(historicalPackage)=="recovery-workspace"&&Path.GetDirectoryName(historicalRelease)==Path.Combine(installed.Store.Home,"releases")&&
            prior.ManagerExecutable==Path.Combine(historicalPackage,"manager","Library.Manager.exe")&&
            prior.CompanionExecutable==Path.Combine(historicalPackage,"companion","Library.Companion.exe"),"prior plan must belong to this retained installation");
        string source=invocation.Configuration.Roots.Single(x=>x.Id=="source"&&x.Role=="source").Path;
        string stage=invocation.Configuration.Roots.Single(x=>x.Id=="stage"&&x.Role=="staging").Path;
        string destination=Absolute(ui.Folder($"Choose the exact distinct local NTFS library destination (at most {CatalogPromotionPathBudget.MaximumDestinationRootCharacters} characters)"));
        string scratch=Absolute(ui.Folder($"Choose a separate local NTFS parent for promotion review, journal and signed receipt (at most {CatalogPromotionPathBudget.MaximumEvidenceParentCharacters} characters)"));
        CatalogPromotionPathBudget.ValidateNewWorkspace(destination,scratch);
        var destinationPin=pinned.PinMutablePromotionDestination(destination);var scratchPin=pinned.PinDirectory(scratch);
        string libraryDirectoryIdentitySha256=PinnedDirectoryIdentity(destinationPin);
        string promotionId=Id(),rootName=RecoveryPinnedNamespace.PromotionWorkspacePrefix+promotionId;
        string projected=scratchPin.Physical.TrimEnd('\\')+"\\"+rootName;
        var protectedRoots=new[]{source,stage,invocation.ToolsRoot,Path.GetDirectoryName(planPath)!,historicalPackage,installed.Store.Home}
            .Select(p=>pinned.PinDirectory(p).Physical).ToArray();
        CheckRoots(destinationPin.Physical,projected,protectedRoots);_=CatalogPromotionProvisionContract.LibraryRootId(destination);
        if(!ui.Confirm("Exact stopped staging review SHA-256:\n"+reviewFileSha+
            "\nHistorical plan SHA-256:\n"+planBytes.Sha+
            "\nProposed distinct library root: "+destination+
            "\nNew metadata workspace: "+Path.Combine(scratch,rootName)+
            "\n\nApprove creation of only the fresh local evidence workspace and the read-only history export?"))return;
        installed.Assert();var workspace=pinned.CreatePromotionSkeleton(scratchPin,promotionId);
        string metadata=Path.Combine(workspace.Lexical,"review"),journal=Path.Combine(workspace.Lexical,"journal"),receipts=Path.Combine(workspace.Lexical,"receipt");
        string journalDirectoryIdentitySha256=PinnedDirectoryIdentity(pinned.PinDirectory(journal));
        string receiptDirectoryIdentitySha256=PinnedDirectoryIdentity(pinned.PinDirectory(receipts));
        using var metadataDirectory=new PromotionDirectory(metadata);
        byte[] historyRaw=ExportHistory(installed,Path.Combine(workspace.Lexical,"runtime"),reviewPath,reviewFileSha,planPath,ui);
        var history=CatalogPromotionProvisionContract.Parse<CatalogPromotionHistory>(historyRaw,CatalogCandidatePromotionContract.MaximumHistoryBytes);
        CatalogStagingReviewContract.MatchHistory(staging,history);
        var staged=CatalogCandidatePromotionContract.ValidateHistory(history,D(history)).Payload.Proposal.Candidate;
        Require(new DriveInfo(Path.GetPathRoot(destination)!).AvailableFreeSpace>=staged.Observation.Bytes,
            "destination free space below exact retained candidate bytes");
        string historySha=Retain(pinned,metadataDirectory,metadata,HistoryFile,history,CatalogCandidatePromotionContract.MaximumHistoryBytes);
        Require(historySha==Sha(historyRaw),"exact retained history differs");
        using var publisher=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var review=PrepareLocalReview(staging,history,prior,planPath,invocation,destination,journal,receipts,promotionId,
            Convert.ToBase64String(publisher.ExportSubjectPublicKeyInfo()),DateTimeOffset.UtcNow,libraryDirectoryIdentitySha256,journalDirectoryIdentitySha256,receiptDirectoryIdentitySha256);
        string reviewSha=Retain(pinned,metadataDirectory,metadata,ReviewFile,review,MaximumReviewBytes);
        if(!ui.Confirm(ReviewSummary(review,reviewSha)+"\n\nApprove only provisioning this exact public plan and ephemeral publisher identity to the current catalog? No copy or registration yet."))return;
        installed.Assert();
        var authority=Operation(ui,"Provision separately reviewed exact plan",review.Plan.ExpiresUtc,
            ct=>CatalogPromotionAdminService.ProvisionAsync(installed.Store,review,reviewSha,ct));
        string authoritySha=Retain(pinned,metadataDirectory,metadata,AuthorityFile,authority,8192);
        if(!ui.Confirm("Open your ordinary Library catalog at http://127.0.0.1:"+installed.Store.Installation.Port+
            " and select the original source copy "+history.Selection.CopyId+".\n\nReview the promotion plan and explicitly click Approve there.\n"+
            "Verify this plan SHA-256:\n"+review.PlanSha256+"\n\nAfter that separate browser approval, select Yes here to authorize ONE native copy.\n"+
            "No replacement or automatic retry; the Manager will independently check the actual durable approval."))
        {ui.Info("The reviewed public plan remains provisioned, but no local copy was authorized. The ephemeral publisher key is discarded. If the browser already approved this plan but no native start was admitted, use promotion-cancel-wizard to explicitly review and release the reservation. Never retry automatically.");return;}
        installed.Assert();
        var receipt=Operation(ui,"Publish exact staging copy and independently read back",review.Plan.ExpiresUtc,
            ct=>CatalogPromotionAdminService.PublishAsync(installed.Store,review,reviewSha,authority,authoritySha,publisher,
                start=>{_=Retain(pinned,metadataDirectory,metadata,NativeStartFile,start,MaximumAdmissionEvidenceBytes);},ct));
        // Returned signed evidence is not catalog success. The service itself
        // has flushed the signed receipt to the separately pinned receipt root.
        string receiptSha=D(receipt);
        var retained=PinRead(pinned,Path.Combine(receipts,CatalogPromotionAdminService.ReceiptFile),MaximumReceiptBytes);
        Require(retained.Sha==receiptSha,"retained signed publication receipt differs");
        CatalogPromotionAdminService.MatchReceipt(receipt,review,reviewSha,authoritySha,authority);
        ui.Info("Verified distinct copy and signed receipt retained.\n\nNot yet registered in the catalog.\nEvidence: "+workspace.Lexical+
            "\nReceipt SHA-256:\n"+receiptSha+"\n\nIf you decline registration, use the separate promotion-import-wizard before approval expiry. No republication.");
        FinishImport(installed,ui,review,reviewSha,authority,authoritySha,receiptSha,D(receipt.NativeAdmission!));
    }
    [SupportedOSPlatform("windows")]
    static (CatalogPromotionAdminReview Review,string ReviewSha,CatalogPromotionProvisionAuthority Authority,string AuthoritySha,string Metadata,string ReceiptRoot)
        ReadRetainedReview(RecoveryPinnedNamespace pinned,string root)
    {
        string leaf=Path.GetFileName(root),prefix=RecoveryPinnedNamespace.PromotionWorkspacePrefix;
        Guid id=Guid.Empty;Require(leaf.StartsWith(prefix,StringComparison.Ordinal)&&Guid.TryParseExact(leaf[prefix.Length..],"N",out id)&&id!=Guid.Empty&&id.ToString("N")==leaf[prefix.Length..],
            "exact promotion evidence root required");
        string reviewRoot=Path.Combine(root,"review"),receiptRoot=Path.Combine(root,"receipt");
        var raw=PinRead(pinned,Path.Combine(reviewRoot,ReviewFile),MaximumReviewBytes);
        var review=CatalogPromotionProvisionContract.Parse<CatalogPromotionAdminReview>(raw.Bytes,MaximumReviewBytes);
        Require(review.Plan.PromotionId==id.ToString("N")&&review.CopyPlan.JournalRoot==Path.Combine(root,"journal")&&review.ReceiptRoot==receiptRoot,
            "exact retained review roots differ");
        var h=PinRead(pinned,Path.Combine(reviewRoot,HistoryFile),CatalogCandidatePromotionContract.MaximumHistoryBytes);
        Require(h.Sha==review.HistorySha256&&h.Bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(review.History))),"retained historical evidence differs");
        var a=PinRead(pinned,Path.Combine(reviewRoot,AuthorityFile),8192);
        var authority=CatalogPromotionProvisionContract.Parse<CatalogPromotionProvisionAuthority>(a.Bytes,8192);
        return(review,raw.Sha,authority,a.Sha,reviewRoot,receiptRoot);
    }
    [SupportedOSPlatform("windows")]
    internal static void ImportRetained(string managerPath,IPromotionWizardInteraction ui)
    {
        using var installed=new InstallationContext(managerPath);var pinned=installed.Pinned;
        if(!ui.Confirm("Review and separately register an already published, signed retained copy? No new media copy or retry is performed."))return;
        string root=Absolute(ui.Folder("Choose exact retained library-promotion-<id> evidence directory"));
        var retained=ReadRetainedReview(pinned,root);
        var (review,reviewSha,authority,authoritySha,metadata,receiptRoot)=retained;
        var start=PinRead(pinned,Path.Combine(metadata,NativeStartFile),MaximumAdmissionEvidenceBytes);
        var admission=CatalogPromotionProvisionContract.Parse<CatalogPromotionLocalAdmissionEvidence>(start.Bytes,MaximumAdmissionEvidenceBytes);
        var r=PinRead(pinned,Path.Combine(receiptRoot,CatalogPromotionAdminService.ReceiptFile),MaximumReceiptBytes);
        var receipt=CatalogPromotionProvisionContract.Parse<CatalogPromotionAdminReceipt>(r.Bytes,MaximumReceiptBytes);
        Require(admission.Request==receipt.NativeAdmissionRequest&&admission.Receipt==receipt.NativeAdmission&&start.Sha==D(admission),"retained exact prior native-start proof differs");
        CatalogPromotionAdminService.ValidateReview(review,reviewSha,DateTimeOffset.UtcNow,false);
        CatalogPromotionAdminService.MatchReceipt(receipt,review,reviewSha,authoritySha,authority);
        FinishImport(installed,ui,review,reviewSha,authority,authoritySha,r.Sha,D(admission.Receipt));
    }
    [SupportedOSPlatform("windows")]
    internal static void CancelRetained(string managerPath,IPromotionWizardInteraction ui)
    {
        using var installed=new InstallationContext(managerPath);var pinned=installed.Pinned;
        if(!ui.Confirm("Independently review an already approved but unstarted local promotion for permanent no-start cancellation? No files are deleted, copied, or registered. Any native start or uncertainty refuses."))return;
        string root=Absolute(ui.Folder("Choose exact retained library-promotion-<id> evidence directory"));
        var (review,reviewSha,authority,authoritySha,metadata,_)=ReadRetainedReview(pinned,root);
        CatalogPromotionAdminService.ValidateReview(review,reviewSha,DateTimeOffset.UtcNow,false);
        using var metadataDirectory=new PromotionDirectory(metadata);
        metadataDirectory.RequireAbsent(NativeStartFile);metadataDirectory.RequireAbsent(CancelFile);
        if(!ui.Confirm(ReviewSummary(review,reviewSha)+"\nPublic authority SHA-256:\n"+authoritySha+
            "\n\nAuthorize an exact independent read-only verification of original and staging bytes, physical destination and journal/receipt absence, and permanently cancel this approval ONLY if the trusted catalog confirms no native start was ever admitted? No source, staging, journal, or destination file will be deleted or altered. Uncertain work remains held."))return;
        installed.Assert();
        var evidence=Operation(ui,"Independent no-publication verification and permanent no-start cancellation",DateTimeOffset.UtcNow.AddHours(2),
            ct=>CatalogPromotionAdminService.CancelBeforeStartAsync(installed.Store,review,reviewSha,authority,authoritySha,
                cancelled=>{_=Retain(pinned,metadataDirectory,metadata,CancelFile,cancelled,MaximumAdmissionEvidenceBytes);},ct));
        ui.Info("Exact no-start cancellation recorded by the catalog. The processing reservation was released; this specific approval cannot be restarted. Original and staging retained.\nCancellation receipt SHA-256:\n"+D(evidence.Receipt));
    }
    [SupportedOSPlatform("windows")]
    internal static int RunCancel()=>RunCore(CancelRetained);
    [SupportedOSPlatform("windows")]
    static int RunCore(Action<string,IPromotionWizardInteraction> operation)
    {
        try
        {
            var ui=new NativePromotionWizardInteraction();string manager=Environment.ProcessPath??throw new IOException("Exact Manager process path unavailable.");
            operation(manager,ui);return 0;
        }
        catch(NativeCandidatePathBudgetException error)
        {CandidateWizardDialogs.Error(error.Message+" No new native copy was started.",NativePromotionWizardInteraction.Title);return 2;}
        catch(OperationCanceledException)
        {CandidateWizardDialogs.Info("Stopped. Any existing review, journal, copy or receipt remains for review. No automatic retry.",NativePromotionWizardInteraction.Title);return 2;}
        catch(Exception)
        {CandidateWizardDialogs.Error("Promotion action refused or uncertain. No automatic retry. Retained evidence is not proof of catalog registration or no-start cancellation; inspect it separately.",NativePromotionWizardInteraction.Title);return 2;}
    }
    [SupportedOSPlatform("windows")]
    internal static int Run(bool importOnly)=>RunCore(importOnly?ImportRetained:PrepareAndPublish);
}
