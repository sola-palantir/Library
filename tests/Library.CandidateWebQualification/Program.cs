using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Api;
using Library.Execution;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace CandidateWebQualification;

internal sealed record FixtureJob(string SourceLabel, ReviewedPpsCandidateCommand Command);
internal sealed record ControlRequest([property: JsonRequired] long ExpectedRevision,[property: JsonRequired] string Action);
internal sealed record FixtureView(string JobId,string SourceLabel,string SourceSha256,string CommandSha256,
    string SourceProofSha256,string Profile,ReviewedPpsCandidateCommand Command,NativeCandidateQueueSnapshot Snapshot);
internal sealed class QualificationState
{
    static readonly JsonSerializerOptions Strict = new(ExecutionContract.Json) {
        PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, MaxDepth = 64 };
    readonly NativeCandidateQueueStore store;
    readonly FixtureJob[] jobs;
    readonly bool nativeEvidence;
    readonly string? expectedCompletedReceipt;
    readonly string? witnessPath;
    readonly string? expectedWitnessSha;
    internal string? ControlToken {get;}
    QualificationState(NativeCandidateQueueStore store,FixtureJob[] jobs,bool nativeEvidence,string? expectedCompletedReceipt = null,string? witnessPath = null,string? expectedWitnessSha = null)
    {
        this.store=store;this.jobs=jobs;this.nativeEvidence=nativeEvidence;this.expectedCompletedReceipt=expectedCompletedReceipt;
        this.witnessPath=witnessPath;this.expectedWitnessSha=expectedWitnessSha;
        ControlToken=nativeEvidence?null:Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    }
    static string Id()=>Guid.NewGuid().ToString("N");
    static string Digest<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    static string HashBytes(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
    static void Require(bool condition,string detail) { if(!condition)throw new InvalidDataException(detail); }
    static string DirectoryPath(string value)
    {
        var path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        Require(Path.IsPathFullyQualified(value)&&path==value&&path!=Path.GetPathRoot(path)&&Directory.Exists(path),
            "Explicit canonical existing non-root directory required.");
        for(var dir=new DirectoryInfo(path);dir!=null;dir=dir.Parent)
            Require((dir.Attributes&FileAttributes.ReparsePoint)==0,"Symbolic link/reparse directory refused.");
        return path;
    }
    static byte[] BoundedFile(string path,int maximum)
    {
        var file=new FileInfo(path);
        Require(file.Exists&&(file.Attributes&FileAttributes.ReparsePoint)==0&&file.Length>0&&file.Length<=maximum,
            "Required bounded regular qualification evidence missing.");
        using var read=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        Require(read.Length>0&&read.Length<=maximum,"Qualification evidence size changed.");
        var bytes=new byte[checked((int)read.Length)];read.ReadExactly(bytes);
        Require(read.ReadByte()==-1,"Qualification evidence length changed.");
        return bytes;
    }
    static string ExactHash(JsonElement root,string name)
    {
        var hash=root.GetProperty(name).GetString()??"";
        ExecutionContract.Hash(hash);return hash;
    }
    internal static QualificationState Invented(string parent)
    {
        parent=DirectoryPath(parent);
        Require(!Directory.EnumerateFileSystemEntries(parent).Any(),"Invented queue requires a new empty dedicated scratch directory.");
        var db=Path.Combine(parent,"invented-queue.sqlite");
        var store=NativeCandidateQueueStore.Create(db);
        var now=DateTimeOffset.UtcNow;
        var capability=new NativeCandidateCapability(1,Id(),new string('a',40),NativeCandidateSupervision.FfmpegSha256,
            NativeCandidateSupervision.FfprobeSha256,[ReviewedPpsCandidateContract.Cpu,ReviewedPpsCandidateContract.Gpu],
            [new("fixture-source",NativeCandidateSupervision.SourceRole),new("fixture-stage",NativeCandidateSupervision.StageRole)]);
        var grant=new NativeCandidateGrant(1,Id(),capability.WorkerId,Digest(capability),"fixture-source","fixture-stage",now,now.AddHours(2));
        var jobs=new List<FixtureJob>();
        foreach(var item in new[]{(1,"Invented running CPU",ReviewedPpsCandidateContract.Cpu),
            (2,"Invented queued GPU",ReviewedPpsCandidateContract.Gpu),(3,"Invented queued CPU",ReviewedPpsCandidateContract.Cpu)})
        {
            // Structural test data only. No files, native proof, worker or
            // real grant provisioning is invoked by this test harness.
            var source=new WorkerSource("fixture-source",$"invented-{item.Item1}.mkv",
                new(2000000,item.Item1,$"1:2:{item.Item1}"),Digest($"invented source {item.Item1}"));
            var review=new AvcUnspecifiedSourceReview(source,item.Item1,item.Item1,["eng"],[new(1,"eng","main")],true);
            var v2=new AvcReviewedPpsSourceReview(review,ReviewedPpsCandidateContract.SourceAlgorithm);
            var command=new ReviewedPpsCandidateCommand(v2,Digest($"invented proof {item.Item1}"),Id(),"fixture-stage",item.Item3,true);
            var approval=new NativeCandidateApproval(1,Id(),grant.GrantId,Digest(command),command.SourceProofSha256,
                NativeCandidateSupervision.HdrAbsent,NativeCandidateSupervision.NativeEvidence,now,grant.ExpiresUtc,Digest(grant));
            var snapshot=store.Admit(command,capability,grant,approval,now);
            jobs.Add(new(item.Item2,command));
            if(item.Item1==1)
            {
                var claim=store.Claim(command.JobId,snapshot.State.Revision,capability.WorkerId,now);
                store.ReportProgress(command.JobId,claim.ClaimId,claim.WorkerId,new(1,"hashing-source",0,2000000,0,11),now);
                store.ReportProgress(command.JobId,claim.ClaimId,claim.WorkerId,new(2,"encoding",100000,2000000,4,11,24,96,24,3),now);
            }
        }
        // Reopen the same durable store, with the exact external instance ID.
        return new(NativeCandidateQueueStore.Open(db,store.InstanceId),jobs.ToArray(),false);
    }
    internal static QualificationState NativeEvidence(string home,string approvedEvidenceSha)
    {
        ExecutionContract.Hash(approvedEvidenceSha);
        home=DirectoryPath(home);
        const string prefix="avc-reviewed-pps-synthetic-";
        var name=Path.GetFileName(home);
        Require(name.StartsWith(prefix,StringComparison.Ordinal)&&Guid.TryParseExact(name[prefix.Length..],"N",out _),
            "Only existing generated native qualification fixture directories allowed.");
        var evidenceBytes=BoundedFile(Path.Combine(home,"receipt-roundtrip-evidence.json"),512*1024);
        Require(HashBytes(evidenceBytes)==approvedEvidenceSha,"Exact native harness evidence digest required.");
        using var document=JsonDocument.Parse(evidenceBytes,new JsonDocumentOptions {MaxDepth=64,AllowDuplicateProperties=false});
        var e=document.RootElement;
        Require(e.GetProperty("passed").GetBoolean()&&e.GetProperty("syntheticOnly").GetBoolean()&&
            e.GetProperty("terminalQualification").GetBoolean()&&!e.GetProperty("archiveEligible").GetBoolean()&&
            !e.GetProperty("executable").GetBoolean()&&!e.GetProperty("activeSlotRetained").GetBoolean()&&
            e.GetProperty("durableStatus").GetString()=="candidate-completed",
            "Only completed candidate-only generated terminal qualification evidence is accepted.");
        var signedBytes=BoundedFile(Path.Combine(home,"signed-receipt.json"),512*1024);
        string signedSha=ExactHash(e,"signedReceiptSha256");
        Require(HashBytes(signedBytes)==signedSha,"Exact signed native receipt bytes differ.");
        var signed=JsonSerializer.Deserialize<NativeSignedReceipt>(signedBytes,Strict)??throw new InvalidDataException("Missing signed receipt.");
        var command=signed.Payload.Challenge.Binding.Command;
        Require(command.SourceReview.Review.Source.RelativePath=="invented.mkv"&&
            command.SourceReview.Review.Source.RootId=="source"&&command.TargetRootId=="stage"&&
            Digest(command)==ExactHash(e,"commandSha256")&&command.Profile==e.GetProperty("profile").GetString()&&
            signed.Payload.Challenge.Binding.Capability.InstallationCommit==e.GetProperty("sourceCommit").GetString()&&
            signed.Payload.Challenge.InstallationTree is {Length:40} tree&&tree==e.GetProperty("tree").GetString()&&
            signed.Payload.Proposal.NativeResultSha256==ExactHash(e,"nativeResultSha256")&&
            Digest(signed.Payload.Proposal)==ExactHash(e,"proposalSha256")&&
            ExecutionContract.Serialize(signed.Payload.Proposal.Candidate)==e.GetProperty("candidate").GetRawText(),
            "Native evidence is not the original invented fixture command.");
        var state=DirectoryPath(Path.Combine(home,"receipt-controller-state"));
        var admin=DirectoryPath(Path.Combine(home,"receipt-admin-witness"));
        var witness=Path.Combine(admin,"witness.json");
        Require(HashBytes(BoundedFile(witness,4096))==ExactHash(e,"adminWitnessSha256"),"Exact external terminal witness differs.");
        var store=NativeCandidateQueueStore.OpenTerminalQualification(Path.Combine(state,"queue.sqlite"),
            signed.Payload.Challenge.Binding.QueueInstanceId,witness);
        var completed=store.Get(command.JobId).CompletedCandidate;
        Require(completed is not null&&ExecutionContract.Serialize(completed)==e.GetProperty("completedCandidate").GetRawText(),
            "Native fixture completed evidence differs from durable terminal ledger.");
        var view=new QualificationState(store,[new("Verified generated native candidate",command)],true,signedSha,
            witness,ExactHash(e,"adminWitnessSha256"));
        _=view.View();
        return view;
    }
    internal object View()
    {
        if(nativeEvidence)Require(HashBytes(BoundedFile(witnessPath!,4096))==expectedWitnessSha,"Native evidence witness changed.");
        var rows=jobs.Select(j=>{
            var snapshot=store.Get(j.Command.JobId);
            Require(snapshot.State.CommandSha256==Digest(j.Command),"Stored command identity changed.");
            if(nativeEvidence)
                Require(snapshot.State.Status=="candidate-completed"&&snapshot.CompletedCandidate is {ArchiveEligible:false,Executable:false} completed&&
                    completed.SignedReceiptSha256==expectedCompletedReceipt,
                    "Native verified completion differs from exact signed evidence.");
            return new FixtureView(j.Command.JobId,j.SourceLabel,j.Command.SourceReview.Review.Source.Sha256,
                Digest(j.Command),j.Command.SourceProofSha256,j.Command.Profile,j.Command,snapshot);
        }).ToArray();
        if(nativeEvidence)Require(HashBytes(BoundedFile(witnessPath!,4096))==expectedWitnessSha,"Native evidence witness changed.");
        return new {mode=nativeEvidence?"native-evidence":"invented-queue",
            label=nativeEvidence?"Verified generated native qualification (read-only)":"Invented queue qualification (no real encoding)",
            controlToken=ControlToken,jobs=rows};
    }
    internal bool Authorizes(string token)=>ControlToken is not null&&token.Length==ControlToken.Length&&
        CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(token),System.Text.Encoding.UTF8.GetBytes(ControlToken));
    internal void Control(string id,ControlRequest request)
    {
        Require(!nativeEvidence&&jobs.Any(x=>x.Command.JobId==id)&&request.Action is "pause" or "resume" or "cancel"&&
            request.ExpectedRevision>=0,"Unsupported qualification control.");
        store.Control(id,request.ExpectedRevision,request.Action,DateTimeOffset.UtcNow);
    }
    internal static ControlRequest ReadControl(byte[] bytes)=>JsonSerializer.Deserialize<ControlRequest>(bytes,Strict)
        ??throw new InvalidDataException("Control object required.");
}

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            var state=args switch {
                ["--invented-queue",var parent]=>QualificationState.Invented(parent),
                ["--native-evidence",var parent,var sha]=>QualificationState.NativeEvidence(parent,sha),
                _=>throw new InvalidDataException("Usage: --invented-queue <new empty scratch directory> OR --native-evidence <generated terminal harness directory> <approved evidence SHA-256>") };
            // No production app builder, catalog, API route registration,
            // config-defined bind addresses, media paths, or dispatch routes.
            var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions {
                Args=[],ContentRootPath=AppContext.BaseDirectory,EnvironmentName="Qualification" });
            builder.Configuration.Sources.Clear();
            builder.WebHost.ConfigureKestrel(o=>{
                o.Listen(IPAddress.Loopback,0);
                o.Limits.MaxRequestBodySize=1024;
                o.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(5);
            });
            var app=builder.Build();
            string? origin=null;
            app.Use(async (context,next)=>{
                var request=context.Request;
                var actualOrigin="http://"+request.Host.Value;
                bool loopback=context.Connection.RemoteIpAddress?.Equals(IPAddress.Loopback)==true&&
                    context.Connection.LocalIpAddress?.Equals(IPAddress.Loopback)==true;
                var suppliedOrigin=request.Headers.Origin;
                if(!loopback||origin is null||actualOrigin!=origin||
                    (suppliedOrigin.Count>0&&(suppliedOrigin.Count!=1||suppliedOrigin[0]!=origin)))
                {context.Response.StatusCode=403;return;}
                var h=context.Response.Headers;
                h.CacheControl="no-store";h.XContentTypeOptions="nosniff";h.XFrameOptions="DENY";
                h.ContentSecurityPolicy="default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
                await next();
            });
            foreach(var (route,file,mime) in new[]{("/","index.html","text/html; charset=utf-8"),
                ("/qualification.mjs","qualification.mjs","text/javascript; charset=utf-8"),("/qualification-state.mjs","qualification-state.mjs","text/javascript; charset=utf-8"),("/qualification.css","qualification.css","text/css; charset=utf-8")})
                app.MapGet(route,()=>Results.File(Path.Combine(AppContext.BaseDirectory,"wwwroot",file),mime));
            app.MapGet("/api/state",()=>{
                try { return Results.Json(state.View(),ExecutionContract.Json); }
                catch(IOException){return Results.StatusCode(409);}
                catch(InvalidDataException){return Results.StatusCode(409);}
            });
            app.MapPost("/api/jobs/{jobId}/control",async (HttpContext context,string jobId)=>{
                if(!state.Authorizes(context.Request.Headers["X-Qualification-Control"].ToString()))return Results.StatusCode(403);
                if(context.Request.ContentType!="application/json")return Results.StatusCode(415);
                try
                {
                    using var bytes=new MemoryStream();
                    await context.Request.Body.CopyToAsync(bytes,context.RequestAborted);
                    if(bytes.Length is <1 or >1024)return Results.BadRequest();
                    var request=QualificationState.ReadControl(bytes.ToArray());
                    state.Control(jobId,request);
                    return Results.Json(state.View(),ExecutionContract.Json);
                }
                catch(JsonException){return Results.BadRequest();}
                catch(InvalidDataException){return Results.StatusCode(409);}
                catch(ArgumentException){return Results.BadRequest();}
            });
            await app.StartAsync();
            var addresses=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
            origin=addresses.Single();
            if(!origin.StartsWith("http://127.0.0.1:",StringComparison.Ordinal))throw new InvalidDataException("Non-loopback qualification endpoint.");
            Console.WriteLine("QUALIFICATION_URL="+origin);
            await app.WaitForShutdownAsync();
            return 0;
        }
        catch(Exception error){Console.Error.WriteLine("Qualification host refused: "+error.Message);return 1;}
    }
}
