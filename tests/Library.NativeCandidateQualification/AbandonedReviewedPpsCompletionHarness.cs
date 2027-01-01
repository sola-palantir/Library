using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Companion;
using Library.Execution;

// Explicit independently approved staged completion of a previously verified
// abandoned candidate. No encode, restart, overwrite, terminal worker receipt
// or archive authority. Reconciliation is separately invocation-bound.
public static class AbandonedReviewedPpsCompletionHarness
{
    const string Algorithm = "reviewed-pps-abandoned-staging-completion-v1";
    const string RecoveryAlgorithm = "reviewed-pps-abandoned-readonly-dts-recovery-v1";
    const string EnvelopeAlgorithm = "reviewed-pps-abandoned-local-completion-invocation-v1";
    const string SourceAlgorithm = "avc-unspecified-colour-reviewed-pps-whole-title-v2";
    const string DtsPolicy = "diagnostic-dts-hdma-matroska-default-duration-v1";
    const string Cpu = "protected-reviewed-pps-v2-1080-rf20-slow-v1";
    const string Gpu = "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1";
    const string OptionalClock = "discard-validated-progressive-avc-editorial-clock-v1";
    const int MaxJson = 524288;
    public sealed record Invocation(WindowsWorkerConfiguration Configuration,
        AbandonedReviewedPpsCompletionReview Review, AbandonedReviewedPpsRecoveryEvidence Recovery, string ToolsRoot);
    sealed record Loaded(Invocation Value, string RawSha256, string InvocationSha256, string ReviewSha256);
    static readonly JsonSerializerOptions StrictJson = new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, MaxDepth = 64
    };
    static void Require([DoesNotReturnIf(false)] bool ok, string reason) { if (!ok) throw new IOException(reason); }
    static string Digest<T>(T value) => DerivedMedia.Digest(ExecutionContract.Serialize(value));

    // Only lexical path validation is performed during digest preview. The
    // inspector must establish native handle/root identity and whole-file hashes
    // after exact approvals. No worker root is opened by ShowDigest.
    static string Absolute(string path)
    {
        Require(!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path), "Exact absolute local path required.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        Require(path == full && Path.GetPathRoot(full) != full, "Canonical non-root local path required.");
        if (OperatingSystem.IsWindows())
            Require(full.Length >= 4 && char.IsAsciiLetter(full[0]) && full[1] == ':' && full[2] == '\\' &&
                !full[3..].Contains(':') && !full.Contains('/'), "Local Windows drive path required.");
        return full;
    }
    static bool Under(string child, string parent)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return child.Equals(parent, comparison) || child.StartsWith(parent + Path.DirectorySeparatorChar, comparison);
    }
    static bool GitHash(string value) => value is { Length: 40 } &&
        value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    static Loaded Read(string invocationPath, bool reconcile)
    {
        invocationPath = Absolute(invocationPath);
        using var file = new FileStream(invocationPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(file.Length is > 0 and <= MaxJson, "Bounded abandoned completion invocation JSON required.");
        byte[] raw = new byte[checked((int)file.Length)]; file.ReadExactly(raw);
        Require(file.ReadByte() == -1, "Invocation changed while reading.");
        var inv = JsonSerializer.Deserialize<Invocation>(raw, StrictJson) ?? throw new IOException("Missing abandoned completion invocation.");
        var completion = inv.Review;
        var review = completion?.RecoveryReview;
        var recovery = inv.Recovery;
        Require(inv.Configuration?.Roots is { Length: 2 } && inv.Configuration.Roots.All(r => r != null) &&
            completion?.Algorithm == Algorithm && completion.ConfirmStagingOnly &&
            review?.Algorithm == RecoveryAlgorithm && review.HistoricalCommand?.SourceReview?.Review?.Source?.Observation != null &&
            review.Candidate?.Observation != null && recovery?.SourceProof?.Core != null && recovery.OutputProof?.Core != null,
            "Exact historical command, abandoned partial, approved recovery evidence and staging-only confirmation required.");
        Require(raw.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(inv))),
            "Exact canonical completion invocation JSON required.");
        // Exact raw canonical bytes are approved without opening reviewed roots.
        var historical = review.HistoricalCommand;
        ReviewedPpsCandidateContract.Validate(historical);
        var source = historical.SourceReview.Review.Source;
        var candidate = review.Candidate;
        var proof = recovery.SourceProof;
        Require(historical.ConfirmFullTitle && historical.SourceReview.Algorithm == SourceAlgorithm &&
            (historical.SourceReview.EditorialClockPolicy == null ||
                historical.SourceReview.EditorialClockPolicy == OptionalClock && historical.Profile == Gpu) &&
            historical.Profile is Cpu or Gpu && historical.DtsDurationPolicy == DtsPolicy &&
            Guid.TryParseExact(historical.JobId, "N", out var job) && job.ToString("N") == historical.JobId &&
            GitHash(review.HistoricalInstallationCommit) && GitHash(review.HistoricalInstallationTree),
            "Exact prior reviewed full-title command and installation provenance required.");
        Require(candidate.RootId == historical.TargetRootId &&
            candidate.RelativePath == ReviewedPpsCandidateContract.Destination(historical) + ".partial",
            "Only the historical command's deterministic abandoned partial may be verified.");
        Scope.Relative(source.RelativePath); Scope.Relative(candidate.RelativePath);
        foreach (string digest in new[] { review.HistoricalInvocationBytesSha256, review.HistoricalInvocationSha256,
            review.HistoricalCommandSha256, review.IntentSha256, review.SourceProofSha256,
            historical.SourceProofSha256, source.Sha256, candidate.Sha256, completion.ApprovedRecoveryEvidenceSha256 })
            ExecutionContract.Hash(digest);
        Require(Digest(historical) == review.HistoricalCommandSha256 && review.IntentSha256 == review.HistoricalCommandSha256 &&
            historical.SourceProofSha256 == review.SourceProofSha256 &&
            Digest(proof) == review.SourceProofSha256 && proof.Algorithm == SourceAlgorithm &&
            proof.Core.Algorithm == SourceAlgorithm && proof.Core.Source == source && proof.ReviewSha256 == Digest(historical.SourceReview) &&
            proof.Core.FfmpegSha256 == NativeMediaProcessor.FfmpegSha256 &&
            proof.Core.FfprobeSha256 == NativeMediaProcessor.FfprobeSha256 &&
            !proof.Executable && !proof.ArchiveEligible,
            "Exact historical command and source proof digests/identities differ.");
        Require(Digest(recovery) == completion.ApprovedRecoveryEvidenceSha256 &&
            recovery.Algorithm == RecoveryAlgorithm && recovery.ReviewSha256 == Digest(review) &&
            Digest(recovery.Review) == Digest(review) && recovery.HistoricalInvocationSha256 == review.HistoricalInvocationSha256 &&
            recovery.HistoricalCommandSha256 == review.HistoricalCommandSha256 && recovery.IntentSha256 == review.IntentSha256 &&
            recovery.Source == source && recovery.Candidate == candidate && recovery.SourceProofSha256 == review.SourceProofSha256 &&
            recovery.OutputProof.Algorithm == "hevc-unspecified-colour-reviewed-pps-output-proof-v2" &&
            recovery.OutputProof.SourceProofSha256 == review.SourceProofSha256 &&
            recovery.OutputProof.Core.Source == source && recovery.OutputProof.Core.Candidate == candidate &&
            recovery.OutputProof.Core.FfmpegSha256 == NativeMediaProcessor.FfmpegSha256 &&
            recovery.OutputProof.Core.FfprobeSha256 == NativeMediaProcessor.FfprobeSha256 &&
            recovery.DtsNormalizationSha256 is not null && recovery.OutputProof.DtsNormalizationSha256 == recovery.DtsNormalizationSha256 &&
            recovery.OutputProof.DtsNormalization is not null && Digest(recovery.OutputProof.DtsNormalization) == recovery.DtsNormalizationSha256 &&
            recovery.FullDecodePerformed && !recovery.TerminalReceiptEligible && !recovery.Executable && !recovery.ArchiveEligible &&
            !recovery.OutputProof.Executable && !recovery.OutputProof.ArchiveEligible &&
            !recovery.OutputProof.Core.Executable && !recovery.OutputProof.Core.ArchiveEligible,
            "Exact prior recovery evidence, real normalized DTS proof and nonterminal flags required.");
        Require(source.Observation.Bytes is > 0 and <= ReviewedPpsCandidateContract.MaximumSourceBytes &&
            candidate.Observation.Bytes > 0 && candidate.Observation.Bytes <= source.Observation.Bytes &&
            !string.IsNullOrWhiteSpace(source.Observation.Identity) && !string.IsNullOrWhiteSpace(candidate.Observation.Identity) &&
            source.Observation.Identity != candidate.Observation.Identity && source.Sha256 != candidate.Sha256 &&
            !string.IsNullOrWhiteSpace(source.RootId) && !string.IsNullOrWhiteSpace(candidate.RootId) &&
            !candidate.RootId.Equals(source.RootId, StringComparison.OrdinalIgnoreCase) &&
            inv.Configuration.Roots.Count(r => r.Role is "source" or "library" && r.Id == source.RootId) == 1 &&
            inv.Configuration.Roots.Count(r => r.Role == "staging" && r.Id == candidate.RootId) == 1,
            "Distinct explicit source and abandoned staging identities required.");
        string historicalPath = Absolute(review.HistoricalInvocationPath);
        Require(Digest(new { algorithm = "reviewed-pps-local-full-title-invocation-v1",
            sourceCommit = review.HistoricalInstallationCommit, tree = review.HistoricalInstallationTree,
            invocationPath = historicalPath, invocationBytesSha256 = review.HistoricalInvocationBytesSha256,
            commandSha256 = review.HistoricalCommandSha256 }) == review.HistoricalInvocationSha256,
            "Historical invocation digest differs from approved historical provenance.");
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        Require(!historicalPath.Equals(invocationPath, comparison), "Separate completion and historical invocation paths required.");
        var roots = inv.Configuration.Roots.Select(r => Absolute(r.Path)).Append(Absolute(inv.Configuration.StateRoot))
            .Append(Absolute(inv.ToolsRoot)).ToArray();
        for (int i = 0; i < roots.Length; i++)
        {
            Require(!Under(invocationPath, roots[i]) && !Under(historicalPath, roots[i]),
                "Completion and historical invocation files must be outside media/state/tool roots.");
            for (int j = i + 1; j < roots.Length; j++)
                Require(!Under(roots[i], roots[j]) && !Under(roots[j], roots[i]), "Reviewed roots must not overlap.");
        }
        string rawSha = Convert.ToHexStringLower(SHA256.HashData(raw)), reviewSha = Digest(completion);
        Require(AbandonedReviewedPpsCompletionPolicy.ValidateReviewStructure(completion, recovery, reviewSha) == reviewSha,
            "Completion review structure differs.");
        string invocationSha = Digest(new { algorithm = EnvelopeAlgorithm, sourceCommit = QualificationProvenance.Commit,
            tree = QualificationProvenance.Tree, invocationPath, invocationBytesSha256 = rawSha, reviewSha256 = reviewSha,
            reconcile, approvedRecoveryEvidenceSha256 = completion.ApprovedRecoveryEvidenceSha256,
            historicalInvocationSha256 = review.HistoricalInvocationSha256, historicalCommandSha256 = review.HistoricalCommandSha256,
            sourceProofSha256 = review.SourceProofSha256, candidateSha256 = candidate.Sha256 });
        return new(inv, rawSha, invocationSha, reviewSha);
    }

    public static string ShowDigest(string invocationPath, bool reconcile = false)
    {
        var loaded = Read(invocationPath, reconcile); var completion = loaded.Value.Review; var review = completion.RecoveryReview;
        return ExecutionContract.Serialize(new {
            scope = reconcile
                ? "digest-only; separately approved reconciliation of existing completion lineage; no re-encode; exact verified partial may be staged, or exact final proof rechecked"
                : "digest-only; no historical invocation/media/worker-root access; separately approved staged completion",
            algorithm = Algorithm, envelopeAlgorithm = EnvelopeAlgorithm,
            sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
            invocationBytesSha256 = loaded.RawSha256, invocationSha256 = loaded.InvocationSha256, reviewSha256 = loaded.ReviewSha256,
            historicalInvocationSha256 = review.HistoricalInvocationSha256, historicalCommandSha256 = review.HistoricalCommandSha256,
            sourceProofSha256 = review.SourceProofSha256, candidateSha256 = review.Candidate.Sha256,
            approvedRecoveryEvidenceSha256 = completion.ApprovedRecoveryEvidenceSha256, reconcile,
            review = completion, configuration = loaded.Value.Configuration, toolsRoot = loaded.Value.ToolsRoot,
            terminalReceiptEligible = false, executable = false, archiveEligible = false });
    }

    public static string Run(string invocationPath, string approvedInvocationSha256, string approvedReviewSha256,
        string approvedHistoricalInvocationSha256, string approvedHistoricalCommandSha256,
        string approvedSourceProofSha256, string approvedCandidateSha256, string approvedRecoveryEvidenceSha256,
        bool reconcile = false) =>
        RunAsync(invocationPath, approvedInvocationSha256, approvedReviewSha256,
            approvedHistoricalInvocationSha256, approvedHistoricalCommandSha256,
            approvedSourceProofSha256, approvedCandidateSha256, approvedRecoveryEvidenceSha256, reconcile).GetAwaiter().GetResult();

    static async Task<string> RunAsync(string invocationPath, string approvedInvocationSha256, string approvedReviewSha256,
        string approvedHistoricalInvocationSha256, string approvedHistoricalCommandSha256,
        string approvedSourceProofSha256, string approvedCandidateSha256, string approvedRecoveryEvidenceSha256, bool reconcile)
    {
        var loaded = Read(invocationPath, reconcile); var completion = loaded.Value.Review; var review = completion.RecoveryReview;
        foreach (string digest in new[] { approvedInvocationSha256, approvedReviewSha256,
            approvedHistoricalInvocationSha256, approvedHistoricalCommandSha256, approvedSourceProofSha256, approvedCandidateSha256,
            approvedRecoveryEvidenceSha256 }) ExecutionContract.Hash(digest);
        Require(loaded.InvocationSha256 == approvedInvocationSha256 && loaded.ReviewSha256 == approvedReviewSha256 &&
            review.HistoricalInvocationSha256 == approvedHistoricalInvocationSha256 &&
            review.HistoricalCommandSha256 == approvedHistoricalCommandSha256 &&
            review.SourceProofSha256 == approvedSourceProofSha256 && review.Candidate.Sha256 == approvedCandidateSha256 &&
            completion.ApprovedRecoveryEvidenceSha256 == approvedRecoveryEvidenceSha256,
            "All seven independently supplied exact staging completion SHA-256 approvals and explicit mode required.");
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException("Windows x64 only.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromHours(12));
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; deadline.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            var inspector = new WindowsHevcUnspecifiedOutputInspector(loaded.Value.Configuration, loaded.Value.ToolsRoot);
            void Report(string phase, string kind)
            {
                Require(phase is { Length: > 0 and <= 100 } && phase.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'),
                    "Unexpected completion diagnostic phase.");
                Console.Error.WriteLine(ExecutionContract.Serialize(new { kind, phase }));
            }
            var result = await inspector.CompleteAbandonedReviewedPpsAsync(completion, loaded.Value.Recovery,
                new HashSet<string>(StringComparer.Ordinal) { approvedReviewSha256 }, reconcile, deadline.Token,
                phase => Report(phase, "abandoned-staging-completion-phase"),
                checkpoint => Report(checkpoint, "abandoned-staging-completion-checkpoint"));
            Require(result.Algorithm == Algorithm && result.ReviewSha256 == approvedReviewSha256 &&
                Digest(result.Review) == approvedReviewSha256 &&
                result.ApprovedRecoveryEvidenceSha256 == approvedRecoveryEvidenceSha256 &&
                result.FreshRecoveryEvidenceSha256 == approvedRecoveryEvidenceSha256 &&
                result.Source == review.HistoricalCommand.SourceReview.Review.Source && result.HistoricalCandidate == review.Candidate &&
                result.FinalCandidate.RootId == review.Candidate.RootId &&
                result.FinalCandidate.RelativePath == ReviewedPpsCandidateContract.Destination(review.HistoricalCommand) &&
                result.FinalCandidate.Sha256 == review.Candidate.Sha256 &&
                result.FinalCandidate.Observation == review.Candidate.Observation &&
                result.SourceProofSha256 == approvedSourceProofSha256 &&
                result.FinalOutputProof.SourceProofSha256 == approvedSourceProofSha256 &&
                result.FinalOutputProof.Core.Source == result.Source && result.FinalOutputProof.Core.Candidate == result.FinalCandidate &&
                result.FinalOutputProof.DtsNormalizationSha256 is not null &&
                result.FinalOutputProof.DtsNormalization is not null &&
                Digest(result.FinalOutputProof.DtsNormalization) == result.FinalOutputProof.DtsNormalizationSha256 &&
                result.Origin == "abandoned-verified-partial-recovery" &&
                result.FullDecodePerformed && !result.TerminalReceiptEligible && !result.Executable && !result.ArchiveEligible &&
                !result.FinalOutputProof.Executable && !result.FinalOutputProof.ArchiveEligible &&
                !result.FinalOutputProof.Core.Executable && !result.FinalOutputProof.Core.ArchiveEligible,
                "Staging completion result differs from approvals, exact preserved bytes/identity, full decode or nonterminal policy.");
            Require(AbandonedReviewedPpsCompletionPolicy.ValidateResultStructure(completion, loaded.Value.Recovery, result, approvedReviewSha256) == Digest(result),
                "Completion result structure differs from exact approved recovery evidence.");
            return ExecutionContract.Serialize(new {
                scope = "recovered staged completion only; no encoding, worker retry, terminal receipt or archive eligibility",
                algorithm = Algorithm, envelopeAlgorithm = EnvelopeAlgorithm,
                sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
                invocationBytesSha256 = loaded.RawSha256, invocationSha256 = approvedInvocationSha256, reviewSha256 = approvedReviewSha256,
                historicalInvocationSha256 = approvedHistoricalInvocationSha256, historicalCommandSha256 = approvedHistoricalCommandSha256,
                sourceProofSha256 = approvedSourceProofSha256, candidateSha256 = approvedCandidateSha256,
                approvedRecoveryEvidenceSha256, reconcile, resultSha256 = Digest(result), result,
                terminalReceiptEligible = false, executable = false, archiveEligible = false });
        }
        finally { Console.CancelKeyPress -= cancel; }
    }
}
