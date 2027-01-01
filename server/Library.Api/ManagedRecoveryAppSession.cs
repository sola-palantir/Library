using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Execution;

namespace Library.Api;

// Isolated one-attempt recovery admission. This is NOT a NativeCandidateQueueStore
// claim and never reads, repairs or releases an ordinary candidate queue slot.
// Every event is write-once. Any pre-existing attempt directory refuses startup;
// validated receipt artifacts remain available for explicit offline review.
internal sealed class ManagedRecoveryAppSession
{
    internal const string StateDirectory="recovery-controller-state";
    const int MaxEvents=32768;
    readonly ManagedRecoveryPlan plan;
    readonly string planPath,planSha,stateRoot;
    readonly object gate=new();
    readonly CancellationTokenSource stopping=new();
    readonly TaskCompletionSource<bool> cancelRequested=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly FileStream stateLock;
    readonly List<string> journalDigests=[];
    string status="queued", previousSha=new string('0',64);
    string? claimId,phase,failureCategory,resultSha256;
    WorkerSource? completedCandidate;
    long revision,events;
    long? sequence;
    DateTimeOffset? lastContactUtc;
    Task? operation;
    bool journalFault;
    static string D<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    static void Require(bool valid,string detail){if(!valid)throw new InvalidDataException("Managed recovery: "+detail);}
    sealed record JournalEvent(long Sequence,string PreviousSha256,string Kind,DateTimeOffset Utc,string PlanSha256,JsonElement Payload);

    ManagedRecoveryAppSession(ManagedRecoveryPlan plan,string path,string sha,string root,FileStream stateLock)
        =>(this.plan,planPath,planSha,stateRoot,this.stateLock)=(plan,path,sha,root,stateLock);

    internal static ManagedRecoveryAppSession Create(LibraryOptions options,string parent)
    {
        Require(OperatingSystem.IsWindows()&&Environment.Is64BitProcess,"isolated Windows x64 required");
        string path=options.CandidateManagedPlanPath??throw new InvalidDataException("Recovery plan missing.");
        string sha=options.CandidateManagedPlanSha256??throw new InvalidDataException("Recovery plan digest missing.");
        Require(path==Path.Combine(parent,ManagedRecoveryPlanContract.PlanName),"exact approved sibling recovery plan required");
        Require(Path.GetFileName(parent).StartsWith(ManagedRecoveryPlanContract.ParentPrefix,StringComparison.Ordinal),"dedicated recovery parent required");
        var plan=ManagedRecoveryPlanContract.ReadApproved(path,sha);
        Require(ManagedRecoveryPlanContract.Remaining(plan,DateTimeOffset.UtcNow)>TimeSpan.Zero,"approved recovery lifetime expired");
        // Shared plan validates roots/package/physical separation. Reserve an
        // independent controller directory only after exact plan verification.
        string root=Path.Combine(parent,StateDirectory);
        Require(!File.Exists(root)&&!Directory.Exists(root),"existing recovery controller attempt requires explicit offline review; no retry");
        for(var directory=new DirectoryInfo(parent);directory is not null;directory=directory.Parent)
            Require(directory.Exists&&(directory.Attributes&FileAttributes.ReparsePoint)==0,"reparse or missing recovery parent");
        Require(!File.Exists(Path.Combine(parent,"catalog"))&&!Directory.Exists(Path.Combine(parent,"catalog")),
            "recovery app requires a fresh isolated catalog");
        Require(Directory.EnumerateFileSystemEntries(parent).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{path,plan.InvocationPath}),
            "recovery parent must contain only the exact approved plan and fixed invocation");
        Directory.CreateDirectory(root);
        Require(!Directory.EnumerateFileSystemEntries(root).Any(),"controller state must be fresh");
        var held=new FileStream(Path.Combine(root,"attempt.lock"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,4096,FileOptions.WriteThrough);
        try
        {
            var instance=new ManagedRecoveryAppSession(plan,path,sha,root,held);
            instance.Append("admitted",new{jobId=plan.Command.JobId,planSha256=sha,commandSha256=plan.CommandSha256,
                plan.ReviewSha256,plan.ApprovedRecoveryEvidenceSha256,plan.InstallationCommit,plan.InstallationTree,plan.Reconcile});
            return instance;
        }
        catch{held.Dispose();throw;}
    }

    // All mutation while gate held. Neither a failed journal write nor a
    // torn record grants authority to retry. The directory itself is the
    // prior-attempt tombstone on any restart.
    void Append<T>(string kind,T value)
    {
        Require(!journalFault&&events<MaxEvents,"journal unavailable or event budget exhausted");
        try
        {
            Require((File.GetAttributes(stateRoot)&FileAttributes.ReparsePoint)==0,"recovery journal root changed");
            var payload=JsonSerializer.SerializeToElement(value,ExecutionContract.Json);
            var row=new JournalEvent(events,previousSha,kind,DateTimeOffset.UtcNow,planSha,payload);
            byte[] bytes=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(row));
            Require(bytes.Length<=1024*1024,"recovery journal event byte budget exceeded");
            string path=Path.Combine(stateRoot,$"{events:D5}.json");
            using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
            {file.Write(bytes);file.Flush(true);}
            previousSha=Convert.ToHexStringLower(SHA256.HashData(bytes));journalDigests.Add(previousSha);events++;
        }
        catch{journalFault=true;throw;}
    }
    void CheckJournal()
    {
        try
        {
            var actual=Directory.EnumerateFileSystemEntries(stateRoot).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
            Require(actual.Count==events+1&&actual.Remove("attempt.lock"),"unexpected recovery controller journal entries");
            for(int i=0;i<journalDigests.Count;i++)
            {
                string name=$"{i:D5}.json";
                Require(actual.Remove(name),"missing exact recovery controller journal event");
                string path=Path.Combine(stateRoot,name);
                Require((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))==0,"unsafe recovery journal event");
                using var read=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                Require(read.Length is >0 and <=1024*1024&&Convert.ToHexStringLower(SHA256.HashData(read))==journalDigests[i],
                    "recovery controller journal event changed");
            }
            Require(actual.Count==0,"unexpected recovery controller state");
        }
        catch{journalFault=true;throw;}
    }
    internal object View(string token)
    {
        lock(gate)
        {
            if(status=="recovery-completed"&&!journalFault)CheckJournal();
            return new {mode="managed-recovery",label="Administrator-approved staged recovery (separate from normal queue)",controlToken=token,
                jobs=Array.Empty<object>(),recovery=new {
                    jobId=plan.Command.JobId,command=plan.Command,commandSha256=plan.CommandSha256,recoveryPlanSha256=planSha,
                    reviewSha256=plan.ReviewSha256,approvedRecoveryEvidenceSha256=plan.ApprovedRecoveryEvidenceSha256,
                    historicalCandidate=plan.HistoricalCandidate,reconcile=plan.Reconcile,approvedFromUtc=plan.ApprovedFromUtc,
                    approvedUntilUtc=plan.ApprovedUntilUtc,status=journalFault?"review-required":status,revision,claimId,phase,sequence,
                    lastContactUtc,completedCandidate=journalFault?null:completedCandidate,resultSha256=journalFault?null:resultSha256,
                    failureCategory=journalFault?"recovery-journal-refused":failureCategory,
                    launchAllowed=!journalFault&&status=="queued"&&!stopping.IsCancellationRequested&&DateTimeOffset.UtcNow<plan.ApprovedUntilUtc,
                    cancelAllowed=!journalFault&&(status is "queued" or "running"),origin="abandoned-verified-partial-recovery",terminalReceiptEligible=false,executable=false,archiveEligible=false
                }};
        }
    }
    internal void Start(string jobId,long expectedRevision,string commandSha,string recoveryPlanSha)
    {
        lock(gate)
        {
            Require(!journalFault&&!stopping.IsCancellationRequested&&status=="queued"&&expectedRevision==revision&&
                jobId==plan.Command.JobId&&commandSha==plan.CommandSha256&&recoveryPlanSha==planSha,"only one exact current approved recovery may launch");
            Require(ManagedRecoveryPlanContract.Remaining(plan,DateTimeOffset.UtcNow)>TimeSpan.Zero,"approved recovery lifetime expired");
            CheckJournal();
            var id=Guid.NewGuid().ToString("N");
            // Durably consume attempt before process creation. No retry, even
            // if process launch fails or the process dies before its hello.
            Append("claimed",new{claimId=id,revision=checked(revision+1),commandSha256=commandSha,recoveryPlanSha256=planSha});
            claimId=id;revision++;status="running";
            var start=new ManagedRecoveryStart(planSha,id,plan.CommandSha256,plan.ReviewSha256);
            operation=Task.Run(()=>RunAsync(start));
        }
    }
    internal void Cancel(string jobId,long expectedRevision)
    {
        lock(gate)
        {
            Require(!journalFault&&jobId==plan.Command.JobId&&expectedRevision==revision&&(status is "queued" or "running"),
                "stale or unsupported recovery cancel");
            string next=status=="queued"?"cancelled":"cancel-requested";
            Append(next,new{claimId,revision=checked(revision+1)});
            revision++;status=next;
            cancelRequested.TrySetResult(true);
        }
    }

    static async Task<bool> Drain(Stream stream)
    {
        // Only recognize the exact bounded fixed refusal emitted by the pinned
        // worker and Manager relay; never persist raw output or private paths.
        byte[] buffer=new byte[4096],line=new byte[128];int used=0;bool overflow=false,refused=false;
        int count;
        while((count=await stream.ReadAsync(buffer))>0)
            for(int i=0;i<count;i++)
            {
                byte value=buffer[i];
                if(value==10)
                {
                    if(!overflow&&Encoding.ASCII.GetString(line,0,used).TrimEnd('\r')=="candidate-recovery-worker refused")refused=true;
                    used=0;overflow=false;
                }
                else if(used<line.Length)line[used++]=value;else overflow=true;
            }
        return refused;
    }
    static async Task StopChild(Process child,Task stderr)
    {
        try{child.StandardInput.Close();}catch(IOException){}
        try{using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(30));await child.WaitForExitAsync(limit.Token);}
        catch(OperationCanceledException){if(!child.HasExited)child.Kill(entireProcessTree:true);await child.WaitForExitAsync();}
        try{await stderr.WaitAsync(TimeSpan.FromSeconds(5));}catch(TimeoutException){}
    }

    async Task RunAsync(ManagedRecoveryStart start)
    {
        Process? child=null;Task<bool>? stderr=null;
        try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            deadline.CancelAfter(ManagedRecoveryPlanContract.Remaining(plan,DateTimeOffset.UtcNow));
            var ct=deadline.Token;
            var refreshed=ManagedRecoveryPlanContract.ReadApproved(planPath,planSha);
            Require(D(refreshed)==D(plan),"approved recovery plan changed");
            using var planPin=ManagedCandidateAppPlanContract.OpenVerifiedFile(planPath,planSha);
            using var invocationPin=ManagedCandidateAppPlanContract.OpenVerifiedFile(plan.InvocationPath,plan.InvocationBytesSha256);
            using var managerPin=ManagedCandidateAppPlanContract.OpenVerifiedFile(plan.ManagerExecutable,plan.ManagerSha256);
            using var companionPin=ManagedCandidateAppPlanContract.OpenVerifiedFile(plan.CompanionExecutable,plan.CompanionSha256);
            using var own=ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string session=Guid.NewGuid().ToString("N");
            var info=new ProcessStartInfo(plan.ManagerExecutable){UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=new UTF8Encoding(false)};
            foreach(var arg in new[]{"candidate-recovery-session",planPath,planSha,Convert.ToBase64String(own.ExportSubjectPublicKeyInfo()),session})
                info.ArgumentList.Add(arg);
            ct.ThrowIfCancellationRequested();
            lock(gate)Require(status=="running"&&!journalFault,"recovery cancelled before launch");
            child=Process.Start(info)??throw new IOException("Approved recovery manager launch refused.");
            stderr=Drain(child.StandardError.BaseStream);
            lock(gate)Append("manager-launched",new{claimId=start.ClaimId});
            using var channel=new DispatchChannel(child.StandardOutput.BaseStream,child.StandardInput.BaseStream,session,"controller",own,null);
            using(var helloDeadline=CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                helloDeadline.CancelAfter(TimeSpan.FromSeconds(60));
                var message=await channel.ReceiveAsync(helloDeadline.Token);
                Require(message.Kind=="hello","missing authenticated recovery hello");
                var hello=message.Read<DispatchHello>();
                Require(hello.InstallationCommit==plan.InstallationCommit&&hello.InstallationTree==plan.InstallationTree,
                    "recovery child installation differs");
                byte[] receiptSpki=Convert.FromBase64String(hello.ReceiptSpki);
                _=NativeReceiptRoundtrip.PublicKeyDigest(receiptSpki);
                lock(gate)
                {
                    Require(status=="running"&&!journalFault,"recovery cancelled before authenticated start");
                    Append("authenticated-hello",new{session,claim=start,receiptSpki=hello.ReceiptSpki,
                        hello.InstallationCommit,hello.InstallationTree});
                }
                await channel.SendAsync("start",start,ct);
                bool sentCancel=false;
                DateTimeOffset? stopBy=null;
                for(int i=0;i<MaxEvents-8;i++)
                {
                    ct.ThrowIfCancellationRequested();
                    // Only one pending signed receive. Cancellation wakes up
                    // even if native proof work produces no phase changes.
                    var read=channel.ReceiveAsync(ct);
                    if(!sentCancel&&await Task.WhenAny(read,cancelRequested.Task)==cancelRequested.Task)
                    {
                        sentCancel=true;stopBy=DateTimeOffset.UtcNow.AddSeconds(30);
                        await channel.SendAsync("cancel",new DispatchCancel(start.ClaimId,plan.CommandSha256),ct);
                    }
                    var remainingStop=stopBy is {} by?by-DateTimeOffset.UtcNow:TimeSpan.Zero;
                    var frame=stopBy is not null
                        ? await read.WaitAsync(remainingStop>TimeSpan.Zero?remainingStop:TimeSpan.Zero,ct)
                        : await read;
                    if(frame.Kind=="heartbeat")
                    {
                        var heartbeat=frame.Read<ManagedRecoveryHeartbeat>();
                        ManagedRecoveryPlanContract.ValidateHeartbeat(start,heartbeat,sequence??0);
                        lock(gate)
                        {
                            Require((status is "running" or "cancel-requested")&&!journalFault,"recovery no longer active");
                            Append("phase",heartbeat);
                            sequence=heartbeat.Sequence;phase=heartbeat.Phase;lastContactUtc=DateTimeOffset.UtcNow;revision++;
                        }
                    }
                    else if(frame.Kind=="review"||frame.Kind=="refusal")
                    {
                        var review=frame.Read<DispatchReview>();
                        Require(review.ClaimId==start.ClaimId&&review.CommandSha256==plan.CommandSha256,
                            "unrelated recovery refusal");
                        throw new IOException("Native recovery retained for review.");
                    }
                    else if(frame.Kind=="result")
                    {
                        var result=frame.Read<ManagedRecoveryResult>();
                        var final=ManagedRecoveryPlanContract.ValidateResult(plan,start,result,receiptSpki);
                        lock(gate)
                        {
                            // A result racing a durable cancellation can never
                            // establish success. Do not send finish acceptance.
                            Require(status=="running"&&!journalFault&&sequence is >0&&(phase is "recovery-hash-after" or "recovery-completed"),
                                "recovery result arrived after cancel or before exact final native phase");
                            CheckJournal();
                            Append("signed-result-pending-clean-exit",result);
                        }
                        await channel.SendAsync("finish",new ManagedRecoveryFinish(start.ClaimId,result.ResultSha256),ct);
                        using(var clean=CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            clean.CancelAfter(TimeSpan.FromSeconds(30));
                            await child.WaitForExitAsync(clean.Token);
                        }
                        Require(child.ExitCode==0,"recovery child did not exit cleanly");
                        await stderr.WaitAsync(TimeSpan.FromSeconds(5));
                        Require(child.StandardOutput.BaseStream.ReadByte()==-1,"unexpected trailing child output");
                        Require(final.RootId==plan.HistoricalCandidate.RootId&&final.Sha256==plan.HistoricalCandidate.Sha256&&
                            final.Observation==plan.HistoricalCandidate.Observation&&
                            final.RelativePath==ReviewedPpsCandidateContract.Destination(plan.Command),"Recovered candidate identity differs.");
                        lock(gate)
                        {
                            Require(status=="running"&&!journalFault&&!stopping.IsCancellationRequested&&DateTimeOffset.UtcNow<plan.ApprovedUntilUtc,
                                "current exact recovery authority expired or cancelled before acceptance");
                            CheckJournal();
                            Append("accepted-staged-recovery",new{claimId=start.ClaimId,result.ResultSha256,finalCandidate=final,cleanExitCode=child.ExitCode,
                                terminalReceiptEligible=false,executable=false,archiveEligible=false});
                            completedCandidate=final;resultSha256=result.ResultSha256;status="recovery-completed";revision++;
                        }
                        return;
                    }
                    else throw new InvalidDataException("Unexpected recovery child frame.");
                }
                throw new IOException("Recovery heartbeat event budget exhausted.");
            }
        }
        catch(Exception error)
        {
            lock(gate)
            {
                failureCategory=error switch{OperationCanceledException=>"recovery-stopped-or-expired",
                    InvalidDataException=>"recovery-proof-or-contract-refused",IOException=>"recovery-io-refused",
                    _=>"recovery-refused"};
                if(status is "running" or "cancel-requested")
                {
                    try{Append("review-required",new{claimId=start.ClaimId,failureCategory,revision=checked(revision+1)});}
                    catch{journalFault=true;}
                    status="review-required";revision++;
                }
            }
        }
        finally
        {
            if(child is not null)
            {
                try{await StopChild(child,stderr??Task.CompletedTask);}catch{/* retained uncertain attempt cannot retry */}
                lock(gate)
                {
                    if(status=="review-required"&&!journalFault&&child.HasExited)
                        try{Append("manager-exited",new{claimId=start.ClaimId,exitCode=child.ExitCode,workerRefused=stderr?.IsCompletedSuccessfully==true&&stderr.Result});}
                        catch{journalFault=true;}
                }
                child.Dispose();
            }
        }
    }
    internal void Stop()
    {
        stopping.Cancel();
        Task? active;lock(gate)active=operation;
        if(active is not null)try{active.Wait(TimeSpan.FromSeconds(40));}catch{}
        if(active is null||active.IsCompleted)stateLock.Dispose();
    }
}
