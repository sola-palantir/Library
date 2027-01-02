using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Execution;

namespace Library.Api;

// Explicit isolated admin-approved actual native app session. No browser
// grant issuance, plan/path selection, executable input, retry or production
// media activation. One manager-approved generated candidate only.
internal sealed class ManagedCandidateAppSession
{
    sealed record ObservedResult(string CommandSha256,string Profile,WorkerSource Source,string TargetRootId,
        string RelativePath,FileObservation Output,string Sha256,JsonElement SourceProof,JsonElement OutputProof,
        long PeakCommittedBytes,bool ArchiveEligible);
    readonly ManagedCandidateAppPlan plan;
    readonly string planPath,planSha;
    readonly NativeCandidateCapability capability;
    readonly NativeCandidateGrant grant;
    readonly NativeCandidateApproval approval;
    readonly int? supervisedCatalogPort;
    readonly InstalledCandidateSupervisor? candidateSupervisor;
    readonly CancellationTokenSource stopping=new();
    readonly object gate=new();
    Task? operation;
    bool started,pending;
    string? failureCategory;
    DispatchChildDiagnostics? childDiagnostics;
    public NativeCandidateQueueStore Store {get;}
    internal bool IsFullTitle=>ManagedCandidateAppPlanContract.IsFullTitle(plan);
    static string Id()=>Guid.NewGuid().ToString("N");
    static string D<T>(T v)=>NativeReceiptRoundtrip.Digest(v);
    static void Require(bool value,string detail){if(!value)throw new InvalidOperationException(detail);}
    ManagedCandidateAppSession(NativeCandidateQueueStore store,ManagedCandidateAppPlan plan,string path,string sha,
        NativeCandidateCapability capability,NativeCandidateGrant grant,NativeCandidateApproval approval,int? catalogPort,InstalledCandidateSupervisor? supervisor) =>
        (Store,this.plan,planPath,planSha,this.capability,this.grant,this.approval,supervisedCatalogPort,candidateSupervisor)=(store,plan,path,sha,capability,grant,approval,catalogPort,supervisor);
    internal static ManagedCandidateAppSession Create(LibraryOptions options,string parent,int? supervisorCatalogPort=null,InstalledCandidateSupervisor? candidateSupervisor=null)
    {
        Require(OperatingSystem.IsWindows()&&Environment.Is64BitProcess,"Native managed candidate qualification requires Windows x64.");
        string path=options.CandidateManagedPlanPath??throw new InvalidOperationException("Approved managed plan missing.");
        string sha=options.CandidateManagedPlanSha256??throw new InvalidOperationException("Approved managed plan digest missing.");
        Require(path==Path.Combine(parent,ManagedCandidateAppPlanContract.PlanName),"Exact local plan must be a sibling of the isolated catalog.");
        var plan=ManagedCandidateAppPlanContract.ReadApproved(path,sha);
        Require(ManagedCandidateAppPlanContract.IsFullTitle(plan)==options.CandidateFullTitleScope,
            "Managed plan scope does not match explicitly isolated app scope.");
        var now=DateTimeOffset.UtcNow;
        var fullTitle=ManagedCandidateAppPlanContract.IsFullTitle(plan);
        if(fullTitle)_=ManagedCandidateAppPlanContract.Remaining(plan,now);
        Require((plan.CatalogSelectionSha256 is not null)==(supervisorCatalogPort is not null),
            "Catalog-bound plans require the installed supervised catalog verification port; legacy unbound plans cannot use it.");
        Require((supervisorCatalogPort is null)==(candidateSupervisor is null),"Actual installed supervisor required.");
        if(supervisorCatalogPort is {} catalogPort)
        {
            candidateSupervisor!.AssertLive();
            Require(candidateSupervisor.Startup.PlanSha256==sha&&candidateSupervisor.Startup.PlanPath==path&&
                candidateSupervisor.Startup.CatalogPort==catalogPort,"Actual supervisor scope differs from plan.");
            InstalledCatalogCurrency.VerifyApproved(plan,sha,catalogPort,candidateSupervisor.Authority,
                candidateSupervisor.Startup.CatalogAuthoritySha256);
            candidateSupervisor.AssertLive();
        }
        now=DateTimeOffset.UtcNow;
        if(fullTitle)_=ManagedCandidateAppPlanContract.Remaining(plan,now);
        var expiry=fullTitle ? plan.ApprovedUntilUtc!.Value : now.AddHours(1);
        if(candidateSupervisor?.Authority.Scope==InstalledCatalogCurrency.Scope&&candidateSupervisor.Authority.ExpiresUtc<expiry)expiry=candidateSupervisor.Authority.ExpiresUtc;
        Require(expiry>now,"Managed approved plan lifetime expired.");
        var fixture=Path.GetDirectoryName(plan.InvocationPath)!;
        Require(Directory.EnumerateFileSystemEntries(parent).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{path,fixture}),
            "Managed qualification scratch must contain only the new approved plan and exact generated fixture; no state reuse.");
        var queueDir=Directory.CreateDirectory(Path.Combine(parent,"controller-state")).FullName;
        var witnessDir=Directory.CreateDirectory(Path.Combine(parent,"admin-witness")).FullName;
        var store=NativeCandidateQueueStore.CreateTerminalQualification(Path.Combine(queueDir,"queue.sqlite"),Path.Combine(witnessDir,"witness.json"));
        var cap=new NativeCandidateCapability(1,Id(),plan.InstallationCommit,NativeCandidateSupervision.FfmpegSha256,
            NativeCandidateSupervision.FfprobeSha256,[plan.Command.Profile],
            [new("source",NativeCandidateSupervision.SourceRole),new("stage",NativeCandidateSupervision.StageRole)]);
        var grant=new NativeCandidateGrant(1,Id(),cap.WorkerId,D(cap),"source","stage",now,expiry);
        var approval=new NativeCandidateApproval(1,Id(),grant.GrantId,plan.CommandSha256,plan.Command.SourceProofSha256,
            NativeCandidateSupervision.HdrAbsent,NativeCandidateSupervision.NativeEvidence,now,grant.ExpiresUtc,D(grant));
        store.Admit(plan.Command,cap,grant,approval,now);
        return new(store,plan,path,sha,cap,grant,approval,supervisorCatalogPort,candidateSupervisor);
    }
    // Historical queue identifier is available only to the authenticated
    // installed catalog-bound workspace. It is not an approval or receipt.
    internal static string? QueueInstanceIdForView(NativeCandidateQueueStore store,bool catalogBound,bool installedSupervisor)
        =>catalogBound&&installedSupervisor?store.InstanceId:null;
    internal object View(string token)
    {
        lock(gate)
        {
            var rows=Store.ListReviews();
            bool fullTitle=ManagedCandidateAppPlanContract.IsFullTitle(plan);
            return new {mode="managed-native",label=candidateSupervisor?.Authority.Scope==InstalledCatalogCurrency.Scope?"Generated installed catalog candidate qualification only (staging only)":candidateSupervisor is not null?"Installed administrator-reviewed strict candidate (staging only)":fullTitle?"Administrator-reviewed strict full-title candidate (isolated staging only)":"Actual generated managed native qualification (staging only)",controlToken=token,
                scope=plan.Scope,approvedFromUtc=plan.ApprovedFromUtc,approvedUntilUtc=plan.ApprovedUntilUtc,
                approvedPlanSha256=fullTitle?planSha:null,catalogSelectionSha256=plan.CatalogSelectionSha256,
                queueInstanceId=QueueInstanceIdForView(Store,fullTitle&&plan.CatalogSelectionSha256 is not null,
                    candidateSupervisor is not null&&supervisedCatalogPort is not null),
                installedQualificationOnly=candidateSupervisor is not null?(bool?)(candidateSupervisor.Authority.Scope==InstalledCatalogCurrency.Scope):null,
                catalogAuthorityScope=candidateSupervisor?.Authority.Scope,
                catalogAuthoritySha256=candidateSupervisor?.Startup.CatalogAuthoritySha256,
                catalogAuthorityExpiresUtc=candidateSupervisor?.Authority.ExpiresUtc,
                launchPending=pending,failureCategory,childDiagnostics,
                jobs=rows.Select(j=>new {
                    jobId=j.Command.JobId,sourceLabel=(fullTitle?"Administrator-reviewed full title ":"Generated native approved ")+(plan.Command.Profile==ReviewedPpsCandidateContract.Cpu?"CPU":"GPU"),
                    sourceSha256=j.Command.SourceReview.Review.Source.Sha256,commandSha256=D(j.Command),
                    sourceProofSha256=j.Command.SourceProofSha256,profile=j.Command.Profile,command=j.Command,snapshot=j.Snapshot,
                    launchAllowed=!started&&j.Snapshot.State.Status=="queued"&&DateTimeOffset.UtcNow<grant.ExpiresUtc,
                    launchPending=pending
                }).ToArray()};
        }
    }
    internal void Start(string jobId,long revision,string commandSha)
    {
        lock(gate)
        {
            Require(!started&&!stopping.IsCancellationRequested&&jobId==plan.Command.JobId&&
                commandSha==plan.CommandSha256,"Only one exact preapproved candidate launch is allowed.");
            Require(DateTimeOffset.UtcNow<grant.ExpiresUtc,"Exact approved plan lifetime expired.");
            if(ManagedCandidateAppPlanContract.IsFullTitle(plan))
                _=ManagedCandidateAppPlanContract.Remaining(plan,DateTimeOffset.UtcNow);
            var claim=ClaimCurrent(Store,jobId,revision,commandSha,capability.WorkerId,()=>
            {
                if(supervisedCatalogPort is {} port)
                {
                    var reviewed=ManagedCandidateAppPlanContract.ReadApproved(planPath,planSha);
                    Require(D(reviewed)==D(plan),"Exact catalog-bound plan changed before claim.");
                    candidateSupervisor!.AssertLive();
                    InstalledCatalogCurrency.VerifyApproved(reviewed,planSha,port,candidateSupervisor.Authority,
                        candidateSupervisor.Startup.CatalogAuthoritySha256,stopping.Token);
                    candidateSupervisor.AssertLive();
                }
                Require(!stopping.IsCancellationRequested,"Managed candidate stopped before claim.");
            },()=>DateTimeOffset.UtcNow);
            // Reserve durably before any process creation. Failed launch is
            // uncertain and never returns to queued or auto retries.
            started=true;pending=true;
            operation=Task.Run(()=>RunAsync(claim));
        }
    }
    // Currency is checked after the exact queued revision is read, before
    // durable CAS/claim authority is consumed. A refused or unavailable
    // catalog leaves queued state untouched. The CAS rechecks revision and
    // expiry at the actual claim timestamp after bounded verification.
    internal static NativeCandidateClaimReceipt ClaimCurrent(NativeCandidateQueueStore store,string jobId,long revision,
        string commandSha,string workerId,Action verifyCurrent,Func<DateTimeOffset> now)
    {
        var snapshot=store.Get(jobId);
        Require(snapshot.State.Status=="queued"&&snapshot.State.Revision==revision&&
            snapshot.State.CommandSha256==commandSha,"Stale or mismatched managed plan revision.");
        verifyCurrent();
        return store.Claim(jobId,revision,workerId,now());
    }
    async Task RunAsync(NativeCandidateClaimReceipt claim)
    {
        ManagedCandidateDispatchController? controller=null;
        try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            bool fullTitle=ManagedCandidateAppPlanContract.IsFullTitle(plan);
            var nowStart=DateTimeOffset.UtcNow;
            var remaining=ManagedCandidateAppPlanContract.Remaining(plan,nowStart);
            if(candidateSupervisor is not null&&grant.ExpiresUtc-nowStart<remaining)remaining=grant.ExpiresUtc-nowStart;
            Require(remaining>TimeSpan.Zero,"Managed approved plan lifetime expired.");
            deadline.CancelAfter(remaining);var ct=deadline.Token;
            var reviewed=ManagedCandidateAppPlanContract.ReadApproved(planPath,planSha);
            Require(D(reviewed)==D(plan),"Reviewed managed launch plan changed.");
            using var planPin=ManagedCandidateAppPlanContract.OpenVerifiedFile(planPath,planSha);
            using var managerPin=ManagedCandidateAppPlanContract.OpenVerifiedFile(plan.ManagerExecutable,plan.ManagerSha256);
            using var companionPin=ManagedCandidateAppPlanContract.OpenVerifiedFile(plan.CompanionExecutable,plan.CompanionSha256);
            var own=ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var session=Id();
            var start=new ProcessStartInfo(plan.ManagerExecutable){UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=new UTF8Encoding(false)};
            foreach(var arg in new[]{"candidate-session",planPath,planSha,Convert.ToBase64String(own.ExportSubjectPublicKeyInfo()),session})
                start.ArgumentList.Add(arg);
            Process child;
            try{ct.ThrowIfCancellationRequested();child=Process.Start(start)??throw new IOException("Approved manager launch refused.");}
            catch{own.Dispose();throw;}
            controller=await ManagedCandidateDispatchController.AcceptLaunchedAsync(child,own,session,
                plan.InvocationSha256,plan.CommandSha256,plan.InstallationCommit,plan.InstallationTree,ct);
            ct.ThrowIfCancellationRequested();
            var now=DateTimeOffset.UtcNow;
            var pairing=new NativeCandidateTerminalPairing(1,Id(),Store.InstanceId,capability,plan.InstallationTree,
                "source","stage",Convert.ToBase64String(controller.ReceiptKey),now,grant.ExpiresUtc);
            // The exact administrator-approved plan is the local authority to
            // provision this one ephemeral key from the private manager launch.
            Store.ProvisionTerminalPairing(pairing,D(pairing),now);
            lock(gate){pending=false;}
            var binding=new NativeCandidateResultBinding(Store.InstanceId,claim.ClaimId,claim.Revision,claim.ClaimedUtc,claim.ExpiresUtc,
                plan.Command,capability,grant,approval);
            var outcome=await controller.RunAsync<ObservedResult>(Store,claim,binding,null,ct);
            if(outcome.Result is null)return; // authenticated stop retained review required
            var result=outcome.Result;
            Require(result.CommandSha256==plan.CommandSha256&&result.Profile==plan.Command.Profile&&result.Source==plan.Command.SourceReview.Review.Source&&
                result.TargetRootId=="stage"&&result.RelativePath==ReviewedPpsCandidateContract.Destination(plan.Command)&&!result.ArchiveEligible,
                "Exact managed result identity differs.");
            now=DateTimeOffset.UtcNow;
            string? lifetimePolicy=fullTitle?NativeReceiptVerificationContract.LongLifetimePolicy:null;
            var maximumReceipt=NativeReceiptVerificationContract.MaximumDuration(lifetimePolicy);
            var receiptExpiry=now+maximumReceipt<grant.ExpiresUtc?now+maximumReceipt:grant.ExpiresUtc;
            Require(receiptExpiry>now,"Approved lifetime expired before independent receipt reproof.");
            var authorization=new NativeCandidateTerminalAuthorization(1,Id(),D(pairing),binding,plan.InvocationSha256,
                now,receiptExpiry,lifetimePolicy);
            var challenge=Store.AuthorizeTerminalReceipt(authorization,D(authorization),now);
            int phases=0;
            var signed=await controller.ExportAsync(Store,claim,challenge,_=>{
                if(Interlocked.Increment(ref phases)>(fullTitle?NativeReceiptVerificationContract.MaximumReports:128))throw new IOException("Native proof phase budget exceeded.");
            },ct);
            var running=Store.Get(claim.JobId);
            var accepted=Store.AcceptTerminalReceipt(ExecutionContract.Serialize(signed),running.State.Revision,DateTimeOffset.UtcNow);
            Require(accepted.State.Status=="candidate-completed"&&accepted.CompletedCandidate is {ArchiveEligible:false,Executable:false},
                "Managed native result was not accepted candidate-only.");
        }
        catch(Exception error)
        {
            lock(gate){failureCategory=error switch {
                OperationCanceledException=>"cancelled-or-stopped",InvalidDataException=>"proof-or-contract-refused",
                ManagedDispatchLaunchException=>"manager-launch-refused",IOException=>"native-io-refused",_=>"managed-candidate-refused"};}
            try
            {
                RetainFailedActiveClaim(Store,claim,ManagedCandidateAppPlanContract.IsFullTitle(plan),DateTimeOffset.UtcNow);
            }
            catch{/* retain reservations; no repair or retry */}
            if(error is ManagedDispatchLaunchException launch)lock(gate){childDiagnostics=launch.Diagnostics;}
        }
        finally
        {
            if(controller is not null)
            {
                try{await controller.DisposeAsync();}
                catch{/* held uncertain state is never repaired automatically */}
                lock(gate){childDiagnostics=controller.Diagnostics;}
            }
            lock(gate){pending=false;}
        }
    }
    // A full-title absolute approval expiry makes ordinary authenticated
    // ReportReview unavailable. Sweep is already the explicit conservative
    // durable expiry mechanism: retain active/source/stage reservations and
    // mark uncertain; never retry, repair, or infer successful cancellation.
    internal static void RetainFailedActiveClaim(NativeCandidateQueueStore store,NativeCandidateClaimReceipt claim,
        bool fullTitle,DateTimeOffset now)
    {
        var row=store.Get(claim.JobId);
        if(row.State.Status is not ("running" or "cancel-requested"))return;
        if(fullTitle&&now>=claim.ExpiresUtc)store.Sweep(now,TimeSpan.FromMinutes(5));
        else store.ReportReview(claim.JobId,claim.ClaimId,claim.WorkerId,"disconnected",now);
    }
    internal void Stop()
    {
        stopping.Cancel();
        Task? active;lock(gate){active=operation;}
        if(active is not null)try{active.Wait(TimeSpan.FromSeconds(40));}catch{}
    }
}
