using System.Security.Cryptography;
using System.Text.Json;
using Library.Api;
using Library.Execution;
using Library.Manager;
using Xunit;

namespace Library.Tests;

public sealed partial class NativeCandidateTerminalTests
{
    static CatalogPromotionAdminReview LocalReview(PromotionFixture fixture)
    {
        var h=fixture.Provision.History;var plan=fixture.Provision.Plan;
        var job=CatalogCandidatePromotionContract.ValidateHistory(h,fixture.Provision.HistorySha256).Payload.Proposal.JobId;
        var copy=new CatalogPromotionLocalCopyPlan(1,plan.PromotionId,job,fixture.Provision.PlanSha256,
            plan.Original,plan.Staged,@"C:\Invented-Promotion-Source",@"D:\Invented-Historical-Stage",
            plan.LibraryRootId,fixture.Options.Roots.Single().WindowsPath,@"C:\Invented-Copy-Journal",plan.LibraryDirectoryIdentitySha256,H('d'));
        return new(h,fixture.Provision.HistorySha256,plan,fixture.Provision.PlanSha256,fixture.Provision.PublisherPublicKeySpki,
            @"C:\Invented-Historical-Workspace\managed-candidate-plan.json",copy,D(copy),@"C:\Invented-Completed-Receipt",H('e'));
    }
    [Fact]
    public async Task ManagerLocalReviewBindsExactCopyRootsHistoryAndSeparateApproval()
    {
        using var f=await PromotionFixture.Create(ordinaryDestination:true);var r=LocalReview(f);
        CatalogPromotionAdminService.ValidateReview(r,D(r),f.At);
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.ValidateReview(r,H('f'),f.At));
        var bad=r with{CopyPlan=r.CopyPlan with{LibraryRoot=@"D:\Changed-Library"}};
        bad=bad with{CopyPlanSha256=D(bad.CopyPlan)};
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.ValidateReview(bad,D(bad),f.At));
        var overlap=r with{ReceiptRoot=r.CopyPlan.LibraryRoot+@"\nested"};
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.ValidateReview(overlap,D(overlap),f.At));
        var wrongIdentity=r with{CopyPlan=r.CopyPlan with{LibraryDirectoryIdentitySha256=H('f')}};
        wrongIdentity=wrongIdentity with{CopyPlanSha256=D(wrongIdentity.CopyPlan)};
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.ValidateReview(wrongIdentity,D(wrongIdentity),f.At));
        var wrongJournal=r with{CopyPlan=r.CopyPlan with{JournalDirectoryIdentitySha256=r.Plan.LibraryDirectoryIdentitySha256}};
        wrongJournal=wrongJournal with{CopyPlanSha256=D(wrongJournal.CopyPlan)};
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.ValidateReview(wrongJournal,D(wrongJournal),f.At));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.ValidateReview(r with{ReceiptDirectoryIdentitySha256=null},D(r with{ReceiptDirectoryIdentitySha256=null}),f.At));
        var wrongJob=r with{CopyPlan=r.CopyPlan with{JobId=Id()}};
        wrongJob=wrongJob with{CopyPlanSha256=D(wrongJob.CopyPlan)};
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.ValidateReview(wrongJob,D(wrongJob),f.At));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.ValidateReview(r,D(r),r.Plan.ExpiresUtc));
        CatalogPromotionAdminService.ValidateReview(r,D(r),r.Plan.ExpiresUtc,false); // historical validation only
    }
    [Fact]
    public async Task ManagerRequiresActualExactApprovedProjectionAndNoOtherState()
    {
        using var f=await PromotionFixture.Create(ordinaryDestination:true);var r=LocalReview(f);
        PromotionCatalogView Convert(CatalogPromotionView view)=>JsonSerializer.Deserialize<PromotionCatalogView>(ExecutionContract.Serialize(view),ExecutionContract.Json)!;
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchView(Convert(f.Service.Preview(f.CopyId).GetAwaiter().GetResult()),r,false));
        var approved=Convert(await f.Service.Approve(f.CopyId,f.Approval));
        CatalogPromotionAdminService.MatchView(approved,r,false);
        CatalogPromotionAdminService.MatchView(approved with{ReviewAccessRequestSha256=H('d')},r,false,H('d'));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchView(approved with{ReviewAccessRequestSha256=H('d')},r,false,H('e')));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchView(approved,r,false,H('d')));
        var started=approved with{ReviewAccessRequestSha256=H('d'),NativeAdmissionState=CatalogPromotionNativeAdmissionContract.Start,NativeAdmissionReceiptSha256=H('b')};
        CatalogPromotionAdminService.MatchView(started,r,false,H('d'),H('b'));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchView(started,r,false,H('d')));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchView(started,r,false,H('d'),H('a')));
        var cancelled=started with{Status=CatalogPromotionNativeAdmissionContract.Cancel,NativeAdmissionState=CatalogPromotionNativeAdmissionContract.Cancel};
        CatalogPromotionAdminService.MatchCancellationView(cancelled,r,H('d'),H('b'));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchCancellationView(started,r,H('d'),H('b')));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchCancellationView(cancelled with{Revision=2},r,H('d'),H('b')));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchView(approved with{Revision=2},r,false));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchView(approved with{Destination=approved.Destination with{Role="source"}},r,false));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchView(approved with{Staged=approved.Staged with{Sha256=H('f')}},r,false));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchView(approved with{PlanSha256=H('f')},r,false));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchView(approved with{ArchiveEligible=true},r,false));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchView(approved,r,true));
        f.At=f.At.AddSeconds(1);var completed=Convert(await f.Service.Complete(f.CopyId,f.Signed()));
        CatalogPromotionAdminService.MatchView(completed,r,true);
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchView(completed,r,false));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchView(completed with{OutputCopyId=completed.SourceCopyId},r,true));
    }
    [Fact]
    public async Task ManagerFixedDockerProvisionRequiresOwnedCurrentCatalogAndCanonicalAuthority()
    {
        using var f=await PromotionFixture.Create(ordinaryDestination:true);var r=LocalReview(f);string installId=Id();
        var installation=new Installation(installId,5082);var volume=$"library-{installId}-{Id()}-data";
        var container=$"library-{installId}-{Id()}-api";string image="sha256:"+H('e');
        var release=new Release("releases/"+Id(),H('a'),"1.0.0",7,image,volume,container);
        string Inspect(string hostname,string stateImage,bool readOnly,string label,string mountedVolume,string hostPort,string[]? env=null,string[]? command=null,string[]? entrypoint=null,string workdir="/app",string user="app")=>
            JsonSerializer.Serialize(new[]{new{Id=PromotionContainer,Name="/"+container,Image=stateImage,
                Config=new{Hostname=hostname,Labels=new Dictionary<string,string>{{"com.library.install",label}},
                    Entrypoint=entrypoint??["dotnet","Library.Api.dll"],Cmd=command??[],WorkingDir=workdir,User=user,
                    Env=env??["Library__ExecutionBackend=windows-worker","Library__DataPath=/data"]},
                State=new{Running=true,Health=new{Status="healthy"}},HostConfig=new{ReadonlyRootfs=readOnly,
                    PortBindings=new Dictionary<string,object>{{"8080/tcp",new[]{new{HostIp="127.0.0.1",HostPort=hostPort}}}}},
                Mounts=new[]{new{Type="volume",Name=mountedVolume,Destination="/data",RW=true}}}});
        string Volume(string label)=>JsonSerializer.Serialize(new[]{new{Name=volume,Labels=new Dictionary<string,string>{{"com.library.install",label}},Driver="local"}});
        string valid=Inspect(PromotionContainer[..12],image,true,installId,volume,"5082");
        var owned=DockerPromotionProvisioner.VerifyInspection(installation,release,valid,Volume(installId));
        var request=CatalogPromotionAdminService.Request(installation,release,owned,r);
        CatalogPromotionProvisionContract.ValidateRequest(request,installId,release.ManifestSha256,owned.Id,volume,image,f.At);
        Assert.Equal(new[]{"exec","-i",owned.Id,"dotnet","/app/Library.Api.dll","--admin-candidate-promotion",installId,release.ManifestSha256,owned.Id,volume,image,D(request)},
            DockerPromotionProvisioner.ExactProvisionArguments(owned,request));
        Assert.Throws<InvalidDataException>(()=>DockerPromotionProvisioner.ExactProvisionArguments(owned,request with{ContainerId=H('a')}));
        var authority=CatalogPromotionProvisionContract.Create(request,f.At,H('d'));
        CatalogPromotionAdminService.ValidateAuthority(request,authority,D(authority));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionProvisionContract.ValidateAuthority(request,authority,H('e')));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionProvisionContract.Create(request,f.At,H('0')));
        Assert.Equal(H('d'),authority.ReviewAccessRequestSha256);
        Assert.Equal(request.Plan.LibraryDirectoryIdentitySha256,request.DestinationBinding.DirectoryIdentitySha256);
        Assert.Equal(new CatalogPromotionLocalEvidenceBinding(D(r),r.CopyPlanSha256,r.CopyPlan.JournalDirectoryIdentitySha256!,r.ReceiptDirectoryIdentitySha256!),request.LocalEvidence);
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionProvisionContract.Create(request with{LocalEvidence=null!},f.At,H('d')));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionProvisionContract.Create(request with{LocalEvidence=request.LocalEvidence with{ReceiptDirectoryIdentitySha256=request.LocalEvidence.JournalDirectoryIdentitySha256}},f.At,H('d')));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.ValidateAuthority(request,authority,H('f')));
        var changed=authority with{PlanSha256=H('f')};
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.ValidateAuthority(request,changed,D(changed)));
        foreach(var wrong in new[]{Inspect("0123456789ab",image,true,installId,volume,"5082"),Inspect(PromotionContainer[..12],"sha256:"+H('1'),true,installId,volume,"5082"),
            Inspect(PromotionContainer[..12],image,false,installId,volume,"5082"),Inspect(PromotionContainer[..12],image,true,Id(),volume,"5082"),
            Inspect(PromotionContainer[..12],image,true,installId,"wrong","5082"),Inspect(PromotionContainer[..12],image,true,installId,volume,"5083"),
            Inspect(PromotionContainer[..12],image,true,installId,volume,"5082",["Library__ExecutionBackend=windows-worker","Library__DataPath=/data","Library__CandidateFullTitleScope=true"]),
            Inspect(PromotionContainer[..12],image,true,installId,volume,"5082",["Library__ExecutionBackend=windows-worker","Library__DataPath=/data","Library__Roots__0__Id=invented"]),
            Inspect(PromotionContainer[..12],image,true,installId,volume,"5082",["Library__ExecutionBackend=windows-worker","Library__DataPath=/data","LIBRARY_CONFIG=/injected"]),
            Inspect(PromotionContainer[..12],image,true,installId,volume,"5082",command:["--Library:ExecutionBackend=linux"]),
            Inspect(PromotionContainer[..12],image,true,installId,volume,"5082",entrypoint:["sh","-c"]),
            Inspect(PromotionContainer[..12],image,true,installId,volume,"5082",workdir:"/other"),
            Inspect(PromotionContainer[..12],image,true,installId,volume,"5082",user:"root")})
            Assert.Throws<InvalidDataException>(()=>DockerPromotionProvisioner.VerifyInspection(installation,release,wrong,Volume(installId)));
        Assert.Throws<InvalidDataException>(()=>DockerPromotionProvisioner.VerifyInspection(installation,release,valid,Volume(Id())));
    }
    [Fact]
    public async Task ManagerStructuralReceiptRequiresExactIndependentSignedNativeEvidence()
    {
        using var f=await PromotionFixture.Create(ordinaryDestination:true);var r=LocalReview(f);string reviewSha=D(r);
        string installId=Id(),volume=$"library-{installId}-{Id()}-data",image="sha256:"+H('e'),container=$"library-{installId}-{Id()}-api";
        var installation=new Installation(installId,5082);var release=new Release("releases/"+Id(),H('a'),"1.0.0",7,image,volume,container);
        var provision=CatalogPromotionAdminService.Request(installation,release,new VerifiedPromotionCatalogContainer(PromotionContainer,image,volume,container),r);
        var authority=CatalogPromotionProvisionContract.Create(provision,f.At,H('d'));string authoritySha=D(authority);
        // Structural invented observations only. No actual native admittance,
        // physical publication, or catalog authority is implied by this test.
        var admission=new CatalogPromotionNativeAdmissionRequest(CatalogPromotionNativeAdmissionContract.Version,CatalogPromotionNativeAdmissionContract.Scope,
            CatalogPromotionNativeAdmissionContract.Start,r.Plan.PromotionId,authority,provision.LocalEvidence,r.Plan.LibraryDirectoryIdentitySha256!,
            r.Plan.Original,r.Plan.Staged,f.At,true,true,true,true,true,true);
        CatalogPromotionNativeAdmissionContract.ValidateRequest(admission,provision,authority,f.At);
        var marker=CatalogPromotionNativeAdmissionContract.CreateReceipt(admission,f.At);
        f.At=f.At.AddSeconds(1);
        var original=f.Signed().Publication;
        var native=new{version=1,promotionId=r.Plan.PromotionId,jobId=r.CopyPlan.JobId,catalogPromotionPlanSha256=r.PlanSha256,
            copyPlanSha256=r.CopyPlanSha256,source=r.Plan.Original,staged=r.Plan.Staged,final=original.Published,
            intentSha256=original.IntentSha256,verifiedSha256=original.VerifiedSha256,completedSha256=original.CompletedSha256,
            independentFinalReadback=true,originalRetained=true,stagedRetained=true,archiveEligible=false,executable=false,
            libraryDirectoryIdentitySha256=r.Plan.LibraryDirectoryIdentitySha256,journalDirectoryIdentitySha256=r.CopyPlan.JournalDirectoryIdentitySha256};
        var signed=f.Signed(modify:x=>x with{NativeCopyEvidenceSha256=D(native)});
        CatalogPromotionAdminReceipt Read(object e,CatalogPromotionSignedPublication publication,string a)=>
            JsonSerializer.Deserialize<CatalogPromotionAdminReceipt>(ExecutionContract.Serialize(new{version=1,reviewSha256=reviewSha,
                authoritySha256=a,nativeEvidence=e,signedPublication=publication,nativeAdmissionRequest=admission,nativeAdmission=marker}),ExecutionContract.Json)!;
        var exact=Read(native,signed,authoritySha);
        CatalogPromotionAdminService.MatchReceipt(exact,r,reviewSha,authoritySha,authority);
        // Guest clock leads host verification by exactly one second;
        // the native start remains tightly bound to the same request.
        var guestAhead=CatalogPromotionNativeAdmissionContract.CreateReceipt(admission,f.At.AddSeconds(1));
        CatalogPromotionAdminService.MatchReceipt(exact with{NativeAdmission=guestAhead},r,reviewSha,authoritySha,authority);
        // Host observation is later in UTC than guest acceptance by exactly
        // one second. Only the explicit ordinary cross-host mode permits it.
        var hostAhead=admission with{ObservedUtc=marker.AcceptedUtc.AddSeconds(1)};
        var laggingGuest=CatalogPromotionNativeAdmissionContract.CreateReceipt(hostAhead,marker.AcceptedUtc,ordinaryCrossClock:true);
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionNativeAdmissionContract.ValidateReceipt(hostAhead,laggingGuest));
        CatalogPromotionNativeAdmissionContract.ValidateRequest(hostAhead,provision,authority,marker.AcceptedUtc,ordinaryCrossClock:true);
        CatalogPromotionAdminService.MatchReceipt(exact with{NativeAdmissionRequest=hostAhead,NativeAdmission=laggingGuest},r,reviewSha,authoritySha,authority);
        var tooLate=hostAhead with{ObservedUtc=hostAhead.ObservedUtc.AddTicks(1)};
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionNativeAdmissionContract.CreateReceipt(tooLate,marker.AcceptedUtc,ordinaryCrossClock:true));
        // Same-host verified cannot precede observed even within tolerance.
        var badSigned=f.Signed(modify:x=>x with{NativeCopyEvidenceSha256=D(native),VerifiedUtc=hostAhead.ObservedUtc.AddTicks(-1)});
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchReceipt(Read(native,badSigned,authoritySha) with{NativeAdmissionRequest=hostAhead,NativeAdmission=laggingGuest},r,reviewSha,authoritySha,authority));
        // Completion retains strict host verification→host observation and
        // separate guest readback acceptance tolerance, never extended expiry.
        CatalogPromotionCompletionRequest Complete(CatalogPromotionNativeAdmissionReceipt m,DateTimeOffset observed,
            CatalogPromotionSignedPublication? publication=null)
        {
            var effective=publication??signed;var p=effective.Publication;
            return new(CatalogPromotionCompletionContract.Version,CatalogPromotionCompletionContract.Scope,r.Plan.PromotionId,
                authority,provision.LocalEvidence,D(m),H('a'),effective,p.Original,p.Staged,p.Published,p.LibraryDirectoryIdentitySha256!,
                p.IntentSha256,p.VerifiedSha256,p.CompletedSha256,observed);
        }
        var admin=Complete(guestAhead,f.At);
        CatalogPromotionCompletionContract.Validate(admin,r.Plan,authority,provision.LocalEvidence,guestAhead,f.At,ordinaryCrossClock:true);
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionCompletionContract.Validate(admin,r.Plan,authority,provision.LocalEvidence,guestAhead,f.At));
        var ahead=Complete(laggingGuest,f.At);
        CatalogPromotionCompletionContract.Validate(ahead,r.Plan,authority,provision.LocalEvidence,laggingGuest,f.At.AddSeconds(-1),ordinaryCrossClock:true);
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionCompletionContract.Validate(ahead,r.Plan,authority,provision.LocalEvidence,laggingGuest,f.At.AddSeconds(-1).AddTicks(-1),ordinaryCrossClock:true));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionCompletionContract.Validate(ahead with{ObservedUtc=f.At.AddTicks(-1)},r.Plan,authority,provision.LocalEvidence,laggingGuest,f.At,ordinaryCrossClock:true));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionCompletionContract.Validate(ahead with{ObservedUtc=r.Plan.ExpiresUtc},r.Plan,authority,provision.LocalEvidence,laggingGuest,r.Plan.ExpiresUtc.AddTicks(-1),ordinaryCrossClock:true));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionCompletionContract.Validate(ahead,r.Plan,authority,provision.LocalEvidence,laggingGuest,r.Plan.ExpiresUtc,ordinaryCrossClock:true));
        // Publication verified on host; guest accepted slightly earlier.
        CatalogCandidatePromotionContract.VerifyPublication(signed,r.Plan,r.PlanSha256,r.PublisherPublicKeySpki,f.At.AddSeconds(-1),ordinaryCrossClock:true);
        Assert.Throws<InvalidDataException>(()=>CatalogCandidatePromotionContract.VerifyPublication(signed,r.Plan,r.PlanSha256,r.PublisherPublicKeySpki,f.At.AddSeconds(-1)));
        Assert.Throws<InvalidDataException>(()=>CatalogCandidatePromotionContract.VerifyPublication(signed,r.Plan,r.PlanSha256,r.PublisherPublicKeySpki,f.At.AddSeconds(-1).AddTicks(-1),ordinaryCrossClock:true));
        var expiredHost=f.Signed(modify:x=>x with{NativeCopyEvidenceSha256=D(native),VerifiedUtc=r.Plan.ExpiresUtc});
        Assert.Throws<InvalidDataException>(()=>CatalogCandidatePromotionContract.VerifyPublication(expiredHost,r.Plan,r.PlanSha256,r.PublisherPublicKeySpki,r.Plan.ExpiresUtc.AddTicks(-1),ordinaryCrossClock:true));
        var expiredObservation=admission with{ObservedUtc=r.Plan.ExpiresUtc};
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionNativeAdmissionContract.ValidateRequest(expiredObservation,provision,authority,r.Plan.ExpiresUtc.AddTicks(-1),ordinaryCrossClock:true));
        // Historical no-start cancellation may occur after the approval
        // expires, provided the exact observation is still fresh.
        var cancelAfter=expiredObservation with{Action=CatalogPromotionNativeAdmissionContract.Cancel};
        CatalogPromotionNativeAdmissionContract.ValidateRequest(cancelAfter,provision,authority,r.Plan.ExpiresUtc.AddSeconds(1),ordinaryCrossClock:true);
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchReceipt(exact with{NativeAdmission=null},r,reviewSha,authoritySha,authority));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchReceipt(exact with{NativeAdmissionRequest=null},r,reviewSha,authoritySha,authority));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchReceipt(exact with{NativeAdmission=marker with{RequestSha256=H('f')}},r,reviewSha,authoritySha,authority));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchReceipt(exact,r,reviewSha,authoritySha,authority with{ReviewAccessRequestSha256=H('f')}));
        var cancellation=admission with{Action=CatalogPromotionNativeAdmissionContract.Cancel};
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchReceipt(exact with{NativeAdmissionRequest=cancellation,
            NativeAdmission=CatalogPromotionNativeAdmissionContract.CreateReceipt(cancellation,marker.AcceptedUtc)},r,reviewSha,authoritySha,authority));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchReceipt(exact with{NativeAdmission=CatalogPromotionNativeAdmissionContract.CreateReceipt(admission,f.At.AddSeconds(1).AddTicks(1))},r,reviewSha,authoritySha,authority));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchReceipt(Read(native,signed,H('b')),r,reviewSha,authoritySha));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchReceipt(Read(native with{stagedRetained=false},signed,authoritySha),r,reviewSha,authoritySha));
        var wrongDirectory=native with{libraryDirectoryIdentitySha256=H('f')};
        var wrongDirectoryReceipt=f.Signed(modify:x=>x with{NativeCopyEvidenceSha256=D(wrongDirectory),LibraryDirectoryIdentitySha256=H('f')});
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchReceipt(Read(wrongDirectory,wrongDirectoryReceipt,authoritySha),r,reviewSha,authoritySha));
        using var foreign=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.MatchReceipt(Read(native,f.Signed(foreign, x=>x with{NativeCopyEvidenceSha256=D(native)}),authoritySha),r,reviewSha,authoritySha));
    }
    [Fact]
    public void PromotionCrossHostClockNeverExtendsFreshnessOrLocalExpiry()
    {
        var t=new DateTimeOffset(2027,1,2,1,0,0,TimeSpan.Zero);var one=TimeSpan.FromSeconds(1);var five=TimeSpan.FromMinutes(5);
        Assert.True(CatalogPromotionCrossHostClock.Ordered(t+one,t));
        Assert.False(CatalogPromotionCrossHostClock.Ordered(t+one+TimeSpan.FromTicks(1),t));
        Assert.False(CatalogPromotionCrossHostClock.Ordered(t.ToOffset(TimeSpan.FromHours(1)),t));
        Assert.True(CatalogPromotionCrossHostClock.Fresh(t+one,t,five));
        Assert.True(CatalogPromotionCrossHostClock.Fresh(t,t+five,five));
        Assert.False(CatalogPromotionCrossHostClock.Fresh(t,t+five+TimeSpan.FromTicks(1),five));
        Assert.False(CatalogPromotionCrossHostClock.Fresh(t+one+TimeSpan.FromTicks(1),t,five));
        Assert.False(CatalogPromotionCrossHostClock.HostInterval(t,t-one,TimeSpan.Zero));
        Assert.False(CatalogPromotionCrossHostClock.HostInterval(t,t+five,-one));
        Assert.True(CatalogPromotionCrossHostClock.HostInterval(t,t+five,five-one));
        Assert.True(CatalogPromotionCrossHostClock.HostInterval(t,t+five,five+one));
        Assert.False(CatalogPromotionCrossHostClock.HostInterval(t,t+five,five-one-TimeSpan.FromTicks(1)));
        Assert.False(CatalogPromotionCrossHostClock.HostInterval(t,t+five,five+one+TimeSpan.FromTicks(1)));
        CatalogPromotionAdminService.RequireHostInterval(t,t+five,five,t+five+TimeSpan.FromTicks(1),true);
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.RequireHostInterval(t,t+five,five,t+five,true));
        Assert.Throws<InvalidDataException>(()=>CatalogPromotionAdminService.RequireHostInterval(t,t+five,five-one-TimeSpan.FromTicks(1),t+five+one,true));
        CatalogPromotionAdminService.RequireHostInterval(t,t+five,five,t+one,false);
    }

}
