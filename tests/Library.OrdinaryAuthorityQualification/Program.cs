using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Execution;

// Hosted Linux disposable-container qualification only. No source media,
// private real credentials, ordinary installation discovery, registry push,
// Docker socket inside the container, or production host access.
if(!OperatingSystem.IsLinux()||args.Length!=1||args[0].Length!=71||!args[0].StartsWith("sha256:",StringComparison.Ordinal)||
    !args[0][7..].All(char.IsAsciiHexDigitLower))throw new InvalidDataException("Exact freshly built local image ID required for generated qualification.");
string image=args[0],install=Id(),generation=Id(),volume=$"library-{install}-{generation}-data",name=$"library-{install}-{generation}-api";
string manifest=H('b'),token=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)),tokenSha=Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
string sourceFolder=@"C:\Invented-Ordinary-Authority-"+Id();
int port;var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();try{port=((IPEndPoint)listener.LocalEndpoint).Port;}finally{listener.Stop();}
string origin=$"http://127.0.0.1:{port}";string? containerId=null;ReviewConnectionProfile? profile=null;ReviewConnectionLease? lease=null;
using var http=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=new Uri(origin),Timeout=TimeSpan.FromSeconds(15)};
try
{
    Require((await Run(["image","inspect","--format","{{.Id}}",image])).Trim()==image,"Exact local test image absent");
    Require((await Docker(["volume","inspect",volume])).Exit!=0,"Fresh generated volume required");
    Require((await Docker(["container","inspect",name])).Exit!=0,"Fresh generated container required");
    Require((await Run(["volume","create","--name",volume,"--label","com.library.install="+install])).Trim()==volume,"Exact generated volume creation");
    var started=await Run(["run","--detach","--name",name,"--label","com.library.install="+install,"--restart","no","--read-only",
        "--cap-drop","ALL","--security-opt","no-new-privileges:true","--tmpfs","/tmp","--publish",$"127.0.0.1:{port}:8080",
        "--mount",$"type=volume,src={volume},dst=/data","--env","Library__DataPath=/data","--env","Library__ExecutionBackend=windows-worker",
        image]);
    containerId=started.Trim();Require(containerId.Length==64&&containerId.All(char.IsAsciiHexDigitLower),"Exact Docker engine container ID required");
    await AssertOwner(containerId);await WaitReady();
    Require(!(await Connection()).GetProperty("configured").GetBoolean(),"Fresh ordinary container must have no static or dynamic review profile");
    using(var unconfigured=await WorkerLease())Require(unconfigured.StatusCode==HttpStatusCode.NotFound,"No worker access before trusted provisioning");
    var now=DateTimeOffset.UtcNow;
    profile=new(Id(),sourceFolder,origin,tokenSha,now.AddSeconds(-1),now.AddMinutes(9));
    var reviewRequest=new InstalledReviewAccessProvisionRequest(1,InstalledReviewAccess.Scope,install,manifest,
        containerId,volume,image,port,profile,InstalledReviewAccess.Digest(profile));
    var reviewSha=InstalledReviewAccess.Digest(reviewRequest);
    var wrongReview=await ProvisionReviewRaw(reviewRequest,H('f'));
    Require(wrongReview.Exit!=0&&string.IsNullOrWhiteSpace(wrongReview.Output),"Incorrect review profile approval refused");
    var expiredProfile=profile with{IssuedUtc=now.AddMinutes(-2),ExpiresUtc=now.AddMinutes(-1)};
    var expiredReview=reviewRequest with{Profile=expiredProfile,ProfileSha256=InstalledReviewAccess.Digest(expiredProfile)};
    var expiredProvision=await ProvisionReviewRaw(expiredReview,InstalledReviewAccess.Digest(expiredReview));
    Require(expiredProvision.Exit!=0&&string.IsNullOrWhiteSpace(expiredProvision.Output),"Expired review profile refused");
    Require(!(await Connection()).GetProperty("configured").GetBoolean(),"Rejected provisioning must not grant worker access");
    var provisioned=await ProvisionReviewRaw(reviewRequest,reviewSha);
    Require(provisioned.Exit==0,"Actual trusted hash-only review provisioning");
    _=InstalledReviewAccess.ReadReceipt(Utf8(provisioned.Output.TrimEnd('\r','\n')),reviewRequest,reviewSha);
    var reviewReplay=await ProvisionReviewRaw(reviewRequest,reviewSha);
    Require(reviewReplay.Exit!=0&&string.IsNullOrWhiteSpace(reviewReplay.Output),"Create-only review profile replay refused");
    lease=await Connect();
    var selection=await Scan();var instance=await Instance();
    var request=Request(selection);
    using(var fake=ECDsa.Create(ECCurve.NamedCurves.nistP256))
    {
        var invented=InstalledCatalogCurrency.CreateOrdinaryAuthority(request,instance,Convert.ToBase64String(fake.ExportSubjectPublicKeyInfo()),DateTimeOffset.UtcNow);
        var challenge=InstalledCatalogCurrency.Challenge(invented,D(invented),Utf8(selection.SelectionJson),DateTimeOffset.UtcNow);
        using var absent=await Post(InstalledCatalogCurrency.Path,challenge);
        Require(absent.StatusCode==HttpStatusCode.NotFound,"Unprovisioned ordinary authority must be absent");
    }
    // Wrong fixed trusted command binding never creates an authority.
    var wrong=await Docker(["exec","-i",containerId,"dotnet","/app/Library.Api.dll","--admin-candidate-authority",
        install,H('f'),containerId,volume,image],J(request));
    Require(wrong.Exit!=0&&string.IsNullOrWhiteSpace(wrong.Output),"Wrong trusted invocation refused without public authority");
    var authority=await Provision(request);
    Require(authority.Scope==InstalledCatalogCurrency.OrdinaryScope&&authority.JobId==request.JobId&&authority.CatalogInstanceId==instance.CatalogInstanceId&&
        authority.ContainerId==containerId&&authority.VolumeName==volume&&authority.ImageId==image&&authority.GenerationId==request.GenerationId&&authority.FixtureEvidenceSha256 is null,
        "Public authority matches exact current engine and process");
    var nonce=InstalledCatalogCurrency.Challenge(authority,D(authority),Utf8(selection.SelectionJson),DateTimeOffset.UtcNow);
    using(var signedResponse=await Post(InstalledCatalogCurrency.Path,nonce))
    {
        Require(signedResponse.StatusCode==HttpStatusCode.OK,"Actual ordinary signed verification required");
        var signed=JsonSerializer.Deserialize<InstalledCatalogCurrencySignedProof>(await signedResponse.Content.ReadAsStringAsync(),ExecutionContract.Json)!;
        InstalledCatalogCurrency.Verify(authority,D(authority),nonce,signed,DateTimeOffset.UtcNow);
    }
    using(var replay=await Post(InstalledCatalogCurrency.Path,nonce))Require(replay.StatusCode==HttpStatusCode.Conflict,"Repeated exact nonce refused");
    var duplicate=await ProvisionRaw(request);Require(duplicate.Exit!=0&&string.IsNullOrWhiteSpace(duplicate.Output),"Duplicate per-job authority refused");
    Console.WriteLine("Generated ordinary container: exact admin provision, real catalog selection, signed proof and replay/collision guards passed.");

    await Run(["restart","--time","10",containerId]);await AssertOwner(containerId);await WaitReady();
    var restarted=await Instance();Require(restarted.CatalogInstanceId!=instance.CatalogInstanceId,"Actual API process instance must change after restart");
    var priorLease=lease;
    lease=await Connect();
    Require(lease.SessionId!=priorLease!.SessionId&&lease.RootId==priorLease.RootId,"Restart requires explicit fresh lease for the identical authorized root");
    // Prove the old catalog row remains exact; refusal therefore comes from
    // the previously granted process authority rather than changed metadata.
    await CatalogCandidateCurrency.VerifyAsync(port,Utf8(selection.SelectionJson),selection.SelectionSha256);
    var freshOld=InstalledCatalogCurrency.Challenge(authority,D(authority),Utf8(selection.SelectionJson),DateTimeOffset.UtcNow);
    using(var expiredProcess=await Post(InstalledCatalogCurrency.Path,freshOld))Require(expiredProcess.StatusCode==HttpStatusCode.Conflict,"Old authority refused by restarted ordinary process");
    var oldJob=await ProvisionRaw(request);Require(oldJob.Exit!=0&&string.IsNullOrWhiteSpace(oldJob.Output),"Old job cannot renew after restart");

    var next=Request(selection);var nextAuthority=await Provision(next);
    await InstalledCatalogCurrency.VerifyAsync(port,nextAuthority,D(nextAuthority),Utf8(selection.SelectionJson));
    var rescanned=await Scan();Require(rescanned.Selection.ScanId!=selection.Selection.ScanId,"Actual completed scan changed");
    var stale=InstalledCatalogCurrency.Challenge(nextAuthority,D(nextAuthority),Utf8(selection.SelectionJson),DateTimeOffset.UtcNow);
    using(var staleResponse=await Post(InstalledCatalogCurrency.Path,stale))Require(staleResponse.StatusCode==HttpStatusCode.Conflict,"Stale live catalog scan refuses signed challenge");
    var staleProvision=await ProvisionRaw(Request(selection));
    Require(staleProvision.Exit!=0&&string.IsNullOrWhiteSpace(staleProvision.Output),"Stale catalog refuses trusted provision before authority creation");
    using(var revoked=await Post("/api/review-connection/revoke",new{}))Require(revoked.IsSuccessStatusCode,"Explicit generated review revocation");
    using(var revokedWorker=await WorkerLease())Require(revokedWorker.StatusCode==HttpStatusCode.Unauthorized,"Revoked worker credential refused");
    using(var revokedConnect=await Post("/api/review-connection/connect",new{folder=sourceFolder}))Require(!revokedConnect.IsSuccessStatusCode,"Revoked connection cannot renew");
    Console.WriteLine("Generated ordinary container: exact row retained over restart, old process authority refused, new job and later stale scan guards, create-only review access revocation passed.");
}
finally
{
    // Only test-only exact names with independently matching owner label and
    // exact engine image are eligible for cleanup. Never enumerate/delete any
    // unrelated running container, volume, or media.
    var found=await Docker(["container","inspect",containerId??name]);
    if(found.Exit==0)
    {
        using var state=JsonDocument.Parse(found.Output);var c=state.RootElement[0];
        if(c.GetProperty("Name").GetString()=="/"+name&&c.GetProperty("Image").GetString()==image&&
            c.GetProperty("Config").GetProperty("Labels").GetProperty("com.library.install").GetString()==install)
            await Run(["rm","-f",c.GetProperty("Id").GetString()!]);
        else throw new InvalidDataException("Generated cleanup container ownership differed; retained.");
    }
    var v=await Docker(["volume","inspect",volume]);
    if(v.Exit==0)
    {
        using var state=JsonDocument.Parse(v.Output);var item=state.RootElement[0];
        if(item.GetProperty("Name").GetString()==volume&&item.GetProperty("Labels").GetProperty("com.library.install").GetString()==install)
            await Run(["volume","rm",volume]);
        else throw new InvalidDataException("Generated cleanup volume ownership differed; retained.");
    }
}

static string Id()=>Guid.NewGuid().ToString("N");
static string H(char c)=>new(c,64);
static string J<T>(T value)=>ExecutionContract.Serialize(value);
static string D<T>(T value)=>InstalledCatalogCurrency.Digest(value);
static byte[] Utf8(string value)=>Encoding.UTF8.GetBytes(value);
static void Require(bool condition,string reason){if(!condition)throw new InvalidDataException(reason+".");}
static async Task<(int Exit,string Output)> Docker(string[] arguments,string? stdin=null)
{
    var start=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=stdin is not null,
        RedirectStandardOutput=true,RedirectStandardError=true};
    if(stdin is not null)start.StandardInputEncoding=new UTF8Encoding(false);
    foreach(var argument in arguments)start.ArgumentList.Add(argument);
    using var process=Process.Start(start)??throw new IOException("Generated Docker command unavailable.");
    var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
    using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
    try
    {
        if(stdin is not null){await process.StandardInput.WriteAsync(stdin);process.StandardInput.Close();}
        await process.WaitForExitAsync(timeout.Token);
        var text=await output;_ = await error;Require(text.Length<=2*1024*1024,"Bounded generated Docker output");
        return(process.ExitCode,text);
    }
    catch(OperationCanceledException){process.Kill(entireProcessTree:true);throw new IOException("Generated Docker command timed out.");}
}
static async Task<string> Run(string[] arguments)
{
    var result=await Docker(arguments);Require(result.Exit==0,"Generated Docker command "+arguments[0]+" failed");return result.Output;
}
async Task AssertOwner(string id)
{
    using var doc=JsonDocument.Parse(await Run(["container","inspect",id]));var c=doc.RootElement[0];
    var mounts=c.GetProperty("Mounts").EnumerateArray().Where(x=>x.GetProperty("Type").GetString()!="tmpfs").ToArray();
    var bind=c.GetProperty("HostConfig").GetProperty("PortBindings").GetProperty("8080/tcp");
    Require(c.GetProperty("Id").GetString()==id&&c.GetProperty("Name").GetString()=="/"+name&&c.GetProperty("Image").GetString()==image&&
        c.GetProperty("Config").GetProperty("Hostname").GetString()==id[..12]&&
        c.GetProperty("Config").GetProperty("Labels").GetProperty("com.library.install").GetString()==install&&
        mounts.Length==1&&mounts[0].GetProperty("Name").GetString()==volume&&mounts[0].GetProperty("Destination").GetString()=="/data"&&
        mounts[0].GetProperty("RW").GetBoolean()&&c.GetProperty("HostConfig").GetProperty("ReadonlyRootfs").GetBoolean()&&
        bind.GetArrayLength()==1&&bind[0].GetProperty("HostIp").GetString()=="127.0.0.1"&&bind[0].GetProperty("HostPort").GetString()==port.ToString(),
        "Exact generated engine owner, container hostname, image, volume, readonly root and loopback bind required");
}
async Task WaitReady()
{
    var deadline=DateTimeOffset.UtcNow.AddMinutes(1);
    while(DateTimeOffset.UtcNow<deadline)
    {
        try
        {
            using var response=await http.GetAsync("/api/deployment/readiness");
            if(response.IsSuccessStatusCode)
            {
                using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync());var r=doc.RootElement;
                if(r.GetProperty("ready").GetBoolean()&&!r.GetProperty("paused").GetBoolean()&&r.GetProperty("backend").GetString()=="windows-worker")return;
            }
        }
        catch(HttpRequestException){}
        catch(TaskCanceledException){}
        await Task.Delay(250);
    }
    throw new IOException("Generated ordinary container readiness timed out.");
}
async Task<HttpResponseMessage> Post<T>(string route,T body,bool worker=false)
{
    using var request=new HttpRequestMessage(HttpMethod.Post,route){Content=new StringContent(J(body),Encoding.UTF8,"application/json")};
    if(worker){request.Headers.Authorization=new("Bearer",token);request.Headers.Add("X-Library-Review-Session",lease!.SessionId);}
    return await http.SendAsync(request);
}
Task<(int Exit,string Output)> ProvisionReviewRaw(InstalledReviewAccessProvisionRequest request,string approvedSha)=>Docker(
    ["exec","-i",containerId!,"dotnet","/app/Library.Api.dll","--admin-review-access",install,manifest,containerId!,volume,image,port.ToString(System.Globalization.CultureInfo.InvariantCulture),approvedSha],J(request));
async Task<JsonElement> Connection()
{
    string body=await http.GetStringAsync("/api/review-scan");
    Require(!body.Contains(token,StringComparison.Ordinal)&&!body.Contains(tokenSha,StringComparison.Ordinal),"Review status must not expose credential");
    using var json=JsonDocument.Parse(body);return json.RootElement.GetProperty("connection").Clone();
}
async Task<HttpResponseMessage> WorkerLease()
{
    using var request=new HttpRequestMessage(HttpMethod.Get,"/api/review-connection/worker");
    request.Headers.Authorization=new("Bearer",token);return await http.SendAsync(request);
}
async Task<ReviewConnectionLease> Connect()
{
    var disconnected=await Connection();
    Require(disconnected.GetProperty("configured").GetBoolean()&&disconnected.GetProperty("canConnect").GetBoolean()&&
        disconnected.GetProperty("state").GetString()=="disconnected","Exact remembered access must start disconnected");
    using(var noLease=await WorkerLease())
    {
        Require(noLease.StatusCode==HttpStatusCode.OK,"Remembered credential accepted before explicit Connect");
        string raw=await noLease.Content.ReadAsStringAsync();
        Require(string.IsNullOrWhiteSpace(raw)||raw=="null","Credential alone must not grant worker lease");
    }
    using(var otherFolder=await Post("/api/review-connection/connect",new{folder=sourceFolder+"-other"}))
        Require(!otherFolder.IsSuccessStatusCode,"Different folder cannot use exact reviewed access");
    using(var connected=await Post("/api/review-connection/connect",new{folder=sourceFolder}))
        Require(connected.IsSuccessStatusCode,"Explicit generated ordinary Connect");
    using var response=await WorkerLease();
    Require(response.StatusCode==HttpStatusCode.OK,"Exact worker lease retrieval");
    var value=JsonSerializer.Deserialize<ReviewConnectionLease>(await response.Content.ReadAsStringAsync(),ExecutionContract.Json)!;
    Require(value is not null&&value.RootId==profile!.RootId&&value.ExpiresUtc<=profile.ExpiresUtc&&value.ExpiresUtc>DateTimeOffset.UtcNow,
        "Exact bounded worker lease restricted to approved folder");
    return value!;
}
async Task<CatalogCandidateSelectionPreview> Scan()
{
    async Task<HttpResponseMessage> Poll()
    {
        using var r=new HttpRequestMessage(HttpMethod.Get,"/api/review-worker/command");r.Headers.Authorization=new("Bearer",token);
        r.Headers.Add("X-Library-Review-Session",lease!.SessionId);
        return await http.SendAsync(r);
    }
    using(var connected=await Poll())Require(connected.IsSuccessStatusCode,"Generated read-only worker poll");
    using(var queued=await Post("/api/review-scan",new{folder=sourceFolder}))Require(queued.IsSuccessStatusCode,"Actual generated read-only scan request");
    using var commandResponse=await Poll();Require(commandResponse.IsSuccessStatusCode,"Actual worker scan command");
    var command=JsonSerializer.Deserialize<ReviewScanCommand>(await commandResponse.Content.ReadAsStringAsync(),ExecutionContract.Json)!;
    Require(command.SessionId==lease!.SessionId&&command.RootId==lease.RootId,"Exact generated review lease and root");
    var probe=JsonSerializer.SerializeToElement(new{format=new{format_name="matroska,webm",duration="120.0"},chapters=Array.Empty<object>(),
        streams=new object[]{new{index=0,codec_type="video",codec_name="h264",pix_fmt="yuv420p",field_order="progressive",width=1920,height=1080,
            sample_aspect_ratio="1:1",r_frame_rate="24/1",color_range="tv",color_primaries="unknown",color_transfer="unknown",color_space="unknown"},
            new{index=1,codec_type="audio",codec_name="pcm_s16le"}}});
    var result=new ReviewScanResult(command.Id,lease.SessionId,command.RootId,[new("invented.mkv",new(123456,638923456789012345,"invented-native-observation"),probe)],"ffprobe version generated synthetic metadata");
    using(var scanned=await Post("/api/review-worker/result",result,worker:true))Require(scanned.IsSuccessStatusCode,"Actual completed synthetic metadata scan accepted");
    using var catalog=JsonDocument.Parse(await http.GetStringAsync("/api/catalog?role=source"));var rows=catalog.RootElement.GetProperty("items");
    Require(rows.GetArrayLength()==1,"Exactly one generated catalog source required");
    var copy=rows[0].GetProperty("copy");
    var select=new CatalogCandidateSelectionRequest(copy.GetProperty("id").GetInt64(),copy.GetProperty("assetId").GetInt64(),
        ReviewedPpsCandidateContract.Gpu,["eng"],[new(1,"eng","main")],true,command.Id);
    using var selected=await Post("/api/media/candidate-selection",select);Require(selected.IsSuccessStatusCode,"Actual catalog selection request");
    var preview=JsonSerializer.Deserialize<CatalogCandidateSelectionPreview>(await selected.Content.ReadAsStringAsync(),ExecutionContract.Json)!;
    _=CatalogCandidateSelectionContract.ReadApproved(Utf8(preview.SelectionJson),preview.SelectionSha256);return preview;
}
async Task<InstalledCatalogCurrencyInstance> Instance()
{
    var value=JsonSerializer.Deserialize<InstalledCatalogCurrencyInstance>(await http.GetStringAsync(InstalledCatalogCurrency.InstancePath),ExecutionContract.Json)!;
    InstalledCatalogCurrency.ValidateInstance(value,containerId!);return value;
}
InstalledCatalogCurrencyProvisionRequest Request(CatalogCandidateSelectionPreview preview)=>new(1,InstalledCatalogCurrency.OrdinaryScope,install,manifest,
    containerId!,volume,image,Id(),Id(),H('e'),preview.SelectionSha256,preview.SelectionJson,DateTimeOffset.UtcNow.AddMinutes(5));
Task<(int Exit,string Output)> ProvisionRaw(InstalledCatalogCurrencyProvisionRequest request)=>Docker(["exec","-i",containerId!,
    "dotnet","/app/Library.Api.dll","--admin-candidate-authority",install,manifest,containerId!,volume,image],J(request));
async Task<InstalledCatalogCurrencyAuthority> Provision(InstalledCatalogCurrencyProvisionRequest request)
{
    await AssertOwner(containerId!);var result=await ProvisionRaw(request);Require(result.Exit==0,"Trusted fixed Docker-admin authority provisioning");
    string text=result.Output.TrimEnd('\r','\n');var authority=JsonSerializer.Deserialize<InstalledCatalogCurrencyAuthority>(text,ExecutionContract.Json)!;
    Require(text==J(authority)&&authority.JobId==request.JobId,"Only canonical public authority returned");
    return InstalledCatalogCurrency.Read(Utf8(text),D(authority),install,manifest,request.PlanSha256,request.SelectionSha256,DateTimeOffset.UtcNow);
}
