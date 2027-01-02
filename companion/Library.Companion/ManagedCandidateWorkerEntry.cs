using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;

namespace Library.Companion;

// Dedicated local qualification entry point. No network, service registration,
// account lookup, arbitrary media path or command supplied by the channel.
internal static class ManagedCandidateWorkerEntry
{
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false,AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=64
    };
    static void Require(bool ok)
    {
        if(!ok)throw new InvalidDataException("Exact locally approved candidate-worker plan required.");
    }
    static string Hash(FileStream f)
    {
        Require(f.Length is >0 and <= (512L<<20));
        f.Position=0;var hash=Convert.ToHexStringLower(SHA256.HashData(f));f.Position=0;return hash;
    }
    static byte[] Read(FileStream f)
    {
        Require(f.Length is >0 and <=131072);
        f.Position=0;var bytes=new byte[checked((int)f.Length)];f.ReadExactly(bytes);
        Require(f.ReadByte()==-1);f.Position=0;return bytes;
    }
    internal static async Task<int> RunAsync(string[] args)
    {
        if(args.Length!=5||args[0]!="candidate-worker"||!OperatingSystem.IsWindows()||!Environment.Is64BitProcess||
            !Console.IsInputRedirected||!Console.IsOutputRedirected)
        {Console.Error.WriteLine("candidate-worker refused");return 2;}
        try
        {
            string planPath=args[1],approvedSha=args[2],session=args[4];
            ExecutionContract.Hash(approvedSha);
            Require(Guid.TryParseExact(session,"N",out var id)&&id!=Guid.Empty&&id.ToString("N")==session);
            byte[] controller=Convert.FromBase64String(args[3]);
            Require(Convert.ToBase64String(controller)==args[3]);
            _=NativeReceiptRoundtrip.PublicKeyDigest(controller);
            Require(Path.IsPathFullyQualified(planPath)&&Path.GetFullPath(planPath)==planPath);
            using var planScope=new Scope(Path.GetDirectoryName(planPath)!);
            using var planFile=planScope.Read(Path.GetFileName(planPath));
            var plan=ManagedCandidateAppPlanContract.ReadApproved(planPath,approvedSha);
            var fullTitle=ManagedCandidateAppPlanContract.IsFullTitle(plan);
            var planObservation=WindowsPublication.Observe(planFile,true);
            Require(Hash(planFile)==approvedSha);
            string? actual=Environment.ProcessPath;
            Require(actual is not null&&actual.Equals(plan.CompanionExecutable,StringComparison.OrdinalIgnoreCase)&&
                Path.GetFileName(actual).Equals("Library.Companion.exe",StringComparison.OrdinalIgnoreCase));
            using var exeScope=new Scope(Path.GetDirectoryName(plan.CompanionExecutable)!);
            using var executable=exeScope.Read(Path.GetFileName(plan.CompanionExecutable));
            var exeObservation=WindowsPublication.Observe(executable,true);
            Require(Hash(executable)==plan.CompanionSha256);
            using var invocationScope=new Scope(Path.GetDirectoryName(plan.InvocationPath)!);
            using var invocationFile=invocationScope.Read(Path.GetFileName(plan.InvocationPath));
            var invocationObservation=WindowsPublication.Observe(invocationFile,true);
            var invocationBytes=Read(invocationFile);
            Require(Convert.ToHexStringLower(SHA256.HashData(invocationBytes))==plan.InvocationBytesSha256);
            var invocation=JsonSerializer.Deserialize<NativeReceiptLocalInvocation>(invocationBytes,Strict)
                ??throw new InvalidDataException("Missing exact reviewed invocation.");
            Require(invocationBytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(invocation)))&&
                ExecutionContract.Serialize(invocation.Command)==ExecutionContract.Serialize(plan.Command));
            // Fixed generated evidence is separately bound by the exact
            // approved plan; pin it for the complete worker/receipt lifetime.
            using var evidenceFile=invocationScope.Read(fullTitle?ManagedCandidateAppPlanContract.FullTitleProofName:ManagedGeneratedEvidencePolicy.EvidenceName);
            using var catalogSelectionFile=plan.CatalogSelectionSha256 is null?null:invocationScope.Read(ManagedCandidateAppPlanContract.CatalogSelectionName);
            var catalogObservation=catalogSelectionFile is null?null:WindowsPublication.Observe(catalogSelectionFile,true);
            var catalogBytes=catalogSelectionFile is null?null:Read(catalogSelectionFile);
            var evidenceObservation=WindowsPublication.Observe(evidenceFile,true);
            byte[] evidenceBytes=Read(evidenceFile);
            var expectedProof=fullTitle?ManagedFullTitleEvidencePolicy.Read(evidenceBytes,plan):ManagedGeneratedEvidencePolicy.Read(evidenceBytes,plan);
            // The fixed typed invocation has already passed shared generated
            // shape checks. Hold exact read-only source/tool handles, never
            // accept a path or proof from a protocol frame.
            var sourceRoot=invocation.Configuration.Roots.Single(r=>r.Id==plan.Command.SourceReview.Review.Source.RootId&&r.Role=="source");
            if(catalogBytes is not null)_=ManagedCandidateAppPlanContract.ValidateCatalogSelection(catalogBytes,plan.CatalogSelectionSha256!,plan.Command,sourceRoot.Path);
            using var sourceScope=new Scope(sourceRoot.Path);
            using var sourceFile=sourceScope.Read(plan.Command.SourceReview.Review.Source.RelativePath);
            using var toolsScope=new Scope(invocation.ToolsRoot);
            using var ffmpeg=toolsScope.Read("bin/ffmpeg.exe");
            using var ffprobe=toolsScope.Read("bin/ffprobe.exe");
            var expectedSource=plan.Command.SourceReview.Review.Source;
            Require(WindowsPublication.Observe(sourceFile,true)==expectedSource.Observation&&
                (fullTitle||Hash(sourceFile)==expectedSource.Sha256));
            // Private transport and receipt keys remain local to this actual
            // Companion process. Neither key nor native authority is exposed.
            using var controllerDeadline=new CancellationTokenSource(ManagedCandidateAppPlanContract.Remaining(plan,DateTimeOffset.UtcNow));
            ConsoleCancelEventHandler cancel=(_,e)=>{e.Cancel=true;controllerDeadline.Cancel();};
            Console.CancelKeyPress+=cancel;
            try
            {
                using var transport=ECDsa.Create(ECCurve.NamedCurves.nistP256);
                using var signer=new NativeReceiptQualificationSigner();
                using var input=Console.OpenStandardInput();using var output=Console.OpenStandardOutput();
                using var channel=new DispatchChannel(input,output,session,"worker",transport,controller);
                void CheckLocalPlan()
                {
                    controllerDeadline.Token.ThrowIfCancellationRequested();
                    Require(WindowsPublication.Observe(planFile,true)==planObservation&&Hash(planFile)==approvedSha&&
                        WindowsPublication.Observe(executable,true)==exeObservation&&Hash(executable)==plan.CompanionSha256&&
                        WindowsPublication.Observe(invocationFile,true)==invocationObservation&&
                        invocationBytes.AsSpan().SequenceEqual(Read(invocationFile))&&
                        WindowsPublication.Observe(evidenceFile,true)==evidenceObservation&&
                        Hash(evidenceFile)==plan.GeneratedEvidenceSha256&&evidenceBytes.AsSpan().SequenceEqual(Read(evidenceFile))&&
                        (catalogSelectionFile is null||WindowsPublication.Observe(catalogSelectionFile,true)==catalogObservation&&
                            Hash(catalogSelectionFile)==plan.CatalogSelectionSha256&&catalogBytes!.AsSpan().SequenceEqual(Read(catalogSelectionFile)))&&
                        WindowsPublication.Observe(sourceFile,true)==expectedSource.Observation&&(fullTitle||Hash(sourceFile)==expectedSource.Sha256)&&
                        WindowsPublication.Observe(sourceFile,true)==expectedSource.Observation);
                }
                bool independentlyProved=false;
                void CheckGeneratedFixture()
                {
                    CheckLocalPlan();
                    // The managed core invokes this only after checking its
                    // own physical root isolation and exact tool/source pins,
                    // before hello/start and before any worker reservation.
                    if(fullTitle||independentlyProved)return;
                    var inspector=new WindowsAvcUnspecifiedSourceInspector(invocation.Configuration,invocation.ToolsRoot);
                    var sourceReview=plan.Command.SourceReview;
                    var approvals=new HashSet<string>(StringComparer.Ordinal){AvcUnspecifiedProofPolicy.Digest(sourceReview)};
                    var fresh=inspector.InspectReviewedPpsPinnedAsync(sourceReview,approvals,sourceScope,sourceFile,
                        toolsScope,ffmpeg,ffprobe,controllerDeadline.Token).GetAwaiter().GetResult();
                    ManagedGeneratedEvidencePolicy.MatchFresh(plan.Command,expectedProof,fresh);
                    CheckLocalPlan();
                    independentlyProved=true;
                }
                void CheckGeneratedResult(ReviewedPpsCandidateResult result)
                {
                    if(fullTitle)ManagedFullTitleEvidencePolicy.MatchResult(plan.Command,expectedProof,result);
                    else
                    {
                        Require(independentlyProved);
                        ManagedGeneratedEvidencePolicy.MatchResult(plan.Command,expectedProof,result);
                    }
                }
                CheckLocalPlan();
                return await ManagedCandidateDispatchWorker.RunAsync(channel,transport.ExportSubjectPublicKeyInfo(),signer,
                    plan.InvocationPath,invocation,plan.InstallationCommit,plan.InstallationTree,plan.InvocationSha256,
                    plan.CommandSha256,controllerDeadline.Token,CheckGeneratedFixture,CheckGeneratedResult,diagnostic:(phase,category)=>
                        Console.Error.WriteLine($"dispatch-child phase={phase} category={category}"),boundaryOnly:false,fullTitle:fullTitle,absoluteExpiry:plan.ApprovedUntilUtc);
            }
            finally{Console.CancelKeyPress-=cancel;}
        }
        catch(Exception)
        {
            // Never print user paths, plan JSON, native diagnostics or secrets.
            Console.Error.WriteLine("candidate-worker refused");return 2;
        }
    }
}
