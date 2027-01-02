using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Library.Companion;
using Library.Execution;

namespace Library.Manager;

// Internal GUI seam permits generated tests to refuse consent; the public
// entry point never takes a callback or any browser/command-line paths.
internal interface IReviewAccessWizardInteraction
{
    bool Confirm(string message);
    string? Folder(string message);
    ICandidateWizardProgress Progress(string operation,string details);
}
[SupportedOSPlatform("windows")]
internal sealed class NativeReviewAccessWizardInteraction:IReviewAccessWizardInteraction
{
    internal const string Title="Library · Read-only Windows access";
    public bool Confirm(string message)=>CandidateWizardDialogs.Confirm(message,Title);
    public string? Folder(string message)=>CandidateWizardDialogs.Folder(message);
    public ICandidateWizardProgress Progress(string operation,string details)=>new CandidateWizardDialogs.Progress(operation,details,Title);
}

[SupportedOSPlatform("windows")]
internal static class InstalledReviewAccessWizard
{
    static void Require(bool ok,string detail)
    {if(!ok)throw new InvalidDataException("Installed review access wizard refused: "+detail+".");}
    static string Absolute(string? path)=>ManagedCandidateAppPlanContract.Absolute(path??throw new OperationCanceledException());
    static bool Disjoint(string a,string b)=>!RecoveryPinnedNamespace.Under(a,b)&&!RecoveryPinnedNamespace.Under(b,a);
    internal const int CredentialDays=7;
    internal sealed record Prepared(Installation Installation,Release Release,VerifiedOwnedCatalogContainer Owned,
        ReviewConnectionProfile Profile,string ToolsRoot,RecoveryPinnedNamespace.DirectoryPin Credential,FileStream WorkerLease,
        InstalledReviewAccessProvisionReceipt Receipt):IDisposable
    { public void Dispose()=>WorkerLease.Dispose(); }
    internal static string ConsentSummary(string folder,string tools,string credential,string origin,DateTimeOffset expiry)=>
        "Explicit read-only metadata access for this Windows account.\n\nSource folder: "+folder+
        "\nVerified tools: "+tools+"\nNew DPAPI credential folder: "+credential+"\nExact local API: "+origin+
        "\nExpires: "+expiry.ToLocalTime().ToString("g",System.Globalization.CultureInfo.CurrentCulture)+
        "\n\nAt most eight top-level media files and one-hour Connect sessions. No recursion, media upload, encoding, deletion, startup service, or automatic renewal.\n\nApprove only creation of this local encrypted authorization?";
    internal static string ProvisionSummary(InstalledReviewAccessProvisionRequest request,string sha)=>
        "Separately approve the exact current installed catalog to recognize this hash-only read authorization?\n\n"+
        "Source: "+request.Profile.Folder+"\nAPI: "+request.Profile.ApiOrigin+"\nAccess ID: "+request.Profile.AccessId+
        "\nProfile SHA-256: "+request.ProfileSha256+"\nContainer: "+request.ContainerId+
        "\nExact request SHA-256: "+sha+
        "\n\nNo raw credential is provisioned to Docker or the browser. This does not Connect, scan or encode. One create-only profile, no replacement or automatic renewal.";
    internal static void CheckRoots(string source,string tools,string home,string projected)
    {
        foreach(string other in new[]{source,tools,home})Require(Disjoint(projected,other),"fresh credential root overlaps source, tools or installation");
        Require(Disjoint(source,tools)&&Disjoint(source,home)&&Disjoint(tools,home),"source/tools/installation physical roots overlap");
    }
    internal static Prepared? Prepare(string exactManager,RecoveryPinnedNamespace pinned,IReviewAccessWizardInteraction interaction)
    {
        Require(OperatingSystem.IsWindows()&&Environment.Is64BitProcess,"local Windows x64 only");
        string manager=Absolute(exactManager),home=InstalledCandidateWizard.InstalledHome(manager);
        var homePin=pinned.PinDirectory(home);
        using var store=new StateStore(home,requireExistingLease:true);
        var lease=pinned.AssertLease(homePin,store.HeldLease);
        var installed=store.Read()??throw new IOException("No installed release.");
        Require(installed.Phase=="Ready","current Ready installation required");
        string release=InstalledRecoveryLauncher.Lexical(home,installed.Candidate.Directory);
        pinned.PinFile(Path.Combine(release,"release.json"),installed.Candidate.ManifestSha256);
        var manifest=Bundle.Read(release,installed.Candidate.ManifestSha256);
        Require(Bundle.HasRecoveryWorkspace(manifest)&&manifest.Version==ReleaseInfo.Version&&
            manager==InstalledRecoveryLauncher.Lexical(release,InstalledRecoveryLauncher.Manager),
            "exact current retained native Manager required");
        var artifacts=manifest.Files.Where(f=>f.Path.StartsWith(InstalledRecoveryLauncher.Prefix,StringComparison.Ordinal))
            .Select(f=>f with{Path=f.Path[InstalledRecoveryLauncher.Prefix.Length..]}).ToArray();
        pinned.PinInventory(Path.Combine(release,"recovery-workspace"),artifacts);
        if(!interaction.Confirm("Set up a single local Windows folder for Library read-only media review?\n\nNothing is created, connected, scanned or provisioned until separate explicit approvals."))return null;
        string source=Absolute(interaction.Folder("Choose the exact small local media source folder"));
        var sourcePin=pinned.PinDirectory(source);
        string tools=Absolute(interaction.Folder("Choose the local verified FFprobe tools folder"));
        var toolsPin=pinned.PinDirectory(tools);
        pinned.PinFile(Path.Combine(tools,"bin","ffprobe.exe"),NativeCandidateSupervision.FfprobeSha256);
        string scratch=Absolute(interaction.Folder("Choose an ordinary local NTFS parent for a new encrypted credential folder"));
        var scratchPin=pinned.PinDirectory(scratch);string id=Guid.NewGuid().ToString("N");
        string fresh=Path.Combine(scratch,RecoveryPinnedNamespace.ReviewCredentialPrefix+id);
        string projected=scratchPin.Physical.TrimEnd('\\')+"\\"+RecoveryPinnedNamespace.ReviewCredentialPrefix+id;
        CheckRoots(sourcePin.Physical,toolsPin.Physical,homePin.Physical,projected);
        // Reject broad folders before consent; scanner independently enforces
        // the same actual entry/file count and rejects unsafe media leaves.
        var names=pinned.Names(sourcePin);
        Require(names.Length<=128&&names.Count(n=>new[]{".mkv",".mp4",".m4v",".webm"}.Contains(Path.GetExtension(n).ToLowerInvariant())) is >=1 and <=8,
            "choose a bounded top-level sample folder (maximum eight media files and 128 entries)");
        var issued=DateTimeOffset.UtcNow;string origin=$"http://127.0.0.1:{store.Installation.Port}";
        var shape=new ReviewConnectionProfile(id,source,origin,new string('0',64),issued,issued.AddDays(CredentialDays));shape.Validate();
        if(!interaction.Confirm(ConsentSummary(source,tools,fresh,origin,shape.ExpiresUtc)))return null;
        pinned.AssertAll(rehash:true);Require(pinned.AssertLease(homePin,store.HeldLease)==lease,"installation lease changed");
        var credential=pinned.CreateReviewCredentialRoot(scratchPin,id);
        FileStream? workerLease=null;
        try
        {
            workerLease=pinned.CreateReviewWorkerLease(credential);
            var generated=ReviewAccess.PrepareInstalledCredential(new(source,origin,tools,CredentialDays),issued,id);
            Require(generated.Profile.AccessId==id&&generated.Profile.Folder==source&&generated.Profile.ApiOrigin==origin&&generated.Profile.ExpiresUtc==shape.ExpiresUtc,
                "exact local review scope changed after authorization");
            pinned.CreateReviewCredentialFile(credential,workerLease,"worker-access.dpapi",generated.ProtectedBytes);
            pinned.CreateReviewCredentialFile(credential,workerLease,"api-profile.json",Encoding.UTF8.GetBytes(ExecutionContract.Serialize(generated.Profile)));
            var roundtrip=ReviewAccess.Read(credential.Lexical);
            Require(roundtrip.Profile==generated.Profile&&roundtrip.ToolsRoot==tools,"local current-user DPAPI readback differs");
            var owned=DockerReviewAccessProvisioner.Inspect(store.Installation,installed.Candidate);
            var request=DockerReviewAccessProvisioner.Request(store.Installation,installed.Candidate,owned,generated.Profile);
            string sha=InstalledReviewAccess.Digest(request);
            InstalledReviewAccess.ValidateRequest(request,store.Installation.Id,installed.Candidate.ManifestSha256,owned.Id,
                owned.VolumeName,owned.ImageId,store.Installation.Port,sha,DateTimeOffset.UtcNow);
            if(!interaction.Confirm(ProvisionSummary(request,sha)))return null; // encrypted files deliberately retained
            pinned.AssertAll(rehash:true);Require(pinned.AssertLease(homePin,store.HeldLease)==lease,"installation lease changed");
            using var progress=interaction.Progress("Provision exact read-only profile","Recognizing the approved local hash-only profile. No scan or connection.");
            using var cancelled=new CancellationTokenSource();
            var run=Task.Run(()=>DockerReviewAccessProvisioner.Provision(store.Installation,installed.Candidate,owned,request,sha,cancelled.Token));
            while(!run.IsCompleted){if(progress.Cancelled)cancelled.Cancel();Thread.Sleep(150);}
            var result=run.GetAwaiter().GetResult();
            // Retain public successful receipt even after a racing local
            // cancellation. No automatic provision retry is available.
            pinned.CreateReviewCredentialFile(credential,workerLease,"review-access-provision.json",result.Bytes);
            pinned.AssertAll(rehash:true);Require(pinned.AssertLease(homePin,store.HeldLease)==lease,"installation lease changed");
            if(cancelled.IsCancellationRequested)return null;
            var prepared=new Prepared(store.Installation,installed.Candidate,owned,generated.Profile,tools,credential,workerLease,result.Receipt);
            workerLease=null;return prepared; // maintenance lease disposed before worker runs
        }
        finally{workerLease?.Dispose();}
    }
    internal static int RunForeground(Prepared ready,RecoveryPinnedNamespace pinned,IReviewAccessWizardInteraction ui)
    {
        if(!ui.Confirm("Read-only access was provisioned. Start the foreground local worker now?\n\nUse Connect Windows worker and Scan in Library at "+
            ready.Profile.ApiOrigin+". Closing/cancelling the worker stops local polling. No background startup or automatic scan."))return 0;
        Require(DockerReviewAccessProvisioner.Inspect(ready.Installation,ready.Release)==ready.Owned,"current owned catalog changed");
        pinned.AssertAll(rehash:true);pinned.AssertReviewWorkerLease(ready.Credential,ready.WorkerLease);
        var bundle=ReviewAccess.Read(ready.Credential.Lexical);
        Require(bundle.Profile==ready.Profile&&bundle.ToolsRoot==ready.ToolsRoot&&ready.Profile.Active(DateTimeOffset.UtcNow),"exact active local profile differs");
        using var progress=ui.Progress("Foreground read-only Windows worker","Open "+ready.Profile.ApiOrigin+" and choose Connect Windows worker. Cancel to stop.");
        using var stop=new CancellationTokenSource();
        var running=Task.Run(()=>new ReviewConnectionClient(bundle).Run(stop.Token));
        try
        {
            while(!running.IsCompleted){if(progress.Cancelled){stop.Cancel();progress.Line("Stopping local read-only worker; no credential renewal.");}Thread.Sleep(200);}
            running.GetAwaiter().GetResult();
        }
        finally{stop.Cancel();running.GetAwaiter().GetResult();}
        pinned.AssertReviewWorkerLease(ready.Credential,ready.WorkerLease);pinned.AssertAll();
        return 0;
    }
    internal static int Run()
    {
        try
        {
            var ui=new NativeReviewAccessWizardInteraction();using var pinned=new RecoveryPinnedNamespace();
            using var ready=Prepare(Environment.ProcessPath??throw new IOException("Exact installed Manager required."),pinned,ui);
            if(ready is null)return 0;
            return RunForeground(ready,pinned,ui);
        }
        catch(OperationCanceledException){return 0;}
        catch(Exception){CandidateWizardDialogs.Error("Read-only setup or worker refused. Any newly created local credentials are retained; nothing is automatically retried or replaced.",NativeReviewAccessWizardInteraction.Title);return 2;}
    }
}
