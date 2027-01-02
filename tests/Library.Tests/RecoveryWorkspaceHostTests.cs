using Library.Api;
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
