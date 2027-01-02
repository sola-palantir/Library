using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;

namespace Library.Api;

// Explicit qualification-only composition of the product queue read model
// and controls. This is not an installed-worker grant issuer, dispatch route,
// source path authority or production feature activation.
internal sealed class CandidateQueueFixture
{
    readonly NativeCandidateQueueStore? store;
    readonly ManagedCandidateAppSession? managed;
    readonly ManagedRecoveryAppSession? recovery;
    readonly string token=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    static readonly JsonSerializerOptions Strict = new(ExecutionContract.Json) {
        PropertyNameCaseInsensitive=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,MaxDepth=16 };
    sealed record ControlRequest([property:JsonRequired] long ExpectedRevision,[property:JsonRequired] string Action);
    internal CandidateQueueFixture(NativeCandidateQueueStore store,ManagedCandidateAppSession? managed=null)=>(this.store,this.managed)=(store,managed);
    internal CandidateQueueFixture(ManagedRecoveryAppSession recovery)=>this.recovery=recovery;
    sealed record RecoveryRequest([property:JsonRequired] long ExpectedRevision,[property:JsonRequired] string CommandSha256,[property:JsonRequired] string RecoveryPlanSha256);
    sealed record StartRequest([property:JsonRequired] long ExpectedRevision,[property:JsonRequired] string CommandSha256);
    internal bool IsRecovery=>recovery is not null;
    internal bool IsManagedFullTitle=>managed?.IsFullTitle==true;
    internal void Stop(){managed?.Stop();recovery?.Stop();}
    static string Id()=>Guid.NewGuid().ToString("N");
    static string Digest<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}

    internal static int? ExplicitLoopbackPort(LibraryOptions options,IConfiguration config)
    {
        if(!options.CandidateQueueFixture)return null;
        var value=config["urls"];
        Require(value is not null&&Uri.TryCreate(value,UriKind.Absolute,out var address)&&
            address.Scheme=="http"&&address.Host=="127.0.0.1"&&address.Port is >0 and <=65535&&
            value==$"http://127.0.0.1:{address.Port}"&&!config.GetSection("Kestrel:Endpoints").Exists(),
            "Candidate fixture requires an explicit exclusive IPv4 loopback HTTP bind.");
        return new Uri(value!).Port;
    }

    // This flag is explicitly unusable in ordinary app mode. Its dedicated
    // fresh parent contains only a catalog and a separate invented queue.
    // No media/storage root, worker/live credentials, deployment or imported
    // review connection is allowed. Never reuse/overwrite an existing queue.
    internal static CandidateQueueFixture? CreateIfRequested(LibraryOptions options,string environment,int? supervisedCatalogPort=null,InstalledCandidateSupervisor? candidateSupervisor=null)
    {
        Require((supervisedCatalogPort is null)==(candidateSupervisor is null),"Actual inherited installed supervisor required for catalog-bound admission.");
        Require(supervisedCatalogPort is null||options.CandidateQueueFixture&&options.CandidateFullTitleScope&&!options.CandidateRecoveryScope,
            "Installed catalog binding requires isolated strict full-title scope.");
        Require(!options.CandidateRecoveryScope||options.CandidateQueueFixture&&!options.CandidateFullTitleScope,
            "Recovery scope requires its own explicit isolated candidate gate.");
        Require(!options.CandidateFullTitleScope || options.CandidateQueueFixture,
            "Full-title scope requires explicit isolated candidate gate.");
        if(!options.CandidateQueueFixture)
        {
            Require(environment is not ("CandidateFullTitle" or "CandidateRecovery"),"Full-title environment requires explicit isolated candidate gate.");
            return null;
        }
        Require(environment==(options.CandidateRecoveryScope?"CandidateRecovery":options.CandidateFullTitleScope?"CandidateFullTitle":"CandidateQualification")&&options.ExecutionBackend==ExecutionMode.Windows&&
            options.Roots.Count==0&&options.WorkerQualification is null&&options.ReviewSession is null&&
            options.ReadOnlyConnection is null&&options.FfmpegPath is null&&options.FfprobePath is null&&
            !options.EnableSampleRemux&&!options.EnableSampleEncode&&!options.EnableSampleHandoff&&options.SampleHandoffGrant is null&&
            Environment.GetEnvironmentVariable("LIBRARY_RESTORE_REVIEWED_SHA256") is null&&
            Environment.GetEnvironmentVariable("LIBRARY_MANAGED_START_PAUSED") is null,
            "Candidate fixture requires explicit isolated qualification mode and no live media or deployment configuration.");
        string data=Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.DataPath));
        Require(Path.IsPathFullyQualified(options.DataPath)&&data==options.DataPath&&Path.GetFileName(data)=="catalog",
            "Candidate fixture requires a canonical dedicated catalog path.");
        var parent=Directory.GetParent(data)??throw new InvalidOperationException("Dedicated fixture parent required.");
        if(options.CandidateRecoveryScope)
        {
            Require(options.CandidateManagedPlanPath is not null&&options.CandidateManagedPlanSha256 is not null,
                "Recovery scope requires an exact independently approved recovery plan.");
            return new(ManagedRecoveryAppSession.Create(options,parent.FullName));
        }
        Require(!options.CandidateFullTitleScope || (options.CandidateManagedPlanPath is not null && options.CandidateManagedPlanSha256 is not null),
            "Full-title scope requires an exact administrator-approved plan and digest.");
        if(options.CandidateManagedPlanPath is not null||options.CandidateManagedPlanSha256 is not null)
        {
            var actual=ManagedCandidateAppSession.Create(options,parent.FullName,supervisedCatalogPort,candidateSupervisor);
            return new(actual.Store,actual);
        }
        const string prefix="library-candidate-product-qualification-";
        Require(parent.Exists&&parent.Name.StartsWith(prefix,StringComparison.Ordinal)&&
            Guid.TryParseExact(parent.Name[prefix.Length..],"N",out var id)&&id!=Guid.Empty&&
            !Directory.EnumerateFileSystemEntries(parent.FullName).Any(),"Candidate fixture requires a fresh empty named scratch parent.");
        for(DirectoryInfo? dir=parent;dir is not null;dir=dir.Parent)
            Require((dir.Attributes&FileAttributes.ReparsePoint)==0,"Candidate fixture parent must not traverse links or reparse points.");
        var database=Path.Combine(parent.FullName,"candidate-queue.sqlite");
        var store=NativeCandidateQueueStore.Create(database);
        var now=DateTimeOffset.UtcNow;
        var cap=new NativeCandidateCapability(1,Id(),new string('a',40),NativeCandidateSupervision.FfmpegSha256,
            NativeCandidateSupervision.FfprobeSha256,[ReviewedPpsCandidateContract.Cpu,ReviewedPpsCandidateContract.Gpu],
            [new("fixture-source",NativeCandidateSupervision.SourceRole),new("fixture-stage",NativeCandidateSupervision.StageRole)]);
        var grant=new NativeCandidateGrant(1,Id(),cap.WorkerId,Digest(cap),"fixture-source","fixture-stage",now,now.AddHours(2));
        foreach(var (number,profile) in new[]{(1,ReviewedPpsCandidateContract.Cpu),(2,ReviewedPpsCandidateContract.Gpu),(3,ReviewedPpsCandidateContract.Cpu)})
        {
            // Structural fixture metadata only; no file exists, native claim
            // authority cannot be issued to a live process or published.
            var source=new WorkerSource("fixture-source",$"invented-{number}.mkv",
                new(2000000,number,$"1:2:{number}"),Digest($"invented source {number}"));
            var review=new AvcUnspecifiedSourceReview(source,number,number,["eng"],[new(1,"eng","main")],true);
            var command=new ReviewedPpsCandidateCommand(new(review,ReviewedPpsCandidateContract.SourceAlgorithm),
                Digest($"invented proof {number}"),Id(),"fixture-stage",profile,true);
            var approval=new NativeCandidateApproval(1,Id(),grant.GrantId,Digest(command),command.SourceProofSha256,
                NativeCandidateSupervision.HdrAbsent,NativeCandidateSupervision.NativeEvidence,now,grant.ExpiresUtc,Digest(grant));
            var snapshot=store.Admit(command,cap,grant,approval,now);
            if(number==1)
            {
                var claim=store.Claim(command.JobId,snapshot.State.Revision,cap.WorkerId,now);
                store.ReportProgress(command.JobId,claim.ClaimId,claim.WorkerId,new(1,"hashing-source",0,2000000,0,11),now);
                store.ReportProgress(command.JobId,claim.ClaimId,claim.WorkerId,new(2,"encoding",100000,2000000,4,11,24,96,24,3),now);
            }
        }
        return new(NativeCandidateQueueStore.Open(database,store.InstanceId));
    }
    object View()=>recovery is not null?recovery.View(token):managed is not null?managed.View(token):new {
        mode="invented-queue",label="Invented queue qualification (no real encoding)",controlToken=token,
        jobs=store!.ListReviews().Select(j=>new {
            jobId=j.Command.JobId,
            sourceLabel=j.Command.SourceReview.Review.SourceAssetId switch {
                1=>"Invented running CPU",2=>"Invented queued GPU",3=>"Invented queued CPU",_=>"Unexpected invented source"},
            sourceSha256=j.Command.SourceReview.Review.Source.Sha256,commandSha256=Digest(j.Command),
            sourceProofSha256=j.Command.SourceProofSha256,profile=j.Command.Profile,command=j.Command,snapshot=j.Snapshot
        }).ToArray()
    };
    internal static bool Local(HttpContext context)
    {
        var remote=context.Connection.RemoteIpAddress;
        var local=context.Connection.LocalIpAddress;
        var host=context.Request.Host.Host;
        var origins=context.Request.Headers.Origin;
        var origin=$"{context.Request.Scheme}://{context.Request.Host}";
        return remote is not null&&local is not null&&IPAddress.IsLoopback(remote)&&IPAddress.IsLoopback(local)&&
            host=="127.0.0.1"&&context.Request.Host.Port==context.Connection.LocalPort&&
            context.Request.Headers["Sec-Fetch-Site"]!="cross-site"&&
            (origins.Count==0||origins.Count==1&&origins[0]==origin);
    }
    bool Token(HttpContext c)
    {
        var supplied=c.Request.Headers["X-Qualification-Control"];
        return supplied.Count==1&&supplied[0] is { } value&&value.Length==token.Length&&
            CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(value),System.Text.Encoding.UTF8.GetBytes(token));
    }
    internal static string StateRefusalCategory(Exception error)=>error switch
    {
        IOException io when io.Message=="Terminal store operation wait exceeded its bounded deadline."=>"terminal-operation-timeout",
        InvalidDataException=>"terminal-witness-integrity-refused",
        IOException=>"terminal-witness-io-refused",
        Microsoft.Data.Sqlite.SqliteException=>"terminal-state-database-refused",
        _=>"candidate-state-refused"
    };
    internal static void Map(WebApplication app,CandidateQueueFixture? fixture)
    {
        // Explicit 404s (not the SPA fallback) when disabled. No state or
        // mutation endpoint on the default catalog-only instance.
        app.MapGet("/api/native-candidates",(HttpContext context)=>{
            if(fixture is null)return Results.NotFound();
            if(!Local(context))return Results.Json(new{category="local-request-refused"},statusCode:403);
            context.Response.Headers.CacheControl="no-store";
            try{return Results.Json(fixture.View(),ExecutionContract.Json);}
            catch(Exception e) when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or JsonException or Microsoft.Data.Sqlite.SqliteException)
            {
                // Never expose raw paths, exception messages, plan/receipt JSON
                // or tokens on a refusal. Do not retry an integrity error.
                return Results.Json(new{category=StateRefusalCategory(e)},statusCode:409);
            }
        });
        app.MapPost("/api/native-candidates/{jobId}/start",async (HttpContext context,string jobId)=>{
            if(fixture?.managed is null)return Results.NotFound();
            if(!Local(context)||!fixture.Token(context))return Results.StatusCode(403);
            if(context.Request.ContentType!="application/json")return Results.StatusCode(415);
            try
            {
                var bytes=new byte[1025];int used=0;
                while(used<bytes.Length)
                {
                    int count=await context.Request.Body.ReadAsync(bytes.AsMemory(used),context.RequestAborted);
                    if(count==0)break;used+=count;
                }
                if(used is <1 or >1024)return Results.BadRequest();
                var start=JsonSerializer.Deserialize<StartRequest>(bytes.AsSpan(0,used),Strict);
                if(start is null||start.ExpectedRevision<0||start.CommandSha256 is null||
                    !Guid.TryParseExact(jobId,"N",out _))return Results.BadRequest();
                fixture.managed.Start(jobId,start.ExpectedRevision,start.CommandSha256);
                context.Response.Headers.CacheControl="no-store";
                return Results.Json(fixture.View(),ExecutionContract.Json,statusCode:202);
            }
            catch(JsonException){return Results.BadRequest();}
        });
        app.MapPost("/api/native-candidates/{jobId}/recover",async (HttpContext context,string jobId)=>{
            if(fixture?.recovery is null)return Results.NotFound();
            if(!Local(context)||!fixture.Token(context))return Results.StatusCode(403);
            if(context.Request.ContentType!="application/json")return Results.StatusCode(415);
            try
            {
                var bytes=new byte[1025];int used=0;
                while(used<bytes.Length)
                {
                    int count=await context.Request.Body.ReadAsync(bytes.AsMemory(used),context.RequestAborted);
                    if(count==0)break;used+=count;
                }
                if(used is <1 or >1024)return Results.BadRequest();
                var request=JsonSerializer.Deserialize<RecoveryRequest>(bytes.AsSpan(0,used),Strict);
                if(request is null||request.ExpectedRevision<0||request.CommandSha256 is null||request.RecoveryPlanSha256 is null||
                    !Guid.TryParseExact(jobId,"N",out _))return Results.BadRequest();
                fixture.recovery.Start(jobId,request.ExpectedRevision,request.CommandSha256,request.RecoveryPlanSha256);
                context.Response.Headers.CacheControl="no-store";
                return Results.Json(fixture.View(),ExecutionContract.Json,statusCode:202);
            }
            catch(JsonException){return Results.BadRequest();}
            catch(Exception e) when(e is IOException or InvalidOperationException or ArgumentException)
            {return Results.Json(new{category="recovery-state-refused"},statusCode:409);}
        });
        app.MapPost("/api/native-candidates/{jobId}/control",async (HttpContext context,string jobId)=>{
            if(fixture is null)return Results.NotFound();
            if(!Local(context)||!fixture.Token(context))return Results.StatusCode(403);
            if(context.Request.ContentType!="application/json")return Results.StatusCode(415);
            try
            {
                // Read only the bounded control shape, never arbitrary
                // command/profile/path/approval or raw native evidence.
                var bytes=new byte[1025];int used=0;
                while(used<bytes.Length)
                {
                    int count=await context.Request.Body.ReadAsync(bytes.AsMemory(used),context.RequestAborted);
                    if(count==0)break;used+=count;
                }
                if(used is <1 or >1024)return Results.BadRequest();
                var control=JsonSerializer.Deserialize<ControlRequest>(bytes.AsSpan(0,used),Strict);
                if(control is null||control.ExpectedRevision<0||control.Action is null||
                    !Guid.TryParseExact(jobId,"N",out _))return Results.BadRequest();
                if(control.Action is not ("pause" or "resume" or "cancel"))return Results.Conflict();
                if(fixture.recovery is not null)
                {
                    if(control.Action!="cancel")return Results.Conflict();
                    try{fixture.recovery.Cancel(jobId,control.ExpectedRevision);}
                    catch(Exception e) when(e is IOException or InvalidOperationException or ArgumentException)
                    {return Results.Json(new{category="recovery-state-refused"},statusCode:409);}
                }
                else fixture.store!.Control(jobId,control.ExpectedRevision,control.Action,DateTimeOffset.UtcNow);
                context.Response.Headers.CacheControl="no-store";
                return Results.Json(fixture.View(),ExecutionContract.Json);
            }
            catch(JsonException){return Results.BadRequest();}
        });
    }
}
internal static class CandidateQueueFixtureEndpoints
{
    internal static void MapCandidateQueueFixture(this WebApplication app,CandidateQueueFixture? fixture)=>CandidateQueueFixture.Map(app,fixture);
}
