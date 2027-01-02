using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Api;
using Library.Execution;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Library.Tests;

public sealed partial class NativeCandidateTerminalTests
{
    sealed class PromotionDb:IDbContextFactory<Catalog>,IDisposable
    {
        readonly string home=Path.Combine(Path.GetTempPath(),"catalog-promotion-api-"+Id());
        public string Home=>home;
        public PromotionDb()
        {
            Directory.CreateDirectory(home);using var db=CreateDbContext();CatalogSchema.Initialize(db);
            // Advance IDs so the next actual catalog scan matches the existing
            // independently signed structural worker receipt fixture (101,201).
            db.Titles.Add(new Title{Id=100,Name="Unrelated invented title"});db.SaveChanges();
            db.Editions.Add(new Edition{Id=100,TitleId=100});db.SaveChanges();
            db.Assets.Add(new Asset{Id=100,EditionId=100,FileName="unrelated.mkv",Bytes=1});db.SaveChanges();
            db.Copies.Add(new PhysicalCopy{Id=200,AssetId=100,RootId="unrelated",RelativePath="unrelated.mkv",Bytes=1});db.SaveChanges();
        }
        public Catalog CreateDbContext()=>new(new DbContextOptionsBuilder<Catalog>().UseSqlite("Data Source="+Path.Combine(home,"catalog.db")+";Pooling=False;Foreign Keys=True").Options);
        public void Dispose()=>Directory.Delete(home,true);
    }
    sealed class PromotionFixture:IDisposable
    {
        public PromotionDb Database{get;}
        public ReadOnlyReview Review{get;}
        public LibraryOptions Options{get;}
        public CatalogPromotionProvisioning Provision{get;}
        public ReadOnlyConnection? Connection{get;}
        public InstalledReviewAccessProvisionRequest? AccessRequest{get;}
        public ECDsa Publisher{get;}=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public DateTimeOffset At;
        public CatalogPromotionService Service{get;}
        PromotionFixture(PromotionDb db,ReadOnlyReview review,LibraryOptions options,CatalogPromotionProvisioning provision,ECDsa publisher,DateTimeOffset now,ReadOnlyConnection? connection,InstalledReviewAccessProvisionRequest? accessRequest)
        {Database=db;Review=review;Options=options;Provision=provision;Publisher.Dispose();Publisher=publisher;At=now;Connection=connection;AccessRequest=accessRequest;Service=new(options,db,review,()=>At);}
        public static async Task<PromotionFixture> Create(bool ordinaryDestination=false)
        {
            using var queue=new TempDb();using var worker=ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var prepared=PrepareLong(queue.Store,worker,directSource:true);var command=prepared.Binding.Command;var challenge=prepared.Payload.Challenge;
            long seq=0,rev=0;var at=Now;
            foreach(var phase in ReproofPhases){at=at.AddSeconds(1);rev=queue.Store.ReportReceiptVerification(challenge,Heartbeat(challenge,++seq,phase),at).State.Revision;}
            var signed=SignedJson(prepared.Payload,worker);at=at.AddSeconds(1);
            var accepted=queue.Store.AcceptTerminalReceipt(signed,rev,at).CompletedCandidate!;
            var historyProof=NativeCandidateQueueStore.ReadCompletedTerminalEvidence(queue.Pathname,queue.Witness,new(queue.Store.InstanceId,command.JobId,D(command),Raw(signed)));
            var db=new PromotionDb();var publisher=ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var actualNow=DateTimeOffset.UtcNow;var root=@"C:\Invented-Promotion-Source";
            var grant=new ReviewSessionOptions(Id(),root,"http://127.0.0.1:5090",H('b'),actualNow.AddMinutes(-1),actualNow.AddMinutes(8));
            const string libraryPath=@"D:\Invented-Promotion-Library";
            string libraryId=ordinaryDestination?CatalogPromotionProvisionContract.LibraryRootId(libraryPath):"library-a";
            var options=new LibraryOptions{ExecutionBackend=ExecutionMode.Windows,DataPath=db.Home,ReviewSession=grant,Roots=[new(libraryId,"Generated library","/invented",libraryPath,"library")]};
            ReadOnlyConnection? connection=null;InstalledReviewAccessProvisionRequest? access=null;
            if(ordinaryDestination)
            {
                var install=Id();var profile=new ReviewConnectionProfile(Id(),root,"http://127.0.0.1:5090",DerivedMedia.Digest(H('a')),actualNow.AddMinutes(-1),actualNow.AddMinutes(8));
                access=new(1,InstalledReviewAccess.Scope,install,H('1'),PromotionContainer,$"library-{install}-{Id()}-data","sha256:"+H('2'),5090,profile,InstalledReviewAccess.Digest(profile));
                // Actual dynamic ordinary tests on Linux use the real protected
                // generation chain + connected lease. Windows structural tests
                // never claim native Linux storage authority.
                if(OperatingSystem.IsLinux())
                {
                    options.ReviewSession=null;var storage=new OrdinaryReviewAccessStorage(db.Home,PromotionContainer[..12]);
                    storage.Create(access,InstalledReviewAccess.Digest(access),actualNow);
                    connection=new ReadOnlyConnection(options,db,storage);await connection.Connect(root,default);
                    Assert.Equal(InstalledReviewAccess.Digest(access),connection.ActiveInstalledRequestSha256);
                }
            }
            var review=new ReadOnlyReview(options,db,connection);
            try
            {
                await review.Poll(default);await review.Queue(root,default);var scan=(await review.Poll(default))!;
                var source=command.SourceReview.Review.Source;
                var probe=JsonSerializer.SerializeToElement(new{format=new{format_name="matroska,webm",duration="120.0"},chapters=Array.Empty<object>(),
                    streams=new object[]{new{index=0,codec_type="video",codec_name="h264",pix_fmt="yuv420p",field_order="progressive",width=1920,height=1080,
                        sample_aspect_ratio="1:1",r_frame_rate="24/1",color_range="tv",color_primaries="unknown",color_transfer="unknown",color_space="unknown"},
                        new{index=1,codec_type="audio",codec_name="pcm_s16le"}}});
                await review.Accept(new(scan.Id,scan.SessionId,scan.RootId,[new(source.RelativePath,source.Observation,probe)],"ffprobe version invented"),default);
                var cr=command.SourceReview.Review;
                var current=await review.SelectCandidate(new(cr.SourceCopyId,cr.SourceAssetId,command.Profile,cr.OriginalLanguages,cr.Tracks,true,scan.Id),default);
                var history=new CatalogPromotionHistory(1,historyProof.QueueInstanceId,historyProof.WitnessGeneration,historyProof.WitnessStateSha256,H('9'),
                    challenge.InvocationSha256,current.Selection,current.SelectionSha256,accepted.SignedReceiptSha256,historyProof.SignedReceiptJson,
                    historyProof.PairedPublicKeySpki,accepted.AcceptedUtc);
                string key=Convert.ToBase64String(publisher.ExportSubjectPublicKeyInfo()),historySha=D(history);
                var plan=CatalogCandidatePromotionContract.Prepare(history,historySha,Id(),libraryId,
                    CatalogCandidatePromotionContract.LibraryRootMapping(libraryId,options.Roots.Single().WindowsPath),key,actualNow,actualNow.AddMinutes(5),ordinaryDestination?H('c'):null);
                var provision=new CatalogPromotionProvisioning(history,historySha,plan,D(plan),key);options.CatalogPromotion=provision;
                return new(db,review,options,provision,publisher,actualNow,connection,access);
            }
            catch{review.Dispose();publisher.Dispose();db.Dispose();throw;}
        }
        public long CopyId=>Provision.History.Selection.CopyId;
        public CatalogPromotionApprovalRequest Approval=>new(Provision.PlanSha256,0);
        public CatalogPromotionSignedPublication Signed(ECDsa? key=null,Func<CatalogPromotionPublication,CatalogPromotionPublication>? modify=null)
        {
            var p=Provision.Plan;var result=new CatalogPromotionPublication(1,Provision.PlanSha256,p.HistorySha256,p.SelectionSha256,p.CandidateReceiptSha256,H('5'),
                p.Original,p.Staged,new(p.LibraryRootId,p.Destination,new(p.Staged.Observation.Bytes,10,"999:1:2"),p.Staged.Sha256),H('6'),H('7'),H('8'),At,true,true,true,LibraryDirectoryIdentitySha256:p.LibraryDirectoryIdentitySha256);
            if(modify is not null)result=modify(result);
            return new(result,Convert.ToBase64String((key??Publisher).SignData(Encoding.UTF8.GetBytes(Json(result)),HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
        }
        public void Dispose(){Publisher.Dispose();Review.Dispose();Database.Dispose();}
    }
    static async Task<WebApplication> PromotionHost(CatalogPromotionService service)
    {
        var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{Args=[]});builder.WebHost.UseKestrelCore();
        builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));builder.Services.AddRouting();builder.Services.AddSingleton(service);
        var app=builder.Build();app.Use(async(ctx,next)=>{try{await next();}catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or DbUpdateException or JsonException){ctx.Response.StatusCode=409;}});
        app.MapCatalogCandidatePromotion();await app.StartAsync();return app;
    }
    static HttpClient PromotionClient(WebApplication app)=>new(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=new Uri(app.Urls.Single()),Timeout=TimeSpan.FromSeconds(10)};
    static StringContent PromotionBody<T>(T value)=>new(Json(value),Encoding.UTF8,"application/json");
    static async Task<CatalogPromotionView> PromotionRead(HttpResponseMessage response,HttpStatusCode expected)
    {
        Assert.Equal(expected,response.StatusCode);return JsonSerializer.Deserialize<CatalogPromotionView>(await response.Content.ReadAsStringAsync(),ExecutionContract.Json)!;
    }

    [Fact]
    public async Task PromotionActualLoopbackEndpointsDefaultDisabledAndExactOneUseSignedLibraryImport()
    {
        using var f=await PromotionFixture.Create();string route=$"/api/media/candidate-promotion/{f.CopyId}";
        await using(var disabled=await PromotionHost(new CatalogPromotionService(new(){ExecutionBackend=ExecutionMode.Windows},f.Database,f.Review)))
        {
            using var http=PromotionClient(disabled);
            Assert.Equal(HttpStatusCode.NotFound,(await http.GetAsync(route)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,(await http.PostAsync(route+"/approve",PromotionBody(f.Approval))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,(await http.PostAsync(route+"/complete",PromotionBody(f.Signed()))).StatusCode);
            await disabled.StopAsync();
        }
        await using var app=await PromotionHost(f.Service);using var client=PromotionClient(app);
        try
        {
            Assert.Equal(HttpStatusCode.NotFound,(await client.GetAsync(route+"9")).StatusCode);
            using var preview=await client.GetAsync(route);string viewJson=await preview.Content.ReadAsStringAsync();
            var view=await PromotionRead(preview,HttpStatusCode.OK);
            Assert.Equal("review",view.Status);Assert.Equal(0,view.Revision);Assert.True(view.ApprovalAllowed);
            Assert.DoesNotContain(f.Provision.PublisherPublicKeySpki,viewJson);Assert.DoesNotContain("signedReceiptJson",viewJson);Assert.DoesNotContain("windowsPath",viewJson);
            Assert.Equal(HttpStatusCode.Conflict,(await client.PostAsync(route+"/complete",PromotionBody(f.Signed()))).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict,(await client.PostAsync(route+"/approve",PromotionBody(f.Approval with{PlanSha256=H('e')}))).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict,(await client.PostAsync(route+"/approve",PromotionBody(new{planSha256=f.Provision.PlanSha256,expectedRevision=0,path="invented"}))).StatusCode);
            var approved=await PromotionRead(await client.PostAsync(route+"/approve",PromotionBody(f.Approval)),HttpStatusCode.OK);
            Assert.Equal("approved",approved.Status);Assert.Equal(1,approved.Revision);Assert.False(approved.ApprovalAllowed);
            Assert.Equal(HttpStatusCode.Conflict,(await client.PostAsync(route+"/approve",PromotionBody(f.Approval))).StatusCode);
            using var foreign=ECDsa.Create(ECCurve.NamedCurves.nistP256);
            f.At=f.At.AddSeconds(1);
            Assert.Equal(HttpStatusCode.Conflict,(await client.PostAsync(route+"/complete",PromotionBody(f.Signed(foreign)))).StatusCode);
            using(var db=f.Database.CreateDbContext()){Assert.Single(db.ProcessingLeases);Assert.Equal(2,db.Assets.Count());Assert.Empty(db.DerivedAssets);}
            var signed=f.Signed();var completed=await PromotionRead(await client.PostAsync(route+"/complete",PromotionBody(signed)),HttpStatusCode.OK);
            Assert.Equal("completed",completed.Status);Assert.Equal(2,completed.Revision);Assert.False(completed.ArchiveEligible);Assert.False(completed.Executable);
            Assert.True(completed.PreserveOriginal);Assert.True(completed.PreserveStaged);
            using(var db=f.Database.CreateDbContext())
            {
                var row=db.CatalogPromotions.Single();Assert.Equal(D(signed),row.SignedPublicationSha256);
                var source=db.Copies.Single(x=>x.Id==f.CopyId);Assert.Null(source.Sha256);Assert.Equal("observed",source.State);
                var copy=db.Copies.Single(x=>x.Id==completed.OutputCopyId);Assert.Equal("library",copy.Role);Assert.Equal("verified",copy.State);
                Assert.Equal(f.Provision.Plan.Staged.Sha256,copy.Sha256);Assert.NotEqual(source.AssetId,copy.AssetId);
                Assert.Equal(completed.OutputAssetId,copy.AssetId);Assert.Empty(db.ProcessingLeases);Assert.Equal(3,db.Assets.Count());Assert.Equal(3,db.Copies.Count());
                var lineage=db.DerivedAssets.Single();Assert.Equal(CatalogPromotionLedger.Kind,lineage.Kind);Assert.Equal(source.Id,lineage.SourceCopyId);
                await Assert.ThrowsAsync<InvalidOperationException>(()=>CatalogPromotionLedger.RefuseArchiveOrCopy(db,copy.AssetId));
                Assert.Equal(2,db.History.Count(x=>x.Action.StartsWith("catalog-candidate-promotion-")));
                Assert.Throws<SqliteException>(()=>db.Database.ExecuteSqlRaw("DELETE FROM CatalogPromotions;"));
            }
            f.At=f.Provision.Plan.ExpiresUtc.AddHours(1);f.Options.ReviewSession=null;
            var replay=await PromotionRead(await client.PostAsync(route+"/complete",PromotionBody(signed)),HttpStatusCode.OK);
            Assert.Equal(completed.OutputAssetId,replay.OutputAssetId);Assert.Equal(completed.OutputCopyId,replay.OutputCopyId);
            var changed=signed with{Signature=f.Signed().Signature};
            Assert.Equal(HttpStatusCode.Conflict,(await client.PostAsync(route+"/complete",PromotionBody(changed))).StatusCode);
            using(var db=f.Database.CreateDbContext()){Assert.Equal(3,db.Assets.Count());Assert.Single(db.DerivedAssets);Assert.Single(db.CatalogPromotions);}
        }
        finally{await app.StopAsync();}
    }

    [Theory]
    [InlineData("stale-title")][InlineData("changed-root")][InlineData("collision")][InlineData("identity-collision")]
    public async Task AuthenticatedPublicationWithChangedCurrentCatalogRetainsReservationAndNeverImports(string fault)
    {
        using var f=await PromotionFixture.Create();await f.Service.Approve(f.CopyId,f.Approval);f.At=f.At.AddSeconds(1);
        using(var db=f.Database.CreateDbContext())
        {
            switch(fault)
            {
                case "stale-title":db.Titles.Single(x=>x.Id==f.Provision.History.Selection.TitleId).Revision++;break;
                case "changed-root":f.Options.Roots=[f.Options.Roots.Single() with{Role="source"}];break;
                case "collision":db.Copies.Single(x=>x.Id==200).RootId=f.Provision.Plan.LibraryRootId;db.Copies.Single(x=>x.Id==200).RelativePath=f.Provision.Plan.Destination.ToUpperInvariant();break;
                case "identity-collision":db.Copies.Single(x=>x.Id==200).FileIdentity="999:1:2";break;
            }
            db.SaveChanges();
        }
        var receipt=f.Signed();await Assert.ThrowsAsync<InvalidDataException>(()=>f.Service.Complete(f.CopyId,receipt));
        using(var db=f.Database.CreateDbContext())
        {
            Assert.Equal(2,db.Assets.Count());Assert.Equal(2,db.Copies.Count());Assert.Empty(db.DerivedAssets);Assert.Single(db.ProcessingLeases);
            Assert.Equal("review-required",db.CatalogPromotions.Single().Status);
        }
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Service.Complete(f.CopyId,receipt));
    }

    [Fact]
    public async Task PromotionApprovalRequiresCurrentRootAndNeverConsumesStaleOrExpiredPlan()
    {
        using var f=await PromotionFixture.Create();f.Options.Roots=[f.Options.Roots.Single() with{WindowsPath=@"D:\Changed"}];
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Service.Approve(f.CopyId,f.Approval));
        f.Options.Roots=[new("library-a","Generated","/invented",@"D:\Invented-Promotion-Library","library")];
        using(var db=f.Database.CreateDbContext()){db.Titles.Single(x=>x.Id==f.Provision.History.Selection.TitleId).Revision++;db.SaveChanges();}
        await Assert.ThrowsAsync<IOException>(()=>f.Service.Approve(f.CopyId,f.Approval));
        f.At=f.Provision.Plan.ExpiresUtc;await Assert.ThrowsAsync<InvalidDataException>(()=>f.Service.Approve(f.CopyId,f.Approval));
        using(var db=f.Database.CreateDbContext()){Assert.Empty(db.CatalogPromotions);Assert.Empty(db.ProcessingLeases);Assert.Empty(db.DerivedAssets);}
    }
    [Fact]
    public void PromotionSchemaSevenAddsLedgerFromSixButNeverRecreatesMissingCurrentUniqueGuard()
    {
        using var factory=new PromotionDb();
        using(var db=factory.CreateDbContext())
        {
            db.Database.ExecuteSqlRaw("DROP TABLE CatalogPromotionNativeAdmissions; DROP TABLE CatalogPromotions; DROP TRIGGER CatalogPromotionAuditNoUpdate; DROP TRIGGER CatalogPromotionAuditNoDelete; PRAGMA user_version=6;");
            CatalogSchema.Initialize(db);
            Assert.Empty(db.CatalogPromotions);Assert.Empty(db.CatalogPromotionNativeAdmissions);Assert.Single(db.Copies);
        }
        using(var db=factory.CreateDbContext())
        {
            CatalogSchema.Initialize(db);
            db.Database.ExecuteSqlRaw("DROP INDEX IX_CatalogPromotions_CandidateReceiptSha256;");
            Assert.Throws<InvalidDataException>(()=>CatalogSchema.Initialize(db));
            db.Database.OpenConnection();using var cmd=db.Database.GetDbConnection().CreateCommand();
            cmd.CommandText="SELECT COUNT(*) FROM sqlite_schema WHERE name='IX_CatalogPromotions_CandidateReceiptSha256'";
            Assert.Equal(0L,cmd.ExecuteScalar());
        }
    }

}
