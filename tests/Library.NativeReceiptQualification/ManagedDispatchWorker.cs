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
            // Product-side execution independently rechecks the immutable
            // invocation, scopes, input identities and signed claim. The
            // wrapper adds only generated-fixture-specific evidence gates.
            void FixtureEvidenceStillExact()
            {
                Require(WindowsPublication.Observe(evidenceFile,true)==evidenceObservation&&
                    evidenceBytes.AsSpan().SequenceEqual(ReadBytes(evidenceFile,131072)),
                    "generated source evidence changed");
            }
            void FixtureResultStillExact(ReviewedPpsCandidateResult result)
            {
                Require(result.OutputProof.Core.Frames.Count==48&&Digest(result.SourceProof)==command.SourceProofSha256,
                    "invented fixture result differs from exact generated proof");
            }
            return await ManagedCandidateDispatchWorker.RunAsync(channel,transportKey.ExportSubjectPublicKeyInfo(),signer,
                invocationPath,inv,QualificationProvenance.Commit,QualificationProvenance.Tree,invocationSha,commandSha,ct,
                FixtureEvidenceStillExact,FixtureResultStillExact,(p,c)=>Console.Error.WriteLine($"dispatch-child phase={p} category={c}"));
        }
        catch(Exception error)
        {
            Diagnostic(phase,error);
            Console.Error.WriteLine("Invented dispatch child invocation or channel refused.");
            return 2;
        }
    }
}
