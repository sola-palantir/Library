using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using Library.Execution;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Library.Api;

// Read-only historical integrity check. It never uses an active grant,
// opens media, reconstructs an unknown native path or issues authority.
internal static class PromotionMaintenanceIntegrity
{
    // Bounded personal catalog history; refuse rather than skip rows.
    const int MaximumRows=10000;
    const string AuditPrefix="catalog-candidate-promotion-";
    const string AdminReadback=CatalogPromotionCompletionContract.AuditAction;
    static string D<T>(T value)=>CatalogCandidatePromotionContract.Digest(value);
    static bool Hash(string? value)=>value is {Length:64}&&value.All(char.IsAsciiHexDigitLower)&&value.Any(c=>c!='0');
    static bool Id(string? value)=>Guid.TryParseExact(value,"N",out var id)&&id!=Guid.Empty&&id.ToString("N")==value;
    static DateTimeOffset Utc(DateTime value)=>new(DateTime.SpecifyKind(value,DateTimeKind.Utc));
    static void Require([DoesNotReturnIf(false)]bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Historical promotion integrity refused: "+reason+".");}
    static T Parse<T>(string json,int maximum) where T:class
    {
        Require(json is not null&&Encoding.UTF8.GetByteCount(json)<=maximum,"bounded canonical historical record required");
        return CatalogPromotionProvisionContract.Parse<T>(Encoding.UTF8.GetBytes(json),maximum);
    }

    // Exact SQL definitions (including SQLite's implicit indexes) rather
    // than trusting a name or a weak text normalization. The two known
    // variants are the pinned EF fresh schema and the reviewed raw additive
    // migration. Extra triggers/indexes on protected tables are refused.
    sealed record Definition(string Type,string Name,string Table,string? Sql);
    static readonly string[][] Groups=[["CatalogPromotions","CatalogPromotionNativeAdmissions"],["DerivedAssets"],["ProcessingLeases"],["History"]];
    static Definition[] Definitions(System.Data.Common.DbConnection connection,System.Data.Common.DbTransaction? transaction,string[] tables)
    {
        using var command=connection.CreateCommand();command.Transaction=transaction;
        command.CommandText="SELECT type,name,tbl_name,sql FROM sqlite_schema ORDER BY type,name";
        using var reader=command.ExecuteReader();var definitions=new List<Definition>();
        while(reader.Read())
        {
            string type=reader.GetString(0),table=reader.GetString(2);
            if(!tables.Contains(table,StringComparer.Ordinal)||(table=="History"&&type!="trigger"))continue;
            definitions.Add(new(type,reader.GetString(1),table,reader.IsDBNull(3)?null:reader.GetString(3)));
        }
        return definitions.ToArray();
    }
    static readonly Lazy<Definition[][][]> Expected=new(()=>{
        var variants=new List<Definition[][]>();
        foreach(bool fresh in new[]{true,false})
        {
            using var connection=new SqliteConnection("Data Source=:memory:;Pooling=False");connection.Open();
            if(fresh)
            {
                using var db=new Catalog(new DbContextOptionsBuilder<Catalog>().UseSqlite(connection).Options);
                db.Database.EnsureCreated();
            }
            else
            {
                using var seed=connection.CreateCommand();
                seed.CommandText="CREATE TABLE Assets(Id INTEGER PRIMARY KEY); CREATE TABLE Copies(Id INTEGER PRIMARY KEY); CREATE TABLE History(Id INTEGER PRIMARY KEY,Action TEXT,Detail TEXT);";
                seed.ExecuteNonQuery();
            }
            using var sql=connection.CreateCommand();
            sql.CommandText=DerivedCatalog.SchemaSql+"\n"+PreservationService.SchemaSql+"\n"+CatalogPromotionLedger.SchemaSql;
            sql.ExecuteNonQuery();
            variants.Add(Groups.Select(g=>Definitions(connection,null,g)).ToArray());
        }
        return variants.ToArray();
    });
    internal static void VerifyGuards(Catalog db)
    {
        var connection=db.Database.GetDbConnection();bool open=connection.State==System.Data.ConnectionState.Open;
        if(!open)db.Database.OpenConnection();
        try
        {
            var transaction=db.Database.CurrentTransaction?.GetDbTransaction();
            for(int i=0;i<Groups.Length;i++)
            {
                var actual=Definitions(connection,transaction,Groups[i]);
                Require(Expected.Value.Any(v=>actual.SequenceEqual(v[i])),"exact immutable promotion/lineage schema definitions differ; offline review required");
            }
        }
        finally{if(!open)db.Database.CloseConnection();}
    }
    static AuditEvent Audit(Catalog db,HashSet<long> seen,string action,string detail,long after=0)
    {
        var rows=db.History.AsNoTracking().Where(a=>a.Action==action&&a.Detail==detail).Take(2).ToArray();
        Require(rows.Length==1&&rows[0].Id>after&&rows[0].AtUtc!=default&&seen.Add(rows[0].Id),
            "missing, duplicate or out-of-order immutable promotion audit");
        return rows[0];
    }
    static PromotionAdmissionEvidence ValidateAdmission(CatalogPromotionRecord row,CatalogPromotionPlan plan,CatalogPromotionHistory history,
        CatalogPromotionNativeAdmissionRecord marker)
    {
        Require(Hash(row.ProvisionAuthoritySha256)&&Hash(row.ReviewAccessRequestSha256)&&Hash(row.LocalEvidenceSha256),
            "ordinary admission lacks exact approved authority/generation/local evidence");
        var request=Parse<CatalogPromotionNativeAdmissionRequest>(marker.RequestJson,CatalogPromotionNativeAdmissionContract.MaximumRequestBytes);
        var receipt=Parse<CatalogPromotionNativeAdmissionReceipt>(marker.ReceiptJson,CatalogPromotionNativeAdmissionContract.MaximumReceiptBytes);
        CatalogPromotionNativeAdmissionContract.ValidateReceipt(request,receipt,ordinaryCrossClock:true);
        CatalogPromotionNativeAdmissionContract.ValidateLocalEvidence(request.LocalEvidence,plan);
        var authority=request.Authority;
        string volumePrefix="library-"+authority.InstallationId+"-";
        Require(authority.Version==CatalogPromotionProvisionContract.Version&&authority.Scope==CatalogPromotionProvisionContract.Scope&&
            Id(authority.InstallationId)&&Hash(authority.ManifestSha256)&&Hash(authority.ContainerId)&&
            authority.VolumeName.StartsWith(volumePrefix,StringComparison.Ordinal)&&authority.VolumeName.EndsWith("-data",StringComparison.Ordinal)&&
            authority.VolumeName.Length==volumePrefix.Length+37&&Id(authority.VolumeName[volumePrefix.Length..^5])&&
            authority.ImageId.StartsWith("sha256:",StringComparison.Ordinal)&&Hash(authority.ImageId[7..])&&Hash(authority.RequestSha256)&&
            Hash(authority.DestinationBindingSha256)&&authority.SourceCopyId==row.SourceCopyId&&authority.HistorySha256==row.HistorySha256&&
            authority.PlanSha256==row.PlanSha256&&authority.PublisherKeySha256==plan.PublisherKeySha256&&
            authority.ProvisionedUtc.Offset==TimeSpan.Zero&&authority.ProvisionedUtc>=plan.IssuedUtc&&authority.ProvisionedUtc<plan.ExpiresUtc&&
            authority.ProvisionedUtc<=Utc(row.ApprovedUtc)&&authority.ReviewAccessRequestSha256==row.ReviewAccessRequestSha256&&
            history.Selection.CopyId==authority.SourceCopyId&&D(authority)==row.ProvisionAuthoritySha256,
            "stored public authority differs from exact historically approved digests");
        Require(marker.PromotionId==row.PromotionId&&request.PromotionId==row.PromotionId&&marker.Status==receipt.Action&&
            marker.PlanSha256==row.PlanSha256&&marker.PlanSha256==receipt.PlanSha256&&marker.AuthoritySha256==row.ProvisionAuthoritySha256&&
            marker.AuthoritySha256==receipt.AuthoritySha256&&marker.RequestSha256==D(request)&&receipt.RequestSha256==marker.RequestSha256&&
            receipt.AcceptedUtc==Utc(marker.AcceptedUtc)&&D(request.LocalEvidence)==row.LocalEvidenceSha256&&
            request.LibraryDirectoryIdentitySha256==plan.LibraryDirectoryIdentitySha256&&request.Original==plan.Original&&request.Staged==plan.Staged&&
            receipt.ReviewAccessRequestSha256==row.ReviewAccessRequestSha256&&receipt.AcceptedUtc>=Utc(row.ApprovedUtc)&&
            CatalogPromotionCrossHostClock.Ordered(Utc(row.ApprovedUtc),request.ObservedUtc)&&
            CatalogPromotionCrossHostClock.Ordered(authority.ProvisionedUtc,request.ObservedUtc)&&request.ObservedUtc>=plan.IssuedUtc&&
            (marker.Status!=CatalogPromotionNativeAdmissionContract.Start||receipt.AcceptedUtc<plan.ExpiresUtc&&request.ObservedUtc<plan.ExpiresUtc),
            "native admission differs from exact immutable historical approval");
        return new(request,receipt);
    }
    internal static int Validate(Catalog db)
    {
        try{return ValidateSnapshot(db);}
        catch(Exception error)when(error is JsonException or ArgumentException or InvalidOperationException or NullReferenceException or
            KeyNotFoundException or FormatException or OverflowException)
        {throw new InvalidDataException("Malformed historical promotion evidence; offline review required.");}
    }
    static int ValidateSnapshot(Catalog db)
    {
        if(db.Database.CurrentTransaction is not null)return ValidateCore(db);
        var connection=(SqliteConnection)db.Database.GetDbConnection();
        bool open=connection.State==System.Data.ConnectionState.Open;
        if(!open)db.Database.OpenConnection();
        try
        {
            // Consistent read snapshot online and on immutable offline input.
            // Quiesce/startup already supply their own write transaction.
            using var transaction=connection.BeginTransaction(deferred:true);
            using var enlisted=db.Database.UseTransaction(transaction);
            var count=ValidateCore(db);transaction.Commit();return count;
        }
        finally{if(!open)db.Database.CloseConnection();}
    }
    static int ValidateCore(Catalog db)
    {
        VerifyGuards(db);
        var ids=db.CatalogPromotions.AsNoTracking().OrderBy(r=>r.PromotionId).Select(r=>r.PromotionId).Take(MaximumRows+1).ToArray();
        Require(ids.Length<=MaximumRows,"promotion history exceeds bounded review capacity");
        var seenAudit=new HashSet<long>();var completedOutputs=new HashSet<long>();int unresolved=0,admissions=0;
        foreach(string id in ids)
        {
            var row=db.CatalogPromotions.AsNoTracking().Single(r=>r.PromotionId==id);
            var history=Parse<CatalogPromotionHistory>(row.HistoryJson,CatalogCandidatePromotionContract.MaximumHistoryBytes);
            var plan=Parse<CatalogPromotionPlan>(row.PlanJson,CatalogCandidatePromotionContract.MaximumPlanBytes);
            CatalogCandidatePromotionContract.ValidatePlan(plan,history,row.HistorySha256,row.PublisherPublicKeySpki,Utc(row.ApprovedUtc));
            Require(row.PromotionId==plan.PromotionId&&D(plan)==row.PlanSha256&&row.SourceAssetId==history.Selection.AssetId&&
                row.SourceCopyId==history.Selection.CopyId&&row.CandidateReceiptSha256==plan.CandidateReceiptSha256&&
                row.LibraryRootId==plan.LibraryRootId&&row.Destination==plan.Destination&&
                (row.Status=="approved"&&row.Revision==1||row.Status is "completed" or "review-required"&&row.Revision==2),
                "canonical historical plan and approval row differ");
            bool ordinary=row.ProvisionAuthoritySha256 is not null;
            Require(ordinary?Hash(row.ProvisionAuthoritySha256)&&Hash(row.ReviewAccessRequestSha256)&&Hash(row.LocalEvidenceSha256)&&
                Hash(plan.LibraryDirectoryIdentitySha256):row.ReviewAccessRequestSha256 is null&&row.LocalEvidenceSha256 is null,
                "historical ordinary/legacy approval authority differs");
            var approval=Audit(db,seenAudit,AuditPrefix+"approved",ExecutionContract.Serialize(new{row.PromotionId,row.PlanSha256,row.SourceAssetId,row.SourceCopyId}));
            Require(db.Copies.AsNoTracking().Any(c=>c.Id==row.SourceCopyId&&c.AssetId==row.SourceAssetId),"historical source copy/asset relationship differs");
            var marker=db.CatalogPromotionNativeAdmissions.AsNoTracking().SingleOrDefault(a=>a.PromotionId==id);
            PromotionAdmissionEvidence? admission=null;long after=approval.Id;
            if(marker is not null)
            {
                Require(ordinary,"legacy approval cannot have native admission");admissions++;
                admission=ValidateAdmission(row,plan,history,marker);
                after=Audit(db,seenAudit,CatalogPromotionNativeAdmission.AuditAction(marker.Status),
                    CatalogPromotionNativeAdmission.AuditDetail(admission.Request,admission.Receipt),after).Id;
            }
            var lease=db.ProcessingLeases.AsNoTracking().SingleOrDefault(l=>l.JobId==row.PromotionId);
            Require(lease is null||lease.SourceAssetId==row.SourceAssetId,"promotion job lease source differs");
            if(marker?.Status==CatalogPromotionNativeAdmissionContract.Cancel)
            {
                Require(row.Status=="approved"&&row.Revision==1&&lease is null,"cancelled no-start promotion has changed ledger or lease");
                continue;
            }
            if(row.Status=="completed")
            {
                Require(lease is null&&row.OutputAssetId is not null&&row.OutputCopyId is not null&&completedOutputs.Add(row.OutputAssetId.Value),
                    "completed promotion retains lease or inconsistent output");
                // Completion helper checks canonical signed publication,
                // exact readback audit (ordinary), output asset/copy and
                // immutable derived lineage at the historical acceptance.
                var p=new CatalogPromotionProvisioning(history,row.HistorySha256,plan,row.PlanSha256,row.PublisherPublicKeySpki,
                    ReviewAccessRequestSha256:row.ReviewAccessRequestSha256,NativeAdmissionAuthoritySha256:row.ProvisionAuthoritySha256,
                    LocalEvidence:admission?.Request.LocalEvidence);
                CatalogPromotionService.ValidateCompleted(db,row,p,admission,default,historicalOrdinary:ordinary).GetAwaiter().GetResult();
                if(ordinary)
                {
                    var audits=db.History.AsNoTracking().Where(a=>a.Action==AdminReadback).AsEnumerable()
                        .Where(a=>AuditPromotionId(a.Detail)==id).Take(2).ToArray();
                    Require(audits.Length==1&&audits[0].Id>after&&seenAudit.Add(audits[0].Id),"exact historical completion readback audit missing");
                }
                _=Audit(db,seenAudit,AuditPrefix+"completed",ExecutionContract.Serialize(new{row.PromotionId,row.PlanSha256,row.SignedPublicationSha256,
                    assetId=row.OutputAssetId.Value,copyId=row.OutputCopyId.Value,preserveOriginal=true,preserveStaged=true,archiveEligible=false}),after);
                continue;
            }
            if(row.Status=="review-required")
            {
                var audits=db.History.AsNoTracking().Where(a=>a.Action==AuditPrefix+"review-required").AsEnumerable()
                    .Where(a=>AuditPromotionId(a.Detail)==id).Take(2).ToArray();
                Require(audits.Length==1,"exact unresolved review audit missing");
                using var doc=JsonDocument.Parse(audits[0].Detail);string? receiptSha256=doc.RootElement.GetProperty("receiptSha256").GetString();
                Require(Hash(receiptSha256),"unresolved publication receipt digest missing");
                _=Audit(db,seenAudit,AuditPrefix+"review-required",ExecutionContract.Serialize(new{row.PromotionId,row.PlanSha256,receiptSha256}),after);
            }
            unresolved++;
        }
        Require(db.CatalogPromotionNativeAdmissions.Count()==admissions,"orphaned native admission marker");
        var all=db.History.AsNoTracking().Where(a=>a.Action.StartsWith(AuditPrefix)).Select(a=>a.Id).Take(4*MaximumRows+1).ToArray();
        Require(all.Length==seenAudit.Count&&all.All(seenAudit.Contains),"orphaned or unexpected immutable promotion audit");
        var derived=db.DerivedAssets.AsNoTracking().Where(x=>x.Kind==CatalogPromotionLedger.Kind).Select(x=>x.OutputAssetId).Take(MaximumRows+1).ToArray();
        Require(derived.Length==completedOutputs.Count&&derived.All(completedOutputs.Contains),"orphaned or missing promotion derived lineage");
        return unresolved;
    }
    static string? AuditPromotionId(string detail)
    {
        Require(detail is not null&&Encoding.UTF8.GetByteCount(detail)<=CatalogPromotionProvisionContract.MaximumRequestBytes,
            "bounded promotion audit required");
        using var doc=JsonDocument.Parse(detail,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=64});
        return doc.RootElement.GetProperty("promotionId").GetString();
    }
}
