using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.Json;
using Library.Execution;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Library.Api;

internal sealed class OrdinaryCatalogPromotion
{
    readonly LibraryOptions options;
    readonly OrdinaryCatalogPromotionStorage storage;
    readonly string hostname;
    readonly bool ordinary,strictRuntime;
    internal static bool ExactOrdinaryScope(LibraryOptions options,string host,bool linux,bool exactEnvironment)=>
        linux&&exactEnvironment&&NativeContainer(host)&&options.CatalogPromotion is null&&
        OrdinaryCatalogAuthorityService.ExactOrdinaryOptions(options);
    internal OrdinaryCatalogPromotion(LibraryOptions options):this(options,options.DataPath,Environment.MachineName,
        ExactOrdinaryScope(options,Environment.MachineName,OperatingSystem.IsLinux(),OrdinaryInstalledEnvironment.IsExactCurrent()))
    {strictRuntime=true;}
    // Internal generated protocol seam only, never selectable by normal
    // config, route, or caller paths. Legacy configured fixture is separate.
    internal OrdinaryCatalogPromotion(LibraryOptions options,string root,string hostname,bool container)
    {
        this.options=options;this.hostname=hostname;storage=new(root);
        ordinary=container&&NativeContainer(hostname)&&options.ExecutionBackend==ExecutionMode.Windows&&
            !options.CandidateQueueFixture&&!options.CandidateRecoveryScope&&!options.CandidateFullTitleScope;
    }
    internal static bool NativeContainer(string host)=>host is {Length:12}&&host.All(char.IsAsciiHexDigitLower)&&host.Any(c=>c!='0');
    // This is a collision/refusal check only. Configured roots never
    // introduce or override the independently reviewed ordinary binding.
    internal static bool CompatibleRoots(CatalogPromotionDestinationBinding binding,IEnumerable<(string Id,string Role,string WindowsPath)> roots)
    {
        var configured=roots.ToArray();
        var matches=configured.Where(r=>string.Equals(r.Id,binding.RootId,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(matches.Length>1||matches.Length==1&&(matches[0].Id!=binding.RootId||matches[0].Role!="library"||
            CatalogCandidatePromotionContract.LibraryRootMapping(matches[0].Id,matches[0].WindowsPath)!=binding.MappingSha256))return false;
        static bool Under(string a,string b)=>a.Equals(b,StringComparison.OrdinalIgnoreCase)||a.StartsWith(b.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
        foreach(var other in configured.Where(x=>!x.Id.Equals(binding.RootId,StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrEmpty(x.WindowsPath)))
        {
            string path=other.WindowsPath.Replace('/','\\').TrimEnd('\\');
            if(Under(path,binding.WindowsPath)||Under(binding.WindowsPath,path))return false;
        }
        return true;
    }
    internal CatalogPromotionProvisioning? Read(long copyId)=>
        ordinary&&options.ExecutionBackend==ExecutionMode.Windows&&!options.CandidateQueueFixture&&
        !options.CandidateRecoveryScope&&!options.CandidateFullTitleScope&&
        (!strictRuntime||ExactOrdinaryScope(options,hostname,OperatingSystem.IsLinux(),OrdinaryInstalledEnvironment.IsExactCurrent()))?storage.ReadProvision(copyId,hostname):null;
}

// The fixed trusted admin command is provision-only. It cannot execute
// a publication, import a receipt, approve a job or issue a private key.
internal static class OrdinaryCatalogPromotionAdmin
{
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json){PropertyNameCaseInsensitive=false,
        UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=64};
    static void Require([DoesNotReturnIf(false)]bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Ordinary catalog promotion refused: "+reason+".");}
    internal static async Task<int> Command(string[] args)
    {
        try
        {
            Require(args.Length==7&&args[0]=="--admin-candidate-promotion"&&OperatingSystem.IsLinux()&&Console.IsInputRedirected&&
                OrdinaryInstalledEnvironment.IsExactCurrent()&&
                OrdinaryCatalogPromotion.NativeContainer(Environment.MachineName)&&!File.Exists("/data/deployment-paused"),
                "fixed trusted ordinary container scope required");
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var request=CatalogPromotionProvisionContract.Parse<CatalogPromotionProvisionRequest>(
                await Read(Console.OpenStandardInput(),CatalogPromotionProvisionContract.MaximumRequestBytes,deadline.Token),
                CatalogPromotionProvisionContract.MaximumRequestBytes);
            Require(CatalogCandidatePromotionContract.Digest(request)==args[6],"exact independently approved canonical request digest differs");
            CatalogPromotionProvisionContract.ValidateRequest(request,args[1],args[2],args[3],args[4],args[5],DateTimeOffset.UtcNow);
            // Exact actual API must expose the established ordinary instance,
            // which is gated on the full ordinary configuration, not merely
            // the environment of this separate local administrative process.
            var instance=await OrdinaryCatalogAuthorityAdmin.Instance(8080,request.ContainerId,deadline.Token);
            var authority=await ProvisionAsync(request,"/data",Environment.MachineName,8080,deadline.Token);
            Require(await OrdinaryCatalogAuthorityAdmin.Instance(8080,request.ContainerId,deadline.Token)==instance,
                "ordinary API changed during promotion provision; retained record requires review");
            Console.WriteLine(ExecutionContract.Serialize(authority));return 0;
        }
        catch(Exception)
        {
            Console.Error.WriteLine("Ordinary candidate promotion provisioning refused; no retry or replacement was authorized.");return 1;
        }
    }
    internal static async Task<byte[]> Read(Stream stream,int maximum,CancellationToken ct)
    {
        var bytes=new byte[maximum+1];int used=0;
        while(used<bytes.Length){int n=await stream.ReadAsync(bytes.AsMemory(used),ct);if(n==0)break;used+=n;}
        Require(used>0&&used<=maximum,"bounded exact input required");return bytes[..used];
    }
    internal static async Task<CatalogPromotionProvisionAuthority> ProvisionAsync(CatalogPromotionProvisionRequest request,
        string root,string hostname,int port,CancellationToken ct)
    {
        CatalogPromotionProvisionContract.ValidateRequest(request,request.InstallationId,request.ManifestSha256,request.ContainerId,
            request.VolumeName,request.ImageId,DateTimeOffset.UtcNow);
        Require(OrdinaryCatalogPromotion.NativeContainer(hostname)&&hostname==request.ContainerId[..12]&&port is >=1024 and <=65535&&
            !File.Exists(Path.Combine(root,"deployment-paused")),"running ordinary catalog required");
        var access=ActiveAccess(root,hostname,request);
        using var http=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false,
            AutomaticDecompression=DecompressionMethods.None,ConnectTimeout=TimeSpan.FromSeconds(5),MaxResponseHeadersLength=16})
            {BaseAddress=new Uri($"http://127.0.0.1:{port}"),Timeout=TimeSpan.FromSeconds(15)};
        using(var execution=JsonDocument.Parse(await Get(http,"/api/execution",8192,ct)))
        {
            var e=execution.RootElement;
            Require(e.GetProperty("backend").GetString()==ExecutionMode.Windows&&e.GetProperty("workspaceMode").GetString()=="catalog"&&
                !e.GetProperty("candidateQueueEnabled").GetBoolean()&&!e.GetProperty("localExecution").GetBoolean(),"exact ordinary catalog service required");
        }
        using(var settings=JsonDocument.Parse(await Get(http,"/api/settings",256*1024,ct)))
        {
            var roots=settings.RootElement.GetProperty("roots").EnumerateArray().Select(r=>
                (r.GetProperty("id").GetString()??"",r.GetProperty("role").GetString()??"",r.GetProperty("windowsPath").GetString()??""));
            Require(OrdinaryCatalogPromotion.CompatibleRoots(request.DestinationBinding,roots),"current configured root conflicts with independently reviewed destination");
        }
        var body=new CatalogCandidateSelectionVerifyRequest(ExecutionContract.Serialize(request.History.Selection),request.History.SelectionSha256);
        using var query=new HttpRequestMessage(HttpMethod.Post,"/api/media/candidate-selection/verify")
            {Content=new StringContent(ExecutionContract.Serialize(body),Encoding.UTF8,"application/json")};
        var bytes=await Send(http,query,4*CatalogCandidateSelectionContract.MaximumBytes+8192,ct);
        var current=JsonSerializer.Deserialize<CatalogCandidateSelectionPreview>(bytes,Strict)??throw new InvalidDataException("Current selection response missing.");
        Require(current.SelectionSha256==request.History.SelectionSha256&&current.SelectionJson==body.SelectionJson&&
            ExecutionContract.Serialize(current.Selection)==body.SelectionJson,"current selection differs from independently reviewed history");
        CatalogCandidateSelectionContract.ValidateApproved(current.Selection,current.SelectionSha256);
        ct.ThrowIfCancellationRequested();Require(!File.Exists(Path.Combine(root,"deployment-paused"))&&ActiveAccess(root,hostname,request)==access,"catalog paused or review generation changed before provision");
        // A concurrent catalog change is never trusted by this record:
        // Preview, Approval, and Import independently repeat the live binding.
        var authority=new OrdinaryCatalogPromotionStorage(root).Create(request,DateTimeOffset.UtcNow,access.RequestSha256);
        Require(ActiveAccess(root,hostname,request)==access,"review authorization changed after provision; retained record requires review");
        return authority;
    }
    internal static (string RequestSha256,ReviewConnectionLease Lease) ActiveAccess(string root,string hostname,CatalogPromotionProvisionRequest request)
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
    static async Task<byte[]> Get(HttpClient client,string path,int max,CancellationToken ct)
    {using var query=new HttpRequestMessage(HttpMethod.Get,path);return await Send(client,query,max,ct);}
    static async Task<byte[]> Send(HttpClient client,HttpRequestMessage query,int max,CancellationToken ct)
    {
        using var response=await client.SendAsync(query,HttpCompletionOption.ResponseHeadersRead,ct);
        Require(response.StatusCode==HttpStatusCode.OK&&response.Content.Headers.ContentType?.MediaType=="application/json"&&
            !(response.Content.Headers.ContentLength>max)&&response.Content.Headers.ContentEncoding.Count==0,"current ordinary catalog verification refused");
        using var stream=await response.Content.ReadAsStreamAsync(ct);return await Read(stream,max,ct);
    }
}
