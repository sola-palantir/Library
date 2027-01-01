using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;

namespace Library.Companion;

// Dedicated product worker for explicitly reviewed staging recovery.
// No generic invocation, encode, terminal candidate receipt, queue authority,
// archive operation, or new path supplied by private transport frames.
internal static class ManagedRecoveryWorkerEntry
{
    internal sealed record Invocation(WindowsWorkerConfiguration Configuration,
        AbandonedReviewedPpsCompletionReview Review,AbandonedReviewedPpsRecoveryEvidence Recovery,string ToolsRoot);
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false,AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=64
    };
    static void Require([DoesNotReturnIf(false)] bool ok)
    {if(!ok)throw new InvalidDataException("Exact locally approved recovery worker binding required.");}
    static bool Id(string? value)=>Guid.TryParseExact(value,"N",out var id)&&id!=Guid.Empty&&id.ToString("N")==value;
    static string Hash(FileStream f)
    {
        Require(f.Length is >0 and <= (512L<<20));
        f.Position=0;var digest=Convert.ToHexStringLower(SHA256.HashData(f));f.Position=0;return digest;
    }
    static async Task<string> HashMedia(FileStream f,CancellationToken ct)
    {
        Require(f.Length is >0 and <= ReviewedPpsCandidateContract.MaximumSourceBytes);
        f.Position=0;var digest=Convert.ToHexStringLower(await SHA256.HashDataAsync(f,ct));f.Position=0;return digest;
    }
    static byte[] Read(FileStream f,int maximum=524288)
    {
        Require(f.Length>0&&f.Length<=maximum);
        f.Position=0;var bytes=new byte[checked((int)f.Length)];f.ReadExactly(bytes);
        Require(f.ReadByte()==-1);f.Position=0;return bytes;
    }
    static string Digest<T>(T value)=>NativeReceiptRoundtrip.Digest(value);

    internal static Invocation ReadInvocation(byte[] raw,ManagedRecoveryPlan plan)
    {
        Require(raw is {Length:>0 and <=524288}&&Convert.ToHexStringLower(SHA256.HashData(raw))==plan.InvocationBytesSha256);
        var invocation=JsonSerializer.Deserialize<Invocation>(raw,Strict)
            ??throw new InvalidDataException("Missing exact recovery invocation.");
        Require(raw.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(invocation)))&&
            invocation.Review is not null&&invocation.Recovery is not null&&
            invocation.Review.RecoveryReview is not null&&invocation.Configuration is not null&&
            Digest(invocation.Review)==plan.ReviewSha256&&
            invocation.Review.ApprovedRecoveryEvidenceSha256==plan.ApprovedRecoveryEvidenceSha256&&
            Digest(invocation.Recovery)==plan.ApprovedRecoveryEvidenceSha256&&
            Digest(invocation.Review.RecoveryReview.HistoricalCommand)==plan.CommandSha256&&
            ExecutionContract.Serialize(invocation.Review.RecoveryReview.HistoricalCommand)==ExecutionContract.Serialize(plan.Command)&&
            invocation.Review.RecoveryReview.Candidate==plan.HistoricalCandidate);
        Require(AbandonedReviewedPpsCompletionPolicy.ValidateReviewStructure(invocation.Review,invocation.Recovery,
            plan.ReviewSha256)==plan.ReviewSha256);
        return invocation;
    }
    internal static void ValidateStart(ManagedRecoveryStart start,ManagedRecoveryPlan plan,string planSha)
    {
        Require(start is not null&&Id(start.ClaimId)&&start.PlanSha256==planSha&&
            start.CommandSha256==plan.CommandSha256&&start.ReviewSha256==plan.ReviewSha256);
        ManagedRecoveryPlanContract.ValidateStart(plan,planSha,start);
        _=ManagedRecoveryPlanContract.Remaining(plan,DateTimeOffset.UtcNow);
    }
    static void ValidateCancel(DispatchMessage message,ManagedRecoveryStart start)
    {
        Require(message.Kind=="cancel");
        var cancel=message.Read<DispatchCancel>();
        Require(cancel.ClaimId==start.ClaimId&&cancel.CommandSha256==start.CommandSha256);
    }
    internal static void ValidateFinish(ManagedRecoveryFinish finish,ManagedRecoveryStart start,string resultSha)
    {
        Require(finish is not null&&finish.ClaimId==start.ClaimId&&finish.ResultSha256==resultSha);
    }

    internal static async Task<int> RunAsync(string[] args)
    {
        if(args.Length!=5||args[0]!="candidate-recovery-worker"||!OperatingSystem.IsWindows()||!Environment.Is64BitProcess||
            !Console.IsInputRedirected||!Console.IsOutputRedirected)
        {Console.Error.WriteLine("candidate-recovery-worker refused");return 2;}
        try
        {
            string planPath=args[1],planSha=args[2],session=args[4];
            ExecutionContract.Hash(planSha);Require(Id(session));
            byte[] controller=Convert.FromBase64String(args[3]);
            Require(Convert.ToBase64String(controller)==args[3]);_=NativeReceiptRoundtrip.PublicKeyDigest(controller);
            Require(Path.IsPathFullyQualified(planPath)&&Path.GetFullPath(planPath)==planPath);
            using var planScope=new Scope(Path.GetDirectoryName(planPath)!);
            using var planFile=planScope.Read(Path.GetFileName(planPath));
            var plan=ManagedRecoveryPlanContract.ReadApproved(planPath,planSha);
            var planObservation=WindowsPublication.Observe(planFile,true);Require(Hash(planFile)==planSha);
            string? actual=Environment.ProcessPath;
            Require(actual is not null&&actual.Equals(plan.CompanionExecutable,StringComparison.OrdinalIgnoreCase)&&
                Path.GetFileName(actual).Equals("Library.Companion.exe",StringComparison.OrdinalIgnoreCase));
            using var exeScope=new Scope(Path.GetDirectoryName(plan.CompanionExecutable)!);
            using var executable=exeScope.Read(Path.GetFileName(plan.CompanionExecutable));
            using var managerScope=new Scope(Path.GetDirectoryName(plan.ManagerExecutable)!);
            using var manager=managerScope.Read(Path.GetFileName(plan.ManagerExecutable));
            var exeObservation=WindowsPublication.Observe(executable,true);
            var managerObservation=WindowsPublication.Observe(manager,true);
            Require(Hash(executable)==plan.CompanionSha256&&Hash(manager)==plan.ManagerSha256);
            using var invocationScope=new Scope(Path.GetDirectoryName(plan.InvocationPath)!);
            using var invocationFile=invocationScope.Read(Path.GetFileName(plan.InvocationPath));
            var invocationObservation=WindowsPublication.Observe(invocationFile,true);
            byte[] invocationBytes=Read(invocationFile);
            var invocation=ReadInvocation(invocationBytes,plan);
            var historic=invocation.Review.RecoveryReview;
            using var historicalScope=new Scope(Path.GetDirectoryName(historic.HistoricalInvocationPath)!);
            using var historicalFile=historicalScope.Read(Path.GetFileName(historic.HistoricalInvocationPath));
            var historicalObservation=WindowsPublication.Observe(historicalFile,true);
            Require(Hash(historicalFile)==historic.HistoricalInvocationBytesSha256);

            var source=plan.Command.SourceReview.Review.Source;
            var sourceRoot=invocation.Configuration.Roots.Single(r=>r.Id==source.RootId&&r.Role is "source" or "library");
            var stageRoot=invocation.Configuration.Roots.Single(r=>r.Id==plan.Command.TargetRootId&&r.Role=="staging");
            using var sourceScope=new Scope(sourceRoot.Path);
            using var sourceFile=sourceScope.Read(source.RelativePath);
            using var toolsScope=new Scope(invocation.ToolsRoot);
            using var ffmpeg=toolsScope.Read("bin/ffmpeg.exe");using var ffprobe=toolsScope.Read("bin/ffprobe.exe");
            // Keep exact source/tool identities pinned through the returned
            // signed result, but never hold a shared read of the partial
            // while the native recovery core must acquire its exclusive handle.
            Require(WindowsPublication.Observe(sourceFile)==source.Observation);
            using var deadline=new CancellationTokenSource(ManagedRecoveryPlanContract.Remaining(plan,DateTimeOffset.UtcNow));
            ConsoleCancelEventHandler cancel=(_,e)=>{e.Cancel=true;deadline.Cancel();};
            Console.CancelKeyPress+=cancel;
            try
            {
                void CheckLocal()
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    _=ManagedRecoveryPlanContract.Remaining(plan,DateTimeOffset.UtcNow);
                    Require(WindowsPublication.Observe(planFile,true)==planObservation&&Hash(planFile)==planSha&&
                        WindowsPublication.Observe(executable,true)==exeObservation&&Hash(executable)==plan.CompanionSha256&&
                        WindowsPublication.Observe(manager,true)==managerObservation&&Hash(manager)==plan.ManagerSha256&&
                        WindowsPublication.Observe(invocationFile,true)==invocationObservation&&
                        invocationBytes.AsSpan().SequenceEqual(Read(invocationFile))&&
                        WindowsPublication.Observe(historicalFile,true)==historicalObservation&&Hash(historicalFile)==historic.HistoricalInvocationBytesSha256&&
                        WindowsPublication.Observe(sourceFile)==source.Observation&&
                        Hash(ffmpeg)==NativeCandidateSupervision.FfmpegSha256&&Hash(ffprobe)==NativeCandidateSupervision.FfprobeSha256);
                }
                CheckLocal();
                using var transport=ECDsa.Create(ECCurve.NamedCurves.nistP256);
                using var signer=ECDsa.Create(ECCurve.NamedCurves.nistP256);
                byte[] receiptSpki=signer.ExportSubjectPublicKeyInfo();
                using var input=Console.OpenStandardInput();using var output=Console.OpenStandardOutput();
                using var channel=new DispatchChannel(input,output,session,"worker",transport,controller);
                await channel.SendAsync("hello",new DispatchHello(Convert.ToBase64String(transport.ExportSubjectPublicKeyInfo()),
                    Convert.ToBase64String(receiptSpki),plan.InstallationCommit,plan.InstallationTree),deadline.Token);
                var first=await channel.ReceiveAsync(deadline.Token);
                Require(first.Kind=="start");
                var start=first.Read<ManagedRecoveryStart>();
                ValidateStart(start,plan,planSha);CheckLocal();
                using var active=CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                var ct=active.Token;
                using var heartbeatStop=CancellationTokenSource.CreateLinkedTokenSource(ct);
                var reporter=new ManagedRecoveryHeartbeatReporter(start,
                    h=>channel.SendAsync("heartbeat",h,ct).GetAwaiter().GetResult(),ct);
                var control=channel.ReceiveAsync(ct);
                string reason="retained-partial";
                // The worker's only mutable operation is the native PR31
                // approved recovery; final candidate and completion marker
                // are held read-only until the exact authenticated finish.
                Scope? state=null,stage=null;FileStream? lockFile=null,finalFile=null,completedFile=null,oldIntentFile=null,recoveryIntentFile=null,verifiedFile=null;
                async Task<AbandonedReviewedPpsCompletionEvidence> CompleteAndPin()
                {
                    var inspector=new WindowsHevcUnspecifiedOutputInspector(invocation.Configuration,invocation.ToolsRoot);
                    var result=await inspector.CompleteAbandonedReviewedPpsAsync(invocation.Review,invocation.Recovery,
                        new HashSet<string>(StringComparer.Ordinal){plan.ReviewSha256},plan.Reconcile,ct,reporter.Report,reporter.Report);
                    ct.ThrowIfCancellationRequested();
                    Require(AbandonedReviewedPpsCompletionPolicy.ValidateResultStructure(invocation.Review,invocation.Recovery,
                        result,plan.ReviewSha256)==Digest(result));
                    CheckLocal();ct.ThrowIfCancellationRequested();
                    state=new Scope(invocation.Configuration.StateRoot);
                    lockFile=state.ReadExistingExclusiveLock();_=WindowsPublication.Observe(lockFile,true);
                    stage=new Scope(stageRoot.Path);
                    string prefix=ReviewedPpsCandidateContract.JournalPrefix+plan.Command.JobId;
                    string intentName=prefix+".recovery-intent.json",verifiedName=prefix+".recovery-verified.json",marker=prefix+".recovery-completed.json";
                    oldIntentFile=state.Read(prefix+".candidate-intent.json");_=WindowsPublication.Observe(oldIntentFile,true);
                    Require(Hash(oldIntentFile)==historic.IntentSha256);
                    var expectedIntent=AbandonedReviewedPpsCompletionPolicy.CreateIntent(invocation.Review,plan.ReviewSha256);
                    var expectedVerified=AbandonedReviewedPpsCompletionPolicy.VerifyPartial(expectedIntent,invocation.Recovery,invocation.Recovery);
                    recoveryIntentFile=state.Read(intentName);_=WindowsPublication.Observe(recoveryIntentFile,true);
                    verifiedFile=state.Read(verifiedName);_=WindowsPublication.Observe(verifiedFile,true);
                    completedFile=state.Read(marker);_=WindowsPublication.Observe(completedFile,true);
                    Require(Read(recoveryIntentFile,262144).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(expectedIntent)))&&
                        Read(verifiedFile,262144).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(expectedVerified)))&&
                        Read(completedFile,262144).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(result))));
                    Require(!Directory.EnumerateFileSystemEntries(state.Root,"*.journal.partial").Any()&&
                        !File.Exists(state.Resolve(prefix+".candidate-validated.json"))&&!Directory.Exists(state.Resolve(prefix+".candidate-validated.json"))&&
                        !File.Exists(state.Resolve(prefix+".candidate-completed.json"))&&!Directory.Exists(state.Resolve(prefix+".candidate-completed.json"))&&
                        Directory.EnumerateFileSystemEntries(state.Root).Select(Path.GetFileName)
                            .Where(n=>n is not null&&n.StartsWith(prefix+".recovery-",StringComparison.OrdinalIgnoreCase))
                            .ToHashSet(StringComparer.Ordinal).SetEquals(new[]{intentName,verifiedName,marker}));
                    finalFile=stage.Read(result.FinalCandidate.RelativePath);
                    Require(WindowsPublication.Observe(finalFile,true)==result.FinalCandidate.Observation&&
                        await HashMedia(finalFile,ct)==result.FinalCandidate.Sha256&&
                        WindowsPublication.Observe(finalFile,true)==result.FinalCandidate.Observation);
                    Require(!File.Exists(stage.Resolve(plan.HistoricalCandidate.RelativePath))&&
                        !Directory.Exists(stage.Resolve(plan.HistoricalCandidate.RelativePath)));
                    return result;
                }
                async Task KeepContact()
                {
                    try{await reporter.RepeatUntilStoppedAsync(heartbeatStop.Token);}
                    catch{active.Cancel();throw;}
                }
                var periodic=Task.Run(KeepContact);
                var completing=Task.Run(CompleteAndPin,ct);
                bool joined=false;
                async Task JoinHeartbeat(bool ignoreFailure)
                {
                    heartbeatStop.Cancel();
                    try{await periodic;}
                    catch when(ignoreFailure){/* uncertain operation cannot emit result */}
                    finally{joined=true;reporter.Stop();}
                }
                try
                {
                    var winner=await Task.WhenAny(completing,control,periodic);
                    if(winner==control||control.IsCompleted)
                    {
                        reason="disconnected";
                        try{ValidateCancel(await control,start);reason="cancelled-unconfirmed";}
                        finally{active.Cancel();try{await completing;}catch{/* no result */}}
                        await JoinHeartbeat(true);
                        await channel.SendAsync("review",new DispatchReview(start.ClaimId,start.CommandSha256,reason),deadline.Token);
                        return 3;
                    }
                    if(winner==periodic&&!completing.IsCompleted)
                    {
                        active.Cancel();try{await completing;}catch{/* no result */}
                        await periodic;throw new IOException("Recovery contact ended before proof completion.");
                    }
                    var result=await completing;
                    await JoinHeartbeat(false);
                    ct.ThrowIfCancellationRequested();
                    Require(reporter.Last?.Phase is "recovery-hash-after" or "recovery-completed");
                    if(control.IsCompleted)
                    {
                        reason="disconnected";ValidateCancel(await control,start);reason="cancelled-unconfirmed";
                        active.Cancel();await channel.SendAsync("review",new DispatchReview(start.ClaimId,start.CommandSha256,reason),deadline.Token);return 3;
                    }
                    var element=JsonSerializer.SerializeToElement(result,ExecutionContract.Json);
                    string resultSha=Digest(element);
                    Require(resultSha==Digest(result));
                    var unsigned=new ManagedRecoveryResult(start.ClaimId,planSha,resultSha,element,"");
                    var signature=signer.SignData(ManagedRecoveryPlanContract.SignatureBytes(unsigned),HashAlgorithmName.SHA256,
                        DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                    var signed=unsigned with{ReceiptSignature=Convert.ToBase64String(signature)};
                    ManagedRecoveryPlanContract.ValidateResult(plan,start,signed,receiptSpki);
                    CheckLocal();ct.ThrowIfCancellationRequested();
                    await channel.SendAsync("result",signed,ct);
                    reason="disconnected";
                    var finish=await control;
                    if(finish.Kind=="cancel")
                    {
                        ValidateCancel(finish,start);active.Cancel();
                        await channel.SendAsync("review",new DispatchReview(start.ClaimId,start.CommandSha256,"cancelled-unconfirmed"),deadline.Token);
                        return 3;
                    }
                    Require(finish.Kind=="finish");ValidateFinish(finish.Read<ManagedRecoveryFinish>(),start,resultSha);
                    ct.ThrowIfCancellationRequested();
                    return 0;
                }
                catch(Exception)
                {
                    if(control.IsFaulted||control.IsCanceled)reason="disconnected";
                    active.Cancel();
                    try{await completing;}catch{/* no result */}
                    if(!joined)await JoinHeartbeat(true);
                    try{await channel.SendAsync("review",new DispatchReview(start.ClaimId,start.CommandSha256,reason),deadline.Token);}
                    catch{/* EOF/invalid transport retained uncertain */}
                    Console.Error.WriteLine("candidate-recovery-worker refused");return 3;
                }
                finally
                {
                    if(!joined)await JoinHeartbeat(true);
                    finalFile?.Dispose();completedFile?.Dispose();verifiedFile?.Dispose();recoveryIntentFile?.Dispose();oldIntentFile?.Dispose();
                    lockFile?.Dispose();stage?.Dispose();state?.Dispose();
                }
            }
            finally{Console.CancelKeyPress-=cancel;}
        }
        catch(Exception)
        {Console.Error.WriteLine("candidate-recovery-worker refused");return 2;}
    }
}
