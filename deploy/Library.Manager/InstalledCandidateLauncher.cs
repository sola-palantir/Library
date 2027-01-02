using System.Text.Json;
using Library.Execution;

namespace Library.Manager;

// Separate exact installed strict full-title candidate entry. The common
// foreground supervisor controls one contained Windows API process; it never
// selects media, reads the normal catalog, issues an ordinary worker grant,
// launches Docker, or reopens an existing candidate attempt.
internal static class InstalledCandidateLauncher
{
    static void Require(bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Installed candidate workspace refused: "+reason+".");}
    static string D<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    static bool Disjoint(string a,string b)=>InstalledRecoveryLauncher.Disjoint(a,b);
    static string Lexical(string root,string relative)=>InstalledRecoveryLauncher.Lexical(root,relative);

    internal static void ValidateBinding(Installation installation,Release release,Manifest manifest,string home,
        string planPath,ManagedCandidateAppPlan plan,int port,DateTimeOffset now)
    {
        Require(port is >=1024 and <=65535&&port!=installation.Port,"explicit distinct loopback port required");
        Require(manifest.RecoveryWorkspace==Bundle.RecoveryWorkspaceCapability&&manifest.SourceCommit==plan.InstallationCommit&&
            manifest.SourceTree==plan.InstallationTree&&manifest.Version==release.Version&&manifest.CatalogSchema==release.Schema&&
            manifest.ImageId==release.ImageId,"exact current retained native workspace and provenance required");
        // Historical generated plans, even if otherwise valid, have no
        // installed launch authority. Strict full-title excludes optional
        // editorial clocks and DTS normalization (recovery is separate).
        Require(ManagedCandidateAppPlanContract.IsFullTitle(plan)&&
            plan.CatalogSelectionSha256 is {Length:64} selectionSha&&selectionSha.All(c=>char.IsAsciiHexDigitLower(c))&&selectionSha.Any(c=>c!='0')&&
            plan.Command.SourceReview.EditorialClockPolicy is null&&plan.Command.DtsDurationPolicy is null&&
            D(plan.Command)==plan.CommandSha256&&plan.Command.SourceProofSha256==plan.GeneratedEvidenceSha256&&
            ManagedCandidateAppPlanContract.Remaining(plan,now)>TimeSpan.Zero,"exact active strict full-title approval required");
        string root=Lexical(home,release.Directory),parent=Path.GetDirectoryName(planPath)!;
        string name=Path.GetFileName(parent);
        Require(Path.GetFileName(planPath)==ManagedCandidateAppPlanContract.PlanName&&
            name.StartsWith(ManagedCandidateAppPlanContract.FullTitleParentPrefix,StringComparison.Ordinal)&&
            Guid.TryParseExact(name[ManagedCandidateAppPlanContract.FullTitleParentPrefix.Length..],"N",out var id)&&
            id!=Guid.Empty&&name[ManagedCandidateAppPlanContract.FullTitleParentPrefix.Length..]==id.ToString("N")&&
            Disjoint(parent,home)&&plan.InvocationPath==Path.Combine(parent,"invocation","receipt-invocation.json"),
            "separate external exact full-title parent required");
        var manager=manifest.Files.SingleOrDefault(a=>a.Path==InstalledRecoveryLauncher.Manager);
        var companion=manifest.Files.SingleOrDefault(a=>a.Path==InstalledRecoveryLauncher.Companion);
        var api=manifest.Files.SingleOrDefault(a=>a.Path==InstalledRecoveryLauncher.Api);
        Require(manager is not null&&companion is not null&&api is not null&&
            plan.ManagerExecutable==Lexical(root,InstalledRecoveryLauncher.Manager)&&
            plan.CompanionExecutable==Lexical(root,InstalledRecoveryLauncher.Companion)&&
            plan.ManagerSha256==manager.Sha256&&plan.CompanionSha256==companion.Sha256,
            "exact installed native apphosts required");
    }

    internal sealed record ReviewedRoots(string Source,string Stage,string State,string Tools);
    static ReviewedRoots Roots(FileStream invocation)
    {
        invocation.Position=0;Require(invocation.Length is >0 and <=131072,"bounded exact invocation");
        using var doc=JsonDocument.Parse(invocation,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=64});
        var body=doc.RootElement;var config=body.GetProperty("configuration");
        var roots=config.GetProperty("roots").EnumerateArray().ToArray();
        Require(roots.Length==2&&roots[0].GetProperty("id").GetString()=="source"&&
            roots[0].GetProperty("role").GetString()=="source"&&roots[1].GetProperty("id").GetString()=="stage"&&
            roots[1].GetProperty("role").GetString()=="staging","exact reviewed source/stage roots");
        var result=new ReviewedRoots(roots[0].GetProperty("path").GetString()!,roots[1].GetProperty("path").GetString()!,
            config.GetProperty("stateRoot").GetString()!,body.GetProperty("toolsRoot").GetString()!);
        invocation.Position=0;return result;
    }

    internal static void ValidateGeneratedScope(string home,string source,ManagedCandidateAppPlan plan,
        RecoveryPinnedNamespace pinned,InstalledCatalogCurrencyAuthority authority)
    {
        static bool Named(string name,string prefix)=>name.StartsWith(prefix,StringComparison.Ordinal)&&
            Guid.TryParseExact(name[prefix.Length..],"N",out var id)&&id!=Guid.Empty&&name==prefix+id.ToString("N");
        string deployment=Path.GetDirectoryName(home)!,rehearsal=Path.GetDirectoryName(deployment)!;
        Require(Path.GetFileName(home)=="installation"&&Path.GetFileName(deployment)=="deployment"&&
            (Named(Path.GetFileName(rehearsal),"library-installed-recovery-rehearsal-")||
             Named(Path.GetFileName(rehearsal),"library-installed-candidate-rehearsal-"))&&
            File.Exists(Path.Combine(deployment,"result.json")),"generated isolated installation only");
        string fixture=Path.GetDirectoryName(source)!,generated=Path.GetDirectoryName(fixture)!;
        Require(Path.GetFileName(source)=="source"&&Named(Path.GetFileName(fixture),"avc-reviewed-pps-synthetic-")&&
            Named(Path.GetFileName(generated),"library-candidate-full-title-synthetic-source-"),
            "generated isolated source fixture only");
        var review=plan.Command.SourceReview.Review;
        Require(review.Source.RelativePath=="invented.mkv"&&review.Source.Observation.Bytes is >0 and <=64L<<20&&
            review.SourceAssetId==1&&review.SourceCopyId==1&&review.OriginalLanguages.SequenceEqual(new[]{"eng"})&&
            review.Tracks.SequenceEqual(new[]{new ReviewedTrack(1,"eng","main"),new ReviewedTrack(2,"eng","subtitle")}),
            "exact narrow invented source shape only");
        var file=pinned.PinFile(Path.Combine(fixture,"evidence.json"),authority.FixtureEvidenceSha256??throw new InvalidDataException("Generated fixture evidence missing."));
        Require(file.Length is >0 and <=262144,"bounded independently generated source evidence");
        using var doc=JsonDocument.Parse(file,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=64});file.Position=0;
        var d=doc.RootElement;var proof=d.GetProperty("proof");
        Require(d.GetProperty("passed").GetBoolean()&&d.GetProperty("syntheticOnly").GetBoolean()&&
            !d.GetProperty("candidateExecution").GetBoolean()&&!d.GetProperty("archiveEligible").GetBoolean()&&
            d.GetProperty("sourceCommit").GetString()==plan.InstallationCommit&&d.GetProperty("tree").GetString()==plan.InstallationTree&&
            DerivedMedia.Digest(proof.GetRawText())==plan.GeneratedEvidenceSha256&&
            proof.GetProperty("core").GetProperty("frames").GetProperty("count").GetInt64()==48&&
            proof.GetProperty("containerPps").GetProperty("variantCount").GetInt32()==2&&
            proof.GetProperty("core").GetProperty("selectedStreams").EnumerateArray().Select(x=>x.GetProperty("codec").GetString())
                .SequenceEqual(new[]{"h264","pcm_s16le","subrip"}),
            "actual independently generated proof evidence differs");
    }

    public static int Run(string home,string planPath,string planSha,int port,string authoritySha,bool ordinary=false,Action<string>? onReady=null,Func<bool>? operatorStop=null)
    {
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("Windows x64 foreground candidate required.");
        using var pinned=new RecoveryPinnedNamespace();
        home=ManagedCandidateAppPlanContract.Absolute(home);
        var homePin=pinned.PinDirectory(home);
        using var store=new StateStore(home,requireExistingLease:true);
        var leaseIdentity=pinned.AssertLease(homePin,store.HeldLease);
        var installed=store.Read()??throw new IOException("No installed release.");
        Require(installed.Phase=="Ready","current Ready installed release required");
        Require(port is >=1024 and <=65535&&port!=store.Installation.Port,"explicit distinct loopback port required");
        string releaseRoot=Lexical(store.Home,installed.Candidate.Directory);
        planPath=ManagedCandidateAppPlanContract.Absolute(planPath);
        string parent=Path.GetDirectoryName(planPath)!;
        var parentPin=pinned.PinDirectory(parent);
        Require(!RecoveryPinnedNamespace.Under(parentPin.Physical,homePin.Physical)&&
            !RecoveryPinnedNamespace.Under(homePin.Physical,parentPin.Physical),"candidate parent overlaps installation");
        pinned.PinFile(Path.Combine(releaseRoot,"release.json"),installed.Candidate.ManifestSha256);
        var manifest=Bundle.Read(releaseRoot,installed.Candidate.ManifestSha256);
        Require(manifest.RecoveryWorkspace==Bundle.RecoveryWorkspaceCapability,"installed release lacks native workspace");
        pinned.PinFile(planPath,planSha);
        var plan=ManagedCandidateAppPlanContract.ReadApproved(planPath,planSha);
        string authorityPath=Path.Combine(home,"configuration",InstalledCatalogCurrency.AuthorityFileName(plan.Command.JobId,ordinary));
        var authorityFile=pinned.PinFile(authorityPath,authoritySha);
        Require(authorityFile.Length is >0 and <=InstalledCatalogCurrency.MaximumAuthorityBytes,"bounded separately approved installed catalog authority");
        byte[] authorityBytes=new byte[checked((int)authorityFile.Length)];authorityFile.ReadExactly(authorityBytes);authorityFile.Position=0;
        var authority=InstalledCatalogCurrency.Read(authorityBytes,authoritySha,store.Installation.Id,installed.Candidate.ManifestSha256,
            planSha,plan.CatalogSelectionSha256??throw new InvalidDataException("Catalog selection missing."),DateTimeOffset.UtcNow);
        ValidateBinding(store.Installation,installed.Candidate,manifest,store.Home,planPath,plan,port,DateTimeOffset.UtcNow);
        Require(ReleaseInfo.Version==manifest.Version&&Environment.ProcessPath==plan.ManagerExecutable,
            "launch from exact current installed native Manager apphost");

        string invocationDir=Path.GetDirectoryName(plan.InvocationPath)!;
        var invocationPin=pinned.PinDirectory(invocationDir);
        var invocation=pinned.PinFile(plan.InvocationPath,plan.InvocationBytesSha256);
        pinned.PinFile(Path.Combine(invocationDir,ManagedCandidateAppPlanContract.FullTitleProofName),plan.GeneratedEvidenceSha256);
        pinned.PinFile(Path.Combine(invocationDir,ManagedCandidateAppPlanContract.CatalogSelectionName),plan.CatalogSelectionSha256!);
        var roots=Roots(invocation);
        Require(authority.Scope==(ordinary?InstalledCatalogCurrency.OrdinaryScope:InstalledCatalogCurrency.Scope),
            "explicit installed authority mode differs");
        VerifiedOwnedCatalogContainer? owned=null;
        if(ordinary)
        {
            owned=DockerCatalogAuthorityProvisioner.Inspect(store.Installation,installed.Candidate);
            Require(authority.ContainerId==owned.Id&&authority.VolumeName==owned.VolumeName&&authority.ImageId==owned.ImageId&&
                authority.JobId==plan.Command.JobId,"exact current owned ordinary catalog and job authority differs");
        }
        else ValidateGeneratedScope(home,roots.Source,plan,pinned,authority);
        string[] names=[ManagedCandidateAppPlanContract.PlanName,"invocation"];
        string[] invocationNames=["receipt-invocation.json",ManagedCandidateAppPlanContract.FullTitleProofName,ManagedCandidateAppPlanContract.CatalogSelectionName,
            "receipt-worker-stage","receipt-worker-state"];
        // Source/tool roots are disjoint from the controller and normal
        // installation (including their physical NTFS aliases). Worker-owned
        // state and staging are observed in a transient scope only; the
        // worker must acquire its own exclusive publication handles later.
        (string Physical,RecoveryPinnedNamespace.Identity Id)[] ObserveRoots()
        {
            using var scoped=new RecoveryPinnedNamespace();
            var source=scoped.PinDirectory(roots.Source);
            var stage=scoped.PinDirectory(roots.Stage);
            var state=scoped.PinDirectory(roots.State);
            var tools=scoped.PinDirectory(roots.Tools);
            foreach(var external in new[]{source,tools})
                Require(!RecoveryPinnedNamespace.Under(external.Physical,homePin.Physical)&&
                    !RecoveryPinnedNamespace.Under(homePin.Physical,external.Physical)&&
                    !RecoveryPinnedNamespace.Under(external.Physical,parentPin.Physical)&&
                    !RecoveryPinnedNamespace.Under(parentPin.Physical,external.Physical),"reviewed external source/tool namespace overlaps controller or installation");
            Require(!RecoveryPinnedNamespace.Under(source.Physical,tools.Physical)&&
                !RecoveryPinnedNamespace.Under(tools.Physical,source.Physical),"reviewed source/tool namespaces overlap");
            Require(stage.Physical==invocationPin.Physical.TrimEnd('\\')+"\\receipt-worker-stage"&&
                state.Physical==invocationPin.Physical.TrimEnd('\\')+"\\receipt-worker-state",
                "worker stage/state physical mapping differs from exact invocation");
            Require(scoped.Names(stage).Length==0&&scoped.Names(state).Length==0,
                "fresh empty worker state/stage required; no retry/reconciliation");
            return new[]{source,stage,state,tools}.Select(x=>(x.Physical,x.Id)).ToArray();
        }
        var reviewed=ObserveRoots();
        void AssertFresh()
        {
            Require(pinned.Names(parentPin).ToHashSet(StringComparer.Ordinal).SetEquals(names)&&
                pinned.Names(invocationPin).ToHashSet(StringComparer.Ordinal).SetEquals(invocationNames),
                "fresh exact plan/invocation/proof parent required; prior attempts never reopened");
            Require(ObserveRoots().SequenceEqual(reviewed),"reviewed worker physical root identity changed");
            Require(D(ManagedCandidateAppPlanContract.ReadApproved(planPath,planSha))==D(plan),
                "approved plan changed");
            if(ordinary)Require(DockerCatalogAuthorityProvisioner.Inspect(store.Installation,installed.Candidate)==owned,
                "actual current owned catalog changed");
            InstalledCatalogCurrency.VerifyApproved(plan,planSha,store.Installation.Port,authority,authoritySha);
            if(ordinary)Require(DockerCatalogAuthorityProvisioner.Inspect(store.Installation,installed.Candidate)==owned,
                "actual current owned catalog changed during signed verification");
        }
        AssertFresh();
        string workspace=Lexical(releaseRoot,InstalledRecoveryLauncher.Prefix.TrimEnd('/'));
        var artifacts=manifest.Files.Where(x=>x.Path.StartsWith(InstalledRecoveryLauncher.Prefix,StringComparison.Ordinal))
            .Select(x=>x with {Path=x.Path[InstalledRecoveryLauncher.Prefix.Length..]}).ToArray();
        pinned.PinInventory(workspace,artifacts);
        return InstalledRecoveryLauncher.RunContainedWorkspace(pinned,homePin,parentPin,store,leaseIdentity,
            releaseRoot,workspace,artifacts,reviewed.Select(x=>x.Physical).ToArray(),parent,planPath,planSha,port,
            ordinary||plan.ApprovedUntilUtc!.Value<authority.ExpiresUtc?plan.ApprovedUntilUtc!.Value:authority.ExpiresUtc,AssertFresh,plan,
            candidateStartup:CandidateSupervisorStartup.Create(home,store.Installation.Id,installed.Candidate.Directory,
                installed.Candidate.ManifestSha256,planPath,planSha,store.Installation.Port,port,
                $"{leaseIdentity.Volume}:{leaseIdentity.IndexHigh}:{leaseIdentity.IndexLow}",
                System.Text.Encoding.UTF8.GetString(authorityBytes),authoritySha),onReady:onReady,operatorStop:operatorStop);
    }
}
