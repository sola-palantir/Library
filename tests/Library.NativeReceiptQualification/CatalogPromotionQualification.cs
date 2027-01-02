using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Api;
using Library.Companion;
using Library.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Headers;

internal static partial class NativeReceiptQualification
{
    // Only a stopped, genuine generated installed qualification is
    // eligible. No generic existing candidate/catalog path, synthetic
    // receipt, managed-session shortcut, or catalog rescan is allowed.
    sealed class PromotionCatalogFactory(string database):IDbContextFactory<Catalog>
    {
        public Catalog CreateDbContext()=>new(new DbContextOptionsBuilder<Catalog>()
            .UseSqlite(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=database,
                Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite,Pooling=false}.ConnectionString).Options);
        public Task<Catalog> CreateDbContextAsync(CancellationToken ct=default)=>Task.FromResult(CreateDbContext());
    }

    static bool Named(string path,string prefix)
    {
        string name=Path.GetFileName(path);
        return name.StartsWith(prefix,StringComparison.Ordinal)&&Guid.TryParseExact(name[prefix.Length..],"N",out var id)&&
            id!=Guid.Empty&&name==prefix+id.ToString("N");
    }
    static byte[] ExactBounded(FileStream file,string expected,int maximum)
    {
        ExecutionContract.Hash(expected);
        Require(file.Length is >0&&file.Length<=maximum,"Bounded exact retained evidence required.");
        file.Position=0;byte[] bytes=new byte[checked((int)file.Length)];file.ReadExactly(bytes);
        Require(file.ReadByte()==-1&&Convert.ToHexStringLower(SHA256.HashData(bytes))==expected,"Retained generated evidence digest differs.");
        file.Position=0;return bytes;
    }
    static JsonDocument Parse(byte[] bytes)=>JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=64});
    static string Text(JsonElement j,string key)=>j.GetProperty(key).GetString()??throw new IOException("Missing generated qualification evidence field.");
    static bool DisjointPhysical(PromotionDirectory a,PromotionDirectory b)=>!Overlaps(a.Physical,b.Physical);

    static async Task<int> QualifyCatalogPromotionFromInstalled(string[] args)
    {
        Require(args.Length==10&&OperatingSystem.IsWindows()&&Environment.Is64BitProcess,
            "Usage: --qualify-catalog-promotion-from-installed <fresh promotion scratch> <completed generated workspace> <plan SHA> <queue instance> <receipt SHA> <fixture DB SHA> <installed result path> <result SHA> <manager exit SHA>; Windows x64 only.");
        string home=Absolute(args[1]),app=Absolute(args[2]),planSha=args[3],instance=args[4],signedReceiptSha=args[5],
            fixtureSha=args[6],resultPath=Absolute(args[7]),resultSha=args[8],exitSha=args[9];
        Require(home==args[1]&&app==args[2]&&resultPath==args[7]&&Named(home,"library-catalog-promotion-ci-")&&
            Named(app,ManagedCandidateAppPlanContract.FullTitleParentPrefix)&&Path.GetFileName(resultPath)=="installed-candidate-result.json",
            "Exact named generated qualification paths required.");
        Require(Guid.TryParseExact(instance,"N",out var queueId)&&queueId!=Guid.Empty&&queueId.ToString("N")==instance,
            "Independently recorded exact queue instance required.");
        foreach(string sha in new[]{planSha,signedReceiptSha,fixtureSha,resultSha,exitSha})ExecutionContract.Hash(sha);
        using var homePin=new PromotionDirectory(home);
        using var appPin=new PromotionDirectory(app);
        using var resultPin=new PromotionDirectory(Path.GetDirectoryName(resultPath)!);
        Require(DisjointPhysical(homePin,appPin)&&DisjointPhysical(homePin,resultPin)&&DisjointPhysical(appPin,resultPin)&&
            !Directory.EnumerateFileSystemEntries(home).Any(),"Separate fresh empty promotion scratch required.");
        using var resultFile=resultPin.Read("installed-candidate-result.json");
        using var exitFile=resultPin.Read("candidate-manager-exit.json");
        using var resultDoc=Parse(ExactBounded(resultFile,resultSha,65536));
        using var exitDoc=Parse(ExactBounded(exitFile,exitSha,4096));
        var installedResult=resultDoc.RootElement;var exit=exitDoc.RootElement;
        Require(installedResult.GetProperty("passed").GetBoolean()&&installedResult.GetProperty("inventedOnly").GetBoolean()&&
            !installedResult.GetProperty("archiveEligible").GetBoolean()&&Text(installedResult,"planSha256")==planSha&&
            Text(installedResult,"terminalReceiptSha256")==signedReceiptSha&&exit.GetProperty("exitCode").GetInt32()==0&&exit.GetProperty("terminal").GetBoolean()&&
            installedResult.GetProperty("checks").EnumerateArray().Any(v=>v.GetString()=="Owned contained workspace stopped cleanly"),
            "Actual successful stopped generated installed candidate evidence required.");

        string planPath=Path.Combine(app,ManagedCandidateAppPlanContract.PlanName);
        using var planFile=appPin.Read(ManagedCandidateAppPlanContract.PlanName);
        byte[] planBytes=ExactBounded(planFile,planSha,131072);
        var recorded=JsonSerializer.Deserialize<ManagedCandidateAppPlan>(planBytes,ExecutionContract.Json)??throw new IOException("Missing historical plan.");
        Require(Utf8.GetBytes(ExecutionContract.Serialize(recorded)).AsSpan().SequenceEqual(planBytes)&&
            recorded.CatalogSelectionSha256 is {Length:64}&&ManagedCandidateAppPlanContract.IsFullTitle(recorded)&&
            recorded.InvocationPath==Path.Combine(app,"invocation","receipt-invocation.json"),"Exact canonical historical catalog-bound plan required.");
        string queue=Path.Combine(app,"controller-state","queue.sqlite"),witness=Path.Combine(app,"admin-witness","witness.json");
        var expected=new NativeCandidateTerminalEvidenceReview(instance,recorded.Command.JobId,recorded.CommandSha256,signedReceiptSha);
        var witnessed=NativeCandidateQueueStore.ReadCompletedTerminalEvidence(queue,witness,expected);
        var candidatePlan=ManagedCandidateAppPlanContract.ReadApproved(planPath,planSha,witnessed.Completed.AcceptedUtc);
        var history=NativeCandidateQueueStore.ReadCatalogPromotionHistory(queue,witness,expected,planPath,planSha);
        Require(history.SignedReceiptSha256==signedReceiptSha&&Text(installedResult,"sourceSha256")==candidatePlan.Command.SourceReview.Review.Source.Sha256&&
            Text(installedResult,"candidateSha256")==witnessed.Completed.Candidate.Sha256&&Text(installedResult,"profile")==candidatePlan.Command.Profile,
            "Generated installed result differs from witnessed signed receipt.");
        AssertSlot(queue,null);
        using var invocationPin=new PromotionDirectory(Path.GetDirectoryName(candidatePlan.InvocationPath)!);
        using var invocationFile=invocationPin.Read("receipt-invocation.json");
        var invocationBytes=ExactBounded(invocationFile,candidatePlan.InvocationBytesSha256,131072);
        var invocation=JsonSerializer.Deserialize<NativeReceiptLocalInvocation>(invocationBytes,ExecutionContract.Json)
            ??throw new IOException("Missing retained native invocation.");
        Require(Utf8.GetBytes(ExecutionContract.Serialize(invocation)).AsSpan().SequenceEqual(invocationBytes)&&
            ReviewedPpsCandidateContract.Digest(invocation.Command)==candidatePlan.CommandSha256,"Historical invocation identity differs.");
        string sourceRoot=invocation.Configuration.Roots.Single(x=>x.Id=="source"&&x.Role=="source").Path;
        string stage=invocation.Configuration.Roots.Single(x=>x.Id=="stage"&&x.Role=="staging").Path;
        string fixture=Path.GetDirectoryName(sourceRoot)!,sourceParent=Path.GetDirectoryName(fixture)!;
        Require(Path.GetFileName(sourceRoot)=="source"&&Named(fixture,"avc-reviewed-pps-synthetic-")&&
            Named(sourceParent,"library-candidate-full-title-synthetic-source-")&&stage==Path.Combine(app,"invocation","receipt-worker-stage")&&
            candidatePlan.Command.SourceReview.Review.Source.RelativePath=="invented.mkv"&&
            candidatePlan.Command.SourceReview.Review.Source.Observation.Bytes<=64L<<20,"Only exact bounded invented fixture is eligible.");
        using var sourcePin=new PromotionDirectory(sourceRoot);
        using var sourceParentPin=new PromotionDirectory(sourceParent);
        using var fixturePin=new PromotionDirectory(fixture);
        using var stagePin=new PromotionDirectory(stage);
        Require(DisjointPhysical(homePin,sourceParentPin)&&DisjointPhysical(appPin,sourceParentPin)&&
            DisjointPhysical(resultPin,sourceParentPin),"Separate generated source and qualification roots required.");

        string managerDir=Path.GetDirectoryName(candidatePlan.ManagerExecutable)!,workspace=Path.GetDirectoryName(managerDir)!,
            release=Path.GetDirectoryName(workspace)!,releases=Path.GetDirectoryName(release)!,installation=Path.GetDirectoryName(releases)!,
            deployment=Path.GetDirectoryName(installation)!,rehearsal=Path.GetDirectoryName(deployment)!;
        Require(Path.GetFileName(managerDir)=="manager"&&Path.GetFileName(workspace)=="recovery-workspace"&&
            Path.GetFileName(releases)=="releases"&&Path.GetFileName(installation)=="installation"&&Path.GetFileName(deployment)=="deployment"&&
            (Named(rehearsal,"library-installed-recovery-rehearsal-")||Named(rehearsal,"library-installed-candidate-rehearsal-"))&&
            File.Exists(Path.Combine(deployment,"result.json")),"Only exact disposable generated installation history allowed.");
        using var installPin=new PromotionDirectory(installation);
        using var releasePin=new PromotionDirectory(release);
        using var configurationPin=new PromotionDirectory(Path.Combine(installation,"configuration"));
        Require(DisjointPhysical(homePin,installPin)&&DisjointPhysical(appPin,installPin)&&DisjointPhysical(sourceParentPin,installPin),
            "Qualification scratch/history/source overlaps protected installed namespace.");
        using var releaseFile=releasePin.Read("release.json");
        _=ExactBounded(releaseFile,Text(installedResult,"manifestSha256"),1048576);
        using var authorityFile=configurationPin.Read("candidate-currency-authority.json");
        using var authorityDoc=Parse(ExactBounded(authorityFile,Text(installedResult,"catalogAuthoritySha256"),8192));
        var authority=authorityDoc.RootElement;
        Require(Text(authority,"scope")=="generated-installed-catalog-currency-v1"&&Text(authority,"planSha256")==planSha&&
            Text(authority,"selectionSha256")==history.SelectionSha256&&Text(authority,"manifestSha256")==Text(installedResult,"manifestSha256"),
            "Installed generated currency authority differs from prior exact plan and receipt.");
        using var generatedEvidence=fixturePin.Read("evidence.json");
        using var generatedDoc=Parse(ExactBounded(generatedEvidence,Text(authority,"fixtureEvidenceSha256"),131072));
        var generated=generatedDoc.RootElement;
        Require(generated.GetProperty("passed").GetBoolean()&&generated.GetProperty("syntheticOnly").GetBoolean()&&
            Text(generated,"sourceCommit")==candidatePlan.InstallationCommit&&Text(generated,"tree")==candidatePlan.InstallationTree,
            "Exact independently generated fixture evidence required.");
        using var proofFile=invocationPin.Read(ManagedCandidateAppPlanContract.FullTitleProofName);
        using var proofDoc=Parse(ExactBounded(proofFile,candidatePlan.GeneratedEvidenceSha256,131072));
        var proof=proofDoc.RootElement;
        Require(proof.GetProperty("core").GetProperty("frames").GetProperty("count").GetInt64()==48&&
            proof.GetProperty("containerPps").GetProperty("variantCount").GetInt32()==2&&
            proof.GetProperty("core").GetProperty("selectedStreams").EnumerateArray().Select(x=>Text(x,"codec")).SequenceEqual(new[]{"h264","pcm_s16le","subrip"}),
            "Exact generated strict AVC/PCM/SRT proof required.");

        var sourceFiles=Files(sourceRoot);var stageFiles=Files(stage);
        Require(sourceFiles["invented.mkv"]==Text(installedResult,"sourceSha256")&&stageFiles.Count==1&&
            stageFiles[witnessed.Completed.Candidate.RelativePath]==witnessed.Completed.Candidate.Sha256,"Generated source/stage bytes differ.");

        // Reuse the actual prior scan DB, not a replacement row or newly
        // issued scan. Copy settled main-file bytes into a separate
        // fresh catalog; retain the original fixture file read-only and
        // independently verify its SHA after all writes to the clone.
        string originalCatalog=Path.Combine(sourceParent,"catalog-currency-fixture");
        using var originalCatalogPin=new PromotionDirectory(originalCatalog);
        Require(originalCatalogPin.Physical==sourceParentPin.Physical.TrimEnd('\\')+"\\catalog-currency-fixture",
            "Original generated catalog physical directory differs.");
        Require(Directory.EnumerateFileSystemEntries(originalCatalog).Select(Path.GetFileName).SequenceEqual(new[]{"catalog.sqlite"}),
            "Stopped generated catalog must have only its settled database, no WAL/SHM/journal.");
        using var originalDatabase=originalCatalogPin.Read("catalog.sqlite");
        byte[] catalogBytes=ExactBounded(originalDatabase,fixtureSha,64*1024*1024);
        Require(catalogBytes.Length>=100&&catalogBytes.AsSpan(0,16).SequenceEqual("SQLite format 3\0"u8)&&
            (catalogBytes[18]==1&&catalogBytes[19]==1||catalogBytes[18]==2&&catalogBytes[19]==2),
            "Settled SQLite generated catalog header required.");
        Require(Directory.EnumerateFileSystemEntries(originalCatalog).Select(Path.GetFileName).SequenceEqual(new[]{"catalog.sqlite"}),
            "Original generated catalog acquired sidecars during read.");
        string catalogDir=Directory.CreateDirectory(Path.Combine(home,"catalog")).FullName;
        string library=Directory.CreateDirectory(Path.Combine(home,"library")).FullName;
        string journal=Directory.CreateDirectory(Path.Combine(home,"promotion-journal")).FullName;
        string database=Path.Combine(catalogDir,"catalog.sqlite");
        using(var clone=new FileStream(database,FileMode.CreateNew,FileAccess.Write,FileShare.None)){clone.Write(catalogBytes);clone.Flush(true);}
        Require(Hash(database)==fixtureSha,"Exact settled catalog clone differs.");
        var factory=new PromotionCatalogFactory(database);
        using(var db=factory.CreateDbContext())CatalogSchema.Initialize(db);
        var now=DateTimeOffset.UtcNow;
        var options=new LibraryOptions{ExecutionBackend=ExecutionMode.Windows,DataPath=catalogDir,
            ReviewSession=new ReviewSessionOptions(Id(),sourceRoot,"http://127.0.0.1:5090",new string('a',64),now,now.AddMinutes(10)),
            Roots=[new("generated-library","Invented destination",library,library,"library")]};
        using var review=new ReadOnlyReview(options,factory);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(15));var ct=timeout.Token;
        var selection=await review.VerifyCandidateSelection(new(ExecutionContract.Serialize(history.Selection),history.SelectionSha256),ct);
        Require(selection.SelectionSha256==history.SelectionSha256&&selection.SelectionJson==ExecutionContract.Serialize(history.Selection),
            "Actual cloned prior scan/row/selection failed exact revalidation; no rescan permitted.");
        return await CompletePromotionQualification(home,options,factory,review,sourceRoot,library,journal,
            app,planPath,planSha,instance,signedReceiptSha,candidatePlan,selection,sourceFiles,stageFiles,ct,
            originalDatabase,originalCatalogPin,fixtureSha,originalCatalog,resultSha,exitSha);
    }

    static async Task<int> CompletePromotionQualification(string home,LibraryOptions options,PromotionCatalogFactory factory,
        ReadOnlyReview review,string sourceRoot,string library,string journal,string app,string planPath,string planSha,
        string instance,string signedReceiptSha,ManagedCandidateAppPlan candidatePlan,CatalogCandidateSelectionPreview selection,
        Dictionary<string,string> sourceFiles,Dictionary<string,string> stageFiles,CancellationToken ct,
        FileStream originalDatabase,PromotionDirectory originalCatalogPin,string fixtureSha,string originalCatalog,string installedResultSha,string managerExitSha)
    {
        string queue=Path.Combine(app,"controller-state","queue.sqlite"),witness=Path.Combine(app,"admin-witness","witness.json");
        string stage=Path.Combine(app,"invocation","receipt-worker-stage"),workerState=Path.Combine(app,"invocation","receipt-worker-state");
        var workerJournal=Files(workerState);var queueFiles=Files(Path.GetDirectoryName(queue)!);var witnessFiles=Files(Path.GetDirectoryName(witness)!);
        var expected=new NativeCandidateTerminalEvidenceReview(instance,candidatePlan.Command.JobId,candidatePlan.CommandSha256,signedReceiptSha);
        var history=NativeCandidateQueueStore.ReadCatalogPromotionHistory(queue,witness,expected,planPath,planSha);
        string historySha=CatalogCandidatePromotionContract.Digest(history);
        Require(history.SelectionSha256==selection.SelectionSha256&&ExecutionContract.Serialize(history.Selection)==selection.SelectionJson,
            "Witnessed history differs from current generated catalog selection.");
        // Renew exact reviewed folder permission only, not title/copy/scan or historical grant.
        var now=DateTimeOffset.UtcNow;
        var existing=options.ReviewSession!;
        options.ReviewSession=existing with{SessionId=Id(),IssuedUtc=now,ExpiresUtc=now.AddMinutes(10)};
        _=await review.VerifyCandidateSelection(new(selection.SelectionJson,selection.SelectionSha256),ct);
        using var publisher=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string key=Convert.ToBase64String(publisher.ExportSubjectPublicKeyInfo());
        const string libraryRootId="generated-library";
        var plan=CatalogCandidatePromotionContract.Prepare(history,historySha,Id(),libraryRootId,
            CatalogCandidatePromotionContract.LibraryRootMapping(libraryRootId,library),key,now,now.AddMinutes(10));
        string promotionSha=CatalogCandidatePromotionContract.Digest(plan);
        var copyPlan=new WindowsCandidatePromotionCopyPlan(1,plan.PromotionId,candidatePlan.Command.JobId,promotionSha,
            plan.Original,plan.Staged,sourceRoot,stage,libraryRootId,library,journal);
        string copySha=WindowsCandidatePromotionCopy.Digest(copyPlan);
        options.CatalogPromotion=new CatalogPromotionProvisioning(history,historySha,plan,promotionSha,key);
        var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{ApplicationName=typeof(CatalogPromotionService).Assembly.FullName});
        builder.WebHost.UseKestrelCore().ConfigureKestrel(o=>o.Listen(IPAddress.Loopback,0));
        builder.Services.AddRouting();
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<IDbContextFactory<Catalog>>(factory);
        builder.Services.AddSingleton(review);
        builder.Services.AddSingleton(new CatalogPromotionService(options,factory,review,()=>DateTimeOffset.UtcNow));
        await using var api=builder.Build();
        // Same expected operational-conflict mapping as ordinary Program;
        // actual endpoint handlers and service are unchanged and no native
        // proof/response is simulated here.
        api.Use(async (context,next)=>{
            try{await next();}
            catch(Exception e) when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or JsonException or DbUpdateException)
            {if(context.Response.HasStarted)throw;context.Response.StatusCode=409;await context.Response.WriteAsJsonAsync(new{error=e.Message});}
        });
        api.MapCatalogCandidatePromotion();
        await api.StartAsync(ct);
        try
        {
            string address=api.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false}){BaseAddress=new Uri(address),Timeout=TimeSpan.FromSeconds(30)};
            string path=$"/api/media/candidate-promotion/{selection.Selection.CopyId}";
            async Task<(HttpStatusCode Code,JsonElement Body)> Request(HttpMethod method,string suffix,object? data=null)
            {
                using var request=new HttpRequestMessage(method,path+suffix);
                if(data is not null)request.Content=new StringContent(ExecutionContract.Serialize(data),Utf8,"application/json");
                using var response=await client.SendAsync(request,ct);
                byte[] bytes=await response.Content.ReadAsByteArrayAsync(ct);
                Require(bytes.Length<=1024*1024,"Qualification response budget exceeded.");
                JsonElement body=default;
                if(bytes.Length>0)
                {
                    try{using var doc=JsonDocument.Parse(bytes);body=doc.RootElement.Clone();}
                    catch(JsonException) when(!response.IsSuccessStatusCode){}
                }
                return(response.StatusCode,body);
            }
            var view=await Request(HttpMethod.Get,"");
            Require(view.Code==HttpStatusCode.OK&&view.Body.GetProperty("status").GetString()=="review"&&view.Body.GetProperty("approvalAllowed").GetBoolean(),"Exact configured promotion review unavailable.");
            var wrong=await Request(HttpMethod.Post,"/approve",new{planSha256=new string('f',64),expectedRevision=0});
            Require(wrong.Code==HttpStatusCode.Conflict,"Wrong plan approval accepted or unexpected API failure.");
            using(var db=factory.CreateDbContext())Require(await db.Copies.CountAsync(ct)==1&&await db.Assets.CountAsync(ct)==1,
                "Rejected approval changed generated catalog.");
            var approved=await Request(HttpMethod.Post,"/approve",new{planSha256=promotionSha,expectedRevision=0});
            Require(approved.Code==HttpStatusCode.OK&&approved.Body.GetProperty("status").GetString()=="approved"&&approved.Body.GetProperty("revision").GetInt32()==1,
                "Exact approved promotion was refused.");
            using(var db=factory.CreateDbContext())Require(await db.ProcessingLeases.SingleAsync(ct) is {} lease&&lease.JobId==plan.PromotionId&&
                lease.SourceAssetId==selection.Selection.AssetId,"Exact approval must reserve source.");
            Require((await Request(HttpMethod.Post,"/approve",new{planSha256=promotionSha,expectedRevision=0})).Code==HttpStatusCode.Conflict,
                "Duplicate approval accepted.");
            Require(!Directory.EnumerateFileSystemEntries(library).Any()&&!Directory.EnumerateFileSystemEntries(journal).Any(),
                "Catalog approval must not itself copy or create native journal.");
            string target=Path.Combine(library,plan.Destination);
            WriteNew(target,"invented occupied final");
            bool refused=false;
            try{_=WindowsCandidatePromotionPublisher.Run(history,historySha,plan,promotionSha,copyPlan,copySha,planPath,key,publisher,ct);}
            catch(IOException){refused=true;}
            Require(refused&&File.ReadAllText(target,Utf8)=="invented occupied final"&&
                !Directory.EnumerateFileSystemEntries(journal).Any(),"Occupied final was overwritten or intent created.");
            // Only the specifically generated collision marker is removed;
            // no candidate/library media or native journals are cleaned up.
            File.Delete(target);
            var published=WindowsCandidatePromotionPublisher.Run(history,historySha,plan,promotionSha,copyPlan,copySha,planPath,key,publisher,ct);
            var result=published.NativeEvidence;
            Require(result.Final.Sha256==plan.Staged.Sha256&&result.IndependentFinalReadback&&result.OriginalRetained&&result.StagedRetained&&
                !result.ArchiveEligible&&!result.Executable&&Hash(target)==plan.Staged.Sha256&&Same(sourceFiles,Files(sourceRoot))&&Same(stageFiles,Files(stage)),
                "Native promotion exact verified copy evidence differs.");
            var signed=published.Receipt;
            byte[] signature=Convert.FromBase64String(signed.Signature);
            signature[0]^=1;
            var forged=await Request(HttpMethod.Post,"/complete",signed with{Signature=Convert.ToBase64String(signature)});
            Require(forged.Code==HttpStatusCode.Conflict,"Forged publisher signature accepted or unexpected API failure.");
            using(var db=factory.CreateDbContext())Require(await db.Copies.CountAsync(ct)==1&&await db.Assets.CountAsync(ct)==1,
                "Forged result changed generated catalog.");
            var accepted=await Request(HttpMethod.Post,"/complete",signed);
            Require(accepted.Code==HttpStatusCode.OK&&accepted.Body.GetProperty("status").GetString()=="completed"&&accepted.Body.GetProperty("revision").GetInt32()==2,"Exact actual native signed publication registration refused.");
            using(var db=factory.CreateDbContext())
            {
                var original=await db.Copies.AsNoTracking().SingleAsync(c=>c.Id==selection.Selection.CopyId,ct);
                var output=await db.Copies.AsNoTracking().SingleAsync(c=>c.RootId==libraryRootId,ct);
                Require(await db.Copies.CountAsync(ct)==2&&await db.Assets.CountAsync(ct)==2&&
                    original.AssetId==selection.Selection.AssetId&&original.RelativePath==selection.Selection.RelativePath&&
                    original.RootId==selection.Selection.CopyRootId&&original.State==selection.Selection.CopyState&&
                    original.ModifiedTicks==selection.Selection.Observation.ToFileObservation().Ticks&&
                    output.AssetId!=original.AssetId&&output.RelativePath==result.Final.RelativePath&&
                    output.Bytes==result.Final.Observation.Bytes&&output.ModifiedTicks==result.Final.Observation.Ticks&&
                    output.FileIdentity==result.Final.Observation.Identity&&output.Sha256==result.Final.Sha256&&output.Role=="library"&&output.State=="verified"&&
                    original.Sha256==selection.Selection.CopySha256&&
                    accepted.Body.GetProperty("outputAssetId").GetInt64()==output.AssetId&&accepted.Body.GetProperty("outputCopyId").GetInt64()==output.Id&&
                    await db.ProcessingLeases.CountAsync(ct)==0&&
                    await db.DerivedAssets.AnyAsync(x=>x.OutputAssetId==output.AssetId&&x.SourceAssetId==original.AssetId&&x.SourceCopyId==original.Id&&x.JobId==plan.PromotionId&&x.Kind==CatalogPromotionLedger.Kind,ct),
                    "Catalog registration must create only distinct exact verified output observation.");
            }
            var replay=await Request(HttpMethod.Post,"/complete",signed);
            Require(replay.Code==HttpStatusCode.OK&&replay.Body.GetRawText()==accepted.Body.GetRawText(),
                "Exact receipt replay did not return immutable existing output.");
            var alteredReplay=await Request(HttpMethod.Post,"/complete",signed with{Signature=Convert.ToBase64String(signature)});
            Require(alteredReplay.Code==HttpStatusCode.Conflict,"Changed receipt replay accepted.");
            using(var db=factory.CreateDbContext())Require(await db.Copies.CountAsync(ct)==2&&await db.Assets.CountAsync(ct)==2&&
                await db.DerivedAssets.CountAsync(ct)==1&&await db.ProcessingLeases.CountAsync(ct)==0&&
                await db.CatalogPromotions.CountAsync(ct)==1&&await db.CatalogPromotions.AnyAsync(x=>x.PromotionId==plan.PromotionId&&x.Status=="completed"&&x.Revision==2,ct),"Replay changed exact completed catalog.");
            Require(Same(sourceFiles,Files(sourceRoot))&&Same(stageFiles,Files(stage))&&Same(workerJournal,Files(workerState))&&
                Same(queueFiles,Files(Path.GetDirectoryName(queue)!))&&Same(witnessFiles,Files(Path.GetDirectoryName(witness)!))&&Hash(target)==plan.Staged.Sha256,
                "Historical source/stage/worker journal/witness changed.");
            _=ExactBounded(originalDatabase,fixtureSha,64*1024*1024);
            originalCatalogPin.AssertRegular("catalog.sqlite",originalDatabase);
            Require(Directory.EnumerateFileSystemEntries(originalCatalog).Select(Path.GetFileName).SequenceEqual(new[]{"catalog.sqlite"}),
                "Original generated catalog settled inventory changed.");
            WriteNew(Path.Combine(home,"promotion-qualification-evidence.json"),ExecutionContract.Serialize(new{
                passed=true,syntheticOnly=true,sourceCommit=QualificationProvenance.Commit,tree=QualificationProvenance.Tree,
                historySha256=historySha,selectionSha256=selection.SelectionSha256,originalCatalogSha256=fixtureSha,originalCatalogUnchanged=true,
                installedResultSha256=installedResultSha,cleanManagerExitSha256=managerExitSha,clonedActualPriorCatalog=true,approvedCandidatePlanSha256=planSha,promotionPlanSha256=promotionSha,
                nativeCopyEvidence=result,signedPublicationSha256=Digest(signed),accepted=accepted.Body,
                actualNativeCatalogScan=true,actualWitnessedCandidate=true,actualNativeCopy=true,actualConfiguredHttpEndpoints=true,
                wrongApprovalRefused=true,collisionRefused=true,forgedReceiptRefused=true,exactReplayIdempotent=true,changedReplayRefused=true,
                sourceStageAndHistoryUnchanged=true,archiveEligible=false,executable=false,production=false}));
            Console.WriteLine("PASS actual generated catalog promotion: "+home);return 0;
        }
        finally{await api.StopAsync(CancellationToken.None);}
    }
}
