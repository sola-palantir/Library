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
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Library.Tests;

public sealed class OrdinaryCatalogAuthorityTests
{
    [Fact]
    public void ActualOrdinaryRuntimeOptionsRefuseAlternateMergedConfiguration()
    {
        LibraryOptions Exact()=>new(){DataPath="/data",ExecutionBackend=ExecutionMode.Windows,
            FfprobePath="/usr/bin/ffprobe",FfmpegPath="/usr/bin/ffmpeg"};
        Assert.True(OrdinaryCatalogAuthorityService.ExactOrdinaryOptions(Exact()));
        foreach(Action<LibraryOptions> change in new Action<LibraryOptions>[]{
            o=>o.DataPath="/other",o=>o.FfprobePath="/tmp/other",o=>o.EnableSampleEncode=true,
            o=>o.CandidateManagedPlanPath="/tmp/unreviewed",o=>o.CandidateQueueFixture=true,
            o=>o.Roots.Add(new("other","other","/other",@"C:\Invented","source"))})
        {
            var options=Exact();change(options);Assert.False(OrdinaryCatalogAuthorityService.ExactOrdinaryOptions(options));
        }
    }

    static string Id()=>Guid.NewGuid().ToString("N");
    static string H(char value)=>new(value,64);
    static string D<T>(T value)=>InstalledCatalogCurrency.Digest(value);
    sealed class Fixture:IDbContextFactory<Catalog>,IAsyncDisposable
    {
        public string Root{get;}=Path.Combine(Path.GetTempPath(),"ordinary-currency-invented-"+Id());
        public LibraryOptions Options{get;}
        public ReadOnlyReview Review{get;}
        public ReadOnlyConnection Connection{get;}
        public InstalledReviewAccessProvisionRequest AccessRequest{get;}
        public string AccessSha=>InstalledReviewAccess.Digest(AccessRequest);
        public OrdinaryCatalogAuthorityService Service{get;}
        public WebApplication App{get;}
        public HttpClient Http{get;}
        public InstalledCatalogCurrencyProvisionRequest Request{get;}
        public int Port=>Http.BaseAddress!.Port;
        public string JobRoot=>Path.Combine(Root,OrdinaryCatalogAuthorityStorage.RootName,Request.JobId);
        sealed class VerificationObserver{internal Func<Task>? BeforeSuccessfulResponse;}
        readonly VerificationObserver observer;
        internal void BeforeSuccessfulVerifyResponse(Func<Task> action)=>observer.BeforeSuccessfulResponse=action;
        Fixture(LibraryOptions options,ReadOnlyReview review,ReadOnlyConnection connection,OrdinaryCatalogAuthorityService service,WebApplication app,
            InstalledCatalogCurrencyProvisionRequest request,InstalledReviewAccessProvisionRequest accessRequest,VerificationObserver observer)
        {
            this.observer=observer;Options=options;Review=review;Connection=connection;Service=service;App=app;Request=request;AccessRequest=accessRequest;Root=options.DataPath;
            Http=new(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=new Uri(app.Urls.Single()),Timeout=TimeSpan.FromSeconds(10)};
        }
        sealed class Db(string root):IDbContextFactory<Catalog>
        {public Catalog CreateDbContext()=>new(new DbContextOptionsBuilder<Catalog>().UseSqlite("Data Source="+Path.Combine(root,"catalog.db")+";Pooling=False").Options);}
        public Catalog CreateDbContext()=>new Db(Root).CreateDbContext();
        public static async Task<Fixture> Create()
        {
            string root=Path.Combine(Path.GetTempPath(),"ordinary-currency-invented-"+Id());Directory.CreateDirectory(root);
            var factory=new Db(root);using(var db=factory.CreateDbContext())CatalogSchema.Initialize(db);
            var now=DateTimeOffset.UtcNow;var folder=@"C:\Invented-Ordinary-Authority";
            string host=H('c')[..12],install=Id(),volume="library-"+install+"-"+Id()+"-data";
            var options=new LibraryOptions{ExecutionBackend=ExecutionMode.Windows,DataPath=root};
            var connection=new ReadOnlyConnection(options,factory,new OrdinaryReviewAccessStorage(root,host));var review=new ReadOnlyReview(options,factory,connection);
            var service=new OrdinaryCatalogAuthorityService(options,review,root,host,container:true);
            var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{Args=[]});
            builder.WebHost.UseKestrelCore();builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));builder.Services.AddRouting();
            builder.Services.AddSingleton(options);builder.Services.AddSingleton<IDbContextFactory<Catalog>>(factory);builder.Services.AddSingleton(connection);
            builder.Services.AddSingleton(review);builder.Services.AddSingleton(service);var app=builder.Build();
            app.Use(async(ctx,next)=>{try{await next();}catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or JsonException)
                {ctx.Response.StatusCode=409;}});
            var observer=new VerificationObserver();
            app.Use(async(ctx,next)=>{
                if(ctx.Request.Path=="/api/media/candidate-selection/verify")
                    ctx.Response.OnStarting(async()=>{
                        if(ctx.Response.StatusCode==200&&observer.BeforeSuccessfulResponse is { } before)
                            await before();
                    });
                await next();
            });
            app.MapReadOnlyReview();app.MapOrdinaryCatalogAuthority();
            try
            {
                await app.StartAsync();
                int port=new Uri(app.Urls.Single()).Port;
                var profile=new ReviewConnectionProfile(Id(),folder,$"http://127.0.0.1:{port}",DerivedMedia.Digest(H('a')),now.AddSeconds(-5),now.AddMinutes(8));
                var access=new InstalledReviewAccessProvisionRequest(1,InstalledReviewAccess.Scope,install,H('b'),H('c'),volume,
                    "sha256:"+H('d'),port,profile,InstalledReviewAccess.Digest(profile));
                await OrdinaryReviewAccessAdmin.ProvisionAsync(access,InstalledReviewAccess.Digest(access),root,host,port,default);
                await connection.Connect(folder,default);
                Assert.Equal(InstalledReviewAccess.Digest(access),connection.ActiveInstalledRequestSha256);
                // Actual service accepts only generated metadata, through
                // the existing complete bounded scan lifecycle. No media.
                await review.Poll(default);await review.Queue(folder,default);var scan=(await review.Poll(default))!;
                var probe=JsonSerializer.SerializeToElement(new{format=new{format_name="matroska,webm",duration="120.0"},chapters=Array.Empty<object>(),
                    streams=new object[]{new{index=0,codec_type="video",codec_name="h264",pix_fmt="yuv420p",field_order="progressive",width=1920,height=1080,
                        sample_aspect_ratio="1:1",r_frame_rate="24/1",color_range="tv",color_primaries="unknown",color_transfer="unknown",color_space="unknown"},
                        new{index=1,codec_type="audio",codec_name="pcm_s16le"}}});
                await review.Accept(new(scan.Id,scan.SessionId,scan.RootId,[new("invented.mkv",new(123456,638923456789012345,"invented-id"),probe)],"ffprobe version invented"),default);
                using var db=factory.CreateDbContext();var copy=db.Copies.AsNoTracking().Single();
                var selected=await review.SelectCandidate(new(copy.Id,copy.AssetId,ReviewedPpsCandidateContract.Gpu,["eng"],[new(1,"eng","main")],true,scan.Id),default);
                Assert.Equal(CatalogCandidateSelectionContract.ProofRequired,selected.Selection.Eligibility);
                var request=new InstalledCatalogCurrencyProvisionRequest(1,InstalledCatalogCurrency.OrdinaryScope,install,H('b'),H('c'),
                    volume,"sha256:"+H('d'),Id(),Id(),H('e'),selected.SelectionSha256,selected.SelectionJson,now.AddMinutes(2));
                return new(options,review,connection,service,app,request,access,observer);
            }
            catch{await app.DisposeAsync();review.Dispose();Directory.Delete(root,true);throw;}
        }
        public Task<InstalledCatalogCurrencyAuthority> Provision(InstalledCatalogCurrencyProvisionRequest? request=null)=>
            OrdinaryCatalogAuthorityAdmin.ProvisionAsync(request??Request,Root,Request.ContainerId[..12],Port,default);
        public InstalledCatalogCurrencyChallenge Challenge(InstalledCatalogCurrencyAuthority authority)=>
            InstalledCatalogCurrency.Challenge(authority,D(authority),Encoding.UTF8.GetBytes(Request.SelectionJson),DateTimeOffset.UtcNow);
        public Task<HttpResponseMessage> Post(InstalledCatalogCurrencyChallenge challenge)=>Http.PostAsync(InstalledCatalogCurrency.Path,
            new StringContent(ExecutionContract.Serialize(challenge),Encoding.UTF8,"application/json"));
        public async ValueTask DisposeAsync(){Http.Dispose();await App.StopAsync();await App.DisposeAsync();Review.Dispose();Directory.Delete(Root,true);}
    }

    [Fact]
    public async Task OrdinaryAuthorityActualHttpRequiresCreateOnlyProvisionAndSignsExactCurrentSelectionOnce()
    {
        if(!OperatingSystem.IsLinux())return;
        await using var f=await Fixture.Create();
        using var fake=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var unprovisioned=InstalledCatalogCurrency.CreateOrdinaryAuthority(f.Request,f.Service.Instance,Convert.ToBase64String(fake.ExportSubjectPublicKeyInfo()),DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.NotFound,(await f.Post(f.Challenge(unprovisioned))).StatusCode);
        var authority=await f.Provision();Assert.Equal(f.Service.Instance.CatalogInstanceId,authority.CatalogInstanceId);
        Assert.Equal(f.Request.JobId,authority.JobId);Assert.Null(authority.FixtureEvidenceSha256);
        Assert.Equal(f.Request.PlanExpiresUtc,authority.ExpiresUtc);
        Assert.Equal(UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute,File.GetUnixFileMode(f.JobRoot));
        foreach(string name in new[]{"private.pkcs8","authority.json","nonce.lock"})
            Assert.Equal(UnixFileMode.UserRead|UnixFileMode.UserWrite,File.GetUnixFileMode(Path.Combine(f.JobRoot,name)));
        Assert.DoesNotContain("private",ExecutionContract.Serialize(authority),StringComparison.OrdinalIgnoreCase);
        var challenge=f.Challenge(authority);
        var response=await f.Post(challenge);Assert.Equal(HttpStatusCode.OK,response.StatusCode);
        var proof=JsonSerializer.Deserialize<InstalledCatalogCurrencySignedProof>(await response.Content.ReadAsStringAsync(),ExecutionContract.Json)!;
        InstalledCatalogCurrency.Verify(authority,D(authority),challenge,proof,DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.Conflict,(await f.Post(challenge)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await f.Post(f.Challenge(authority) with{JobId=Id()})).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,(await f.Post(f.Challenge(authority) with{AuthoritySha256=H('f')})).StatusCode);
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Provision());
        Assert.Single(Directory.GetFiles(Path.Combine(f.JobRoot,"nonces")));
        // New native challenge is valid; the exact consumed nonce never is.
        await InstalledCatalogCurrency.VerifyAsync(f.Port,authority,D(authority),Encoding.UTF8.GetBytes(f.Request.SelectionJson));
        Assert.Equal(2,Directory.GetFiles(Path.Combine(f.JobRoot,"nonces")).Length);
    }

    [Fact]
    public async Task OrdinaryAuthorityStaleCatalogAndProcessRestartCannotSignOrRenewOldChallenge()
    {
        if(!OperatingSystem.IsLinux())return;
        await using var f=await Fixture.Create();var authority=await f.Provision();
        var stale=f.Challenge(authority);
        using(var db=f.CreateDbContext()){db.Titles.Single().Revision++;db.SaveChanges();}
        Assert.Equal(HttpStatusCode.Conflict,(await f.Post(stale)).StatusCode);
        using(var db=f.CreateDbContext()){db.Titles.Single().Revision--;db.SaveChanges();}
        // Even if the row is repaired, the old challenge was consumed.
        Assert.Equal(HttpStatusCode.Conflict,(await f.Post(stale)).StatusCode);
        await InstalledCatalogCurrency.VerifyAsync(f.Port,authority,D(authority),Encoding.UTF8.GetBytes(f.Request.SelectionJson));
        var restarted=new OrdinaryCatalogAuthorityService(f.Options,f.Review,f.Root,f.Request.ContainerId[..12],container:true);
        Assert.NotEqual(f.Service.Instance.CatalogInstanceId,restarted.Instance.CatalogInstanceId);
        await Assert.ThrowsAsync<InvalidDataException>(()=>restarted.Respond(f.Challenge(authority),default));
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Provision(f.Request with{GenerationId=Id()}));
    }

    [Theory]
    [InlineData("wrong-key")][InlineData("record")][InlineData("symlink")][InlineData("permissions")]
    public async Task OrdinaryAuthorityProtectedRecordCorruptionRefusesWithoutSigning(string fault)
    {
        if(!OperatingSystem.IsLinux())return;
        await using var f=await Fixture.Create();var authority=await f.Provision();string key=Path.Combine(f.JobRoot,"private.pkcs8");
        switch(fault)
        {
            case "wrong-key":
                using(var foreign=ECDsa.Create(ECCurve.NamedCurves.nistP256)) {var b=foreign.ExportPkcs8PrivateKey();try{File.WriteAllBytes(key,b);}finally{CryptographicOperations.ZeroMemory(b);}}
                break;
            case "record":File.WriteAllText(Path.Combine(f.JobRoot,"authority.json"),"{}");break;
            case "symlink":File.Delete(key);File.CreateSymbolicLink(key,Path.Combine(f.JobRoot,"authority.json"));break;
            case "permissions":File.SetUnixFileMode(key,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.GroupRead);break;
        }
        Assert.Equal(HttpStatusCode.Conflict,(await f.Post(f.Challenge(authority))).StatusCode);
        Assert.Empty(Directory.GetFiles(Path.Combine(f.JobRoot,"nonces")));
    }

    [Fact]
    public async Task OrdinaryAuthorityExpiredAndNonceBudgetRefuseWithoutNewProvision()
    {
        if(!OperatingSystem.IsLinux())return;
        await using var f=await Fixture.Create();var storage=new OrdinaryCatalogAuthorityStorage(f.Root);
        var past=DateTimeOffset.UtcNow.AddMinutes(-3);var oldRequest=f.Request with{JobId=Id(),PlanExpiresUtc=past.AddMinutes(1)};
        var expired=storage.Create(oldRequest,f.Service.Instance,f.AccessSha,past);
        var oldChallenge=InstalledCatalogCurrency.Challenge(expired,D(expired),Encoding.UTF8.GetBytes(f.Request.SelectionJson),past);
        Assert.Equal(HttpStatusCode.Conflict,(await f.Post(oldChallenge)).StatusCode);
        var authority=await f.Provision();
        for(int i=0;i<OrdinaryCatalogAuthorityStorage.MaximumNonces;i++)
        {using var consumed=storage.Reserve(f.Challenge(authority),f.Service.Instance,f.AccessSha,DateTimeOffset.UtcNow);Assert.NotNull(consumed);}
        Assert.Equal(HttpStatusCode.Conflict,(await f.Post(f.Challenge(authority))).StatusCode);
        Assert.Equal(OrdinaryCatalogAuthorityStorage.MaximumNonces,Directory.GetFiles(Path.Combine(f.JobRoot,"nonces")).Length);
    }

    [Fact]
    public async Task OrdinaryAuthorityRequiresExactReviewGenerationBeforeNonceOrSignature()
    {
        if(!OperatingSystem.IsLinux())return;
        await using var f=await Fixture.Create();var authority=await f.Provision();
        var storage=new OrdinaryCatalogAuthorityStorage(f.Root);
        var challenge=f.Challenge(authority);
        var path=Path.Combine(f.JobRoot,"authority.json");
        string before=File.ReadAllText(path);
        Assert.Throws<InvalidDataException>(()=>storage.Reserve(challenge,f.Service.Instance,H('f'),DateTimeOffset.UtcNow));
        Assert.Empty(Directory.GetFiles(Path.Combine(f.JobRoot,"nonces")));
        Assert.Equal(before,File.ReadAllText(path));
        using(var reserved=storage.Reserve(challenge,f.Service.Instance,f.AccessSha,DateTimeOffset.UtcNow))
        {
            Assert.NotNull(reserved);
            var current=await f.Review.VerifyCandidateSelection(new(f.Request.SelectionJson,f.Request.SelectionSha256),default);
            Assert.Throws<InvalidDataException>(()=>reserved!.Sign(challenge,current,f.Service.Instance,H('f'),DateTimeOffset.UtcNow));
            Assert.Throws<InvalidDataException>(()=>reserved!.Sign(challenge,current,f.Service.Instance,f.AccessSha,DateTimeOffset.UtcNow));
        }
        Assert.Single(Directory.GetFiles(Path.Combine(f.JobRoot,"nonces")));
        Assert.Equal(HttpStatusCode.Conflict,(await f.Post(challenge)).StatusCode);
        // Pre-renewal v1 record with no generation digest cannot be adopted.
        var old=System.Text.Json.Nodes.JsonNode.Parse(before)!;
        old["version"]=1;old.AsObject().Remove("reviewAccessRequestSha256");
        File.WriteAllText(path,old.ToJsonString());
        Assert.Equal(HttpStatusCode.Conflict,(await f.Post(f.Challenge(authority))).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrdinaryAuthorityProvisionRefusesLeaseEndingAfterSuccessfulCatalogVerification(bool revoke)
    {
        if(!OperatingSystem.IsLinux())return;
        await using var f=await Fixture.Create();
        int observed=0;
        f.BeforeSuccessfulVerifyResponse(async()=>{
            observed++;
            // The exact row verification already ran successfully. End the
            // durable lease before its HTTP response reaches the admin.
            await f.Connection.Disconnect(revoke,default);
        });
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Provision());
        Assert.Equal(1,observed);
        Assert.Null(f.Connection.Lease);
        Assert.Equal(revoke,f.Connection.Revoked);
        Assert.False(Directory.Exists(f.JobRoot));
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Provision());
        Assert.Equal(1,observed); // refusal before any new row verification
        Assert.False(Directory.Exists(f.JobRoot));
    }

    [Fact]
    public async Task OrdinaryAuthorityProvisionRefusesRenewalBeforeDurableAdoptionAndExplicitConnect()
    {
        if(!OperatingSystem.IsLinux())return;
        await using var f=await Fixture.Create();
        await f.Connection.Disconnect(true,default);
        var now=DateTimeOffset.UtcNow;
        var profile=f.AccessRequest.Profile with{AccessId=Id(),TokenSha256=DerivedMedia.Digest(H('b')),IssuedUtc=now,ExpiresUtc=now.AddMinutes(8)};
        var request=f.AccessRequest with{Profile=profile,ProfileSha256=InstalledReviewAccess.Digest(profile)};
        var renewal=new InstalledReviewAccessRenewalRequest(1,InstalledReviewAccess.RenewalScope,request,
            f.AccessRequest.Profile.AccessId,f.AccessSha,1);
        await OrdinaryReviewAccessAdmin.RenewAsync(renewal,InstalledReviewAccess.Digest(renewal),f.Root,
            f.Request.ContainerId[..12],f.Port,default);
        Assert.Equal(profile,f.Connection.Profile);
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Provision());
        Assert.False(Directory.Exists(f.JobRoot));
        Assert.True(await f.Connection.AuthorizeWorkerAsync(profile.ApiOrigin,"Bearer "+H('b'),default));
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Provision());
        Assert.False(Directory.Exists(f.JobRoot));
        await f.Connection.Connect(profile.Folder,default);
        var authority=await f.Provision();
        await InstalledCatalogCurrency.VerifyAsync(f.Port,authority,D(authority),Encoding.UTF8.GetBytes(f.Request.SelectionJson));
    }

    [Fact]
    public async Task SameFolderExplicitRenewalNeverRevivesPriorOrdinaryAuthority()
    {
        if(!OperatingSystem.IsLinux())return;
        await using var f=await Fixture.Create();
        var old=await f.Provision();
        Assert.True(f.Connection.Authorize(f.AccessRequest.Profile.ApiOrigin,"Bearer "+H('a')));
        await InstalledCatalogCurrency.VerifyAsync(f.Port,old,D(old),Encoding.UTF8.GetBytes(f.Request.SelectionJson));
        int oldNonces=Directory.GetFiles(Path.Combine(f.JobRoot,"nonces")).Length;
        await f.Connection.Disconnect(true,default);
        var now=DateTimeOffset.UtcNow;string newToken=H('b');
        var profile=f.AccessRequest.Profile with{AccessId=Id(),TokenSha256=DerivedMedia.Digest(newToken),IssuedUtc=now,ExpiresUtc=now.AddMinutes(8)};
        var next=f.AccessRequest with{Profile=profile,ProfileSha256=InstalledReviewAccess.Digest(profile)};
        var renewal=new InstalledReviewAccessRenewalRequest(1,InstalledReviewAccess.RenewalScope,next,
            f.AccessRequest.Profile.AccessId,f.AccessSha,1);
        await OrdinaryReviewAccessAdmin.RenewAsync(renewal,InstalledReviewAccess.Digest(renewal),f.Root,
            f.Request.ContainerId[..12],f.Port,default);
        Assert.False(f.Connection.Authorize(profile.ApiOrigin,"Bearer "+H('a')));
        Assert.True(await f.Connection.AuthorizeWorkerAsync(profile.ApiOrigin,"Bearer "+newToken,default));
        Assert.Null(f.Connection.Lease);
        await f.Connection.Connect(profile.Folder,default);
        Assert.Equal(InstalledReviewAccess.Digest(next),f.Connection.ActiveInstalledRequestSha256);
        // The same exact catalog selection remains current; only the old
        // signing authority is permanently stale, not the observed row.
        await CatalogCandidateCurrency.VerifyAsync(f.Port,Encoding.UTF8.GetBytes(f.Request.SelectionJson),f.Request.SelectionSha256);
        Assert.Equal(HttpStatusCode.Conflict,(await f.Post(f.Challenge(old))).StatusCode);
        Assert.Equal(oldNonces,Directory.GetFiles(Path.Combine(f.JobRoot,"nonces")).Length);
        var fresh=await f.Provision(f.Request with{JobId=Id(),GenerationId=Id()});
        await InstalledCatalogCurrency.VerifyAsync(f.Port,fresh,D(fresh),Encoding.UTF8.GetBytes(f.Request.SelectionJson));
        Assert.Equal(HttpStatusCode.Conflict,(await f.Post(f.Challenge(old))).StatusCode);
    }

    [Fact]
    public async Task OrdinaryAuthorityPrivateRequestCanonicalAndExactContainerBinding()
    {
        if(!OperatingSystem.IsLinux())return;
        await using var f=await Fixture.Create();
        var bytes=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(f.Request));
        Assert.Equal(f.Request,await OrdinaryCatalogAuthorityAdmin.ReadRequest(new MemoryStream(bytes),default));
        await Assert.ThrowsAsync<InvalidDataException>(()=>OrdinaryCatalogAuthorityAdmin.ReadRequest(new MemoryStream(bytes.Concat(new[]{(byte)'\n'}).ToArray()),default));
        foreach(var invalid in new[]{f.Request with{VolumeName="library-"+f.Request.InstallationId+"-data"},f.Request with{ContainerId=H('0')},
            f.Request with{JobId=Id(),Scope=InstalledCatalogCurrency.Scope},f.Request with{ImageId="wrong"}})
            Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.ValidateProvisionRequest(invalid,f.Request.InstallationId,f.Request.ManifestSha256,
                f.Request.ContainerId,f.Request.VolumeName,f.Request.ImageId,DateTimeOffset.UtcNow));
        Assert.False(Directory.Exists(Path.Combine(f.Root,OrdinaryCatalogAuthorityStorage.RootName)));
    }
}
