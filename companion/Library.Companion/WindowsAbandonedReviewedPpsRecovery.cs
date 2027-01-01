using System.Text.Json;
using Library.Execution;

namespace Library.Companion;

// Evidence-only recovery of exactly one retained unvalidated partial. The
// reviewed historical invocation, not the present inspector installation,
// supplies its original command and opt-in policy. No queue/publication result.
public sealed record AbandonedReviewedPpsRecoveryReview(string Algorithm,string HistoricalInvocationPath,
    string HistoricalInstallationCommit,string HistoricalInstallationTree,string HistoricalInvocationBytesSha256,
    string HistoricalInvocationSha256,string HistoricalCommandSha256,string IntentSha256,
    ReviewedPpsCandidateCommand HistoricalCommand,WorkerSource Candidate,string SourceProofSha256);
public sealed record AbandonedReviewedPpsRecoveryEvidence(string Algorithm,string ReviewSha256,
    AbandonedReviewedPpsRecoveryReview Review,string HistoricalInvocationSha256,string HistoricalCommandSha256,
    string IntentSha256,WorkerSource Source,WorkerSource Candidate,string SourceProofSha256,
    AvcReviewedPpsSourceProof SourceProof,HevcReviewedPpsOutputProof OutputProof,string? DtsNormalizationSha256,
    bool FullDecodePerformed=true,bool TerminalReceiptEligible=false,bool Executable=false,bool ArchiveEligible=false);

public sealed partial class WindowsHevcUnspecifiedOutputInspector
{
    public const string AbandonedRecoveryAlgorithm="reviewed-pps-abandoned-readonly-dts-recovery-v1";

    internal static (AbandonedReviewedPpsRecoveryReview Review,AvcReviewedPpsSourceProof SourceProof,string ReviewSha256)
        ValidateAbandonedRecoveryReview(AbandonedReviewedPpsRecoveryReview input,AvcReviewedPpsSourceProof priorSourceProof,
            IReadOnlySet<string> approvals)
    {
        ArgumentNullException.ThrowIfNull(input);ArgumentNullException.ThrowIfNull(priorSourceProof);
        ArgumentNullException.ThrowIfNull(approvals);
        // Freeze every caller-owned collection and approve only the exact
        // reviewed historical invocation and candidate identity/hash.
        string reviewJson=ExecutionContract.Serialize(input);
        string proofJson=ExecutionContract.Serialize(priorSourceProof);
        ReceiptRequire(reviewJson.Length<=131072&&proofJson.Length<=131072,"bounded recovery review and proof required");
        var review=JsonSerializer.Deserialize<AbandonedReviewedPpsRecoveryReview>(reviewJson,ReceiptJson)
            ??throw new IOException("Missing abandoned recovery review.");
        var proof=JsonSerializer.Deserialize<AvcReviewedPpsSourceProof>(proofJson,ReceiptJson)
            ??throw new IOException("Missing approved historical source proof.");
        string reviewSha=AvcUnspecifiedProofPolicy.Digest(review);
        ReceiptRequire(review.Algorithm==AbandonedRecoveryAlgorithm&&approvals.Contains(reviewSha)&&
            ReceiptCommit(review.HistoricalInstallationCommit)&&ReceiptCommit(review.HistoricalInstallationTree)&&
            !string.IsNullOrWhiteSpace(review.HistoricalInvocationPath)&&review.HistoricalInvocationPath.Length<=32767,
            "exact approved abandoned historical invocation required");
        foreach(string digest in new[]{review.HistoricalInvocationBytesSha256,review.HistoricalInvocationSha256,
            review.HistoricalCommandSha256,review.IntentSha256,review.SourceProofSha256})ExecutionContract.Hash(digest);
        ReviewedPpsCandidatePolicy.Validate(review.HistoricalCommand,new HashSet<string>(StringComparer.Ordinal){review.HistoricalCommandSha256});
        var command=review.HistoricalCommand;
        ReceiptRequire(command.DtsDurationPolicy==DtsDefaultDurationNormalizationProof.Algorithm&&
            command.SourceProofSha256==review.SourceProofSha256&&
            review.IntentSha256==review.HistoricalCommandSha256&&
            review.Candidate is not null&&review.Candidate.Observation is not null&&
            review.Candidate.RootId==command.TargetRootId&&
            !review.Candidate.RootId.Equals(command.SourceReview.Review.Source.RootId,StringComparison.OrdinalIgnoreCase)&&
            review.Candidate.Sha256!=command.SourceReview.Review.Source.Sha256&&
            review.Candidate.RelativePath==ReviewedPpsCandidatePolicy.Destination(command)+".partial"&&
            AvcUnspecifiedProofPolicy.Digest(proof)==review.SourceProofSha256,
            "historical explicit DTS opt-in, exact intent, prior proof and deterministic retained partial required");
        ReceiptRequire(AvcUnspecifiedProofPolicy.Digest(new
        {
            algorithm=ReceiptInvocationAlgorithm,sourceCommit=review.HistoricalInstallationCommit,
            tree=review.HistoricalInstallationTree,invocationPath=review.HistoricalInvocationPath,
            invocationBytesSha256=review.HistoricalInvocationBytesSha256,commandSha256=review.HistoricalCommandSha256
        })==review.HistoricalInvocationSha256,"historical invocation digest differs from approved historical provenance");
        ReviewedPpsCandidatePolicy.MatchSource(command,proof);
        HevcUnspecifiedOutputPolicy.ValidateReviewEnvelope(new(command.SourceReview.Review,review.SourceProofSha256,review.Candidate));
        return (review,proof,reviewSha);
    }

    // No lease creation, encoding, reconciliation, publication, journal writes
    // or receipt signing. Existing lock is exclusively held READ ONLY; after
    // verification the same unvalidated .partial and historical intent remain.
    public async Task<AbandonedReviewedPpsRecoveryEvidence> RecoverAbandonedReviewedPpsVerificationAsync(
        AbandonedReviewedPpsRecoveryReview input,AvcReviewedPpsSourceProof priorSourceProof,
        IReadOnlySet<string> approvals,CancellationToken cancellation,Action<string>? phase=null)
    {
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("Abandoned native candidate verification requires Windows x64.");
        var (review,prior,reviewSha)=ValidateAbandonedRecoveryReview(input,priorSourceProof,approvals);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromHours(12));
        return await WithAbandonedPinnedAsync(review,prior,reviewSha,deadline.Token,async(pinned,ct)=>
        {
            // The original read-only recovery still refuses any final output
            // and never opens a writable candidate or creates a journal.
            var final=ReviewedPpsCandidatePolicy.Destination(review.HistoricalCommand);
            using var candidate=pinned.Stage.Read(review.Candidate.RelativePath);
            void AssertCandidate()
            {
                pinned.Stage.AssertPinnedRead(review.Candidate.RelativePath,candidate);
                var finalPath=pinned.Stage.Resolve(final);
                string recoveryPrefix=ReviewedPpsCandidatePolicy.JournalPrefix+review.HistoricalCommand.JobId+".recovery-";
                ReceiptRequire(!File.Exists(finalPath)&&!Directory.Exists(finalPath)&&
                    !Directory.EnumerateFileSystemEntries(pinned.State.Root)
                        .Select(Path.GetFileName).Any(n=>n is not null&&n.StartsWith(recoveryPrefix,StringComparison.OrdinalIgnoreCase)),
                    "historical state must remain an untorn unvalidated retained partial without recovery lineage");
            }
            var (fresh,output)=await VerifyAbandonedPinnedAsync(pinned,candidate,review.Candidate,false,AssertCandidate,phase,ct);
            return RecoveryEvidence(pinned,fresh,output);
        });
    }

    private sealed record AbandonedPinnedContext(AbandonedReviewedPpsRecoveryReview Review,
        AvcReviewedPpsSourceProof Prior,string ReviewSha,Scope OriginalScope,Scope Stage,Scope State,Scope Tools,
        FileStream Original,FileStream Ffmpeg,FileStream Ffprobe,Action AssertPinned);

    // Both read-only recovery and exact staging completion hold the same
    // existing historical lock, source/tool handles and directory identities
    // for their entire operation; no legacy worker authority is created.
    private async Task<T> WithAbandonedPinnedAsync<T>(AbandonedReviewedPpsRecoveryReview review,
        AvcReviewedPpsSourceProof prior,string reviewSha,CancellationToken ct,
        Func<AbandonedPinnedContext,CancellationToken,Task<T>> consume)
    {
        var command=review.HistoricalCommand;
        ct.ThrowIfCancellationRequested();
        string invocationPath=ReceiptAbsolute(review.HistoricalInvocationPath);
        using var invocationScope=new Scope(Path.GetDirectoryName(invocationPath)!);
        string invocationName=Path.GetFileName(invocationPath);
        using var invocationFile=invocationScope.Read(invocationName);
        var invocationObservation=WindowsPublication.Observe(invocationFile,true);
        byte[] invocationBytes=ReceiptReadBytes(invocationFile,131072);
        var invocation=ReceiptParseCanonical<NativeReceiptLocalInvocation>(invocationBytes);
        // The input configuration/tools were independently supplied to this
        // inspector. The original on-disk invocation must name them exactly.
        ReceiptRequire(ReceiptHashBytes(invocationBytes)==review.HistoricalInvocationBytesSha256&&
            ExecutionContract.Serialize(invocation.Command)==ExecutionContract.Serialize(command)&&
            ExecutionContract.Serialize(invocation.Configuration)==ExecutionContract.Serialize(configuration)&&
            invocation.ToolsRoot==toolsRoot,"historical invocation bytes, command, configuration or pinned tools differ");
        ReceiptRequire(configuration.Roots is {Length:2}&&configuration.Roots.All(r=>r!=null),
            "exact two source/staging roots required");
        var source=command.SourceReview.Review.Source;
        var sourceRoot=configuration.Roots.SingleOrDefault(r=>r.Id==source.RootId&&r.Role is "source" or "library");
        var stageRoot=configuration.Roots.SingleOrDefault(r=>r.Id==command.TargetRootId&&r.Role=="staging");
        ReceiptRequire(sourceRoot is not null&&stageRoot is not null,"exact source/staging root mapping required");
        string[] paths=[ReceiptAbsolute(sourceRoot.Path),ReceiptAbsolute(stageRoot.Path),
            ReceiptAbsolute(configuration.StateRoot),ReceiptAbsolute(invocation.ToolsRoot)];
        for(int i=0;i<paths.Length;i++)
        {
            ReceiptRequire(!ReceiptSameOrUnder(invocationPath,paths[i]),"historical invocation overlaps reviewed roots");
            for(int j=i+1;j<paths.Length;j++)
                ReceiptRequire(!ReceiptSameOrUnder(paths[i],paths[j])&&!ReceiptSameOrUnder(paths[j],paths[i]),
                    "reviewed roots must remain distinct and non-overlapping");
        }
        WindowsMediaWorker.ValidateRoots(configuration);
        using var originalScope=new Scope(sourceRoot.Path);
        using var stage=new Scope(stageRoot.Path);
        using var state=new Scope(configuration.StateRoot);
        using var tools=new Scope(toolsRoot);
        string[] physical=[ReceiptPhysicalDirectory(originalScope.Root),ReceiptPhysicalDirectory(stage.Root),
            ReceiptPhysicalDirectory(state.Root),ReceiptPhysicalDirectory(tools.Root)];
        string physicalInvocation=ReceiptPhysicalDirectory(invocationScope.Root);
        for(int i=0;i<physical.Length;i++)
        {
            ReceiptRequire(!ReceiptSameOrUnder(physicalInvocation,physical[i]),"historical invocation physical root overlaps reviewed roots");
            for(int j=i+1;j<physical.Length;j++)
                ReceiptRequire(!ReceiptSameOrUnder(physical[i],physical[j])&&!ReceiptSameOrUnder(physical[j],physical[i]),
                    "reviewed physical roots overlap");
        }
        using var workerLock=state.ReadExistingExclusiveLock();
        var lockObservation=WindowsPublication.Observe(workerLock,true);
        string journal=ReviewedPpsCandidatePolicy.JournalPrefix+command.JobId;
        string intentName=journal+".candidate-intent.json";
        using var intent=state.Read(intentName);
        var intentObservation=WindowsPublication.Observe(intent,true);
        byte[] intentBytes=ReceiptReadBytes(intent,131072);
        var oldCommand=ReceiptParseCanonical<ReviewedPpsCandidateCommand>(intentBytes);
        ReceiptRequire(ReceiptHashBytes(intentBytes)==review.IntentSha256&&
            ExecutionContract.Serialize(oldCommand)==ExecutionContract.Serialize(command),
            "historical intent raw bytes or immutable command differs");
        void AssertHistorical()
        {
            static bool Exists(string path)=>File.Exists(path)||Directory.Exists(path);
            ReceiptRequire(!Directory.EnumerateFileSystemEntries(state.Root,"*.journal.partial").Any()&&
                !Exists(state.Resolve(journal+".candidate-validated.json"))&&
                !Exists(state.Resolve(journal+".candidate-completed.json")),
                "historical state must remain an untorn unvalidated retained partial without legacy completion markers");
            ReviewedPpsCandidatePolicy.CheckReservations(state,new WorkerJournal(state),command);
        }
        AssertHistorical();
        using var original=originalScope.Read(source.RelativePath);
        using var ffmpeg=tools.Read("bin/ffmpeg.exe");
        using var ffprobe=tools.Read("bin/ffprobe.exe");
        void AssertPinned()
        {
            invocationScope.AssertPinnedRead(invocationName,invocationFile);
            state.AssertPinnedRead("media-worker.lock",workerLock);
            state.AssertPinnedRead(intentName,intent);
            originalScope.AssertPinnedRead(source.RelativePath,original);
            tools.AssertPinnedRead("bin/ffmpeg.exe",ffmpeg);
            tools.AssertPinnedRead("bin/ffprobe.exe",ffprobe);
            ReceiptRequire(WindowsPublication.Observe(workerLock,true)==lockObservation&&
                WindowsPublication.Observe(intent,true)==intentObservation&&
                WindowsPublication.Observe(invocationFile,true)==invocationObservation&&
                intentBytes.AsSpan().SequenceEqual(ReceiptReadBytes(intent,131072))&&
                invocationBytes.AsSpan().SequenceEqual(ReceiptReadBytes(invocationFile,131072)),
                "pinned historical lock, intent or invocation changed");
            AssertHistorical();
        }

        AssertPinned();
        return await consume(new(review,prior,reviewSha,originalScope,stage,state,tools,
            original,ffmpeg,ffprobe,AssertPinned),ct);
    }

    private async Task<(AvcReviewedPpsSourceProof SourceProof,HevcReviewedPpsOutputProof OutputProof)>
        VerifyAbandonedPinnedAsync(AbandonedPinnedContext pinned, FileStream candidate,WorkerSource candidateSpec,
            bool finalPath,Action assertCandidate,Action<string>? phase,CancellationToken ct)
    {
        var review=pinned.Review;var prior=pinned.Prior;var command=review.HistoricalCommand;
        var source=command.SourceReview.Review.Source;
        var original=pinned.Original;var ffmpeg=pinned.Ffmpeg;var ffprobe=pinned.Ffprobe;
        var tools=pinned.Tools;var originalScope=pinned.OriginalScope;
        void AssertAll(){pinned.AssertPinned();assertCandidate();}
        AssertAll();ct.ThrowIfCancellationRequested();
        phase?.Invoke("recovery-hash-before");
        await Check(original,source,false,ct);
        await Check(candidate,candidateSpec,true,ct);
        ReceiptRequire(await Hash(ffmpeg,ct)==NativeMediaProcessor.FfmpegSha256&&
            await Hash(ffprobe,ct)==NativeMediaProcessor.FfprobeSha256,"exact pinned tool binaries required");
        var sourceApprovals=new HashSet<string>(StringComparer.Ordinal){AvcUnspecifiedProofPolicy.Digest(command.SourceReview)};
        var fresh=await sourceInspector.InspectReviewedPpsPinnedAsync(command.SourceReview,sourceApprovals,
            originalScope,original,tools,ffmpeg,ffprobe,ct,phase);
        ReviewedPpsCandidatePolicy.MatchSource(command,fresh);
        ReceiptRequire(ExecutionContract.Serialize(fresh)==ExecutionContract.Serialize(prior),
            "fresh whole-title source proof differs from prior exact approval");
        var envelope=new HevcUnspecifiedOutputReview(command.SourceReview.Review,review.SourceProofSha256,candidateSpec);
        var output=await VerifyReviewedPpsCoreAsync(envelope,command.SourceReview,fresh,original,candidate,
            tools,ffmpeg,ffprobe,command.DtsDurationPolicy,ct,phase,finalDtsCommand:finalPath?command:null);
        HevcUnspecifiedOutputPolicy.MatchReviewedPpsOutput(command.SourceReview,fresh,review.SourceProofSha256,
            candidateSpec,output,command.DtsDurationPolicy,finalDtsCommand:finalPath?command:null);
        ReviewedPpsCandidatePolicy.CheckProfileTiming(command.Profile,output.Core.Bitstream);
        ReceiptRequire(output.Core.Bitstream.ColourTripletEvidence=="explicit-unspecified"&&
            !output.ArchiveEligible&&!output.Executable&&output.DtsNormalization is not null&&
            output.DtsNormalizationSha256 is not null&&
            output.DtsNormalizationSha256==AvcUnspecifiedProofPolicy.Digest(output.DtsNormalization),
            "exact actual normalized DTS discrepancy and explicit unspecified candidate proof required");
        ReviewedPpsDtsIntegrationPolicy.ValidateReceipt(command.SourceReview,fresh,review.SourceProofSha256,
            output.Core,output.DtsNormalization,output.DtsNormalizationSha256,finalDtsCommand:finalPath?command:null);
        phase?.Invoke("recovery-hash-after");
        AssertAll();
        await Check(original,source,false,ct);
        await Check(candidate,candidateSpec,true,ct);
        ReceiptRequire(await Hash(ffmpeg,ct)==NativeMediaProcessor.FfmpegSha256&&
            await Hash(ffprobe,ct)==NativeMediaProcessor.FfprobeSha256,"pinned verification tools changed");
        AssertAll();ct.ThrowIfCancellationRequested();
        return (fresh,output);
    }

    private static AbandonedReviewedPpsRecoveryEvidence RecoveryEvidence(AbandonedPinnedContext pinned,
        AvcReviewedPpsSourceProof fresh,HevcReviewedPpsOutputProof output)
    {
        var review=pinned.Review;
        return new(AbandonedRecoveryAlgorithm,pinned.ReviewSha,review,review.HistoricalInvocationSha256,
            review.HistoricalCommandSha256,review.IntentSha256,review.HistoricalCommand.SourceReview.Review.Source,
            review.Candidate,review.SourceProofSha256,fresh,output,output.DtsNormalizationSha256);
    }
}
