using System.Text;
using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using Library.Execution;
using Library.Manager;
using Xunit;

namespace Library.Tests;

public sealed class DockerCatalogAuthorityProvisionerTests
{
    static string Id()=>Guid.NewGuid().ToString("N");
    static string H(char c)=>new(c,64);
    static (Installation Install,Release Release,JsonNode Container,JsonNode Volume) Fixture()
    {
        var install=new Installation(Id(),5088);
        var release=new Release("releases/"+Id(),H('a'),ReleaseInfo.Version,ReleaseInfo.CatalogSchema,
            "sha256:"+H('b'),"library-"+install.Id+"-"+Id()+"-data","library-"+install.Id+"-"+Id()+"-api");
        var container=JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(new[]{new{
            Id=H('c'),Name="/"+release.Container,Image=release.ImageId,
            Config=new{Labels=new Dictionary<string,string>{{"com.library.install",install.Id}},Hostname=new string('c',12),
                Entrypoint=new[]{"dotnet","Library.Api.dll"},Cmd=Array.Empty<string>(),WorkingDir="/app",User="app",Env=new[]{"Library__DataPath=/data","Library__ExecutionBackend=windows-worker"}},
            State=new{Running=true,Health=new{Status="healthy"}},
            HostConfig=new{ReadonlyRootfs=true,PortBindings=new Dictionary<string,object>{{"8080/tcp",new[]{new{HostIp="127.0.0.1",HostPort="5088"}}}}},
            Mounts=new[]{new{Type="volume",Name=release.Volume,Destination="/data",RW=true}}
        }}))!;
        var volume=JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(new[]{new{Name=release.Volume,Driver="local",
            Labels=new Dictionary<string,string>{{"com.library.install",install.Id}}}}))!;
        return(install,release,container,volume);
    }
    [Fact]
    public void ExactOwnedContainerAndFixedAdminArgumentsNeverUseBrowserCommandOrPath()
    {
        var f=Fixture();var owned=DockerCatalogAuthorityProvisioner.VerifyInspection(f.Install,f.Release,f.Container.ToJsonString(),f.Volume.ToJsonString());
        Assert.Equal(H('c'),owned.Id);Assert.Equal(f.Release.ImageId,owned.ImageId);Assert.Equal(f.Release.Volume,owned.VolumeName);
        var request=new InstalledCatalogCurrencyProvisionRequest(1,InstalledCatalogCurrency.OrdinaryScope,f.Install.Id,f.Release.ManifestSha256,
            owned.Id,owned.VolumeName,owned.ImageId,Id(),Id(),H('d'),H('e'),"invented selection, not an argument",DateTimeOffset.UtcNow.AddHours(1));
        string[] args=DockerCatalogAuthorityProvisioner.ExactProvisionArguments(owned,request);
        Assert.Equal(new[]{"exec","-i",owned.Id,"dotnet","Library.Api.dll","--admin-candidate-authority",
            f.Install.Id,f.Release.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId},args);
        Assert.DoesNotContain(request.SelectionJson,args);
        Assert.Throws<InvalidDataException>(()=>DockerCatalogAuthorityProvisioner.ExactProvisionArguments(owned,request with{ContainerId=H('f')}));
        Assert.Throws<InvalidDataException>(()=>DockerCatalogAuthorityProvisioner.ExactProvisionArguments(owned,request with{VolumeName="wrong"}));
    }
    [Fact]
    public void RefusesWrongOwnedImageVolumeHostnamePortHealthOrNonCatalogConfiguration()
    {
        foreach(Action<JsonNode,JsonNode> alter in new Action<JsonNode,JsonNode>[]{
            (c,v)=>c[0]!["Image"]="sha256:"+H('f'),
            (c,v)=>c[0]!["Name"]="/different",
            (c,v)=>c[0]!["Config"]!["Labels"]!["com.library.install"]=Id(),
            (c,v)=>c[0]!["Config"]!["Hostname"]="unexpected",
            (c,v)=>c[0]!["Config"]!["Entrypoint"]=new JsonArray("sh","-c"),
            (c,v)=>c[0]!["Config"]!["Cmd"]=new JsonArray("--Library:CandidateQueueFixture=true"),
            (c,v)=>c[0]!["Config"]!["WorkingDir"]="/other",
            (c,v)=>c[0]!["Config"]!["User"]="root",
            (c,v)=>c[0]!["State"]!["Running"]=false,
            (c,v)=>c[0]!["State"]!["Health"]!["Status"]="unhealthy",
            (c,v)=>c[0]!["HostConfig"]!["ReadonlyRootfs"]=false,
            (c,v)=>c[0]!["HostConfig"]!["PortBindings"]!["8080/tcp"]![0]!["HostIp"]="0.0.0.0",
            (c,v)=>c[0]!["HostConfig"]!["PortBindings"]!["8080/tcp"]![0]!["HostPort"]="5089",
            (c,v)=>c[0]!["Mounts"]![0]!["Name"]="other-data",
            (c,v)=>c[0]!["Mounts"]![0]!["Destination"]="/source",
            (c,v)=>c[0]!["Mounts"]![0]!["RW"]=false,
            (c,v)=>c[0]!["Config"]!["Env"]!.AsArray().Add("Library__CandidateQueueFixture=true"),
            (c,v)=>v[0]!["Labels"]!["com.library.install"]=Id(),
            (c,v)=>v[0]!["Driver"]="other"})
        {
            var f=Fixture();alter(f.Container,f.Volume);
            Assert.Throws<InvalidDataException>(()=>DockerCatalogAuthorityProvisioner.VerifyInspection(f.Install,f.Release,f.Container.ToJsonString(),f.Volume.ToJsonString()));
        }
    }
    [Theory]
    [InlineData("LIBRARY_CONFIG=/data/alternate.json")]
    [InlineData("library_config=")]
    [InlineData("Library__ReviewSession__SessionId=invented")]
    [InlineData("LIBRARY__READONLYCONNECTION__FOLDER=C:\\Invented")]
    [InlineData("Library:ReadOnlyConnection:AccessId=invented")]
    [InlineData("Library__CandidateFullTitleScope=false")]
    [InlineData("Library__EnableSampleEncode=false")]
    [InlineData("Library__Roots__0__WindowsPath=C:\\Invented")]
    [InlineData("Library__FfprobePath=/tmp/other")]
    [InlineData("Library__DataPath=/data")]
    [InlineData("library__executionbackend=windows-worker")]
    [InlineData("ASPNETCORE_ENVIRONMENT=CandidateFullTitle")]
    [InlineData("ASPNETCORE_URLS=http://127.0.0.1:8081")]
    [InlineData("DOTNET_ENVIRONMENT=Development")]
    [InlineData("DOTNET_STARTUP_HOOKS=/tmp/injected.dll")]
    [InlineData("ConnectionStrings__Catalog=alternate")]
    public void BothOrdinaryManagerInspectorsAndSharedContainerScopeRefuseOverrides(string extra)
    {
        var f=Fixture();
        f.Container[0]!["Config"]!["Env"]!.AsArray().Add(extra);
        var vars=f.Container[0]!["Config"]!["Env"]!.AsArray().Select(x=>x!.GetValue<string>()).ToArray();
        Assert.False(OrdinaryInstalledEnvironment.IsExactDockerInspection(vars));
        Assert.Throws<InvalidDataException>(()=>DockerCatalogAuthorityProvisioner.VerifyInspection(f.Install,f.Release,f.Container.ToJsonString(),f.Volume.ToJsonString()));
        Assert.Throws<InvalidDataException>(()=>DockerReviewAccessProvisioner.VerifyInspection(f.Install,f.Release,f.Container.ToJsonString(),f.Volume.ToJsonString()));
    }

    [Fact]
    public void OrdinaryEnvironmentAcceptsOnlyCanonicalInstalledLibraryAndBindingDefaults()
    {
        var exact=new[]{"Library__DataPath=/data","Library__ExecutionBackend=windows-worker",
            "Library__FfprobePath=/usr/bin/ffprobe","Library__FfmpegPath=/usr/bin/ffmpeg",
            "LIBRARY_MANAGED_START_PAUSED=1","ASPNETCORE_HTTP_PORTS=8080","PATH=/usr/bin","DOTNET_RUNNING_IN_CONTAINER=true"};
        Assert.True(OrdinaryInstalledEnvironment.IsExactDockerInspection(exact));
        var map=exact.Select(x=>x.Split('=',2)).Select(x=>new KeyValuePair<string,string?>(x[0],x[1]));
        Assert.True(OrdinaryInstalledEnvironment.IsExact(map));
        Assert.False(OrdinaryInstalledEnvironment.IsExactDockerInspection(exact[1..]));
        Assert.False(OrdinaryInstalledEnvironment.IsExactDockerInspection(exact.Append("ASPNETCORE_HTTP_PORTS=8080")));
        Assert.False(OrdinaryInstalledEnvironment.IsExactDockerInspection(exact.Select(x=>x.Replace("ASPNETCORE_HTTP_PORTS=8080","ASPNETCORE_HTTP_PORTS=8081"))));
    }

    [Fact]
    public void WindowsWizardFreshSkeletonAndPerJobPublicAuthorityNeverAdoptAnExistingPath()
    {
        if(!OperatingSystem.IsWindows())return;
        string root=Path.Combine(Path.GetTempPath(),"library-invented-wizard-"+Id());
        Directory.CreateDirectory(root);Directory.CreateDirectory(Path.Combine(root,"configuration"));
        try
        {
            using(var pinned=new RecoveryPinnedNamespace())
            {
                var home=pinned.PinDirectory(root);
                string job=Id();var created=pinned.CreateCandidateSkeleton(home,job);
                Assert.Equal(new[]{"invocation"},pinned.Names(created));
                Assert.Throws<IOException>(()=>pinned.CreateCandidateSkeleton(home,job));
                byte[] bytes=Encoding.UTF8.GetBytes("{\"invented\":true}");
                string digest=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
                var file=pinned.CreateOrdinaryCatalogAuthority(home,job,bytes,digest);
                Assert.Equal(digest,Bundle.Hash(file));
                Assert.Throws<IOException>(()=>pinned.CreateOrdinaryCatalogAuthority(home,job,bytes,digest));
                Assert.True(Record.Exception(()=>Directory.Move(Path.Combine(root,"configuration"),Path.Combine(root,"other"))) is IOException or UnauthorizedAccessException);
                Assert.True(Directory.Exists(Path.Combine(root,"configuration")));Assert.False(Directory.Exists(Path.Combine(root,"other")));
                pinned.AssertAll(rehash:true);
                Assert.Equal(bytes,File.ReadAllBytes(Path.Combine(root,"configuration",InstalledCatalogCurrency.AuthorityFileName(job,true))));
            }
        }
        finally{Directory.Delete(root,true);}
    }
    [Fact]
    [SupportedOSPlatform("windows")]
    public void WindowsWizardAcceptsOnlyRetainedNativeManagerPathAndShowsExactReview()
    {
        if(!OperatingSystem.IsWindows())return;
        string home=@"C:\Invented\Library";
        string exe=Path.Combine(home,"releases",Id(),"recovery-workspace","manager","Library.Manager.exe");
        Assert.Equal(home,InstalledCandidateWizard.InstalledHome(exe));
        Assert.Throws<InvalidDataException>(()=>InstalledCandidateWizard.InstalledHome(Path.Combine(home,"manager","Library.Manager.exe")));
        var source=new WorkerSource("source","invented.mkv",new(100,1,"fixture"),H('1'));
        var command=new ReviewedPpsCandidateCommand(new(new(source,1,2,["eng"],[new(1,"eng","main")],true),ReviewedPpsCandidateContract.SourceAlgorithm),
            H('2'),Id(),"stage",ReviewedPpsCandidateContract.Cpu,true);
        var selection=CatalogCurrencyTests.SelectionFor(command,@"C:\Invented\Catalog");string sha=CatalogCandidateSelectionContract.Digest(selection);
        string summary=InstalledCandidateWizard.SelectionSummary(selection,sha);
        Assert.Contains("CPU Archive · RF20",summary);Assert.Contains("invented.mkv",summary);Assert.Contains(sha,summary);
        Assert.Throws<InvalidDataException>(()=>InstalledCandidateWizard.SelectionSummary(selection,H('e')));
    }
}
