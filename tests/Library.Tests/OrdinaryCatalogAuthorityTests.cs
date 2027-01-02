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
        public OrdinaryCatalogAuthorityService Service{get;}
        public WebApplication App{get;}
        public HttpClient Http{get;}
        public InstalledCatalogCurrencyProvisionRequest Request{get;}
        public int Port=>Http.BaseAddress!.Port;
        public string JobRoot=>Path.Combine(Root,OrdinaryCatalogAuthorityStorage.RootName,Request.JobId);
        Fixture(LibraryOptions options,ReadOnlyReview review,OrdinaryCatalogAuthorityService service,WebApplication app,
            InstalledCatalogCurrencyProvisionRequest request)
        {
            Options=options;Review=review;Service=service;App=app;Request=request;Root=options.DataPath;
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
            var grant=new ReviewSessionOptions(Id(),folder,"http://127.0.0.1:5090",H('a'),now.AddSeconds(-5),now.AddMinutes(8));
            var options=new LibraryOptions{ExecutionBackend=ExecutionMode.Windows,DataPath=root,ReviewSession=grant};
            var connection=new ReadOnlyConnection(options,factory);var review=new ReadOnlyReview(options,factory,connection);
            var host=H('c')[..12];var service=new OrdinaryCatalogAuthorityService(options,review,root,host,container:true);
            var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{Args=[]});
            builder.WebHost.UseKestrelCore();builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));builder.Services.AddRouting();
            builder.Services.AddSingleton(options);builder.Services.AddSingleton<IDbContextFactory<Catalog>>(factory);builder.Services.AddSingleton(connection);
            builder.Services.AddSingleton(review);builder.Services.AddSingleton(service);var app=builder.Build();
            app.Use(async(ctx,next)=>{try{await next();}catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or JsonException)
                {ctx.Response.StatusCode=409;}});
            app.MapReadOnlyReview();app.MapOrdinaryCatalogAuthority();
            try
            {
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
                string install=Id();
                var request=new InstalledCatalogCurrencyProvisionRequest(1,InstalledCatalogCurrency.OrdinaryScope,install,H('b'),H('c'),
                    "library-"+install+"-"+Id()+"-data","sha256:"+H('d'),Id(),Id(),H('e'),selected.SelectionSha256,selected.SelectionJson,now.AddMinutes(2));
                await app.StartAsync();return new(options,review,service,app,request);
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
        var expired=storage.Create(oldRequest,f.Service.Instance,past);
        var oldChallenge=InstalledCatalogCurrency.Challenge(expired,D(expired),Encoding.UTF8.GetBytes(f.Request.SelectionJson),past);
        Assert.Equal(HttpStatusCode.Conflict,(await f.Post(oldChallenge)).StatusCode);
        var authority=await f.Provision();
        for(int i=0;i<OrdinaryCatalogAuthorityStorage.MaximumNonces;i++)
        {using var consumed=storage.Reserve(f.Challenge(authority),f.Service.Instance,DateTimeOffset.UtcNow);Assert.NotNull(consumed);}
        Assert.Equal(HttpStatusCode.Conflict,(await f.Post(f.Challenge(authority))).StatusCode);
        Assert.Equal(OrdinaryCatalogAuthorityStorage.MaximumNonces,Directory.GetFiles(Path.Combine(f.JobRoot,"nonces")).Length);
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
