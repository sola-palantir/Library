using Library.Api;
using Library.Execution;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Library.Tests;

public sealed class RecoveryWorkspaceHostTests
{
    const string Id="11111111111111111111111111111111";
    [Fact]
    public async Task SupervisedConfigurationDoesNotReadInjectedSettingsOrEnvironmentProviders()
    {
        var env=new Dictionary<string,string>{
            ["ASPNETCORE_ENVIRONMENT"]="CandidateRecovery",["Library__CandidateQueueFixture"]="true",
            ["Library__CandidateRecoveryScope"]="true",["Library__ExecutionBackend"]="windows-worker",
            ["Library__DataPath"]="/invented/catalog",["Library__CandidateManagedPlanPath"]="/invented/managed-recovery-plan.json",
            ["Library__CandidateManagedPlanSha256"]=new string('a',64),
            ["LIBRARY_CONFIG"]="/invented/external-config.json",["Library__CandidateFullTitleScope"]="true",
            ["Library__Roots__0__Path"]="/invented/live",["Library__FfmpegPath"]="/invented/tool",
            ["Kestrel__Endpoints__Unapproved__Url"]="http://0.0.0.0:9999",["ASPNETCORE_URLS"]="http://0.0.0.0:9999"
        };
        await using var builder=RecoveryWorkspaceHost.CreateSupervisedBuilder("http://127.0.0.1:5080",key=>env.GetValueOrDefault(key)).Build();
        var config=builder.Configuration;
        Assert.Equal("CandidateRecovery",builder.Environment.EnvironmentName);
        Assert.Equal("http://127.0.0.1:5080",config["urls"]);
        Assert.Equal("/invented/catalog",config["Library:DataPath"]);
        Assert.Null(config["LIBRARY_CONFIG"]);
        Assert.Null(config["Library:CandidateFullTitleScope"]);
        Assert.Null(config["Library:Roots:0:Path"]);
        Assert.Null(config["Library:FfmpegPath"]);
        Assert.Null(config["Kestrel:Endpoints:Unapproved:Url"]);
        Assert.Null(config["ASPNETCORE_URLS"]);
        Assert.Throws<InvalidOperationException>(()=>RecoveryWorkspaceHost.CreateSupervisedBuilder("http://0.0.0.0:5080",key=>env.GetValueOrDefault(key)));
        env["ASPNETCORE_ENVIRONMENT"]="Production";
        Assert.Throws<InvalidOperationException>(()=>RecoveryWorkspaceHost.CreateSupervisedBuilder("http://127.0.0.1:5080",key=>env.GetValueOrDefault(key)));
    }

    static int FreePort()
    {
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        try{return ((IPEndPoint)listener.LocalEndpoint).Port;}finally{listener.Stop();}
    }
    static Dictionary<string,string> Env(string parent,string plan,string sha)=>new(){
        ["ASPNETCORE_ENVIRONMENT"]="CandidateRecovery",["Library__CandidateQueueFixture"]="true",
        ["Library__CandidateRecoveryScope"]="true",["Library__ExecutionBackend"]="windows-worker",
        ["Library__DataPath"]=Path.Combine(parent,"catalog"),["Library__CandidateManagedPlanPath"]=plan,["Library__CandidateManagedPlanSha256"]=sha};
    [Fact]
    public async Task EmptyBuilderActuallyStartsEndpointRoutingAndKestrel()
    {
        // Runs cross-platform: building the service provider alone didn't
        // expose the missing endpoint routing registration on Windows.
        int port=FreePort();string parent=Path.Combine(Path.GetTempPath(),"invented-no-catalog");
        var env=Env(parent,Path.Combine(parent,"invented-plan.json"),new string('a',64));
        var builder=RecoveryWorkspaceHost.CreateSupervisedBuilder($"http://127.0.0.1:{port}",key=>env.GetValueOrDefault(key));
        builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,port));
        await using var app=builder.Build();
        app.MapGet("/api/health",()=>new{status="ok"});app.MapFallbackToFile("index.html");
        await app.StartAsync();
        try
        {
            using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri($"http://127.0.0.1:{port}"),Timeout=TimeSpan.FromSeconds(5)};
            Assert.Equal(HttpStatusCode.OK,(await http.GetAsync("/api/health")).StatusCode);
        }
        finally{await app.StopAsync();}
    }
    sealed class InventedAdmission:IDisposable
    {
        public string Root {get;}=Path.Combine(Path.GetTempPath(),"library-supervised-host-test-"+Guid.NewGuid().ToString("N"));
        public string Parent {get;}
        public string Plan {get;}
        public string PlanSha {get;}
        public string Job {get;}
        public string CommandSha {get;}
        static string D<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
        static string Hash(string path)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        public InventedAdmission()
        {
            // Same structural, deliberately nonmedia/invalid proof scope as
            // the disposable native refusal fixture. No executable workers:
            // even the named apphosts are test sentinel text files.
            string Dir(string name)=>Directory.CreateDirectory(Path.Combine(Root,name)).FullName;
            string FileIn(string dir,string name,string value){string file=Path.Combine(dir,name);File.WriteAllText(file,value,new UTF8Encoding(false));return file;}
            Parent=Dir(ManagedRecoveryPlanContract.ParentPrefix+Guid.NewGuid().ToString("N"));
            string sourceRoot=Dir("source"),stage=Dir("stage"),state=Dir("state"),tools=Dir("tools"),historic=Dir("history");
            string source=FileIn(sourceRoot,"invented.mkv","Invented refusal source sentinel.");
            var src=new WorkerSource("source","invented.mkv",new(new FileInfo(source).Length,File.GetLastWriteTimeUtc(source).Ticks,"invented-source"),Hash(source));
            var proof=new{algorithm=ReviewedPpsCandidateContract.SourceAlgorithm,core=new{source=src},executable=false,archiveEligible=false};
            Job=Guid.NewGuid().ToString("N");
            var command=new ReviewedPpsCandidateCommand(new(new(src,1,1,["eng"],[new(1,"eng","main")],true),ReviewedPpsCandidateContract.SourceAlgorithm),D(proof),Job,"stage",ReviewedPpsCandidateContract.Gpu,true,ReviewedPpsCandidateContract.DtsDurationPolicy);
            CommandSha=D(command);
            string partialName=ReviewedPpsCandidateContract.Destination(command)+".partial",partialFile=FileIn(stage,partialName,"Invented refusal partial sentinel.");
            var partial=new WorkerSource("stage",partialName,new(new FileInfo(partialFile).Length,File.GetLastWriteTimeUtc(partialFile).Ticks,"invented-partial"),Hash(partialFile));
            var config=new{stateRoot=state,roots=new[]{new{id="source",path=sourceRoot,role="source"},new{id="stage",path=stage,role="staging"}}};
            string old=FileIn(historic,"old.json",ExecutionContract.Serialize(new{configuration=config,command,toolsRoot=tools}));
            string commit=new('b',40),tree=new('c',40),oldSha=Hash(old);
            var oldInvocation=D(new{algorithm="reviewed-pps-local-full-title-invocation-v1",sourceCommit=commit,tree,invocationPath=old,invocationBytesSha256=oldSha,commandSha256=CommandSha});
            var historical=new{algorithm=ManagedRecoveryPlanContract.HistoricalAlgorithm,historicalInvocationPath=old,historicalInstallationCommit=commit,historicalInstallationTree=tree,historicalInvocationBytesSha256=oldSha,historicalInvocationSha256=oldInvocation,historicalCommandSha256=CommandSha,intentSha256=CommandSha,historicalCommand=command,candidate=partial,sourceProofSha256=D(proof)};
            var prior=new{algorithm=ManagedRecoveryPlanContract.HistoricalAlgorithm,reviewSha256=D(historical),review=historical,historicalInvocationSha256=oldInvocation,historicalCommandSha256=CommandSha,intentSha256=CommandSha,source=src,candidate=partial,sourceProofSha256=D(proof),sourceProof=proof,outputProof=new{invented="intentionally invalid"},dtsNormalizationSha256=new string('a',64),fullDecodePerformed=true,terminalReceiptEligible=false,executable=false,archiveEligible=false};
            var review=new{algorithm=ManagedRecoveryPlanContract.Algorithm,recoveryReview=historical,approvedRecoveryEvidenceSha256=D(prior),confirmStagingOnly=true};
            string inv=FileIn(Parent,ManagedRecoveryPlanContract.InvocationName,ExecutionContract.Serialize(new{configuration=config,review,recovery=prior,toolsRoot=tools}));
            string manager=FileIn(Dir("package/manager"),"Library.Manager.exe","Non-executable test sentinel.");
            string companion=FileIn(Dir("package/companion"),"Library.Companion.exe","Non-executable test sentinel.");
            var now=DateTimeOffset.UtcNow;var plan=new ManagedRecoveryPlan(1,commit,tree,inv,Hash(inv),D(review),D(prior),command,CommandSha,partial,manager,Hash(manager),companion,Hash(companion),now,now.AddMinutes(5),false);
            Plan=FileIn(Parent,ManagedRecoveryPlanContract.PlanName,ExecutionContract.Serialize(plan));PlanSha=Hash(Plan);
            _=ManagedRecoveryPlanContract.ReadApproved(Plan,PlanSha);
        }
        public void Dispose()=>Directory.Delete(Root,true);
    }
    [Fact]
    public async Task WindowsExactSupervisedHostAdmitsRefusesAndStopsWithoutCatalog()
    {
        if(!OperatingSystem.IsWindows())return;
        using var fixture=new InventedAdmission();int port=FreePort();
        var env=Env(fixture.Parent,fixture.Plan,fixture.PlanSha);
        var builder=RecoveryWorkspaceHost.CreateSupervisedBuilder($"http://127.0.0.1:{port}",key=>env.GetValueOrDefault(key));
        var options=builder.Configuration.GetSection("Library").Get<LibraryOptions>()!;ExecutionMode.Validate(options);
        Assert.Equal(port,CandidateQueueFixture.ExplicitLoopbackPort(options,builder.Configuration));
        builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,port));
        var accepted=CandidateQueueFixture.CreateIfRequested(options,builder.Environment.EnvironmentName)!;Assert.True(accepted.IsRecovery);
        var input=new Pipe();
        var run=RecoveryWorkspaceHost.RunAsync(builder,accepted,true,()=>input.Reader.AsStream());
        using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri($"http://127.0.0.1:{port}"),Timeout=TimeSpan.FromSeconds(3)};
        try
        {
            JsonDocument? view=null;
            for(int i=0;i<80;i++)
            {
                if(run.IsCompleted)await run;
                try{using var response=await http.GetAsync("/api/native-candidates");if(response.IsSuccessStatusCode){view=JsonDocument.Parse(await response.Content.ReadAsStringAsync());break;}}
                catch(HttpRequestException){}
                await Task.Delay(125);
            }
            Assert.NotNull(view);using(view)
            {
                var json=view.RootElement;Assert.Equal("managed-recovery",json.GetProperty("mode").GetString());
                Assert.Equal("queued",json.GetProperty("recovery").GetProperty("status").GetString());
                Assert.Equal(fixture.PlanSha,json.GetProperty("recovery").GetProperty("recoveryPlanSha256").GetString());
                using var execution=JsonDocument.Parse(await http.GetStringAsync("/api/execution"));
                Assert.Equal("recovery",execution.RootElement.GetProperty("workspaceMode").GetString());
                foreach(string route in new[]{"/api/catalog","/api/settings","/api/jobs","/api/deployment/readiness"})
                    Assert.Equal(HttpStatusCode.NotFound,(await http.GetAsync(route)).StatusCode);
                string recover=$"/api/native-candidates/{fixture.Job}/recover";
                StringContent Body(string sha){var content=new StringContent(ExecutionContract.Serialize(new{expectedRevision=0,commandSha256=fixture.CommandSha,recoveryPlanSha256=sha}));content.Headers.ContentType=new MediaTypeHeaderValue("application/json");return content;}
                Assert.Equal(HttpStatusCode.Forbidden,(await http.PostAsync(recover,Body(fixture.PlanSha))).StatusCode);
                http.DefaultRequestHeaders.Add("X-Qualification-Control",json.GetProperty("controlToken").GetString());
                Assert.Equal(HttpStatusCode.Conflict,(await http.PostAsync(recover,Body(new string('f',64)))).StatusCode);
                // The refusal must not consume the attempt or create a claim.
                Assert.Single(Directory.GetFiles(Path.Combine(fixture.Parent,ManagedRecoveryAppSession.StateDirectory),"*.json"));
                using(var unchanged=JsonDocument.Parse(await http.GetStringAsync("/api/native-candidates")))
                {
                    Assert.Equal("queued",unchanged.RootElement.GetProperty("recovery").GetProperty("status").GetString());
                    Assert.Equal(0,unchanged.RootElement.GetProperty("recovery").GetProperty("revision").GetInt64());
                }
                // Exact valid control now consumes a real durable attempt.
                // The pinned manager is intentionally non-executable, so the
                // launch must fail closed rather than create a candidate.
                Assert.Equal(HttpStatusCode.Accepted,(await http.PostAsync(recover,Body(fixture.PlanSha))).StatusCode);
                bool refused=false;
                for(int i=0;i<80;i++)
                {
                    using var result=JsonDocument.Parse(await http.GetStringAsync("/api/native-candidates"));
                    var recovery=result.RootElement.GetProperty("recovery");
                    if(recovery.GetProperty("status").GetString()=="review-required")
                    {
                        Assert.False(recovery.GetProperty("launchAllowed").GetBoolean());
                        Assert.False(recovery.GetProperty("archiveEligible").GetBoolean());
                        Assert.Equal(JsonValueKind.Null,recovery.GetProperty("completedCandidate").ValueKind);
                        refused=true;break;
                    }
                    await Task.Delay(125);
                }
                Assert.True(refused,"Exact invented attempt must fail closed.");
                Assert.Equal(HttpStatusCode.Conflict,(await http.PostAsync(recover,Body(fixture.PlanSha))).StatusCode);
            }
        }
        finally
        {
            try{if(!run.IsCompleted)await input.Writer.WriteAsync("stop\n"u8.ToArray());}
            finally
            {
                await input.Writer.CompleteAsync();
                try{await run.WaitAsync(TimeSpan.FromSeconds(20));}finally{accepted.Stop();}
            }
        }
        Assert.False(Directory.Exists(Path.Combine(fixture.Parent,"catalog")));
        var rows=Directory.GetFiles(Path.Combine(fixture.Parent,ManagedRecoveryAppSession.StateDirectory),"*.json").Order(StringComparer.Ordinal);
        var kinds=rows.Select(path=>{using var row=JsonDocument.Parse(File.ReadAllText(path));return row.RootElement.GetProperty("kind").GetString();}).ToArray();
        Assert.Equal(new[]{"admitted","claimed","review-required"},kinds);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(fixture.Root,"state")));
        Assert.Single(Directory.GetFileSystemEntries(Path.Combine(fixture.Root,"stage")));
    }

    [Theory]
    [InlineData("GET","/")]
    [InlineData("GET","/index.html")]
    [InlineData("GET","/assets/index-aB1_2.js")]
    [InlineData("HEAD","/assets/index-c3.css")]
    [InlineData("GET","/api/health")]
    [InlineData("GET","/api/execution")]
    [InlineData("GET","/api/native-candidates")]
    [InlineData("POST","/api/native-candidates/"+Id+"/recover")]
    [InlineData("POST","/api/native-candidates/"+Id+"/control")]
    public void RecoveryAllowsOnlyItsExactScope(string method,string path)
        =>Assert.True(RecoveryWorkspaceHost.Allows(method,path));

    [Theory]
    [InlineData("GET","/api/settings")]
    [InlineData("GET","/api/catalog")]
    [InlineData("GET","/api/integrations")]
    [InlineData("GET","/api/updates")]
    [InlineData("GET","/api/discs")]
    [InlineData("GET","/api/jobs")]
    [InlineData("GET","/api/backup")]
    [InlineData("POST","/api/deployment")]
    [InlineData("POST","/api/settings")]
    [InlineData("POST","/api/native-candidates/"+Id+"/start")]
    [InlineData("GET","/api/native-candidates/"+Id+"/recover")]
    [InlineData("GET","/assets/../appsettings.json")]
    [InlineData("GET","/assets/nested/script.js")]
    [InlineData("GET","/assets/")]
    [InlineData("GET","/API/execution")]
    [InlineData("POST","/api/native-candidates/unknown/recover")]
    [InlineData("POST","/api/native-candidates/"+Id+"/control/")]
    [InlineData("DELETE","/api/native-candidates")]
    public void RecoveryRefusesCatalogLiveControlsAndUnknownResources(string method,string path)
        =>Assert.False(RecoveryWorkspaceHost.Allows(method,path));

    [Theory]
    [InlineData("")]
    [InlineData("stop\n")]
    [InlineData("stop\r\n")]
    [InlineData("invalid")]
    [InlineData("toolong\n")]
    public async Task SupervisorEofStopOrMalformedBoundedInputStopsConservatively(string input)
    {
        using var stream=new MemoryStream(System.Text.Encoding.ASCII.GetBytes(input));
        int stops=0;
        await RecoveryWorkspaceHost.WaitForSupervisorAsync(stream,()=>stops++,CancellationToken.None);
        Assert.Equal(1,stops);
        Assert.InRange(stream.Position,0,6);
    }
}
