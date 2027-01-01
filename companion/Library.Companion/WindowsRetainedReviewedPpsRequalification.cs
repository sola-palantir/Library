using System.Text.Json;
using Library.Execution;

namespace Library.Companion;

// Read-only evidence, NOT a worker result or a publication instruction. The
// historic command remains unchanged (including its original strict DTS policy).
// This separate exact review permits only the proven normalization for a
// single retained candidate and prior evidence, not a new execution.
public sealed record RetainedReviewedPpsRequalificationReview(string Algorithm,
    ReviewedPpsCandidateCommand HistoricalCommand, string HistoricalCommandSha256, WorkerSource Candidate,
    string SourceProofSha256, string StrictDiagnosticSha256, string DtsNormalizationSha256,
    string DtsDurationPolicy);
public sealed record RetainedReviewedPpsRequalificationEvidence(string Algorithm,
    string ReviewSha256, RetainedReviewedPpsRequalificationReview Review, string HistoricalCommandSha256,
    WorkerSource Source, WorkerSource Candidate, string SourceProofSha256, string StrictDiagnosticSha256,
    string DtsNormalizationSha256, AvcReviewedPpsSourceProof SourceProof, HevcReviewedPpsOutputProof OutputProof,
    bool FullDecodePerformed = true, bool ArchiveEligible = false, bool Executable = false);

public sealed partial class WindowsHevcUnspecifiedOutputInspector
{
    internal const string RetainedRequalificationAlgorithm = "reviewed-pps-retained-readonly-dts-requalification-v1";

    // Full source/output verification on read-only exact handles, no encoder,
    // worker reservation, output writes, reconciliation, rename, catalog, Plex
    // or candidate-ready receipt. Source and candidate are checked against the
    // previously approved exact evidence, then freshly verified under the
    // independently approved read-only review.
    public async Task<RetainedReviewedPpsRequalificationEvidence> RequalifyRetainedReviewedPpsAsync(
        RetainedReviewedPpsRequalificationReview input, AvcReviewedPpsSourceProof priorSourceProof,
        HevcReviewedPpsDiagnosticEvidence priorStrictDiagnostic, DtsDurationDiagnostic priorDtsEvidence,
        IReadOnlySet<string> approvals, CancellationToken cancellation, Action<string>? phase = null)
    {
        // Freeze every mutable caller-owned record collection.
        var review = JsonSerializer.Deserialize<RetainedReviewedPpsRequalificationReview>(ExecutionContract.Serialize(input), ExecutionContract.Json)!;
        priorSourceProof = JsonSerializer.Deserialize<AvcReviewedPpsSourceProof>(ExecutionContract.Serialize(priorSourceProof), ExecutionContract.Json)!;
        priorStrictDiagnostic = JsonSerializer.Deserialize<HevcReviewedPpsDiagnosticEvidence>(ExecutionContract.Serialize(priorStrictDiagnostic), ExecutionContract.Json)!;
        priorDtsEvidence = JsonSerializer.Deserialize<DtsDurationDiagnostic>(ExecutionContract.Serialize(priorDtsEvidence), ExecutionContract.Json)!;
        string reviewSha = AvcUnspecifiedProofPolicy.Digest(review);
        if (review is null || review.Algorithm != RetainedRequalificationAlgorithm ||
            review.DtsDurationPolicy != DtsDefaultDurationNormalizationProof.Algorithm || !approvals.Contains(reviewSha))
            throw new IOException("Exact locally approved retained read-only requalification required.");
        foreach (var sha in new[] { review.HistoricalCommandSha256, review.SourceProofSha256, review.StrictDiagnosticSha256,
            review.DtsNormalizationSha256 }) ExecutionContract.Hash(sha);
        var command = review.HistoricalCommand;
        ReviewedPpsCandidatePolicy.Validate(command,new HashSet<string>(StringComparer.Ordinal){review.HistoricalCommandSha256});
        if (command.DtsDurationPolicy is not null || command.SourceProofSha256 != review.SourceProofSha256 ||
            review.Candidate.RootId != command.TargetRootId ||
            review.Candidate.RelativePath != ReviewedPpsCandidatePolicy.Destination(command) + ".partial" ||
            AvcUnspecifiedProofPolicy.Digest(priorSourceProof) != review.SourceProofSha256 ||
            AvcUnspecifiedProofPolicy.Digest(priorStrictDiagnostic) != review.StrictDiagnosticSha256 ||
            AvcUnspecifiedProofPolicy.Digest(priorDtsEvidence) != review.DtsNormalizationSha256)
            throw new IOException("Historical strict command or exact prior proof/diagnostic/candidate differs.");
        ReviewedPpsCandidatePolicy.MatchSource(command, priorSourceProof);
        var envelope = new HevcUnspecifiedOutputReview(command.SourceReview.Review, review.SourceProofSha256, review.Candidate);
        HevcUnspecifiedOutputPolicy.ValidateReviewEnvelope(envelope);
        // Reconstruct exactly the prior strict diagnostic's collected evidence.
        // Validation is not a substitute for freshly reading both pinned files.
        var priorCore = new HevcUnspecifiedOutputProof(HevcUnspecifiedOutputPolicy.ReviewedPpsAlgorithm,
            AvcUnspecifiedProofPolicy.Digest(envelope),review.SourceProofSha256,priorStrictDiagnostic.Source,priorStrictDiagnostic.Candidate,
            priorStrictDiagnostic.FfmpegSha256,priorStrictDiagnostic.FfprobeSha256,priorStrictDiagnostic.ProbeSha256,
            priorStrictDiagnostic.ChapterSha256,priorStrictDiagnostic.Container,priorStrictDiagnostic.Bitstream,
            priorStrictDiagnostic.VideoPackets,priorStrictDiagnostic.Frames,priorStrictDiagnostic.CopiedPackets);
        var reconstructed = ReviewedPpsDtsIntegrationPolicy.BuildStrictDiagnostic(command.SourceReview, priorSourceProof, review.SourceProofSha256, priorCore);
        if (AvcUnspecifiedProofPolicy.Digest(reconstructed) != review.StrictDiagnosticSha256)
            throw new IOException("Prior strict diagnostic was not exactly the one DTS mismatch.");
        ReviewedPpsDtsIntegrationPolicy.ValidateReceipt(command.SourceReview, priorSourceProof, review.SourceProofSha256,
            priorCore, priorDtsEvidence, review.DtsNormalizationSha256);
        ReviewedPpsCandidatePolicy.CheckProfileTiming(command.Profile,priorCore.Bitstream);

        WindowsMediaWorker.ValidateRoots(configuration);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromHours(12)); var ct = deadline.Token;
        ct.ThrowIfCancellationRequested();
        var sourceRoot = configuration.Roots.Single(r => r.Id == envelope.SourceReview.Source.RootId && r.Role is "source" or "library");
        var stageRoot = configuration.Roots.Single(r => r.Id == envelope.Candidate.RootId && r.Role == "staging");
        using var state = new Scope(configuration.StateRoot);
        using var source = new Scope(sourceRoot.Path); using var stage = new Scope(stageRoot.Path); using var tools = new Scope(toolsRoot);
        // Pin the historical EXISTING lock read-only. A concurrent worker cannot
        // acquire its exclusive write lock (we never make/create a lease).
        using var oldLock = state.Read("media-worker.lock");
        var journalPrefix = ReviewedPpsCandidatePolicy.JournalPrefix + command.JobId;
        var intentName = journalPrefix + ".candidate-intent.json";
        using var intent = state.Read(intentName);
        async Task CheckHistoricalState()
        {
            static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
            if (Directory.EnumerateFileSystemEntries(state.Root,"*.journal.partial").Any() ||
                Exists(state.Resolve(journalPrefix+".candidate-validated.json")) ||
                Exists(state.Resolve(journalPrefix+".candidate-completed.json")) ||
                Exists(stage.Resolve(ReviewedPpsCandidatePolicy.Destination(command))) || intent.Length is <= 0 or > 131072)
                throw new IOException("Historical interrupted state is not an unvalidated retained partial.");
            intent.Position = 0;
            var actual = await JsonSerializer.DeserializeAsync<ReviewedPpsCandidateCommand>(intent,ExecutionContract.Json,ct);
            if (actual is null || ReviewedPpsCandidatePolicy.Digest(actual) != review.HistoricalCommandSha256)
                throw new IOException("Pinned historical intent does not match the approved original command.");
        }
        await CheckHistoricalState();
        using var original = source.Read(envelope.SourceReview.Source.RelativePath);
        using var candidate = stage.Read(envelope.Candidate.RelativePath);
        using var ffmpeg = tools.Read("bin/ffmpeg.exe"); using var ffprobe = tools.Read("bin/ffprobe.exe");
        void AssertScopes()
        {
            state.AssertPinnedRead("media-worker.lock",oldLock); state.AssertPinnedRead(intentName,intent);
            source.AssertPinnedRead(envelope.SourceReview.Source.RelativePath,original);
            stage.AssertPinnedRead(envelope.Candidate.RelativePath,candidate);
            tools.AssertPinnedRead("bin/ffmpeg.exe",ffmpeg);tools.AssertPinnedRead("bin/ffprobe.exe",ffprobe);
        }
        AssertScopes();
        phase?.Invoke("requalification-hash-before");
        await Check(original,envelope.SourceReview.Source,false,ct); await Check(candidate,envelope.Candidate,true,ct);
        var sourceApprovals = new HashSet<string>(StringComparer.Ordinal){AvcUnspecifiedProofPolicy.Digest(command.SourceReview)};
        // The same worker preflight fully recomputes the original source proof
        // on the exact held read-only source and pinned tool handles.
        var fresh = await sourceInspector.InspectReviewedPpsPinnedAsync(command.SourceReview,sourceApprovals,source,original,
            tools,ffmpeg,ffprobe,ct,phase);
        ReviewedPpsCandidatePolicy.MatchSource(command,fresh);
        var output = await VerifyReviewedPpsCoreAsync(envelope,command.SourceReview,fresh,original,candidate,
            tools,ffmpeg,ffprobe,review.DtsDurationPolicy,ct,phase);
        HevcUnspecifiedOutputPolicy.MatchReviewedPpsOutput(command.SourceReview,fresh,review.SourceProofSha256,
            review.Candidate,output,review.DtsDurationPolicy);
        ReviewedPpsCandidatePolicy.CheckProfileTiming(command.Profile,output.Core.Bitstream);
        var strict = ReviewedPpsDtsIntegrationPolicy.BuildStrictDiagnostic(command.SourceReview,fresh,review.SourceProofSha256,output.Core);
        if (AvcUnspecifiedProofPolicy.Digest(strict) != review.StrictDiagnosticSha256 ||
            output.DtsNormalizationSha256 != review.DtsNormalizationSha256 || output.DtsNormalization is null ||
            AvcUnspecifiedProofPolicy.Digest(output.DtsNormalization) != review.DtsNormalizationSha256)
            throw new IOException("Fresh strict and normalized evidence differs from separately approved diagnostic receipts.");
        phase?.Invoke("requalification-hash-after");
        AssertScopes(); await CheckHistoricalState();
        await Check(original,envelope.SourceReview.Source,false,ct); await Check(candidate,envelope.Candidate,true,ct);
        if (await Hash(ffmpeg,ct) != NativeMediaProcessor.FfmpegSha256 || await Hash(ffprobe,ct) != NativeMediaProcessor.FfprobeSha256)
            throw new IOException("Pinned requalification tools changed.");
        AssertScopes(); ct.ThrowIfCancellationRequested();
        return new(RetainedRequalificationAlgorithm,reviewSha,review,review.HistoricalCommandSha256,envelope.SourceReview.Source,
            review.Candidate,review.SourceProofSha256,review.StrictDiagnosticSha256,review.DtsNormalizationSha256,fresh,output);
    }
}
