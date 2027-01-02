using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Library.Companion;
using Library.Execution;
using Library.Manager;

internal static partial class NativeReceiptQualification
{
    // Internal interaction seam in the test-only prep executable. This never
    // changes the product GUI's separate local approvals or exposes a path
    // selection/provisioning endpoint. All selected paths are generated below.
    sealed class InventedReviewInteraction(string source,string tools,string credentialParent):IReviewAccessWizardInteraction
    {
        readonly Queue<string> folders=new([source,tools,credentialParent]);
        internal int Approvals {get;private set;}
        public bool Confirm(string message)
        {
            if(++Approvals>3)throw new IOException("Unexpected generated consent request.");
            return message.Contains(Approvals switch{1=>"read-only",2=>"encrypted authorization",_=>"Exact request SHA-256"},StringComparison.Ordinal);
        }
        public string? Folder(string message)=>folders.Dequeue();
        public ICandidateWizardProgress Progress(string operation,string details)=>new ProgressOnly();
        sealed class ProgressOnly:ICandidateWizardProgress
        {public bool Cancelled=>false;public void Line(string text){}public void Dispose(){}}
    }
    sealed class InventedRenewalInteraction(string previous,string source,string tools,string credentialParent):IReviewAccessWizardInteraction
    {
        readonly Queue<string> folders=new([previous,source,tools,credentialParent]);
        internal int Approvals {get;private set;}
        public bool Confirm(string message)
        {
            if(++Approvals>3)throw new IOException("Unexpected generated renewal consent.");
            return message.Contains(Approvals switch{1=>"previously provisioned read-only",2=>"encrypted authorization",_=>"Exact renewal request SHA-256"},StringComparison.Ordinal);
        }
        public string? Folder(string message)=>folders.Dequeue();
        public ICandidateWizardProgress Progress(string operation,string details)=>new ProgressOnly();
        sealed class ProgressOnly:ICandidateWizardProgress
        {public bool Cancelled=>false;public void Line(string text){}public void Dispose(){}}
    }
    sealed class InventedCandidateInteraction(string selection,string source,string tools,string staging):ICandidateWizardInteraction
    {
        readonly Queue<string> folders=new([source,tools,staging]);
        internal int Approvals{get;private set;}
        public bool Confirm(string text)
        {
            if(++Approvals>3)throw new IOException("Unexpected generated candidate consent.");
            return text.Contains(Approvals switch{1=>"read-only",2=>"Approve only the read-only native source proof",_=>"Exact plan SHA-256"},StringComparison.Ordinal);
        }
        public string? Selection()=>selection;
        public string? Folder(string title)=>folders.Dequeue();
        public ICandidateWizardProgress Progress(string operation,string details)=>new ProgressOnly();
        sealed class ProgressOnly:ICandidateWizardProgress
        {public bool Cancelled=>false;public void Line(string text){}public void Dispose(){}}
    }
    static bool ReviewNamed(string path,string prefix)
    {
        string name=Path.GetFileName(path);
        return name.StartsWith(prefix,StringComparison.Ordinal)&&Guid.TryParseExact(name[prefix.Length..],"N",out var id)&&
            id!=Guid.Empty&&name==prefix+id.ToString("N");
    }
    static async Task<byte[]> ReviewBounded(Stream input,int max,CancellationToken ct)
    {
        var bytes=new byte[max+1];int used=0;
        while(used<bytes.Length){int n=await input.ReadAsync(bytes.AsMemory(used),ct);if(n==0)break;used+=n;}
        Require(used<=max,"Generated review qualification response exceeds bound.");return bytes[..used];
    }
    // The exact ordinary generated qualification crosses Windows/Docker.
    // A bounded preflight establishes only environmental clock stability; it
    // never establishes authority, changes clocks, or automatically retries.
    static async Task RequireStableGeneratedCatalogClock(string containerId,string scratch,string phase,CancellationToken ct)
    {
        Require(containerId.Length==64&&containerId.All(c=>"0123456789abcdef".Contains(c))&&
            phase is "before-grant" or "before-candidate" or "before-claim" or "before-renewal-grant" or "before-renewal-candidate" or "before-promotion","Exact generated clock diagnostic scope required.");
        var start=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in new[]{"exec","-i",containerId,"/bin/sh","-c","printf 'READY\n'; while IFS= read -r line; do date -u +%s%N; done"})
            start.ArgumentList.Add(arg);
        using var child=Process.Start(start)??throw new IOException("Generated ordinary clock preflight unavailable.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var stderr=ReviewBounded(child.StandardError.BaseStream,4096,deadline.Token);
        async Task<string> Line()
        {
            var bytes=new byte[32];int n=0;
            while(n<bytes.Length)
            {
                if(await child.StandardOutput.BaseStream.ReadAsync(bytes.AsMemory(n,1),deadline.Token)!=1)throw new IOException("Generated catalog clock preflight ended unexpectedly.");
                if(bytes[n]==10)return Utf8.GetString(bytes,0,n);
                n++;
            }
            throw new IOException("Generated catalog clock preflight response exceeds bound.");
        }
        bool stable=true;double min=double.PositiveInfinity,max=double.NegativeInfinity,maxStep=0;
        DateTimeOffset? previousGuest=null;long previousTick=0;int samples=0;
        try
        {
            Require(await Line()=="READY","Exact generated catalog clock preflight greeting differs.");
            for(int i=0;i<20;i++)
            {
                var before=DateTimeOffset.UtcNow;long beforeTick=Stopwatch.GetTimestamp();
                await child.StandardInput.BaseStream.WriteAsync("sample\n"u8.ToArray(),deadline.Token);
                await child.StandardInput.BaseStream.FlushAsync(deadline.Token);
                var raw=await Line();var after=DateTimeOffset.UtcNow;long afterTick=Stopwatch.GetTimestamp();
                long nanos=0;
                Require(raw.Length==19&&raw.All(char.IsAsciiDigit)&&long.TryParse(raw,System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out nanos),"Generated catalog clock sample differs.");
                var guest=DateTimeOffset.FromUnixTimeMilliseconds(nanos/1_000_000);
                double low=(guest-after).TotalMilliseconds,high=(guest-before).TotalMilliseconds;
                min=Math.Min(min,low);max=Math.Max(max,high);
                if(low< -1000||high>1000||after<before||Stopwatch.GetElapsedTime(beforeTick,afterTick)>TimeSpan.FromSeconds(1))stable=false;
                if(previousGuest is { } prior)
                {
                    var step=guest-prior;var elapsed=Stopwatch.GetElapsedTime(previousTick,afterTick);
                    maxStep=Math.Max(maxStep,Math.Abs((step-elapsed).TotalMilliseconds));
                    if(step<TimeSpan.Zero||Math.Abs((step-elapsed).TotalMilliseconds)>1000)stable=false;
                }
                previousGuest=guest;previousTick=afterTick;samples++;
                if(i<19)await Task.Delay(250,deadline.Token);
            }
            child.StandardInput.Close();await child.WaitForExitAsync(deadline.Token);
            Require(child.ExitCode==0&&(await stderr).Length==0,"Generated ordinary clock preflight child refused.");
            WriteNew(Path.Combine(scratch,"clock-"+phase+".json"),ExecutionContract.Serialize(new{phase,samples,stable,
                minGuestMinusHostMs=min,maxGuestMinusHostMs=max,maximumStepDeviationMs=maxStep,automaticRetry=false}));
            Require(stable,"Generated ordinary clock preflight detected unstable Windows/Docker UTC; no automatic retry. Review clock stability before a separate approved rehearsal.");
        }
        finally{if(!child.HasExited){child.Kill(entireProcessTree:true);child.WaitForExit(5000);}}
    }
    // Generated fixture diagnostics only. Never persist the full HTTP view (it
    // contains a control token), command, native paths, or unclassified output.
    static string? ReviewAllowed(JsonElement value,string key,params string[] allowed)
        =>value.ValueKind==JsonValueKind.Object&&value.TryGetProperty(key,out var field)&&
            field.ValueKind==JsonValueKind.String&&field.GetString() is string candidate&&allowed.Contains(candidate,StringComparer.Ordinal)
            ?candidate:null;
    static long? ReviewNumber(JsonElement value,string key)
        =>value.ValueKind==JsonValueKind.Object&&value.TryGetProperty(key,out var field)&&
            field.ValueKind==JsonValueKind.Number&&field.TryGetInt64(out long number)?number:null;
    static bool? ReviewBoolean(JsonElement value,string key)
        =>value.ValueKind==JsonValueKind.Object&&value.TryGetProperty(key,out var field)&&
            field.ValueKind is JsonValueKind.True or JsonValueKind.False?field.GetBoolean():null;
    static JsonElement ReviewField(JsonElement value,string key)
        =>value.ValueKind==JsonValueKind.Object&&value.TryGetProperty(key,out var field)?field:default;
    static object ReviewFailureView(JsonElement view,JsonElement snapshot)
    {
        var state=ReviewField(snapshot,"state");
        var progress=ReviewField(snapshot,"progress");
        var diagnostic=ReviewField(view,"childDiagnostics");
        var events=ReviewField(diagnostic,"classifiedEvents");
        string[] allowedPhases=["local-invocation-preflight","write-hello","receive-start-frame","decode-start-schema",
            "validate-start-binding","recheck-start-inputs","native-execution","recheck-native-result","receive-receipt-challenge",
            "validate-receipt-challenge","native-receipt-reproof","write-signed-receipt","receive-finish"];
        string[] allowedCategories=["end-of-stream","cancelled","invalid-data","invalid-json","io","cryptographic","argument","win32","other"];
        string[] classified=events.ValueKind==JsonValueKind.Array?events.EnumerateArray().Take(16)
            .Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()!)
            .Where(x=>allowedPhases.Any(p=>allowedCategories.Any(c=>x==$"dispatch-child phase={p} category={c}"))).ToArray():[];
        return new {
            launchPending=ReviewBoolean(view,"launchPending"),
            failureCategory=ReviewAllowed(view,"failureCategory","cancelled-or-stopped","proof-or-contract-refused","manager-launch-refused","native-io-refused","managed-candidate-refused"),
            status=ReviewAllowed(state,"status","queued","running","cancel-requested","review-required","candidate-completed"),
            revision=ReviewNumber(state,"revision"),
            reviewReason=ReviewAllowed(snapshot,"reviewReason","disconnected","cancelled","expired","heartbeat-timeout"),
            phase=ReviewAllowed(progress,"phase","hashing-source","preflight-inventory","preflight-frames","preflight-packets","encoding",
                "verify-inventory","verify-frames","verify-packets","verify-dts-packets","verify-dts-frames","verify-decode","verify-hashes","publishing","reconciling","candidate-ready"),
            sequence=ReviewNumber(progress,"sequence"),completedMilestones=ReviewNumber(progress,"completedMilestones"),
            candidateBytes=ReviewNumber(progress,"candidateBytes"),
            childDiagnostics=new {present=diagnostic.ValueKind==JsonValueKind.Object,exitCode=ReviewNumber(diagnostic,"exitCode"),
                stderrBytesObserved=ReviewNumber(diagnostic,"stderrBytesObserved"),stderrTruncated=ReviewBoolean(diagnostic,"stderrTruncated"),classifiedEvents=classified}
        };
    }
    static async Task<object> ReviewManagerOutput(Task<byte[]> captured)
    {
        // The existing bounded capture rejects oversize output. Only retain
        // byte count and fixed marker/categories; raw strings never leave
        // process memory, including exception messages and local paths.
        try
        {
            var bytes=await captured.WaitAsync(TimeSpan.FromSeconds(5));
            string content=Utf8.GetString(bytes);
            string[] markers=["Candidate workspace ready","Candidate workspace closed","Win32Exception","PathTooLongException",
                "IOException","InvalidDataException","InvalidOperationException","OperationCanceledException","UnauthorizedAccessException"];
            return new {captured=true,bytes=bytes.Length,classifiedMarkers=markers.Where(x=>content.Contains(x,StringComparison.Ordinal)).ToArray()};
        }
        catch {return new {captured=false,bytes=(int?)null,classifiedMarkers=Array.Empty<string>()};}
    }
    static void VerifyReviewFailureSanitization()
    {
        const string secret="fixture-secret-must-not-be-persisted";
        using var doc=JsonDocument.Parse("""{"controlToken":"fixture-secret-must-not-be-persisted","failureCategory":"native-io-refused","launchPending":false,"childDiagnostics":{"exitCode":1,"classifiedEvents":["dispatch-child phase=native-execution category=win32","fixture-secret-must-not-be-persisted"]},"jobs":[{"snapshot":{"state":{"status":"review-required","revision":6},"reviewReason":"disconnected","progress":{"phase":"preflight-packets","sequence":4,"unexpected":"fixture-secret-must-not-be-persisted"}}}]}""");
        string safe=ExecutionContract.Serialize(ReviewFailureView(doc.RootElement,doc.RootElement.GetProperty("jobs")[0].GetProperty("snapshot")));
        Require(!safe.Contains(secret,StringComparison.Ordinal)&&safe.Contains("native-io-refused",StringComparison.Ordinal)&&
            safe.Contains("dispatch-child phase=native-execution category=win32",StringComparison.Ordinal),"Generated failure diagnostic sanitization differs.");
    }
    static async Task RefuseReviewAdmin(VerifiedOwnedCatalogContainer owned,Installation installation,Release release,
        InstalledReviewAccessProvisionRequest request,string approvedSha,CancellationToken ct)
    {
        // Actual fixed CLI only, same separately inspected generated container.
        // Test deliberately wrong approved digests/bindings/expiry; no raw token.
        var start=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in new[]{"exec","-i",owned.Id,"dotnet","Library.Api.dll","--admin-review-access",installation.Id,
            release.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId,installation.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),approvedSha})
            start.ArgumentList.Add(arg);
        using var child=Process.Start(start)??throw new IOException("Exact generated Docker admin refusal test unavailable.");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromSeconds(45));
        var stdout=ReviewBounded(child.StandardOutput.BaseStream,8192,limit.Token);
        var stderr=ReviewBounded(child.StandardError.BaseStream,8192,limit.Token);
        try
        {
            await child.StandardInput.BaseStream.WriteAsync(Utf8.GetBytes(ExecutionContract.Serialize(request)),limit.Token);
            await child.StandardInput.BaseStream.FlushAsync(limit.Token);child.StandardInput.Close();
            await child.WaitForExitAsync(limit.Token);
            Require(child.ExitCode!=0&&(await stdout).Length==0&&(await stderr).Length>0,"Invalid or replayed generated admin request was not refused.");
        }
        finally{if(!child.HasExited)child.Kill(entireProcessTree:true);}
    }
    static async Task<int> QualifyInstalledReviewAccess(string[] args)
    {
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)throw new PlatformNotSupportedException("Windows x64 invented installed qualification only.");
        Require((args.Length is 6 or 7)&&(args[5] is "CPU" or "GPU")&&(args.Length==6||args[6] is "renew" or "PROMOTE" or "CANCEL-PROMOTION" or "PROMOTE-RENDERED" or "CANCEL-PROMOTION-RENDERED"),"Usage: --qualify-installed-review-access <invented installation> <manifest SHA> <tools root> <fresh named scratch> CPU|GPU [renew|PROMOTE|CANCEL-PROMOTION|PROMOTE-RENDERED|CANCEL-PROMOTION-RENDERED]");
        bool renew=args.Length==7&&args[6]=="renew",promote=args.Length==7&&(args[6] is "PROMOTE" or "PROMOTE-RENDERED"),cancelPromotion=args.Length==7&&(args[6] is "CANCEL-PROMOTION" or "CANCEL-PROMOTION-RENDERED");
        bool rendered=args.Length==7&&(args[6] is "PROMOTE-RENDERED" or "CANCEL-PROMOTION-RENDERED");
        JsonElement renderedSelection=default;
        VerifyReviewFailureSanitization();
        string home=Absolute(args[1]),approvedManifest=args[2],tools=Absolute(args[3]),scratch=Absolute(args[4]);
        string candidateProfile=args[5]=="CPU"?ReviewedPpsCandidateContract.Cpu:ReviewedPpsCandidateContract.Gpu;
        Require(home==args[1]&&tools==args[3]&&scratch==args[4]&&ReviewNamed(scratch,"library-installed-review-access-ci-"),"Exact named generated scratch required.");
        Require(QualificationProvenance.InstalledReleaseVersion==ReleaseInfo.Version&&
            QualificationProvenance.InstalledReleaseManifestSha256==approvedManifest&&approvedManifest.Length==64,
            "Exact paired installed release version and manifest qualification package required.");
        string deployment=Path.GetDirectoryName(home)!,rehearsal=Path.GetDirectoryName(deployment)!;
        Require(Path.GetFileName(home)=="installation"&&Path.GetFileName(deployment)=="deployment"&&
            (ReviewNamed(rehearsal,"library-installed-recovery-rehearsal-")||ReviewNamed(rehearsal,"library-installed-candidate-rehearsal-"))&&
            File.Exists(Path.Combine(deployment,"result.json")),"Only independently generated installed rehearsal is allowed.");
        using var scratchScope=new Scope(scratch);using var toolsScope=new Scope(tools);using var homeScope=new Scope(home);
        Require(!Directory.EnumerateFileSystemEntries(scratch).Any()&&!Overlaps(PhysicalDirectory(scratch),PhysicalDirectory(home))&&
            !Overlaps(PhysicalDirectory(scratch),PhysicalDirectory(tools))&&!Overlaps(PhysicalDirectory(home),PhysicalDirectory(tools)),
            "Generated scratch, installed rehearsal, verified tools must be disjoint.");
        using var timer=new CancellationTokenSource(TimeSpan.FromMinutes((renew||promote||cancelPromotion)?25:15));var ct=timer.Token;
        string inputParent=Directory.CreateDirectory(Path.Combine(scratch,"library-candidate-full-title-synthetic-source-"+Id())).FullName;
        string credentialParent=Directory.CreateDirectory(Path.Combine(scratch,"credentials")).FullName;
        string proofEvidence=AvcReviewedPpsProofHarness.RunCatalogFixture(inputParent,tools);
        string source=Path.Combine(Path.GetDirectoryName(proofEvidence)!,"source");
        using var evidence=JsonDocument.Parse(File.ReadAllBytes(proofEvidence));
        Require(evidence.RootElement.GetProperty("passed").GetBoolean()&&evidence.RootElement.GetProperty("syntheticOnly").GetBoolean(),"Actual generated source proof required.");
        var proof=evidence.RootElement.GetProperty("proof").Deserialize<AvcReviewedPpsSourceProof>(ExecutionContract.Json)!;
        var sourceFiles=Files(source);
        Require(sourceFiles["invented.mkv"]==proof.Core.Source.Sha256,"Exact generated source differs.");
        string manager,companion;Installation installation;Release release;VerifiedOwnedCatalogContainer owned;
        using(var state=new StateStore(home,requireExistingLease:true))
        {
            var ready=state.Read()??throw new IOException("Missing generated Ready installation.");
            Require(ready.Phase=="Ready"&&ready.Candidate.ManifestSha256==approvedManifest,"Exact generated current release approval differs.");
            installation=state.Installation;release=ready.Candidate;
            string releaseRoot=Path.Combine(home,release.Directory.Replace('/','\\'));
            var manifest=Bundle.Read(releaseRoot,approvedManifest);
            Require(manifest.SourceCommit==QualificationProvenance.Commit&&manifest.SourceTree==QualificationProvenance.Tree&&
                manifest.Version==QualificationProvenance.InstalledReleaseVersion&&manifest.Version==ReleaseInfo.Version&&
                manifest.RecoveryWorkspace==Bundle.RecoveryWorkspaceCapability,"Current installed exact qualification package differs.");
            manager=Path.Combine(releaseRoot,"recovery-workspace","manager","Library.Manager.exe");
            companion=Path.Combine(releaseRoot,"recovery-workspace","companion","Library.Companion.exe");
            Require(Hash(manager)==manifest.Files.Single(x=>x.Path=="recovery-workspace/manager/Library.Manager.exe").Sha256&&
                Hash(companion)==manifest.Files.Single(x=>x.Path=="recovery-workspace/companion/Library.Companion.exe").Sha256,"Retained generated apphost differs.");
            owned=DockerReviewAccessProvisioner.Inspect(installation,release);
        }
        using var http=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false}){
            BaseAddress=new Uri($"http://127.0.0.1:{installation.Port}"),Timeout=TimeSpan.FromSeconds(10)};
        async Task<(HttpStatusCode Code,JsonElement Body)> Request(HttpMethod method,string path,object? body=null,string? bearer=null)
        {
            using var request=new HttpRequestMessage(method,path);
            if(body is not null)request.Content=new StringContent(ExecutionContract.Serialize(body),Utf8,"application/json");
            if(bearer is not null)request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",bearer);
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            using var stream=await response.Content.ReadAsStreamAsync(ct);var raw=await ReviewBounded(stream,1024*1024,ct);
            JsonElement json=default;
            if(raw.Length>0){using var doc=JsonDocument.Parse(raw);json=doc.RootElement.Clone();}
            return(response.StatusCode,json);
        }
        async Task<JsonElement> Get(string path)
        {
            var result=await Request(HttpMethod.Get,path);Require(result.Code==HttpStatusCode.OK,"Generated ordinary API read refused.");return result.Body;
        }
        async Task<JsonElement> Post(string path,object body)
        {
            var result=await Request(HttpMethod.Post,path,body);Require((int)result.Code is >=200 and <300,"Generated ordinary API action refused.");return result.Body;
        }
        var initial=await Get("/api/review-scan");
        Require(!initial.GetProperty("connection").GetProperty("configured").GetBoolean()&&
            (await Get("/api/catalog")).GetProperty("total").GetInt32()==0&&(await Get("/api/review-scan/jobs")).GetArrayLength()==0,
            "Generated ordinary catalog must be fresh/unconfigured; no previous access will be adopted.");
        string settings=(await Get("/api/settings")).GetRawText();
        // Verify actual backend refusal, not merely Manager pre-validation.
        // Only generated hash-only profile shapes, no actual bearer persisted.
        var now=DateTimeOffset.UtcNow;
        var dummy=new ReviewConnectionProfile(Id(),source,http.BaseAddress!.GetLeftPart(UriPartial.Authority),
            Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)),now.AddSeconds(-1),now.AddMinutes(5));
        var request= DockerReviewAccessProvisioner.Request(installation,release,owned,dummy);
        using(var lease=new StateStore(home,requireExistingLease:true))
        {
            Require(DockerReviewAccessProvisioner.Inspect(installation,release)==owned,"Generated owned container changed.");
            await RefuseReviewAdmin(owned,installation,release,request,new string('f',64),ct);
            var bad=request with{ContainerId=new string('e',64)};
            await RefuseReviewAdmin(owned,installation,release,bad,InstalledReviewAccess.Digest(bad),ct);
            var expired=dummy with{IssuedUtc=now.AddMinutes(-5),ExpiresUtc=now.AddMinutes(-1)};
            var expiredRequest=DockerReviewAccessProvisioner.Request(installation,release,owned,expired);
            await RefuseReviewAdmin(owned,installation,release,expiredRequest,InstalledReviewAccess.Digest(expiredRequest),ct);
            Require(!(await Get("/api/review-scan")).GetProperty("connection").GetProperty("configured").GetBoolean(),
                "Invalid generated admin request granted access.");
        }
        await RequireStableGeneratedCatalogClock(owned.Id,scratch,"before-grant",ct);
        Require(DockerReviewAccessProvisioner.Inspect(installation,release)==owned,"Generated catalog changed during preflight.");
        string credential;ReviewConnectionProfile profile;InstalledReviewAccessProvisionReceipt receipt;
        using(var pinned=new RecoveryPinnedNamespace())
        {
            var interaction=new InventedReviewInteraction(source,tools,credentialParent);
            using var prepared=InstalledReviewAccessWizard.Prepare(manager,pinned,interaction)
                ??throw new IOException("Generated native wizard preparation refused.");
            Require(interaction.Approvals==3&&prepared.Owned==owned&&prepared.Installation==installation&&prepared.Release==release,
                "Exact three local generated approvals/current installed binding differs.");
            credential=prepared.Credential.Lexical;profile=prepared.Profile;receipt=prepared.Receipt;
            Require(profile.Folder==source&&profile.ApiOrigin==http.BaseAddress!.GetLeftPart(UriPartial.Authority)&&
                receipt.ProfileSha256==InstalledReviewAccess.Digest(profile)&&
                File.Exists(Path.Combine(credential,"worker-access.dpapi"))&&File.Exists(Path.Combine(credential,"api-profile.json"))&&
                File.Exists(Path.Combine(credential,"review-access-provision.json")),"Exact local DPAPI/hash-only provisioning artifacts required.");
        } // exact worker/maintenance pins released before actual foreground worker
        var configured=await Get("/api/review-scan");
        Require(configured.GetProperty("connection").GetProperty("configured").GetBoolean()&&
            configured.GetProperty("connection").GetProperty("canConnect").GetBoolean()&&
            !configured.GetRawText().Contains(profile.TokenSha256,StringComparison.Ordinal),"Configured review status leaked credential or connected automatically.");
        using(var maintenance=new StateStore(home,requireExistingLease:true))
        {
            var replay=DockerReviewAccessProvisioner.Request(installation,release,owned,profile);
            Require(InstalledReviewAccess.Digest(replay)==receipt.RequestSha256,"Exact provision receipt changed.");
            await RefuseReviewAdmin(owned,installation,release,replay,receipt.RequestSha256,ct);
        }
        var childStart=new ProcessStartInfo(companion){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        childStart.ArgumentList.Add("review-connect");childStart.ArgumentList.Add(credential);
        using var worker=Process.Start(childStart)??throw new IOException("Actual retained read-only Companion unavailable.");
        var workerOut=ReviewBounded(worker.StandardOutput.BaseStream,16384,ct);
        var workerErr=ReviewBounded(worker.StandardError.BaseStream,16384,ct);
        string scanSha,selectedJson;long copyId;JsonElement nativeCandidateEvidence=default;JsonElement? nativePromotionEvidence=null;
        (ManagedCandidateAppPlan Plan,InstalledCatalogCurrencyAuthority Authority,string Sha)? oldAuthority=null;
        try
        {
            await Task.Delay(1500,ct);Require(!worker.HasExited,"Actual DPAPI worker could not wait before explicit Connect.");
            _=await Post("/api/review-connection/connect",new{folder=source});
            async Task WaitConnected()
            {
                var deadline=Stopwatch.StartNew();
                while(deadline.Elapsed<TimeSpan.FromSeconds(20))
                {
                    Require(!worker.HasExited,"Actual read-only worker exited before connection.");
                    if((await Get("/api/review-scan")).GetProperty("connected").GetBoolean())return;
                    await Task.Delay(250,ct);
                }
                throw new IOException("Actual generated worker Connect timed out.");
            }
            await WaitConnected();
            var queued=await Post("/api/review-scan",new{folder=source});
            string scanId=queued.GetProperty("id").GetString()!;
            var scanDeadline=Stopwatch.StartNew();
            bool complete=false;
            while(scanDeadline.Elapsed<TimeSpan.FromMinutes(3))
            {
                Require(!worker.HasExited,"Native read-only scanner exited.");
                var row=(await Get("/api/review-scan/jobs")).EnumerateArray().Single(x=>x.GetProperty("id").GetString()==scanId);
                string status=row.GetProperty("status").GetString()!;
                if(status=="completed"){complete=true;break;}
                Require(status is "queued" or "running","Actual generated native scan refused.");
                await Task.Delay(250,ct);
            }
            Require(complete,"Actual generated read-only native scan did not complete.");
            var catalog=await Get("/api/catalog");
            Require(catalog.GetProperty("total").GetInt32()==1,"Exactly one generated native source expected.");
            var item=catalog.GetProperty("items")[0];var copy=item.GetProperty("copy");copyId=copy.GetProperty("id").GetInt64();
            Require(copy.GetProperty("relativePath").GetString()=="invented.mkv"&&copy.GetProperty("state").GetString()=="observed"&&
                copy.GetProperty("role").GetString()=="source"&&copy.GetProperty("sha256").ValueKind==JsonValueKind.Null,
                "Generated scan must remain read-only observation without content hash.");
            var inspected=await Get($"/api/review-scan/copies/{copyId}");
            var observed=inspected.GetProperty("evidence").GetProperty("observation").Deserialize<CatalogCandidateObservation>(ExecutionContract.Json)!;
            Require(observed.ToFileObservation()==proof.Core.Source.Observation,"Actual native scan observation differs from generated source proof.");
            JsonElement selected;
            if(rendered)
            {
                renderedSelection=await RenderedBrowser(scratch,"selection",installation.Port,new{copyId,
                    assetId=item.GetProperty("asset").GetProperty("id").GetInt64(),profile=candidateProfile,scanId},ct);
                string downloaded=File.ReadAllText(Path.Combine(scratch,"rendered-source-selection.json"),Utf8);
                string digest=Text(renderedSelection,"selectionSha256");
                Require(DerivedMedia.Digest(downloaded)==digest&&renderedSelection.GetProperty("mutationCount").GetInt32()==2,
                    "Rendered source selection download differs.");
                selected=await Post("/api/media/candidate-selection/verify",new CatalogCandidateSelectionVerifyRequest(downloaded,digest));
                Require(Text(selected,"selectionJson")==downloaded&&Text(selected,"selectionSha256")==digest,
                    "Independent canonical selection recheck differs from browser download.");
            }
            else selected=await Post("/api/media/candidate-selection",new CatalogCandidateSelectionRequest(copyId,item.GetProperty("asset").GetProperty("id").GetInt64(),
                candidateProfile,["eng"],[new(1,"eng","main"),new(2,"eng","subtitle")],true,scanId));
            Require(selected.GetProperty("selection").GetProperty("eligibility").GetString()==CatalogCandidateSelectionContract.ProofRequired&&
                !selected.GetProperty("selection").GetProperty("executable").GetBoolean(),"Actual generated source selection is not advisory proof-required only.");
            scanSha=selected.GetProperty("selectionSha256").GetString()!;
            selectedJson=selected.GetProperty("selectionJson").GetString()!;
            Require(DerivedMedia.Digest(selectedJson)==scanSha,"Canonical exported source selection bytes differ.");
            string selectionPath=Path.Combine(scratch,"ordinary-catalog-selection.json");
            if(rendered)
            {
                File.Copy(Path.Combine(scratch,"rendered-source-selection.json"),selectionPath,overwrite:false);
                Require(Hash(selectionPath)==scanSha,"Exact rendered source-selection bytes differ at native handoff.");
            }
            else WriteNew(selectionPath,selectedJson);
            var beforeCandidate=await Get("/api/catalog");
            await RequireStableGeneratedCatalogClock(owned.Id,scratch,"before-candidate",ct);
            Require(DockerReviewAccessProvisioner.Inspect(installation,release)==owned,"Generated catalog changed during candidate preflight.");
            nativeCandidateEvidence=await QualifyOrdinaryCandidateFromSelection(manager,home,tools,source,scratch,
                selectionPath,scanSha,candidateProfile,proof,sourceFiles,owned.Id,ct,rendered);
            Require((await Get("/api/catalog")).GetRawText()==beforeCandidate.GetRawText(),
                "Candidate staging must not register/import or change the ordinary source catalog.");
            _=await Post("/api/media/candidate-selection/verify",new CatalogCandidateSelectionVerifyRequest(selectedJson,scanSha));
            if(renew)
            {
                oldAuthority=ReadGeneratedAuthority(home,installation,release,owned,nativeCandidateEvidence.GetProperty("planPath").GetString()!,
                    nativeCandidateEvidence.GetProperty("planSha256").GetString()!,nativeCandidateEvidence.GetProperty("catalogAuthoritySha256").GetString()!,
                    scanSha);
                // Establish a real positive immediately before terminal
                // revocation; the later refusal must not be due to expiry.
                await InstalledCatalogCurrency.VerifyAsync(installation.Port,oldAuthority.Value.Authority,oldAuthority.Value.Sha,Utf8.GetBytes(selectedJson),ct);
            }
            if(promote||cancelPromotion)
            {
                await RequireStableGeneratedCatalogClock(owned.Id,scratch,"before-promotion",ct);
                Require(!worker.HasExited,"Actual current generated review worker must remain live before promotion.");
                nativePromotionEvidence=await QualifyOrdinaryPromotionFromCandidate(manager,scratch,source,sourceFiles,copyId,
                    nativeCandidateEvidence,beforeCandidate,receipt.RequestSha256,http,ct,cancelPromotion,rendered);
                Require(!worker.HasExited,"Actual source grant must remain current through promotion.");
            }
            _=await Post("/api/review-connection/disconnect",new{});
            Require(!(await Get("/api/review-scan")).GetProperty("connected").GetBoolean(),"Disconnect failed.");
            _=await Post("/api/review-connection/connect",new{folder=source});await WaitConnected();
            _=await Post("/api/review-connection/revoke",new{});
            Require((await Get("/api/review-scan")).GetProperty("connection").GetProperty("state").GetString()=="revoked",
                "Actual ordinary access was not durably revoked.");
            var denied=await Request(HttpMethod.Post,"/api/review-connection/connect",new{folder=source});
            Require(denied.Code==HttpStatusCode.Conflict,"Revoked installed access reconnected.");
            var verify=await Request(HttpMethod.Post,"/api/media/candidate-selection/verify",
                new CatalogCandidateSelectionVerifyRequest(selected.GetProperty("selectionJson").GetString()!,scanSha));
            Require(verify.Code==HttpStatusCode.Conflict,"Revoked source selection still current.");
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(20));await worker.WaitForExitAsync(stop.Token);
            Require(worker.ExitCode!=0,"Revoked actual DPAPI worker should stop on refusal.");
            _=await workerOut;_=await workerErr;
        }
        finally{if(!worker.HasExited){worker.Kill(entireProcessTree:true);worker.WaitForExit(5000);}}
        JsonElement renewalEvidence=default;
        if(renew)
        {
            Require(oldAuthority is not null,"Exact old ordinary authority evidence unavailable.");
            renewalEvidence=await QualifyReviewRenewal(manager,companion,home,tools,source,scratch,credential,profile,receipt,
                installation,release,owned,oldAuthority.Value,selectedJson,scanSha,copyId,candidateProfile,proof,sourceFiles,nativeCandidateEvidence,
                Request,Get,Post,ct);
        }
        Require(Same(sourceFiles,Files(source))&&(await Get("/api/settings")).GetRawText()==settings&&
            DockerReviewAccessProvisioner.Inspect(installation,release)==owned,"Generated original source/settings/current owned container changed.");
        JsonElement? promotionRestoreEvidence=null;
        if(promote||cancelPromotion)
        {
            // A fresh generated app only: prove exact retained-image managed
            // Backup and offline Restore after terminal promotion disposition.
            // Never approve or start the restored catalog. The restored volume
            // must pass the same immutable offline history verifier.
            var catalogBefore=await Get("/api/catalog");
            var stagedBefore=nativeCandidateEvidence.GetProperty("candidate").Deserialize<WorkerSource>(ExecutionContract.Json)!;
            string stagedParent=Path.Combine(Path.GetDirectoryName(Text(nativeCandidateEvidence,"planPath"))!,"invocation","receipt-worker-stage");
            var retainedStageFiles=Files(stagedParent);
            Require(retainedStageFiles[stagedBefore.RelativePath]==stagedBefore.Sha256,"Generated staged file changed before maintenance.");
            string clone=Path.Combine(scratch,"library-invented-promotion-restore-"+Id());
            using(var original=new StateStore(home,requireExistingLease:true))
            {
                var runtime=new DockerRuntime(original.Installation);
                var coordinator=new Coordinator(original,runtime);
                coordinator.Backup();
                var afterBackup=original.Read()!;
                Require(afterBackup.Phase=="Ready"&&afterBackup.Backup is not null&&afterBackup.Candidate==release,
                    "Actual generated promotion catalog backup did not return to exact Ready release.");
                string backup=afterBackup.Backup;
                string pointPath=Path.Combine(home,"backups",backup,"restore-point.json");
                var point=JsonSerializer.Deserialize<RestorePoint>(File.ReadAllBytes(pointPath),Bundle.Json)!;
                Require(point.Catalog.Schema==7&&point.Catalog.Bytes>0&&Bundle.Digest(point.Catalog.Sha256),
                    "Exact immutable schema-seven snapshot receipt required.");
                int unusedPort=installation.Port==65535?65534:installation.Port+1;
                using var restored=new StateStore(clone,true,unusedPort);
                var restoredRuntime=new DockerRuntime(restored.Installation);
                new Coordinator(restored,restoredRuntime).Restore(original,backup);
                var pending=restored.Read()!;
                Require(pending.Phase=="RestoredPendingReview"&&pending.Review==Hash(Path.Combine(clone,"restore-review.json"))&&
                    pending.Candidate.ManifestSha256==approvedManifest&&pending.Candidate.Volume!=release.Volume&&pending.Candidate.Container!=release.Container,
                    "Actual generated restored catalog must remain separate and pending explicit review.");
                restoredRuntime.VerifyMaintenancePreflight(pending.Candidate,allowStopped:true);
                Require(!DockerRuntime.Run("container","ls","--all","--format","{{.Names}}").Split('\n').Contains(pending.Candidate.Container),
                    "Offline restored generated catalog unexpectedly started.");
                promotionRestoreEvidence=JsonSerializer.SerializeToElement(new{passed=true,syntheticOnly=true,
                    actualManagedBackup=true,actualOfflineRestore=true,actualOfflinePromotionVerifier=true,
                    restoredPendingReview=true,restoredNotStarted=true,snapshotSha256=point.Catalog.Sha256,
                    snapshotBytes=point.Catalog.Bytes,restoreReviewSha256=pending.Review,restoredHome=clone,
                    archiveEligible=false,production=false},ExecutionContract.Json);
            }
            Require((await Get("/api/catalog")).GetRawText()==catalogBefore.GetRawText()&&Same(sourceFiles,Files(source))&&
                Same(retainedStageFiles,Files(stagedParent)),"Generated maintenance copy changed original catalog view or source/staging bytes.");
        }
        var report=ExecutionContract.Serialize(new{
            passed=true,syntheticOnly=true,sourceCommit=QualificationProvenance.Commit,tree=QualificationProvenance.Tree,
            manifestSha256=approvedManifest,profileSha256=receipt.ProfileSha256,requestSha256=receipt.RequestSha256,
            wrongApprovalRefused=true,wrongBindingRefused=true,expiredProvisionRefused=true,replayRefused=true,
            actualNativeWizard=true,actualOrdinaryDockerAdmin=true,actualDpapiWorker=true,actualReadOnlyScan=true,
            exactSourceSelectionSha256=scanSha,copyId,nativeCandidateEvidence,actualOrdinaryCandidate=true,disconnectReconnect=true,revocationRefusedReconnect=true,
            originalSourceUnchanged=true,production=false,archiveEligible=false,executable=false});
        // Keep the existing no-switch evidence shape byte-for-byte. Only
        // the optional renewal mode adds its independent nested evidence.
        if(renew)
        {
            var node=System.Text.Json.Nodes.JsonNode.Parse(report)!.AsObject();
            node["renewalEvidence"]=System.Text.Json.Nodes.JsonNode.Parse(renewalEvidence.GetRawText());
            report=node.ToJsonString(ExecutionContract.Json);
        }
        if(promote||cancelPromotion)
        {
            var node=System.Text.Json.Nodes.JsonNode.Parse(report)!.AsObject();
            node[promote?"actualOrdinaryPromotion":"actualOrdinaryPromotionCancellation"]=true;
            node[promote?"nativePromotionEvidence":"nativePromotionCancellationEvidence"]=System.Text.Json.Nodes.JsonNode.Parse(nativePromotionEvidence!.Value.GetRawText());
            node["promotionRestoreEvidence"]=System.Text.Json.Nodes.JsonNode.Parse(promotionRestoreEvidence!.Value.GetRawText());
            report=node.ToJsonString(ExecutionContract.Json);
        }
        if(rendered)
        {
            var node=System.Text.Json.Nodes.JsonNode.Parse(report)!.AsObject();
            node["renderedSelectionEvidence"]=System.Text.Json.Nodes.JsonNode.Parse(renderedSelection.GetRawText());
            report=node.ToJsonString(ExecutionContract.Json);
        }
        WriteNew(Path.Combine(scratch,"installed-review-access-evidence.json"),report);
        Console.WriteLine("PASS actual invented installed read-only access: "+scratch);return 0;
    }

    static (ManagedCandidateAppPlan Plan,InstalledCatalogCurrencyAuthority Authority,string Sha) ReadGeneratedAuthority(
        string home,Installation installation,Release release,VerifiedOwnedCatalogContainer owned,string planPath,string planSha,string authoritySha,string selectionSha)
    {
        var plan=ManagedCandidateAppPlanContract.ReadApproved(planPath,planSha);
        Require(plan.CatalogSelectionSha256==selectionSha,"Generated authority plan selection differs.");
        string path=Path.Combine(home,"configuration",InstalledCatalogCurrency.AuthorityFileName(plan.Command.JobId,true));
        using var file=ManagedCandidateAppPlanContract.OpenVerifiedFile(path,authoritySha);
        Require(file.Length is >0 and <=InstalledCatalogCurrency.MaximumAuthorityBytes,"Bounded exact generated ordinary authority required.");
        byte[] bytes=new byte[checked((int)file.Length)];file.ReadExactly(bytes);
        var authority=InstalledCatalogCurrency.Read(bytes,authoritySha,installation.Id,release.ManifestSha256,planSha,selectionSha,DateTimeOffset.UtcNow);
        Require(authority.Scope==InstalledCatalogCurrency.OrdinaryScope&&authority.ContainerId==owned.Id&&authority.ImageId==owned.ImageId&&
            authority.VolumeName==owned.VolumeName&&authority.JobId==plan.Command.JobId,"Exact current generated ordinary authority differs.");
        return(plan,authority,authoritySha);
    }

    static async Task<JsonElement> QualifyReviewRenewal(string manager,string companion,string home,string tools,string source,string scratch,
        string oldCredential,ReviewConnectionProfile previousProfile,InstalledReviewAccessProvisionReceipt previousReceipt,
        Installation installation,Release release,VerifiedOwnedCatalogContainer owned,
        (ManagedCandidateAppPlan Plan,InstalledCatalogCurrencyAuthority Authority,string Sha) oldAuthority,
        string oldSelectionJson,string oldSelectionSha,long copyId,string profile,AvcReviewedPpsSourceProof independentProof,
        Dictionary<string,string> sourceFiles,JsonElement originalTerminal,
        Func<HttpMethod,string,object?,string?,Task<(HttpStatusCode Code,JsonElement Body)>> request,
        Func<string,Task<JsonElement>> get,Func<string,object,Task<JsonElement>> post,CancellationToken ct)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Generated Windows only renewal.");
        Require((await get("/api/review-scan")).GetProperty("connection").GetProperty("state").GetString()=="revoked",
            "Prior generated generation must be actually durably revoked.");
        var oldFiles=Files(oldCredential);
        Require(oldFiles.Count==4&&oldFiles.ContainsKey("review-access-provision.json"),"Exact retained previous generated credential files required.");
        string newParent=Directory.CreateDirectory(Path.Combine(scratch,"renewed-credentials")).FullName;
        string newCredential;ReviewConnectionProfile newProfile;InstalledReviewAccessRenewalReceipt newReceipt;
        using(var pinned=new RecoveryPinnedNamespace())
        {
            var interaction=new InventedRenewalInteraction(oldCredential,source,tools,newParent);
            using var prepared=InstalledReviewAccessRenewalWizard.Prepare(manager,pinned,interaction)
                ??throw new IOException("Actual generated renewal wizard refused.");
            Require(interaction.Approvals==3&&prepared.Installation==installation&&prepared.Release==release&&prepared.Owned==owned,
                "Exact renewed local approvals/current installed context differs.");
            newCredential=prepared.Credential.Lexical;newProfile=prepared.Profile;
            var bytes=File.ReadAllBytes(Path.Combine(newCredential,"review-access-provision.json"));
            var newRequest=DockerReviewAccessProvisioner.Request(installation,release,owned,newProfile);
            var expected=new InstalledReviewAccessRenewalRequest(1,InstalledReviewAccess.RenewalScope,newRequest,
                previousProfile.AccessId,previousReceipt.RequestSha256,1);
            newReceipt=InstalledReviewAccess.ReadRenewalReceipt(bytes,expected,InstalledReviewAccess.Digest(expected));
            Require(newReceipt.ProfileReceipt==prepared.Receipt&&newProfile.Folder==source&&newProfile.ApiOrigin==previousProfile.ApiOrigin&&
                newProfile.AccessId!=previousProfile.AccessId&&newProfile.TokenSha256!=previousProfile.TokenSha256&&
                !Overlaps(PhysicalDirectory(newCredential),PhysicalDirectory(oldCredential)),
                "Fresh actual generated same-folder renewal must use distinct credentials and exact linked receipt.");
        }
        Require(Same(oldFiles,Files(oldCredential)),"Previous local credential changed during renewal.");
        var newFiles=Files(newCredential);Require(newFiles.Count==4,"Exact renewed local credential inventory required.");
        var renewed=await get("/api/review-scan");
        Require(renewed.GetProperty("connection").GetProperty("configured").GetBoolean()&&
            renewed.GetProperty("connection").GetProperty("canConnect").GetBoolean()&&!renewed.GetProperty("connected").GetBoolean(),
            "Renewed profile must not auto-connect.");

        Process StartWorker(string credential)
        {
            var start=new ProcessStartInfo(companion){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            start.ArgumentList.Add("review-connect");start.ArgumentList.Add(credential);
            return Process.Start(start)??throw new IOException("Exact retained generated Companion unavailable.");
        }
        // Old credential still contains the old DPAPI token. Exercise the
        // real retained Companion and require actual bearer HTTP 401;
        // no token material is read or displayed by this harness.
        using(var oldWorker=StartWorker(oldCredential))
        {
            var stdout=ReviewBounded(oldWorker.StandardOutput.BaseStream,16384,ct);
            var stderr=ReviewBounded(oldWorker.StandardError.BaseStream,16384,ct);
            try
            {
                using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(20));await oldWorker.WaitForExitAsync(stop.Token);
                Require(oldWorker.ExitCode!=0&&Utf8.GetString(await stderr).Contains("Read-only connection refused (401)",StringComparison.Ordinal),
                    "Old generated DPAPI worker did not receive actual bearer refusal after renewal.");
                _=await stdout;
            }
            finally{if(!oldWorker.HasExited){oldWorker.Kill(entireProcessTree:true);oldWorker.WaitForExit(5000);}}
        }

        using var worker=StartWorker(newCredential);
        var workerOut=ReviewBounded(worker.StandardOutput.BaseStream,16384,ct);
        var workerErr=ReviewBounded(worker.StandardError.BaseStream,16384,ct);
        string newSelectionSha,newAuthoritySha,freshProofSha,newPlanSha,oldChallengeSha,freshChallengeSha;
        int renewedProjectedPathCharacters;
        try
        {
            await Task.Delay(1500,ct);Require(!worker.HasExited,"Renewed DPAPI worker must wait for explicit Connect.");
            await RequireStableGeneratedCatalogClock(owned.Id,scratch,"before-renewal-grant",ct);
            _=await post("/api/review-connection/connect",new{folder=source});
            var wait=Stopwatch.StartNew();bool connected=false;
            while(wait.Elapsed<TimeSpan.FromSeconds(20))
            {
                Require(!worker.HasExited,"Renewed actual read-only worker exited before Connect.");
                if((await get("/api/review-scan")).GetProperty("connected").GetBoolean()){connected=true;break;}
                await Task.Delay(250,ct);
            }
            Require(connected,"Renewed actual worker did not explicitly connect.");
            // BEFORE rescan, the same-folder catalog selection is deliberately
            // still byte-current. Thus the actual old signed authority
            // conflict cannot be attributed merely to a stale scan/selection
            // or changed catalog process.
            var plain=await post("/api/media/candidate-selection/verify",new CatalogCandidateSelectionVerifyRequest(oldSelectionJson,oldSelectionSha));
            Require(plain.GetProperty("selectionSha256").GetString()==oldSelectionSha&&plain.GetProperty("selectionJson").GetString()==oldSelectionJson,
                "Same-folder old unsigned selection must still be exact before new scan.");
            var instance=(await get(InstalledCatalogCurrency.InstancePath)).Deserialize<InstalledCatalogCurrencyInstance>(ExecutionContract.Json)!;
            Require(instance.CatalogInstanceId==oldAuthority.Authority.CatalogInstanceId&&DateTimeOffset.UtcNow.AddSeconds(30)<oldAuthority.Authority.ExpiresUtc,
                "Old generated authority must be unexpired in the same ordinary process for generation test.");
            var oldChallenge=InstalledCatalogCurrency.Challenge(oldAuthority.Authority,oldAuthority.Sha,Utf8.GetBytes(oldSelectionJson),DateTimeOffset.UtcNow);
            oldChallengeSha=InstalledCatalogCurrency.Digest(oldChallenge);
            var oldDenied=await request(HttpMethod.Post,InstalledCatalogCurrency.Path,oldChallenge,null);
            Require(oldDenied.Code==HttpStatusCode.Conflict&&oldDenied.Body.GetProperty("category").GetString()=="ordinary-authority-refused",
                "Previously valid old ordinary signed authority was not refused after same-folder generation renewal.");
            Require(DateTimeOffset.UtcNow<oldAuthority.Authority.ExpiresUtc&&(await get(InstalledCatalogCurrency.InstancePath))
                .GetProperty("catalogInstanceId").GetString()==instance.CatalogInstanceId,"Old denial raced an expiry or process restart.");

            var queued=await post("/api/review-scan",new{folder=source});string scanId=queued.GetProperty("id").GetString()!;
            var until=Stopwatch.StartNew();bool complete=false;
            while(until.Elapsed<TimeSpan.FromMinutes(3))
            {
                Require(!worker.HasExited,"Renewed actual DPAPI scanner exited.");
                var row=(await get("/api/review-scan/jobs")).EnumerateArray().Single(x=>x.GetProperty("id").GetString()==scanId);
                string status=row.GetProperty("status").GetString()!;
                if(status=="completed"){complete=true;break;}
                Require(status is "queued" or "running","Renewed actual native scan refused.");await Task.Delay(250,ct);
            }
            Require(complete,"Renewed actual native scan did not complete.");
            var catalog=await get("/api/catalog");Require(catalog.GetProperty("total").GetInt32()==1,"Renewed same-folder scan must retain exactly one source.");
            var item=catalog.GetProperty("items")[0];var copy=item.GetProperty("copy");
            Require(copy.GetProperty("id").GetInt64()==copyId&&copy.GetProperty("relativePath").GetString()=="invented.mkv"&&
                copy.GetProperty("state").GetString()=="observed"&&copy.GetProperty("sha256").ValueKind==JsonValueKind.Null,
                "Renewed generated source catalog identity differs.");
            var inspected=await get($"/api/review-scan/copies/{copyId}");
            var observed=inspected.GetProperty("evidence").GetProperty("observation").Deserialize<CatalogCandidateObservation>(ExecutionContract.Json)!;
            Require(observed.ToFileObservation()==independentProof.Core.Source.Observation,"Renewed actual native observation differs from original.");
            var selected=await post("/api/media/candidate-selection",new CatalogCandidateSelectionRequest(copyId,item.GetProperty("asset").GetProperty("id").GetInt64(),
                profile,["eng"],[new(1,"eng","main"),new(2,"eng","subtitle")],true,scanId));
            newSelectionSha=selected.GetProperty("selectionSha256").GetString()!;
            string selectedJson=selected.GetProperty("selectionJson").GetString()!;
            Require(newSelectionSha!=oldSelectionSha&&DerivedMedia.Digest(selectedJson)==newSelectionSha&&
                selected.GetProperty("selection").GetProperty("eligibility").GetString()==CatalogCandidateSelectionContract.ProofRequired&&
                !selected.GetProperty("selection").GetProperty("executable").GetBoolean(),"Fresh exact renewed selection must be advisory proof-required.");
            string selectionPath=Path.Combine(scratch,"ordinary-renewed-catalog-selection.json");WriteNew(selectionPath,selectedJson);
            string stageParent=Path.Combine(Path.GetDirectoryName(scratch)!,"library-stage-"+Id());
            Require(!Directory.Exists(stageParent)&&!File.Exists(stageParent),"Fresh supported renewed ordinary staging parent required.");
            NativeCandidatePathBudget.ValidateFullTitleStagingParent(stageParent);
            renewedProjectedPathCharacters=NativeCandidatePathBudget.LongestFullTitlePathCharacters(stageParent);
            Directory.CreateDirectory(stageParent);
            var ui=new InventedCandidateInteraction(selectionPath,source,tools,stageParent);
            await RequireStableGeneratedCatalogClock(owned.Id,scratch,"before-renewal-candidate",ct);
            var candidate=InstalledCandidateWizard.Prepare(manager,ui)??throw new IOException("Actual renewed candidate proof/authority preparation refused.");
            Require(ui.Approvals==3&&candidate.Home==home,"Exact fresh renewed candidate approvals differ.");
            newPlanSha=candidate.PlanSha;newAuthoritySha=candidate.AuthoritySha;
            var fresh=ReadGeneratedAuthority(home,installation,release,owned,candidate.PlanPath,candidate.PlanSha,candidate.AuthoritySha,newSelectionSha);
            Require(fresh.Plan.Command.JobId!=oldAuthority.Plan.Command.JobId&&fresh.Plan.Command.Profile==profile&&
                fresh.Plan.Command.SourceReview.Review.Source.Sha256==independentProof.Core.Source.Sha256&&
                fresh.Plan.Command.SourceReview.Review.Source.Observation==independentProof.Core.Source.Observation&&
                fresh.Authority.CatalogInstanceId==oldAuthority.Authority.CatalogInstanceId&&fresh.Authority.GenerationId!=oldAuthority.Authority.GenerationId&&
                fresh.Sha!=oldAuthority.Sha,"Fresh actual renewed per-job authority or read-only proof differs.");
            var challenge=InstalledCatalogCurrency.Challenge(fresh.Authority,fresh.Sha,Utf8.GetBytes(selectedJson),DateTimeOffset.UtcNow);
            var signed=await request(HttpMethod.Post,InstalledCatalogCurrency.Path,challenge,null);
            Require(signed.Code==HttpStatusCode.OK,"Actual fresh renewed signed authority refused.");
            var proof=signed.Body.Deserialize<InstalledCatalogCurrencySignedProof>(ExecutionContract.Json)!;
            InstalledCatalogCurrency.Verify(fresh.Authority,fresh.Sha,challenge,proof,DateTimeOffset.UtcNow);
            freshProofSha=InstalledCatalogCurrency.Digest(proof);
            freshChallengeSha=InstalledCatalogCurrency.Digest(challenge);
            string challengePath=Path.Combine(scratch,"renewed-candidate-signed-challenge.json"),proofPath=Path.Combine(scratch,"renewed-candidate-signed-proof.json");
            WriteNew(challengePath,ExecutionContract.Serialize(challenge));WriteNew(proofPath,ExecutionContract.Serialize(proof));
            Require(Hash(challengePath)==freshChallengeSha&&Hash(proofPath)==freshProofSha,"Retained actual generated challenge/proof bytes differ.");
            string parent=Path.GetDirectoryName(candidate.PlanPath)!;
            Require(!Directory.EnumerateFileSystemEntries(Path.Combine(parent,"invocation","receipt-worker-stage")).Any()&&
                !Directory.EnumerateFileSystemEntries(Path.Combine(parent,"invocation","receipt-worker-state")).Any()&&
                !Directory.Exists(Path.Combine(parent,"controller-state")),"No second candidate queue or encode may start.");
            _=await post("/api/review-connection/revoke",new{});
            Require((await get("/api/review-scan")).GetProperty("connection").GetProperty("state").GetString()=="revoked",
                "Renewed generated access was not durably revoked at end.");
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(20));await worker.WaitForExitAsync(stop.Token);
            Require(worker.ExitCode!=0&&Utf8.GetString(await workerErr).Contains("Read-only connection refused (401)",StringComparison.Ordinal),
                "Revoked renewed worker did not receive actual refusal.");
            _=await workerOut;
        }
        finally{if(!worker.HasExited){worker.Kill(entireProcessTree:true);worker.WaitForExit(5000);}}
        var staged=originalTerminal.GetProperty("candidate").Deserialize<WorkerSource>(ExecutionContract.Json)!;
        string originalParent=Path.GetDirectoryName(originalTerminal.GetProperty("planPath").GetString()!)!;
        Require(VerifyManagedSlot(["--verify-managed-slot",originalParent,originalTerminal.GetProperty("planSha256").GetString()!,"completed"])==0,
            "Original independently witnessed candidate terminal evidence changed after renewal.");
        Require(Hash(Path.Combine(originalParent,"invocation","receipt-worker-stage",staged.RelativePath))==staged.Sha256&&
            Hash(Path.Combine(originalParent,"admin-witness","witness.json"))==originalTerminal.GetProperty("witnessSha256").GetString()&&
            Same(sourceFiles,Files(source))&&Same(oldFiles,Files(oldCredential))&&Same(newFiles,Files(newCredential)),
            "Original source/staged/witness or retained local credentials changed.");
        return JsonSerializer.SerializeToElement(new{passed=true,syntheticOnly=true,actualRenewalWizard=true,newGeneration=newReceipt.Generation,
            previousAccessId=previousProfile.AccessId,newAccessId=newProfile.AccessId,previousRequestSha256=previousReceipt.RequestSha256,
            renewedRequestSha256=newReceipt.ProfileReceipt.RequestSha256,renewalSha256=newReceipt.RenewalSha256,
            oldCredentialUnchanged=true,newCredentialUnchanged=true,oldWorkerBearerRefused=true,oldPlainSelectionCurrentBeforeRescan=true,
            sameCatalogProcess=true,oldAuthorityPreviouslyVerified=true,oldAuthorityUnexpired=true,oldSignedAuthorityRefused=true,oldAuthoritySha256=oldAuthority.Sha,oldChallengeSha256=oldChallengeSha,
            actualRenewedConnect=true,actualRenewedScan=true,oldSelectionSha256=oldSelectionSha,newSelectionSha256=newSelectionSha,
            freshAuthoritySha256=newAuthoritySha,freshSignedProofSha256=freshProofSha,freshChallengeSha256=freshChallengeSha,freshPlanSha256=newPlanSha,
            actualFreshAuthoritySignatureVerified=true,noSecondEncode=true,renewedRevoked=true,originalCandidateUnchanged=true,renewedProjectedPathCharacters,
            production=false,archiveEligible=false,executable=false},ExecutionContract.Json);
    }

    static async Task<JsonElement> QualifyOrdinaryCandidateFromSelection(string manager,string installedHome,string tools,string source,
        string scratch,string selectionPath,string selectionSha,string profile,AvcReviewedPpsSourceProof independentProof,
        Dictionary<string,string> sourceFiles,string ownedContainerId,CancellationToken ct,bool rendered=false)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        // Exercise the same unsupported ordinary wizard staging choice first.
        // The previous real regression used this nested scratch parent; if a
        // hosted checkout is shorter, extend just its invented negative folder.
        string longParent=Path.Combine(scratch,"candidate-staging");
        int maximum=NativeCandidatePathBudget.MaximumStagingParentCharacters;
        if(longParent.Length<=maximum)longParent=Path.Combine(longParent,new string('x',Math.Max(1,maximum-longParent.Length)));
        Require(longParent.Length>maximum&&!Directory.Exists(longParent),"Fresh over-budget generated wizard parent required.");
        Directory.CreateDirectory(longParent);
        var longInteraction=new InventedCandidateInteraction(selectionPath,source,tools,longParent);
        bool longRefused=false;
        try{_=InstalledCandidateWizard.Prepare(manager,longInteraction);}
        catch(NativeCandidatePathBudgetException){longRefused=true;}
        Require(longRefused&&longInteraction.Approvals==1&&!Directory.EnumerateFileSystemEntries(longParent).Any()&&Same(sourceFiles,Files(source)),
            "Over-budget ordinary wizard staging parent must refuse before source proof, plan, claim or media output.");
        // Choose a new, separate supported local staging folder through exactly
        // the normal trusted wizard interaction. No shortening of retained
        // paths, source or credentials, and no long-path policy change.
        string stageParent=Path.Combine(Path.GetDirectoryName(scratch)!,"library-stage-"+Id());
        Require(!Directory.Exists(stageParent)&&!File.Exists(stageParent),"Fresh short generated wizard staging parent required.");
        NativeCandidatePathBudget.ValidateFullTitleStagingParent(stageParent);
        Directory.CreateDirectory(stageParent);
        var interaction=new InventedCandidateInteraction(selectionPath,source,tools,stageParent);
        var approved=InstalledCandidateWizard.Prepare(manager,interaction)
            ??throw new IOException("Exact generated ordinary candidate wizard preparation refused.");
        Require(interaction.Approvals==3&&approved.Home==installedHome,"Exact three generated candidate approvals differed.");
        var plan=ManagedCandidateAppPlanContract.ReadApproved(approved.PlanPath,approved.PlanSha);
        Require(plan.CatalogSelectionSha256==selectionSha&&plan.Command.Profile==profile&&
            plan.Command.SourceReview.Review.Source.Sha256==independentProof.Core.Source.Sha256&&
            plan.Command.SourceReview.Review.Source.Observation==independentProof.Core.Source.Observation&&
            plan.Command.DtsDurationPolicy is null&&plan.Command.SourceReview.EditorialClockPolicy is null,
            "Actual ordinary catalog-bound plan differs from exact generated selected source.");
        string parent=Path.GetDirectoryName(approved.PlanPath)!;
        string stage=Path.Combine(parent,"invocation","receipt-worker-stage");
        string workerState=Path.Combine(parent,"invocation","receipt-worker-state");
        Require(Directory.EnumerateFileSystemEntries(stage).Count()==0&&Directory.EnumerateFileSystemEntries(workerState).Count()==0,
            "Actual candidate wizard may not encode or create staging state.");
        var start=new ProcessStartInfo(manager){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in new[]{"candidate-open",approved.Home,approved.PlanPath,approved.PlanSha,
            approved.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),approved.AuthoritySha,"ordinary"})start.ArgumentList.Add(arg);
        using var child=Process.Start(start)??throw new IOException("Exact retained Manager ordinary candidate-open unavailable.");
        var outTask=ReviewBounded(child.StandardOutput.BaseStream,16384,ct);
        var errTask=ReviewBounded(child.StandardError.BaseStream,16384,ct);
        using var client=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false})
            {BaseAddress=new Uri($"http://127.0.0.1:{approved.Port}"),Timeout=TimeSpan.FromSeconds(10)};
        async Task<(HttpStatusCode Code,JsonElement Body)> Http(HttpMethod method,string path,object? body=null,string? token=null,CancellationToken? requestToken=null)
        {
            using var request=new HttpRequestMessage(method,path);
            if(body is not null){request.Content=new StringContent(ExecutionContract.Serialize(body),Utf8);
                request.Content.Headers.ContentType=new MediaTypeHeaderValue("application/json");}
            if(token is not null)request.Headers.TryAddWithoutValidation("X-Qualification-Control",token);
            var requestCancellation=requestToken??ct;
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,requestCancellation);
            using var stream=await response.Content.ReadAsStreamAsync(requestCancellation);var raw=await ReviewBounded(stream,2*1024*1024,requestCancellation);
            JsonElement j=default;if(raw.Length>0)
            {try{using var doc=JsonDocument.Parse(raw);j=doc.RootElement.Clone();}catch(JsonException)when(!response.IsSuccessStatusCode){}}
            return(response.StatusCode,j);
        }
        var observed=new List<object>(); JsonElement renderedStart=default,renderedTerminal=default;
        object? failureObservation=null;bool failed=false;
        try
        {
            JsonElement view=default;var readyDeadline=Stopwatch.StartNew();
            while(readyDeadline.Elapsed<TimeSpan.FromSeconds(45))
            {
                Require(!child.HasExited,"Actual retained Manager stopped before ordinary candidate admission.");
                try{var response=await Http(HttpMethod.Get,"/api/native-candidates");
                    if(response.Code==HttpStatusCode.OK){view=response.Body;break;}}
                catch(HttpRequestException){}
                await Task.Delay(200,ct);
            }
            Require(view.ValueKind==JsonValueKind.Object&&view.GetProperty("mode").GetString()=="managed-native"&&
                view.GetProperty("approvedPlanSha256").GetString()==approved.PlanSha&&view.GetProperty("catalogSelectionSha256").GetString()==selectionSha&&
                view.GetProperty("catalogAuthoritySha256").GetString()==approved.AuthoritySha&&view.GetProperty("jobs").GetArrayLength()==1,
                "Exact ordinary authenticated candidate admission unavailable.");
            var job=view.GetProperty("jobs")[0];var snapshot=job.GetProperty("snapshot");
            string jobId=job.GetProperty("jobId").GetString()!,token=view.GetProperty("controlToken").GetString()!;
            string apiQueueInstance=view.GetProperty("queueInstanceId").GetString()!;
            long revision=snapshot.GetProperty("state").GetProperty("revision").GetInt64();
            Require(jobId==plan.Command.JobId&&snapshot.GetProperty("state").GetProperty("status").GetString()=="queued"&&
                (await Http(HttpMethod.Get,"/api/catalog")).Code==HttpStatusCode.NotFound,"Dedicated workspace is not exact isolated candidate.");
            string route=$"/api/native-candidates/{jobId}/start";
            var body=new{expectedRevision=revision,commandSha256=plan.CommandSha256};
            Require((await Http(HttpMethod.Post,route,body)).Code==HttpStatusCode.Forbidden,"Missing control token accepted.");
            Require((await Http(HttpMethod.Post,route,new{expectedRevision=revision,commandSha256=new string('e',64)},token)).Code==HttpStatusCode.Conflict,
                "Wrong exact candidate command accepted.");
            await RequireStableGeneratedCatalogClock(ownedContainerId,scratch,"before-claim",ct);
            if(rendered)
            {
                renderedStart=await RenderedBrowser(scratch,"start",approved.Port,new{jobId,planSha=approved.PlanSha,commandSha=plan.CommandSha256,selectionSha,revision},ct);
                Require(renderedStart.GetProperty("accepted").GetBoolean()&&renderedStart.GetProperty("mutationCount").GetInt32()==1,
                    "Exact rendered ordinary Start refused.");
            }
            else Require((await Http(HttpMethod.Post,route,body,token)).Code==HttpStatusCode.Accepted,"Actual ordinary signed preclaim Start refused.");
            Require((await Http(HttpMethod.Post,route,body,token)).Code==HttpStatusCode.Conflict,"Duplicate Start accepted.");
            string status="running";var completionDeadline=Stopwatch.StartNew();
            while(completionDeadline.Elapsed<TimeSpan.FromMinutes(8))
            {
                Require(!child.HasExited,"Actual retained Manager stopped during bounded generated native candidate.");
                var current=await Http(HttpMethod.Get,"/api/native-candidates");Require(current.Code==HttpStatusCode.OK,"Ordinary candidate state unavailable.");
                snapshot=current.Body.GetProperty("jobs")[0].GetProperty("snapshot");
                failureObservation=ReviewFailureView(current.Body,snapshot);
                status=snapshot.GetProperty("state").GetProperty("status").GetString()!;
                if(observed.Count<2048&&snapshot.TryGetProperty("progress",out var progress)&&progress.ValueKind==JsonValueKind.Object)
                    observed.Add(new{status,progress=progress.Clone()});
                if(status=="candidate-completed")break;
                Require(status is "running" or "queued","Actual ordinary candidate failed closed.");
                await Task.Delay(200,ct);
            }
            Require(status=="candidate-completed","Actual generated ordinary candidate completion deadline.");
            var terminal=snapshot.GetProperty("completedCandidate");
            var staged=terminal.GetProperty("candidate").Deserialize<WorkerSource>(ExecutionContract.Json)!;
            Require(!terminal.GetProperty("archiveEligible").GetBoolean()&&!terminal.GetProperty("executable").GetBoolean()&&
                snapshot.GetProperty("progress").GetProperty("phase").GetString()=="candidate-ready"&&
                snapshot.GetProperty("progress").GetProperty("completedMilestones").GetInt32()==11&&
                snapshot.GetProperty("receiptVerification").GetProperty("phase").GetString()=="receipt-hash-after"&&
                staged.RootId=="stage"&&staged.RelativePath==ReviewedPpsCandidateContract.Destination(plan.Command)&&
                Hash(Path.Combine(stage,staged.RelativePath))==staged.Sha256&&Same(sourceFiles,Files(source)),
                "Actual ordinary signed terminal/staging evidence differs or source changed.");
            string receiptSha=terminal.GetProperty("signedReceiptSha256").GetString()!;ExecutionContract.Hash(receiptSha);
            if(rendered)
            {
                renderedTerminal=await RenderedBrowser(scratch,"candidate-terminal",approved.Port,new{receiptSha,candidateSha=staged.Sha256},ct);
                Require(renderedTerminal.GetProperty("mutationCount").GetInt32()==0,"Rendered terminal was not read-only.");
            }
            child.StandardInput.WriteLine("stop");child.StandardInput.Flush();child.StandardInput.Close();
            using(var stop=new CancellationTokenSource(TimeSpan.FromSeconds(65)))await child.WaitForExitAsync(stop.Token);
            Require(child.ExitCode==0,"Actual retained Manager could not stop cleanly.");
            string outText=Utf8.GetString(await outTask),errText=Utf8.GetString(await errTask);
            Require(outText.Contains("Candidate workspace ready",StringComparison.Ordinal)&&
                outText.Contains("Candidate workspace closed",StringComparison.Ordinal)&&string.IsNullOrWhiteSpace(errText),
                "Actual contained Manager readiness/shutdown logs differ.");
            Require(VerifyManagedSlot(["--verify-managed-slot",parent,approved.PlanSha,"completed"])==0,
                "Exact independently witnessed terminal slot/receipt was not released.");
            string witnessFile=Path.Combine(parent,"admin-witness","witness.json");
            using var witness=JsonDocument.Parse(File.ReadAllBytes(witnessFile));
            string instance=witness.RootElement.GetProperty("instanceId").GetString()!;
            Require(apiQueueInstance==instance,"Actual workspace staging review queue instance differs from stopped witness.");
            var stagingReview=new CatalogStagingReview(1,instance,plan.Command.JobId,plan.CommandSha256,receiptSha,approved.PlanSha,selectionSha);
            CatalogStagingReviewContract.Validate(stagingReview);
            if(rendered)Require(Text(renderedTerminal,"stagingReviewSha256")==Digest(stagingReview)&&
                Hash(Path.Combine(scratch,"rendered-staging-review.json"))==Digest(stagingReview),
                "Actual browser staging review differs from independently stopped signed witness.");
            Require(Directory.EnumerateFiles(stage).Count()==1&&!File.Exists(Path.Combine(stage,staged.RelativePath+".partial"))&&
                Hash(Path.Combine(stage,staged.RelativePath))==staged.Sha256&&Same(sourceFiles,Files(source)),"Retained exact ordinary candidate changed after shutdown.");
            return JsonSerializer.SerializeToElement(new{
                passed=true,ordinary=true,planPath=approved.PlanPath,planSha256=approved.PlanSha,catalogAuthoritySha256=approved.AuthoritySha,
                queueInstanceId=instance,witnessSha256=Hash(witnessFile),terminalReceiptSha256=receiptSha,candidate=staged,
                stagingReview,stagingReviewSha256=Digest(stagingReview),
                profile,actualProgress=observed,renderedStart=rendered?renderedStart:(JsonElement?)null,renderedTerminal=rendered?renderedTerminal:(JsonElement?)null,cleanContainedStop=true,sourceUnchanged=true,longPathRefusedBeforeProof=true,
                maximumStagingParentCharacters=maximum,projectedLongPathCharacters=NativeCandidatePathBudget.LongestFullTitlePathCharacters(longParent),
                projectedSupportedPathCharacters=NativeCandidatePathBudget.LongestFullTitlePathCharacters(stageParent),archiveEligible=false,executable=false},ExecutionContract.Json);
        }
        catch
        {
            failed=true;
            // Read-only final diagnostics: status can become review-required
            // before the native child diagnostics are finalized. A bounded
            // independent wait must not change the original failure.
            try
            {
                using var diagnosticDeadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
                while(!child.HasExited)
                {
                    var latest=await Http(HttpMethod.Get,"/api/native-candidates",requestToken:diagnosticDeadline.Token);
                    if(latest.Code!=HttpStatusCode.OK)break;
                    var latestSnapshot=latest.Body.GetProperty("jobs")[0].GetProperty("snapshot");
                    failureObservation=ReviewFailureView(latest.Body,latestSnapshot);
                    // launchPending is already cleared when the native claim
                    // starts; wait only on a failed reviewed claim for the
                    // finalized child diagnostics, never extend a live run.
                    if(ReviewAllowed(ReviewField(latestSnapshot,"state"),"status","review-required")==null||
                        (ReviewBoolean(latest.Body,"launchPending")==false&&ReviewField(latest.Body,"childDiagnostics").ValueKind==JsonValueKind.Object))break;
                    await Task.Delay(200,diagnosticDeadline.Token);
                }
            }
            catch {/* diagnostic capture cannot change qualification outcome */}
            throw;
        }
        finally
        {
            try
            {
                if(!child.HasExited)
                {
                    try{child.StandardInput.Close();}catch{}
                    if(!child.WaitForExit(65000)){child.Kill(entireProcessTree:true);child.WaitForExit(5000);}
                }
            }
            finally
            {
                if(failed)
                {
                    try
                    {
                        string intended=Path.Combine(workerState,ReviewedPpsCandidateContract.JournalPrefix+plan.Command.JobId+".candidate-intent.json");
                        string temporary=intended+".journal.partial";
                        string partial=Path.Combine(stage,ReviewedPpsCandidateContract.Destination(plan.Command)+".partial");
                        bool? sourceUnchanged=null;
                        try{sourceUnchanged=Same(sourceFiles,Files(source));}catch{/* still retain bounded diagnostic evidence */}
                        WriteNew(Path.Combine(scratch,"ordinary-candidate-failure.json"),ExecutionContract.Serialize(new {
                            passed=false,syntheticOnly=true,sourceCommit=QualificationProvenance.Commit,tree=QualificationProvenance.Tree,
                            observation=failureObservation,managerExitCode=child.HasExited?child.ExitCode:(int?)null,
                            managerStderr=await ReviewManagerOutput(errTask),managerStdout=await ReviewManagerOutput(outTask),
                            intentPathLength=intended.Length,temporaryIntentPathLength=temporary.Length,partialPathLength=partial.Length,
                            intentExists=File.Exists(intended),temporaryIntentExists=File.Exists(temporary),partialExists=File.Exists(partial),
                            sourceUnchanged,automaticRetry=false
                        }));
                    }
                    catch {/* never report success or hide the original refusal */}
                }
            }
        }
    }
}
