using System.Diagnostics.CodeAnalysis;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;

namespace Library.Companion;

// Same local invocation record shape/serialization as the historic native
// qualification runner. Absolute paths stay local; never included in payload.
public sealed record NativeReceiptLocalInvocation(WindowsWorkerConfiguration Configuration,
    ReviewedPpsCandidateCommand Command, string ToolsRoot);
public sealed record NativeReceiptFreshEvidence(string Algorithm,string InvocationSha256,string NativeResultSha256,
    WorkerSource Source,WorkerSource Candidate,string SourceProofSha256,string OriginalOutputProofSha256,
    string FreshOutputProofSha256,string FfmpegSha256,string FfprobeSha256,bool FullDecodePerformed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InstallationTree = null);

// Read-only actual native final-path qualification evidence. This is not a
// signed result, a queue transition, or authority to release/publish anything.
public sealed record NativeCompletedDtsFinalPathEvidence(string Algorithm,string InvocationSha256,string NativeResultSha256,
    string InstallationCommit,string InstallationTree,ReviewedPpsDtsFinalPathEvidence Comparison,
    bool FullDecodePerformed=true,bool TerminalReceiptEligible=false,bool Executable=false,bool ArchiveEligible=false);

public sealed partial class WindowsHevcUnspecifiedOutputInspector
{
    const string ReceiptInvocationAlgorithm = "reviewed-pps-local-full-title-invocation-v1";
    const string ReceiptFreshEvidenceAlgorithm = "reviewed-pps-completed-readonly-reverification-v1";
    static readonly JsonSerializerOptions ReceiptJson = new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 64
    };

    static void ReceiptRequire([DoesNotReturnIf(false)] bool condition,string detail)
    {
        if(!condition) throw new IOException("Completed receipt export refused: "+detail);
    }

    static bool ReceiptCommit(string value) => value is {Length:40} &&
        value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f') && value.Any(c=>c!='0');

    static string ReceiptAbsolute(string path)
    {
        ReceiptRequire(!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path),"explicit absolute local path required");
        var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        ReceiptRequire(full==path && Path.GetPathRoot(full)!=full && full.Length>=4 &&
            char.IsAsciiLetter(full[0]) && full[1]==':' && full[2]=='\\' &&
            !full[3..].Contains(':') && !full.Contains('/'),"canonical local Windows drive path required");
        return full;
    }

    static bool ReceiptSameOrUnder(string path,string parent) =>
        path.Equals(parent,StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(parent+"\\",StringComparison.OrdinalIgnoreCase);

    // Same physical-path check as the approved local invocation runner:
    // normalized Volume GUID paths catch drive aliases and short-name paths
    // while Scope holds the directories and denies rename/delete/reparse.
    static string ReceiptPhysicalDirectory(string root)
    {
        ReceiptRequire(new DriveInfo(Path.GetPathRoot(root)!).DriveFormat=="NTFS","only local NTFS directories qualified");
        using var handle=ReceiptCreateFile(root,0,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
        if(handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var path=new StringBuilder(32768);
        uint size=ReceiptFinalPath(handle,path,(uint)path.Capacity,1);
        if(size==0) throw new Win32Exception(Marshal.GetLastWin32Error());
        ReceiptRequire(size<path.Capacity && path.ToString().StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase),
            "only canonical local volume physical paths are qualified");
        return path.ToString().TrimEnd('\\');
    }
    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle ReceiptCreateFile(string name,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",EntryPoint="GetFinalPathNameByHandleW",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern uint ReceiptFinalPath(SafeFileHandle handle,StringBuilder name,uint size,uint flags);

    static byte[] ReceiptReadBytes(FileStream stream, int maximum)
    {
        ReceiptRequire(stream.Length>0 && stream.Length<=maximum,"bounded existing JSON required");
        stream.Position=0;
        var bytes=new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        ReceiptRequire(stream.ReadByte()==-1,"pinned JSON length changed");
        stream.Position=0;
        return bytes;
    }

    static string ReceiptHashBytes(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
    static T ReceiptParseCanonical<T>(byte[] bytes) where T:class
    {
        var parsed=JsonSerializer.Deserialize<T>(bytes,ReceiptJson)??throw new IOException("Missing completed journal record.");
        ReceiptRequire(bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(parsed))),
            "journal bytes are not the exact canonical native record");
        return parsed;
    }

    // No native command execution, worker lease creation, journal writes,
    // reconciliation or publication. The signing operation is inseparable
    // from this exact read-only completed receipt proof and local approvals.
    public static async Task<NativeSignedReceipt> ExportCompletedReceiptAsync(string invocationPath,
        string expectedInstallationCommit,string expectedInstallationTree,string approvedInvocationSha256,
        string approvedCommandSha256,NativeReceiptChallenge input,ECDsa signingKey,
        CancellationToken cancellation,Action<string>? phase=null)
    {
        if(!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("Native receipt export requires Windows x64.");
        ArgumentNullException.ThrowIfNull(signingKey);
        // Freeze every caller-controlled collection before checking approvals.
        var challenge=JsonSerializer.Deserialize<NativeReceiptChallenge>(ExecutionContract.Serialize(input),ReceiptJson)
            ?? throw new IOException("Missing receipt challenge.");
        var now=DateTimeOffset.UtcNow;
        NativeReceiptRoundtrip.ValidateChallenge(challenge,now);
        ReceiptRequire(ReceiptCommit(expectedInstallationCommit) && ReceiptCommit(expectedInstallationTree) &&
            expectedInstallationCommit==challenge.Binding.Capability.InstallationCommit &&
            (challenge.InstallationTree is null || expectedInstallationTree==challenge.InstallationTree),
            "exact expected installation provenance does not match challenge");
        ExecutionContract.Hash(approvedInvocationSha256);ExecutionContract.Hash(approvedCommandSha256);
        ReceiptRequire(challenge.InvocationSha256==approvedInvocationSha256 &&
            ReviewedPpsCandidateContract.Digest(challenge.Binding.Command)==approvedCommandSha256,
            "challenge differs from exact local invocation or command approval");
        var publicKey=signingKey.ExportSubjectPublicKeyInfo();
        ReceiptRequire(NativeReceiptRoundtrip.PublicKeyDigest(publicKey)==challenge.PublicKeySha256,
            "signing key differs from specifically bound challenge key");

        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(challenge.ExpiresUtc-now);
        var ct=deadline.Token;ct.ThrowIfCancellationRequested();
        return await VerifyCompletedNativeAsync(invocationPath,expectedInstallationCommit,expectedInstallationTree,
            approvedInvocationSha256,approvedCommandSha256,challenge.Binding.Command,normalizedOnly:false,ct,phase,
            verified=>
            {
                var result=verified.Result;
                var command=verified.Command;
                var outputSha=AvcUnspecifiedProofPolicy.Digest(result.OutputProof);
                var freshEvidence=new NativeReceiptFreshEvidence(ReceiptFreshEvidenceAlgorithm,verified.InvocationSha,verified.CompletedSha,
                    verified.Source,verified.Final,command.SourceProofSha256,outputSha,AvcUnspecifiedProofPolicy.Digest(verified.FreshOutput),
                    NativeMediaProcessor.FfmpegSha256,NativeMediaProcessor.FfprobeSha256,true,challenge.InstallationTree is null ? null : expectedInstallationTree);
                string freshJson=ExecutionContract.Serialize(freshEvidence);
                var binding=challenge.Binding;
                var proposal=new NativeCandidateResultProposal(NativeCandidateResultContract.Version,Guid.NewGuid().ToString("N"),
                    NativeCandidateResultContract.Kind,binding.QueueInstanceId,command.JobId,binding.ClaimId,binding.ClaimRevision,
                    verified.CommandSha,binding.Capability.WorkerId,NativeCandidateSupervision.Digest(binding.Capability),
                    NativeCandidateSupervision.Digest(binding.Grant),NativeCandidateSupervision.Digest(binding.Approval),
                    expectedInstallationCommit,NativeMediaProcessor.FfmpegSha256,NativeMediaProcessor.FfprobeSha256,
                    command.Profile,command.SourceReview.Review.SourceAssetId,command.SourceReview.Review.SourceCopyId,
                    verified.Source,command.SourceProofSha256,verified.Final,HevcUnspecifiedOutputPolicy.ReviewedPpsAlgorithm,
                    outputSha,verified.CompletedSha,verified.IntentSha,verified.ValidatedSha,verified.CompletedSha,true,DerivedMedia.Digest(freshJson),
                    DtsNormalizationSha256:result.OutputProof.DtsNormalizationSha256);
                var payload=new NativeReceiptPayload(challenge.Version,challenge,proposal,Encoding.UTF8.GetString(verified.CompletedBytes),freshJson);
                now=DateTimeOffset.UtcNow;
                NativeReceiptRoundtrip.ValidatePayload(payload,challenge,now);
                ReceiptRequire(NativeReceiptRoundtrip.PublicKeyDigest(signingKey.ExportSubjectPublicKeyInfo())==challenge.PublicKeySha256,
                    "signing key changed during re-verification");
                ct.ThrowIfCancellationRequested();
                var signature=signingKey.SignData(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(payload)),HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                ReceiptRequire(signature.Length==64,"noncanonical receipt signature size");
                var signed=new NativeSignedReceipt(payload,Convert.ToBase64String(signature));
                NativeReceiptRoundtrip.Verify(signed,challenge,publicKey,DateTimeOffset.UtcNow);
                ct.ThrowIfCancellationRequested();
                return signed;
            });
    }

    // Deliberately independent from the signed-export challenge. Only a
    // locally approved exact invocation with a real, already-completed
    // normalized candidate journal can be inspected. No signature, claim,
    // state update, encode, archive, publication, or promotion is possible.
    public static async Task<NativeCompletedDtsFinalPathEvidence> InspectCompletedNormalizedDtsFinalPathAsync(
        string invocationPath,string expectedInstallationCommit,string expectedInstallationTree,string approvedInvocationSha256,
        string approvedCommandSha256,CancellationToken cancellation,Action<string>? phase=null)
    {
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("Native final-path inspection requires Windows x64.");
        ReceiptRequire(ReceiptCommit(expectedInstallationCommit)&&ReceiptCommit(expectedInstallationTree),
            "exact expected installation provenance required");
        ExecutionContract.Hash(approvedInvocationSha256);ExecutionContract.Hash(approvedCommandSha256);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromHours(12));
        return await VerifyCompletedNativeAsync(invocationPath,expectedInstallationCommit,expectedInstallationTree,
            approvedInvocationSha256,approvedCommandSha256,null,normalizedOnly:true,deadline.Token,phase,
            verified=>new NativeCompletedDtsFinalPathEvidence("reviewed-pps-completed-dts-final-path-readonly-v1",
                verified.InvocationSha,verified.CompletedSha,expectedInstallationCommit,expectedInstallationTree,
                verified.DtsComparison??throw new IOException("Expected actual normalized final-path comparison.")));
    }

    sealed record VerifiedCompletedNative(ReviewedPpsCandidateCommand Command,ReviewedPpsCandidateResult Result,
        string InvocationSha,string CommandSha,string IntentSha,string ValidatedSha,string CompletedSha,
        byte[] CompletedBytes,WorkerSource Source,WorkerSource Final,HevcReviewedPpsOutputProof FreshOutput,
        ReviewedPpsDtsFinalPathEvidence? DtsComparison);

    // Invoke the final receipt/evidence consumer while every original, tool,
    // state, journal and candidate handle is still pinned, just as before.
    static async Task<T> VerifyCompletedNativeAsync<T>(string invocationPath,string expectedInstallationCommit,
        string expectedInstallationTree,string approvedInvocationSha256,string approvedCommandSha256,
        ReviewedPpsCandidateCommand? expectedCommand,bool normalizedOnly,CancellationToken ct,Action<string>? phase,
        Func<VerifiedCompletedNative,T> consume)
    {
        ct.ThrowIfCancellationRequested();
        invocationPath=ReceiptAbsolute(invocationPath);
        using var invocationScope=new Scope(Path.GetDirectoryName(invocationPath)!);
        string invocationName=Path.GetFileName(invocationPath);
        using var invocationFile=invocationScope.Read(invocationName);
        var invocationObservation=WindowsPublication.Observe(invocationFile,true);
        var invocationBytes=ReceiptReadBytes(invocationFile,131072);
        var invocation=JsonSerializer.Deserialize<NativeReceiptLocalInvocation>(invocationBytes,ReceiptJson)
            ?? throw new IOException("Missing local invocation.");
        var command=invocation.Command;
        var config=invocation.Configuration;
        ReceiptRequire(config!=null && config.Roots is {Length:2} && config.Roots.All(r=>r!=null) &&
            command!=null && command.SourceReview?.Review?.Source?.Observation!=null,
            "exact source and staging configuration and immutable command required");
        ReviewedPpsCandidatePolicy.Validate(command,new HashSet<string>(StringComparer.Ordinal){approvedCommandSha256});
        ReceiptRequire(expectedCommand is null || ExecutionContract.Serialize(command)==ExecutionContract.Serialize(expectedCommand),
            "local invocation command differs from exact challenge binding");
        string commandSha=ReviewedPpsCandidatePolicy.Digest(command);
        string invocationBytesSha=ReceiptHashBytes(invocationBytes);
        string invocationSha=AvcUnspecifiedProofPolicy.Digest(new
        {
            algorithm=ReceiptInvocationAlgorithm,sourceCommit=expectedInstallationCommit,tree=expectedInstallationTree,
            invocationPath,invocationBytesSha256=invocationBytesSha,commandSha256=commandSha
        });
        ReceiptRequire(invocationSha==approvedInvocationSha256 && commandSha==approvedCommandSha256,
            "historic invocation bytes/path/provenance or command differs from local approval");
        var source=command.SourceReview.Review.Source;
        var sourceRoot=config.Roots.SingleOrDefault(r=>r.Id==source.RootId && r.Role is "source" or "library");
        var stageRoot=config.Roots.SingleOrDefault(r=>r.Id==command.TargetRootId && r.Role=="staging");
        ReceiptRequire(sourceRoot!=null && stageRoot!=null,"required exact source and staging role mapping");
        var paths=config.Roots.Select(r=>ReceiptAbsolute(r.Path)).Append(ReceiptAbsolute(config.StateRoot))
            .Append(ReceiptAbsolute(invocation.ToolsRoot)).ToArray();
        for(int i=0;i<paths.Length;i++)
        {
            ReceiptRequire(!ReceiptSameOrUnder(invocationPath,paths[i]),"invocation must remain outside media/state/tool roots");
            for(int j=i+1;j<paths.Length;j++)
                ReceiptRequire(!ReceiptSameOrUnder(paths[i],paths[j]) && !ReceiptSameOrUnder(paths[j],paths[i]),
                    "all roots must be distinct and non-overlapping");
        }
        WindowsMediaWorker.ValidateRoots(config);
        var inspector=new WindowsHevcUnspecifiedOutputInspector(config,invocation.ToolsRoot);
        using var state=new Scope(config.StateRoot);
        using var originalScope=new Scope(sourceRoot.Path);
        using var stage=new Scope(stageRoot.Path);
        using var tools=new Scope(invocation.ToolsRoot);
        var physical=new[]{state.Root,originalScope.Root,stage.Root,tools.Root}.Select(ReceiptPhysicalDirectory).ToArray();
        var physicalInvocation=ReceiptPhysicalDirectory(invocationScope.Root);
        for(int i=0;i<physical.Length;i++)
        {
            ReceiptRequire(!ReceiptSameOrUnder(physicalInvocation,physical[i]),"physical invocation directory overlaps a reviewed root");
            for(int j=i+1;j<physical.Length;j++)
                ReceiptRequire(!ReceiptSameOrUnder(physical[i],physical[j]) && !ReceiptSameOrUnder(physical[j],physical[i]),
                    "physical source, staging, state and tool directories overlap");
        }
        // Existing exclusive media-worker lock pinned READ ONLY prevents a
        // worker's exclusive lease acquisition; no lock is created or written.
        using var workerLock=state.Read("media-worker.lock");
        var lockObservation=WindowsPublication.Observe(workerLock,true);
        string journal=ReviewedPpsCandidatePolicy.JournalPrefix+command.JobId;
        string intentName=journal+".candidate-intent.json";
        string validatedName=journal+".candidate-validated.json";
        string completedName=journal+".candidate-completed.json";
        using var intent=state.Read(intentName);
        using var validated=state.Read(validatedName);
        using var completed=state.Read(completedName);
        var intentObservation=WindowsPublication.Observe(intent,true);
        var validatedObservation=WindowsPublication.Observe(validated,true);
        var completedObservation=WindowsPublication.Observe(completed,true);
        var intentBytes=ReceiptReadBytes(intent,131072);
        var validatedBytes=ReceiptReadBytes(validated,131072);
        var completedBytes=ReceiptReadBytes(completed,131072);
        string intentSha=ReceiptHashBytes(intentBytes);
        string validatedSha=ReceiptHashBytes(validatedBytes);
        string completedSha=ReceiptHashBytes(completedBytes);
        var historicCommand=ReceiptParseCanonical<ReviewedPpsCandidateCommand>(intentBytes);
        var result=ReceiptParseCanonical<ReviewedPpsCandidateResult>(completedBytes);
        ReceiptRequire(intentSha==commandSha && ExecutionContract.Serialize(historicCommand)==ExecutionContract.Serialize(command) &&
            validatedBytes.AsSpan().SequenceEqual(completedBytes) && validatedSha==completedSha,
            "completed journal is not the exact validated immutable result and intent");
        ReviewedPpsCandidatePolicy.Match(command,result);
        // The existing DTS normalization proof binds the pre-publication
        // .partial path. A final-path DTS normalization re-verifier is not
        // yet qualified; never relabel a historical reservation as fresh.
        if(normalizedOnly)
            ReceiptRequire(command.DtsDurationPolicy==DtsDefaultDurationNormalizationProof.Algorithm &&
                result.OutputProof.DtsNormalization is not null && result.OutputProof.DtsNormalizationSha256 is not null,
                "exact normalized completed historical proof required for read-only inspection");
        else
            ReceiptRequire(result.OutputProof.DtsNormalization is null && result.OutputProof.DtsNormalizationSha256 is null,
                "final-path DTS normalization proof not qualified for signed exporter");
        ReviewedPpsCandidatePolicy.CheckReservations(state,new WorkerJournal(state),command);
        var finalName=ReviewedPpsCandidatePolicy.Destination(command);
        var final=new WorkerSource(command.TargetRootId,finalName,result.Output,result.Sha256);
        void AssertNoTornOrPartial()
        {
            static bool Exists(string path)=>File.Exists(path)||Directory.Exists(path);
            ReceiptRequire(!Directory.EnumerateFileSystemEntries(state.Root,"*.journal.partial").Any() &&
                !Exists(stage.Resolve(finalName+".partial")),"torn journal or ambiguous final/partial output");
        }
        AssertNoTornOrPartial();
        using var original=originalScope.Read(source.RelativePath);
        using var candidate=stage.Read(final.RelativePath);
        using var ffmpeg=tools.Read("bin/ffmpeg.exe");
        using var ffprobe=tools.Read("bin/ffprobe.exe");
        void AssertPinned()
        {
            invocationScope.AssertPinnedRead(invocationName,invocationFile);
            state.AssertPinnedRead("media-worker.lock",workerLock);
            state.AssertPinnedRead(intentName,intent);state.AssertPinnedRead(validatedName,validated);state.AssertPinnedRead(completedName,completed);
            originalScope.AssertPinnedRead(source.RelativePath,original);stage.AssertPinnedRead(final.RelativePath,candidate);
            tools.AssertPinnedRead("bin/ffmpeg.exe",ffmpeg);tools.AssertPinnedRead("bin/ffprobe.exe",ffprobe);
            ReceiptRequire(WindowsPublication.Observe(workerLock,true)==lockObservation &&
                WindowsPublication.Observe(invocationFile,true)==invocationObservation &&
                WindowsPublication.Observe(intent,true)==intentObservation &&
                WindowsPublication.Observe(validated,true)==validatedObservation &&
                WindowsPublication.Observe(completed,true)==completedObservation,"pinned local invocation or journal identity changed");
            AssertNoTornOrPartial();
        }
        AssertPinned();
        phase?.Invoke("receipt-hash-before");
        await Check(original,source,false,ct);await Check(candidate,final,true,ct);
        ReceiptRequire(await Hash(ffmpeg,ct)==NativeMediaProcessor.FfmpegSha256 &&
            await Hash(ffprobe,ct)==NativeMediaProcessor.FfprobeSha256,"exact pinned tool binaries required");
        var sourceApprovals=new HashSet<string>(StringComparer.Ordinal){AvcUnspecifiedProofPolicy.Digest(command.SourceReview)};
        var freshSource=await inspector.sourceInspector.InspectReviewedPpsPinnedAsync(command.SourceReview,sourceApprovals,
            originalScope,original,tools,ffmpeg,ffprobe,ct,phase);
        ReviewedPpsCandidatePolicy.MatchSource(command,freshSource);
        var envelope=new HevcUnspecifiedOutputReview(command.SourceReview.Review,command.SourceProofSha256,final);
        var freshOutput=await inspector.VerifyReviewedPpsCoreAsync(envelope,command.SourceReview,freshSource,original,candidate,
            tools,ffmpeg,ffprobe,command.DtsDurationPolicy,ct,phase,finalDtsCommand:normalizedOnly?command:null);
        HevcUnspecifiedOutputPolicy.MatchReviewedPpsOutput(command.SourceReview,freshSource,command.SourceProofSha256,
            final,freshOutput,command.DtsDurationPolicy,finalDtsCommand:normalizedOnly?command:null);
        ReviewedPpsCandidatePolicy.CheckProfileTiming(command.Profile,freshOutput.Core.Bitstream);
        // Compare the freshly derived proof to the historical one. Only the
        // former reservation-relative path and its dependent review hashes
        // may differ; payload, timeline, chapters, all raw observations and
        // copied-track semantic evidence remain exact.
        ReviewedPpsDtsFinalPathEvidence? comparison=null;
        if(normalizedOnly)
            comparison=ReviewedPpsDtsFinalPathPolicy.Compare(command,new HashSet<string>(StringComparer.Ordinal){approvedCommandSha256},
                freshSource,result.OutputProof,freshOutput);
        else CompareHistoricalCompletedProof(command,result.OutputProof,freshOutput);
        phase?.Invoke("receipt-hash-after");
        AssertPinned();
        ReceiptRequire(invocationBytes.AsSpan().SequenceEqual(ReceiptReadBytes(invocationFile,131072)) &&
            intentBytes.AsSpan().SequenceEqual(ReceiptReadBytes(intent,131072)) &&
            validatedBytes.AsSpan().SequenceEqual(ReceiptReadBytes(validated,131072)) &&
            completedBytes.AsSpan().SequenceEqual(ReceiptReadBytes(completed,131072)),
            "pinned invocation or completed journal bytes changed");
        await Check(original,source,false,ct);await Check(candidate,final,true,ct);
        ReceiptRequire(await Hash(ffmpeg,ct)==NativeMediaProcessor.FfmpegSha256 &&
            await Hash(ffprobe,ct)==NativeMediaProcessor.FfprobeSha256,"pinned receipt tools changed");
        AssertPinned();ct.ThrowIfCancellationRequested();

        return consume(new(command,result,invocationSha,commandSha,intentSha,validatedSha,completedSha,completedBytes,
            source,final,freshOutput,comparison));
    }

    static void CompareHistoricalCompletedProof(ReviewedPpsCandidateCommand command,
        HevcReviewedPpsOutputProof historic,HevcReviewedPpsOutputProof fresh)
    {
        var historicalCandidate=historic.Core.Candidate;
        ReceiptRequire((fresh.Core.Candidate with {RelativePath=historicalCandidate.RelativePath})==historicalCandidate &&
            historicalCandidate.RelativePath==ReviewedPpsCandidatePolicy.Destination(command)+".partial",
            "fresh final candidate does not identify the exact historical reservation");
        var compareCore=fresh.Core with {Candidate=historicalCandidate,ReviewSha256=historic.Core.ReviewSha256};
        // This comparison record is never emitted or used as fresh evidence.
        // It only allows path-dependent review identities to be normalized
        // against the already validated historical receipt.
        var compare=fresh with {Core=compareCore,ReviewSha256=historic.ReviewSha256};
        ReceiptRequire(historic.DtsNormalization is null && historic.DtsNormalizationSha256 is null &&
            fresh.DtsNormalization is null && fresh.DtsNormalizationSha256 is null,
            "final-path DTS normalization proof not qualified");
        ReceiptRequire(AvcUnspecifiedProofPolicy.Digest(compare)==AvcUnspecifiedProofPolicy.Digest(historic),
            "fresh output proof semantics differ from exact completed evidence");
    }
}
