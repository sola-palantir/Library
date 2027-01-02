using Library.Api;
using Library.Execution;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Library.Tests;

public sealed class CandidateWorkspaceHostTests
{
    const string Id="11111111111111111111111111111111";
    static Dictionary<string,string> Env(string parent,string plan,string sha,int catalogPort)=>new(){
        ["ASPNETCORE_ENVIRONMENT"]="CandidateFullTitle",["Library__CandidateQueueFixture"]="true",
        ["Library__CandidateFullTitleScope"]="true",["Library__ExecutionBackend"]="windows-worker",
        ["Library__DataPath"]=Path.Combine(parent,"catalog"),["Library__CandidateManagedPlanPath"]=plan,
        ["Library__CandidateManagedPlanSha256"]=sha,[CatalogCandidateCurrency.PortEnvironment]=catalogPort.ToString(System.Globalization.CultureInfo.InvariantCulture)};
    static int FreePort()
    {
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        try{return ((IPEndPoint)listener.LocalEndpoint).Port;}finally{listener.Stop();}
    }

    [Fact]
    public async Task SupervisedStrictBuilderStartsRealRoutingAndIgnoresAmbientCatalogOrEndpointConfig()
    {
        int port=FreePort();
        string parent=Path.Combine(Path.GetTempPath(),"invented-no-candidate-state-"+Guid.NewGuid().ToString("N"));
        var env=Env(parent,Path.Combine(parent,"managed-candidate-plan.json"),new string('a',64),port==5192?5193:5192);
        env["Library__Roots__0__Path"]="invented-live";
        env["LIBRARY_CONFIG"]="invented-config.json";
        env["Kestrel__Endpoints__Other__Url"]="http://0.0.0.0:9999";
        env["ASPNETCORE_URLS"]="http://0.0.0.0:9999";
        string url=$"http://127.0.0.1:{port}";
        var builder=RecoveryWorkspaceHost.CreateSupervisedBuilder(url,key=>env.GetValueOrDefault(key),fullTitle:true);
        Assert.Equal("CandidateFullTitle",builder.Environment.EnvironmentName);
        Assert.Equal("true",builder.Configuration["Library:CandidateFullTitleScope"]);
        Assert.Equal(env[CatalogCandidateCurrency.PortEnvironment],builder.Configuration[CatalogCandidateCurrency.PortConfiguration]);
        Assert.Null(builder.Configuration["Library:CandidateRecoveryScope"]);
        Assert.Null(builder.Configuration["Library:Roots:0:Path"]);
        Assert.Null(builder.Configuration["LIBRARY_CONFIG"]);
        Assert.Null(builder.Configuration["Kestrel:Endpoints:Other:Url"]);
        Assert.Null(builder.Configuration["ASPNETCORE_URLS"]);
        builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,port));
        await using var app=builder.Build();
        app.MapGet("/api/health",()=>new{status="ok"});app.MapFallbackToFile("index.html");
        await app.StartAsync();
        try
        {
            using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri(url),Timeout=TimeSpan.FromSeconds(5)};
            Assert.Equal(HttpStatusCode.OK,(await http.GetAsync("/api/health")).StatusCode);
        }
        finally{await app.StopAsync();}
        Assert.False(Directory.Exists(parent));
        Assert.Throws<InvalidOperationException>(()=>RecoveryWorkspaceHost.CreateSupervisedBuilder("http://0.0.0.0:5192",key=>env.GetValueOrDefault(key),true));
        env["Library__CandidateRecoveryScope"]="true";
        Assert.Throws<InvalidOperationException>(()=>RecoveryWorkspaceHost.CreateSupervisedBuilder(url,key=>env.GetValueOrDefault(key),true));
        env.Remove("Library__CandidateRecoveryScope");env["ASPNETCORE_ENVIRONMENT"]="CandidateQualification";
        Assert.Throws<InvalidOperationException>(()=>RecoveryWorkspaceHost.CreateSupervisedBuilder(url,key=>env.GetValueOrDefault(key),true));
    }

    [Theory]
    [InlineData("GET","/",true)]
    [InlineData("GET","/index.html",true)]
    [InlineData("GET","/assets/index-c3.css",true)]
    [InlineData("GET","/api/health",true)]
    [InlineData("GET","/api/execution",true)]
    [InlineData("GET","/api/native-candidates",true)]
    [InlineData("POST","/api/native-candidates/"+Id+"/start",true)]
    [InlineData("POST","/api/native-candidates/"+Id+"/control",true)]
    [InlineData("POST","/api/native-candidates/"+Id+"/recover",false)]
    [InlineData("GET","/api/jobs",false)]
    [InlineData("GET","/api/catalog",false)]
    [InlineData("POST","/api/media/candidate-selection/verify",false)]
    [InlineData("GET","/api/settings",false)]
    [InlineData("GET","/api/deployment/readiness",false)]
    [InlineData("POST","/api/deployment/quiesce",false)]
    [InlineData("GET","/assets/../appsettings.json",false)]
    public void StrictCandidateHostAllowsOnlyExactStartControlAndReadRoutes(string method,string path,bool expected)
        =>Assert.Equal(expected,RecoveryWorkspaceHost.Allows(method,path,fullTitle:true));

    [Fact]
    public async Task WindowsActualAdmittedStrictCandidateHostRefusesSentinelWorkerAndNeverCreatesCatalog()
    {
        if(!OperatingSystem.IsWindows())return;
        using var fixture=new ManagedCandidateAppPlanTests.FullTitleScratch(catalogLeaf:true);
        // The fixture is invented structural proof + nonexecutable text
        // apphosts, not a successful native result or source-media fixture.
        var now=DateTimeOffset.UtcNow;
        var selection=CatalogCurrencyTests.SelectionFor(fixture.Plan.Command,fixture.SourceRoot);
        var approved=CatalogCandidateSelectionContract.Preview(selection);
        File.WriteAllBytes(Path.Combine(fixture.Invocation,ManagedCandidateAppPlanContract.CatalogSelectionName),Encoding.UTF8.GetBytes(approved.SelectionJson));
        var plan=fixture.Plan with{ApprovedFromUtc=now.AddMinutes(-1),ApprovedUntilUtc=now.AddMinutes(5),CatalogSelectionSha256=approved.SelectionSha256};
        await using var catalog=await CatalogCurrencyTests.LoopbackCatalog.OpenAsync(approved);
        string sha=fixture.Write(plan);
        int port=FreePort();string url=$"http://127.0.0.1:{port}";
        var env=Env(fixture.Parent,fixture.Pathname,sha,catalog.Port);
        var builder=RecoveryWorkspaceHost.CreateSupervisedBuilder(url,key=>env.GetValueOrDefault(key),true);
        builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,port));
        var options=builder.Configuration.GetSection("Library").Get<LibraryOptions>()!;
        var accepted=CandidateQueueFixture.CreateIfRequested(options,builder.Environment.EnvironmentName,catalog.Port)!;
        Assert.True(accepted.IsManagedFullTitle);Assert.False(accepted.IsRecovery);
        var input=new Pipe();
        Task run=RecoveryWorkspaceHost.RunAsync(builder,accepted,true,()=>input.Reader.AsStream(),fullTitle:true);
        try
        {
            using var http=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri(url),Timeout=TimeSpan.FromSeconds(5)};
            JsonDocument? view=null;
            for(int i=0;i<80;i++)
            {
                if(run.IsFaulted)await run;
                try{view=JsonDocument.Parse(await http.GetStringAsync("/api/native-candidates"));break;}catch(HttpRequestException){await Task.Delay(100);}
            }
            Assert.NotNull(view);
            using(view)
            {
                var root=view.RootElement;
                Assert.Equal("managed-native",root.GetProperty("mode").GetString());
                Assert.Equal(sha,root.GetProperty("approvedPlanSha256").GetString());
                Assert.Equal(approved.SelectionSha256,root.GetProperty("catalogSelectionSha256").GetString());
                var row=root.GetProperty("jobs")[0];var state=row.GetProperty("snapshot").GetProperty("state");
                Assert.Equal("queued",state.GetProperty("status").GetString());
                string job=plan.Command.JobId,start=$"/api/native-candidates/{job}/start";
                using var execution=JsonDocument.Parse(await http.GetStringAsync("/api/execution"));
                Assert.Equal("candidate",execution.RootElement.GetProperty("workspaceMode").GetString());
                foreach(var path in new[]{"/api/catalog","/api/settings","/api/jobs","/api/updates","/api/deployment/readiness"})
                    Assert.Equal(HttpStatusCode.NotFound,(await http.GetAsync(path)).StatusCode);
                Assert.Equal(HttpStatusCode.NotFound,(await http.PostAsync($"/api/native-candidates/{job}/recover",new StringContent("{}",Encoding.UTF8,"application/json"))).StatusCode);
                var revision=state.GetProperty("revision").GetInt64();
                StringContent Body(string commandSha)=>new(ExecutionContract.Serialize(new{expectedRevision=revision,commandSha256=commandSha}),Encoding.UTF8,"application/json");
                // The endpoint intentionally requires exactly application/json,
                // including no charset suffix in the transport media type.
                StringContent ExactBody(string commandSha)
                {
                    var content=Body(commandSha);content.Headers.ContentType=new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");return content;
                }
                Assert.Equal(HttpStatusCode.Forbidden,(await http.PostAsync(start,ExactBody(plan.CommandSha256))).StatusCode);
                http.DefaultRequestHeaders.Add("X-Qualification-Control",root.GetProperty("controlToken").GetString());
                Assert.Equal(HttpStatusCode.Conflict,(await http.PostAsync(start,ExactBody(new string('e',64)))).StatusCode);
                catalog.Mode="stale";
                Assert.Equal(HttpStatusCode.Conflict,(await http.PostAsync(start,ExactBody(plan.CommandSha256))).StatusCode);
                using(var unchanged=JsonDocument.Parse(await http.GetStringAsync("/api/native-candidates")))
                {
                    var rowAfter=unchanged.RootElement.GetProperty("jobs")[0].GetProperty("snapshot");
                    Assert.Equal("queued",rowAfter.GetProperty("state").GetProperty("status").GetString());
                    Assert.Equal(revision,rowAfter.GetProperty("state").GetProperty("revision").GetInt64());
                    Assert.Equal(JsonValueKind.Null,rowAfter.GetProperty("claim").ValueKind);
                }
                catalog.Mode="correct";
                Assert.Equal(HttpStatusCode.Accepted,(await http.PostAsync(start,ExactBody(plan.CommandSha256))).StatusCode);
                bool refused=false;
                for(int i=0;i<80;i++)
                {
                    using var observed=JsonDocument.Parse(await http.GetStringAsync("/api/native-candidates"));
                    var candidate=observed.RootElement.GetProperty("jobs")[0];
                    var snapshot=candidate.GetProperty("snapshot");
                    if(snapshot.GetProperty("state").GetProperty("status").GetString()=="review-required")
                    {
                        Assert.False(candidate.GetProperty("launchAllowed").GetBoolean());
                        Assert.Equal(JsonValueKind.Null,snapshot.GetProperty("completedCandidate").ValueKind);
                        refused=true;break;
                    }
                    await Task.Delay(125);
                }
                Assert.True(refused,"Sentinel worker must fail closed; never candidate-completed.");
                Assert.Equal(HttpStatusCode.Conflict,(await http.PostAsync(start,ExactBody(plan.CommandSha256))).StatusCode);
            }
        }
        finally
        {
            try{if(!run.IsCompleted)await input.Writer.WriteAsync("stop\n"u8.ToArray());}
            finally{await input.Writer.CompleteAsync();try{await run.WaitAsync(TimeSpan.FromSeconds(45));}finally{accepted.Stop();}}
        }
        Assert.False(Directory.Exists(Path.Combine(fixture.Parent,"catalog")));
        Assert.Empty(Directory.GetFileSystemEntries(fixture.WorkerState));
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Stage));
    }
}
