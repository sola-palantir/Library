using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;
using Microsoft.Win32.SafeHandles;

namespace Library.Companion;

// Inactive managed execution core. No service, app launch, catalog, listeners,
// DB, frame-provisioned paths, generic signing API or automatic recovery.
// Caller supplies a separately reviewed immutable local invocation and its
// exact digests, installation provenance, private channel and local signer.
public static class ManagedCandidateDispatchWorker
{
    const string InvocationAlgorithm="reviewed-pps-local-full-title-invocation-v1";
    static readonly JsonSerializerOptions StrictJson=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,MaxDepth=64
    };
    static void Require([DoesNotReturnIf(false)] bool condition,string detail)
    {
        if(!condition)throw new IOException("Managed candidate dispatch refused: "+detail);
    }
    static string Digest<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    static bool Id(string? value)=>Guid.TryParseExact(value,"N",out var id)&&id!=Guid.Empty&&id.ToString("N")==value;
    static bool Commit(string? value)=>value is {Length:40}&&value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f')&&value.Any(c=>c!='0');
    static string Hash(FileStream file)
    {
        file.Position=0;var result=Convert.ToHexStringLower(SHA256.HashData(file));file.Position=0;return result;
    }
    static byte[] ReadBytes(FileStream file,int maximum)
    {
        Require(file.Length is >0 && file.Length<=maximum,"bounded exact local invocation JSON required");
        file.Position=0;var bytes=new byte[checked((int)file.Length)];file.ReadExactly(bytes);
        Require(file.ReadByte()==-1,"local invocation JSON changed during pinned read");
        file.Position=0;return bytes;
    }
    static string Absolute(string path)
    {
        Require(!string.IsNullOrWhiteSpace(path)&&Path.IsPathFullyQualified(path),"explicit canonical local path required");
        var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        Require(full==path&&Path.GetPathRoot(full)!=full&&full.Length>=4&&char.IsAsciiLetter(full[0])&&
            full[1]==':'&&full[2]=='\\'&&!full[3..].Contains(':')&&!full.Contains('/'),"canonical local Windows drive path required");
        return full;
    }
    static bool SameOrUnder(string path,string root)=>path.Equals(root,StringComparison.OrdinalIgnoreCase)||
        path.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase);
    internal static string Physical(Scope scope)
    {
        Require(new DriveInfo(Path.GetPathRoot(scope.Root)!).DriveFormat=="NTFS","local NTFS required");
        using var h=CreateFile(scope.Root,0,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
        if(h.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
        var text=new StringBuilder(32768);uint count=FinalPath(h,text,(uint)text.Capacity,1);
        if(count==0)throw new Win32Exception(Marshal.GetLastWin32Error());
        Require(count<text.Capacity&&text.ToString().StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase),
            "canonical local physical volume required");
        return text.ToString().TrimEnd('\\');
    }
    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",EntryPoint="GetFinalPathNameByHandleW",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern uint FinalPath(SafeFileHandle handle,StringBuilder path,uint size,uint flags);

    static void ValidateCancel(DispatchMessage message,NativeCandidateResultBinding binding,string commandSha)
    {
        Require(message.Kind=="cancel","unexpected controller message before result/receipt");
        var cancel=message.Read<DispatchCancel>();
        Require(cancel.ClaimId==binding.ClaimId&&cancel.CommandSha256==commandSha,"cancel does not identify exact claim");
    }

    static void ValidateStart(DispatchStart start,ReviewedPpsCandidateCommand command,string commandSha,string invocationSha,string installationCommit)
    {
        Require(start.CommandSha256==commandSha&&start.InvocationSha256==invocationSha&&
            ExecutionContract.Serialize(start.Binding.Command)==ExecutionContract.Serialize(command),"start differs from locally approved invocation");
        var b=start.Binding;var now=DateTimeOffset.UtcNow;
        Require(Id(b.QueueInstanceId)&&Id(b.ClaimId)&&b.ClaimRevision>0&&b.ClaimedUtc.Offset==TimeSpan.Zero&&
            b.ExpiresUtc.Offset==TimeSpan.Zero&&b.ClaimedUtc<=now&&now<b.ExpiresUtc&&
            b.ExpiresUtc==b.Approval.ExpiresUtc&&b.Capability.InstallationCommit==installationCommit&&
            b.Capability.Profiles.SequenceEqual(new[]{command.Profile})&&
            b.Capability.Roots.SequenceEqual(new[]{new CandidateRootScope(command.SourceReview.Review.Source.RootId,NativeCandidateSupervision.SourceRole),
                new CandidateRootScope(command.TargetRootId,NativeCandidateSupervision.StageRole)}),"start claim provenance, lifetime or exact capability differs");
        NativeCandidateSupervision.ValidateApproval(command,b.Capability,b.Grant,b.Approval,b.ClaimedUtc);
        NativeCandidateSupervision.ValidateApproval(command,b.Capability,b.Grant,b.Approval,now);
    }

    // Only fixed phase and exception type categories may be reported. Never
    // disclose native exception messages, paths, commands or payloads.
    static void Diagnostic(Action<string,string>? report,string phase,Exception error)
    {
        string category=error switch {
            EndOfStreamException=>"end-of-stream",OperationCanceledException=>"cancelled",
            InvalidDataException=>"invalid-data",JsonException=>"invalid-json",
            IOException=>"io",CryptographicException=>"cryptographic",ArgumentException=>"argument",
            Win32Exception=>"win32",_=>"other"};
        try{report?.Invoke(phase,category);}catch{/* observability only */}
    }

    // No caller-owned stream or key is disposed; the exact local launcher owns
    // resources. Each call accepts one immutable command and one fresh claim.
    // Additional checks can only refuse; product/native proof gates remain mandatory.
    public static async Task<int> RunAsync(DispatchChannel channel,byte[] transportSpki,
        NativeReceiptQualificationSigner signer,string invocationPath,NativeReceiptLocalInvocation input,
        string installationCommit,string installationTree,string approvedInvocationSha256,string approvedCommandSha256,
        CancellationToken ct,Action? additionalInputCheck=null,Action<ReviewedPpsCandidateResult>? additionalResultCheck=null,
        Action<string,string>? diagnostic=null,bool boundaryOnly=true,bool fullTitle=false,DateTimeOffset? absoluteExpiry=null)
    {
        string phase="local-invocation-preflight";
        try
        {
            Require(OperatingSystem.IsWindows()&&Environment.Is64BitProcess,"Windows x64 only");
            Require(!fullTitle||(!boundaryOnly&&absoluteExpiry is { } expires&&expires.Offset==TimeSpan.Zero&&expires>DateTimeOffset.UtcNow),"full-title absolute authority required");
            ArgumentNullException.ThrowIfNull(channel);ArgumentNullException.ThrowIfNull(signer);
            Require(Commit(installationCommit)&&Commit(installationTree),"exact pinned installation provenance required");
            ExecutionContract.Hash(approvedInvocationSha256);ExecutionContract.Hash(approvedCommandSha256);
            var invocationSha=approvedInvocationSha256;var commandSha=approvedCommandSha256;
            transportSpki=transportSpki.ToArray();
            _=NativeReceiptRoundtrip.PublicKeyDigest(transportSpki);
            var inv=JsonSerializer.Deserialize<NativeReceiptLocalInvocation>(ExecutionContract.Serialize(input),StrictJson)
                ??throw new IOException("Missing exact reviewed local invocation.");
            invocationPath=Absolute(invocationPath);
            using var invocationScope=new Scope(Path.GetDirectoryName(invocationPath)!);
            var invocationName=Path.GetFileName(invocationPath);
            using var invocationFile=invocationScope.Read(invocationName);
            var invocationObservation=WindowsPublication.Observe(invocationFile,true);
            byte[] invocationBytes=ReadBytes(invocationFile,131072);
            Require(invocationBytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(inv))),
                "exact canonical local invocation bytes differ from independently reviewed input");
            var command=inv.Command;
            ReviewedPpsCandidatePolicy.Validate(command,new HashSet<string>(StringComparer.Ordinal){commandSha});
            // Managed candidate dispatch qualification currently covers the
            // strict reviewed-PPS SDR profiles only; normalized DTS and optional
            // editorial-clock handling require their own managed qualification.
            Require(command.SourceReview.EditorialClockPolicy is null&&command.DtsDurationPolicy is null,
                "managed dispatch optional policies not qualified");
            string bytesSha=Convert.ToHexStringLower(SHA256.HashData(invocationBytes));
            Require(Digest(command)==commandSha&&Digest(new{algorithm=InvocationAlgorithm,sourceCommit=installationCommit,
                tree=installationTree,invocationPath,invocationBytesSha256=bytesSha,commandSha256=commandSha})==invocationSha,
                "invocation bytes/path/install provenance or command digest differs");
            var review=command.SourceReview.Review;
            var configuration=inv.Configuration;
            Require(configuration is not null&&configuration.Roots is {Length:2}&&configuration.Roots.All(r=>r!=null),
                "exact separately approved source and stage roots required");
            var sourceRoot=configuration.Roots.SingleOrDefault(r=>r.Id==review.Source.RootId&&r.Role=="source");
            var stageRoot=configuration.Roots.SingleOrDefault(r=>r.Id==command.TargetRootId&&r.Role=="staging");
            Require(sourceRoot!=null&&stageRoot!=null,"exact source/staging roles differ");
            string source=Absolute(sourceRoot.Path),state=Absolute(configuration.StateRoot),
                stage=Absolute(stageRoot.Path),tools=Absolute(inv.ToolsRoot);
            WindowsMediaWorker.ValidateRoots(configuration);
            using var sourceScope=new Scope(source);using var stateScope=new Scope(state);
            using var stageScope=new Scope(stage);using var toolsScope=new Scope(tools);
            var lexical=new[]{source,state,stage,tools};
            var physical=new[]{Physical(sourceScope),Physical(stateScope),Physical(stageScope),Physical(toolsScope)};
            var invocationPhysical=Physical(invocationScope);
            for(int i=0;i<physical.Length;i++)
            {
                Require(!SameOrUnder(invocationPath,lexical[i])&&!SameOrUnder(invocationPhysical,physical[i]),
                    "invocation must remain outside all reviewed roots");
                for(int j=i+1;j<physical.Length;j++)
                    Require(!SameOrUnder(lexical[i],lexical[j])&&!SameOrUnder(lexical[j],lexical[i])&&
                        !SameOrUnder(physical[i],physical[j])&&!SameOrUnder(physical[j],physical[i]),
                        "reviewed root directories overlap");
            }
            using var sourceFile=sourceScope.Read(review.Source.RelativePath);
            using var ffmpeg=toolsScope.Read("bin/ffmpeg.exe");using var ffprobe=toolsScope.Read("bin/ffprobe.exe");
            void CheckInputs()
            {
                ct.ThrowIfCancellationRequested();
                invocationScope.AssertPinnedRead(invocationName,invocationFile);
                sourceScope.AssertPinnedRead(review.Source.RelativePath,sourceFile);
                toolsScope.AssertPinnedRead("bin/ffmpeg.exe",ffmpeg);toolsScope.AssertPinnedRead("bin/ffprobe.exe",ffprobe);
                Require(WindowsPublication.Observe(sourceFile,true)==review.Source.Observation&&(fullTitle||Hash(sourceFile)==review.Source.Sha256)&&
                    WindowsPublication.Observe(sourceFile,true)==review.Source.Observation&&
                    WindowsPublication.Observe(invocationFile,true)==invocationObservation&&Hash(invocationFile)==bytesSha&&
                    invocationBytes.AsSpan().SequenceEqual(ReadBytes(invocationFile,131072))&&
                    Hash(ffmpeg)==NativeCandidateSupervision.FfmpegSha256&&Hash(ffprobe)==NativeCandidateSupervision.FfprobeSha256,
                    "pinned approved source, invocation or tools changed");
                additionalInputCheck?.Invoke();
            }
            CheckInputs();
            Require(!Directory.EnumerateFileSystemEntries(state).Any()&&!Directory.EnumerateFileSystemEntries(stage).Any(),
                "fresh empty isolated worker state/stage required; no retry or reconciliation");
            phase="write-hello";
            await channel.SendAsync("hello",new DispatchHello(Convert.ToBase64String(transportSpki),
                Convert.ToBase64String(signer.PublicKeySpki),installationCommit,installationTree),ct);
            phase="receive-start-frame";
            var message=await channel.ReceiveAsync(ct);
            Require(message.Kind=="start","only exact start may authorize child");
            phase="decode-start-schema";
            var start=message.Read<DispatchStart>();
            phase="validate-start-binding";
            ValidateStart(start,command,commandSha,invocationSha,installationCommit);
            var binding=start.Binding;
            Require(!fullTitle||binding.ExpiresUtc<=absoluteExpiry&&binding.Grant.ExpiresUtc<=absoluteExpiry,"full-title claim exceeds local approval");
            using var active=CancellationTokenSource.CreateLinkedTokenSource(ct);
            active.CancelAfter(binding.ExpiresUtc-DateTimeOffset.UtcNow);
            var workCt=active.Token;
            bool started=false;string reason="refused";
            // A single pending controller receive remains active both during
            // encoding and while waiting for the post-result challenge. EOF,
            // cancellation, invalid signature or unexpected control all fail closed.
            try
            {
                phase="recheck-start-inputs";
                CheckInputs();
                Require(!Directory.EnumerateFileSystemEntries(state).Any()&&!Directory.EnumerateFileSystemEntries(stage).Any(),"fresh worker roots changed");
                var progress=new NativeCandidateProgressReporter(
                    observation=>channel.SendAsync("progress",observation,workCt).GetAwaiter().GetResult(),
                    workCt,boundaryOnly,review.Source.Observation.Bytes);
                var control=channel.ReceiveAsync(workCt);
                started=true;
                phase="native-execution";
                // Full title hashing and each independent verification phase may
                // take minutes. Re-observe only the last actual non-encoding
                // phase, while the native operation is pending. No authority
                // extension or stale encode FPS is emitted.
                using var progressStop=CancellationTokenSource.CreateLinkedTokenSource(workCt);
                async Task KeepNativeContact()
                {
                    try{await progress.RepeatNonEncodingContactAsync(progressStop.Token);}
                    catch(OperationCanceledException) when(progressStop.IsCancellationRequested){/* normal stop */}
                    catch{active.Cancel();throw;}
                }
                var nativeContact=fullTitle?Task.Run(KeepNativeContact):Task.CompletedTask;
                var run=new WindowsReviewedPpsCandidateWorker(configuration,tools,[commandSha],progress).ExecuteAsync(command,workCt);
                Task firstNative;
                try
                {
                    firstNative=fullTitle?await Task.WhenAny(run,control,nativeContact):await Task.WhenAny(run,control);
                    if(firstNative==nativeContact&&fullTitle&&!run.IsCompleted)
                    {
                        active.Cancel();try{await run;}catch{/* no success */}await nativeContact;
                        throw new IOException("Native contact ended before execution finished.");
                    }
                }
                finally
                {
                    progressStop.Cancel();
                    await nativeContact;
                }
                if(firstNative==control||control.IsCompleted)
                {
                    reason="disconnected";
                    try{ValidateCancel(await control,binding,commandSha);reason="cancelled-unconfirmed";}
                    finally{active.Cancel();try{await run;}catch{/* retained native work, never retried */}}
                    await channel.SendAsync("review",new DispatchReview(binding.ClaimId,commandSha,reason),ct);
                    return 3;
                }
                var result=await run;
                phase="recheck-native-result";
                workCt.ThrowIfCancellationRequested();CheckInputs();
                var observations=progress.Snapshot();
                Require((boundaryOnly?progress.Count==2:progress.Count>=2)&&observations[0].Phase=="hashing-source"&&
                    observations[^1].Phase=="candidate-ready"&&observations[^1].CandidateBytes==result.Output.Bytes&&
                    result.CommandSha256==commandSha&&result.Source==review.Source&&!result.ArchiveEligible&&
                    result.RelativePath==ReviewedPpsCandidateContract.Destination(command)&&
                    !result.OutputProof.ArchiveEligible&&!result.OutputProof.Executable&&
                    Digest(result.SourceProof)==command.SourceProofSha256&&
                    !File.Exists(stageScope.Resolve(result.RelativePath+".partial")),"actual native result or boundary evidence differs");
                ReviewedPpsCandidatePolicy.Match(command,result);
                // Do not expose mutable proof collections from the actual
                // native result to an optional local qualification callback.
                if(additionalResultCheck is not null)
                {
                    var checkCopy=JsonSerializer.Deserialize<ReviewedPpsCandidateResult>(ExecutionContract.Serialize(result),StrictJson)
                        ??throw new IOException("Missing exact result check copy.");
                    additionalResultCheck(checkCopy);
                }
                using(var completed=stageScope.Read(result.RelativePath))
                    Require(WindowsPublication.Observe(completed,true)==result.Output&&(fullTitle||Hash(completed)==result.Sha256)&&
                        WindowsPublication.Observe(completed,true)==result.Output,"completed candidate bytes or identity differ");
                if(control.IsCompleted)
                {
                    reason="disconnected";ValidateCancel(await control,binding,commandSha);reason="cancelled-unconfirmed";
                    active.Cancel();await channel.SendAsync("review",new DispatchReview(binding.ClaimId,commandSha,reason),ct);return 3;
                }
                await channel.SendAsync("result",result,workCt);
                reason="disconnected";
                phase="receive-receipt-challenge";
                var request=await control;
                if(request.Kind=="cancel")
                {
                    ValidateCancel(request,binding,commandSha);active.Cancel();
                    await channel.SendAsync("review",new DispatchReview(binding.ClaimId,commandSha,"cancelled-unconfirmed"),ct);return 3;
                }
                Require(request.Kind=="challenge","exactly one post-result challenge required");
                phase="validate-receipt-challenge";
                var challenge=request.Read<NativeReceiptChallenge>();
                Require(ExecutionContract.Serialize(challenge.Binding)==ExecutionContract.Serialize(binding)&&
                    challenge.InvocationSha256==invocationSha&&challenge.InstallationTree==installationTree&&
                    challenge.PublicKeySha256==NativeReceiptRoundtrip.PublicKeyDigest(signer.PublicKeySpki),
                    "challenge differs from exact local command, claim, installation or signer");
                NativeReceiptRoundtrip.ValidateChallenge(challenge,DateTimeOffset.UtcNow);
                Require(fullTitle?challenge.ReceiptLifetimePolicy==NativeReceiptVerificationContract.LongLifetimePolicy&&challenge.ExpiresUtc<=absoluteExpiry:challenge.ReceiptLifetimePolicy is null,"receipt policy differs from local plan scope");
                reason="retained-partial";
                // Heartbeats share the EXISTING challenge expiry and active
                // claim lifetime. They are contact only; never renew authority.
                using var exportLifetime=CancellationTokenSource.CreateLinkedTokenSource(workCt);
                var remaining=challenge.ExpiresUtc-DateTimeOffset.UtcNow;
                if(remaining<=TimeSpan.Zero)throw new IOException("Receipt challenge expired.");
                exportLifetime.CancelAfter(remaining);
                using var timerStop=CancellationTokenSource.CreateLinkedTokenSource(exportLifetime.Token);
                var heartbeat=new NativeReceiptHeartbeatReporter(challenge,
                    h=>channel.SendAsync("heartbeat",h,exportLifetime.Token).GetAwaiter().GetResult(),exportLifetime.Token);
                async Task KeepContact()
                {
                    try{await heartbeat.RepeatUntilStoppedAsync(timerStop.Token);}
                    catch{exportLifetime.Cancel();throw;}
                }
                // One pending signed controller receive throughout native
                // proof and finish. Join the timer before any receipt/review.
                var stop=channel.ReceiveAsync(workCt);
                phase="native-receipt-reproof";
                var periodic=Task.Run(KeepContact);
                var exporting=signer.ExportAsync(invocationPath,installationCommit,installationTree,
                    invocationSha,commandSha,challenge,exportLifetime.Token,heartbeat.ReportPhase);
                NativeSignedReceipt signed;
                bool periodicJoined=false;
                async Task JoinHeartbeat(bool ignoreFailure)
                {
                    timerStop.Cancel();
                    try{await periodic;}
                    catch when(ignoreFailure){/* uncertainty already prevents receipt */}
                    finally{periodicJoined=true;heartbeat.Stop();}
                }
                try
                {
                    var first=await Task.WhenAny(exporting,stop,periodic);
                    if(first==stop||stop.IsCompleted)
                    {
                        reason="disconnected";
                        try{ValidateCancel(await stop,binding,commandSha);reason="cancelled-unconfirmed";}
                        finally{active.Cancel();try{await exporting;}catch{/* no receipt is emitted */}}
                        await JoinHeartbeat(ignoreFailure:true);
                        await channel.SendAsync("review",new DispatchReview(binding.ClaimId,commandSha,reason),ct);return 3;
                    }
                    if(first==periodic&&!exporting.IsCompleted)
                    {
                        exportLifetime.Cancel();
                        try{await exporting;}catch{/* preserve periodic or expiry refusal */}
                        await periodic;
                        throw new IOException("Receipt verification heartbeat ended before native proof.");
                    }
                    signed=await exporting;
                    await JoinHeartbeat(ignoreFailure:false);
                    Require(heartbeat.Last?.Phase==NativeReceiptVerificationContract.LastPhase,"Final actual receipt hash verification phase missing.");
                }
                finally
                {
                    if(!periodicJoined)await JoinHeartbeat(ignoreFailure:true);
                }
                CheckInputs();workCt.ThrowIfCancellationRequested();exportLifetime.Token.ThrowIfCancellationRequested();
                if(stop.IsCompleted)
                {
                    reason="disconnected";ValidateCancel(await stop,binding,commandSha);active.Cancel();
                    await channel.SendAsync("review",new DispatchReview(binding.ClaimId,commandSha,"cancelled-unconfirmed"),ct);return 3;
                }
                Require(signed.Payload.Proposal.NativeResultSha256==Digest(result),"fresh signed receipt does not bind exact native result");
                phase="write-signed-receipt";
                NativeReceiptRoundtrip.ValidateChallenge(challenge,DateTimeOffset.UtcNow);
                await channel.SendAsync("receipt",signed,exportLifetime.Token);
                // No native work after receipt flush. Require the exact signed
                // controller acknowledgement before a clean child exit.
                reason="disconnected";
                phase="receive-finish";
                var finish=await stop;
                if(finish.Kind=="cancel")
                {
                    ValidateCancel(finish,binding,commandSha);active.Cancel();
                    await channel.SendAsync("review",new DispatchReview(binding.ClaimId,commandSha,"cancelled-unconfirmed"),ct);return 3;
                }
                Require(finish.Kind=="finish","exact signed controller finish required");
                var done=finish.Read<DispatchCancel>();
                Require(done.ClaimId==binding.ClaimId&&done.CommandSha256==commandSha,"finish differs from exact claim");
                active.Cancel();
                return 0;
            }
            catch(Exception error)
            {
                Diagnostic(diagnostic,phase,error);
                active.Cancel();
                // Do not reveal source paths or native diagnostics across this
                // bounded channel. The controller retains the unresolved slot.
                if(started&&reason=="refused")reason="retained-partial";
                try{await channel.SendAsync(started?"review":"refusal",new DispatchReview(binding.ClaimId,commandSha,reason),ct);}
                catch{/* disconnected controller already means uncertainty */}
                return 3;
            }
        }
        catch(Exception error)
        {
            Diagnostic(diagnostic,phase,error);
            return 2;
        }
    }
}
