using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Library.Api;
using Library.Execution;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Library.Tests;

public sealed class OrdinaryReviewAccessTests
{
    static string Id()=>Guid.NewGuid().ToString("N");
    static string H(char c)=>new(c,64);
    static string D<T>(T value)=>InstalledReviewAccess.Digest(value);
    const string Folder=@"C:\Invented\Review";
    static string Token=>H('a'); // invented test credential, never real
    static InstalledReviewAccessProvisionRequest Request(int port,DateTimeOffset now,DateTimeOffset? expires=null)
    {
        string install=Id();var profile=new ReviewConnectionProfile(Id(),Folder,$"http://127.0.0.1:{port}",DerivedMedia.Digest(Token),
            now.AddSeconds(-1),expires??now.AddMinutes(8));
        return new(1,InstalledReviewAccess.Scope,install,H('b'),H('c'),"library-"+install+"-"+Id()+"-data",
            "sha256:"+H('d'),port,profile,D(profile));
    }
    sealed class Factory(string root):IDbContextFactory<Catalog>
    {
        public Catalog CreateDbContext()=>new(new DbContextOptionsBuilder<Catalog>().UseSqlite("Data Source="+Path.Combine(root,"catalog.db")+";Pooling=False").Options);
    }
    sealed class Scratch:IDisposable
    {
        public string Root{get;}=Path.Combine(Path.GetTempPath(),"ordinary-review-invented-"+Id());
        public Factory Factory{get;}
        public OrdinaryReviewAccessStorage Storage{get;}
        public LibraryOptions Options{get;}
        public string ProfileDir=>Path.Combine(Root,OrdinaryReviewAccessStorage.RootName);
        public Scratch()
        {
            Directory.CreateDirectory(Root);Factory=new(Root);
            using(var db=Factory.CreateDbContext())CatalogSchema.Initialize(db);
            Storage=new(Root,H('c')[..12]);Options=new(){ExecutionBackend=ExecutionMode.Windows,DataPath=Root};
        }
        public void Dispose()=>Directory.Delete(Root,true);
    }
    [Fact]
    public void ExactCanonicalRequestBindsIndependentEngineProfileOriginAndApproval()
    {
        var now=DateTimeOffset.UtcNow;var r=Request(5090,now);string sha=D(r);
        void Validate(InstalledReviewAccessProvisionRequest candidate,string approved)=>InstalledReviewAccess.ValidateRequest(candidate,r.InstallationId,
            r.ManifestSha256,r.ContainerId,r.VolumeName,r.ImageId,r.CatalogPort,approved,now);
        Validate(r,sha);
        Assert.Equal(r,InstalledReviewAccess.ReadRequest(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(r))));
        Assert.Throws<InvalidDataException>(()=>InstalledReviewAccess.ReadRequest(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(r)+" ")));
        Assert.ThrowsAny<JsonException>(()=>InstalledReviewAccess.ReadRequest(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(r).Replace("\"version\":1","\"version\":1,\"version\":1"))));
        Assert.Throws<InvalidDataException>(()=>Validate(r,H('f')));
        foreach(var bad in new[]{r with{InstallationId=Id()},r with{ContainerId=H('e')},r with{VolumeName="unowned"},r with{ImageId="sha256:"+H('e')},
            r with{ManifestSha256=H('e')},r with{CatalogPort=5091},r with{ProfileSha256=H('f')},
            r with{Profile=r.Profile with{ApiOrigin="http://127.0.0.1:5091"},ProfileSha256=D(r.Profile with{ApiOrigin="http://127.0.0.1:5091"})},
            r with{Profile=r.Profile with{TokenSha256=H('0')},ProfileSha256=D(r.Profile with{TokenSha256=H('0')})}})
            Assert.ThrowsAny<Exception>(()=>Validate(bad,D(bad)));
        var receipt=InstalledReviewAccess.Receipt(r,sha);
        Assert.Equal(receipt,InstalledReviewAccess.ReadReceipt(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(receipt)),r,sha));
        Assert.DoesNotContain(r.Profile.TokenSha256,ExecutionContract.Serialize(receipt));
        Assert.DoesNotContain(Token,ExecutionContract.Serialize(receipt));
    }
    [Fact]
    public async Task LinuxActualOrdinaryApiProvisionConnectScanDisconnectRevokeAndReplay()
    {
        if(!OperatingSystem.IsLinux())return;
        using var scratch=new Scratch();
        var connection=new ReadOnlyConnection(scratch.Options,scratch.Factory,scratch.Storage);
        using var review=new ReadOnlyReview(scratch.Options,scratch.Factory,connection);
        var authority=new OrdinaryCatalogAuthorityService(scratch.Options,review,scratch.Root,H('c')[..12],container:true);
        var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{Args=[]});
        builder.WebHost.UseKestrelCore().ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
        builder.Services.AddRouting();builder.Services.AddSingleton(scratch.Options);
        builder.Services.AddSingleton<IDbContextFactory<Catalog>>(scratch.Factory);
        builder.Services.AddSingleton(connection);builder.Services.AddSingleton(review);builder.Services.AddSingleton(authority);
        await using var app=builder.Build();
        app.Use(async(ctx,next)=>{try{await next();}catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or JsonException)
            {ctx.Response.StatusCode=409;}});
        app.MapReadOnlyReview();app.MapOrdinaryCatalogAuthority();
        await app.StartAsync();
        try
        {
            string url=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var http=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=new(url),Timeout=TimeSpan.FromSeconds(10)};
            int port=http.BaseAddress!.Port;var r=Request(port,DateTimeOffset.UtcNow);string sha=D(r);
            async Task<HttpResponseMessage> Post(string path,object body)=>await http.PostAsJsonAsync(path,body);
            Assert.False(connection.Configured);
            using(var absent=await Post("/api/review-connection/connect",new{folder=Folder}))Assert.Equal(HttpStatusCode.Conflict,absent.StatusCode);
            Assert.False(Directory.Exists(scratch.ProfileDir));
            // No public provision route. Only the real fixed admin service
            // using an exact ordinary catalog instance can create the record.
            using(var absent=await Post("/api/review-connection/provision",r))Assert.Equal(HttpStatusCode.NotFound,absent.StatusCode);
            await Assert.ThrowsAsync<InvalidDataException>(()=>OrdinaryReviewAccessAdmin.ProvisionAsync(r,H('f'),scratch.Root,H('c')[..12],port,default));
            Assert.False(Directory.Exists(scratch.ProfileDir));
            await Assert.ThrowsAsync<InvalidDataException>(()=>OrdinaryReviewAccessAdmin.ProvisionAsync(r,sha,scratch.Root,H('e')[..12],port,default));
            Assert.False(Directory.Exists(scratch.ProfileDir));
            var receipt=await OrdinaryReviewAccessAdmin.ProvisionAsync(r,sha,scratch.Root,H('c')[..12],port,default);
            Assert.Equal(InstalledReviewAccess.Receipt(r,sha),receipt);
            string record=Path.Combine(scratch.ProfileDir,"profile.json");byte[] before=File.ReadAllBytes(record);
            Assert.Equal(UnixFileMode.UserRead|UnixFileMode.UserWrite,File.GetUnixFileMode(record));
            Assert.Equal(UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute,File.GetUnixFileMode(scratch.ProfileDir));
            Assert.DoesNotContain(Token,Encoding.UTF8.GetString(before));
            Assert.True(connection.Configured);
            await Assert.ThrowsAsync<InvalidDataException>(()=>OrdinaryReviewAccessAdmin.ProvisionAsync(r,sha,scratch.Root,H('c')[..12],port,default));
            Assert.Equal(before,File.ReadAllBytes(record));
            var wrongProfile=r.Profile with{AccessId=Id()};var replacement=r with{Profile=wrongProfile,ProfileSha256=D(wrongProfile)};
            await Assert.ThrowsAsync<InvalidDataException>(()=>OrdinaryReviewAccessAdmin.ProvisionAsync(replacement,D(replacement),scratch.Root,H('c')[..12],port,default));
            Assert.Equal(before,File.ReadAllBytes(record));
            string capabilities=await http.GetStringAsync("/api/review-scan");Assert.DoesNotContain(r.Profile.TokenSha256,capabilities);
            Assert.DoesNotContain(Token,capabilities);
            // Wrong bearer cannot initialize the durable connection state.
            http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",H('f'));
            using(var wrong=await http.GetAsync("/api/review-connection/worker"))Assert.Equal(HttpStatusCode.Unauthorized,wrong.StatusCode);
            using(var db=scratch.Factory.CreateDbContext())Assert.Empty(db.Integrations);
            // Existing exact DPAPI-equivalent test credential can wait before
            // Connect; even this creates no scan command or active lease.
            http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",Token);
            using(var waiting=await http.GetAsync("/api/review-connection/worker"))Assert.True(waiting.IsSuccessStatusCode);
            Assert.Null(connection.Lease);
            using(var db=scratch.Factory.CreateDbContext()){Assert.Single(db.Integrations);Assert.Empty(db.Jobs);}
            using(var wrong=await Post("/api/review-connection/connect",new{folder=@"C:\Wrong"}))Assert.Equal(HttpStatusCode.Conflict,wrong.StatusCode);
            using(var correct=await Post("/api/review-connection/connect",new{folder=Folder}))Assert.Equal(HttpStatusCode.OK,correct.StatusCode);
            var lease=connection.Lease!;Assert.NotNull(lease);Assert.Equal(r.Profile.ExpiresUtc,lease.ExpiresUtc);
            using(var missing=await http.GetAsync("/api/review-worker/command"))Assert.Equal(HttpStatusCode.Unauthorized,missing.StatusCode);
            http.DefaultRequestHeaders.Add("X-Library-Review-Session",lease.SessionId);
            using(var heartbeat=await http.GetAsync("/api/review-worker/command"))Assert.True(heartbeat.IsSuccessStatusCode);
            using(var queued=await Post("/api/review-scan",new{folder=Folder}))Assert.True(queued.IsSuccessStatusCode);
            var command=await http.GetFromJsonAsync<ReviewScanCommand>("/api/review-worker/command",ExecutionContract.Json);
            Assert.NotNull(command);
            var probe=JsonSerializer.SerializeToElement(new{format=new{format_name="matroska,webm",duration="2.0"},chapters=Array.Empty<object>(),
                streams=new object[]{new{index=0,codec_type="video",codec_name="h264",pix_fmt="yuv420p",field_order="progressive",width=1920,height=1080,
                    sample_aspect_ratio="1:1",r_frame_rate="24/1",color_range="tv",color_primaries="unknown",color_transfer="unknown",color_space="unknown"},
                    new{index=1,codec_type="audio",codec_name="pcm_s16le"}}});
            var scan=new ReviewScanResult(command.Id,command.SessionId,command.RootId,[new("invented.mkv",new(1234,123456,"invented-file-id"),probe)],"ffprobe version invented");
            using(var accepted=await Post("/api/review-worker/result",scan))Assert.True(accepted.IsSuccessStatusCode);
            using(var db=scratch.Factory.CreateDbContext())
            {
                Assert.Equal("observed",db.Copies.Single().State);Assert.Null(db.Copies.Single().Sha256);Assert.Null(db.Assets.Single().Sha256);
                Assert.Empty(db.DerivedAssets);Assert.Empty(db.ProcessingLeases);
            }
            using(var revoked=await Post("/api/review-connection/revoke",new{}))Assert.True(revoked.IsSuccessStatusCode);
            Assert.Null(connection.Lease);Assert.True(connection.Revoked);
            using(var refused=await http.GetAsync("/api/review-connection/worker"))Assert.Equal(HttpStatusCode.Unauthorized,refused.StatusCode);
            var restarted=new ReadOnlyConnection(scratch.Options,scratch.Factory,scratch.Storage);await restarted.Initialize(default);
            Assert.True(restarted.Revoked);Assert.False(restarted.Authorize(r.Profile.ApiOrigin,"Bearer "+Token));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>restarted.Connect(Folder,default));
            Assert.Equal(before,File.ReadAllBytes(record));
        }
        finally{await app.StopAsync();}
    }
    [Fact]
    public async Task LinuxExpiredProfileAndMalformedOrMovedProtectedRecordNeverGrantOrRenew()
    {
        if(!OperatingSystem.IsLinux())return;
        using var old=new Scratch();var historic=DateTimeOffset.UtcNow.AddHours(-2);var r=Request(5090,historic);
        _=old.Storage.Create(r,D(r),historic);
        var c=new ReadOnlyConnection(old.Options,old.Factory,old.Storage);await c.Initialize(default);
        Assert.True(c.Configured);Assert.Null(c.Lease);Assert.False(c.Authorize(r.Profile.ApiOrigin,"Bearer "+Token));
        Assert.Equal("authorization-expired",JsonSerializer.SerializeToElement(c.Status(false)).GetProperty("state").GetString());
        await Assert.ThrowsAsync<InvalidOperationException>(()=>c.Connect(Folder,default));
        Assert.Throws<InvalidDataException>(()=>old.Storage.Create(r,D(r),DateTimeOffset.UtcNow));
        using var current=new Scratch();var active=Request(5090,DateTimeOffset.UtcNow);
        _=current.Storage.Create(active,D(active),DateTimeOffset.UtcNow);
        Assert.Throws<InvalidDataException>(()=>new OrdinaryReviewAccessStorage(current.Root,H('e')[..12]).ReadCurrent(DateTimeOffset.UtcNow));
        var live=new ReadOnlyConnection(current.Options,current.Factory,current.Storage);await live.Initialize(default);await live.Connect(Folder,default);
        Assert.NotNull(live.Lease);
        string file=Path.Combine(current.ProfileDir,"profile.json");
        File.SetUnixFileMode(file,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.GroupRead);
        Assert.Null(live.Profile);Assert.Null(live.Lease);
        File.SetUnixFileMode(file,UnixFileMode.UserRead|UnixFileMode.UserWrite);
        Assert.Null(live.Profile); // observed tamper stays refused until process review/restart
        using var moved=new Scratch();Directory.CreateDirectory(moved.ProfileDir,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        string copied=Path.Combine(moved.ProfileDir,"profile.json");File.Copy(file,copied);File.SetUnixFileMode(copied,UnixFileMode.UserRead|UnixFileMode.UserWrite);
        Assert.Throws<InvalidDataException>(()=>moved.Storage.ReadCurrent(DateTimeOffset.UtcNow));
        using var torn=new Scratch();Directory.CreateDirectory(torn.ProfileDir,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        File.WriteAllText(Path.Combine(torn.ProfileDir,"profile.partial"),"torn");
        Assert.Null(torn.Storage.ReadCurrent(DateTimeOffset.UtcNow));
        Assert.Throws<InvalidDataException>(()=>torn.Storage.Create(active,D(active),DateTimeOffset.UtcNow));
    }
}
