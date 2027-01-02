using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Companion;
using Library.Execution;

namespace Library.Manager;

// Previous credential metadata is local reviewed evidence, not authority
// to renew. Only the current owned ordinary catalog's durable terminal
// generation ledger may admit a new independently approved generation.
internal sealed record PreviousReviewAccess(ReviewConnectionProfile Profile,string RequestSha256,int Generation,string ReceiptSha256);
internal static class PreviousReviewAccessContract
{
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json){PropertyNameCaseInsensitive=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=16};
    static void Require(bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Previous review access refused: "+reason+".");}
    static T Parse<T>(byte[] bytes,int max) where T:class
    {
        Require(bytes.Length>0&&bytes.Length<=max,"bounded canonical prior metadata required");
        var parsed=JsonSerializer.Deserialize<T>(bytes,Strict)??throw new InvalidDataException("Missing previous metadata.");
        Require(bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(parsed))),"canonical prior metadata required");
        return parsed;
    }
    internal static PreviousReviewAccess Read(byte[] profileBytes,byte[] receiptBytes,string credentialName,
        Installation installation,Release release,VerifiedOwnedCatalogContainer owned,DateTimeOffset now)
    {
        var profile=Parse<ReviewConnectionProfile>(profileBytes,InstalledReviewAccess.MaximumRequestBytes);
        Require(credentialName==RecoveryPinnedNamespace.ReviewCredentialPrefix+profile.AccessId,"prior credential folder and access identity differ");
        var request=DockerReviewAccessProvisioner.Request(installation,release,owned,profile);string sha=InstalledReviewAccess.Digest(request);
        Require(profile.IssuedUtc<=now,"prior credential issue time is in the future");
        InstalledReviewAccess.ValidateRequest(request,installation.Id,release.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId,
            installation.Port,sha,now,requireActive:false);
        Require(receiptBytes.Length is >0 and <=InstalledReviewAccess.MaximumReceiptBytes,"bounded exact previous receipt required");
        using var doc=JsonDocument.Parse(receiptBytes,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=16});
        int generation;
        switch(doc.RootElement.GetProperty("scope").GetString())
        {
            case InstalledReviewAccess.Scope:
                _=InstalledReviewAccess.ReadReceipt(receiptBytes,request,sha);generation=0;break;
            case InstalledReviewAccess.RenewalScope:
                var prior=Parse<InstalledReviewAccessRenewalReceipt>(receiptBytes,InstalledReviewAccess.MaximumReceiptBytes);
                var renewed=new InstalledReviewAccessRenewalRequest(1,InstalledReviewAccess.RenewalScope,request,
                    prior.PreviousAccessId,prior.PreviousRequestSha256,prior.Generation);
                InstalledReviewAccess.ValidateRenewal(renewed,installation.Id,release.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId,
                    installation.Port,InstalledReviewAccess.Digest(renewed),now,requireActive:false);
                _=InstalledReviewAccess.ReadRenewalReceipt(receiptBytes,renewed,InstalledReviewAccess.Digest(renewed));
                generation=prior.Generation;break;
            default:throw new InvalidDataException("Unsupported previous installed review receipt.");
        }
        Require(generation<InstalledReviewAccess.MaximumGeneration,"bounded renewal generation limit reached; no automatic renewal");
        return new(profile,sha,generation,Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(receiptBytes)));
    }
    internal static InstalledReviewAccessRenewalRequest Next(PreviousReviewAccess previous,InstalledReviewAccessProvisionRequest request)
    {
        Require(previous.Generation>=0&&previous.Generation<InstalledReviewAccess.MaximumGeneration&&
            previous.Profile.AccessId!=request.Profile.AccessId&&previous.Profile.TokenSha256!=request.Profile.TokenSha256&&
            previous.Profile.ApiOrigin==request.Profile.ApiOrigin&&previous.Profile.IssuedUtc<=request.Profile.IssuedUtc,
            "fresh independent local authorization required; never reuse old access ID or token");
        InstalledReviewAccess.ValidateRenewalSource(previous.Profile,request.Profile);
        return new(1,InstalledReviewAccess.RenewalScope,request,previous.Profile.AccessId,previous.RequestSha256,previous.Generation+1);
    }
}

[SupportedOSPlatform("windows")]
internal static class InstalledReviewAccessRenewalWizard
{
    static void Require(bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Installed review renewal refused: "+reason+".");}
    static string Absolute(string? path)=>ManagedCandidateAppPlanContract.Absolute(path??throw new OperationCanceledException());
    static bool Disjoint(string a,string b)=>!RecoveryPinnedNamespace.Under(a,b)&&!RecoveryPinnedNamespace.Under(b,a);
    static byte[] Read(FileStream file,int cap)
    {
        Require(file.Length>0&&file.Length<=cap,"bounded prior metadata");
        file.Position=0;var bytes=new byte[checked((int)file.Length)];file.ReadExactly(bytes);
        Require(file.ReadByte()==-1,"previous metadata length changed");file.Position=0;return bytes;
    }
    internal static string RenewalSummary(PreviousReviewAccess previous,InstalledReviewAccessRenewalRequest renewal,string sha)=>
        "Separately approve one NEW read-only generation in this exact installed catalog?\n\nPrevious access ID: "+previous.Profile.AccessId+
        "\nPrevious generation: "+previous.Generation+"\nPrevious expiry: "+previous.Profile.ExpiresUtc.ToString("O")+"\nPrevious request SHA-256: "+previous.RequestSha256+"\nPrevious receipt SHA-256: "+previous.ReceiptSha256+
        "\nSame authorized source: "+renewal.Request.Profile.Folder+"\nPrior and renewed RootId: "+previous.Profile.RootId+"\nNew access ID: "+renewal.Request.Profile.AccessId+
        "\nNew generation: "+renewal.Generation+"\nNew expiry: "+renewal.Request.Profile.ExpiresUtc.ToString("O")+"\nNew profile SHA-256: "+renewal.Request.ProfileSha256+
        "\nExact current container: "+renewal.Request.ContainerId+"\nExact renewal request SHA-256: "+sha+
        "\n\nThe catalog must independently verify prior durable revoke or expiry and no active lease. Expiry alone on this PC is not permission. "+
        "No old credential or token is reused, deleted or replaced. No automatic retry, renewal, Connect, scan or encode.";

    internal static RecoveryPinnedNamespace.DirectoryPin ConfirmSource(RecoveryPinnedNamespace pinned,
        RecoveryPinnedNamespace.DirectoryPin priorSourcePin,string previousFolder,string selectedFolder)
    {
        string source=Absolute(selectedFolder);
        Require(source==previousFolder&&priorSourcePin.Lexical==previousFolder,
            "renewal cannot authorize a different source folder or alias");
        var sourcePin=pinned.PinDirectory(source);
        Require(sourcePin.Id==priorSourcePin.Id&&sourcePin.Physical==priorSourcePin.Physical&&sourcePin.Lexical==previousFolder,
            "prior authorized source mapping changed");
        return sourcePin;
    }
    internal static InstalledReviewAccessWizard.Prepared? Prepare(string exactManager,RecoveryPinnedNamespace pinned,IReviewAccessWizardInteraction interaction)
    {
        Require(OperatingSystem.IsWindows()&&Environment.Is64BitProcess,"local Windows x64 only");
        string manager=Absolute(exactManager),home=InstalledCandidateWizard.InstalledHome(manager);
        var homePin=pinned.PinDirectory(home);using var store=new StateStore(home,requireExistingLease:true);
        var lease=pinned.AssertLease(homePin,store.HeldLease);var installed=store.Read()??throw new IOException("No installed release.");
        Require(installed.Phase=="Ready","current Ready installation required");
        string release=InstalledRecoveryLauncher.Lexical(home,installed.Candidate.Directory);
        pinned.PinFile(Path.Combine(release,"release.json"),installed.Candidate.ManifestSha256);
        var manifest=Bundle.Read(release,installed.Candidate.ManifestSha256);
        Require(Bundle.HasRecoveryWorkspace(manifest)&&manifest.Version==ReleaseInfo.Version&&manager==InstalledRecoveryLauncher.Lexical(release,InstalledRecoveryLauncher.Manager),
            "exact current retained native Manager required");
        pinned.PinInventory(Path.Combine(release,"recovery-workspace"),manifest.Files.Where(f=>f.Path.StartsWith(InstalledRecoveryLauncher.Prefix,StringComparison.Ordinal))
            .Select(f=>f with{Path=f.Path[InstalledRecoveryLauncher.Prefix.Length..]}).ToArray());
        if(!interaction.Confirm("Renew a previously provisioned read-only Windows access?\n\nStop the previous foreground worker first. "+
            "The catalog must have durably revoked or expired its previous generation with no active lease. This wizard never revokes automatically or reuses old credentials."))return null;
        string old=Absolute(interaction.Folder("Choose the exact previous Library protected credential folder"));
        var priorPin=pinned.PinDirectory(old);Require(Disjoint(priorPin.Physical,homePin.Physical),"prior credential overlaps installation");
        using var priorLease=pinned.OpenPreviousReviewLease(priorPin);
        // The encrypted secret is held unchanged; never decrypted or
        // supplied to a new authorization. Only public metadata is parsed.
        _=pinned.PinPreviousReviewFile(priorPin,priorLease,"worker-access.dpapi");
        var profileBytes=Read(pinned.PinPreviousReviewFile(priorPin,priorLease,"api-profile.json"),InstalledReviewAccess.MaximumRequestBytes);
        var receiptBytes=Read(pinned.PinPreviousReviewFile(priorPin,priorLease,"review-access-provision.json"),InstalledReviewAccess.MaximumReceiptBytes);
        var owned=DockerReviewAccessProvisioner.Inspect(store.Installation,installed.Candidate);
        var previous=PreviousReviewAccessContract.Read(profileBytes,receiptBytes,Path.GetFileName(old),store.Installation,installed.Candidate,owned,DateTimeOffset.UtcNow);
        // Historical profiles record the canonical lexical folder and derived
        // RootId, not the old physical file ID. Re-pin that exact reviewed
        // mapping today and refuse a different spelling or alias regardless
        // of physical equality. Keep the physical mapping pinned throughout.
        var priorSourcePin=pinned.PinDirectory(Absolute(previous.Profile.Folder));
        string source=Absolute(interaction.Folder("Confirm the exact same previously authorized media source folder"));
        var sourcePin=ConfirmSource(pinned,priorSourcePin,previous.Profile.Folder,source);
        string tools=Absolute(interaction.Folder("Choose the local verified FFprobe tools folder"));
        var toolsPin=pinned.PinDirectory(tools);
        pinned.PinFile(Path.Combine(tools,"bin","ffprobe.exe"),NativeCandidateSupervision.FfprobeSha256);
        string scratch=Absolute(interaction.Folder("Choose an ordinary local NTFS parent for a fresh encrypted credential folder"));
        var scratchPin=pinned.PinDirectory(scratch);string id=Guid.NewGuid().ToString("N");
        string fresh=Path.Combine(scratch,RecoveryPinnedNamespace.ReviewCredentialPrefix+id);
        string projected=scratchPin.Physical.TrimEnd('\\')+"\\"+RecoveryPinnedNamespace.ReviewCredentialPrefix+id;
        InstalledReviewAccessWizard.CheckRoots(sourcePin.Physical,toolsPin.Physical,homePin.Physical,projected);
        Require(Disjoint(priorPin.Physical,sourcePin.Physical)&&Disjoint(priorPin.Physical,toolsPin.Physical)&&
            Disjoint(priorPin.Physical,projected),"fresh credential or selected source/tools overlaps prior credential");
        var names=pinned.Names(sourcePin);
        Require(names.Length<=128&&names.Count(n=>new[]{".mkv",".mp4",".m4v",".webm"}.Contains(Path.GetExtension(n).ToLowerInvariant())) is >=1 and <=8,
            "bounded top-level source folder required (one to eight media files and at most 128 entries)");
        var issued=DateTimeOffset.UtcNow;string origin=$"http://127.0.0.1:{store.Installation.Port}";
        var shape=new ReviewConnectionProfile(id,source,origin,new string('0',64),issued,issued.AddDays(InstalledReviewAccessWizard.CredentialDays));shape.Validate();
        if(!interaction.Confirm(InstalledReviewAccessWizard.ConsentSummary(source,tools,fresh,origin,shape.ExpiresUtc)+"\n\nPrevious access "+previous.Profile.AccessId+" is not changed."))return null;
        pinned.AssertAll(rehash:true);pinned.AssertPreviousReviewLease(priorPin,priorLease);
        Require(pinned.AssertLease(homePin,store.HeldLease)==lease,"installation lease changed");
        var credential=pinned.CreateReviewCredentialRoot(scratchPin,id);FileStream? workerLease=null;
        try
        {
            workerLease=pinned.CreateReviewWorkerLease(credential);
            var generated=ReviewAccess.PrepareInstalledCredential(new(source,origin,tools,InstalledReviewAccessWizard.CredentialDays),issued,id);
            Require(generated.Profile.AccessId==id&&generated.Profile.Folder==source&&generated.Profile.ApiOrigin==origin&&generated.Profile.ExpiresUtc==shape.ExpiresUtc,
                "exact fresh local authorization scope differs");
            var request=DockerReviewAccessProvisioner.Request(store.Installation,installed.Candidate,owned,generated.Profile);
            var renewal=PreviousReviewAccessContract.Next(previous,request);string sha=InstalledReviewAccess.Digest(renewal);
            InstalledReviewAccess.ValidateRenewal(renewal,store.Installation.Id,installed.Candidate.ManifestSha256,owned.Id,
                owned.VolumeName,owned.ImageId,store.Installation.Port,sha,DateTimeOffset.UtcNow);
            pinned.CreateReviewCredentialFile(credential,workerLease,"worker-access.dpapi",generated.ProtectedBytes);
            pinned.CreateReviewCredentialFile(credential,workerLease,"api-profile.json",Encoding.UTF8.GetBytes(ExecutionContract.Serialize(generated.Profile)));
            var roundtrip=ReviewAccess.Read(credential.Lexical);
            Require(roundtrip.Profile==generated.Profile&&roundtrip.ToolsRoot==tools,"fresh DPAPI readback differs");
            if(!interaction.Confirm(RenewalSummary(previous,renewal,sha)))return null;
            pinned.AssertAll(rehash:true);pinned.AssertPreviousReviewLease(priorPin,priorLease);
            Require(pinned.AssertLease(homePin,store.HeldLease)==lease,"installation lease changed");
            using var progress=interaction.Progress("Submit independently approved renewal","The current catalog must verify prior terminal generation. No scan or Connect.");
            using var cancelled=new CancellationTokenSource();
            var run=Task.Run(()=>DockerReviewAccessProvisioner.Renew(store.Installation,installed.Candidate,owned,renewal,sha,cancelled.Token));
            while(!run.IsCompleted){if(progress.Cancelled)cancelled.Cancel();Thread.Sleep(150);}
            var result=run.GetAwaiter().GetResult();
            pinned.CreateReviewCredentialFile(credential,workerLease,"review-access-provision.json",result.Bytes);
            pinned.AssertAll(rehash:true);pinned.AssertPreviousReviewLease(priorPin,priorLease);
            Require(pinned.AssertLease(homePin,store.HeldLease)==lease,"installation lease changed");
            if(cancelled.IsCancellationRequested)return null;
            var prepared=new InstalledReviewAccessWizard.Prepared(store.Installation,installed.Candidate,owned,generated.Profile,tools,credential,workerLease,result.Receipt.ProfileReceipt);
            workerLease=null;return prepared;
        }
        finally{workerLease?.Dispose();} // old credential and lease never written; installation lease disposed before foreground
    }
    internal static int Run()
    {
        try
        {
            var ui=new NativeReviewAccessWizardInteraction();using var pinned=new RecoveryPinnedNamespace();
            using var ready=Prepare(Environment.ProcessPath??throw new IOException("Exact installed Manager required."),pinned,ui);
            return ready is null?0:InstalledReviewAccessWizard.RunForeground(ready,pinned,ui);
        }
        catch(OperationCanceledException){return 0;}
        catch(Exception){CandidateWizardDialogs.Error("Read-only renewal refused. The old credential is unchanged; any new encrypted files are retained. The catalog must verify prior terminal state. Nothing is automatically retried or replaced.",NativeReviewAccessWizardInteraction.Title);return 2;}
    }
}
