using System.Diagnostics.CodeAnalysis;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Companion;
using Library.Execution;

namespace Library.Manager;

// This review is a trusted local administrator object, never browser input.
// The separately reviewed copy digest is the native primitive's historical
// canonical shape; the local receipt root is also bound in the review.
internal sealed record CatalogPromotionLocalCopyPlan(int Version,string PromotionId,string JobId,string CatalogPromotionPlanSha256,
    WorkerSource Source,WorkerSource Staged,string SourceRoot,string StagedRoot,string LibraryRootId,string LibraryRoot,string JournalRoot,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? LibraryDirectoryIdentitySha256=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? JournalDirectoryIdentitySha256=null)
{
    internal WindowsCandidatePromotionCopyPlan Native()=>new(Version,PromotionId,JobId,CatalogPromotionPlanSha256,Source,Staged,
        SourceRoot,StagedRoot,LibraryRootId,LibraryRoot,JournalRoot,LibraryDirectoryIdentitySha256,JournalDirectoryIdentitySha256);
}
internal sealed record CatalogPromotionAdminReview(CatalogPromotionHistory History,string HistorySha256,CatalogPromotionPlan Plan,
    string PlanSha256,string PublisherPublicKeySpki,string HistoricalPlanPath,CatalogPromotionLocalCopyPlan CopyPlan,
    string CopyPlanSha256,string ReceiptRoot,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ReceiptDirectoryIdentitySha256=null);
internal sealed record CatalogPromotionLocalAdmissionEvidence(CatalogPromotionNativeAdmissionRequest Request,CatalogPromotionNativeAdmissionReceipt Receipt);
internal sealed record CatalogPromotionAdminReceipt(int Version,string ReviewSha256,string AuthoritySha256,
    WindowsCandidatePromotionCopyEvidence NativeEvidence,CatalogPromotionSignedPublication SignedPublication,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] CatalogPromotionNativeAdmissionRequest? NativeAdmissionRequest=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] CatalogPromotionNativeAdmissionReceipt? NativeAdmission=null);
internal sealed record PromotionStagedView(string RelativePath,long Bytes,string Sha256);
internal sealed record PromotionDestinationView(string RootId,string RelativePath,string Role);
internal sealed record PromotionCatalogView(string PromotionId,long SourceCopyId,long SourceAssetId,string PlanSha256,
    string SelectionSha256,string CandidateReceiptSha256,int Revision,string Status,string SourceName,
    PromotionStagedView Staged,PromotionDestinationView Destination,DateTimeOffset IssuedUtc,DateTimeOffset ExpiresUtc,
    [property:JsonRequired] bool ApprovalAllowed,long? OutputAssetId,long? OutputCopyId,
    [property:JsonRequired] bool PreserveOriginal,[property:JsonRequired] bool PreserveStaged,
    [property:JsonRequired] bool ArchiveEligible,[property:JsonRequired] bool Executable,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ReviewAccessRequestSha256=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? NativeAdmissionState=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? NativeAdmissionReceiptSha256=null);

// Inactive local service; no generic RPC, CLI or browser route. Three
// explicitly separate invocations: provision only; publish after actual
// durable catalog approval; and import a pinned retained signed receipt.
internal static class CatalogPromotionAdminService
{
    internal const string ReceiptFile="promotion-publication-receipt.json";
    const int MaximumReceipt=256*1024;
    const int MaximumView=65536;
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json){PropertyNameCaseInsensitive=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=64};
    static void Require([DoesNotReturnIf(false)]bool value,string reason)
    {if(!value)throw new InvalidDataException("Installed promotion refused: "+reason+".");}
    static string D<T>(T value)=>CatalogCandidatePromotionContract.Digest(value);
    static bool PhysicalIdentity(string? s)=>s is {Length:64}&&s.All(char.IsAsciiHexDigitLower)&&s.Any(c=>c!='0');
    static bool GuidId(string s)=>Guid.TryParseExact(s,"N",out var id)&&id!=Guid.Empty&&s==id.ToString("N");
    static bool Overlaps(string a,string b)=>a.Equals(b,StringComparison.OrdinalIgnoreCase)||
        a.StartsWith(b.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase)||b.StartsWith(a.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
    static void WindowsPath(string path)
    { _=CatalogCandidatePromotionContract.LibraryRootMapping("local-review",path); }

    internal static void ValidateReview(CatalogPromotionAdminReview r,string approvedReviewSha,DateTimeOffset now,bool active=true)
    {
        Require(r is not null&&r.CopyPlan is not null&&r.Plan is not null&&r.History is not null&&D(r)==approvedReviewSha&&
            D(r.Plan)==r.PlanSha256,"exact independently approved local review required");
        CatalogCandidatePromotionContract.ValidatePlan(r.Plan,r.History,r.HistorySha256,r.PublisherPublicKeySpki,active?now:r.Plan.IssuedUtc);
        var native=CatalogCandidatePromotionContract.ValidateHistory(r.History,r.HistorySha256).Payload.Proposal;
        var c=r.CopyPlan;
        Require(c.Version==1&&GuidId(c.PromotionId)&&GuidId(c.JobId)&&c.PromotionId==r.Plan.PromotionId&&c.JobId==native.JobId&&
            c.CatalogPromotionPlanSha256==r.PlanSha256&&c.Source==r.Plan.Original&&c.Staged==r.Plan.Staged&&
            c.LibraryRootId==r.Plan.LibraryRootId&&CatalogCandidatePromotionContract.LibraryRootMapping(c.LibraryRootId,c.LibraryRoot)==r.Plan.LibraryRootMappingSha256&&
            PhysicalIdentity(c.LibraryDirectoryIdentitySha256)&&c.LibraryDirectoryIdentitySha256==r.Plan.LibraryDirectoryIdentitySha256&&
            PhysicalIdentity(c.JournalDirectoryIdentitySha256)&&PhysicalIdentity(r.ReceiptDirectoryIdentitySha256)&&
            new[]{c.LibraryDirectoryIdentitySha256,c.JournalDirectoryIdentitySha256,r.ReceiptDirectoryIdentitySha256}.Distinct(StringComparer.Ordinal).Count()==3&&
            WindowsCandidatePromotionCopy.Digest(c.Native())==r.CopyPlanSha256&&D(c)==r.CopyPlanSha256,
            "exact reviewed copy plan, selected source, candidate or library binding differs");
        WindowsPath(r.HistoricalPlanPath);WindowsPath(c.SourceRoot);WindowsPath(c.StagedRoot);WindowsPath(c.JournalRoot);WindowsPath(r.ReceiptRoot);
        Require(r.HistoricalPlanPath.EndsWith("\\"+ManagedCandidateAppPlanContract.PlanName,StringComparison.Ordinal),"exact historical plan leaf required");
        var roots=new[]{c.SourceRoot,c.StagedRoot,c.LibraryRoot,c.JournalRoot,r.ReceiptRoot};
        for(int i=0;i<roots.Length;i++)for(int j=0;j<i;j++)Require(!Overlaps(roots[i],roots[j]),"local roots overlap");
    }
    internal static CatalogPromotionProvisionRequest Request(Installation installation,Release release,VerifiedPromotionCatalogContainer owned,
        CatalogPromotionAdminReview r)
    {
        Require(owned.ImageId==release.ImageId&&owned.VolumeName==release.Volume&&owned.ContainerName==release.Container,"current owned catalog differs");
        return new(CatalogPromotionProvisionContract.Version,CatalogPromotionProvisionContract.Scope,installation.Id,release.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId,
            r.History,r.HistorySha256,r.Plan,r.PlanSha256,r.PublisherPublicKeySpki,
            CatalogPromotionProvisionContract.Destination(r.Plan,r.PlanSha256,r.CopyPlan.LibraryRoot),
            LocalEvidence(r));
    }
    static CatalogPromotionLocalEvidenceBinding LocalEvidence(CatalogPromotionAdminReview r)=>
        new(D(r),r.CopyPlanSha256,r.CopyPlan.JournalDirectoryIdentitySha256!,r.ReceiptDirectoryIdentitySha256!);
    internal static void ValidateAuthority(CatalogPromotionProvisionRequest request,CatalogPromotionProvisionAuthority authority,string approvedAuthoritySha)
    {
        Require(D(authority)==approvedAuthoritySha,"exact separately reviewed public authority digest required");
        CatalogPromotionProvisionContract.ValidateAuthority(request,authority);
    }
    static void MatchPlanView(PromotionCatalogView v,CatalogPromotionAdminReview r,string? expectedReviewAccessRequestSha256)
    {
        Require(v is not null&&(expectedReviewAccessRequestSha256 is null||PhysicalIdentity(expectedReviewAccessRequestSha256)&&v.ReviewAccessRequestSha256==expectedReviewAccessRequestSha256)&&
            v.PromotionId==r.Plan.PromotionId&&v.SourceCopyId==r.History.Selection.CopyId&&
            v.SourceAssetId==r.History.Selection.AssetId&&v.PlanSha256==r.PlanSha256&&v.SelectionSha256==r.Plan.SelectionSha256&&
            v.CandidateReceiptSha256==r.Plan.CandidateReceiptSha256&&v.SourceName==r.History.Selection.RelativePath&&
            v.Staged==new PromotionStagedView(r.Plan.Staged.RelativePath,r.Plan.Staged.Observation.Bytes,r.Plan.Staged.Sha256)&&
            v.Destination==new PromotionDestinationView(r.Plan.LibraryRootId,r.Plan.Destination,"library")&&v.IssuedUtc==r.Plan.IssuedUtc&&
            v.ExpiresUtc==r.Plan.ExpiresUtc&&v.PreserveOriginal&&v.PreserveStaged&&!v.ArchiveEligible&&!v.Executable,
            "actual durable exact catalog plan and review generation required");
    }
    internal static void MatchView(PromotionCatalogView v,CatalogPromotionAdminReview r,bool completed,
        string? expectedReviewAccessRequestSha256=null,string? expectedNativeAdmissionReceiptSha256=null)
    {
        MatchPlanView(v,r,expectedReviewAccessRequestSha256);
        Require(!v.ApprovalAllowed&&(completed?v.Revision==2&&v.Status=="completed"&&v.OutputAssetId>0&&v.OutputCopyId>0&&v.OutputAssetId!=v.SourceAssetId&&v.OutputCopyId!=v.SourceCopyId:
                v.Revision==1&&v.Status=="approved"&&v.OutputAssetId is null&&v.OutputCopyId is null),
            "actual durable exact catalog approval or completed projection required");
        if(expectedReviewAccessRequestSha256 is not null)
            Require(expectedNativeAdmissionReceiptSha256 is null?!completed&&v.NativeAdmissionState is null&&v.NativeAdmissionReceiptSha256 is null:
                PhysicalIdentity(expectedNativeAdmissionReceiptSha256)&&v.NativeAdmissionState==CatalogPromotionNativeAdmissionContract.Start&&
                v.NativeAdmissionReceiptSha256==expectedNativeAdmissionReceiptSha256,
                "exact unstarted approval or retained native-start admission required");
    }
    internal static void MatchCancellationView(PromotionCatalogView v,CatalogPromotionAdminReview r,string expectedReviewAccessRequestSha256,string receiptSha)
    {
        MatchPlanView(v,r,expectedReviewAccessRequestSha256);
        Require(!v.ApprovalAllowed&&v.Revision==1&&v.OutputAssetId is null&&v.OutputCopyId is null&&v.NativeAdmissionState==CatalogPromotionNativeAdmissionContract.Cancel&&
            v.NativeAdmissionReceiptSha256==receiptSha&&v.Status==CatalogPromotionNativeAdmissionContract.Cancel,
            "exact durable no-start cancellation projection required");
    }
    static (Release Release,VerifiedPromotionCatalogContainer Owned) Current(StateStore store)
    {
        Require(store.ExistingLeaseRequired,"existing exclusive installation maintenance lease required");
        var state=store.Read();Require(state is {Phase:"Ready"},"exact Ready managed installation required");
        var release=state.Candidate;var root=Path.Combine(store.Home,release.Directory.Replace('/',Path.DirectorySeparatorChar));
        var manifest=Bundle.Read(root,release.ManifestSha256);
        Require(manifest.CatalogSchema==ReleaseInfo.CatalogSchema&&manifest.CatalogSchema>=7&&Bundle.HasRecoveryWorkspace(manifest)&&
            manifest.ImageId==release.ImageId,"exact current promotion-capable retained release required");
        return(release,DockerPromotionProvisioner.Inspect(store.Installation,release));
    }
    static void StillCurrent(StateStore store,Release release,VerifiedPromotionCatalogContainer owned)
    {
        var current=Current(store);Require(current.Release==release&&current.Owned==owned,"current owned catalog changed; do not retry");
    }
    static async Task<PromotionCatalogView> Catalog(StateStore store,CatalogPromotionAdminReview r,CatalogPromotionSignedPublication? signed,CancellationToken ct)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using var client=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false,
            AutomaticDecompression=DecompressionMethods.None,ConnectTimeout=TimeSpan.FromSeconds(5),MaxResponseHeadersLength=16})
            {BaseAddress=new Uri($"http://127.0.0.1:{store.Installation.Port}"),Timeout=Timeout.InfiniteTimeSpan};
        string route="/api/media/candidate-promotion/"+r.History.Selection.CopyId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var query=new HttpRequestMessage(signed is null?HttpMethod.Get:HttpMethod.Post,signed is null?route:route+"/complete");
        if(signed is not null)query.Content=new StringContent(ExecutionContract.Serialize(signed),Encoding.UTF8,"application/json");
        using var result=await client.SendAsync(query,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
        Require(result.StatusCode==HttpStatusCode.OK&&result.Content.Headers.ContentType?.MediaType=="application/json"&&
            !(result.Content.Headers.ContentLength>MaximumView)&&result.Content.Headers.ContentEncoding.Count==0,"current exact catalog response refused; no retry");
        using var stream=await result.Content.ReadAsStreamAsync(deadline.Token);var bytes=new byte[MaximumView+1];int used=0;
        while(used<bytes.Length){int n=await stream.ReadAsync(bytes.AsMemory(used),deadline.Token);if(n==0)break;used+=n;}
        Require(used>0&&used<=MaximumView,"bounded exact approval or import response required");
        return JsonSerializer.Deserialize<PromotionCatalogView>(bytes.AsSpan(0,used),Strict)??throw new InvalidDataException("Missing exact catalog response.");
    }

    // Held physical namespace checks before any provisioning or publication.
    // Existing native publisher separately pins and verifies all source bytes.
    sealed class LocalPins:IDisposable
    {
        readonly List<IDisposable> holds=[];
        internal PromotionDirectory Receipts{get;}
        internal PromotionDirectory Source{get;}
        internal PromotionDirectory Stage{get;}
        internal PromotionDirectory Library{get;}
        internal PromotionDirectory Journal{get;}
        PromotionDirectory HoldDirectory(string p)
        {var d=new PromotionDirectory(p);holds.Add(d);return d;}
        FileStream HoldFile(string p,string digest)
        {var f=ManagedCandidateAppPlanContract.OpenVerifiedFile(p,digest);holds.Add(f);return f;}
        internal LocalPins(StateStore store,CatalogPromotionAdminReview r,bool publication=false)
        {
            try
            {
                var historical=ManagedCandidateAppPlanContract.ReadApproved(r.HistoricalPlanPath,r.History.ApprovedCandidatePlanSha256,r.History.AcceptedUtc);
                Require(ManagedCandidateAppPlanContract.IsFullTitle(historical)&&historical.CatalogSelectionSha256==r.History.SelectionSha256&&
                    historical.InvocationSha256==r.History.InvocationSha256&&historical.CommandSha256==r.Plan.CommandSha256&&
                    historical.Command.JobId==r.CopyPlan.JobId&&historical.Command.SourceReview.Review.Source==r.Plan.Original,
                    "exact accepted prior installed full-title plan differs");
                // Require the actual retained installed workspace, not a
                // separately supplied arbitrary worker executable or clone.
                var historicalPackage=Path.GetDirectoryName(Path.GetDirectoryName(historical.ManagerExecutable)!)!;
                var historicalRelease=Path.GetDirectoryName(historicalPackage)!;
                Require(Path.GetFileName(historicalPackage)=="recovery-workspace"&&GuidId(Path.GetFileName(historicalRelease))&&
                    Path.GetDirectoryName(historicalRelease)==Path.Combine(store.Home,"releases")&&
                    historical.ManagerExecutable==Path.Combine(historicalPackage,"manager","Library.Manager.exe")&&
                    historical.CompanionExecutable==Path.Combine(historicalPackage,"companion","Library.Companion.exe"),
                    "historical apphosts must belong to this retained installation");
                _=HoldFile(r.HistoricalPlanPath,r.History.ApprovedCandidatePlanSha256);
                var invocationFile=HoldFile(historical.InvocationPath,historical.InvocationBytesSha256);
                Require(invocationFile.Length is >0 and <=131072,"bounded exact historical invocation required");
                var bytes=new byte[checked((int)invocationFile.Length)];invocationFile.ReadExactly(bytes);
                var invocation=CatalogPromotionProvisionContract.Parse<NativeReceiptLocalInvocation>(bytes,131072);
                Require(ReviewedPpsCandidateContract.Digest(invocation.Command)==historical.CommandSha256&&
                    invocation.Configuration.Roots.Single(x=>x.Id=="source"&&x.Role=="source").Path==r.CopyPlan.SourceRoot&&
                    invocation.Configuration.Roots.Single(x=>x.Id=="stage"&&x.Role=="staging").Path==r.CopyPlan.StagedRoot,
                    "exact historical source/staging root mapping differs");
                Source=HoldDirectory(r.CopyPlan.SourceRoot);Stage=HoldDirectory(r.CopyPlan.StagedRoot);
                if(publication)
                {
                    Library=PromotionDirectory.ForPublicationDestination(r.CopyPlan.LibraryRoot,r.Plan.PromotionId);
                    holds.Add(Library);
                }
                else Library=HoldDirectory(r.CopyPlan.LibraryRoot);
                Library.RequireDirectoryIdentity(r.CopyPlan.LibraryDirectoryIdentitySha256!);
                Journal=HoldDirectory(r.CopyPlan.JournalRoot);Journal.RequireDirectoryIdentity(r.CopyPlan.JournalDirectoryIdentitySha256!);
                Receipts=HoldDirectory(r.ReceiptRoot);Receipts.RequireDirectoryIdentity(r.ReceiptDirectoryIdentitySha256!);
                var home=HoldDirectory(store.Home);var hp=HoldDirectory(Path.GetDirectoryName(r.HistoricalPlanPath)!);
                var tools=HoldDirectory(invocation.ToolsRoot);var package=HoldDirectory(historicalPackage);
                var roots=new[]{Source,Stage,Library,Journal,Receipts};
                for(int i=0;i<roots.Length;i++)for(int j=0;j<i;j++)Require(!Overlaps(roots[i].Physical,roots[j].Physical),"physical publication roots overlap");
                foreach(var writable in new[]{Library,Journal,Receipts})foreach(var protect in new[]{home,hp,tools,package})
                    Require(!Overlaps(writable.Physical,protect.Physical),"publication roots overlap installed history/tools");
            }
            catch{Dispose();throw;}
        }
        public void Dispose(){for(int i=holds.Count-1;i>=0;i--)holds[i].Dispose();}
    }

    internal static async Task<CatalogPromotionProvisionAuthority> ProvisionAsync(StateStore store,CatalogPromotionAdminReview r,
        string approvedReviewSha,CancellationToken ct=default)
    {
        Require(OperatingSystem.IsWindows()&&Environment.Is64BitProcess,"trusted local Windows x64 administrator only");
        ValidateReview(r,approvedReviewSha,DateTimeOffset.UtcNow);
        CatalogPromotionPathBudget.ValidateFreshCopy(r.CopyPlan.LibraryRoot,r.CopyPlan.JournalRoot);
        CatalogPromotionPathBudget.ValidateFreshReceipt(r.ReceiptRoot);
        using var pins=new LocalPins(store,r);
        Require(pins.Receipts.Names().Length==0&&pins.Journal.Names().Length==0,"fresh independent receipt and journal directories required");
        pins.Library.RequireAbsent(r.Plan.Destination);pins.Library.RequireAbsent(r.Plan.Destination+".partial");
        WindowsCandidatePromotionCopy.RequireSpace(pins.Library.AvailableFreeBytes(),r.Plan.Staged.Observation.Bytes);
        var (release,owned)=Current(store);
        var request=Request(store.Installation,release,owned,r);
        CatalogPromotionProvisionContract.ValidateRequest(request,store.Installation.Id,release.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId,DateTimeOffset.UtcNow);
        var raw=await DockerPromotionProvisioner.Execute(owned,request,ct);
        var authority=CatalogPromotionProvisionContract.Parse<CatalogPromotionProvisionAuthority>(raw,8192);
        CatalogPromotionProvisionContract.ValidateAuthority(request,authority);StillCurrent(store,release,owned);
        Require(DateTimeOffset.UtcNow<r.Plan.ExpiresUtc,"provision completed after approved deadline");
        return authority; // No approval, publication or import.
    }
    static void AssertUnstarted(LocalPins pins,CatalogPromotionAdminReview r)
    {
        pins.Library.RequireDirectoryIdentity(r.CopyPlan.LibraryDirectoryIdentitySha256!);
        pins.Journal.RequireDirectoryIdentity(r.CopyPlan.JournalDirectoryIdentitySha256!);
        pins.Receipts.RequireDirectoryIdentity(r.ReceiptDirectoryIdentitySha256!);
        pins.Library.RequireAbsent(r.Plan.Destination);pins.Library.RequireAbsent(r.Plan.Destination+".partial");
        Require(pins.Journal.Names().Length==0&&pins.Receipts.Names().Length==0,
            "native journal or signed receipt already exists; hold for independent review");
    }
    // Host wall-clock consistency is checked against a monotonic stopwatch
    // across pinned readback, exact admin dispatch and response. This check
    // never grants a new deadline or a future local observation.
    internal static void RequireHostInterval(DateTimeOffset start,DateTimeOffset end,TimeSpan elapsed,DateTimeOffset expiry,bool active)
    {
        Require(CatalogPromotionCrossHostClock.HostInterval(start,end,elapsed)&&(!active||end<expiry),
            "local clock changed during exact physical readback or approval expired");
    }
    static async Task<CatalogPromotionLocalAdmissionEvidence> AdmitUnstartedAsync(StateStore store,Release release,VerifiedPromotionCatalogContainer owned,
        LocalPins pins,CatalogPromotionAdminReview r,CatalogPromotionProvisionRequest provision,CatalogPromotionProvisionAuthority authority,string action,
        Action<CatalogPromotionLocalAdmissionEvidence> retain,CancellationToken ct)
    {
        var readbackStarted=DateTimeOffset.UtcNow;var elapsed=Stopwatch.StartNew();
        bool starting=action==CatalogPromotionNativeAdmissionContract.Start;
        AssertUnstarted(pins,r);
        using var original=pins.Source.Read(r.Plan.Original.RelativePath);using var staged=pins.Stage.Read(r.Plan.Staged.RelativePath);
        await WindowsCandidatePromotionCopy.VerifyPinned(pins.Source,r.Plan.Original,original,ct);
        await WindowsCandidatePromotionCopy.VerifyPinned(pins.Stage,r.Plan.Staged,staged,ct);
        AssertUnstarted(pins,r);
        if(action==CatalogPromotionNativeAdmissionContract.Start)WindowsCandidatePromotionCopy.RequireSpace(pins.Library.AvailableFreeBytes(),r.Plan.Staged.Observation.Bytes);
        StillCurrent(store,release,owned);ct.ThrowIfCancellationRequested();
        var request=new CatalogPromotionNativeAdmissionRequest(CatalogPromotionNativeAdmissionContract.Version,CatalogPromotionNativeAdmissionContract.Scope,
            action,r.Plan.PromotionId,authority,LocalEvidence(r),r.Plan.LibraryDirectoryIdentitySha256!,r.Plan.Original,r.Plan.Staged,DateTimeOffset.UtcNow,
            OriginalVerified:true,StagedVerified:true,DestinationAbsent:true,PartialAbsent:true,JournalEmpty:true,ReceiptEmpty:true);
        var localNow=DateTimeOffset.UtcNow;
        RequireHostInterval(readbackStarted,localNow,elapsed.Elapsed,r.Plan.ExpiresUtc,starting);
        Require(request.ObservedUtc<=localNow,"local preflight observation cannot be in the future");
        CatalogPromotionNativeAdmissionContract.ValidateRequest(request,provision,authority,localNow,ordinaryCrossClock:true);
        var receipt=await DockerPromotionProvisioner.AdmitAsync(owned,request,ct);
        CatalogPromotionNativeAdmissionContract.ValidateReceipt(request,receipt,ordinaryCrossClock:true);
        var evidence=new CatalogPromotionLocalAdmissionEvidence(request,receipt);
        // The catalog marker is already durable. Preserve the exact typed
        // local evidence even if a late cancellation or pin/current check
        // fails. A failed retain must never be interpreted as no marker.
        retain(evidence);
        StillCurrent(store,release,owned);AssertUnstarted(pins,r);
        localNow=DateTimeOffset.UtcNow;
        RequireHostInterval(readbackStarted,localNow,elapsed.Elapsed,r.Plan.ExpiresUtc,starting);
        Require(CatalogPromotionCrossHostClock.Ordered(receipt.AcceptedUtc,localNow)&&
            (!starting||receipt.AcceptedUtc<r.Plan.ExpiresUtc),"actual guest admission timestamp or deadline differs");
        return evidence;
    }
    internal static async Task<CatalogPromotionLocalAdmissionEvidence> CancelBeforeStartAsync(StateStore store,CatalogPromotionAdminReview r,
        string approvedReviewSha,CatalogPromotionProvisionAuthority authority,string approvedAuthoritySha,
        Action<CatalogPromotionLocalAdmissionEvidence> retain,CancellationToken ct=default)
    {
        Require(OperatingSystem.IsWindows()&&Environment.Is64BitProcess,"trusted local Windows x64 administrator only");
        ArgumentNullException.ThrowIfNull(retain);
        ValidateReview(r,approvedReviewSha,DateTimeOffset.UtcNow,false);using var pins=new LocalPins(store,r);
        var (release,owned)=Current(store);var provision=Request(store.Installation,release,owned,r);
        ValidateAuthority(provision,authority,approvedAuthoritySha);
        var before=await Catalog(store,r,null,ct);MatchPlanView(before,r,authority.ReviewAccessRequestSha256);
        Require(before.Revision==1&&(before.Status is "approved" or "expired" or "review-required")&&before.NativeAdmissionState is null&&
            before.NativeAdmissionReceiptSha256 is null&&before.OutputAssetId is null&&before.OutputCopyId is null,
            "existing native start, cancellation or publication is not eligible for no-start release");
        var evidence=await AdmitUnstartedAsync(store,release,owned,pins,r,provision,authority,CatalogPromotionNativeAdmissionContract.Cancel,retain,ct);
        var after=await Catalog(store,r,null,ct);MatchCancellationView(after,r,authority.ReviewAccessRequestSha256,D(evidence.Receipt));
        StillCurrent(store,release,owned);AssertUnstarted(pins,r);
        return evidence;
    }
    internal static async Task<CatalogPromotionAdminReceipt> PublishAsync(StateStore store,CatalogPromotionAdminReview r,
        string approvedReviewSha,CatalogPromotionProvisionAuthority authority,string approvedAuthoritySha,ECDsa localPublisher,
        Action<CatalogPromotionLocalAdmissionEvidence> retain,CancellationToken ct=default)
    {
        Require(OperatingSystem.IsWindows()&&Environment.Is64BitProcess,"trusted local Windows x64 administrator only");
        ArgumentNullException.ThrowIfNull(retain);
        ValidateReview(r,approvedReviewSha,DateTimeOffset.UtcNow);
        CatalogPromotionPathBudget.ValidateFreshCopy(r.CopyPlan.LibraryRoot,r.CopyPlan.JournalRoot);
        CatalogPromotionPathBudget.ValidateFreshReceipt(r.ReceiptRoot);
        using var pins=new LocalPins(store,r,publication:true);
        var (release,owned)=Current(store);var provision=Request(store.Installation,release,owned,r);ValidateAuthority(provision,authority,approvedAuthoritySha);
        Require(Convert.ToBase64String(localPublisher.ExportSubjectPublicKeyInfo())==r.PublisherPublicKeySpki,"local private publisher differs from independently reviewed public identity");
        Require(pins.Receipts.Names().Length==0,"fresh receipt directory required; no automatic retry");
        MatchView(await Catalog(store,r,null,ct),r,false,authority.ReviewAccessRequestSha256);StillCurrent(store,release,owned);
        var admission=await AdmitUnstartedAsync(store,release,owned,pins,r,provision,authority,CatalogPromotionNativeAdmissionContract.Start,retain,ct);
        MatchView(await Catalog(store,r,null,ct),r,false,authority.ReviewAccessRequestSha256,D(admission.Receipt));
        StillCurrent(store,release,owned);AssertUnstarted(pins,r);ct.ThrowIfCancellationRequested();
        Require(DateTimeOffset.UtcNow<r.Plan.ExpiresUtc,"local native start approval expired");
        // Only the exact durable start marker and active generation unlock
        // local publication. All uncertain outcomes after the marker remain
        // held; neither this path nor cancellation retries it.
        var native=WindowsCandidatePromotionPublisher.Run(r.History,r.HistorySha256,r.Plan,r.PlanSha256,r.CopyPlan.Native(),
            r.CopyPlanSha256,r.HistoricalPlanPath,r.PublisherPublicKeySpki,localPublisher,ct);
        var receipt=new CatalogPromotionAdminReceipt(1,approvedReviewSha,approvedAuthoritySha,native.NativeEvidence,native.Receipt,admission.Request,admission.Receipt);
        byte[] raw=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(receipt));
        Require(raw.Length<=MaximumReceipt,"bounded exact signed publication receipt required");
        // Physical publication may already exist; never discard signed
        // evidence on a late cancellation or failed subsequent import.
        using var retained=pins.Receipts.Create(ReceiptFile,false);retained.Write(raw);retained.Flush(true);
        retained.Position=0;var readback=new byte[raw.Length];retained.ReadExactly(readback);
        Require(retained.ReadByte()==-1&&readback.AsSpan().SequenceEqual(raw),"retained signed publication evidence differs");
        pins.Receipts.AssertRegular(ReceiptFile,retained);
        // Only after preserving signed evidence perform late checks; failure
        // now means retained evidence requiring review, never a retry.
        pins.Library.RequireDirectoryIdentity(r.CopyPlan.LibraryDirectoryIdentitySha256!);
        pins.Journal.RequireDirectoryIdentity(r.CopyPlan.JournalDirectoryIdentitySha256!);
        return receipt; // Physical copy only; explicit separate import.
    }

    internal static void MatchReceipt(CatalogPromotionAdminReceipt receipt,CatalogPromotionAdminReview r,string reviewSha,string authoritySha,
        CatalogPromotionProvisionAuthority? expectedAuthority=null)
    {
        Require(receipt is not null&&receipt.Version==1&&receipt.ReviewSha256==reviewSha&&receipt.AuthoritySha256==authoritySha&&
            receipt.NativeEvidence is not null&&receipt.SignedPublication?.Publication is not null,"exact retained publication receipt required");
        var e=receipt.NativeEvidence;var p=receipt.SignedPublication.Publication;
        Require(e.Version==1&&e.PromotionId==r.Plan.PromotionId&&e.JobId==r.CopyPlan.JobId&&e.CatalogPromotionPlanSha256==r.PlanSha256&&
            e.CopyPlanSha256==r.CopyPlanSha256&&e.Source==r.Plan.Original&&e.Staged==r.Plan.Staged&&e.Final==p.Published&&
            D(e)==p.NativeCopyEvidenceSha256&&e.IntentSha256==p.IntentSha256&&e.VerifiedSha256==p.VerifiedSha256&&e.CompletedSha256==p.CompletedSha256&&
            e.LibraryDirectoryIdentitySha256==r.Plan.LibraryDirectoryIdentitySha256&&p.LibraryDirectoryIdentitySha256==r.Plan.LibraryDirectoryIdentitySha256&&
            e.JournalDirectoryIdentitySha256==r.CopyPlan.JournalDirectoryIdentitySha256&&
            e.IndependentFinalReadback&&e.OriginalRetained&&e.StagedRetained&&!e.ArchiveEligible&&!e.Executable,
            "retained native copy evidence differs from signed publication");
        CatalogCandidatePromotionContract.VerifyPublication(receipt.SignedPublication,r.Plan,r.PlanSha256,r.PublisherPublicKeySpki,p.VerifiedUtc);
        if(r.Plan.LibraryDirectoryIdentitySha256 is not null)
        {
            var admission=receipt.NativeAdmissionRequest;var admissionReceipt=receipt.NativeAdmission;
            Require(admission is not null&&admissionReceipt is not null&&admission.Action==CatalogPromotionNativeAdmissionContract.Start&&
                admission.PromotionId==r.Plan.PromotionId&&D(admission.Authority)==authoritySha&&admission.Authority.PlanSha256==r.PlanSha256&&
                (expectedAuthority is null||admission.Authority==expectedAuthority)&&admission.LocalEvidence==LocalEvidence(r)&&
                admission.LibraryDirectoryIdentitySha256==r.Plan.LibraryDirectoryIdentitySha256&&admission.Original==r.Plan.Original&&admission.Staged==r.Plan.Staged&&
                admission.ObservedUtc>=r.Plan.IssuedUtc&&admission.ObservedUtc<r.Plan.ExpiresUtc&&
                CatalogPromotionCrossHostClock.Ordered(admission.Authority.ProvisionedUtc,admission.ObservedUtc)&&
                admissionReceipt.AcceptedUtc>=admission.Authority.ProvisionedUtc&&admissionReceipt.AcceptedUtc<r.Plan.ExpiresUtc&&p.VerifiedUtc>=admission.ObservedUtc&&
                CatalogPromotionCrossHostClock.Ordered(admissionReceipt.AcceptedUtc,p.VerifiedUtc),
                "retained signed result lacks exact prior durable native-start admission");
            CatalogPromotionNativeAdmissionContract.ValidateReceipt(admission,admissionReceipt,ordinaryCrossClock:true);
        }
        else Require(receipt.NativeAdmissionRequest is null&&receipt.NativeAdmission is null,"legacy generated receipt cannot carry ordinary admission");
    }
    internal static async Task<PromotionCatalogView> ImportAsync(StateStore store,CatalogPromotionAdminReview r,string approvedReviewSha,
        CatalogPromotionProvisionAuthority authority,string approvedAuthoritySha,string approvedReceiptSha,CancellationToken ct=default)
    {
        Require(OperatingSystem.IsWindows()&&Environment.Is64BitProcess,"trusted local Windows x64 administrator only");
        ValidateReview(r,approvedReviewSha,DateTimeOffset.UtcNow,false);using var pins=new LocalPins(store,r);
        var (release,owned)=Current(store);var provision=Request(store.Installation,release,owned,r);ValidateAuthority(provision,authority,approvedAuthoritySha);
        Require(pins.Receipts.Names().SequenceEqual(new[]{ReceiptFile}),"exact retained signed publication evidence required");
        using var retained=pins.Receipts.Read(ReceiptFile);Require(retained.Length is >0 and <=MaximumReceipt,"bounded retained receipt");
        var bytes=new byte[checked((int)retained.Length)];retained.ReadExactly(bytes);
        Require(Convert.ToHexStringLower(SHA256.HashData(bytes))==approvedReceiptSha,"separately approved exact receipt digest required");
        var receipt=CatalogPromotionProvisionContract.Parse<CatalogPromotionAdminReceipt>(bytes,MaximumReceipt);
        MatchReceipt(receipt,r,approvedReviewSha,approvedAuthoritySha,authority);
        CatalogPromotionNativeAdmissionContract.ValidateRequest(receipt.NativeAdmissionRequest!,provision,authority,receipt.NativeAdmission!.AcceptedUtc,ordinaryCrossClock:true);
        string admissionSha=D(receipt.NativeAdmission);
        var before=await Catalog(store,r,null,ct);bool replay=before.Status=="completed";MatchView(before,r,replay,authority.ReviewAccessRequestSha256,admissionSha);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        if(!replay){var remaining=r.Plan.ExpiresUtc-DateTimeOffset.UtcNow;Require(remaining>TimeSpan.Zero,"actual import approval expired");deadline.CancelAfter(remaining);}
        else deadline.CancelAfter(TimeSpan.FromHours(12));
        var token=deadline.Token;
        var readbackStarted=DateTimeOffset.UtcNow;var elapsed=Stopwatch.StartNew();
        // Retain exact deny-write/delete handles for original, stage and
        // physical final throughout readback and final catalog import CAS.
        var journalNames=new[]{"promotion-intent.json","promotion-verified.json","promotion-completed.json"};
        Require(pins.Journal.Names().ToHashSet(StringComparer.Ordinal).SetEquals(journalNames),"exact completed native copy journal required");
        using var intent=pins.Journal.Read(journalNames[0]);using var verified=pins.Journal.Read(journalNames[1]);
        using var finished=pins.Journal.Read(journalNames[2]);
        var evidence=receipt.NativeEvidence;
        void CheckJournal(FileStream file,string name,string expected)
        {
            Require(file.Length is >0 and <=131072&&Convert.ToHexStringLower(SHA256.HashData(file))==expected,"retained exact native publication journal changed");
            pins.Journal.AssertRegular(name,file);
        }
        CheckJournal(intent,journalNames[0],evidence.IntentSha256);CheckJournal(verified,journalNames[1],evidence.VerifiedSha256);
        CheckJournal(finished,journalNames[2],evidence.CompletedSha256);
        using var source=pins.Source.Read(r.Plan.Original.RelativePath);using var stage=pins.Stage.Read(r.Plan.Staged.RelativePath);
        pins.Library.RequireDirectoryIdentity(r.CopyPlan.LibraryDirectoryIdentitySha256!);
        using var published=pins.Library.Read(receipt.SignedPublication.Publication.Published.RelativePath);
        await WindowsCandidatePromotionCopy.VerifyPinned(pins.Source,r.Plan.Original,source,token);
        await WindowsCandidatePromotionCopy.VerifyPinned(pins.Stage,r.Plan.Staged,stage,token);
        await WindowsCandidatePromotionCopy.VerifyPinned(pins.Library,receipt.SignedPublication.Publication.Published,published,token);
        pins.Library.RequireDirectoryIdentity(r.CopyPlan.LibraryDirectoryIdentitySha256!);
        StillCurrent(store,release,owned);token.ThrowIfCancellationRequested();
        var localNow=DateTimeOffset.UtcNow;
        RequireHostInterval(readbackStarted,localNow,elapsed.Elapsed,r.Plan.ExpiresUtc,!replay);
        PromotionCatalogView completed;
        if(replay)
            completed=await Catalog(store,r,receipt.SignedPublication,token); // historical exact replay, never new registration
        else
        {
            var request=new CatalogPromotionCompletionRequest(CatalogPromotionCompletionContract.Version,CatalogPromotionCompletionContract.Scope,
                r.Plan.PromotionId,authority,LocalEvidence(r),admissionSha,approvedReceiptSha,receipt.SignedPublication,
                r.Plan.Original,r.Plan.Staged,receipt.SignedPublication.Publication.Published,r.CopyPlan.LibraryDirectoryIdentitySha256!,
                evidence.IntentSha256,evidence.VerifiedSha256,evidence.CompletedSha256,DateTimeOffset.UtcNow);
            localNow=DateTimeOffset.UtcNow;
            RequireHostInterval(readbackStarted,localNow,elapsed.Elapsed,r.Plan.ExpiresUtc,true);
            Require(request.ObservedUtc<=localNow,"local registration readback cannot be in the future");
            CatalogPromotionCompletionContract.Validate(request,r.Plan,authority,LocalEvidence(r),receipt.NativeAdmission!,localNow,ordinaryCrossClock:true);
            byte[] raw=await DockerPromotionProvisioner.CompleteAsync(owned,request,token);
            completed=JsonSerializer.Deserialize<PromotionCatalogView>(raw,Strict)??throw new InvalidDataException("Missing trusted completion result.");
        }
        MatchView(completed,r,true,authority.ReviewAccessRequestSha256,admissionSha);
        StillCurrent(store,release,owned);
        RequireHostInterval(readbackStarted,DateTimeOffset.UtcNow,elapsed.Elapsed,r.Plan.ExpiresUtc,!replay);
        if(replay)Require(completed.OutputAssetId==before.OutputAssetId&&completed.OutputCopyId==before.OutputCopyId,"historical accepted receipt replay changed output identity");
        return completed;
    }
}
