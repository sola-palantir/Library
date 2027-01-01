using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Companion;
using Library.Execution;
using Microsoft.Win32.SafeHandles;

internal sealed record DispatchStart(NativeCandidateResultBinding Binding,string CommandSha256,string InvocationSha256);
internal sealed record DispatchCancel(string ClaimId,string CommandSha256);
internal sealed record DispatchReview(string ClaimId,string CommandSha256,string Reason);
internal sealed record DispatchHeartbeat(string ClaimId,string CommandSha256,string Phase);

// Invented local child only. This is not a service or installation entry
// point: no catalog, database, configurable protocol media paths, retries,
// listeners, or generic signing API. stdin/stdout carry private framed messages.
internal static class ManagedDispatchWorker
{
    const string Prefix="avc-reviewed-pps-synthetic-";
    const string InvocationAlgorithm="reviewed-pps-local-full-title-invocation-v1";
    const long MaximumFixtureBytes=64L<<20;
    static readonly JsonSerializerOptions StrictJson=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,MaxDepth=64
    };
    static void Require([DoesNotReturnIf(false)] bool condition,string detail)
    {
        if(!condition)throw new IOException("Invented dispatch worker refused: "+detail);
    }
    static string Digest<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    static bool Id(string? value)=>Guid.TryParseExact(value,"N",out var id)&&id!=Guid.Empty&&id.ToString("N")==value;
    static string Hash(FileStream file)
    {
        file.Position=0;var result=Convert.ToHexStringLower(SHA256.HashData(file));file.Position=0;return result;
    }
    static byte[] ReadBytes(FileStream file,int maximum)
    {
        Require(file.Length is >0 && file.Length<=maximum,"bounded exact fixture JSON required");
        file.Position=0;var bytes=new byte[checked((int)file.Length)];file.ReadExactly(bytes);
        Require(file.ReadByte()==-1,"fixture JSON changed during pinned read");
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
    static string Physical(Scope scope)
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

    sealed class BoundaryProgress(DispatchChannel channel,CancellationToken ct):IProgress<Rf20Progress>
    {
        readonly object gate=new();
        readonly List<NativeCandidateProgress> values=[];
        public NativeCandidateProgress[] Read(){lock(gate)return values.ToArray();}
        public void Report(Rf20Progress actual)
        {
            if(actual.Phase is not ("hashing-source" or "candidate-ready"))return;
            lock(gate)
            {
                ct.ThrowIfCancellationRequested();
                Require(values.Count<2 &&
                    (values.Count==0?actual.Phase=="hashing-source":actual.Phase=="candidate-ready"),
                    "unexpected actual native boundary");
                var progress=new NativeCandidateProgress(values.Count+1,actual.Phase,actual.CandidateBytes,actual.MaximumBytes,
                    actual.CompletedMilestones,actual.TotalMilestones,actual.FramesEncoded,actual.TotalFrames,
                    actual.FramesPerSecond,actual.EncodeEtaSeconds);
                NativeCandidateProgressContract.Validate(progress,values.LastOrDefault(),actual.MaximumBytes);
                channel.SendAsync("progress",progress,ct).GetAwaiter().GetResult();
                values.Add(progress);
            }
        }
    }

    static void ValidateCancel(DispatchMessage message,NativeCandidateResultBinding binding,string commandSha)
    {
        Require(message.Kind=="cancel","unexpected controller message before result/receipt");
        var cancel=message.Read<DispatchCancel>();
        Require(cancel.ClaimId==binding.ClaimId&&cancel.CommandSha256==commandSha,"cancel does not identify exact claim");
    }

    static void ValidateStart(DispatchStart start,ReviewedPpsCandidateCommand command,string commandSha,string invocationSha)
    {
        Require(start.CommandSha256==commandSha&&start.InvocationSha256==invocationSha&&
            ExecutionContract.Serialize(start.Binding.Command)==ExecutionContract.Serialize(command),"start differs from locally approved invocation");
        var b=start.Binding;var now=DateTimeOffset.UtcNow;
        Require(Id(b.QueueInstanceId)&&Id(b.ClaimId)&&b.ClaimRevision>0&&b.ClaimedUtc.Offset==TimeSpan.Zero&&
            b.ExpiresUtc.Offset==TimeSpan.Zero&&b.ClaimedUtc<=now&&now<b.ExpiresUtc&&
            b.ExpiresUtc==b.Approval.ExpiresUtc&&b.Capability.InstallationCommit==QualificationProvenance.Commit&&
            b.Capability.Profiles.SequenceEqual(new[]{command.Profile})&&
            b.Capability.Roots.SequenceEqual(new[]{new CandidateRootScope("source",NativeCandidateSupervision.SourceRole),
                new CandidateRootScope("stage",NativeCandidateSupervision.StageRole)}),"start claim provenance, lifetime or exact capability differs");
        NativeCandidateSupervision.ValidateApproval(command,b.Capability,b.Grant,b.Approval,b.ClaimedUtc);
        NativeCandidateSupervision.ValidateApproval(command,b.Capability,b.Grant,b.Approval,now);
    }

    // Only fixed phase and exception type categories leave the child stderr.
    // Never include native exception messages, paths, command text or payloads.
    static void Diagnostic(string phase,Exception error)
    {
        string category=error switch {
            EndOfStreamException=>"end-of-stream",OperationCanceledException=>"cancelled",
            InvalidDataException=>"invalid-data",JsonException=>"invalid-json",
            IOException=>"io",CryptographicException=>"cryptographic",ArgumentException=>"argument",
            Win32Exception=>"win32",_=>"other"};
        Console.Error.WriteLine($"dispatch-child phase={phase} category={category}");
    }
    public static async Task<int> RunAsync(string[] args)
    {
        if(args.Length!=7||args[0]!="--dispatch-child"||!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)
        {Console.Error.WriteLine("Invented dispatch child invocation refused.");return 2;}
        string phase="local-invocation-preflight";
        try
        {
            string home=Absolute(args[1]),tools=Absolute(args[2]);
            string invocationSha=args[3],commandSha=args[4],sessionId=args[6];
            ExecutionContract.Hash(invocationSha);ExecutionContract.Hash(commandSha);
            var name=Path.GetFileName(home);
            Require(name.StartsWith(Prefix,StringComparison.Ordinal)&&Id(name[Prefix.Length..])&&Id(sessionId),"invented fixture/session namespace required");
            byte[] controllerKey=Convert.FromBase64String(args[5]);
            Require(Convert.ToBase64String(controllerKey)==args[5],"canonical pinned controller key required");
            _=NativeReceiptRoundtrip.PublicKeyDigest(controllerKey);
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(25));
            var ct=timeout.Token;
            using var transportKey=ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var signer=new NativeReceiptQualificationSigner();
            using var input=Console.OpenStandardInput();
            using var output=Console.OpenStandardOutput();
            using var channel=new DispatchChannel(input,output,sessionId,"worker",transportKey,controllerKey);

            // Validate exact fixed generated paths and actual evidence before
            // announcing readiness or accepting a controller's command.
            using var homeScope=new Scope(home);using var toolsScope=new Scope(tools);
            string source=Path.Combine(home,"source"),state=Path.Combine(home,"receipt-worker-state"),stage=Path.Combine(home,"receipt-worker-stage");
            using var sourceScope=new Scope(source);using var stateScope=new Scope(state);using var stageScope=new Scope(stage);
            string physicalHome=Physical(homeScope),physicalTools=Physical(toolsScope);
            Require(!SameOrUnder(physicalHome,physicalTools)&&!SameOrUnder(physicalTools,physicalHome),"tool and fixture root overlap");
            var physical=new[]{Physical(sourceScope),Physical(stateScope),Physical(stageScope)};
            for(int i=0;i<physical.Length;i++)
            {
                Require(physical[i].StartsWith(physicalHome+"\\",StringComparison.OrdinalIgnoreCase),"fixture root outside exact physical scratch home");
                for(int j=i+1;j<physical.Length;j++)
                    Require(!SameOrUnder(physical[i],physical[j])&&!SameOrUnder(physical[j],physical[i]),"fixture roots overlap physically");
            }
            var configuration=new WindowsWorkerConfiguration(state,[new("source",source,"source"),new("stage",stage,"staging")]);
            string invocationPath=Path.Combine(home,"receipt-invocation.json");
            using var invocationFile=homeScope.Read("receipt-invocation.json");
            var invocationObservation=WindowsPublication.Observe(invocationFile,true);
            byte[] invocationBytes=ReadBytes(invocationFile,131072);
            var inv=JsonSerializer.Deserialize<NativeReceiptLocalInvocation>(invocationBytes,StrictJson)??throw new IOException("Missing invocation.");
            Require(invocationBytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(inv)))&&
                ExecutionContract.Serialize(inv.Configuration)==ExecutionContract.Serialize(configuration)&&inv.ToolsRoot==tools,"invocation differs from fixed canonical invented paths");
            var command=inv.Command;
            ReviewedPpsCandidateContract.Validate(command);
            var review=command.SourceReview.Review;
            Require(command.SourceReview.Algorithm==ReviewedPpsCandidateContract.SourceAlgorithm&&
                command.SourceReview.EditorialClockPolicy is null&&command.DtsDurationPolicy is null&&
                command.TargetRootId=="stage"&&review.Source.RootId=="source"&&review.Source.RelativePath=="invented.mkv"&&
                review.SourceAssetId==1&&review.SourceCopyId==1&&review.OriginalLanguages.SequenceEqual(new[]{"eng"})&&
                review.Tracks.SequenceEqual(new[]{new ReviewedTrack(1,"eng","main"),new ReviewedTrack(2,"eng","subtitle")})&&
                review.Source.Observation.Bytes<=MaximumFixtureBytes,"only exact generated two-segment AVC/PCM/SRT review authorized");
            string bytesSha=Convert.ToHexStringLower(SHA256.HashData(invocationBytes));
            Require(Digest(command)==commandSha&&Digest(new{algorithm=InvocationAlgorithm,sourceCommit=QualificationProvenance.Commit,
                tree=QualificationProvenance.Tree,invocationPath,invocationBytesSha256=bytesSha,commandSha256=commandSha})==invocationSha,
                "invocation bytes/path/install provenance or command digest differs");
            using var evidenceFile=homeScope.Read("evidence.json");
            var evidenceObservation=WindowsPublication.Observe(evidenceFile,true);
            var evidenceBytes=ReadBytes(evidenceFile,131072);
            using var doc=JsonDocument.Parse(evidenceBytes,new JsonDocumentOptions{MaxDepth=64});
            var evidence=doc.RootElement;
            Require(evidence.GetProperty("passed").GetBoolean()&&evidence.GetProperty("syntheticOnly").GetBoolean()&&
                !evidence.GetProperty("candidateExecution").GetBoolean()&&!evidence.GetProperty("archiveEligible").GetBoolean()&&
                evidence.GetProperty("sourceCommit").GetString()==QualificationProvenance.Commit&&
                evidence.GetProperty("tree").GetString()==QualificationProvenance.Tree,"invented exact generated evidence provenance required");
            var proof=evidence.GetProperty("proof").Deserialize<AvcReviewedPpsSourceProof>(StrictJson)??throw new IOException("Missing generated source proof.");
            Require(Digest(proof)==command.SourceProofSha256&&proof.ReviewSha256==Digest(command.SourceReview)&&
                proof.Core.Source==review.Source&&proof.Algorithm==ReviewedPpsCandidateContract.SourceAlgorithm&&
                proof.Core.Frames.Count==48&&proof.Core.VideoPackets.Count==48&&proof.ContainerPps.VariantCount==2&&
                proof.ContainerPps==proof.AnnexBPps&&!proof.ArchiveEligible&&!proof.Executable&&
                proof.Core.SelectedStreams.Select(s=>s.Codec).SequenceEqual(new[]{"h264","pcm_s16le","subrip"}),"generated proof identity or exact fixture differs");
            using var sourceFile=sourceScope.Read("invented.mkv");
            using var ffmpeg=toolsScope.Read("bin/ffmpeg.exe");using var ffprobe=toolsScope.Read("bin/ffprobe.exe");
            void CheckInputs()
            {
                ct.ThrowIfCancellationRequested();
                Require(WindowsPublication.Observe(sourceFile,true)==review.Source.Observation&&Hash(sourceFile)==review.Source.Sha256&&
                    WindowsPublication.Observe(sourceFile,true)==review.Source.Observation&&
                    WindowsPublication.Observe(invocationFile,true)==invocationObservation&&Hash(invocationFile)==bytesSha&&
                    WindowsPublication.Observe(evidenceFile,true)==evidenceObservation&&
                    evidenceBytes.AsSpan().SequenceEqual(ReadBytes(evidenceFile,131072))&&
                    Hash(ffmpeg)==NativeCandidateSupervision.FfmpegSha256&&Hash(ffprobe)==NativeCandidateSupervision.FfprobeSha256,
                    "pinned generated source, local invocation, evidence or tools changed");
            }
            CheckInputs();
            Require(!Directory.EnumerateFileSystemEntries(state).Any()&&!Directory.EnumerateFileSystemEntries(stage).Any(),
                "fresh empty isolated worker state/stage required; no retry or reconciliation");
            phase="write-hello";
            await channel.SendAsync("hello",new DispatchHello(Convert.ToBase64String(transportKey.ExportSubjectPublicKeyInfo()),
                Convert.ToBase64String(signer.PublicKeySpki),QualificationProvenance.Commit,QualificationProvenance.Tree),ct);
            phase="receive-start-frame";
            var message=await channel.ReceiveAsync(ct);
            Require(message.Kind=="start","only exact start may authorize child");
            phase="decode-start-schema";
            var start=message.Read<DispatchStart>();
            phase="validate-start-binding";
            ValidateStart(start,command,commandSha,invocationSha);
            var binding=start.Binding;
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
                var progress=new BoundaryProgress(channel,workCt);
                var control=channel.ReceiveAsync(workCt);
                started=true;
                phase="native-execution";
                var run=new WindowsReviewedPpsCandidateWorker(configuration,tools,[commandSha],progress).ExecuteAsync(command,workCt);
                if(await Task.WhenAny(run,control)==control||control.IsCompleted)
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
                var observations=progress.Read();
                Require(observations.Length==2&&observations[0].Phase=="hashing-source"&&
                    observations[^1].Phase=="candidate-ready"&&observations[^1].CandidateBytes==result.Output.Bytes&&
                    result.CommandSha256==commandSha&&result.Source==review.Source&&!result.ArchiveEligible&&
                    result.RelativePath==ReviewedPpsCandidateContract.Destination(command)&&
                    !result.OutputProof.ArchiveEligible&&!result.OutputProof.Executable&&
                    Digest(result.SourceProof)==command.SourceProofSha256&&result.OutputProof.Core.Frames.Count==48&&
                    !File.Exists(stageScope.Resolve(result.RelativePath+".partial")),"actual native result or boundary evidence differs");
                using(var completed=stageScope.Read(result.RelativePath))
                    Require(WindowsPublication.Observe(completed,true)==result.Output&&Hash(completed)==result.Sha256&&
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
                    challenge.InvocationSha256==invocationSha&&challenge.InstallationTree==QualificationProvenance.Tree&&
                    challenge.PublicKeySha256==NativeReceiptRoundtrip.PublicKeyDigest(signer.PublicKeySpki),
                    "challenge differs from exact local command, claim, installation or signer");
                NativeReceiptRoundtrip.ValidateChallenge(challenge,DateTimeOffset.UtcNow);
                reason="retained-partial";
                int phases=0;
                void ReportPhase(string nativePhase)
                {
                    workCt.ThrowIfCancellationRequested();
                    Require(Interlocked.Increment(ref phases)<=128,"actual reproof phase budget exceeded");
                    channel.SendAsync("heartbeat",new DispatchHeartbeat(binding.ClaimId,commandSha,nativePhase),workCt).GetAwaiter().GetResult();
                }
                var stop=channel.ReceiveAsync(workCt);
                phase="native-receipt-reproof";
                var exporting=signer.ExportAsync(invocationPath,QualificationProvenance.Commit,QualificationProvenance.Tree,
                    invocationSha,commandSha,challenge,workCt,ReportPhase);
                if(await Task.WhenAny(exporting,stop)==stop||stop.IsCompleted)
                {
                    reason="disconnected";
                    try{ValidateCancel(await stop,binding,commandSha);reason="cancelled-unconfirmed";}
                    finally{active.Cancel();try{await exporting;}catch{/* no receipt is emitted */}}
                    await channel.SendAsync("review",new DispatchReview(binding.ClaimId,commandSha,reason),ct);return 3;
                }
                var signed=await exporting;CheckInputs();workCt.ThrowIfCancellationRequested();
                if(stop.IsCompleted)
                {
                    reason="disconnected";ValidateCancel(await stop,binding,commandSha);active.Cancel();
                    await channel.SendAsync("review",new DispatchReview(binding.ClaimId,commandSha,"cancelled-unconfirmed"),ct);return 3;
                }
                Require(signed.Payload.Proposal.NativeResultSha256==Digest(result),"fresh signed receipt does not bind exact native result");
                phase="write-signed-receipt";
                await channel.SendAsync("receipt",signed,workCt);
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
                Diagnostic(phase,error);
                active.Cancel();
                // Do not reveal source paths or native diagnostics across this
                // bounded channel. The controller retains the unresolved slot.
                if(started&&reason=="refused")reason="retained-partial";
                try{await channel.SendAsync(started?"review":"refusal",new DispatchReview(binding.ClaimId,commandSha,reason),ct);}
                catch{/* disconnected controller already means uncertainty */}
                Console.Error.WriteLine("Invented dispatch child stopped without terminal authority.");
                return 3;
            }
        }
        catch(Exception error)
        {
            Diagnostic(phase,error);
            Console.Error.WriteLine("Invented dispatch child invocation or channel refused.");
            return 2;
        }
    }
}
