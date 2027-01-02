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

    public static int Run(string home,string planPath,string planSha,int port)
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
        ValidateBinding(store.Installation,installed.Candidate,manifest,store.Home,planPath,plan,port,DateTimeOffset.UtcNow);
        Require(ReleaseInfo.Version==manifest.Version&&Environment.ProcessPath==plan.ManagerExecutable,
            "launch from exact current installed native Manager apphost");

        string invocationDir=Path.GetDirectoryName(plan.InvocationPath)!;
        var invocationPin=pinned.PinDirectory(invocationDir);
        var invocation=pinned.PinFile(plan.InvocationPath,plan.InvocationBytesSha256);
        pinned.PinFile(Path.Combine(invocationDir,ManagedCandidateAppPlanContract.FullTitleProofName),plan.GeneratedEvidenceSha256);
        pinned.PinFile(Path.Combine(invocationDir,ManagedCandidateAppPlanContract.CatalogSelectionName),plan.CatalogSelectionSha256!);
        var roots=Roots(invocation);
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
            CatalogCandidateCurrency.VerifyApproved(plan,store.Installation.Port);
        }
        AssertFresh();
        string workspace=Lexical(releaseRoot,InstalledRecoveryLauncher.Prefix.TrimEnd('/'));
        var artifacts=manifest.Files.Where(x=>x.Path.StartsWith(InstalledRecoveryLauncher.Prefix,StringComparison.Ordinal))
            .Select(x=>x with {Path=x.Path[InstalledRecoveryLauncher.Prefix.Length..]}).ToArray();
        pinned.PinInventory(workspace,artifacts);
        return InstalledRecoveryLauncher.RunContainedWorkspace(pinned,homePin,parentPin,store,leaseIdentity,
            releaseRoot,workspace,artifacts,reviewed.Select(x=>x.Physical).ToArray(),parent,planPath,planSha,port,
            plan.ApprovedUntilUtc!.Value,AssertFresh,plan);
    }
}
