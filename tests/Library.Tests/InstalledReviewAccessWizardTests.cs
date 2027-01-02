using System.Text;
using System.Text.Json;
using Library.Execution;
using Library.Manager;
using Xunit;

namespace Library.Tests;

public sealed class InstalledReviewAccessWizardTests
{
    static string Id()=>Guid.NewGuid().ToString("N");
    static string H(char x)=>new(x,64);
    const string Container="abcdef123456aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    [Fact]
    public void FixedTrustedReviewProvisionArgvAndHashOnlyEnvelopeRequireActualOwnedCatalog()
    {
        var install=new Installation(Id(),5092);
        var release=new Release("releases/"+Id(),H('a'),"1.0.0",7,"sha256:"+H('b'),
            $"library-{install.Id}-{Id()}-data",$"library-{install.Id}-{Id()}-api");
        string[] ordinary=["Library__DataPath=/data","Library__ExecutionBackend=windows-worker"];
        string Inspect(string[] env,string host="abcdef123456")=>JsonSerializer.Serialize(new[]{new{Id=Container,Name="/"+release.Container,Image=release.ImageId,
            Config=new{Hostname=host,Labels=new Dictionary<string,string>{{"com.library.install",install.Id}},
                Entrypoint=new[]{"dotnet","Library.Api.dll"},Cmd=(string[]?)null,WorkingDir="/app",User="app",Env=env},
            State=new{Running=true,Health=new{Status="healthy"}},HostConfig=new{ReadonlyRootfs=true,PortBindings=new Dictionary<string,object>
                {{"8080/tcp",new[]{new{HostIp="127.0.0.1",HostPort=install.Port.ToString()}}}}},
            Mounts=new[]{new{Type="volume",Name=release.Volume,Destination="/data",RW=true}}}});
        var volume=JsonSerializer.Serialize(new[]{new{Name=release.Volume,Labels=new Dictionary<string,string>{{"com.library.install",install.Id}},Driver="local"}});
        var owned=DockerReviewAccessProvisioner.VerifyInspection(install,release,Inspect(ordinary),volume);
        string inventedToken=H('c');var now=DateTimeOffset.UtcNow;
        var profile=new ReviewConnectionProfile(Id(),@"C:\Invented-Source",$"http://127.0.0.1:{install.Port}",DerivedMedia.Digest(inventedToken),now,now.AddDays(7));
        var request=DockerReviewAccessProvisioner.Request(install,release,owned,profile);string sha=InstalledReviewAccess.Digest(request);
        InstalledReviewAccess.ValidateRequest(request,install.Id,release.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId,install.Port,sha,now);
        Assert.Equal(new[]{"exec","-i",owned.Id,"dotnet","Library.Api.dll","--admin-review-access",install.Id,release.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId,
            install.Port.ToString(),sha},DockerReviewAccessProvisioner.ExactArguments(owned,request,sha,now));
        Assert.DoesNotContain(inventedToken,ExecutionContract.Serialize(request));
        Assert.DoesNotContain(profile.TokenSha256,ExecutionContract.Serialize(InstalledReviewAccess.Receipt(request,sha)));
        Assert.Throws<InvalidDataException>(()=>DockerReviewAccessProvisioner.ExactArguments(owned,request,H('f'),now));
        Assert.Throws<InvalidDataException>(()=>DockerReviewAccessProvisioner.ExactArguments(owned,request,sha,profile.ExpiresUtc));
        Assert.Throws<InvalidDataException>(()=>DockerReviewAccessProvisioner.ExactArguments(owned,request with{ContainerId=H('d')},sha,now));
        Assert.Throws<InvalidDataException>(()=>DockerReviewAccessProvisioner.VerifyInspection(install,release,Inspect(ordinary,"0123456789ab"),volume));
        foreach(string forbidden in new[]{"LIBRARY_CONFIG=/anything","Library__ReadOnlyConnection__Folder=invented",
            "Library__ReviewSession__TokenSha256=anything","Library__CandidateFullTitleScope=true","Library__CandidateRecoveryScope=true"})
            Assert.Throws<InvalidDataException>(()=>DockerReviewAccessProvisioner.VerifyInspection(install,release,Inspect([..ordinary,forbidden]),volume));
    }

    [Fact]
    public void LocalConsentSummariesAndPhysicalRootOverlapAreExplicit()
    {
#pragma warning disable CA1416 // Pure Windows-shaped string checks, no native access.
        const string source=@"\\?\Volume{invented}\media";const string tools=@"\\?\Volume{invented}\tools";
        const string home=@"\\?\Volume{invented}\installation";const string credential=@"\\?\Volume{invented}\scratch\fresh";
        InstalledReviewAccessWizard.CheckRoots(source,tools,home,credential);
        Assert.Throws<InvalidDataException>(()=>InstalledReviewAccessWizard.CheckRoots(source,tools,home,source+@"\fresh"));
        Assert.Throws<InvalidDataException>(()=>InstalledReviewAccessWizard.CheckRoots(source,source+@"\tools",home,credential));
        Assert.Throws<InvalidDataException>(()=>InstalledReviewAccessWizard.CheckRoots(source,tools,home+@"\child",home));
        var now=DateTimeOffset.UtcNow;
        string content=InstalledReviewAccessWizard.ConsentSummary(@"C:\source",@"C:\tools",@"D:\credential","http://127.0.0.1:5092",now.AddDays(7));
        Assert.Contains(@"C:\source",content);Assert.Contains(@"C:\tools",content);Assert.Contains(@"D:\credential",content);
        Assert.Contains("eight",content);Assert.Contains("No recursion",content);Assert.Contains("only creation",content);
#pragma warning restore CA1416
    }

    [Fact]
    public void WindowsStrictCredentialNamespaceCreatesOnlyFixedSequenceAndNeverAdoptsOrOverwrites()
    {
        if(!OperatingSystem.IsWindows())return;
        string parent=Path.Combine(Path.GetTempPath(),"library-review-namespace-test-"+Id());Directory.CreateDirectory(parent);
        try
        {
            using var pins=new RecoveryPinnedNamespace();var scratch=pins.PinDirectory(parent);string id=Id();
            var root=pins.CreateReviewCredentialRoot(scratch,id);
            using var worker=pins.CreateReviewWorkerLease(root);
            Assert.Throws<IOException>(()=>pins.CreateReviewWorkerLease(root));
            Assert.Throws<IOException>(()=>pins.CreateReviewCredentialRoot(scratch,id));
            Assert.Throws<IOException>(()=>pins.CreateReviewCredentialFile(root,worker,"api-profile.json",[1,2,3]));
            Assert.Throws<IOException>(()=>pins.CreateReviewCredentialFile(root,worker,"arbitrary.dat",[1,2,3]));
            // Invented bytes exercise the exact native create/readback path.
            // No credential is generated, decrypted or sent.
            byte[] encrypted=Encoding.UTF8.GetBytes("invented encrypted fixture");
            var first=pins.CreateReviewCredentialFile(root,worker,"worker-access.dpapi",encrypted);
            var read=new byte[encrypted.Length];first.ReadExactly(read);Assert.Equal(encrypted,read);
            Assert.Throws<IOException>(()=>pins.CreateReviewCredentialFile(root,worker,"worker-access.dpapi",[9]));
            pins.CreateReviewCredentialFile(root,worker,"api-profile.json",Encoding.UTF8.GetBytes("{}"));
            pins.CreateReviewCredentialFile(root,worker,"review-access-provision.json",Encoding.UTF8.GetBytes("{}"));
            pins.AssertReviewWorkerLease(root,worker);pins.AssertAll(rehash:true);
            Assert.Equal(4,pins.Names(root).Length);
            var rename=Record.Exception(()=>Directory.Move(root.Lexical,root.Lexical+"-renamed"));Assert.True(rename is IOException or UnauthorizedAccessException);
            Assert.ThrowsAny<IOException>(()=>File.WriteAllBytes(Path.Combine(root.Lexical,"worker-access.dpapi"),[9]));
        }
        finally{Directory.Delete(parent,true);}
    }
}
