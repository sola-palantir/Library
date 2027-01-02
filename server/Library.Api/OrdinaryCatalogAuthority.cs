using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Library.Api;

// Actual ordinary API process; random nonsecret instance changes on every
// restart. Prior provision records in /data then become permanently unusable.
internal sealed class OrdinaryCatalogAuthorityService
{
    readonly LibraryOptions options;
    readonly ReadOnlyReview review;
    readonly OrdinaryCatalogAuthorityStorage storage;
    readonly bool ordinary;
    internal InstalledCatalogCurrencyInstance Instance {get;}
    static void Require([DoesNotReturnIf(false)]bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Ordinary catalog authority refused: "+reason+".");}
    internal static bool NativeContainer(string host)=>host is {Length:12}&&host.All(char.IsAsciiHexDigitLower)&&host.Any(c=>c!='0');
    public OrdinaryCatalogAuthorityService(LibraryOptions options,ReadOnlyReview review)
        :this(options,review,options.DataPath,Environment.MachineName,OperatingSystem.IsLinux()&&NativeContainer(Environment.MachineName)&&
            OrdinaryInstalledEnvironment.IsExactCurrent()&&ExactOrdinaryOptions(options)){}
    internal static bool ExactOrdinaryOptions(LibraryOptions options)=>options.DataPath=="/data"&&options.ExecutionBackend==ExecutionMode.Windows&&
        options.ReviewSession is null&&options.ReadOnlyConnection is null&&options.WorkerQualification is null&&options.CatalogPromotion is null&&
        options.Roots is {Count:0}&&!options.CandidateQueueFixture&&!options.CandidateFullTitleScope&&!options.CandidateRecoveryScope&&
        options.CandidateManagedPlanPath is null&&options.CandidateManagedPlanSha256 is null&&
        !options.EnableSampleEncode&&!options.EnableSampleRemux&&!options.EnableSampleHandoff&&options.SampleHandoffGrant is null&&
        options.FfprobePath=="/usr/bin/ffprobe"&&options.FfmpegPath=="/usr/bin/ffmpeg";
    // Internal generated test scope only; normal API has fixed /data and
    // actual Docker hostname. No environment flag or HTTP path overrides it.
    internal OrdinaryCatalogAuthorityService(LibraryOptions options,ReadOnlyReview review,string root,string host,bool container)
    {
        this.options=options;this.review=review;storage=new(root);
        ordinary=container&&options.ExecutionBackend==ExecutionMode.Windows&&!options.CandidateQueueFixture&&
            !options.CandidateFullTitleScope&&!options.CandidateRecoveryScope&&NativeContainer(host);
        Instance=new(1,InstalledCatalogCurrency.OrdinaryScope,Guid.NewGuid().ToString("N"),host);
    }
    internal bool Enabled=>ordinary&&options.ExecutionBackend==ExecutionMode.Windows&&!Deployment.Paused(options);
    internal async Task<InstalledCatalogCurrencySignedProof?> Respond(InstalledCatalogCurrencyChallenge challenge,CancellationToken ct)
    {
        if(!Enabled)return null;
        string access=review.ActiveInstalledRequestSha256??throw new InvalidDataException("Exact active installed review authorization required.");
        using var reserved=storage.Reserve(challenge,Instance,access,DateTimeOffset.UtcNow);
        if(reserved is null)return null;
        // This is the actual ordinary ReadOnlyReview current row/scan/grant,
        // not a catalog echoed from the locally provisioned request.
        var current=await review.VerifyCandidateSelection(new(challenge.SelectionJson,challenge.SelectionSha256),ct);
        ct.ThrowIfCancellationRequested();Require(Enabled,"ordinary catalog paused before signed verification");
        return await review.WithActiveInstalledRequestSha256(access,()=>{
            Require(Enabled,"ordinary catalog paused before signature");
            return reserved.Sign(challenge,current,Instance,access,DateTimeOffset.UtcNow);
        },ct);
    }
}

internal static class OrdinaryCatalogAuthorityEndpoints
{
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json){PropertyNameCaseInsensitive=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=32};
    internal static void MapOrdinaryCatalogAuthority(this WebApplication app)
    {
        app.MapGet(InstalledCatalogCurrency.InstancePath,(HttpContext ctx,OrdinaryCatalogAuthorityService service)=>{
            if(!service.Enabled)return Results.NotFound();
            ctx.Response.Headers.CacheControl="no-store";
            return Results.Json(service.Instance,ExecutionContract.Json);
        });
        app.MapPost(InstalledCatalogCurrency.Path,async (HttpContext ctx,OrdinaryCatalogAuthorityService service,CancellationToken ct)=>{
            if(!service.Enabled)return Results.NotFound();
            int max=InstalledCatalogCurrency.MaximumRequestBytes;
            if(!ctx.Request.HasJsonContentType()||ctx.Request.ContentLength>max)return Results.BadRequest();
            var bytes=new byte[max+1];int used=0;
            while(used<bytes.Length){int count=await ctx.Request.Body.ReadAsync(bytes.AsMemory(used),ct);if(count==0)break;used+=count;}
            if(used is <1||used>max)return Results.BadRequest();
            var challenge=JsonSerializer.Deserialize<InstalledCatalogCurrencyChallenge>(bytes.AsSpan(0,used),Strict)
                ??throw new InvalidDataException("Exact ordinary authority challenge missing.");
            if(!bytes.AsSpan(0,used).SequenceEqual(Utf8.GetBytes(ExecutionContract.Serialize(challenge))))return Results.BadRequest();
            InstalledCatalogCurrencySignedProof? signed;
            try{signed=await service.Respond(challenge,ct);}
            catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or JsonException or
                UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {return Results.Conflict(new{category="ordinary-authority-refused"});}
            if(signed is null)return Results.NotFound();
            ctx.Response.Headers.CacheControl="no-store";
            return Results.Json(signed,ExecutionContract.Json);
        });
    }
}

// A fixed trusted local Docker-admin entry point. It does not use appsettings,
// caller paths/URLs, browser credentials, or generic command arguments.
// Docker's independently inspected full engine identity is the authority;
// the actual hostname and pinned data inode inside the container are
// additional checks, not a substitute for that external trust boundary.
internal static class OrdinaryCatalogAuthorityAdmin
{
    const string DataRoot="/data";
    const int InternalApiPort=8080;
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json){PropertyNameCaseInsensitive=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=32};
    static void Require([DoesNotReturnIf(false)]bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Ordinary catalog authority refused: "+reason+".");}
    internal static async Task<int> Command(string[] args)
    {
        try
        {
            // No command or environment is supplied by a browser. Require
            // the normal image's ordinary worker runtime and private stdin.
            Require(args.Length==6&&args[0]=="--admin-candidate-authority"&&OperatingSystem.IsLinux()&&Console.IsInputRedirected&&
                OrdinaryInstalledEnvironment.IsExactCurrent()&&
                OrdinaryCatalogAuthorityService.NativeContainer(Environment.MachineName)&&!File.Exists(Path.Combine(DataRoot,"deployment-paused")),
                "fixed trusted ordinary container command required");
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var request=await ReadRequest(Console.OpenStandardInput(),deadline.Token);
            InstalledCatalogCurrency.ValidateProvisionRequest(request,args[1],args[2],args[3],args[4],args[5],DateTimeOffset.UtcNow);
            Require(Environment.MachineName==request.ContainerId[..12],"actual container hostname differs");
            var authority=await ProvisionAsync(request,DataRoot,Environment.MachineName,InternalApiPort,deadline.Token);
            // Only the public authority is printed. Key bytes, record paths,
            // internal exceptions, credentials and input are never printed.
            Console.WriteLine(ExecutionContract.Serialize(authority));return 0;
        }
        catch(Exception)
        {
            Console.Error.WriteLine("Ordinary catalog authority provisioning refused; no retry or replacement was authorized.");return 1;
        }
    }
    internal static async Task<InstalledCatalogCurrencyProvisionRequest> ReadRequest(Stream input,CancellationToken ct)
    {
        int max=InstalledCatalogCurrency.MaximumProvisionBytes;var bytes=new byte[max+1];int used=0;
        while(used<bytes.Length){int count=await input.ReadAsync(bytes.AsMemory(used),ct);if(count==0)break;used+=count;}
        Require(used is >0&&used<=max,"bounded exact private provision request");
        var request=JsonSerializer.Deserialize<InstalledCatalogCurrencyProvisionRequest>(bytes.AsSpan(0,used),Strict)
            ??throw new InvalidDataException("Ordinary authority request missing.");
        Require(bytes.AsSpan(0,used).SequenceEqual(Utf8.GetBytes(ExecutionContract.Serialize(request))),"canonical private request required");
        return request;
    }
    // Only the fixed public CLI supplies DataRoot/8080. Internal generated
    // tests use an isolated temp catalog and real loopback endpoint.
    internal static async Task<InstalledCatalogCurrencyAuthority> ProvisionAsync(InstalledCatalogCurrencyProvisionRequest request,
        string root,string hostname,int port,CancellationToken ct)
    {
        InstalledCatalogCurrency.ValidateProvisionRequest(request,request.InstallationId,request.ManifestSha256,request.ContainerId,
            request.VolumeName,request.ImageId,DateTimeOffset.UtcNow);
        Require(OrdinaryCatalogAuthorityService.NativeContainer(hostname)&&hostname==request.ContainerId[..12]&&
            !File.Exists(Path.Combine(root,"deployment-paused")),"actual running ordinary catalog required");
        (string RequestSha256,ReviewConnectionLease Lease) Access()
        {
            var accessStorage=new OrdinaryReviewAccessStorage(root,hostname);
            var now=DateTimeOffset.UtcNow;
            var record=accessStorage.ReadCurrent(now);
            Require(record is not null&&!record.Revoked&&(record.Renewal is null||record.Adopted)&&record.Request.Profile.Active(now)&&
                record.Request.InstallationId==request.InstallationId&&record.Request.ContainerId==request.ContainerId&&
                record.Request.VolumeName==request.VolumeName&&record.Request.ImageId==request.ImageId&&
                record.Request.ManifestSha256==request.ManifestSha256,
                "exact current active adopted installed review authorization for provision is absent");
            // Trusted admin observes the ordinary catalog read-only. A
            // profile alone does not authorize provision: bind the exact
            // durable active lease of its current adopted generation.
            var connection=new SqliteConnectionStringBuilder{DataSource=Path.Combine(root,"catalog.db"),
                Mode=SqliteOpenMode.ReadOnly,Pooling=false,DefaultTimeout=5}.ToString();
            using var db=new Catalog(new DbContextOptionsBuilder<Catalog>().UseSqlite(connection).Options);
            var state=ReadOnlyConnection.ReadState(db);
            now=DateTimeOffset.UtcNow;
            var profile=record.Request.Profile;
            Require(state is not null&&!state.Revoked&&ReadOnlyConnection.Matches(state,record,record.Renewal?.Generation??0)&&
                state.Lease is { } lease&&Guid.TryParseExact(lease.SessionId,"N",out var session)&&session!=Guid.Empty&&
                lease.SessionId==session.ToString("N")&&lease.RootId==profile.RootId&&lease.IssuedUtc.Offset==TimeSpan.Zero&&
                lease.ExpiresUtc.Offset==TimeSpan.Zero&&lease.IssuedUtc>=profile.IssuedUtc&&lease.IssuedUtc<=now&&
                lease.ExpiresUtc<=profile.ExpiresUtc&&lease.ExpiresUtc<=lease.IssuedUtc.AddHours(1)&&lease.ExpiresUtc>now&&
                profile.Active(now)&&accessStorage.ReadCurrent(now)==record,
                "exact current durable active review lease changed or absent");
            return(record.RequestSha256,state.Lease!);
        }
        var instance=await Instance(port,request.ContainerId,ct);var access=Access();
        await CatalogCandidateCurrency.VerifyAsync(port,Utf8.GetBytes(request.SelectionJson),request.SelectionSha256,ct);
        Require(await Instance(port,request.ContainerId,ct)==instance&&Access()==access,
            "ordinary process or review authorization changed during trusted provision");
        ct.ThrowIfCancellationRequested();
        var authority=new OrdinaryCatalogAuthorityStorage(root).Create(request,instance,access.RequestSha256,DateTimeOffset.UtcNow);
        Require(await Instance(port,request.ContainerId,ct)==instance&&Access()==access,
            "ordinary process or review authorization changed after provision; retain unusable record");
        return authority;
    }
    internal static async Task<InstalledCatalogCurrencyInstance> Instance(int port,string containerId,CancellationToken ct)
    {
        Require(port is >=1024 and <=65535,"exact internal ordinary catalog port");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(10));
        using var http=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false,
            AutomaticDecompression=DecompressionMethods.None,ConnectTimeout=TimeSpan.FromSeconds(5),MaxResponseHeadersLength=16}){Timeout=Timeout.InfiniteTimeSpan};
        using var response=await http.GetAsync($"http://127.0.0.1:{port}{InstalledCatalogCurrency.InstancePath}",HttpCompletionOption.ResponseHeadersRead,deadline.Token);
        Require(response.StatusCode==HttpStatusCode.OK&&response.Content.Headers.ContentType?.MediaType=="application/json"&&
            response.Content.Headers.ContentLength is not >8192&&response.Content.Headers.ContentEncoding.Count==0,"ordinary process instance unavailable");
        using var stream=await response.Content.ReadAsStreamAsync(deadline.Token);
        var bytes=new byte[8193];int used=0;
        while(used<bytes.Length){int n=await stream.ReadAsync(bytes.AsMemory(used),deadline.Token);if(n==0)break;used+=n;}
        Require(used is >0 and <=8192,"bounded ordinary process instance");
        var instance=JsonSerializer.Deserialize<InstalledCatalogCurrencyInstance>(bytes.AsSpan(0,used),Strict)
            ??throw new InvalidDataException("Ordinary process instance missing.");
        Require(bytes.AsSpan(0,used).SequenceEqual(Utf8.GetBytes(ExecutionContract.Serialize(instance))),"exact canonical ordinary process instance");
        InstalledCatalogCurrency.ValidateInstance(instance,containerId);return instance;
    }
}
