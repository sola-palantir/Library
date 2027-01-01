using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Library.Execution;

namespace Library.Api;

// Internal managed controller, one manager-launched private child process.
// No listener, launch path, arbitrary command or API registration here.
// The caller owns durable administration and exact native pairing.
internal sealed record DispatchChildDiagnostics(int ProcessId,int? ExitCode,
    long StderrBytesObserved,bool StderrTruncated,string[] ClassifiedEvents);
internal sealed class ManagedDispatchLaunchException(DispatchChildDiagnostics diagnostics)
    : IOException("Isolated native child launch/hello refused.")
{
    public DispatchChildDiagnostics Diagnostics {get;}=diagnostics;
}
internal enum ManagedDispatchControl { Continue, Cancel, Disconnect }
internal sealed class ManagedCandidateDispatchController : IAsyncDisposable
{
    readonly Process process;
    readonly DispatchChannel channel;
    readonly ECDsa ownKey;
    readonly Task<ChildStderr> stderr;
    readonly string commandSha;
    readonly string invocationSha;
    string? nativeResultSha;
    bool started;
    bool exported;
    readonly byte[] receiptKey;
    public byte[] ReceiptKey=>receiptKey.ToArray();
    public int ProcessId=>process.Id;
    public int ExitCode=>process.ExitCode;
    public DispatchChildDiagnostics? Diagnostics {get;private set;}

    static void Require(bool ok,string detail) { if(!ok)throw new IOException(detail); }
    ManagedCandidateDispatchController(Process process,DispatchChannel channel,ECDsa ownKey,Task<ChildStderr> stderr,
        string commandSha,string invocationSha,byte[] receiptKey)
    {this.process=process;this.channel=channel;this.ownKey=ownKey;this.stderr=stderr;this.commandSha=commandSha;
        this.invocationSha=invocationSha;this.receiptKey=receiptKey.ToArray();}
    // The trusted manager/test launcher supplies its already-started
    // exact process, private redirected pipes, per-launch private controller
    // key and canonical approved installation/invocation identities. No
    // paths or executable arguments are accepted from the transport.
    internal static async Task<ManagedCandidateDispatchController> AcceptLaunchedAsync(Process process,
        ECDsa own,string session,string invocationSha,string commandSha,string installationCommit,string installationTree,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(process);ArgumentNullException.ThrowIfNull(own);
        ExecutionContract.Hash(invocationSha);ExecutionContract.Hash(commandSha);
        Require(process.Id!=Environment.ProcessId&&process.StartInfo.RedirectStandardInput&&
            process.StartInfo.RedirectStandardOutput&&process.StartInfo.RedirectStandardError&&!process.StartInfo.UseShellExecute,
            "Exact private redirected manager-launched child required.");
        var stderr=DrainStderr(process.StandardError.BaseStream);
        var channel=new DispatchChannel(process.StandardOutput.BaseStream,process.StandardInput.BaseStream,session,"controller",own,null);
        try
        {
            var frame=await channel.ReceiveAsync(ct);
            Require(frame.Kind=="hello","Missing authenticated child hello.");
            var hello=frame.Read<DispatchHello>();
            Require(hello.InstallationCommit==installationCommit&&hello.InstallationTree==installationTree,
                "Child installation provenance differs.");
            var pub=Convert.FromBase64String(hello.ReceiptSpki);
            _=NativeReceiptRoundtrip.PublicKeyDigest(pub);
            Require(process.Id!=Environment.ProcessId,"Worker must be another process.");
            return new(process,channel,own,stderr,commandSha,invocationSha,pub);
        }
        catch
        {
            try{process.StandardInput.Close();}catch(IOException){}
            try{using var wait=new CancellationTokenSource(TimeSpan.FromSeconds(10));await process.WaitForExitAsync(wait.Token);}
            catch(OperationCanceledException){if(!process.HasExited)process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}
            var diagnostics=await Capture(process,stderr);
            channel.Dispose();own.Dispose();process.Dispose();
            throw new ManagedDispatchLaunchException(diagnostics);
        }
    }
    private sealed record ChildStderr(long BytesObserved,bool Truncated,string[] Events);
    static async Task<ChildStderr> DrainStderr(Stream stream)
    {
        // Continue draining to avoid blocked child writes, but retain at most
        // 4096 bytes and only exact fixed-format phase/category events. Never
        // include arbitrary stderr, native paths or command/payload strings.
        const int cap=4096;
        byte[] buffer=new byte[1024];
        using var retained=new MemoryStream(cap);
        long total=0;
        while(true)
        {
            int count=await stream.ReadAsync(buffer.AsMemory());
            if(count==0)break;
            total=total>long.MaxValue-count?long.MaxValue:total+count;
            int keep=(int)Math.Min(count,cap-retained.Length);
            if(keep>0)retained.Write(buffer,0,keep);
        }
        var lines=Encoding.ASCII.GetString(retained.ToArray()).Split('\n');
        var events=lines.Take(Math.Max(0,lines.Length-1)).Select(x=>x.TrimEnd('\r'))
            .Where(x=>Regex.IsMatch(x,@"^dispatch-child phase=(local-invocation-preflight|write-hello|receive-start-frame|decode-start-schema|validate-start-binding|recheck-start-inputs|native-execution|recheck-native-result|receive-receipt-challenge|validate-receipt-challenge|native-receipt-reproof|write-signed-receipt|receive-finish) category=(end-of-stream|cancelled|invalid-data|invalid-json|io|cryptographic|argument|win32|other)$",
                RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100))).Take(16).ToArray();
        return new(total,total>cap,events);
    }
    static async Task<DispatchChildDiagnostics> Capture(Process process,Task<ChildStderr> stderr)
    {
        ChildStderr captured;
        try { captured=await stderr.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch(TimeoutException){captured=new(0,true,[]);}
        catch(IOException){captured=new(0,true,[]);}
        return new(process.Id,process.HasExited?process.ExitCode:null,captured.BytesObserved,captured.Truncated,captured.Events);
    }
    async Task CaptureDiagnosticsAsync()
    {
        Diagnostics??=await Capture(process,stderr);
    }

    internal async Task<(TResult? Result,NativeCandidateProgress[] Progress)> RunAsync<TResult>(
        NativeCandidateQueueStore store,NativeCandidateClaimReceipt claim,NativeCandidateResultBinding binding,
        Func<NativeCandidateQueueSnapshot,ManagedDispatchControl>? localControl,CancellationToken ct) where TResult:class
    {
        Require(!started&&claim.JobId==binding.Command.JobId&&claim.ClaimId==binding.ClaimId&&
            claim.WorkerId==binding.Capability.WorkerId&&claim.Revision==binding.ClaimRevision&&
            claim.CommandSha256==commandSha&&ReviewedPpsCandidateContract.Digest(binding.Command)==commandSha&&
            binding.Command.SourceReview.EditorialClockPolicy is null&&binding.Command.DtsDurationPolicy is null,
            "One exact durable approved strict-profile claim required.");
        store.ValidateReceiptChallengeClaim(binding,DateTimeOffset.UtcNow);
        started=true;
        var progress=new NativeCandidateProgressHistory(binding.Command.SourceReview.Review.Source.Observation.Bytes);
        try
        {
            await channel.SendAsync("start",new DispatchStart(binding,commandSha,invocationSha),ct);
            while(true)
            {
                var frame=await ReadUntilStopAsync(store,claim,ct);
                if(frame is null)return(null,progress.Snapshot());
                if(frame.Kind=="progress")
                {
                    var p=frame.Read<NativeCandidateProgress>();
                    progress.ValidateNext(p);
                    var row=store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,p,DateTimeOffset.UtcNow);
                    Require(row.Progress==p&&row.State.Status is "running" or "cancel-requested","Unexpected durable worker progress.");
                    progress.Append(p);
                    var control=row.State.Status=="cancel-requested"?ManagedDispatchControl.Cancel:
                        localControl?.Invoke(row)??ManagedDispatchControl.Continue;
                    Require(control is ManagedDispatchControl.Continue or ManagedDispatchControl.Cancel or ManagedDispatchControl.Disconnect,
                        "Unrecognized local managed stop disposition.");
                    if(control!=ManagedDispatchControl.Continue)
                    {
                        if(control==ManagedDispatchControl.Cancel&&row.State.Status=="running")
                            store.Control(claim.JobId,row.State.Revision,"cancel",DateTimeOffset.UtcNow);
                        await StopClaimAsync(store,claim,control,null,ct);
                        return(null,progress.Snapshot());
                    }
                }
                else if(frame.Kind=="result")
                {
                    if(store.Get(claim.JobId).State.Status=="cancel-requested")
                    {await StopClaimAsync(store,claim,ManagedDispatchControl.Cancel,null,ct);return(null,progress.Snapshot());}
                    Require(progress.Count>=2&&progress.Last?.Phase=="candidate-ready"&&
                        store.Get(claim.JobId).State.Status=="running","Unexpected native result before verified observations or after stop.");
                    var result=frame.Read<TResult>();
                    nativeResultSha=NativeReceiptRoundtrip.Digest(result);
                    return(result,progress.Snapshot());
                }
                else if(frame.Kind is "refusal" or "review")throw new IOException("Native child refused or retained candidate.");
                else throw new IOException("Unexpected native dispatch event.");
            }
        }
        catch
        {
            // Never release an unresolved active slot or automatically retry.
            var snapshot=store.Get(claim.JobId);
            if(snapshot.State.Status is "running" or "cancel-requested")
                store.ReportReview(claim.JobId,claim.ClaimId,claim.WorkerId,"disconnected",DateTimeOffset.UtcNow);
            throw;
        }
    }
    public async Task<NativeSignedReceipt> ExportAsync(NativeCandidateQueueStore store,NativeCandidateClaimReceipt claim,NativeReceiptChallenge challenge,
        Action<string> phase,CancellationToken ct)
    {
        try
        {
        Require(started&&!exported&&nativeResultSha is not null&&challenge.Binding.ClaimId==claim.ClaimId&&
            challenge.InvocationSha256==invocationSha&&ReviewedPpsCandidateContract.Digest(challenge.Binding.Command)==commandSha,
            "Exact prior native result and challenge required.");
        store.ValidateReceiptChallengeClaim(challenge.Binding,DateTimeOffset.UtcNow);
        exported=true;
        await channel.SendAsync("challenge",challenge,ct);
        DispatchHeartbeat? previousHeartbeat=null;
        async Task RequireStillRunning()
        {
            var row=store.Get(claim.JobId);
            if(row.State.Status=="cancel-requested")
            {
                await StopClaimAsync(store,claim,ManagedDispatchControl.Cancel,null,ct);
                throw new OperationCanceledException("Managed candidate stop acknowledged; review required.");
            }
            Require(row.State.Status=="running","Receipt verification claim no longer running.");
        }
        while(true)
        {
            var frame=await ReadUntilStopAsync(store,claim,ct);
            if(frame is null)throw new OperationCanceledException("Managed candidate stop acknowledged; review required.");
            if(frame.Kind=="heartbeat")
            {
                var h=frame.Read<DispatchHeartbeat>();
                // Frame was authenticated by the exact private channel. The
                // durable transaction independently rechecks current authority,
                // exact challenge, ordering and stop state; no contact renewal.
                await RequireStillRunning();
                NativeReceiptVerificationContract.Validate(h,previousHeartbeat,challenge);
                NativeCandidateQueueSnapshot updated;
                var observed=DateTimeOffset.UtcNow;
                try{updated=store.ReportReceiptVerification(challenge,h,observed);}
                catch(Exception) when(store.Get(claim.JobId).State.Status=="cancel-requested")
                {
                    await RequireStillRunning();
                    throw;
                }
                Require(updated.State.Status=="running"&&updated.LastContactUtc==observed&&
                    updated.ReceiptVerification==new NativeReceiptVerificationState(challenge.SessionId,h.Sequence!.Value,h.Phase,observed,challenge.ExpiresUtc),
                    "Receipt verification heartbeat changed job authority or durable observation.");
                if(previousHeartbeat?.Phase!=h.Phase)phase(h.Phase);
                previousHeartbeat=h;
                continue;
            }
            Require(frame.Kind=="receipt","Child did not return exact independently proofed receipt.");
            var receipt=frame.Read<NativeSignedReceipt>();
            await RequireStillRunning();
            Require(previousHeartbeat?.Phase==NativeReceiptVerificationContract.LastPhase,"Receipt arrived before final actual verification heartbeat.");
            NativeReceiptRoundtrip.Verify(receipt,challenge,ReceiptKey,DateTimeOffset.UtcNow);
            Require(receipt.Payload.Proposal.NativeResultSha256==nativeResultSha,
                "Signed receipt differs from the actual observed native result.");
            await RequireStillRunning();
            await channel.SendAsync("finish",new DispatchCancel(challenge.Binding.ClaimId,commandSha),ct);
            await WaitChildAsync(ct,true);
            await CaptureDiagnosticsAsync();
            Require(store.Get(claim.JobId).State.Status=="running","Receipt claim stopped before local acceptance.");
            return receipt;
        }
        }
        catch
        {
            var snapshot=store.Get(claim.JobId);
            if(snapshot.State.Status is "running" or "cancel-requested")
                store.ReportReview(claim.JobId,claim.ClaimId,claim.WorkerId,"disconnected",DateTimeOffset.UtcNow);
            throw;
        }
    }
    // Poll only the exact durable claim while a single authenticated pipe
    // receive is pending. Browser stop does not depend on another encoder
    // progress event. No new receive starts until the pending one is consumed.
    async Task<DispatchMessage?> ReadUntilStopAsync(NativeCandidateQueueStore store,NativeCandidateClaimReceipt claim,CancellationToken ct)
    {
        var pending=channel.ReceiveAsync(ct);
        while(!pending.IsCompleted)
        {
            var tick=Task.Delay(TimeSpan.FromMilliseconds(250),ct);
            if(await Task.WhenAny(pending,tick)==pending)break;
            ct.ThrowIfCancellationRequested();
            if(store.Get(claim.JobId).State.Status=="cancel-requested")
            {
                await StopClaimAsync(store,claim,ManagedDispatchControl.Cancel,pending,ct);
                return null;
            }
        }
        return await pending;
    }

    async Task StopClaimAsync(NativeCandidateQueueStore store,NativeCandidateClaimReceipt claim,
        ManagedDispatchControl control,Task<DispatchMessage>? pending,CancellationToken ct)
    {
        if(control==ManagedDispatchControl.Cancel)
        {
            Require(store.Get(claim.JobId).State.Status=="cancel-requested","Durable cancel request not recorded.");
            await channel.SendAsync("cancel",new DispatchCancel(claim.ClaimId,commandSha),ct);
        }
        else process.StandardInput.Close();
        bool refused=false;
        using(var stopDeadline=CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            stopDeadline.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                for(int i=0;i<1024;i++)
                {
                    var stopped=pending is null?await channel.ReceiveAsync(stopDeadline.Token):
                        await pending.WaitAsync(stopDeadline.Token);
                    pending=null;
                    if(stopped.Kind is "review" or "refusal")
                    {
                        var review=stopped.Read<DispatchReview>();
                        Require(stopped.Kind=="review"&&review.ClaimId==claim.ClaimId&&review.CommandSha256==commandSha&&
                            review.Reason==(control==ManagedDispatchControl.Cancel?"cancelled-unconfirmed":"disconnected"),
                            "Unrelated or unconfirmed signed stop/review response.");
                        refused=true;break;
                    }
                    // Observations or even a receipt racing the stop never
                    // become accepted evidence once the durable stop exists.
                    Require(stopped.Kind is "progress" or "result" or "heartbeat" or "receipt","Unexpected child stop response.");
                }
            }
            catch(EndOfStreamException) when(control==ManagedDispatchControl.Disconnect){refused=true;}
        }
        Require(refused,"No authenticated stop disposition or disconnected pipe.");
        Require(await WaitChildAsync(ct,requireSuccess:false)&&process.ExitCode!=0,
            "Child failed to stop cooperatively or unexpectedly reported success.");
        await CaptureDiagnosticsAsync();
        store.ReportReview(claim.JobId,claim.ClaimId,claim.WorkerId,
            control==ManagedDispatchControl.Cancel?"cancelled-unconfirmed":"disconnected",DateTimeOffset.UtcNow);
    }
    async Task<bool> WaitChildAsync(CancellationToken ct,bool requireSuccess)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try{await process.WaitForExitAsync(limit.Token);}
        catch(OperationCanceledException)
        {
            if(!process.HasExited)process.Kill(entireProcessTree:true);
            await process.WaitForExitAsync();
            if(requireSuccess)throw;
            return false;
        }
        if(requireSuccess)Require(process.ExitCode==0,"Native child did not exit cleanly.");
        return true;
    }
    public async ValueTask DisposeAsync()
    {
        try{process.StandardInput.Close();}
        catch(IOException){}
        try{await WaitChildAsync(CancellationToken.None,false);}
        finally
        {
            await CaptureDiagnosticsAsync();
            channel.Dispose();ownKey.Dispose();process.Dispose();
        }
    }
}
