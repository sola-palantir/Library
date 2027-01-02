using System.Text.Json;
using Library.Api;
using Library.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Library.Tests;

public sealed partial class NativeCandidateTerminalTests
{
    // Deliberate corruption of isolated invented test catalog only. Restore
    // exact guard SQL after altering rows to prove data validation is not
    // merely name/definition verification.
    static void TamperPromotion(Catalog db,string trigger,string mutation)
    {
        var sql=db.Database.SqlQueryRaw<string>("SELECT sql AS Value FROM sqlite_schema WHERE type='trigger' AND name={0}",trigger).Single();
        db.Database.OpenConnection();
        try
        {
            using var command=db.Database.GetDbConnection().CreateCommand();
            // Fixed invented test SQL and the exact original trigger only.
            command.CommandText="DROP TRIGGER "+trigger+";"+mutation+";"+sql+";";command.ExecuteNonQuery();
        }
        finally{db.Database.CloseConnection();}
    }
    [Theory]
    [InlineData("receipt")]
    [InlineData("output")]
    [InlineData("lineage")]
    [InlineData("audit-missing")]
    [InlineData("audit-duplicate")]
    public async Task HistoricalCompletedPromotionMustRevalidateEveryTerminalProjection(string fault)
    {
        using var f=await PromotionFixture.Create();await f.Service.Approve(f.CopyId,f.Approval);
        using(var db=f.Database.CreateDbContext())
        {
            Assert.Equal(1,await Deployment.UnresolvedPromotions(db));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>Deployment.Quiesce(db,f.Options));
            Assert.False(Deployment.Paused(f.Options));
        }
        f.At=f.At.AddSeconds(1);
        var completed=await f.Service.Complete(f.CopyId,f.Signed());
        using(var db=f.Database.CreateDbContext())
        {
            Assert.Equal(0,await Deployment.UnresolvedPromotions(db));
            switch(fault)
            {
                case "receipt":TamperPromotion(db,"CatalogPromotionImmutable","UPDATE CatalogPromotions SET SignedPublicationJson='{}'");break;
                case "output":db.Database.ExecuteSqlRaw("UPDATE Copies SET Sha256='changed' WHERE Id={0}",completed.OutputCopyId!.Value);break;
                case "lineage":TamperPromotion(db,"derived_no_update","UPDATE DerivedAssets SET Evidence='{}'");break;
                case "audit-missing":TamperPromotion(db,"CatalogPromotionAuditNoDelete","DELETE FROM History WHERE Action='catalog-candidate-promotion-completed'");break;
                case "audit-duplicate":db.Database.ExecuteSqlRaw("INSERT INTO History(AtUtc,Action,Detail) SELECT AtUtc,Action,Detail FROM History WHERE Action='catalog-candidate-promotion-completed'");break;
            }
            PromotionMaintenanceIntegrity.VerifyGuards(db); // exact original definitions restored
            Assert.ThrowsAny<Exception>(()=>PromotionMaintenanceIntegrity.Validate(db));
            await Assert.ThrowsAnyAsync<Exception>(()=>Deployment.Quiesce(db,f.Options));
            Assert.False(Deployment.Paused(f.Options));
        }
        SqliteConnection.ClearAllPools();
        Assert.ThrowsAny<Exception>(()=>Deployment.OfflinePromotionReadiness(f.Database.Home));
        Deployment.Pause(f.Options);var target=Path.Combine(f.Database.Home,"invented-backup");Directory.CreateDirectory(target);
        Assert.ThrowsAny<Exception>(()=>Deployment.Snapshot(f.Database.Home,target));Assert.Empty(Directory.GetFileSystemEntries(target));
    }
    [Theory]
    [InlineData("request")]
    [InlineData("receipt")]
    [InlineData("time")]
    [InlineData("audit")]
    [InlineData("lease")]
    public async Task HistoricalCancellationMustBeExactCanonicalAdmissionAndAudit(string fault)
    {
        if(!OperatingSystem.IsLinux())return;
        using var f=await PromotionFixture.Create(ordinaryDestination:true);f.Options.CatalogPromotion=null;
        var request=OrdinaryRequest(f);f.Options.Roots=[];var service=Dynamic(f);
        await using(var app=await OrdinaryPromotionHost(f,service))
        {
            int port=new Uri(app.Urls.Single()).Port;
            var authority=await OrdinaryCatalogPromotionAdmin.ProvisionAsync(request,f.Database.Home,PromotionContainer[..12],port,default);
            f.At=DateTimeOffset.UtcNow;
            await service.Approve(f.CopyId,f.Approval);
            _=await CatalogPromotionNativeAdmission.AdmitAsync(Admission(request,authority,CatalogPromotionNativeAdmissionContract.Cancel),
                f.Database.Home,PromotionContainer[..12],port,default);
            await app.StopAsync();
        }
        using(var db=f.Database.CreateDbContext())
        {
            Assert.Equal(0,await Deployment.UnresolvedPromotions(db));
            // An independently validated completed cancellation does not
            // depend on active access, unexpired plan, or native path.
            switch(fault)
            {
                case "request":TamperPromotion(db,"CatalogPromotionNativeAdmissionNoUpdate","UPDATE CatalogPromotionNativeAdmissions SET RequestJson='{}'");break;
                case "receipt":TamperPromotion(db,"CatalogPromotionNativeAdmissionNoUpdate","UPDATE CatalogPromotionNativeAdmissions SET ReceiptJson='{}'");break;
                case "time":TamperPromotion(db,"CatalogPromotionNativeAdmissionNoUpdate","UPDATE CatalogPromotionNativeAdmissions SET AcceptedUtc='2000-01-01'");break;
                case "audit":TamperPromotion(db,"CatalogPromotionAuditNoDelete","DELETE FROM History WHERE Action='catalog-candidate-promotion-native-cancelled-before-start'");break;
                case "lease":var row=db.CatalogPromotions.Single();db.ProcessingLeases.Add(new(){SourceAssetId=row.SourceAssetId,JobId=row.PromotionId});db.SaveChanges();break;
            }
            PromotionMaintenanceIntegrity.VerifyGuards(db);
            Assert.ThrowsAny<Exception>(()=>PromotionMaintenanceIntegrity.Validate(db));
            await Assert.ThrowsAnyAsync<Exception>(()=>Deployment.Quiesce(db,f.Options));
            Assert.False(Deployment.Paused(f.Options));
        }
        SqliteConnection.ClearAllPools();
        Assert.ThrowsAny<Exception>(()=>Deployment.OfflinePromotionReadiness(f.Database.Home));
    }
    [Theory]
    [InlineData("missing")]
    [InlineData("damaged")]
    public async Task OrdinaryCompletedMaintenanceRequiresExactHistoricalAdministrativeReadback(string fault)
    {
        if(!OperatingSystem.IsLinux())return;
        using var f=await PromotionFixture.Create(ordinaryDestination:true);f.Options.CatalogPromotion=null;
        var request=OrdinaryRequest(f);f.Options.Roots=[];var service=Dynamic(f);
        await using(var app=await OrdinaryPromotionHost(f,service))
        {
            int port=new Uri(app.Urls.Single()).Port;
            var authority=await OrdinaryCatalogPromotionAdmin.ProvisionAsync(request,f.Database.Home,PromotionContainer[..12],port,default);
            f.At=DateTimeOffset.UtcNow;await service.Approve(f.CopyId,f.Approval);
            var started=await CatalogPromotionNativeAdmission.AdmitAsync(Admission(request,authority,CatalogPromotionNativeAdmissionContract.Start),
                f.Database.Home,PromotionContainer[..12],port,default);
            // Generated structural publication/attestation only; no native
            // copy or externally authorized receipt. Real Windows/Manager
            // qualification remains separate.
            f.At=DateTimeOffset.UtcNow.AddSeconds(1);var signed=f.Signed();var publication=signed.Publication;
            var admin=new CatalogPromotionCompletionRequest(1,CatalogPromotionCompletionContract.Scope,request.Plan.PromotionId,
                authority,request.LocalEvidence,D(started),H('9'),signed,publication.Original,publication.Staged,publication.Published,
                publication.LibraryDirectoryIdentitySha256!,publication.IntentSha256,publication.VerifiedSha256,publication.CompletedSha256,f.At);
            var completed=await service.CompleteAdmin(admin,default);Assert.Equal("completed",completed.Status);
            await app.StopAsync();
        }
        using(var db=f.Database.CreateDbContext())
        {
            Assert.Equal(0,await Deployment.UnresolvedPromotions(db));
            if(fault=="missing")TamperPromotion(db,"CatalogPromotionAuditNoDelete","DELETE FROM History WHERE Action='catalog-candidate-promotion-admin-readback'");
            else TamperPromotion(db,"CatalogPromotionAuditNoUpdate","UPDATE History SET Detail='{}' WHERE Action='catalog-candidate-promotion-admin-readback'");
            PromotionMaintenanceIntegrity.VerifyGuards(db);
            Assert.ThrowsAny<Exception>(()=>PromotionMaintenanceIntegrity.Validate(db));
            await Assert.ThrowsAnyAsync<Exception>(()=>Deployment.Quiesce(db,f.Options));Assert.False(Deployment.Paused(f.Options));
        }
    }
    [Theory]
    [InlineData("DROP TRIGGER CatalogPromotionNativeAdmissionNoUpdate; CREATE TRIGGER CatalogPromotionNativeAdmissionNoUpdate BEFORE UPDATE ON CatalogPromotionNativeAdmissions BEGIN SELECT 1; END;")]
    [InlineData("DROP INDEX IX_CatalogPromotions_SourceAssetId; CREATE INDEX IX_CatalogPromotions_SourceAssetId ON CatalogPromotions(SourceAssetId);")]
    [InlineData("CREATE TRIGGER BadPromotionGuard AFTER INSERT ON CatalogPromotions BEGIN SELECT 1; END;")]
    public void SchemaSevenExactGuardDefinitionsCannotBeReplacedOrSilentlyRepaired(string sql)
    {
        using var fixture=new PromotionDb();using var db=fixture.CreateDbContext();
        PromotionMaintenanceIntegrity.VerifyGuards(db);
        db.Database.ExecuteSqlRaw(sql);
        Assert.Throws<InvalidDataException>(()=>PromotionMaintenanceIntegrity.VerifyGuards(db));
        Assert.Throws<InvalidDataException>(()=>CatalogSchema.Initialize(db));
        Assert.Throws<InvalidDataException>(()=>PromotionMaintenanceIntegrity.VerifyGuards(db));
        Assert.False(Deployment.Paused(new(){DataPath=fixture.Home}));
    }
    [Fact]
    public void CurrentEmptyOrDowngradedPromotionSchemaCannotBeSilentlyRecreated()
    {
        using var fixture=new PromotionDb();using var db=fixture.CreateDbContext();
        db.Database.ExecuteSqlRaw("PRAGMA user_version=6;");
        Assert.Throws<InvalidDataException>(()=>CatalogSchema.Initialize(db));
        db.Database.ExecuteSqlRaw("PRAGMA user_version=7;");
        PromotionMaintenanceIntegrity.VerifyGuards(db);
        string folder=Path.Combine(fixture.Home,"empty-current");Directory.CreateDirectory(folder);
        using var empty=new Catalog(new DbContextOptionsBuilder<Catalog>().UseSqlite("Data Source="+Path.Combine(folder,"catalog.db")+";Pooling=False").Options);
        empty.Database.ExecuteSqlRaw("PRAGMA user_version=7;");
        Assert.Throws<InvalidDataException>(()=>CatalogSchema.Initialize(empty));
        Assert.Equal(0,empty.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_schema WHERE type='table'").Single());
    }
    [Fact]
    public async Task ExactHistoricalLegacyCompletedPromotionCanBeInspectedAndSnapshottedReadOnly()
    {
        using var f=await PromotionFixture.Create();await f.Service.Approve(f.CopyId,f.Approval);
        f.At=f.At.AddSeconds(1);await f.Service.Complete(f.CopyId,f.Signed());
        using(var db=f.Database.CreateDbContext())Assert.Equal(0,await Deployment.UnresolvedPromotions(db));
        var original=Path.Combine(f.Database.Home,"catalog.db");string originalHash=Library.Manager.Bundle.HashFile(original);
        var offline=JsonSerializer.SerializeToElement(Deployment.OfflinePromotionReadiness(f.Database.Home));
        Assert.Equal(0,offline.GetProperty("unresolvedPromotions").GetInt32());Assert.Equal(originalHash,offline.GetProperty("sha256").GetString());
        Deployment.Pause(f.Options);var target=Path.Combine(f.Database.Home,"invented-backup");Directory.CreateDirectory(target);
        Deployment.Snapshot(f.Database.Home,target);
        Assert.Equal(originalHash,Library.Manager.Bundle.HashFile(original));
        var restored=JsonSerializer.SerializeToElement(Deployment.OfflinePromotionReadiness(target));
        Assert.Equal(0,restored.GetProperty("unresolvedPromotions").GetInt32());
    }
}
