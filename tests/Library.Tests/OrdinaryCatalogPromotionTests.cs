using System.Net;
using System.Diagnostics;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Library.Api;
using Library.Execution;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Library.Tests;

public sealed partial class NativeCandidateTerminalTests
{
    const string PromotionContainer="abcdef123456aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    static CatalogPromotionProvisionRequest OrdinaryRequest(PromotionFixture f)
    {
        var access=f.AccessRequest!;
        return new(CatalogPromotionProvisionContract.Version,CatalogPromotionProvisionContract.Scope,access.InstallationId,access.ManifestSha256,access.ContainerId,
            access.VolumeName,access.ImageId,f.Provision.History,f.Provision.HistorySha256,
            f.Provision.Plan,f.Provision.PlanSha256,f.Provision.PublisherPublicKeySpki,
            CatalogPromotionProvisionContract.Destination(f.Provision.Plan,f.Provision.PlanSha256,f.Options.Roots.Single().WindowsPath),
            new(H('f'),H('1'),H('d'),H('e')));
    }
    static CatalogPromotionNativeAdmissionRequest Admission(CatalogPromotionProvisionRequest request,CatalogPromotionProvisionAuthority authority,string action)=>
        new(1,CatalogPromotionNativeAdmissionContract.Scope,action,request.Plan.PromotionId,authority,request.LocalEvidence,
            request.Plan.LibraryDirectoryIdentitySha256!,request.Plan.Original,request.Plan.Staged,DateTimeOffset.UtcNow,true,true,true,true,true,true);
    static async Task<WebApplication> OrdinaryPromotionHost(PromotionFixture f,CatalogPromotionService service,bool privateSocket=false)
    {
        var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{Args=[]});builder.WebHost.UseKestrelCore();
        builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));builder.Services.AddRouting();
        builder.Services.AddSingleton(f.Review);builder.Services.AddSingleton(f.Connection??new ReadOnlyConnection(f.Options,f.Database));builder.Services.AddSingleton(service);
        builder.Services.AddSingleton(new OrdinaryCatalogAuthorityService(f.Options,f.Review,f.Database.Home,PromotionContainer[..12],container:true));
        if(privateSocket&&OperatingSystem.IsLinux())builder.Services.AddHostedService(sp=>new CatalogPromotionCompletionAdmin(sp.GetRequiredService<OrdinaryCatalogAuthorityService>(),service,new SemaphoreSlim(1)));
        var app=builder.Build();app.Use(async(ctx,next)=>{try{await next();}catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or JsonException){ctx.Response.StatusCode=409;}});
        app.MapReadOnlyReview();app.MapCatalogCandidatePromotion();app.MapOrdinaryCatalogAuthority();
        app.MapGet("/api/execution",()=>new{backend=f.Options.ExecutionBackend,workspaceMode="catalog",candidateQueueEnabled=false,localExecution=false});
        app.MapGet("/api/settings",()=>new{roots=f.Options.Roots.Select(r=>new{r.Id,r.Label,r.ContainerPath,r.WindowsPath,r.Role,online=false})});
        await app.StartAsync();return app;
    }
    static CatalogPromotionService Dynamic(PromotionFixture f,string? hostname=null)=>
        new(f.Options,f.Database,f.Review,()=>f.At,new OrdinaryCatalogPromotion(f.Options,f.Database.Home,hostname??PromotionContainer[..12],true));

    static CatalogPromotionCompletionRequest Completion(PromotionFixture f,CatalogPromotionProvisionRequest provision,
        CatalogPromotionProvisionAuthority authority,CatalogPromotionNativeAdmissionReceipt started,CatalogPromotionSignedPublication signed)
    {
        var p=signed.Publication;
        return new(CatalogPromotionCompletionContract.Version,CatalogPromotionCompletionContract.Scope,provision.Plan.PromotionId,
            authority,provision.LocalEvidence,D(started),H('a'),signed,p.Original,p.Staged,p.Published,p.LibraryDirectoryIdentitySha256!,
            p.IntentSha256,p.VerifiedSha256,p.CompletedSha256,f.At);
    }
    static async Task<CatalogPromotionView> CompleteAcrossProcess(InstalledCatalogCurrencyInstance instance,CatalogPromotionCompletionRequest request)
    {
        // Actual isolated Unix stream from an independent process, not an
        // HTTP route, mock socket or in-process service completion call.
        string path="/tmp/lpc-"+instance.CatalogInstanceId+"/socket";
        var start=new ProcessStartInfo("python3"){UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        start.ArgumentList.Add("-c");start.ArgumentList.Add("import socket,sys,struct; s=socket.socket(socket.AF_UNIX); s.settimeout(20); s.connect(sys.argv[1]); raw=sys.stdin.buffer.read(); s.sendall(struct.pack('>I',len(raw))+raw); data=b''\nwhile len(data)<=65536:\n b=s.recv(8192)\n if not b: break\n data+=b\nif len(data)>65536: sys.exit(2)\nsys.stdout.buffer.write(data)");start.ArgumentList.Add(path);
        using var child=Process.Start(start)!;using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct=deadline.Token;var stdout=child.StandardOutput.ReadToEndAsync(ct);var stderr=child.StandardError.ReadToEndAsync(ct);
        await child.StandardInput.WriteAsync(ExecutionContract.Serialize(request).AsMemory(),ct);child.StandardInput.Close();
        try{await child.WaitForExitAsync(ct);Assert.Equal(0,child.ExitCode);Assert.Empty(await stderr);}
        finally{if(!child.HasExited)child.Kill(entireProcessTree:true);}
        return CatalogPromotionProvisionContract.Parse<CatalogPromotionView>(Encoding.UTF8.GetBytes(await stdout),CatalogPromotionCompletionContract.MaximumResponseBytes);
    }
    [Fact]
    public async Task OrdinaryPromotionActualRuntimeRequiresExactPr37GateAndNeverAcceptsStaticFixtureAuthority()
    {
        var options=new LibraryOptions{ExecutionBackend=ExecutionMode.Windows,DataPath="/data",FfprobePath="/usr/bin/ffprobe",FfmpegPath="/usr/bin/ffmpeg"};
        Assert.True(OrdinaryCatalogPromotion.ExactOrdinaryScope(options,PromotionContainer[..12],true,true));
        Assert.False(OrdinaryCatalogPromotion.ExactOrdinaryScope(options,PromotionContainer[..12],true,false));
        Assert.False(OrdinaryCatalogPromotion.ExactOrdinaryScope(options,PromotionContainer[..12],false,true));
        Assert.False(OrdinaryCatalogPromotion.ExactOrdinaryScope(options,"untrusted",true,true));
        options.Roots=[new("invented","Invented","/invented",@"D:\Invented","library")];
        Assert.False(OrdinaryCatalogPromotion.ExactOrdinaryScope(options,PromotionContainer[..12],true,true));options.Roots=[];
        options.EnableSampleEncode=true;Assert.False(OrdinaryCatalogPromotion.ExactOrdinaryScope(options,PromotionContainer[..12],true,true));options.EnableSampleEncode=false;
        options.CandidateFullTitleScope=true;Assert.False(OrdinaryCatalogPromotion.ExactOrdinaryScope(options,PromotionContainer[..12],true,true));options.CandidateFullTitleScope=false;
        using var f=await PromotionFixture.Create();options.CatalogPromotion=f.Provision;
        Assert.False(OrdinaryCatalogAuthorityService.ExactOrdinaryOptions(options));
        Assert.False(OrdinaryCatalogPromotion.ExactOrdinaryScope(options,PromotionContainer[..12],true,true));
        // Actual public constructor must refuse even a correctly signed and
        // structurally valid legacy static configuration. Only explicit
        // internal generated qualification can use that route.
        Assert.False(new CatalogPromotionService(f.Options,f.Database,f.Review).Applies(f.CopyId));
        Assert.True(new CatalogPromotionService(f.Options,f.Database,f.Review,()=>f.At).Applies(f.CopyId));
        f.Options.CandidateRecoveryScope=true;
        Assert.False(new CatalogPromotionService(f.Options,f.Database,f.Review,()=>f.At).Applies(f.CopyId));
    }

    [Fact]
    public async Task OrdinaryPromotionActualLoopbackProvisionIsPublicCreateOnlyAndDurableReplay()
    {
        if(!OperatingSystem.IsLinux())return;
        using var f=await PromotionFixture.Create(ordinaryDestination:true);f.Options.CatalogPromotion=null;
        var request=OrdinaryRequest(f);f.Options.Roots=[];var service=Dynamic(f);
        await using var app=await OrdinaryPromotionHost(f,service);using var client=PromotionClient(app);
        string route=$"/api/media/candidate-promotion/{f.CopyId}";
        Assert.Equal(HttpStatusCode.NotFound,(await client.GetAsync(route)).StatusCode);
        int port=new Uri(app.Urls.Single()).Port;
        await f.Connection!.Disconnect(false,default);
        Assert.Null(f.Connection.ActiveInstalledRequestSha256);
        await Assert.ThrowsAsync<InvalidDataException>(()=>OrdinaryCatalogPromotionAdmin.ProvisionAsync(request,f.Database.Home,PromotionContainer[..12],port,default));
        await f.Connection.Connect(f.AccessRequest!.Profile.Folder,default);
        var authority=await OrdinaryCatalogPromotionAdmin.ProvisionAsync(request,f.Database.Home,PromotionContainer[..12],port,default);
        f.At=DateTimeOffset.UtcNow;
        CatalogPromotionProvisionContract.ValidateAuthority(request,authority,InstalledReviewAccess.Digest(f.AccessRequest!));
        Assert.Empty(f.Options.Roots);Assert.Equal(D(request.DestinationBinding),authority.DestinationBindingSha256);Assert.Equal(D(request),authority.RequestSha256);
        string directory=Path.Combine(f.Database.Home,OrdinaryCatalogPromotionStorage.RootName,f.CopyId.ToString());
        string file=Path.Combine(directory,"authority.json");var bytes=File.ReadAllBytes(file);
        Assert.Single(Directory.GetFileSystemEntries(directory));Assert.Equal(UnixFileMode.UserRead|UnixFileMode.UserWrite,File.GetUnixFileMode(file));
        Assert.Equal(UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute,File.GetUnixFileMode(directory));
        await Assert.ThrowsAsync<InvalidDataException>(()=>OrdinaryCatalogPromotionAdmin.ProvisionAsync(request,f.Database.Home,PromotionContainer[..12],port,default));
        Assert.Equal(bytes,File.ReadAllBytes(file));
        Assert.Equal("review",(await PromotionRead(await client.GetAsync(route),HttpStatusCode.OK)).Status);
        f.At=authority.ProvisionedUtc.AddTicks(-1);
        await Assert.ThrowsAsync<InvalidDataException>(()=>Dynamic(f).Approve(f.CopyId,f.Approval));
        using(var db=f.Database.CreateDbContext()){Assert.Empty(db.CatalogPromotions);Assert.Empty(db.ProcessingLeases);}
        f.At=DateTimeOffset.UtcNow;
        await Dynamic(f).Approve(f.CopyId,f.Approval);
        f.At=DateTimeOffset.UtcNow;
        await Assert.ThrowsAsync<InvalidDataException>(()=>Dynamic(f).Complete(f.CopyId,f.Signed())); // missing native start marker
        var startedRequest=Admission(request,authority,CatalogPromotionNativeAdmissionContract.Start);
        await f.Connection!.Disconnect(false,default);
        await Assert.ThrowsAsync<InvalidDataException>(()=>CatalogPromotionNativeAdmission.AdmitAsync(startedRequest,f.Database.Home,PromotionContainer[..12],port,default));
        using(var db=f.Database.CreateDbContext()) { Assert.Empty(db.CatalogPromotionNativeAdmissions);Assert.Single(db.ProcessingLeases); }
        await f.Connection.Connect(f.AccessRequest!.Profile.Folder,default);
        var started=await CatalogPromotionNativeAdmission.AdmitAsync(startedRequest,f.Database.Home,PromotionContainer[..12],port,default);
        Assert.Equal(CatalogPromotionNativeAdmissionContract.Start,started.Action);
        Assert.Equal(D(started),(await Dynamic(f).Preview(f.CopyId)).NativeAdmissionReceiptSha256);
        await Assert.ThrowsAsync<InvalidDataException>(()=>CatalogPromotionNativeAdmission.AdmitAsync(startedRequest,f.Database.Home,PromotionContainer[..12],port,default));
        f.At=DateTimeOffset.UtcNow.AddSeconds(1);
        using var other=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await Assert.ThrowsAsync<InvalidDataException>(()=>Dynamic(f).Complete(f.CopyId,f.Signed(other)));
        var signed=f.Signed();
        using(var direct=await client.PostAsync(route+"/complete",new StringContent(ExecutionContract.Serialize(signed),Encoding.UTF8,"application/json")))
            Assert.Equal(HttpStatusCode.Conflict,direct.StatusCode);
        var admin=Completion(f,request,authority,started,signed);
        foreach(var bad in new[]{admin with{NativeAdmissionReceiptSha256=H('f')},admin with{LocalEvidence=admin.LocalEvidence with{ReviewSha256=H('9')}},
            admin with{Published=admin.Published with{Sha256=H('9')}},admin with{Original=admin.Original with{Sha256=H('9')}},
            admin with{Staged=admin.Staged with{Sha256=H('9')}},admin with{LibraryDirectoryIdentitySha256=H('9')},
            admin with{CompletedSha256=H('9')},admin with{ObservedUtc=f.At.AddMinutes(-6)},admin with{ExpectedRevision=2},
            admin with{RegistrationOnly=false},admin with{Authority=authority with{ReviewAccessRequestSha256=H('9')}},
            admin with{SignedPublication=signed with{Signature=f.Signed(other).Signature}}})
            await Assert.ThrowsAsync<InvalidDataException>(()=>service.CompleteAdmin(bad,default));
        using(var db=f.Database.CreateDbContext()){Assert.Empty(db.DerivedAssets);Assert.Single(db.ProcessingLeases);Assert.Empty(db.History.Where(x=>x.Action==CatalogPromotionCompletionContract.AuditAction));}
        await Assert.ThrowsAsync<IOException>(()=>service.CompleteAdmin(admin,default,()=>throw new IOException("invented disconnected peer")));
        var recorded=f.At;
        await Assert.ThrowsAsync<InvalidDataException>(()=>service.CompleteAdmin(admin,default,()=>f.At=recorded.AddTicks(-1)));
        f.At=recorded; // Deliberate generated same-host rollback at the actual commit gate.
        using(var db=f.Database.CreateDbContext()){Assert.Empty(db.DerivedAssets);Assert.Single(db.ProcessingLeases);Assert.Equal("approved",db.CatalogPromotions.Single().Status);}
        using(var db=f.Database.CreateDbContext()){Assert.Empty(db.DerivedAssets);Assert.Single(db.ProcessingLeases);Assert.Empty(db.History.Where(x=>x.Action==CatalogPromotionCompletionContract.AuditAction));}
        var completed=await service.CompleteAdmin(admin,default);
        Assert.Equal("completed",completed.Status);
        await Assert.ThrowsAsync<InvalidDataException>(()=>service.CompleteAdmin(admin,default));
        using(var db=f.Database.CreateDbContext()){var audit=Assert.Single(db.History.Where(x=>x.Action==CatalogPromotionCompletionContract.AuditAction));Assert.Equal(ExecutionContract.Serialize(admin),audit.Detail);}

        await f.Connection!.Disconnect(true,default);Assert.Null(f.Connection.ActiveInstalledRequestSha256);
        f.At=f.Provision.Plan.ExpiresUtc.AddHours(1);
        var replay=await Dynamic(f).Complete(f.CopyId,signed);
        Assert.Equal(completed.OutputCopyId,replay.OutputCopyId);
        Assert.Equal(bytes,File.ReadAllBytes(file));Assert.Throws<InvalidDataException>(()=>Dynamic(f,"0123456789ab").Applies(f.CopyId));
        await app.StopAsync();
    }
    [Theory]
    [InlineData(-250,true)][InlineData(250,true)]
    [InlineData(-1001,false)][InlineData(20000,false)]
    public async Task OrdinaryPromotionCrossHostCancellationOrderingDoesNotReleaseBeyondBound(int observedOffsetMs,bool accepted)
    {
        if(!OperatingSystem.IsLinux())return;
        using var f=await PromotionFixture.Create(ordinaryDestination:true);f.Options.CatalogPromotion=null;
        var request=OrdinaryRequest(f);f.Options.Roots=[];var service=Dynamic(f);
        await using var app=await OrdinaryPromotionHost(f,service);
        int port=new Uri(app.Urls.Single()).Port;
        var authority=await OrdinaryCatalogPromotionAdmin.ProvisionAsync(request,f.Database.Home,PromotionContainer[..12],port,default);
        f.At=DateTimeOffset.UtcNow;
        // Separate host plan issuance from the intentionally skewed later observations.
        await Task.Delay(1250);
        f.At=DateTimeOffset.UtcNow;await service.Approve(f.CopyId,f.Approval);
        // Deliberate generated cross-clock observations, not native attestation.
        // A real exact ordinary immutable cancellation request is still required.
        var observation=Admission(request,authority,CatalogPromotionNativeAdmissionContract.Cancel) with
        {ObservedUtc=observedOffsetMs>0?DateTimeOffset.UtcNow.AddMilliseconds(observedOffsetMs):f.At.AddMilliseconds(observedOffsetMs)};
        if(accepted)
        {
            var receipt=await CatalogPromotionNativeAdmission.AdmitAsync(observation,f.Database.Home,PromotionContainer[..12],port,default);
            Assert.Equal(CatalogPromotionNativeAdmissionContract.Cancel,receipt.Action);
            Assert.Equal(D(observation),receipt.RequestSha256);Assert.Equal(receipt,(await CatalogPromotionNativeAdmission.AdmitAsync(observation,f.Database.Home,PromotionContainer[..12],port,default)));
        }
        else await Assert.ThrowsAsync<InvalidDataException>(()=>CatalogPromotionNativeAdmission.AdmitAsync(observation,f.Database.Home,PromotionContainer[..12],port,default));
        using(var db=f.Database.CreateDbContext())
        {
            Assert.Equal(accepted?1:0,db.CatalogPromotionNativeAdmissions.Count());
            Assert.Equal(accepted?0:1,db.ProcessingLeases.Count());
            Assert.Empty(db.DerivedAssets);
            Assert.Equal(accepted?0:1,await Deployment.UnresolvedPromotions(db));
        }
        await app.StopAsync();
    }

    [Theory]
    [InlineData(-250,true)][InlineData(250,true)]
    [InlineData(-1001,false)][InlineData(1001,false)]
    public async Task OrdinaryPromotionCrossHostSignedCompletionOrderingPreservesOriginalTimestamps(int offsetMs,bool accepted)
    {
        if(!OperatingSystem.IsLinux())return;
        using var f=await PromotionFixture.Create(ordinaryDestination:true);f.Options.CatalogPromotion=null;
        var request=OrdinaryRequest(f);f.Options.Roots=[];var service=Dynamic(f);
        await using var app=await OrdinaryPromotionHost(f,service);
        int port=new Uri(app.Urls.Single()).Port;
        var authority=await OrdinaryCatalogPromotionAdmin.ProvisionAsync(request,f.Database.Home,PromotionContainer[..12],port,default);
        f.At=DateTimeOffset.UtcNow;
        // Separate host plan issuance from the intentionally skewed later observations.
        await Task.Delay(1250);
        f.At=DateTimeOffset.UtcNow;await service.Approve(f.CopyId,f.Approval);
        var startRequest=Admission(request,authority,CatalogPromotionNativeAdmissionContract.Start);
        // With guest ahead of host, the earlier Windows no-start observation
        // must still precede the later Windows publication on its own clock.
        if(offsetMs<0)startRequest=startRequest with{ObservedUtc=startRequest.ObservedUtc.AddMilliseconds(-500)};
        var started=await CatalogPromotionNativeAdmission.AdmitAsync(startRequest,f.Database.Home,PromotionContainer[..12],port,default);
        f.At=started.AcceptedUtc.AddMilliseconds(100);
        // Guest-ahead case: host publication appears earlier than native start.
        // Guest-behind case: host observation appears later than guest acceptance.
        var verified=offsetMs<0?started.AcceptedUtc.AddMilliseconds(offsetMs):f.At.AddMilliseconds(offsetMs);
        var signed=f.Signed(modify:x=>x with{VerifiedUtc=verified});
        var admin=Completion(f,request,authority,started,signed) with{ObservedUtc=verified};
        if(accepted)
        {
            var backwardsHostSigned=f.Signed(modify:x=>x with{VerifiedUtc=startRequest.ObservedUtc.AddTicks(-1)});
            var backwardsHost=Completion(f,request,authority,started,backwardsHostSigned);
            await Assert.ThrowsAsync<InvalidDataException>(()=>service.CompleteAdmin(backwardsHost,default));
            var result=await service.CompleteAdmin(admin,default);Assert.Equal("completed",result.Status);
            Assert.Equal(result.OutputCopyId,(await service.Complete(f.CopyId,signed)).OutputCopyId);
        }
        else await Assert.ThrowsAsync<InvalidDataException>(()=>service.CompleteAdmin(admin,default));
        using(var db=f.Database.CreateDbContext())
        {
            var row=Assert.Single(db.CatalogPromotions);
            Assert.Equal(accepted?"completed":"approved",row.Status);
            Assert.Equal(accepted?0:1,db.ProcessingLeases.Count());
            Assert.Equal(accepted?1:0,db.DerivedAssets.Count());
            Assert.Equal(accepted?0:1,await Deployment.UnresolvedPromotions(db));
            if(accepted)
            {
                Assert.Equal(ExecutionContract.Serialize(signed),row.SignedPublicationJson);
                Assert.Equal(f.At.UtcDateTime,row.AcceptedUtc);
                var readback=Assert.Single(db.History,x=>x.Action==CatalogPromotionCompletionContract.AuditAction);
                Assert.Equal(ExecutionContract.Serialize(admin),readback.Detail);
            }
        }
        await app.StopAsync();
    }

    [Fact]
    public async Task OrdinaryPromotionPrivateCompletionSocketActualCrossProcess()
    {
        if(!OperatingSystem.IsLinux())return;
        using var f=await PromotionFixture.Create(ordinaryDestination:true);f.Options.CatalogPromotion=null;
        var request=OrdinaryRequest(f);f.Options.Roots=[];var service=Dynamic(f);
        var app=await OrdinaryPromotionHost(f,service,privateSocket:true);
        var instance=app.Services.GetRequiredService<OrdinaryCatalogAuthorityService>().Instance;
        string directory="/tmp/lpc-"+instance.CatalogInstanceId;
        try
        {
            int port=new Uri(app.Urls.Single()).Port;
            var authority=await OrdinaryCatalogPromotionAdmin.ProvisionAsync(request,f.Database.Home,PromotionContainer[..12],port,default);
        f.At=DateTimeOffset.UtcNow;
            await service.Approve(f.CopyId,f.Approval);
            var started=await CatalogPromotionNativeAdmission.AdmitAsync(Admission(request,authority,CatalogPromotionNativeAdmissionContract.Start),f.Database.Home,PromotionContainer[..12],port,default);
            f.At=DateTimeOffset.UtcNow.AddSeconds(1);
            var admin=Completion(f,request,authority,started,f.Signed());
            Assert.Equal(UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute,File.GetUnixFileMode(directory));
            Assert.Equal(UnixFileMode.UserRead|UnixFileMode.UserWrite,File.GetUnixFileMode(directory+"/socket"));
            await Assert.ThrowsAsync<InvalidDataException>(()=>CatalogPromotionCompletionAdmin.Exchange(instance,admin with{Authority=authority with{ContainerId=new string('a',64)}},default));
            await Assert.ThrowsAsync<InvalidDataException>(()=>CatalogPromotionCompletionAdmin.Exchange(instance,admin with{ExpectedRevision=2},default));
            using(var db=f.Database.CreateDbContext()){Assert.Empty(db.DerivedAssets);Assert.Single(db.ProcessingLeases);}
            var completed=await CompleteAcrossProcess(instance,admin);
            Assert.Equal("completed",completed.Status);
            await Assert.ThrowsAsync<InvalidDataException>(()=>CatalogPromotionCompletionAdmin.Exchange(instance,admin,default));
            using(var db=f.Database.CreateDbContext()){var audit=Assert.Single(db.History.Where(x=>x.Action==CatalogPromotionCompletionContract.AuditAction));Assert.Equal(ExecutionContract.Serialize(admin),audit.Detail);}
        }
        finally{await app.StopAsync();await app.DisposeAsync();}
        Assert.False(Directory.Exists(directory));
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task OrdinaryPromotionSameFolderRenewalCannotRevivePriorGeneration(bool approvedBeforeRevoke)
    {
        if(!OperatingSystem.IsLinux())return;
        using var f=await PromotionFixture.Create(ordinaryDestination:true);f.Options.CatalogPromotion=null;
        var request=OrdinaryRequest(f);f.Options.Roots=[];var service=Dynamic(f);
        await using var app=await OrdinaryPromotionHost(f,service);int port=new Uri(app.Urls.Single()).Port;
        var authority=await OrdinaryCatalogPromotionAdmin.ProvisionAsync(request,f.Database.Home,PromotionContainer[..12],port,default);
        f.At=DateTimeOffset.UtcNow;
        var old=f.AccessRequest!;string oldSha=InstalledReviewAccess.Digest(old);
        Assert.Equal(oldSha,authority.ReviewAccessRequestSha256);
        Assert.Equal(oldSha,(await service.Preview(f.CopyId)).ReviewAccessRequestSha256);
        CatalogPromotionNativeAdmissionReceipt? started=null;
        if(approvedBeforeRevoke)
        {
            await service.Approve(f.CopyId,f.Approval);
            started=await CatalogPromotionNativeAdmission.AdmitAsync(Admission(request,authority,CatalogPromotionNativeAdmissionContract.Start),f.Database.Home,PromotionContainer[..12],port,default);
        }
        await f.Connection!.Disconnect(true,default);Assert.Null(f.Connection.ActiveInstalledRequestSha256);
        Assert.Equal("review-required",(await service.Preview(f.CopyId)).Status);
        var now=DateTimeOffset.UtcNow;string token=H('b');
        var profile=old.Profile with{AccessId=Id(),TokenSha256=DerivedMedia.Digest(token),IssuedUtc=now,ExpiresUtc=now.AddMinutes(8)};
        var next=old with{Profile=profile,ProfileSha256=InstalledReviewAccess.Digest(profile)};
        var renewal=new InstalledReviewAccessRenewalRequest(1,InstalledReviewAccess.RenewalScope,next,old.Profile.AccessId,oldSha,1);
        await OrdinaryReviewAccessAdmin.RenewAsync(renewal,InstalledReviewAccess.Digest(renewal),f.Database.Home,PromotionContainer[..12],port,default);
        Assert.True(await f.Connection.AuthorizeWorkerAsync(profile.ApiOrigin,"Bearer "+token,default));
        await f.Connection.Connect(profile.Folder,default);
        Assert.Equal(InstalledReviewAccess.Digest(next),f.Connection.ActiveInstalledRequestSha256);
        Assert.NotEqual(oldSha,f.Connection.ActiveInstalledRequestSha256);
        var current=await f.Review.VerifyCandidateSelection(new(ExecutionContract.Serialize(request.History.Selection),request.History.SelectionSha256),default);
        Assert.Equal(request.History.SelectionSha256,current.SelectionSha256); // same exact source, different durable access generation
        var stale=await service.Preview(f.CopyId);Assert.Equal("review-required",stale.Status);Assert.False(stale.ApprovalAllowed);
        Assert.Equal(oldSha,stale.ReviewAccessRequestSha256);
        await Assert.ThrowsAsync<InvalidDataException>(()=>service.Approve(f.CopyId,f.Approval));
        if(approvedBeforeRevoke)
        {
            f.At=DateTimeOffset.UtcNow.AddSeconds(1);await Assert.ThrowsAsync<InvalidDataException>(()=>service.Complete(f.CopyId,f.Signed()));
            var admin=Completion(f,request,authority,started!,f.Signed());
            await Assert.ThrowsAsync<InvalidDataException>(()=>service.CompleteAdmin(admin,default));
        }
        using(var db=f.Database.CreateDbContext())
        {Assert.Empty(db.DerivedAssets);Assert.Equal(2,db.Assets.Count());Assert.Equal(approvedBeforeRevoke,db.ProcessingLeases.Any());}
        await app.StopAsync();
    }

    [Theory]
    [InlineData("root")][InlineData("root-alias")][InlineData("stale")][InlineData("container")][InlineData("digest")][InlineData("publisher")][InlineData("expiry")]
    [InlineData("old-version")][InlineData("physical")][InlineData("local-evidence")][InlineData("role")][InlineData("path")][InlineData("mapping")][InlineData("destination")][InlineData("promotion")][InlineData("root-id")][InlineData("missing-binding")]
    public async Task OrdinaryPromotionRejectsInvalidProvisionWithoutCreatingNamespace(string fault)
    {
        if(!OperatingSystem.IsLinux())return;
        using var f=await PromotionFixture.Create(ordinaryDestination:true);f.Options.CatalogPromotion=null;
        var request=OrdinaryRequest(f);string hostname=PromotionContainer[..12];
        if(fault=="root")f.Options.Roots=[f.Options.Roots.Single() with{Role="source"}];
        if(fault=="root-alias")f.Options.Roots=[f.Options.Roots.Single() with{Id="unrelated-root"}];
        if(fault=="old-version")request=request with{Version=2,Scope="installed-catalog-promotion-v2"};
        if(fault=="physical")request=request with{DestinationBinding=request.DestinationBinding with{DirectoryIdentitySha256=H('9')}};
        if(fault=="local-evidence")request=request with{LocalEvidence=request.LocalEvidence with{ReceiptDirectoryIdentitySha256=request.LocalEvidence.JournalDirectoryIdentitySha256}};
        if(fault=="role")request=request with{DestinationBinding=request.DestinationBinding with{Role="source"}};
        if(fault=="path")request=request with{DestinationBinding=request.DestinationBinding with{WindowsPath=@"D:\Other"}};
        if(fault=="mapping")request=request with{DestinationBinding=request.DestinationBinding with{MappingSha256=H('e')}};
        if(fault=="destination")request=request with{DestinationBinding=request.DestinationBinding with{Destination="another.mkv"}};
        if(fault=="promotion")request=request with{DestinationBinding=request.DestinationBinding with{PromotionId=Id()}};
        if(fault=="root-id")request=request with{DestinationBinding=request.DestinationBinding with{RootId="library-forged"}};
        if(fault=="missing-binding")request=request with{DestinationBinding=null!};
        if(fault=="stale"){using var db=f.Database.CreateDbContext();db.Titles.Single(x=>x.Id==f.Provision.History.Selection.TitleId).Revision++;db.SaveChanges();}
        if(fault=="container")hostname="0123456789ab";
        if(fault=="digest")request=request with{PlanSha256=H('a')};
        if(fault=="publisher"){using var other=ECDsa.Create(ECCurve.NamedCurves.nistP256);request=request with{PublisherPublicKeySpki=Convert.ToBase64String(other.ExportSubjectPublicKeyInfo())};}
        if(fault=="expiry")
        {
            var plan=request.Plan with{IssuedUtc=request.History.AcceptedUtc,ExpiresUtc=f.At.AddSeconds(-1)};
            request=request with{Plan=plan,PlanSha256=D(plan),DestinationBinding=CatalogPromotionProvisionContract.Destination(plan,D(plan),request.DestinationBinding.WindowsPath)};
        }
        await using var app=await OrdinaryPromotionHost(f,Dynamic(f));int port=new Uri(app.Urls.Single()).Port;
        await Assert.ThrowsAnyAsync<InvalidDataException>(()=>OrdinaryCatalogPromotionAdmin.ProvisionAsync(request,f.Database.Home,hostname,port,default));
        Assert.False(Directory.Exists(Path.Combine(f.Database.Home,OrdinaryCatalogPromotionStorage.RootName)));
        using var database=f.Database.CreateDbContext();Assert.Empty(database.CatalogPromotions);Assert.Empty(database.ProcessingLeases);
        await app.StopAsync();
    }
    [Fact]
    public async Task OrdinaryDestinationBindingCannotBeMintedThroughExplicitConfigOrAliasedRoot()
    {
        using var f=await PromotionFixture.Create(ordinaryDestination:true);
        var request=OrdinaryRequest(f);
        Assert.Equal(request.Plan.LibraryRootId,CatalogPromotionProvisionContract.LibraryRootId(request.DestinationBinding.WindowsPath.ToUpperInvariant()));
        Assert.NotEqual(request.Plan.LibraryRootId,CatalogPromotionProvisionContract.LibraryRootId(@"D:\Different"));
        var authority=CatalogPromotionProvisionContract.Create(request,f.At,InstalledReviewAccess.Digest(f.AccessRequest!));
        var changed=authority with{DestinationBindingSha256=H('e')};
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionProvisionContract.ValidateAuthority(request,changed));
        changed=authority with{RequestSha256=H('e')};
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionProvisionContract.ValidateAuthority(request,changed));
        var alternateCase=request with{DestinationBinding=request.DestinationBinding with{WindowsPath=request.DestinationBinding.WindowsPath.ToUpperInvariant()}};
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionProvisionContract.ValidateAuthority(alternateCase,authority));
        f.Options.CatalogPromotion=f.Provision with{DestinationBinding=request.DestinationBinding};
        // Binding can only originate in protected ordinary create-only store,
        // never arbitrary explicit options/config or HTTP.
        Assert.False(new CatalogPromotionService(f.Options,f.Database,f.Review).Applies(f.CopyId));
    }
    [Theory]
    [InlineData("unmapped-copy")][InlineData("prior-mapping")][InlineData("configured-alias")][InlineData("prior-physical")][InlineData("physical-alias")]
    public async Task OrdinaryDestinationRejectsExistingConflictingRootWithoutConsumingApproval(string fault)
    {
        if(!OperatingSystem.IsLinux())return;
        using var f=await PromotionFixture.Create(ordinaryDestination:true);f.Options.CatalogPromotion=null;
        var request=OrdinaryRequest(f);f.Options.Roots=[];
        new OrdinaryCatalogPromotionStorage(f.Database.Home).Create(request,f.At,InstalledReviewAccess.Digest(f.AccessRequest!));
        using(var db=f.Database.CreateDbContext())
        {
            if(fault=="unmapped-copy")
            {
                var copy=db.Copies.Single(x=>x.Id==200);copy.RootId=request.Plan.LibraryRootId;copy.Role="library";copy.RelativePath="different.mkv";
            }
            if(fault is "prior-mapping" or "prior-physical" or "physical-alias")
            {
                var prior=request.Plan with{PromotionId=Id()};
                if(fault=="prior-mapping")prior=prior with{LibraryRootMappingSha256=H('f')};
                if(fault=="prior-physical")prior=prior with{LibraryDirectoryIdentitySha256=H('8')};
                if(fault=="physical-alias")prior=prior with{LibraryRootId="library-other",LibraryRootMappingSha256=H('8')};
                prior=prior with{Destination=CatalogCandidatePromotionContract.Destination(prior.PromotionId)};
                // An unrelated invented legacy reservation claiming the
                // same root ID but a conflicting stored root mapping.
                db.CatalogPromotions.Add(new(){PromotionId=prior.PromotionId,SourceAssetId=100,SourceCopyId=200,
                    HistorySha256=H('1'),PlanSha256=D(prior),CandidateReceiptSha256=H('3'),LibraryRootId=prior.LibraryRootId,
                    Destination=prior.Destination,HistoryJson="{}",PlanJson=ExecutionContract.Serialize(prior),
                    PublisherPublicKeySpki=request.PublisherPublicKeySpki,ApprovedUtc=f.At.UtcDateTime});
            }
            if(fault=="configured-alias")f.Options.Roots=[new("different-root","Alias","/invented",request.DestinationBinding.WindowsPath,"library")];
            db.SaveChanges();
        }
        var preview=await Dynamic(f).Preview(f.CopyId);
        Assert.Equal("review-required",preview.Status);Assert.False(preview.ApprovalAllowed);
        await Assert.ThrowsAsync<InvalidDataException>(()=>Dynamic(f).Approve(f.CopyId,f.Approval));
        using var check=f.Database.CreateDbContext();
        Assert.False(check.CatalogPromotions.Any(x=>x.SourceCopyId==f.CopyId));Assert.Empty(check.ProcessingLeases);Assert.Empty(check.DerivedAssets);
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task OrdinaryPromotionExplicitNoStartCancellationReleasesOnlyExactLeaseAndIsTerminal(bool expiredAndRevoked)
    {
        if(!OperatingSystem.IsLinux())return;
        using var f=await PromotionFixture.Create(ordinaryDestination:true);f.Options.CatalogPromotion=null;
        var request=OrdinaryRequest(f);f.Options.Roots=[];var service=Dynamic(f);
        await using var app=await OrdinaryPromotionHost(f,service);int port=new Uri(app.Urls.Single()).Port;
        var authority=await OrdinaryCatalogPromotionAdmin.ProvisionAsync(request,f.Database.Home,PromotionContainer[..12],port,default);
        f.At=DateTimeOffset.UtcNow;
        var cancel=Admission(request,authority,CatalogPromotionNativeAdmissionContract.Cancel);
        await Assert.ThrowsAsync<InvalidDataException>(()=>CatalogPromotionNativeAdmission.AdmitAsync(cancel,f.Database.Home,PromotionContainer[..12],port,default)); // no approved row
        await service.Approve(f.CopyId,f.Approval);
        if(expiredAndRevoked){await f.Connection!.Disconnect(true,default);f.At=f.Provision.Plan.ExpiresUtc.AddSeconds(1);}
        cancel=Admission(request,authority,CatalogPromotionNativeAdmissionContract.Cancel);
        foreach(var wrong in new[]{cancel with{JournalEmpty=false},cancel with{ReceiptEmpty=false},cancel with{DestinationAbsent=false},
            cancel with{PartialAbsent=false},cancel with{StagedVerified=false},cancel with{OriginalVerified=false},cancel with{LibraryDirectoryIdentitySha256=H('9')},
            cancel with{LocalEvidence=cancel.LocalEvidence with{ReviewSha256=H('9')}},cancel with{ObservedUtc=DateTimeOffset.UtcNow.AddMinutes(-6)}})
            await Assert.ThrowsAsync<InvalidDataException>(()=>CatalogPromotionNativeAdmission.AdmitAsync(wrong,f.Database.Home,PromotionContainer[..12],port,default));
        using(var db=f.Database.CreateDbContext()){Assert.Single(db.ProcessingLeases);Assert.Empty(db.CatalogPromotionNativeAdmissions);}
        var released=await CatalogPromotionNativeAdmission.AdmitAsync(cancel,f.Database.Home,PromotionContainer[..12],port,default);
        Assert.Equal(CatalogPromotionNativeAdmissionContract.Cancel,released.Action);
        var view=await service.Preview(f.CopyId);Assert.Equal(CatalogPromotionNativeAdmissionContract.Cancel,view.Status);Assert.Equal(1,view.Revision);
        Assert.False(view.ApprovalAllowed);Assert.Null(view.OutputCopyId);Assert.Equal(D(released),view.NativeAdmissionReceiptSha256);
        Assert.Equal(released,await CatalogPromotionNativeAdmission.AdmitAsync(cancel,f.Database.Home,PromotionContainer[..12],port,default));
        await Assert.ThrowsAsync<InvalidDataException>(()=>CatalogPromotionNativeAdmission.AdmitAsync(Admission(request,authority,CatalogPromotionNativeAdmissionContract.Start),f.Database.Home,PromotionContainer[..12],port,default));
        await Assert.ThrowsAsync<InvalidDataException>(()=>service.Approve(f.CopyId,f.Approval));
        await Assert.ThrowsAsync<InvalidDataException>(()=>service.Complete(f.CopyId,f.Signed()));
        using(var db=f.Database.CreateDbContext())
        {
            Assert.Empty(db.ProcessingLeases);Assert.Empty(db.DerivedAssets);Assert.Equal(2,db.Assets.Count());Assert.Single(db.CatalogPromotionNativeAdmissions);
            Assert.Single(db.History.Where(x=>x.Action==CatalogPromotionNativeAdmission.AuditAction(CatalogPromotionNativeAdmissionContract.Cancel)));
            Assert.ThrowsAny<Exception>(()=>db.Database.ExecuteSqlRaw("UPDATE CatalogPromotionNativeAdmissions SET Status='started'"));
            Assert.ThrowsAny<Exception>(()=>db.Database.ExecuteSqlRaw("DELETE FROM CatalogPromotionNativeAdmissions"));
        }
        await app.StopAsync();
    }

    [Fact]
    public async Task OrdinaryPromotionStartReservationCrashCannotReleaseLeaseOrRetry()
    {
        if(!OperatingSystem.IsLinux())return;
        using var f=await PromotionFixture.Create(ordinaryDestination:true);f.Options.CatalogPromotion=null;
        var request=OrdinaryRequest(f);f.Options.Roots=[];var service=Dynamic(f);
        await using var app=await OrdinaryPromotionHost(f,service);int port=new Uri(app.Urls.Single()).Port;
        var authority=await OrdinaryCatalogPromotionAdmin.ProvisionAsync(request,f.Database.Home,PromotionContainer[..12],port,default);
        f.At=DateTimeOffset.UtcNow;
        await service.Approve(f.CopyId,f.Approval);
        var start=Admission(request,authority,CatalogPromotionNativeAdmissionContract.Start);
        var receipt=await CatalogPromotionNativeAdmission.AdmitAsync(start,f.Database.Home,PromotionContainer[..12],port,default);
        Assert.Equal(CatalogPromotionNativeAdmissionContract.Start,receipt.Action);
        // Simulates process loss immediately after the durable start marker,
        // before any media action. Empty-looking journal evidence cannot prove
        // that an already admitted native publisher did not run.
        await Assert.ThrowsAsync<InvalidDataException>(()=>CatalogPromotionNativeAdmission.AdmitAsync(start,f.Database.Home,PromotionContainer[..12],port,default));
        await Assert.ThrowsAsync<InvalidDataException>(()=>CatalogPromotionNativeAdmission.AdmitAsync(Admission(request,authority,CatalogPromotionNativeAdmissionContract.Cancel),f.Database.Home,PromotionContainer[..12],port,default));
        var view=await service.Preview(f.CopyId);Assert.Equal("approved",view.Status);Assert.Equal(CatalogPromotionNativeAdmissionContract.Start,view.NativeAdmissionState);
        using(var db=f.Database.CreateDbContext()){Assert.Single(db.ProcessingLeases);Assert.Empty(db.DerivedAssets);Assert.Single(db.CatalogPromotionNativeAdmissions);}
        await app.StopAsync();
    }

    [Fact]
    public async Task OrdinaryPromotionConcurrentStartAndCancelHasExactlyOneDurableDecision()
    {
        if(!OperatingSystem.IsLinux())return;
        using var f=await PromotionFixture.Create(ordinaryDestination:true);f.Options.CatalogPromotion=null;
        var request=OrdinaryRequest(f);f.Options.Roots=[];var service=Dynamic(f);
        await using var app=await OrdinaryPromotionHost(f,service);int port=new Uri(app.Urls.Single()).Port;
        var authority=await OrdinaryCatalogPromotionAdmin.ProvisionAsync(request,f.Database.Home,PromotionContainer[..12],port,default);
        f.At=DateTimeOffset.UtcNow;
        await service.Approve(f.CopyId,f.Approval);
        async Task<CatalogPromotionNativeAdmissionReceipt?> Try(string action)
        {
            try{return await CatalogPromotionNativeAdmission.AdmitAsync(Admission(request,authority,action),f.Database.Home,PromotionContainer[..12],port,default);}
            catch(Exception ex)when(ex is IOException or InvalidDataException or DbUpdateException or Microsoft.Data.Sqlite.SqliteException){return null;}
        }
        var observations=await Task.WhenAll(Try(CatalogPromotionNativeAdmissionContract.Start),Try(CatalogPromotionNativeAdmissionContract.Cancel));
        using(var db=f.Database.CreateDbContext())
        {
            var marker=Assert.Single(db.CatalogPromotionNativeAdmissions);Assert.Single(observations,x=>x is not null);
            Assert.Equal(marker.Status==CatalogPromotionNativeAdmissionContract.Start,db.ProcessingLeases.Any());
            Assert.Empty(db.DerivedAssets);Assert.Equal(2,db.Assets.Count());
        }
        await app.StopAsync();
    }

    [Fact]
    public async Task OrdinaryPromotionRefusesMalformedAndTornProtectedRecords()
    {
        if(!OperatingSystem.IsLinux())return;
        using var f=await PromotionFixture.Create(ordinaryDestination:true);f.Options.CatalogPromotion=null;var request=OrdinaryRequest(f);
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionProvisionContract.Parse<CatalogPromotionProvisionRequest>(
            System.Text.Encoding.UTF8.GetBytes(ExecutionContract.Serialize(request)+" "),CatalogPromotionProvisionContract.MaximumRequestBytes));
        var storage=new OrdinaryCatalogPromotionStorage(f.Database.Home);storage.Create(request,f.At,InstalledReviewAccess.Digest(f.AccessRequest!));
        var file=Path.Combine(f.Database.Home,OrdinaryCatalogPromotionStorage.RootName,f.CopyId.ToString(),"authority.json");
        File.SetUnixFileMode(file,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.GroupWrite);
        Assert.Throws<InvalidDataException>(()=>Dynamic(f).Applies(f.CopyId));
        File.SetUnixFileMode(file,UnixFileMode.UserRead|UnixFileMode.UserWrite);File.WriteAllText(file,"{}");
        Assert.Throws<InvalidDataException>(()=>Dynamic(f).Applies(f.CopyId));
        File.Delete(file);Assert.Throws<InvalidDataException>(()=>Dynamic(f).Applies(f.CopyId));
        Assert.Throws<InvalidDataException>(()=>storage.Create(request,f.At,InstalledReviewAccess.Digest(f.AccessRequest!)));
    }
}
