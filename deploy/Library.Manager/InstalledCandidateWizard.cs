using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Companion;
using Library.Execution;

namespace Library.Manager;

// Foreground local operator workflow only. The ordinary browser can export
// canonical metadata, but cannot launch this program or pass a command/path
// to it. Every selected file/root is independently checked and each stage
// requires an explicit local approval. No catalog grants or media publication.
[SupportedOSPlatform("windows")]
internal interface ICandidateWizardProgress:IDisposable { bool Cancelled {get;} void Line(string text); }
internal interface ICandidateWizardInteraction
{
    bool Confirm(string text);
    string? Selection();
    string? Folder(string title);
    ICandidateWizardProgress Progress(string operation,string details);
}
[SupportedOSPlatform("windows")]
internal sealed class NativeCandidateWizardInteraction:ICandidateWizardInteraction
{
    public bool Confirm(string text)=>CandidateWizardDialogs.Confirm(text);
    public string? Selection()=>CandidateWizardDialogs.Selection();
    public string? Folder(string text)=>CandidateWizardDialogs.Folder(text);
    public ICandidateWizardProgress Progress(string operation,string details)=>new CandidateWizardDialogs.Progress(operation,details);
}

[SupportedOSPlatform("windows")]
internal static class InstalledCandidateWizard
{
    static void Require(bool value,string detail)
    {if(!value)throw new InvalidDataException("Candidate wizard refused: "+detail+".");}
    static string D<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    static string Sha(byte[] data)=>Convert.ToHexStringLower(SHA256.HashData(data));
    static string Utc(DateTimeOffset t)=>t.ToString("O",CultureInfo.InvariantCulture);
    static string Id()=>Guid.NewGuid().ToString("N");
    static bool Disjoint(string a,string b)=>!RecoveryPinnedNamespace.Under(a,b)&&!RecoveryPinnedNamespace.Under(b,a);
    static string Absolute(string? value)=>ManagedCandidateAppPlanContract.Absolute(value??throw new OperationCanceledException());
    static byte[] Read(FileStream file,int cap=131072)
    {
        Require(file.Length>0&&file.Length<=cap,"bounded exact metadata file");
        file.Position=0;byte[] bytes=new byte[checked((int)file.Length)];file.ReadExactly(bytes);
        Require(file.ReadByte()==-1,"metadata length changed");file.Position=0;return bytes;
    }

    internal static string InstalledHome(string executable)
    {
        executable=Absolute(executable);
        var manager=Path.GetDirectoryName(executable)!;
        var workspace=Path.GetDirectoryName(manager)!;
        var release=Path.GetDirectoryName(workspace)!;
        var releases=Path.GetDirectoryName(release)!;
        string name=Path.GetFileName(release);
        Require(Path.GetFileName(executable)=="Library.Manager.exe"&&Path.GetFileName(manager)=="manager"&&
            Path.GetFileName(workspace)=="recovery-workspace"&&Path.GetFileName(releases)=="releases"&&
            Guid.TryParseExact(name,"N",out var id)&&id!=Guid.Empty&&id.ToString("N")==name,
            "launch the exact current retained installed native Manager");
        return Absolute(Path.GetDirectoryName(releases));
    }
    internal static string SelectionSummary(CatalogCandidateSelection selection,string sha)
    {
        CatalogCandidateSelectionContract.ValidateApproved(selection,sha);
        Require(selection.Tracks.Length<=32,"review larger track inventories using the exact local plan workflow");
        string tracks=string.Join(", ",selection.Tracks.Select(t=>$"#{t.Index} {t.Language} {t.Role}"));
        return $"Selected source: {selection.RelativePath}\nAsset / copy: {selection.AssetId} / {selection.CopyId}\n"+
            $"Profile: {(selection.Profile==ReviewedPpsCandidateContract.Gpu?"GPU Fast · CQ24":"CPU Archive · RF20")}\n"+
            $"Original language: {string.Join(", ",selection.OriginalLanguages)}\nReviewed tracks: {tracks}\n"+
            $"Exact selection SHA-256:\n{sha}";
    }
    static Dictionary<string,string> CleanEnvironment(string runtime)
    {
        string windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Require(!string.IsNullOrEmpty(windows)&&!string.IsNullOrEmpty(profile),"local OS profile unavailable");
        return new(StringComparer.OrdinalIgnoreCase){
            ["SystemRoot"]=windows,["WINDIR"]=windows,["PATH"]=Path.Combine(windows,"System32")+";"+windows,
            ["USERPROFILE"]=profile,["TEMP"]=runtime,["TMP"]=runtime,["DOTNET_BUNDLE_EXTRACT_BASE_DIR"]=runtime,
            ["DOTNET_CLI_TELEMETRY_OPTOUT"]="1",["DOTNET_GENERATE_ASPNET_CERTIFICATE"]="false"};
    }
    static void Child(RecoveryPinnedNamespace pinned,string companion,string runtime,string[] args,
        string operation,TimeSpan maximum,ICandidateWizardInteraction interaction)
    {
        pinned.AssertAll(rehash:true);
        var image=pinned.VerifiedLaunchImage(companion);
        using var progress=interaction.Progress(operation,"Running exact local Companion operation. No source data is changed.");
        using var child=RecoveryContainedProcess.Start(image.Lexical,pinned.PinDirectory(Path.GetDirectoryName(companion)!).Physical,
            args,CleanEnvironment(runtime),image.Native,
            ()=>Require(pinned.VerifiedLaunchImage(companion)==image,"exact installed image changed"));
        var until=DateTimeOffset.UtcNow+maximum;
        while(!child.Exited)
        {
            if(progress.Cancelled)throw new OperationCanceledException("Local operator cancelled; retained incomplete metadata.");
            Require(DateTimeOffset.UtcNow<until,"bounded local operation expired");
            child.Wait(TimeSpan.FromMilliseconds(200));
        }
        Require(child.ExitCode==0&&child.NoActiveChildren(),"local Companion operation refused or did not stop cleanly");
        pinned.AssertAll(rehash:true);
    }
    static (string Sha,byte[] Bytes) PinNewMetadata(RecoveryPinnedNamespace pinned,string path,int maximum=131072)
    {
        // Compute only bounded candidate metadata, then independent native
        // physical pin and identical readback before using the digest.
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        var data=Read(input,maximum);string sha=Sha(data);
        var held=pinned.PinFile(path,sha,data.Length);
        Require(Read(held,maximum).AsSpan().SequenceEqual(data),"metadata handoff differs");
        return(sha,data);
    }
    internal sealed record ApprovedLaunch(string Home,string PlanPath,string PlanSha,int Port,string AuthoritySha);
    internal static ApprovedLaunch? Prepare(string exactInstalledManager,ICandidateWizardInteraction interaction)
    {
        if(!Environment.Is64BitProcess)throw new PlatformNotSupportedException("Windows x64 required.");
        string manager=Absolute(exactInstalledManager),home=InstalledHome(manager);
        using var pinned=new RecoveryPinnedNamespace();var homePin=pinned.PinDirectory(home);
        using var store=new StateStore(home,requireExistingLease:true);
        var lease=pinned.AssertLease(homePin,store.HeldLease);
        var installed=store.Read()??throw new IOException("No installed release.");
        Require(installed.Phase=="Ready","current Ready installation required");
        string release=InstalledRecoveryLauncher.Lexical(home,installed.Candidate.Directory);
        pinned.PinFile(Path.Combine(release,"release.json"),installed.Candidate.ManifestSha256);
        var manifest=Bundle.Read(release,installed.Candidate.ManifestSha256);
        Require(Bundle.HasRecoveryWorkspace(manifest)&&manifest.Version==ReleaseInfo.Version&&
            manager==InstalledRecoveryLauncher.Lexical(release,InstalledRecoveryLauncher.Manager)&&
            manifest.SourceCommit is {Length:40}&&manifest.SourceTree is {Length:40},
            "exact current retained native application required");
        string workspace=Path.Combine(release,"recovery-workspace");
        var artifacts=manifest.Files.Where(f=>f.Path.StartsWith(InstalledRecoveryLauncher.Prefix,StringComparison.Ordinal))
            .Select(f=>f with {Path=f.Path[InstalledRecoveryLauncher.Prefix.Length..]}).ToArray();
        pinned.PinInventory(workspace,artifacts);
        string companion=InstalledRecoveryLauncher.Lexical(release,InstalledRecoveryLauncher.Companion);
        string managerSha=manifest.Files.Single(f=>f.Path==InstalledRecoveryLauncher.Manager).Sha256;
        string companionSha=manifest.Files.Single(f=>f.Path==InstalledRecoveryLauncher.Companion).Sha256;
        if(!interaction.Confirm("Prepare a candidate from an exact source selection exported by Library's Media Review?\n\n"+
            "This first operation proves the source read-only. Encoding requires a separate local plan approval and an explicit Start in the workspace."))return null;
        string selectionPath=Absolute(interaction.Selection());
        var selected=PinNewMetadata(pinned,selectionPath,CatalogCandidateSelectionContract.MaximumBytes);
        var selection=CatalogCandidateSelectionContract.ReadApproved(selected.Bytes,selected.Sha);
        CatalogCandidateCurrency.VerifyAsync(store.Installation.Port,selected.Bytes,selected.Sha).GetAwaiter().GetResult();
        string source=Absolute(interaction.Folder("Choose the exact source folder already authorized in Library"));
        Require(CatalogCandidateSelectionContract.RootMappingIdentity(selection.CopyRootId,selection.CopyRole,source)==
            selection.NativeRootMappingIdentity,"the selected folder differs from the exact current catalog root");
        NativeCandidatePathBudget.ValidateSource(source,selection.RelativePath);
        var sourcePin=pinned.PinDirectory(source);
        string tools=Absolute(interaction.Folder("Choose the local folder containing the pinned FFmpeg and FFprobe tools"));
        NativeCandidatePathBudget.ValidateTools(tools);
        var toolsPin=pinned.PinDirectory(tools);
        pinned.PinFile(Path.Combine(tools,"bin","ffmpeg.exe"),NativeCandidateSupervision.FfmpegSha256);
        pinned.PinFile(Path.Combine(tools,"bin","ffprobe.exe"),NativeCandidateSupervision.FfprobeSha256);
        string scratch=Absolute(interaction.Folder($"Choose a local NTFS staging parent with enough free space (at most {NativeCandidatePathBudget.MaximumStagingParentCharacters} characters)"));
        NativeCandidatePathBudget.ValidateFullTitleStagingParent(scratch);
        var scratchPin=pinned.PinDirectory(scratch);
        string id=Id(),runtimeName="library-recovery-runtime-"+Id();
        string projected=scratchPin.Physical.TrimEnd('\\')+"\\"+ManagedCandidateAppPlanContract.FullTitleParentPrefix+id;
        string projectedRuntime=scratchPin.Physical.TrimEnd('\\')+"\\"+runtimeName;
        foreach(string other in new[]{sourcePin.Physical,toolsPin.Physical,homePin.Physical})
            Require(Disjoint(projected,other)&&Disjoint(projectedRuntime,other),"fresh staging/runtime overlaps protected source, tools or installation");
        Require(Disjoint(sourcePin.Physical,toolsPin.Physical)&&Disjoint(sourcePin.Physical,homePin.Physical)&&
            Disjoint(toolsPin.Physical,homePin.Physical),"protected source/tools/installation overlap");
        Require(new DriveInfo(Path.GetPathRoot(scratch)!).AvailableFreeSpace>=selection.Observation.Bytes+(50L<<30),
            "staging requires source-size budget plus existing 50 GiB reserve");
        if(!interaction.Confirm(SelectionSummary(selection,selected.Sha)+"\n\nSource folder: "+source+
            "\nStaging parent: "+scratch+"\n\nApprove only the read-only native source proof?"))return null;
        CatalogCandidateCurrency.VerifyAsync(store.Installation.Port,selected.Bytes,selected.Sha).GetAwaiter().GetResult();
        Require(pinned.AssertLease(homePin,store.HeldLease)==lease,"installed lease changed");
        var parentPin=pinned.CreateCandidateSkeleton(scratchPin,id);
        pinned.CreateFreshDirectory(scratchPin,runtimeName);
        string parent=parentPin.Lexical,runtime=Path.Combine(scratch,runtimeName);
        string invocationDir=Path.Combine(parent,"invocation");
        Child(pinned,companion,runtime,["candidate-prove-catalog",selectionPath,selected.Sha,source,tools,parent,
            manifest.SourceCommit!,manifest.SourceTree!],"Read-only whole-title source proof",TimeSpan.FromHours(12),interaction);
        var actualSelection=PinNewMetadata(pinned,Path.Combine(invocationDir,ManagedCandidateAppPlanContract.CatalogSelectionName),CatalogCandidateSelectionContract.MaximumBytes);
        Require(actualSelection.Sha==selected.Sha&&actualSelection.Bytes.AsSpan().SequenceEqual(selected.Bytes),"proof changed selected review");
        string invocationPath=Path.Combine(invocationDir,"receipt-invocation.json");
        var invocationBytes=PinNewMetadata(pinned,invocationPath);
        var proof=PinNewMetadata(pinned,Path.Combine(invocationDir,ManagedCandidateAppPlanContract.FullTitleProofName));
        var invocation=JsonSerializer.Deserialize<NativeReceiptLocalInvocation>(invocationBytes.Bytes,ExecutionContract.Json)
            ??throw new InvalidDataException("Native invocation missing.");
        Require(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(invocation)).AsSpan().SequenceEqual(invocationBytes.Bytes)&&
            invocation.Command.SourceProofSha256==proof.Sha&&invocation.ToolsRoot==tools,"exact native proof/command metadata required");
        _=ManagedCandidateAppPlanContract.ValidateCatalogSelection(actualSelection.Bytes,selected.Sha,invocation.Command,source);
        string commandSha=D(invocation.Command);
        string invocationSha=D(new{algorithm="reviewed-pps-local-full-title-invocation-v1",sourceCommit=manifest.SourceCommit,
            tree=manifest.SourceTree,invocationPath,invocationBytesSha256=invocationBytes.Sha,commandSha256=commandSha});
        // No permission inferred from proof. Preparing the exact approval
        // envelope still grants no job execution.
        CatalogCandidateCurrency.VerifyAsync(store.Installation.Port,selected.Bytes,selected.Sha).GetAwaiter().GetResult();
        var issued=DateTimeOffset.UtcNow;var expiry=issued.AddHours(12);
        string planPath=Path.Combine(parent,ManagedCandidateAppPlanContract.PlanName);
        Child(pinned,companion,runtime,["candidate-prepare-catalog",planPath,invocationBytes.Sha,invocationSha,commandSha,
            proof.Sha,manifest.SourceCommit!,manifest.SourceTree!,manager,managerSha,companionSha,Utc(issued),Utc(expiry),selected.Sha],
            "Prepare exact local plan (not execution)",TimeSpan.FromMinutes(5),interaction);
        var planBytes=PinNewMetadata(pinned,planPath);
        var plan=ManagedCandidateAppPlanContract.ReadApproved(planPath,planBytes.Sha);
        Require(plan.CommandSha256==commandSha&&plan.InvocationSha256==invocationSha&&plan.CatalogSelectionSha256==selected.Sha&&
            plan.ApprovedFromUtc==issued&&plan.ApprovedUntilUtc==expiry,"prepared exact plan differs");
        if(!interaction.Confirm(SelectionSummary(selection,selected.Sha)+"\n\nSource proof completed.\nSource SHA-256:\n"+
            invocation.Command.SourceReview.Review.Source.Sha256+"\nProof SHA-256:\n"+proof.Sha+
            "\nCommand SHA-256:\n"+commandSha+"\nExact plan SHA-256:\n"+planBytes.Sha+
            "\nApproval expires: "+expiry.ToLocalTime().ToString("g",CultureInfo.CurrentCulture)+
            "\n\nApprove one exact current catalog responder for up to ten minutes and open only this isolated candidate workspace? You must still click Start. No source replacement, library import, archive or Plex action."))return null;
        CatalogCandidateCurrency.VerifyApproved(plan,store.Installation.Port);
        pinned.AssertAll(rehash:true);Require(pinned.AssertLease(homePin,store.HeldLease)==lease,"installed lease changed");
        // Actual trusted Docker container provisions the short-lived responder
        // only AFTER the independent local plan approval. No private key
        // crosses the container boundary or enters browser configuration.
        var authority=DockerCatalogAuthorityProvisioner.Provision(store.Installation,installed.Candidate,plan,
            planBytes.Sha,selected.Bytes).GetAwaiter().GetResult();
        pinned.CreateOrdinaryCatalogAuthority(homePin,plan.Command.JobId,authority.Bytes,authority.Sha256);
        Require(pinned.AssertLease(homePin,store.HeldLease)==lease,"installed lease changed during ordinary provision");
        InstalledCatalogCurrency.VerifyApproved(plan,planBytes.Sha,store.Installation.Port,authority.Authority,authority.Sha256);
        pinned.AssertAll(rehash:true);
        return new(home,planPath,planBytes.Sha,store.Installation.Port==5111?5112:5111,authority.Sha256);
        // This preparation scope and maintenance lease are disposed before
        // the launcher acquires its own exact current retained lease and
        // independently revalidates the current installation/plan/catalog.
    }
    internal static int Run()
    {
        try
        {
            var approved=Prepare(Environment.ProcessPath??throw new IOException("Exact installed Manager required."),new NativeCandidateWizardInteraction());
            if(approved is null)return 0;
            using var progress=new CandidateWizardDialogs.Progress("Candidate workspace","Starting isolated workspace. Cancel to request a safe stop.");
            int result=InstalledCandidateLauncher.Run(approved.Home,approved.PlanPath,approved.PlanSha,approved.Port,approved.AuthoritySha,true,url=>
            {
                Require(url==$"http://127.0.0.1:{approved.Port}","exact fixed loopback workspace required");
                progress.Line("Workspace is open. Use the browser to review/start; Cancel requests a bounded stop.");
                using var browser=Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
            },()=>progress.Cancelled);
            if(result!=0)CandidateWizardDialogs.Error("Workspace stopped or refused. Retain exact evidence. No automatic retry.");
            return result;
        }
        catch(NativeCandidatePathBudgetException error){CandidateWizardDialogs.Error(error.Message+" No candidate job was started.");return 2;}
        catch(OperationCanceledException){CandidateWizardDialogs.Info("Cancelled. Any incomplete preparation evidence was retained; no job was authorized.");return 0;}
        catch(Exception){CandidateWizardDialogs.Error("The exact candidate preparation or workspace was refused. Retain any incomplete evidence; do not retry over it. No original replacement or archive action was authorized.");return 2;}
    }
}
