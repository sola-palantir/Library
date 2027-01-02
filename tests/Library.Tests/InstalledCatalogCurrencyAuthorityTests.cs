using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Execution;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Library.Tests;

public sealed class InstalledCatalogCurrencyAuthorityTests
{
    static string Id()=>Guid.NewGuid().ToString("N");
    static string H(char c)=>new(c,64);
    static string J<T>(T x)=>ExecutionContract.Serialize(x);
    static CatalogCandidateSelectionPreview Fixture()
    {
        var source=new WorkerSource("source","invented.mkv",new(100,1,"fixture"),H('1'));
        var command=new ReviewedPpsCandidateCommand(new(new(source,1,2,["eng"],[new(1,"eng","main")],true),
            ReviewedPpsCandidateContract.SourceAlgorithm),H('2'),Id(),"stage",ReviewedPpsCandidateContract.Cpu,true);
        return CatalogCandidateSelectionContract.Preview(CatalogCurrencyTests.SelectionFor(command,@"C:\Invented\Catalog"));
    }
    static InstalledCatalogCurrencyAuthority Authority(CatalogCandidateSelectionPreview selection,ECDsa key,DateTimeOffset now)=>
        new(1,InstalledCatalogCurrency.Scope,Id(),H('1'),Id(),Id(),H('2'),selection.SelectionSha256,H('3'),
            Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),now.AddSeconds(-1),now.AddMinutes(5));
    static InstalledCatalogCurrencySignedProof Sign(InstalledCatalogCurrencyProof proof,ECDsa key)=>
        new(proof,Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(J(proof)),HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));

    [Fact]
    public async Task ExactSignedCatalogResponderCannotBeReplacedByLoopbackEchoForeignKeyOrReplay()
    {
        var selected=Fixture();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var foreign=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var authority=Authority(selected,key,DateTimeOffset.UtcNow);string sha=InstalledCatalogCurrency.Digest(authority);
        var bytes=Encoding.UTF8.GetBytes(selected.SelectionJson);
        var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{Args=[]});
        builder.WebHost.UseKestrelCore();builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));builder.Services.AddRouting();
        await using var app=builder.Build();
        string mode="correct";InstalledCatalogCurrencySignedProof? retained=null;int redirect=0,calls=0;
        app.MapPost(InstalledCatalogCurrency.Path,async (HttpContext c)=>{
            Interlocked.Increment(ref calls);
            var request=await c.Request.ReadFromJsonAsync<InstalledCatalogCurrencyChallenge>(ExecutionContract.Json);
            if(mode=="stale"){c.Response.StatusCode=409;return;}
            if(mode=="redirect"){c.Response.StatusCode=307;c.Response.Headers.Location="/unexpected";return;}
            c.Response.ContentType="application/json";
            if(mode=="unsigned-echo"){await c.Response.WriteAsync(J(selected));return;}
            if(mode=="malformed"){await c.Response.WriteAsync("{");return;}
            if(mode=="oversize"){await c.Response.WriteAsync(new string('x',8193));return;}
            if(mode=="replay"){await c.Response.WriteAsync(J(retained));return;}
            var proof=InstalledCatalogCurrency.Observation(authority,sha,request!,selected,DateTimeOffset.UtcNow);
            if(mode=="wrong-generation")proof=proof with {GenerationId=Id()};
            if(mode=="wrong-plan")proof=proof with {PlanSha256=H('e')};
            if(mode=="wrong-nonce")proof=proof with {Nonce=H('f')};
            var signed=Sign(proof,mode=="foreign-key"?foreign:key);
            if(mode=="correct")retained=signed;
            await c.Response.WriteAsync(J(signed));
        });
        app.MapPost("/unexpected",()=>{redirect++;return Results.Ok();});
        await app.StartAsync();int port=new Uri(app.Urls.Single()).Port;
        try
        {
            await InstalledCatalogCurrency.VerifyAsync(port,authority,sha,bytes);
            foreach(string refusal in new[]{"unsigned-echo","foreign-key","replay","wrong-generation","wrong-plan","wrong-nonce","stale","redirect","malformed","oversize"})
            {
                mode=refusal;
                var error=await Record.ExceptionAsync(()=>InstalledCatalogCurrency.VerifyAsync(port,authority,sha,bytes));
                Assert.True(error is InvalidDataException or IOException,"Expected installed currency refusal: "+refusal+": "+error);
            }
            Assert.Equal(11,calls);Assert.Equal(0,redirect);
        }
        finally{await app.StopAsync();}
    }

    [Fact]
    public void AuthorityMustBeIndependentExactCurrentLocalPlanAndInstallation()
    {
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var selection=Fixture();var now=DateTimeOffset.UtcNow;var authority=Authority(selection,key,now);
        string sha=InstalledCatalogCurrency.Digest(authority);
        var bytes=Encoding.UTF8.GetBytes(J(authority));
        Assert.Equal(authority,InstalledCatalogCurrency.Read(bytes,sha,authority.InstallationId,authority.ManifestSha256,
            authority.PlanSha256,authority.SelectionSha256,now));
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Read(bytes,sha,Id(),authority.ManifestSha256,authority.PlanSha256,authority.SelectionSha256,now));
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Read(bytes,sha,authority.InstallationId,H('e'),authority.PlanSha256,authority.SelectionSha256,now));
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Read(bytes,sha,authority.InstallationId,authority.ManifestSha256,H('e'),authority.SelectionSha256,now));
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Read(bytes,sha,authority.InstallationId,authority.ManifestSha256,authority.PlanSha256,authority.SelectionSha256,authority.ExpiresUtc));
        foreach(var altered in new[]{authority with {Scope="production"},authority with {GenerationId=Id()},authority with {FixtureEvidenceSha256=H('e')},
            authority with {ExpiresUtc=now.AddHours(1)}})
            Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Read(Encoding.UTF8.GetBytes(J(altered)),sha,authority.InstallationId,authority.ManifestSha256,authority.PlanSha256,authority.SelectionSha256,now));
        var challenge=InstalledCatalogCurrency.Challenge(authority,sha,Encoding.UTF8.GetBytes(selection.SelectionJson),now);
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.ValidateChallenge(authority,sha,challenge,now.AddSeconds(16)));
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Observation(authority,sha,challenge,
            selection with {SelectionJson=selection.SelectionJson+" "},now));
    }
    [Fact]
    public void OrdinaryClockOrderingHasBoundedSkewButNeverExtendsAuthorityOrChallengeLifetime()
    {
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var selected=Fixture();var now=DateTimeOffset.UtcNow;
        string installation=Id(),container=H('a'),job=Id();
        var request=new InstalledCatalogCurrencyProvisionRequest(1,InstalledCatalogCurrency.OrdinaryScope,installation,
            H('b'),container,"library-"+installation+"-"+Id()+"-data","sha256:"+H('c'),job,Id(),H('d'),
            selected.SelectionSha256,selected.SelectionJson,now.AddMinutes(5));
        var authority=InstalledCatalogCurrency.CreateOrdinaryAuthority(request,
            new(1,InstalledCatalogCurrency.OrdinaryScope,Id(),container[..12]),
            Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),now.AddSeconds(-5));
        string sha=InstalledCatalogCurrency.Digest(authority);
        var challenge=InstalledCatalogCurrency.Challenge(authority,sha,Encoding.UTF8.GetBytes(selected.SelectionJson),now);

        // Guest wall clock may lag or lead Windows. A signed proof and fresh
        // challenge remain bound to their nonce, exact bytes, both intervals.
        foreach(int offsetMs in new[]{-1000,-265,0,265,1000})
        {
            var guestTime=now.AddMilliseconds(offsetMs);
            var proof=InstalledCatalogCurrency.Observation(authority,sha,challenge,selected,guestTime);
            InstalledCatalogCurrency.Verify(authority,sha,challenge,Sign(proof,key),now);
        }
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Observation(authority,sha,challenge,selected,now.AddMilliseconds(-1001)));
        var exact=InstalledCatalogCurrency.Observation(authority,sha,challenge,selected,now);
        foreach(var time in new[]{ now.AddMilliseconds(-1001), now.AddMilliseconds(1001), authority.IssuedUtc.AddTicks(-1), authority.ExpiresUtc })
            Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Verify(authority,sha,challenge,Sign(exact with{RespondedUtc=time},key),now));
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.ValidateChallenge(authority,sha,challenge,now.AddSeconds(15).AddTicks(1)));
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Verify(authority,sha,challenge,Sign(exact,key),now.AddSeconds(15).AddTicks(1)));
        var nearExpiry=InstalledCatalogCurrency.Challenge(authority,sha,Encoding.UTF8.GetBytes(selected.SelectionJson),authority.ExpiresUtc.AddMilliseconds(-100));
        var nearProof=InstalledCatalogCurrency.Observation(authority,sha,nearExpiry,selected,nearExpiry.RequestedUtc);
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Verify(authority,sha,nearExpiry,Sign(nearProof,key),authority.ExpiresUtc));
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Verify(authority,sha,nearExpiry,Sign(nearProof with{RespondedUtc=authority.ExpiresUtc},key),nearExpiry.RequestedUtc));
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Verify(authority,sha,challenge,Sign(exact with{Nonce=H('e'),RespondedUtc=now.AddMilliseconds(-265)},key),now));
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Verify(authority,sha,challenge,Sign(exact with{GenerationId=Id(),RespondedUtc=now.AddMilliseconds(-265)},key),now));

        var generated=Authority(selected,key,now);
        var genSha=InstalledCatalogCurrency.Digest(generated);
        var genChallenge=InstalledCatalogCurrency.Challenge(generated,genSha,Encoding.UTF8.GetBytes(selected.SelectionJson),now);
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Observation(generated,genSha,genChallenge,selected,now.AddMilliseconds(-1)));
        var genProof=InstalledCatalogCurrency.Observation(generated,genSha,genChallenge,selected,now);
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Verify(generated,genSha,genChallenge,Sign(genProof with{RespondedUtc=now.AddMilliseconds(1)},key),now));
    }

    [Fact]
    public void OrdinaryOnlyFieldsDoNotChangeHistoricalGeneratedAuthorityChallengeOrProofShape()
    {
        var selected=Fixture();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now=DateTimeOffset.UtcNow;var generated=Authority(selected,key,now);
        using(var body=JsonDocument.Parse(J(generated)))
            Assert.Equal(new[]{"version","scope","installationId","manifestSha256","catalogInstanceId","generationId","planSha256",
                "selectionSha256","fixtureEvidenceSha256","responderPublicKeySpki","issuedUtc","expiresUtc"},
                body.RootElement.EnumerateObject().Select(x=>x.Name).ToArray());
        var challenge=InstalledCatalogCurrency.Challenge(generated,Digest(generated),Encoding.UTF8.GetBytes(selected.SelectionJson),now);
        var proof=InstalledCatalogCurrency.Observation(generated,Digest(generated),challenge,selected,now);
        Assert.DoesNotContain("jobId",J(challenge));Assert.DoesNotContain("jobId",J(proof));
        var altered=generated with{JobId=Id()};
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.Validate(altered,Digest(altered),altered.InstallationId,altered.ManifestSha256,
            altered.PlanSha256,altered.SelectionSha256,now));
        var job=Id();
        Assert.Equal(InstalledCatalogCurrency.AuthorityFile,InstalledCatalogCurrency.AuthorityFileName(job,false));
        Assert.Equal("candidate-currency-authority-"+job+".json",InstalledCatalogCurrency.AuthorityFileName(job,true));
        Assert.Throws<InvalidDataException>(()=>InstalledCatalogCurrency.AuthorityFileName("../wrong",true));
        static string Digest<T>(T value)=>InstalledCatalogCurrency.Digest(value);
    }

}
