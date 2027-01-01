using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Companion;
using Library.Execution;

// Explicit local read-only recovery of verification, never recovery of a
// worker job. Does not encode, resume, publish, change historical journals,
// issue a terminal receipt, authorize archive work, or write media/worker state.
public static class AbandonedReviewedPpsRecoveryHarness
{
    const string Algorithm = "reviewed-pps-abandoned-readonly-dts-recovery-v1";
    const string EnvelopeAlgorithm = "reviewed-pps-abandoned-local-verification-invocation-v1";
    const string SourceAlgorithm = "avc-unspecified-colour-reviewed-pps-whole-title-v2";
    const string DtsPolicy = "diagnostic-dts-hdma-matroska-default-duration-v1";
    const string Cpu = "protected-reviewed-pps-v2-1080-rf20-slow-v1";
    const string Gpu = "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1";
    const string OptionalClock = "discard-validated-progressive-avc-editorial-clock-v1";
    const int MaxJson = 524288;
    public sealed record Invocation(WindowsWorkerConfiguration Configuration,
        AbandonedReviewedPpsRecoveryReview Review, AvcReviewedPpsSourceProof SourceProof, string ToolsRoot);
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

    static Loaded Read(string invocationPath)
    {
        invocationPath = Absolute(invocationPath);
        using var file = new FileStream(invocationPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(file.Length is > 0 and <= MaxJson, "Bounded abandoned verification invocation JSON required.");
        byte[] raw = new byte[checked((int)file.Length)]; file.ReadExactly(raw);
        Require(file.ReadByte() == -1, "Invocation changed while reading.");
        var inv = JsonSerializer.Deserialize<Invocation>(raw, StrictJson) ?? throw new IOException("Missing abandoned verification invocation.");
        var review = inv.Review;
        Require(inv.Configuration?.Roots is { Length: 2 } && inv.Configuration.Roots.All(r => r != null) &&
            review?.Algorithm == Algorithm && review.HistoricalCommand?.SourceReview?.Review?.Source?.Observation != null &&
            review.Candidate?.Observation != null && inv.SourceProof?.Core != null,
            "Exact historical command, abandoned partial and source proof required.");
        Require(raw.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(inv))),
            "Exact canonical recovery invocation JSON required.");
        // Exact raw canonical bytes are approved without opening reviewed roots.
        var historical = review.HistoricalCommand;
        ReviewedPpsCandidateContract.Validate(historical);
        var source = historical.SourceReview.Review.Source;
        var candidate = review.Candidate;
        var proof = inv.SourceProof;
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
            historical.SourceProofSha256, source.Sha256, candidate.Sha256 })
            ExecutionContract.Hash(digest);
        Require(Digest(historical) == review.HistoricalCommandSha256 && review.IntentSha256 == review.HistoricalCommandSha256 &&
            historical.SourceProofSha256 == review.SourceProofSha256 &&
            Digest(proof) == review.SourceProofSha256 && proof.Algorithm == SourceAlgorithm &&
            proof.Core.Algorithm == SourceAlgorithm && proof.Core.Source == source && proof.ReviewSha256 == Digest(historical.SourceReview) &&
            proof.Core.FfmpegSha256 == NativeMediaProcessor.FfmpegSha256 &&
            proof.Core.FfprobeSha256 == NativeMediaProcessor.FfprobeSha256 &&
            !proof.Executable && !proof.ArchiveEligible,
            "Exact historical command and source proof digests/identities differ.");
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
        Require(!historicalPath.Equals(invocationPath, comparison), "Separate recovery and historical invocation paths required.");
        var roots = inv.Configuration.Roots.Select(r => Absolute(r.Path)).Append(Absolute(inv.Configuration.StateRoot))
            .Append(Absolute(inv.ToolsRoot)).ToArray();
        for (int i = 0; i < roots.Length; i++)
        {
            Require(!Under(invocationPath, roots[i]) && !Under(historicalPath, roots[i]),
                "Recovery and historical invocation files must be outside media/state/tool roots.");
            for (int j = i + 1; j < roots.Length; j++)
                Require(!Under(roots[i], roots[j]) && !Under(roots[j], roots[i]), "Reviewed roots must not overlap.");
        }
        string rawSha = Convert.ToHexStringLower(SHA256.HashData(raw)), reviewSha = Digest(review);
        string invocationSha = Digest(new { algorithm = EnvelopeAlgorithm, sourceCommit = QualificationProvenance.Commit,
            tree = QualificationProvenance.Tree, invocationPath, invocationBytesSha256 = rawSha, reviewSha256 = reviewSha,
            historicalInvocationSha256 = review.HistoricalInvocationSha256, historicalCommandSha256 = review.HistoricalCommandSha256,
            sourceProofSha256 = review.SourceProofSha256, candidateSha256 = candidate.Sha256 });
        return new(inv, rawSha, invocationSha, reviewSha);
    }

    public static string ShowDigest(string invocationPath)
    {
        var loaded = Read(invocationPath); var review = loaded.Value.Review;
        return ExecutionContract.Serialize(new {
            scope = "digest-only; no historical invocation/media/worker-root access; read-only abandoned verification requires six independent local approvals",
            algorithm = Algorithm, envelopeAlgorithm = EnvelopeAlgorithm,
            sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
            invocationBytesSha256 = loaded.RawSha256, invocationSha256 = loaded.InvocationSha256, reviewSha256 = loaded.ReviewSha256,
            historicalInvocationSha256 = review.HistoricalInvocationSha256, historicalCommandSha256 = review.HistoricalCommandSha256,
            sourceProofSha256 = review.SourceProofSha256, candidateSha256 = review.Candidate.Sha256,
            review, configuration = loaded.Value.Configuration, toolsRoot = loaded.Value.ToolsRoot,
            terminalReceiptEligible = false, executable = false, archiveEligible = false });
    }

    public static string Run(string invocationPath, string approvedInvocationSha256, string approvedReviewSha256,
        string approvedHistoricalInvocationSha256, string approvedHistoricalCommandSha256,
        string approvedSourceProofSha256, string approvedCandidateSha256) =>
        RunAsync(invocationPath, approvedInvocationSha256, approvedReviewSha256,
            approvedHistoricalInvocationSha256, approvedHistoricalCommandSha256,
            approvedSourceProofSha256, approvedCandidateSha256).GetAwaiter().GetResult();

    static async Task<string> RunAsync(string invocationPath, string approvedInvocationSha256, string approvedReviewSha256,
        string approvedHistoricalInvocationSha256, string approvedHistoricalCommandSha256,
        string approvedSourceProofSha256, string approvedCandidateSha256)
    {
        var loaded = Read(invocationPath); var review = loaded.Value.Review;
        foreach (string digest in new[] { approvedInvocationSha256, approvedReviewSha256,
            approvedHistoricalInvocationSha256, approvedHistoricalCommandSha256, approvedSourceProofSha256, approvedCandidateSha256 })
            ExecutionContract.Hash(digest);
        Require(loaded.InvocationSha256 == approvedInvocationSha256 && loaded.ReviewSha256 == approvedReviewSha256 &&
            review.HistoricalInvocationSha256 == approvedHistoricalInvocationSha256 &&
            review.HistoricalCommandSha256 == approvedHistoricalCommandSha256 &&
            review.SourceProofSha256 == approvedSourceProofSha256 && review.Candidate.Sha256 == approvedCandidateSha256,
            "All six independently supplied exact abandoned verification SHA-256 approvals required.");
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException("Windows x64 only.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromHours(12));
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; deadline.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            var inspector = new WindowsHevcUnspecifiedOutputInspector(loaded.Value.Configuration, loaded.Value.ToolsRoot);
            var evidence = await inspector.RecoverAbandonedReviewedPpsVerificationAsync(review, loaded.Value.SourceProof,
                new HashSet<string>(StringComparer.Ordinal) { approvedReviewSha256 }, deadline.Token,
                phase => {
                    Require(phase is { Length: > 0 and <= 80 } && phase.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'),
                        "Unexpected diagnostic phase.");
                    Console.Error.WriteLine(ExecutionContract.Serialize(new { kind = "readonly-abandoned-verification-phase", phase }));
                });
            Require(evidence.Algorithm == Algorithm && evidence.ReviewSha256 == approvedReviewSha256 &&
                Digest(evidence.Review) == approvedReviewSha256 &&
                evidence.HistoricalInvocationSha256 == approvedHistoricalInvocationSha256 &&
                evidence.HistoricalCommandSha256 == approvedHistoricalCommandSha256 && evidence.IntentSha256 == review.IntentSha256 &&
                evidence.Source == review.HistoricalCommand.SourceReview.Review.Source && evidence.Candidate == review.Candidate &&
                evidence.SourceProofSha256 == approvedSourceProofSha256 && Digest(evidence.SourceProof) == approvedSourceProofSha256 &&
                evidence.OutputProof.SourceProofSha256 == approvedSourceProofSha256 &&
                evidence.OutputProof.Core.Source == evidence.Source && evidence.OutputProof.Core.Candidate == review.Candidate &&
                evidence.DtsNormalizationSha256 is not null &&
                evidence.OutputProof.DtsNormalizationSha256 == evidence.DtsNormalizationSha256 &&
                evidence.OutputProof.DtsNormalization is not null &&
                Digest(evidence.OutputProof.DtsNormalization) == evidence.DtsNormalizationSha256 &&
                evidence.FullDecodePerformed && !evidence.TerminalReceiptEligible && !evidence.Executable && !evidence.ArchiveEligible &&
                !evidence.SourceProof.Executable && !evidence.SourceProof.ArchiveEligible &&
                !evidence.OutputProof.Executable && !evidence.OutputProof.ArchiveEligible &&
                !evidence.OutputProof.Core.Executable && !evidence.OutputProof.Core.ArchiveEligible,
                "Abandoned verification evidence differs from exact approvals, full decode or nonexecution/nonarchive policy.");
            return ExecutionContract.Serialize(new {
                scope = "abandoned partial read-only verification only; no encoding, retry, publication, terminal receipt or archive eligibility",
                algorithm = Algorithm, envelopeAlgorithm = EnvelopeAlgorithm,
                sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
                invocationBytesSha256 = loaded.RawSha256, invocationSha256 = approvedInvocationSha256, reviewSha256 = approvedReviewSha256,
                historicalInvocationSha256 = approvedHistoricalInvocationSha256, historicalCommandSha256 = approvedHistoricalCommandSha256,
                sourceProofSha256 = approvedSourceProofSha256, candidateSha256 = approvedCandidateSha256,
                evidenceSha256 = Digest(evidence), evidence, terminalReceiptEligible = false, executable = false, archiveEligible = false });
        }
        finally { Console.CancelKeyPress -= cancel; }
    }
}
