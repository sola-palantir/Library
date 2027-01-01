using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Library.Api;
using Library.Companion;
using Library.Execution;

// Test-only controller, one private child process, no network listener or
// generic path/command dispatch. The controller alone owns the durable queue.
internal sealed class ManagedDispatchController : IAsyncDisposable
{
    readonly Process process;
    readonly DispatchChannel channel;
    readonly ECDsa ownKey;
    readonly Task stderr;
    readonly string commandSha;
    readonly string invocationSha;
    public byte[] ReceiptKey {get;}
    public int ProcessId=>process.Id;
    public int ExitCode=>process.ExitCode;

    static void Require(bool ok,string detail) { if(!ok)throw new IOException(detail); }
    ManagedDispatchController(Process process,DispatchChannel channel,ECDsa ownKey,Task stderr,
        string commandSha,string invocationSha,byte[] receiptKey)
    {this.process=process;this.channel=channel;this.ownKey=ownKey;this.stderr=stderr;this.commandSha=commandSha;
        this.invocationSha=invocationSha;ReceiptKey=receiptKey;}
    public static async Task<ManagedDispatchController> StartAsync(string home,string tools,string invocationSha,
        string commandSha,CancellationToken ct)
    {
        var exe=Environment.ProcessPath??throw new IOException("Missing exact qualification apphost.");
        Require(Path.GetFileName(exe).Equals("NativeReceiptQualification.exe",StringComparison.OrdinalIgnoreCase),
            "Self-contained qualification apphost required.");
        var own=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string session=Guid.NewGuid().ToString("N");
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=new UTF8Encoding(false)};
        foreach(var arg in new[]{"--dispatch-child",home,tools,invocationSha,commandSha,
            Convert.ToBase64String(own.ExportSubjectPublicKeyInfo()),session})start.ArgumentList.Add(arg);
        var process=Process.Start(start)??throw new IOException("Could not start isolated Companion child.");
        var stderr=DrainStderr(process.StandardError.BaseStream);
        var channel=new DispatchChannel(process.StandardOutput.BaseStream,process.StandardInput.BaseStream,session,"controller",own,null);
        try
        {
            var frame=await channel.ReceiveAsync(ct);
            Require(frame.Kind=="hello","Missing authenticated child hello.");
            var hello=frame.Read<DispatchHello>();
            Require(hello.InstallationCommit==QualificationProvenance.Commit&&hello.InstallationTree==QualificationProvenance.Tree,
                "Child installation provenance differs.");
            var pub=Convert.FromBase64String(hello.ReceiptSpki);
            _=NativeReceiptRoundtrip.PublicKeyDigest(pub);
            Require(process.Id!=Environment.ProcessId,"Worker must be another process.");
            return new(process,channel,own,stderr,commandSha,invocationSha,pub);
        }
        catch
        {
            process.StandardInput.Close();
            try{using var wait=new CancellationTokenSource(TimeSpan.FromSeconds(10));await process.WaitForExitAsync(wait.Token);}
            catch(OperationCanceledException){if(!process.HasExited)process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}
            channel.Dispose();own.Dispose();process.Dispose();throw;
        }
    }
    static async Task DrainStderr(Stream stream)
    {
        // Drain without exposing child-local paths or allowing an unbounded
        // diagnostic buffer. Child emits bounded errors; discard bytes here.
        byte[] buffer=new byte[4096];
        while(await stream.ReadAsync(buffer.AsMemory())!=0){}
    }

    public async Task<(ReviewedPpsCandidateResult? Result,NativeCandidateProgress[] Progress)> RunAsync(
        NativeCandidateQueueStore store,NativeCandidateClaimReceipt claim,NativeCandidateResultBinding binding,
        string mode,CancellationToken ct)
    {
        var progress=new List<NativeCandidateProgress>();
        await channel.SendAsync("start",new DispatchStart(binding,commandSha,invocationSha),ct);
        try
        {
            while(true)
            {
                var frame=await channel.ReceiveAsync(ct);
                if(frame.Kind=="progress")
                {
                    var p=frame.Read<NativeCandidateProgress>();
                    Require(progress.Count<2,"Unexpected progress count.");
                    var row=store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,p,DateTimeOffset.UtcNow);
                    Require(row.Progress==p&&row.State.Status=="running","Unexpected durable worker progress.");
                    progress.Add(p);
                    if(progress.Count==1&&mode!="DISPATCH")
                    {
                        Require(p.Phase=="hashing-source","Cancellation/disconnect gate must be first actual hashing observation.");
                        if(mode=="DISPATCH-CANCEL")
                        {
                            var cancel=store.Control(claim.JobId,row.State.Revision,"cancel",DateTimeOffset.UtcNow);
                            Require(cancel.State.Status=="cancel-requested","Durable cancel request not recorded.");
                            await channel.SendAsync("cancel",new DispatchCancel(claim.ClaimId,commandSha),ct);
                        }
                        else process.StandardInput.Close();
                        // No result may be accepted after cancel or disconnect.
                        // Child may finish first; the parent still retains all reservations.
                        bool refused=false;
                        using(var stopDeadline=CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            stopDeadline.CancelAfter(TimeSpan.FromSeconds(30));
                            try
                            {
                                for(int i=0;i<4;i++)
                                {
                                    var stopped=await channel.ReceiveAsync(stopDeadline.Token);
                                    if(stopped.Kind is "review" or "refusal")
                                    {
                                        var review=stopped.Read<DispatchReview>();
                                        Require(stopped.Kind=="review"&&review.ClaimId==claim.ClaimId&&review.CommandSha256==commandSha&&
                                            review.Reason==(mode=="DISPATCH-CANCEL"?"cancelled-unconfirmed":"disconnected"),
                                            "Unrelated or unconfirmed signed stop/review response.");
                                        refused=true;break;
                                    }
                                    Require(stopped.Kind is "progress" or "result","Unexpected child stop response.");
                                }
                            }
                            catch(EndOfStreamException) when(mode=="DISPATCH-DISCONNECT"){refused=true;}
                        }
                        Require(refused,"No authenticated stop disposition or disconnected pipe.");
                        Require(await WaitChildAsync(ct,requireSuccess:false)&&process.ExitCode!=0,
                            "Child failed to stop cooperatively or unexpectedly reported success.");
                        store.ReportReview(claim.JobId,claim.ClaimId,claim.WorkerId,
                            mode=="DISPATCH-CANCEL"?"cancelled-unconfirmed":"disconnected",DateTimeOffset.UtcNow);
                        return(null,progress.ToArray());
                    }
                }
                else if(frame.Kind=="result")
                {
                    Require(mode=="DISPATCH"&&progress.Count==2,"Unexpected native result before both observations.");
                    return(frame.Read<ReviewedPpsCandidateResult>(),progress.ToArray());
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
        await channel.SendAsync("challenge",challenge,ct);
        while(true)
        {
            var frame=await channel.ReceiveAsync(ct);
            if(frame.Kind=="heartbeat")
            {
                var h=frame.Read<DispatchHeartbeat>();
                Require(h.ClaimId==challenge.Binding.ClaimId&&h.CommandSha256==commandSha&&
                    h.Phase is {Length:>0 and <=128},"Invalid signed native proof phase.");
                phase(h.Phase);
                continue;
            }
            Require(frame.Kind=="receipt","Child did not return exact independently proofed receipt.");
            var receipt=frame.Read<NativeSignedReceipt>();
            NativeReceiptRoundtrip.Verify(receipt,challenge,ReceiptKey,DateTimeOffset.UtcNow);
            await channel.SendAsync("finish",new DispatchCancel(challenge.Binding.ClaimId,commandSha),ct);
            await WaitChildAsync(ct,true);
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
            try{await stderr.WaitAsync(TimeSpan.FromSeconds(5));}catch(TimeoutException){}
            channel.Dispose();ownKey.Dispose();process.Dispose();
        }
    }
}
