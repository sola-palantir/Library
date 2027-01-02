using Microsoft.EntityFrameworkCore;

namespace Library.Api;

// Private catalog ledger: raw history/receipt are never returned through the
// ordinary job or derived lineage listing. The independent admin config and
// exact user approval precede publisher receipt acceptance.
public sealed class CatalogPromotionRecord
{
    public string PromotionId {get;set;}="";
    public long SourceAssetId {get;set;}
    public long SourceCopyId {get;set;}
    public string HistorySha256 {get;set;}="";
    public string PlanSha256 {get;set;}="";
    public string CandidateReceiptSha256 {get;set;}="";
    public string LibraryRootId {get;set;}="";
    public string Destination {get;set;}="";
    public string HistoryJson {get;set;}="";
    public string PlanJson {get;set;}="";
    public string PublisherPublicKeySpki {get;set;}="";
    public string? ProvisionAuthoritySha256 {get;set;}
    public string? ReviewAccessRequestSha256 {get;set;}
    public string? LocalEvidenceSha256 {get;set;}
    public DateTime ApprovedUtc {get;set;}
    public string Status {get;set;}="approved";
    public int Revision {get;set;}=1;
    public string? SignedPublicationSha256 {get;set;}
    public string? SignedPublicationJson {get;set;}
    public DateTime? AcceptedUtc {get;set;}
    public long? OutputAssetId {get;set;}
    public long? OutputCopyId {get;set;}
    public string? ReviewReason {get;set;}
}

internal sealed class CatalogPromotionNativeAdmissionRecord
{
    public string PromotionId {get;set;}="";
    public string Status {get;set;}="";
    public string PlanSha256 {get;set;}="";
    public string AuthoritySha256 {get;set;}="";
    public string RequestSha256 {get;set;}="";
    public string RequestJson {get;set;}="";
    public string ReceiptJson {get;set;}="";
    public DateTime AcceptedUtc {get;set;}
}

internal static class CatalogPromotionLedger
{
    internal const string Kind="strict-native-candidate-library-copy-v1";
    const string StateCheck="(Status='approved' AND Revision=1 AND SignedPublicationSha256 IS NULL AND SignedPublicationJson IS NULL AND AcceptedUtc IS NULL AND OutputAssetId IS NULL AND OutputCopyId IS NULL AND ReviewReason IS NULL) OR (Status='completed' AND Revision=2 AND SignedPublicationSha256 IS NOT NULL AND SignedPublicationJson IS NOT NULL AND AcceptedUtc IS NOT NULL AND OutputAssetId IS NOT NULL AND OutputCopyId IS NOT NULL AND OutputAssetId<>SourceAssetId AND OutputCopyId<>SourceCopyId AND ReviewReason IS NULL) OR (Status='review-required' AND Revision=2 AND SignedPublicationSha256 IS NULL AND SignedPublicationJson IS NULL AND AcceptedUtc IS NULL AND OutputAssetId IS NULL AND OutputCopyId IS NULL AND ReviewReason IS NOT NULL)";
    const string AuthorityCheck="(ProvisionAuthoritySha256 IS NULL AND ReviewAccessRequestSha256 IS NULL AND LocalEvidenceSha256 IS NULL) OR (ProvisionAuthoritySha256 IS NOT NULL AND ReviewAccessRequestSha256 IS NOT NULL AND LocalEvidenceSha256 IS NOT NULL)";
    const string AdmissionCheck="Status IN ('started','cancelled-before-start')";
    internal static void Configure(ModelBuilder b)
    {
        var t=b.Entity<CatalogPromotionRecord>();
        t.ToTable("CatalogPromotions",v=>{v.HasCheckConstraint("CK_CatalogPromotionState",StateCheck);v.HasCheckConstraint("CK_CatalogPromotionAuthority",AuthorityCheck);v.HasTrigger("CatalogPromotionImmutable");v.HasTrigger("CatalogPromotionNoDelete");});
        t.HasKey(x=>x.PromotionId);t.HasIndex(x=>x.SourceAssetId).IsUnique();t.HasIndex(x=>x.SourceCopyId).IsUnique();
        t.HasIndex(x=>x.HistorySha256).IsUnique();t.HasIndex(x=>x.PlanSha256).IsUnique();t.HasIndex(x=>x.CandidateReceiptSha256).IsUnique();
        t.HasIndex(x=>new{x.LibraryRootId,x.Destination}).IsUnique();t.Property(x=>x.LibraryRootId).UseCollation("NOCASE");t.Property(x=>x.Destination).UseCollation("NOCASE");
        t.HasIndex(x=>x.SignedPublicationSha256).IsUnique();t.HasIndex(x=>x.OutputAssetId).IsUnique();t.HasIndex(x=>x.OutputCopyId).IsUnique();
        t.Property(x=>x.Revision).IsConcurrencyToken();
        t.HasOne<Asset>().WithMany().HasForeignKey(x=>x.SourceAssetId).OnDelete(DeleteBehavior.Restrict);
        t.HasOne<PhysicalCopy>().WithMany().HasForeignKey(x=>x.SourceCopyId).OnDelete(DeleteBehavior.Restrict);
        t.HasOne<Asset>().WithMany().HasForeignKey(x=>x.OutputAssetId).OnDelete(DeleteBehavior.Restrict);
        t.HasOne<PhysicalCopy>().WithMany().HasForeignKey(x=>x.OutputCopyId).OnDelete(DeleteBehavior.Restrict);
        var admission=b.Entity<CatalogPromotionNativeAdmissionRecord>();
        admission.ToTable("CatalogPromotionNativeAdmissions",v=>{v.HasCheckConstraint("CK_CatalogPromotionNativeAdmission",AdmissionCheck);v.HasTrigger("CatalogPromotionNativeAdmissionNoDelete");v.HasTrigger("CatalogPromotionNativeAdmissionNoUpdate");});
        admission.HasKey(x=>x.PromotionId);admission.HasIndex(x=>x.RequestSha256).IsUnique();
        admission.HasOne<CatalogPromotionRecord>().WithMany().HasForeignKey(x=>x.PromotionId).OnDelete(DeleteBehavior.Restrict);
    }
    internal const string SchemaSql="""
        CREATE TABLE IF NOT EXISTS CatalogPromotions (
            PromotionId TEXT NOT NULL PRIMARY KEY, SourceAssetId INTEGER NOT NULL REFERENCES Assets(Id),
            SourceCopyId INTEGER NOT NULL REFERENCES Copies(Id), HistorySha256 TEXT NOT NULL, PlanSha256 TEXT NOT NULL,
            CandidateReceiptSha256 TEXT NOT NULL, LibraryRootId TEXT COLLATE NOCASE NOT NULL, Destination TEXT COLLATE NOCASE NOT NULL,
            HistoryJson TEXT NOT NULL, PlanJson TEXT NOT NULL, PublisherPublicKeySpki TEXT NOT NULL,
            ProvisionAuthoritySha256 TEXT NULL, ReviewAccessRequestSha256 TEXT NULL, LocalEvidenceSha256 TEXT NULL,
            ApprovedUtc TEXT NOT NULL, Status TEXT NOT NULL, Revision INTEGER NOT NULL,
            SignedPublicationSha256 TEXT NULL, SignedPublicationJson TEXT NULL, AcceptedUtc TEXT NULL,
            OutputAssetId INTEGER NULL REFERENCES Assets(Id), OutputCopyId INTEGER NULL REFERENCES Copies(Id), ReviewReason TEXT NULL,
            CONSTRAINT CK_CatalogPromotionState CHECK (
        """+StateCheck+"""
        ), CONSTRAINT CK_CatalogPromotionAuthority CHECK (
        """+AuthorityCheck+"""
        ));
        CREATE UNIQUE INDEX IF NOT EXISTS IX_CatalogPromotions_SourceAssetId ON CatalogPromotions(SourceAssetId);
        CREATE UNIQUE INDEX IF NOT EXISTS IX_CatalogPromotions_SourceCopyId ON CatalogPromotions(SourceCopyId);
        CREATE UNIQUE INDEX IF NOT EXISTS IX_CatalogPromotions_HistorySha256 ON CatalogPromotions(HistorySha256);
        CREATE UNIQUE INDEX IF NOT EXISTS IX_CatalogPromotions_PlanSha256 ON CatalogPromotions(PlanSha256);
        CREATE UNIQUE INDEX IF NOT EXISTS IX_CatalogPromotions_CandidateReceiptSha256 ON CatalogPromotions(CandidateReceiptSha256);
        CREATE UNIQUE INDEX IF NOT EXISTS IX_CatalogPromotions_LibraryRootId_Destination ON CatalogPromotions(LibraryRootId,Destination);
        CREATE UNIQUE INDEX IF NOT EXISTS IX_CatalogPromotions_SignedPublicationSha256 ON CatalogPromotions(SignedPublicationSha256);
        CREATE UNIQUE INDEX IF NOT EXISTS IX_CatalogPromotions_OutputAssetId ON CatalogPromotions(OutputAssetId);
        CREATE UNIQUE INDEX IF NOT EXISTS IX_CatalogPromotions_OutputCopyId ON CatalogPromotions(OutputCopyId);
        CREATE TRIGGER IF NOT EXISTS CatalogPromotionNoDelete BEFORE DELETE ON CatalogPromotions
        BEGIN SELECT RAISE(ABORT,'Catalog promotion lineage is immutable'); END;
        CREATE TRIGGER IF NOT EXISTS CatalogPromotionImmutable BEFORE UPDATE ON CatalogPromotions
        WHEN OLD.Status<>'approved' OR NEW.Revision<>2 OR NEW.Status NOT IN ('completed','review-required') OR
          OLD.PromotionId<>NEW.PromotionId OR OLD.SourceAssetId<>NEW.SourceAssetId OR OLD.SourceCopyId<>NEW.SourceCopyId OR
          OLD.HistorySha256<>NEW.HistorySha256 OR OLD.PlanSha256<>NEW.PlanSha256 OR OLD.CandidateReceiptSha256<>NEW.CandidateReceiptSha256 OR
          OLD.LibraryRootId COLLATE BINARY<>NEW.LibraryRootId OR OLD.Destination COLLATE BINARY<>NEW.Destination OR OLD.HistoryJson<>NEW.HistoryJson OR
          OLD.PlanJson<>NEW.PlanJson OR OLD.PublisherPublicKeySpki<>NEW.PublisherPublicKeySpki OR OLD.ApprovedUtc<>NEW.ApprovedUtc OR
          OLD.ProvisionAuthoritySha256 IS NOT NEW.ProvisionAuthoritySha256 OR OLD.ReviewAccessRequestSha256 IS NOT NEW.ReviewAccessRequestSha256 OR OLD.LocalEvidenceSha256 IS NOT NEW.LocalEvidenceSha256
        BEGIN SELECT RAISE(ABORT,'Catalog promotion approval is immutable'); END;
        CREATE TABLE IF NOT EXISTS CatalogPromotionNativeAdmissions (
          PromotionId TEXT NOT NULL PRIMARY KEY REFERENCES CatalogPromotions(PromotionId), Status TEXT NOT NULL,
          PlanSha256 TEXT NOT NULL, AuthoritySha256 TEXT NOT NULL, RequestSha256 TEXT NOT NULL,
          RequestJson TEXT NOT NULL, ReceiptJson TEXT NOT NULL, AcceptedUtc TEXT NOT NULL,
          CONSTRAINT CK_CatalogPromotionNativeAdmission CHECK (Status IN ('started','cancelled-before-start')));
        CREATE UNIQUE INDEX IF NOT EXISTS IX_CatalogPromotionNativeAdmissions_RequestSha256 ON CatalogPromotionNativeAdmissions(RequestSha256);
        CREATE TRIGGER IF NOT EXISTS CatalogPromotionNativeAdmissionNoDelete BEFORE DELETE ON CatalogPromotionNativeAdmissions
        BEGIN SELECT RAISE(ABORT,'Native promotion admission is immutable'); END;
        CREATE TRIGGER IF NOT EXISTS CatalogPromotionNativeAdmissionNoUpdate BEFORE UPDATE ON CatalogPromotionNativeAdmissions
        BEGIN SELECT RAISE(ABORT,'Native promotion admission is immutable'); END;
        CREATE TRIGGER IF NOT EXISTS CatalogPromotionAuditNoUpdate BEFORE UPDATE ON History WHEN OLD.Action LIKE 'catalog-candidate-promotion-%'
        BEGIN SELECT RAISE(ABORT,'Catalog promotion audit is append only'); END;
        CREATE TRIGGER IF NOT EXISTS CatalogPromotionAuditNoDelete BEFORE DELETE ON History WHEN OLD.Action LIKE 'catalog-candidate-promotion-%'
        BEGIN SELECT RAISE(ABORT,'Catalog promotion audit is append only'); END;
        """;
    internal static async Task RefuseArchiveOrCopy(Catalog db,long assetId,CancellationToken ct=default)
    {
        if(await db.DerivedAssets.AnyAsync(x=>x.OutputAssetId==assetId&&x.Kind==Kind,ct)||
            await db.CatalogPromotions.AnyAsync(x=>x.OutputAssetId==assetId,ct))
            throw new InvalidOperationException("Promoted native candidate is library-only; separate archive or further copy review is required.");
    }
}
