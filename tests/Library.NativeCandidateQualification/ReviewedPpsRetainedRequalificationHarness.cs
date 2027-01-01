using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Companion;
using Library.Execution;

// Explicit local read-only forensic requalification entry point. This does not
// invoke the encoder, create output files, alter prior journals, publish a
// retained partial, issue a worker success receipt, or authorize archive work.
public static class ReviewedPpsRetainedRequalificationHarness
{
    const string Algorithm = "reviewed-pps-retained-readonly-dts-requalification-v1";
    const string SourceAlgorithm = "avc-unspecified-colour-reviewed-pps-whole-title-v2";
    const string StrictAlgorithm = "hevc-reviewed-pps-readonly-mismatch-diagnostic-v1";
    const string DtsPolicy = "diagnostic-dts-hdma-matroska-default-duration-v1";
    const string Cpu = "protected-reviewed-pps-v2-1080-rf20-slow-v1";
    const string Gpu = "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1";
    const string OptionalClock = "discard-validated-progressive-avc-editorial-clock-v1";
    const int MaxJson = 524288;
    public sealed record Invocation(WindowsWorkerConfiguration Configuration,
        RetainedReviewedPpsRequalificationReview Review, AvcReviewedPpsSourceProof SourceProof,
        HevcReviewedPpsDiagnosticEvidence StrictDiagnostic, DtsDurationDiagnostic DtsNormalization, string ToolsRoot);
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
    static Loaded Read(string invocationPath)
    {
        invocationPath = Absolute(invocationPath);
        using var file = new FileStream(invocationPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(file.Length is > 0 and <= MaxJson, "Bounded retained requalification invocation JSON required.");
        byte[] raw = new byte[checked((int)file.Length)]; file.ReadExactly(raw);
        Require(file.ReadByte() == -1, "Retained requalification invocation changed while reading.");
        var inv = JsonSerializer.Deserialize<Invocation>(raw, StrictJson) ?? throw new IOException("Missing retained requalification invocation.");
        var review = inv.Review;
        Require(inv.Configuration?.Roots is { Length: 2 } && inv.Configuration.Roots.All(r => r != null) &&
            review?.Algorithm == Algorithm && review.DtsDurationPolicy == DtsPolicy &&
            review.HistoricalCommand?.SourceReview?.Review?.Source?.Observation != null && review.Candidate?.Observation != null &&
            inv.SourceProof?.Core != null && inv.StrictDiagnostic != null && inv.DtsNormalization?.Review != null,
            "Exact historical command, retained output, source proof and prior diagnostic evidence required.");
        var historical = review.HistoricalCommand;
        var source = historical.SourceReview.Review.Source;
        var candidate = review.Candidate;
        var proof = inv.SourceProof;
        var strict = inv.StrictDiagnostic;
        var dts = inv.DtsNormalization;
        Require(historical.ConfirmFullTitle && historical.SourceReview.Algorithm == SourceAlgorithm &&
            historical.SourceReview.EditorialClockPolicy is null or OptionalClock &&
            historical.Profile is Cpu or Gpu && Guid.TryParseExact(historical.JobId, "N", out _) &&
            historical.DtsDurationPolicy is null &&
            historical.SourceReview.Review.ConfirmSourceComplete && historical.SourceReview.Review.SourceAssetId > 0 &&
            historical.SourceReview.Review.SourceCopyId > 0,
            "Exact prior unnormalized full-title reviewed-PPS command required.");
        var expectedPartial = $"{(historical.Profile == Gpu ? "reviewed-pps-nvenc-cq24" : "reviewed-pps-rf20")}-{historical.JobId}.mkv.partial";
        Require(candidate.RootId == historical.TargetRootId && candidate.RelativePath == expectedPartial,
            "Only the exact historical command's retained partial may be requalified.");
        Scope.Relative(source.RelativePath); Scope.Relative(candidate.RelativePath);
        foreach (string digest in new[] { review.HistoricalCommandSha256, review.SourceProofSha256, review.StrictDiagnosticSha256,
            review.DtsNormalizationSha256, historical.SourceProofSha256, source.Sha256, candidate.Sha256 })
            ExecutionContract.Hash(digest);
        Require(Digest(historical) == review.HistoricalCommandSha256 &&
            historical.SourceProofSha256 == review.SourceProofSha256 &&
            Digest(proof) == review.SourceProofSha256 && proof.Algorithm == SourceAlgorithm &&
            proof.Core.Source == source && proof.ReviewSha256 == Digest(historical.SourceReview) &&
            !proof.Executable && !proof.ArchiveEligible,
            "Exact historical command and source proof digests differ.");
        var strictReview = new HevcReviewedPpsDiagnosticReview(StrictAlgorithm, historical.SourceReview, review.SourceProofSha256, candidate);
        Require(Digest(strict) == review.StrictDiagnosticSha256 && strict.Algorithm == StrictAlgorithm &&
            strict.ReviewSha256 == Digest(strictReview) && strict.SourceProofSha256 == review.SourceProofSha256 &&
            strict.Source == source && strict.Candidate == candidate &&
            !strict.FullDecodePerformed && !strict.Executable && !strict.ArchiveEligible,
            "Exact retained strict diagnostic digest or identity differs.");
        Require(Digest(dts) == review.DtsNormalizationSha256 && dts.Algorithm == DtsPolicy &&
            dts.Review.Policy == DtsPolicy && dts.ReviewSha256 == Digest(dts.Review) &&
            dts.Source == source && dts.Candidate == candidate && dts.Review.Source == source && dts.Review.Candidate == candidate &&
            dts.Review.SourceProofSha256 == review.SourceProofSha256 && dts.Review.DiagnosticSha256 == review.StrictDiagnosticSha256 &&
            dts.Review.FfmpegSha256 == strict.FfmpegSha256 && dts.Review.FfprobeSha256 == strict.FfprobeSha256 &&
            strict.FfmpegSha256 == NativeMediaProcessor.FfmpegSha256 && strict.FfprobeSha256 == NativeMediaProcessor.FfprobeSha256 &&
            proof.Core.FfmpegSha256 == strict.FfmpegSha256 && proof.Core.FfprobeSha256 == strict.FfprobeSha256 &&
            !dts.Executable && !dts.ArchiveEligible,
            "Exact prior DTS normalization evidence digest or identity differs.");
        Require(source.Observation.Bytes is > 0 and <= (100L << 30) && candidate.Observation.Bytes > 0 &&
            candidate.Observation.Bytes <= source.Observation.Bytes && !string.IsNullOrWhiteSpace(source.Observation.Identity) &&
            !string.IsNullOrWhiteSpace(candidate.Observation.Identity) && source.Observation.Identity != candidate.Observation.Identity &&
            source.Sha256 != candidate.Sha256 && !string.IsNullOrWhiteSpace(source.RootId) && !string.IsNullOrWhiteSpace(candidate.RootId) &&
            !candidate.RootId.Equals(source.RootId, StringComparison.OrdinalIgnoreCase) &&
            inv.Configuration.Roots.Count(r => r.Role is "source" or "library" && r.Id == source.RootId) == 1 &&
            inv.Configuration.Roots.Count(r => r.Role == "staging" && r.Id == candidate.RootId) == 1,
            "Distinct explicit source and retained staging identities required.");
        var roots = inv.Configuration.Roots.Select(r => Absolute(r.Path)).Append(Absolute(inv.Configuration.StateRoot))
            .Append(Absolute(inv.ToolsRoot)).ToArray();
        for (int i=0;i<roots.Length;i++)
        {
            Require(!Under(invocationPath,roots[i]), "Retained requalification invocation must be outside media/state/tool roots.");
            for (int j=i+1;j<roots.Length;j++)
                Require(!Under(roots[i],roots[j]) && !Under(roots[j],roots[i]), "Retained requalification roots must not overlap.");
        }
        string rawSha = Convert.ToHexStringLower(SHA256.HashData(raw)), reviewSha = Digest(review);
        string invocationSha = Digest(new { algorithm=Algorithm, sourceCommit=QualificationProvenance.Commit,
            tree=QualificationProvenance.Tree, invocationPath, invocationBytesSha256=rawSha, reviewSha256=reviewSha,
            historicalCommandSha256=review.HistoricalCommandSha256, sourceProofSha256=review.SourceProofSha256,
            strictDiagnosticSha256=review.StrictDiagnosticSha256, dtsNormalizationSha256=review.DtsNormalizationSha256 });
        return new(inv,rawSha,invocationSha,reviewSha);
    }

    public static string ShowDigest(string invocationPath)
    {
        var loaded=Read(invocationPath); var review=loaded.Value.Review;
        return ExecutionContract.Serialize(new {
            scope="digest-only; no source/media/worker-root access; retained read-only requalification requires all six exact local approvals",
            algorithm=Algorithm, sourceCommit=QualificationProvenance.Commit, tree=QualificationProvenance.Tree,
            invocationBytesSha256=loaded.RawSha256, invocationSha256=loaded.InvocationSha256, reviewSha256=loaded.ReviewSha256,
            historicalCommandSha256=review.HistoricalCommandSha256, sourceProofSha256=review.SourceProofSha256,
            strictDiagnosticSha256=review.StrictDiagnosticSha256, dtsNormalizationSha256=review.DtsNormalizationSha256,
            review, configuration=loaded.Value.Configuration, toolsRoot=loaded.Value.ToolsRoot,
            executable=false, archiveEligible=false });
    }

    public static string Run(string invocationPath, string approvedInvocationSha256, string approvedReviewSha256,
        string approvedHistoricalCommandSha256, string approvedSourceProofSha256, string approvedStrictDiagnosticSha256,
        string approvedDtsNormalizationSha256) =>
        RunAsync(invocationPath,approvedInvocationSha256,approvedReviewSha256,approvedHistoricalCommandSha256,
            approvedSourceProofSha256,approvedStrictDiagnosticSha256,approvedDtsNormalizationSha256).GetAwaiter().GetResult();

    static async Task<string> RunAsync(string invocationPath, string approvedInvocationSha256, string approvedReviewSha256,
        string approvedHistoricalCommandSha256, string approvedSourceProofSha256, string approvedStrictDiagnosticSha256,
        string approvedDtsNormalizationSha256)
    {
        var loaded=Read(invocationPath);var review=loaded.Value.Review;
        foreach(string digest in new[]{approvedInvocationSha256,approvedReviewSha256,approvedHistoricalCommandSha256,
            approvedSourceProofSha256,approvedStrictDiagnosticSha256,approvedDtsNormalizationSha256}) ExecutionContract.Hash(digest);
        Require(loaded.InvocationSha256==approvedInvocationSha256 && loaded.ReviewSha256==approvedReviewSha256 &&
            review.HistoricalCommandSha256==approvedHistoricalCommandSha256 && review.SourceProofSha256==approvedSourceProofSha256 &&
            review.StrictDiagnosticSha256==approvedStrictDiagnosticSha256 && review.DtsNormalizationSha256==approvedDtsNormalizationSha256,
            "All six exact independently supplied retained requalification SHA-256 approvals required.");
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess) throw new PlatformNotSupportedException("Windows x64 only.");
        using var deadline=new CancellationTokenSource(TimeSpan.FromHours(12));
        ConsoleCancelEventHandler cancel=(_,e)=>{e.Cancel=true;deadline.Cancel();};
        Console.CancelKeyPress+=cancel;
        try
        {
            var inspector=new WindowsHevcUnspecifiedOutputInspector(loaded.Value.Configuration,loaded.Value.ToolsRoot);
            var evidence=await inspector.RequalifyRetainedReviewedPpsAsync(review,loaded.Value.SourceProof,loaded.Value.StrictDiagnostic,
                loaded.Value.DtsNormalization,new HashSet<string>(StringComparer.Ordinal){approvedReviewSha256},deadline.Token,
                phase=>Console.Error.WriteLine(ExecutionContract.Serialize(new {kind="readonly-retained-requalification-phase",phase})));
            Require(evidence.Algorithm==Algorithm && evidence.ReviewSha256==approvedReviewSha256 &&
                Digest(evidence.Review)==approvedReviewSha256 &&
                evidence.HistoricalCommandSha256==approvedHistoricalCommandSha256 &&
                evidence.Source==review.HistoricalCommand.SourceReview.Review.Source && evidence.Candidate==review.Candidate &&
                evidence.SourceProofSha256==approvedSourceProofSha256 && Digest(evidence.SourceProof)==approvedSourceProofSha256 &&
                evidence.StrictDiagnosticSha256==approvedStrictDiagnosticSha256 &&
                evidence.DtsNormalizationSha256==approvedDtsNormalizationSha256 &&
                evidence.OutputProof.SourceProofSha256==approvedSourceProofSha256 &&
                evidence.OutputProof.Core.Candidate==review.Candidate &&
                evidence.OutputProof.DtsNormalizationSha256==approvedDtsNormalizationSha256 &&
                evidence.OutputProof.DtsNormalization is not null &&
                Digest(evidence.OutputProof.DtsNormalization)==approvedDtsNormalizationSha256 &&
                evidence.FullDecodePerformed && !evidence.Executable && !evidence.ArchiveEligible &&
                !evidence.SourceProof.Executable && !evidence.SourceProof.ArchiveEligible &&
                !evidence.OutputProof.Executable && !evidence.OutputProof.ArchiveEligible &&
                !evidence.OutputProof.Core.Executable && !evidence.OutputProof.Core.ArchiveEligible,
                "Retained requalification evidence differs from exact approvals, full decode or nonexecution/ nonarchive policy.");
            return ExecutionContract.Serialize(new {
                scope="retained partial read-only requalification only; no encoding, publication, retry, worker receipt or archive eligibility",
                algorithm=Algorithm, sourceCommit=QualificationProvenance.Commit, tree=QualificationProvenance.Tree,
                invocationBytesSha256=loaded.RawSha256, invocationSha256=approvedInvocationSha256, reviewSha256=approvedReviewSha256,
                historicalCommandSha256=approvedHistoricalCommandSha256, sourceProofSha256=approvedSourceProofSha256,
                strictDiagnosticSha256=approvedStrictDiagnosticSha256, dtsNormalizationSha256=approvedDtsNormalizationSha256,
                evidenceSha256=Digest(evidence), evidence, executable=false, archiveEligible=false });
        }
        finally { Console.CancelKeyPress-=cancel; }
    }
}
