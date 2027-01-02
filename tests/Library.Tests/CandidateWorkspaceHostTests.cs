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
    public async Task WindowsCatalogBoundPlanAndLoopbackResponderCannotAdmitWithoutInstalledPeer()
    {
        if(!OperatingSystem.IsWindows())return;
        using var fixture=new ManagedCandidateAppPlanTests.FullTitleScratch(catalogLeaf:true);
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
        var options=builder.Configuration.GetSection("Library").Get<LibraryOptions>()!;
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,builder.Environment.EnvironmentName,catalog.Port));
        Assert.False(Directory.Exists(Path.Combine(fixture.Parent,"catalog")));
        Assert.False(Directory.Exists(Path.Combine(fixture.Parent,"controller-state")));
        Assert.False(Directory.Exists(Path.Combine(fixture.Parent,"admin-witness")));
        Assert.Empty(Directory.GetFileSystemEntries(fixture.WorkerState));
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Stage));
    }
}
