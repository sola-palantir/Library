using System.Text;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;
using Microsoft.EntityFrameworkCore;

namespace Library.Api;

// Explicit local administrative configuration only. No HTTP endpoint creates,
// replaces, imports, discovers or pairs this authority or publisher key.
public sealed record CatalogPromotionProvisioning(CatalogPromotionHistory History,string HistorySha256,
    CatalogPromotionPlan Plan,string PlanSha256,string PublisherPublicKeySpki,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]CatalogPromotionDestinationBinding? DestinationBinding=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]string? ReviewAccessRequestSha256=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]string? NativeAdmissionAuthoritySha256=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]CatalogPromotionLocalEvidenceBinding? LocalEvidence=null)
{
    // Internal protected ordinary record only; not a caller-configurable
    // authority or a browser field. Both timestamps are from the Docker host.
    internal DateTimeOffset? NativeProvisionedUtc { get; init; }
}
public sealed record CatalogPromotionApprovalRequest([property:JsonRequired]string PlanSha256,[property:JsonRequired]int ExpectedRevision);
public sealed record CatalogPromotionStagedView(string RelativePath,long Bytes,string Sha256);
public sealed record CatalogPromotionDestinationView(string RootId,string RelativePath,string Role="library");
public sealed record CatalogPromotionView(string PromotionId,long SourceCopyId,long SourceAssetId,string PlanSha256,
    string SelectionSha256,string CandidateReceiptSha256,int Revision,string Status,string SourceName,
    CatalogPromotionStagedView Staged,CatalogPromotionDestinationView Destination,DateTimeOffset IssuedUtc,DateTimeOffset ExpiresUtc,
    bool ApprovalAllowed,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]long? OutputAssetId=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]long? OutputCopyId=null,
    bool PreserveOriginal=true,bool PreserveStaged=true,bool ArchiveEligible=false,bool Executable=false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]string? ReviewAccessRequestSha256=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]string? NativeAdmissionState=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]string? NativeAdmissionReceiptSha256=null);

public sealed class CatalogPromotionService
{
    readonly LibraryOptions options;
    readonly IDbContextFactory<Catalog> factory;
    readonly ReadOnlyReview review;
    readonly CatalogPromotionProvisioning? configured;
    readonly OrdinaryCatalogPromotion ordinary;
    readonly Func<DateTimeOffset> clock;
    readonly SemaphoreSlim gate=new(1,1);
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json){PropertyNameCaseInsensitive=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=64};
    static string D<T>(T value)=>CatalogCandidatePromotionContract.Digest(value);
    static void Require([DoesNotReturnIf(false)]bool ok,string reason){if(!ok)throw new InvalidDataException("Catalog candidate promotion refused: "+reason+".");}
    public CatalogPromotionService(LibraryOptions options,IDbContextFactory<Catalog> factory,ReadOnlyReview review)
        :this(options,factory,review,()=>DateTimeOffset.UtcNow,allowConfiguredFixture:false){}
    internal CatalogPromotionService(LibraryOptions options,IDbContextFactory<Catalog> factory,ReadOnlyReview review,Func<DateTimeOffset> clock,OrdinaryCatalogPromotion? ordinary=null,bool allowConfiguredFixture=true)
    {
        this.ordinary=ordinary??new(options);
        this.options=options;this.factory=factory;this.review=review;this.clock=clock;
        // Static configured promotion is restricted to the internal generated
        // standalone harness. The public DI constructor never accepts it.
        // Actual ordinary scope derives only the protected v2 record.
        configured=allowConfiguredFixture&&options.CatalogPromotion is {DestinationBinding:null,ReviewAccessRequestSha256:null,NativeAdmissionAuthoritySha256:null,LocalEvidence:null} admin&&options.ExecutionBackend==ExecutionMode.Windows&&
            !options.CandidateQueueFixture&&!options.CandidateFullTitleScope&&!options.CandidateRecoveryScope?
            JsonSerializer.Deserialize<CatalogPromotionProvisioning>(ExecutionContract.Serialize(admin),Strict):null;
    }
    CatalogPromotionProvisioning? Provision(long copyId)=>copyId<=0?null:
        configured is not null?(configured.History?.Selection?.CopyId==copyId?configured:null):
        options.CatalogPromotion is null?ordinary.Read(copyId):null;
    internal bool Applies(long copyId)=>Provision(copyId) is not null;
    CatalogPromotionProvisioning Exact(long copyId)
    {
        var p=Provision(copyId);
        Require(p is not null,"no admin-provisioned exact source promotion");
        Require(p.Plan is not null&&p.History is not null&&D(p.Plan)==p.PlanSha256,"independently reviewed exact promotion plan digest required");
        // Historical validation is intentional here; later claim/import
        // separately enforce active authority. Accepted receipt replay does
        // not renew expired plan authority or create a new mutation.
        CatalogCandidatePromotionContract.ValidatePlan(p.Plan,p.History,p.HistorySha256,p.PublisherPublicKeySpki,p.Plan.IssuedUtc);
        Require(p.History.Selection.CopyId==copyId,"promotion does not belong to selected catalog copy");
        if(p.DestinationBinding is {} binding)
        {
            CatalogPromotionProvisionContract.ValidateDestination(binding,p.Plan,p.PlanSha256);
            Require(p.ReviewAccessRequestSha256 is {Length:64}&&p.ReviewAccessRequestSha256.All(char.IsAsciiHexDigitLower)&&
                p.ReviewAccessRequestSha256.Any(c=>c!='0')&&p.NativeAdmissionAuthoritySha256 is {Length:64}&&
                p.NativeAdmissionAuthoritySha256.All(char.IsAsciiHexDigitLower)&&p.NativeAdmissionAuthoritySha256.Any(c=>c!='0'),"protected exact review authorization generation or provision authority missing");
            CatalogPromotionNativeAdmissionContract.ValidateLocalEvidence(p.LocalEvidence!,p.Plan);
            Require(p.NativeProvisionedUtc is {} provisioned&&provisioned.Offset==TimeSpan.Zero&&provisioned>=p.Plan.IssuedUtc&&provisioned<p.Plan.ExpiresUtc,
                "exact protected ordinary provision timestamp required");
        }
        else Require(p.ReviewAccessRequestSha256 is null&&p.NativeAdmissionAuthoritySha256 is null&&p.LocalEvidence is null&&p.NativeProvisionedUtc is null,"legacy generated fixture may not borrow ordinary review authority");
        return p;
    }
    void AssertActiveGeneration(CatalogPromotionProvisioning p)
    {
        if(p.DestinationBinding is not null)
            Require(review.ActiveInstalledRequestSha256==p.ReviewAccessRequestSha256&&p.NativeProvisionedUtc is {} provisioned&&clock()>=provisioned,
                "exact active installed review authorization generation or provision clock changed");
    }
    // The normal global mutation boundary serializes connection revoke and
    // promotion transactions. At commit additionally hold the exact review
    // generation gate, so an observed revoke/renew cannot cross a new CAS.
    async Task CommitActive(CatalogPromotionProvisioning p,Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx,DateTimeOffset recordedUtc,CancellationToken ct,Action? assertAdministrativePeer=null)
    {
        Require(!Deployment.Paused(options),"catalog paused before promotion commit");
        if(p.DestinationBinding is null){await tx.CommitAsync(ct);return;}
        await review.WithActiveInstalledRequestSha256(p.ReviewAccessRequestSha256!,()=>{
            ct.ThrowIfCancellationRequested();assertAdministrativePeer?.Invoke();ct.ThrowIfCancellationRequested();
            var commitUtc=clock();
            Require(commitUtc>=recordedUtc&&Active(p.Plan,commitUtc)&&!Deployment.Paused(options),
                "promotion expired, same-host clock regressed, or catalog paused before commit");
            tx.Commit();return true;
        },ct);
    }
    async Task AssertRoot(Catalog db,CatalogPromotionProvisioning p,CancellationToken ct)
    {
        Require(options.ExecutionBackend==ExecutionMode.Windows&&!options.CandidateQueueFixture,"ordinary Windows-worker catalog only");
        var roots=options.Roots.Where(x=>string.Equals(x.Id,p.Plan.LibraryRootId,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(p.DestinationBinding is not {} binding)
        {
            // The explicit standalone/generated configuration path retains
            // its existing configured-root gate. It cannot supply a binding.
            Require(roots.Length==1&&roots[0].Id==p.Plan.LibraryRootId&&roots[0].Role=="library"&&
                CatalogCandidatePromotionContract.LibraryRootMapping(roots[0].Id,roots[0].WindowsPath)==p.Plan.LibraryRootMappingSha256,
                "exact configured library role/root mapping differs");
            return;
        }
        CatalogPromotionProvisionContract.ValidateDestination(binding,p.Plan,p.PlanSha256);
        Require(OrdinaryCatalogPromotion.CompatibleRoots(binding,options.Roots.Select(x=>(x.Id,x.Role,x.WindowsPath))),
            "configured root conflicts with reviewed ordinary destination");
        // Only the immutable ledger may establish an existing unconfigured
        // ordinary root ID. Detect a changed mapping without enumerating
        // all historical plans or minting a general storage root.
        var previous=await db.Database.SqlQuery<string>($"SELECT DISTINCT CASE WHEN json_valid(PlanJson) THEN COALESCE(json_extract(PlanJson, '$.libraryRootMappingSha256'), '') ELSE '' END AS Value FROM CatalogPromotions WHERE LibraryRootId={binding.RootId} COLLATE NOCASE")
            .Take(2).ToArrayAsync(ct);
        Require(previous.All(x=>x==binding.MappingSha256),"historical library root mapping differs");
        var priorPhysical=await db.Database.SqlQuery<string>($"SELECT DISTINCT CASE WHEN json_valid(PlanJson) THEN COALESCE(json_extract(PlanJson, '$.libraryDirectoryIdentitySha256'), '') ELSE '' END AS Value FROM CatalogPromotions WHERE LibraryRootId={binding.RootId} COLLATE NOCASE")
            .Take(2).ToArrayAsync(ct);
        Require(priorPhysical.All(x=>x==binding.DirectoryIdentitySha256),"historical library directory physical identity differs");
        var aliases=await db.Database.SqlQuery<string>($"SELECT DISTINCT LibraryRootId AS Value FROM CatalogPromotions WHERE CASE WHEN json_valid(PlanJson) THEN json_extract(PlanJson, '$.libraryDirectoryIdentitySha256') ELSE NULL END={binding.DirectoryIdentitySha256}")
            .Take(2).ToArrayAsync(ct);
        Require(aliases.All(x=>x==binding.RootId),"historical physical library directory has a different logical root");
        string id=binding.RootId.ToUpperInvariant();
        if(roots.Length==0)
            Require(!await db.Copies.AnyAsync(x=>x.RootId.ToUpper()==id&&
                !db.CatalogPromotions.Any(y=>y.OutputCopyId==x.Id&&y.Status=="completed"&&y.LibraryRootId.ToUpper()==id),ct),
                "existing catalog root lacks an independently verified promotion mapping");
    }
    static CatalogCandidateSelectionVerifyRequest Selection(CatalogPromotionProvisioning p)=>new(ExecutionContract.Serialize(p.History.Selection),p.History.SelectionSha256);
    static bool Active(CatalogPromotionPlan p,DateTimeOffset now)=>p.IssuedUtc<=now&&now<p.ExpiresUtc;
    static DateTimeOffset Utc(DateTime value)=>new(DateTime.SpecifyKind(value,DateTimeKind.Utc));
    static CatalogPromotionView View(CatalogPromotionProvisioning p,CatalogPromotionRecord? row,string status,bool allowed,PromotionAdmissionEvidence? admission=null)=>new(
        p.Plan.PromotionId,p.History.Selection.CopyId,p.History.Selection.AssetId,p.PlanSha256,p.Plan.SelectionSha256,p.Plan.CandidateReceiptSha256,
        row?.Revision??0,status,p.History.Selection.RelativePath,new(p.Plan.Staged.RelativePath,p.Plan.Staged.Observation.Bytes,p.Plan.Staged.Sha256),
        new(p.Plan.LibraryRootId,p.Plan.Destination),p.Plan.IssuedUtc,p.Plan.ExpiresUtc,allowed,row?.OutputAssetId,row?.OutputCopyId,ReviewAccessRequestSha256:p.ReviewAccessRequestSha256,NativeAdmissionState:admission?.Receipt.Action,
        NativeAdmissionReceiptSha256:admission is null?null:D(admission.Receipt));
    static CatalogPromotionRecord Fresh(CatalogPromotionProvisioning p,DateTimeOffset now)=>new(){PromotionId=p.Plan.PromotionId,
        SourceAssetId=p.History.Selection.AssetId,SourceCopyId=p.History.Selection.CopyId,HistorySha256=p.HistorySha256,PlanSha256=p.PlanSha256,
        CandidateReceiptSha256=p.Plan.CandidateReceiptSha256,LibraryRootId=p.Plan.LibraryRootId,Destination=p.Plan.Destination,
        HistoryJson=ExecutionContract.Serialize(p.History),PlanJson=ExecutionContract.Serialize(p.Plan),PublisherPublicKeySpki=p.PublisherPublicKeySpki,
        ProvisionAuthoritySha256=p.NativeAdmissionAuthoritySha256,ReviewAccessRequestSha256=p.ReviewAccessRequestSha256,
        LocalEvidenceSha256=p.LocalEvidence is null?null:D(p.LocalEvidence),ApprovedUtc=now.UtcDateTime};
    internal static void MatchRow(CatalogPromotionRecord row,CatalogPromotionProvisioning p)
    {
        var exact=Fresh(p,Utc(row.ApprovedUtc));
        Require(row.PromotionId==exact.PromotionId&&row.SourceAssetId==exact.SourceAssetId&&row.SourceCopyId==exact.SourceCopyId&&
            row.HistorySha256==exact.HistorySha256&&row.PlanSha256==exact.PlanSha256&&row.CandidateReceiptSha256==exact.CandidateReceiptSha256&&
            row.LibraryRootId==exact.LibraryRootId&&row.Destination==exact.Destination&&row.HistoryJson==exact.HistoryJson&&row.PlanJson==exact.PlanJson&&
            row.PublisherPublicKeySpki==exact.PublisherPublicKeySpki&&row.ProvisionAuthoritySha256==exact.ProvisionAuthoritySha256&&
            row.ReviewAccessRequestSha256==exact.ReviewAccessRequestSha256&&row.LocalEvidenceSha256==exact.LocalEvidenceSha256&&Active(p.Plan,Utc(row.ApprovedUtc))&&(p.NativeProvisionedUtc is null||Utc(row.ApprovedUtc)>=p.NativeProvisionedUtc.Value)&&
            (row.Status=="approved"&&row.Revision==1||row.Status is "completed" or "review-required"&&row.Revision==2),
            "durable promotion approval differs from independent provision");
    }
    static async Task<CatalogPromotionRecord?> Find(Catalog db,CatalogPromotionProvisioning p,CancellationToken ct)
    {
        var matches=await db.CatalogPromotions.Where(x=>x.PromotionId==p.Plan.PromotionId||x.SourceAssetId==p.History.Selection.AssetId||
            x.SourceCopyId==p.History.Selection.CopyId||x.CandidateReceiptSha256==p.Plan.CandidateReceiptSha256||x.HistorySha256==p.HistorySha256||
            x.LibraryRootId.ToUpper()==p.Plan.LibraryRootId.ToUpper()&&x.Destination.ToUpper()==p.Plan.Destination.ToUpper()).Take(2).ToArrayAsync(ct);
        Require(matches.Length<=1,"conflicting historical promotion reservation");
        var row=matches.SingleOrDefault();if(row is not null)MatchRow(row,p);return row;
    }
    static async Task AssertNoCollision(Catalog db,CatalogPromotionProvisioning p,WorkerSource? published,CancellationToken ct)
    {
        var root=p.Plan.LibraryRootId.ToUpperInvariant();var path=p.Plan.Destination.ToUpperInvariant();
        Require(!await db.Copies.AnyAsync(x=>x.RootId.ToUpper()==root&&x.RelativePath.ToUpper()==path,ct),"library destination is already cataloged");
        if(published is not null)
        {
            var id=published.Observation.Identity.ToUpperInvariant();
            Require(!await db.Copies.AnyAsync(x=>x.FileIdentity!=null&&x.FileIdentity.ToUpper()==id,ct),"published physical identity already cataloged");
        }
    }
    internal static async Task ValidateCompleted(Catalog db,CatalogPromotionRecord row,CatalogPromotionProvisioning p,PromotionAdmissionEvidence? admission,CancellationToken ct,bool? historicalOrdinary=null)
    {
        bool ordinary=historicalOrdinary??(p.DestinationBinding is not null);
        Require(row.Status=="completed"&&row.Revision==2&&row.AcceptedUtc is not null&&row.SignedPublicationJson is not null&&
            row.OutputAssetId is not null&&row.OutputCopyId is not null&&row.SignedPublicationSha256 is not null,
            "completed receipt history incomplete");
        var signed=JsonSerializer.Deserialize<CatalogPromotionSignedPublication>(row.SignedPublicationJson!,Strict)!;
        Require(signed is not null&&ExecutionContract.Serialize(signed)==row.SignedPublicationJson&&D(signed)==row.SignedPublicationSha256&&
            Utc(row.AcceptedUtc!.Value)>=Utc(row.ApprovedUtc)&&
            (ordinary?CatalogPromotionCrossHostClock.Ordered(Utc(row.ApprovedUtc),signed.Publication.VerifiedUtc):signed.Publication.VerifiedUtc>=Utc(row.ApprovedUtc)),
            "accepted publication history changed");
        CatalogCandidatePromotionContract.VerifyPublication(signed,p.Plan,p.PlanSha256,p.PublisherPublicKeySpki,Utc(row.AcceptedUtc!.Value),ordinaryCrossClock:ordinary);
        Require(!ordinary?admission is null:admission?.Receipt.Action==CatalogPromotionNativeAdmissionContract.Start&&
            Utc(row.AcceptedUtc!.Value)>=admission.Receipt.AcceptedUtc&&signed.Publication.VerifiedUtc>=admission.Request.ObservedUtc&&
            CatalogPromotionCrossHostClock.Ordered(admission.Receipt.AcceptedUtc,signed.Publication.VerifiedUtc),
            "accepted publication lacks exact historical native start admission");
        var lineage=await db.DerivedAssets.AsNoTracking().SingleOrDefaultAsync(x=>x.OutputAssetId==row.OutputAssetId,ct);
        Require(lineage is not null&&lineage.JobId==row.PromotionId&&lineage.Kind==CatalogPromotionLedger.Kind&&
            lineage.SourceAssetId==row.SourceAssetId&&lineage.SourceCopyId==row.SourceCopyId&&
            lineage.Evidence==Lineage(p,signed,row.OutputCopyId!.Value),"immutable imported candidate lineage differs");
        var published=signed.Publication.Published;
        var copy=await db.Copies.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==row.OutputCopyId,ct);
        var asset=await db.Assets.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==row.OutputAssetId,ct);
        Require(copy is not null&&asset is not null&&copy.AssetId==asset.Id&&asset.EditionId==p.History.Selection.EditionId&&
            copy.Role=="library"&&copy.State=="verified"&&copy.RootId==published.RootId&&copy.RelativePath==published.RelativePath&&
            copy.Bytes==published.Observation.Bytes&&copy.ModifiedTicks==published.Observation.Ticks&&copy.FileIdentity==published.Observation.Identity&&
            copy.Sha256==published.Sha256&&copy.DiscId is null&&asset.FileName==published.RelativePath&&asset.Bytes==published.Observation.Bytes&&asset.Sha256==published.Sha256,
            "historically imported catalog copy or asset differs from accepted publication");
        string audit=ExecutionContract.Serialize(new{row.PromotionId,row.PlanSha256,row.SignedPublicationSha256,assetId=asset.Id,copyId=copy.Id,
            preserveOriginal=true,preserveStaged=true,archiveEligible=false});
        Require(await db.History.AsNoTracking().CountAsync(x=>x.Action=="catalog-candidate-promotion-completed"&&x.Detail==audit,ct)==1,
            "exact accepted promotion audit missing or duplicated");
        var historicalRequests=await db.Database.SqlQuery<string>($"SELECT Detail AS Value FROM History WHERE Action={CatalogPromotionCompletionContract.AuditAction} AND CASE WHEN json_valid(Detail) THEN json_extract(Detail, '$.promotionId') ELSE NULL END={row.PromotionId}").Take(2).ToArrayAsync(ct);
        Require(historicalRequests.Length==(ordinary?1:0),"exact administrative completion history missing or duplicated");
        if(ordinary)
        {
            var historical=CatalogPromotionProvisionContract.Parse<CatalogPromotionCompletionRequest>(Encoding.UTF8.GetBytes(historicalRequests[0]),CatalogPromotionCompletionContract.MaximumRequestBytes);
            Require(historical.SignedPublication==signed,"administrative completion receipt differs from accepted publication");
            CatalogPromotionCompletionContract.Validate(historical,p.Plan,admission!.Request.Authority,p.LocalEvidence!,admission.Receipt,Utc(row.AcceptedUtc!.Value),ordinaryCrossClock:true);
        }
        Require(!await db.ProcessingLeases.AnyAsync(x=>x.SourceAssetId==row.SourceAssetId&&x.JobId==row.PromotionId,ct),"completed promotion still owns active lease");
    }
    static string Lineage(CatalogPromotionProvisioning p,CatalogPromotionSignedPublication signed,long outputCopyId)=>ExecutionContract.Serialize(new{
        algorithm=CatalogPromotionLedger.Kind,p.Plan.PromotionId,p.PlanSha256,p.HistorySha256,p.Plan.SelectionSha256,p.Plan.CandidateReceiptSha256,
        signedPublicationSha256=D(signed),signed.Publication.NativeCopyEvidenceSha256,outputCopyId,published=signed.Publication.Published,
        preserveOriginal=true,preserveStaged=true,archiveEligible=false,executable=false});
    public async Task<CatalogPromotionView> Preview(long copyId,CancellationToken ct=default)
    {
        var p=Exact(copyId);await gate.WaitAsync(ct);
        try
        {
            await using var db=await factory.CreateDbContextAsync(ct);var row=await Find(db,p,ct);
            var admission=await CatalogPromotionNativeAdmission.Read(db,p,row,ct);
            if(row?.Status=="completed"){await ValidateCompleted(db,row,p,admission,ct);return View(p,row,"completed",false,admission);}
            if(admission?.Receipt.Action==CatalogPromotionNativeAdmissionContract.Cancel)return View(p,row,CatalogPromotionNativeAdmissionContract.Cancel,false,admission);
            if(row?.Status=="review-required")return View(p,row,"review-required",false,admission);
            if(!Active(p.Plan,clock()))return View(p,row,"expired",false,admission);
            try
            {
                AssertActiveGeneration(p);await AssertRoot(db,p,ct);await review.VerifyCandidateSelection(Selection(p),ct);await AssertNoCollision(db,p,null,ct);AssertActiveGeneration(p);
                if(row is null)Require(!await db.ProcessingLeases.AnyAsync(x=>x.SourceAssetId==p.History.Selection.AssetId,ct),"source is reserved");
                else Require(await db.ProcessingLeases.AnyAsync(x=>x.SourceAssetId==row.SourceAssetId&&x.JobId==row.PromotionId,ct),"approved source lease missing");
            }
            catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException){return View(p,row,"review-required",false,admission);}
            return View(p,row,row is null?"review":"approved",row is null,admission);
        }
        finally{gate.Release();}
    }
    public async Task<CatalogPromotionView> Approve(long copyId,CatalogPromotionApprovalRequest approval,CancellationToken ct=default)
    {
        var p=Exact(copyId);Require(approval is not null&&approval.PlanSha256==p.PlanSha256&&approval.ExpectedRevision==0,"exact explicit current promotion approval required");
        await gate.WaitAsync(ct);
        try
        {
            var now=clock();CatalogCandidatePromotionContract.ValidatePlan(p.Plan,p.History,p.HistorySha256,p.PublisherPublicKeySpki,now);AssertActiveGeneration(p);
            await using var db=await factory.CreateDbContextAsync(ct);await using var tx=await db.Database.BeginTransactionAsync(ct);
            Require(await Find(db,p,ct) is null,"promotion approval already consumed");
            await AssertRoot(db,p,ct);
            await review.VerifyCandidateSelectionInTransaction(db,Selection(p),ct);await AssertNoCollision(db,p,null,ct);
            Require(!await db.ProcessingLeases.AnyAsync(x=>x.SourceAssetId==p.History.Selection.AssetId,ct),"source already reserved");
            now=clock();Require(Active(p.Plan,now)&&!Deployment.Paused(options)&&(p.NativeProvisionedUtc is null||now>=p.NativeProvisionedUtc.Value),
                "promotion approval expired, clock regressed, or catalog paused before reservation");AssertActiveGeneration(p);
            var row=Fresh(p,now);db.CatalogPromotions.Add(row);db.ProcessingLeases.Add(new(){SourceAssetId=row.SourceAssetId,JobId=row.PromotionId});
            db.Audit("catalog-candidate-promotion-approved",ExecutionContract.Serialize(new{row.PromotionId,row.PlanSha256,row.SourceAssetId,row.SourceCopyId}));
            await db.SaveChangesAsync(ct);var beforeCommit=clock();Require(Active(p.Plan,beforeCommit)&&beforeCommit>=now,"promotion expired or clock regressed before approval commit");
            await CommitActive(p,tx,now,ct);return View(p,row,"approved",false);
        }
        finally{gate.Release();}
    }
    public Task<CatalogPromotionView> Complete(long copyId,CatalogPromotionSignedPublication signed,CancellationToken ct=default)
        =>CompleteCore(copyId,signed,null,ct);
    internal Task<CatalogPromotionView> CompleteAdmin(CatalogPromotionCompletionRequest request,CancellationToken ct,Action? assertAdministrativePeer=null)
    {
        Require(request?.Authority is not null&&request.SignedPublication is not null,"exact trusted administrative completion request required");
        return CompleteCore(request.Authority.SourceCopyId,request.SignedPublication,request,ct,assertAdministrativePeer);
    }
    async Task<CatalogPromotionView> CompleteCore(long copyId,CatalogPromotionSignedPublication signed,CatalogPromotionCompletionRequest? admin,CancellationToken ct,Action? assertAdministrativePeer=null)
    {
        var p=Exact(copyId);ArgumentNullException.ThrowIfNull(signed);await gate.WaitAsync(ct);
        try
        {
            await using var db=await factory.CreateDbContextAsync(ct);await using var tx=await db.Database.BeginTransactionAsync(ct);
            var row=await Find(db,p,ct)??throw new InvalidDataException("Durable exact approval missing.");
            var admission=await CatalogPromotionNativeAdmission.Read(db,p,row,ct);
            if(row.Status=="completed")
            {
                Require(admin is null,"trusted administrative completion already consumed; no retry");
                await ValidateCompleted(db,row,p,admission,ct);
                Require(row.SignedPublicationSha256==D(signed)&&row.SignedPublicationJson==ExecutionContract.Serialize(signed),"different receipt after exact completion");
                await tx.CommitAsync(ct);return View(p,row,"completed",false,admission);
            }
            Require(p.DestinationBinding is null?admin is null:admin is not null,
                "new ordinary registration requires the trusted local administrative channel");
            Require(row.Status=="approved"&&row.Revision==1,"promotion requires unconsumed exact approval");
            Require(p.DestinationBinding is null?admission is null:admission?.Receipt.Action==CatalogPromotionNativeAdmissionContract.Start,
                "exact durable native start admission required; no cancelled or absent marker may import");
            // Forged receipt cannot consume the approval or force an uncertain
            // state. Verify signature and exact immutable plan first.
            var now=clock();
            CatalogCandidatePromotionContract.VerifyPublication(signed,p.Plan,p.PlanSha256,p.PublisherPublicKeySpki,now,ordinaryCrossClock:admin is not null);
            if(admin is not null)
                CatalogPromotionCompletionContract.Validate(admin,p.Plan,admission!.Request.Authority,p.LocalEvidence!,admission.Receipt,now,ordinaryCrossClock:true);
            Require(now>=Utc(row.ApprovedUtc)&&(admin is null?signed.Publication.VerifiedUtc>=Utc(row.ApprovedUtc):
                CatalogPromotionCrossHostClock.Ordered(Utc(row.ApprovedUtc),signed.Publication.VerifiedUtc))&&
                (admission is null||now>=admission.Receipt.AcceptedUtc&&signed.Publication.VerifiedUtc>=admission.Request.ObservedUtc&&
                    CatalogPromotionCrossHostClock.Ordered(admission.Receipt.AcceptedUtc,signed.Publication.VerifiedUtc)),
                "publication predates explicit catalog approval or native start admission");
            try
            {
                AssertActiveGeneration(p);await AssertRoot(db,p,ct);
                Require(await db.ProcessingLeases.AnyAsync(x=>x.SourceAssetId==row.SourceAssetId&&x.JobId==row.PromotionId,ct),"exact reserved source lease missing");
                await review.VerifyCandidateSelectionInTransaction(db,Selection(p),ct);
                await AssertNoCollision(db,p,signed.Publication.Published,ct);
                now=clock();Require(Active(p.Plan,now)&&!Deployment.Paused(options)&&now>=Utc(row.ApprovedUtc)&&
                    (admission is null||now>=admission.Receipt.AcceptedUtc),"promotion expired, regressed clock, or catalog paused before final catalog CAS");AssertActiveGeneration(p);
            }
            catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
            {
                // A real signed native copy may already exist; retain source
                // reservation and stop. No automatic retry or registration.
                row.Status="review-required";row.Revision=2;row.ReviewReason="signed-publication-current-binding-refused";
                db.Audit("catalog-candidate-promotion-review-required",ExecutionContract.Serialize(new{row.PromotionId,row.PlanSha256,receiptSha256=D(signed)}));
                await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
                throw new InvalidDataException("Signed native publication retained for review; current catalog binding refused.",e);
            }
            var published=signed.Publication.Published;
            var asset=new Asset{EditionId=p.History.Selection.EditionId,FileName=published.RelativePath,Bytes=published.Observation.Bytes,Sha256=published.Sha256};
            db.Assets.Add(asset);await db.SaveChangesAsync(ct);
            Require(asset.Id!=row.SourceAssetId,"published asset must be distinct");
            var copy=new PhysicalCopy{AssetId=asset.Id,RootId=published.RootId,RelativePath=published.RelativePath,Role="library",State="verified",
                Bytes=published.Observation.Bytes,ModifiedTicks=published.Observation.Ticks,FileIdentity=published.Observation.Identity,Sha256=published.Sha256};
            db.Copies.Add(copy);await db.SaveChangesAsync(ct);Require(copy.Id!=row.SourceCopyId,"published copy must be distinct");
            db.DerivedAssets.Add(new(){OutputAssetId=asset.Id,SourceAssetId=row.SourceAssetId,SourceCopyId=row.SourceCopyId,JobId=row.PromotionId,
                Kind=CatalogPromotionLedger.Kind,Evidence=Lineage(p,signed,copy.Id)});
            row.Status="completed";row.Revision=2;row.OutputAssetId=asset.Id;row.OutputCopyId=copy.Id;row.AcceptedUtc=now.UtcDateTime;
            row.SignedPublicationSha256=D(signed);row.SignedPublicationJson=ExecutionContract.Serialize(signed);
            var lease=await db.ProcessingLeases.SingleAsync(x=>x.SourceAssetId==row.SourceAssetId&&x.JobId==row.PromotionId,ct);db.ProcessingLeases.Remove(lease);
            db.Audit("catalog-candidate-promotion-completed",ExecutionContract.Serialize(new{row.PromotionId,row.PlanSha256,row.SignedPublicationSha256,assetId=asset.Id,copyId=copy.Id,
                preserveOriginal=true,preserveStaged=true,archiveEligible=false}));
            if(admin is not null)
            {
                CatalogPromotionCompletionContract.Validate(admin,p.Plan,admission!.Request.Authority,p.LocalEvidence!,admission.Receipt,now,ordinaryCrossClock:true);
                db.Audit(CatalogPromotionCompletionContract.AuditAction,ExecutionContract.Serialize(admin));
            }
            // No removal, overwrite, source catalog update or native process.
            // All new records, one-use completion and lease release are atomic.
            await db.SaveChangesAsync(ct);Require(Active(p.Plan,clock()),"promotion expired before import commit");
            await CommitActive(p,tx,now,ct,assertAdministrativePeer);return View(p,row,"completed",false,admission);
        }
        finally{gate.Release();}
    }
}

public static class CatalogCandidatePromotionEndpoints
{
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json){PropertyNameCaseInsensitive=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=64};
    static bool LocalHost(HttpContext context)=>context.Request.Host.Host is "127.0.0.1" or "localhost";
    static async Task<T> Body<T>(HttpContext context,int limit,bool canonical,CancellationToken ct) where T:class
    {
        if(!context.Request.HasJsonContentType()||context.Request.ContentLength>limit)throw new ArgumentException("Bounded exact promotion JSON required.");
        var bytes=new byte[limit+1];int used=0;
        while(used<bytes.Length){int n=await context.Request.Body.ReadAsync(bytes.AsMemory(used),ct);if(n==0)break;used+=n;}
        if(used is <1||used>limit)throw new ArgumentException("Promotion JSON exceeds bound.");
        var value=JsonSerializer.Deserialize<T>(bytes.AsSpan(0,used),Strict)??throw new ArgumentException("Missing promotion body.");
        if(canonical&&!bytes.AsSpan(0,used).SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(value))))throw new ArgumentException("Canonical signed publication JSON required.");
        return value;
    }
    public static void MapCatalogCandidatePromotion(this WebApplication app)
    {
        app.MapGet("/api/media/candidate-promotion/{copyId:long}",async (long copyId,HttpContext context,CatalogPromotionService service,CancellationToken ct)=>
            !service.Applies(copyId)||!LocalHost(context)?Results.NotFound():Results.Json(await service.Preview(copyId,ct),ExecutionContract.Json));
        app.MapPost("/api/media/candidate-promotion/{copyId:long}/approve",async (long copyId,HttpContext context,CatalogPromotionService service,CancellationToken ct)=>
            !service.Applies(copyId)||!LocalHost(context)?Results.NotFound():Results.Json(await service.Approve(copyId,await Body<CatalogPromotionApprovalRequest>(context,1024,false,ct),ct),ExecutionContract.Json));
        app.MapPost("/api/media/candidate-promotion/{copyId:long}/complete",async (long copyId,HttpContext context,CatalogPromotionService service,CancellationToken ct)=>
            !service.Applies(copyId)||!LocalHost(context)?Results.NotFound():Results.Json(await service.Complete(copyId,await Body<CatalogPromotionSignedPublication>(context,2*CatalogCandidatePromotionContract.MaximumPlanBytes,true,ct),ct),ExecutionContract.Json));
    }
}
