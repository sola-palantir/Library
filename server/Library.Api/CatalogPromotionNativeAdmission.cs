using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using Library.Execution;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Library.Api;

internal sealed record PromotionAdmissionEvidence(CatalogPromotionNativeAdmissionRequest Request,CatalogPromotionNativeAdmissionReceipt Receipt);

// Immutable one-decision marker. No ordinary browser route can create it.
// Presence of "started" means native outcome may be uncertain even if no
// media file currently exists: never release that source lease automatically.
internal static class CatalogPromotionNativeAdmission
{
    static string D<T>(T value)=>CatalogCandidatePromotionContract.Digest(value);
    static DateTimeOffset Utc(DateTime value)=>new(DateTime.SpecifyKind(value,DateTimeKind.Utc));
    static void Require([DoesNotReturnIf(false)]bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Promotion native admission refused: "+reason+".");}
    internal static string AuditAction(string status)=>"catalog-candidate-promotion-native-"+status;
    internal static string AuditDetail(CatalogPromotionNativeAdmissionRequest request,CatalogPromotionNativeAdmissionReceipt receipt)=>
        ExecutionContract.Serialize(new{request.PromotionId,receipt.PlanSha256,receipt.AuthoritySha256,receipt.RequestSha256,
            receiptSha256=D(receipt),receipt.Action,receipt.ReviewAccessRequestSha256});
    internal static async Task<PromotionAdmissionEvidence?> Read(Catalog db,CatalogPromotionProvisioning p,
        CatalogPromotionRecord? row,CancellationToken ct)
    {
        if(row is null)return null;
        var marker=await db.CatalogPromotionNativeAdmissions.AsNoTracking().SingleOrDefaultAsync(x=>x.PromotionId==row.PromotionId,ct);
        if(marker is null)return null;
        // A legacy explicit generated fixture cannot acquire ordinary native admission.
        Require(p.DestinationBinding is not null&&p.LocalEvidence is not null&&p.NativeAdmissionAuthoritySha256 is not null,
            "ordinary protected v3 promotion required");
        var request=CatalogPromotionProvisionContract.Parse<CatalogPromotionNativeAdmissionRequest>(
            Encoding.UTF8.GetBytes(marker.RequestJson),CatalogPromotionNativeAdmissionContract.MaximumRequestBytes);
        var receipt=CatalogPromotionProvisionContract.Parse<CatalogPromotionNativeAdmissionReceipt>(
            Encoding.UTF8.GetBytes(marker.ReceiptJson),CatalogPromotionNativeAdmissionContract.MaximumReceiptBytes);
        CatalogPromotionNativeAdmissionContract.ValidateReceipt(request,receipt,ordinaryCrossClock:true);
        Require(marker.PromotionId==row.PromotionId&&marker.PromotionId==request.PromotionId&&marker.Status==receipt.Action&&
            marker.PlanSha256==p.PlanSha256&&marker.PlanSha256==receipt.PlanSha256&&marker.AuthoritySha256==p.NativeAdmissionAuthoritySha256&&
            marker.AuthoritySha256==D(request.Authority)&&marker.AuthoritySha256==receipt.AuthoritySha256&&marker.RequestSha256==D(request)&&
            receipt.RequestSha256==marker.RequestSha256&&receipt.AcceptedUtc==Utc(marker.AcceptedUtc)&&request.LocalEvidence==p.LocalEvidence&&
            request.LibraryDirectoryIdentitySha256==p.Plan.LibraryDirectoryIdentitySha256&&request.Original==p.Plan.Original&&request.Staged==p.Plan.Staged&&
            receipt.ReviewAccessRequestSha256==p.ReviewAccessRequestSha256&&
            request.Authority.ProvisionedUtc<=Utc(row.ApprovedUtc)&&receipt.AcceptedUtc>=Utc(row.ApprovedUtc)&&
            CatalogPromotionCrossHostClock.Ordered(Utc(row.ApprovedUtc),request.ObservedUtc)&&
            CatalogPromotionCrossHostClock.Ordered(request.Authority.ProvisionedUtc,request.ObservedUtc)&&request.ObservedUtc>=p.Plan.IssuedUtc,
            "immutable native admission differs from exact approved local promotion");
        Require(marker.Status!=CatalogPromotionNativeAdmissionContract.Start||receipt.AcceptedUtc<p.Plan.ExpiresUtc&&request.ObservedUtc<p.Plan.ExpiresUtc,
            "native admission started after approval expiry");
        Require(await db.History.AsNoTracking().CountAsync(x=>x.Action==AuditAction(marker.Status)&&x.Detail==AuditDetail(request,receipt),ct)==1,
            "native admission audit missing or duplicated");
        if(marker.Status==CatalogPromotionNativeAdmissionContract.Cancel)
            Require(row.Status=="approved"&&row.Revision==1&&!await db.ProcessingLeases.AnyAsync(x=>x.SourceAssetId==row.SourceAssetId&&x.JobId==row.PromotionId,ct),
                "cancelled no-start promotion still owns its lease or changed ledger");
        return new(request,receipt);
    }
    static (string RequestSha256,ReviewConnectionLease Lease) MatchAccess(string root,string hostname,OrdinaryCatalogPromotionRecord record)
    {
        var access=OrdinaryCatalogPromotionAdmin.ActiveAccess(root,hostname,record.Request);
        Require(access.RequestSha256==record.Authority.ReviewAccessRequestSha256,"exact protected active review generation changed");
        return access;
    }
    static async Task AssertApprovedView(int port,OrdinaryCatalogPromotionRecord record,string? expectedMarkerDigest,CancellationToken ct)
    {
        Require(port is >=1024 and <=65535,"exact internal ordinary API port required");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromSeconds(10));
        using var client=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false,
            AutomaticDecompression=DecompressionMethods.None,ConnectTimeout=TimeSpan.FromSeconds(5),MaxResponseHeadersLength=16})
            {Timeout=Timeout.InfiniteTimeSpan};
        string route=$"http://127.0.0.1:{port}/api/media/candidate-promotion/"+record.Authority.SourceCopyId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var response=await client.GetAsync(route,HttpCompletionOption.ResponseHeadersRead,limit.Token);
        Require(response.StatusCode==HttpStatusCode.OK&&response.Content.Headers.ContentType?.MediaType=="application/json"&&
            response.Content.Headers.ContentLength is not >65536&&response.Content.Headers.ContentEncoding.Count==0,"actual ordinary approval preview unavailable");
        using var stream=await response.Content.ReadAsStreamAsync(limit.Token);
        var bytes=await OrdinaryCatalogPromotionAdmin.Read(stream,65536,limit.Token);
        var view=CatalogPromotionProvisionContract.Parse<CatalogPromotionView>(bytes,65536);
        Require(view.Status=="approved"&&view.Revision==1&&!view.ApprovalAllowed&&view.PlanSha256==record.Authority.PlanSha256&&
            view.PromotionId==record.Request.Plan.PromotionId&&view.SourceCopyId==record.Authority.SourceCopyId&&
            view.ReviewAccessRequestSha256==record.Authority.ReviewAccessRequestSha256&&
            view.NativeAdmissionState==(expectedMarkerDigest is null?null:CatalogPromotionNativeAdmissionContract.Start)&&
            view.NativeAdmissionReceiptSha256==expectedMarkerDigest,"actual exact current approved promotion/admission/generation differs");
    }
    // CLI passes only /data + internal port. The internal test entry uses
    // genuine temporary SQLite and actual local generated API.
    internal static async Task<CatalogPromotionNativeAdmissionReceipt> AdmitAsync(CatalogPromotionNativeAdmissionRequest request,
        string root,string hostname,int port,CancellationToken ct)
    {
        Require(request is not null&&request.Authority is not null&&request.Authority.SourceCopyId>0&&
            request.Action is CatalogPromotionNativeAdmissionContract.Start or CatalogPromotionNativeAdmissionContract.Cancel&&
            OrdinaryCatalogPromotion.NativeContainer(hostname)&&hostname==request.Authority.ContainerId[..12]&&
            !File.Exists(Path.Combine(root,"deployment-paused")),"exact current ordinary protected context required");
        var storage=new OrdinaryCatalogPromotionStorage(root);
        var record=storage.ReadRecord(request.Authority.SourceCopyId,hostname)??throw new InvalidDataException("Exact protected promotion provision missing.");
        Require(request.Authority==record.Authority,"exact retained local public authority differs");
        bool starting=request.Action==CatalogPromotionNativeAdmissionContract.Start;
        (string RequestSha256,ReviewConnectionLease Lease)? active=null;
        if(starting)
        {
            CatalogPromotionNativeAdmissionContract.ValidateRequest(request,record.Request,record.Authority,DateTimeOffset.UtcNow,ordinaryCrossClock:true);
            active=MatchAccess(root,hostname,record);await AssertApprovedView(port,record,null,ct);
            Require(MatchAccess(root,hostname,record)==active,"active review lease changed during admission");
        }
        var options=new DbContextOptionsBuilder<Catalog>().UseSqlite(new SqliteConnectionStringBuilder{
            DataSource=Path.Combine(root,"catalog.db"),Mode=SqliteOpenMode.ReadWrite,Pooling=false,ForeignKeys=true,DefaultTimeout=15}.ToString()).Options;
        await using var db=new Catalog(options);await using var tx=await db.Database.BeginTransactionAsync(ct);
        Require(await db.Database.SqlQueryRaw<int>("SELECT user_version AS Value FROM pragma_user_version").SingleAsync(ct)==CatalogSchema.Version,
            "exact current promotion schema required; no migration in admin command");
        var row=await db.CatalogPromotions.SingleOrDefaultAsync(x=>x.PromotionId==record.Request.Plan.PromotionId,ct)
            ??throw new InvalidDataException("Actual separate browser approval missing.");
        var p=OrdinaryCatalogPromotionStorage.ToProvision(record);CatalogPromotionService.MatchRow(row,p);
        var existing=await Read(db,p,row,ct);
        if(existing is not null)
        {
            // Never replay a start permission. An exact already-cancelled
            // receipt is historical evidence; no second lease mutation.
            Require(!starting&&existing.Receipt.Action==CatalogPromotionNativeAdmissionContract.Cancel&&
                ExecutionContract.Serialize(existing.Request)==ExecutionContract.Serialize(request),"native admission already consumed; no retry");
            CatalogPromotionNativeAdmissionContract.ValidateRequest(request,record.Request,record.Authority,existing.Receipt.AcceptedUtc,ordinaryCrossClock:true);
            await tx.CommitAsync(ct);return existing.Receipt;
        }
        var now=DateTimeOffset.UtcNow;
        CatalogPromotionNativeAdmissionContract.ValidateRequest(request,record.Request,record.Authority,now,ordinaryCrossClock:true);
        Require(row.Status=="approved"&&row.Revision==1&&record.Authority.ProvisionedUtc<=Utc(row.ApprovedUtc)&&
            now>=Utc(row.ApprovedUtc)&&CatalogPromotionCrossHostClock.Ordered(Utc(row.ApprovedUtc),request.ObservedUtc),"actual durable approval and post-approval observations required");
        var lease=await db.ProcessingLeases.SingleOrDefaultAsync(x=>x.SourceAssetId==row.SourceAssetId&&x.JobId==row.PromotionId,ct)
            ??throw new InvalidDataException("Exact held source lease missing.");
        ct.ThrowIfCancellationRequested();
        Require(!File.Exists(Path.Combine(root,"deployment-paused")),"ordinary catalog paused before admission");
        if(starting)Require(MatchAccess(root,hostname,record)==active,"active review lease changed during admission");
        var receipt=CatalogPromotionNativeAdmissionContract.CreateReceipt(request,now,ordinaryCrossClock:true);
        db.CatalogPromotionNativeAdmissions.Add(new(){PromotionId=row.PromotionId,Status=receipt.Action,PlanSha256=receipt.PlanSha256,
            AuthoritySha256=receipt.AuthoritySha256,RequestSha256=receipt.RequestSha256,RequestJson=ExecutionContract.Serialize(request),
            ReceiptJson=ExecutionContract.Serialize(receipt),AcceptedUtc=receipt.AcceptedUtc.UtcDateTime});
        if(!starting)db.ProcessingLeases.Remove(lease);
        db.Audit(AuditAction(receipt.Action),AuditDetail(request,receipt));
        await db.SaveChangesAsync(ct);
        Require(!File.Exists(Path.Combine(root,"deployment-paused")),"ordinary catalog paused before native admission commit");
        if(starting)
        {
            Require(MatchAccess(root,hostname,record)==active,"active review lease changed during admission");
        }
        Require(ExecutionContract.Serialize(storage.ReadRecord(request.Authority.SourceCopyId,hostname))==ExecutionContract.Serialize(record),"protected promotion authority changed before commit");
        var commitUtc=DateTimeOffset.UtcNow;
        Require(commitUtc>=receipt.AcceptedUtc&&(!starting||commitUtc<record.Request.Plan.ExpiresUtc),
            "same-host clock regressed or native start expired before commit");
        await tx.CommitAsync(ct);
        // If a response or final observation is lost after commit, a started
        // marker is uncertain and cannot be reused or cancelled. Do not
        // synthesize success from the attempted write.
        Require(ExecutionContract.Serialize(storage.ReadRecord(request.Authority.SourceCopyId,hostname))==ExecutionContract.Serialize(record),"protected promotion authority changed after commit");
        if(starting){Require(MatchAccess(root,hostname,record)==active,"active review lease changed during admission");await AssertApprovedView(port,record,D(receipt),ct);}
        return receipt;
    }
    internal static async Task<int> Command(string[] args)
    {
        try
        {
            Require(args.Length==7&&args[0]=="--admin-candidate-promotion-admission"&&OperatingSystem.IsLinux()&&Console.IsInputRedirected&&
                OrdinaryInstalledEnvironment.IsExactCurrent()&&!File.Exists("/data/deployment-paused"),
                "fixed trusted ordinary container administration required");
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var ct=deadline.Token;
            var raw=await OrdinaryCatalogPromotionAdmin.Read(Console.OpenStandardInput(),CatalogPromotionNativeAdmissionContract.MaximumRequestBytes,ct);
            var request=CatalogPromotionProvisionContract.Parse<CatalogPromotionNativeAdmissionRequest>(raw,CatalogPromotionNativeAdmissionContract.MaximumRequestBytes);
            var a=request.Authority;
            Require(a is not null&&a.InstallationId==args[1]&&a.ManifestSha256==args[2]&&a.ContainerId==args[3]&&a.VolumeName==args[4]&&a.ImageId==args[5]&&
                D(request)==args[6],"independently approved exact administrative context/digest differs");
            var instance=await OrdinaryCatalogAuthorityAdmin.Instance(8080,a.ContainerId,ct);
            var receipt=await AdmitAsync(request,"/data",Environment.MachineName,8080,ct);
            Require(await OrdinaryCatalogAuthorityAdmin.Instance(8080,a.ContainerId,ct)==instance,"ordinary API changed during admission; retained evidence requires review");
            Console.WriteLine(ExecutionContract.Serialize(receipt));return 0;
        }
        catch(Exception){Console.Error.WriteLine("Ordinary native admission refused or uncertain; no retry or publication authorized.");return 1;}
    }
}
