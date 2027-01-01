using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Companion;
using Library.Execution;

// Invented input only. Exercise the same operator diagnostic entry point with an
// independently observed retained copy of a verified synthetic candidate. No
// product paths or production invocation are accepted by this fixture.
public static class HevcMismatchDiagnosticNativeTest
{
    const string Algorithm = "hevc-reviewed-pps-readonly-mismatch-diagnostic-v1";
    static string Digest<T>(T value) => DerivedMedia.Digest(ExecutionContract.Serialize(value));
    static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }
    static void Require(bool condition, string reason)
    {
        if (!condition) throw new IOException(reason);
    }
    static void Write(string path, string json)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(Encoding.UTF8.GetBytes(json));
        file.Flush(true);
    }
    static JsonElement Read(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 64 });
        return doc.RootElement.Clone();
    }
    static string Absolute(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    sealed record Approval(string Invocation, string Review, string SourceProof, string Bytes);
    static Approval Preview(string path, HevcMismatchDiagnosticHarness.Invocation invocation)
    {
        using var doc = JsonDocument.Parse(HevcMismatchDiagnosticHarness.ShowDigest(path));
        var preview = doc.RootElement;
        Require(preview.GetProperty("sourceCommit").GetString() == QualificationProvenance.Commit &&
            preview.GetProperty("tree").GetString() == QualificationProvenance.Tree &&
            !preview.GetProperty("executable").GetBoolean() && !preview.GetProperty("archiveEligible").GetBoolean() &&
            preview.GetProperty("scope").GetString() == "digest-only; no media access",
            "Diagnostic digest preview lost exact provenance or claimed executable/archive eligibility.");
        var approval = new Approval(preview.GetProperty("invocationSha256").GetString()!,
            preview.GetProperty("reviewSha256").GetString()!, invocation.Review.SourceProofSha256,
            preview.GetProperty("invocationBytesSha256").GetString()!);
        ExecutionContract.Hash(approval.Invocation); ExecutionContract.Hash(approval.Review);
        ExecutionContract.Hash(approval.SourceProof); ExecutionContract.Hash(approval.Bytes);
        Require(approval.Bytes == Hash(path) && approval.Review == Digest(invocation.Review) &&
            approval.SourceProof == Digest(invocation.SourceProof),
            "Digest preview differs from exact generated invocation bytes/review/source proof.");
        return approval;
    }

    public static string Run(string testParent, string toolsRoot, string profile = "GPU")
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("Invented Windows x64 diagnostic qualification only.");
        Require(profile is "CPU" or "GPU", "Explicit CPU or GPU invented profile required.");
        testParent = Absolute(testParent); toolsRoot = Absolute(toolsRoot);
        // This existing fixture creates and verifies the complete candidate via
        // the same exact local operator invocation, on invented media only.
        string candidateEvidence = ReviewedPpsLocalInvocationHarness.Run(testParent, toolsRoot, profile);
        var home = Absolute(Path.GetDirectoryName(candidateEvidence)!);
        using var homeScope = new Scope(home);
        var fixture = Read(candidateEvidence);
        Require(fixture.GetProperty("passed").GetBoolean() && fixture.GetProperty("syntheticOnly").GetBoolean() &&
            fixture.GetProperty("sourceCommit").GetString() == QualificationProvenance.Commit &&
            fixture.GetProperty("tree").GetString() == QualificationProvenance.Tree,
            "Exact successful invented candidate evidence required.");
        var receipt = fixture.GetProperty("receipt");
        var result = receipt.GetProperty("result").Deserialize<ReviewedPpsCandidateResult>(ExecutionContract.Json)
            ?? throw new IOException("Missing exact invented candidate result.");
        string originalInvocationPath = Path.Combine(home, "local-invocations", "approved.json");
        var originalInvocation = Read(originalInvocationPath).Deserialize<ReviewedPpsLocalInvocation.Invocation>(ExecutionContract.Json)
            ?? throw new IOException("Missing exact original generated invocation.");
        var command = originalInvocation.Command;
        Require(receipt.GetProperty("resultSha256").GetString() == Digest(result) &&
            receipt.GetProperty("commandSha256").GetString() == Digest(command) &&
            receipt.GetProperty("invocationBytesSha256").GetString() == Hash(originalInvocationPath) &&
            result.CommandSha256 == Digest(command) && result.Source == command.SourceReview.Review.Source &&
            result.SourceProof.ReviewSha256 == Digest(command.SourceReview) &&
            Digest(result.SourceProof) == command.SourceProofSha256 &&
            result.OutputProof.SourceProofSha256 == command.SourceProofSha256 &&
            !result.ArchiveEligible && !result.SourceProof.ArchiveEligible && !result.SourceProof.Executable &&
            !result.OutputProof.ArchiveEligible && !result.OutputProof.Executable,
            "Invented candidate receipt, original invocation, review and source proof do not match exactly.");
        Require(Absolute(originalInvocation.ToolsRoot) == toolsRoot,
            "Generated candidate tool root differs.");
        var originalSource = originalInvocation.Configuration.Roots.Single(r => r.Id == result.Source.RootId && r.Role == "source");
        var originalStage = originalInvocation.Configuration.Roots.Single(r => r.Id == result.TargetRootId && r.Role == "staging");
        var original = Path.Combine(originalSource.Path, result.Source.RelativePath);
        var final = Path.Combine(originalStage.Path, result.RelativePath);
        Require(File.Exists(original) && File.Exists(final) && Hash(original) == result.Source.Sha256 && Hash(final) == result.Sha256,
            "Invented source or verified candidate is absent or changed.");

        // Snapshot the *entire generated fixture* before creating the diagnostic
        // subdirectories. This includes the prior journal, candidate, invocations,
        // evidence and all source files. No existing file may be modified.
        var originalFiles = Directory.GetFiles(home, "*", SearchOption.AllDirectories).ToDictionary(p => p, Hash, StringComparer.Ordinal);
        var originalDirectories = Directory.GetDirectories(home, "*", SearchOption.AllDirectories).ToHashSet(StringComparer.Ordinal);
        string stage = Path.Combine(home, "readonly-diagnostic-stage");
        string state = Path.Combine(home, "readonly-diagnostic-state");
        string invocations = Path.Combine(home, "readonly-diagnostic-invocations");
        Require(new[] { stage, state, invocations }.All(p => !Directory.Exists(p) && !File.Exists(p)),
            "Fresh isolated diagnostic roots required.");
        Directory.CreateDirectory(stage); Directory.CreateDirectory(state); Directory.CreateDirectory(invocations);
        using var stageScope = new Scope(stage);
        const string partialName = "invented-retained-diagnostic.mkv.partial";
        string partial = Path.Combine(stage, partialName);
        File.Copy(final, partial, overwrite: false);
        WorkerSource candidate;
        // Direct, public scoped read + exact single-link Windows observation.
        // No worker lease, inspection journal or fake reused candidate identity.
        using (var candidateRead = stageScope.Read(partialName))
        {
            var before = WindowsPublication.Observe(candidateRead, requireSingleLink: true);
            var sha = Convert.ToHexStringLower(SHA256.HashData(candidateRead));
            Require(WindowsPublication.Observe(candidateRead, requireSingleLink: true) == before,
                "Invented retained diagnostic copy changed while inspecting.");
            Require(before.Identity != result.Output.Identity && before.Identity != result.Source.Observation.Identity &&
                before.Bytes == result.Output.Bytes && sha == result.Sha256,
                "Invented diagnostic copy must have its own identity and exact identical candidate bytes.");
            candidate = new("diagnostic-stage", partialName, before, sha);
        }
        var configuration = new WindowsWorkerConfiguration(state,
            [originalSource, new("diagnostic-stage", stage, "staging")]);
        var review = new HevcReviewedPpsDiagnosticReview(Algorithm, command.SourceReview, command.SourceProofSha256, candidate);
        var invocation = new HevcMismatchDiagnosticHarness.Invocation(configuration, review, result.SourceProof, toolsRoot);
        string exactPath = Path.Combine(invocations, "approved-exact.json");
        Write(exactPath, ExecutionContract.Serialize(invocation));

        // Synthetic mismatch: change only the expected copied-packet hash within
        // a separately constructed and separately approved *invented* source
        // proof. The retained output and actual source remain bit-for-bit intact.
        var changedCopied = result.SourceProof.Core.CopiedPackets.ToArray();
        Require(changedCopied.Length > 0, "Invented copied packet evidence absent.");
        string altered = changedCopied[0].Sha256 == new string('0', 64) ? new string('1', 64) : new string('0', 64);
        changedCopied[0] = changedCopied[0] with { Sha256 = altered };
        var changedProof = result.SourceProof with { Core = result.SourceProof.Core with { CopiedPackets = changedCopied } };
        var changedReview = review with { SourceProofSha256 = Digest(changedProof) };
        var changedInvocation = invocation with { Review = changedReview, SourceProof = changedProof };
        string changedPath = Path.Combine(invocations, "approved-synthetic-copied-hash-mismatch.json");
        Write(changedPath, ExecutionContract.Serialize(changedInvocation));
        var allFiles = Directory.GetFiles(home, "*", SearchOption.AllDirectories).ToDictionary(p => p, Hash, StringComparer.Ordinal);
        var allDirectories = Directory.GetDirectories(home, "*", SearchOption.AllDirectories).ToHashSet(StringComparer.Ordinal);
        var checks = new List<string>();
        void Unchanged()
        {
            Require(originalFiles.All(p => File.Exists(p.Key) && Hash(p.Key) == p.Value) &&
                originalDirectories.All(Directory.Exists) &&
                Directory.GetFiles(home, "*", SearchOption.AllDirectories).Length == allFiles.Count &&
                allFiles.All(p => File.Exists(p.Key) && Hash(p.Key) == p.Value) &&
                Directory.GetDirectories(home, "*", SearchOption.AllDirectories).ToHashSet(StringComparer.Ordinal).SetEquals(allDirectories) &&
                !Directory.EnumerateFileSystemEntries(state).Any() &&
                Directory.GetFileSystemEntries(stage).SequenceEqual(new[] { partial }),
                "Digest-only/diagnostic operation changed an invented input, candidate, invocation, journal, state root or staging files.");
        }
        HevcReviewedPpsDiagnosticEvidence Evidence(string path, Approval approval, string[] expectedLabels)
        {
            using var doc = JsonDocument.Parse(HevcMismatchDiagnosticHarness.Run(path, approval.Invocation, approval.Review, approval.SourceProof),
                new JsonDocumentOptions { MaxDepth = 64 });
            var output = doc.RootElement;
            var evidence = output.GetProperty("diagnostic").Deserialize<HevcReviewedPpsDiagnosticEvidence>(ExecutionContract.Json)
                ?? throw new IOException("Missing diagnostic evidence.");
            var prior = result.OutputProof.Core;
            Require(output.GetProperty("sourceCommit").GetString() == QualificationProvenance.Commit &&
                output.GetProperty("tree").GetString() == QualificationProvenance.Tree &&
                output.GetProperty("invocationBytesSha256").GetString() == approval.Bytes &&
                output.GetProperty("invocationSha256").GetString() == approval.Invocation &&
                output.GetProperty("reviewSha256").GetString() == approval.Review &&
                output.GetProperty("sourceProofSha256").GetString() == approval.SourceProof &&
                output.GetProperty("diagnosticSha256").GetString() == Digest(evidence) &&
                !output.GetProperty("executable").GetBoolean() && !output.GetProperty("archiveEligible").GetBoolean() &&
                output.GetProperty("scope").GetString() == "read-only comparison; never candidate-ready, even with no mismatches" &&
                evidence.Algorithm == Algorithm && evidence.ReviewSha256 == approval.Review &&
                evidence.SourceProofSha256 == approval.SourceProof &&
                evidence.Source == result.Source && evidence.Candidate == candidate &&
                !evidence.FullDecodePerformed && !evidence.Executable && !evidence.ArchiveEligible &&
                evidence.Mismatches.SequenceEqual(expectedLabels),
                "Diagnostic evidence lost exact approvals/identities, admitted an unexpected mismatch or claimed complete verification.");
            Require(evidence.FfmpegSha256 == prior.FfmpegSha256 && evidence.FfprobeSha256 == prior.FfprobeSha256 &&
                evidence.ProbeSha256 == prior.ProbeSha256 && evidence.ChapterSha256 == prior.ChapterSha256 &&
                evidence.Container == prior.Container && evidence.Bitstream == prior.Bitstream &&
                evidence.VideoPackets == prior.VideoPackets && evidence.Frames == prior.Frames &&
                evidence.CopiedPackets.SequenceEqual(prior.CopiedPackets),
                "Read-only diagnostic raw evidence differs from the previously verified identical candidate bytes.");
            Unchanged();
            return evidence;
        }
        void Refused(string path, Approval approval, string label)
        {
            try { _ = HevcMismatchDiagnosticHarness.Run(path, approval.Invocation, approval.Review, approval.SourceProof); }
            catch (IOException error)
            {
                Require(error.Message.Contains("independently supplied diagnostic invocation, review and source proof", StringComparison.Ordinal),
                    label + " refused for unexpected reason: " + error.Message);
                Unchanged(); checks.Add(label); return;
            }
            throw new IOException("Expected diagnostic approval refusal not observed: " + label);
        }

        var approved = Preview(exactPath, invocation);
        Require(approved == Preview(exactPath, invocation), "Exact diagnostic preview was not deterministic.");
        var changedApproval = Preview(changedPath, changedInvocation);
        Require(approved.Invocation != changedApproval.Invocation && approved.Review != changedApproval.Review &&
            approved.SourceProof != changedApproval.SourceProof && approved.Bytes != changedApproval.Bytes,
            "Changed synthetic copied-packet proof did not require fresh independent approvals.");
        Unchanged();
        checks.Add("digest-only preview exact and deterministic; separately generated copied-hash mutation binds new invocation/review/source proof approvals; no changes");
        Refused(changedPath, changedApproval with { Invocation = approved.Invocation }, "old invocation approval refused");
        Refused(changedPath, changedApproval with { Review = approved.Review }, "old review approval refused");
        Refused(changedPath, changedApproval with { SourceProof = approved.SourceProof }, "old source proof approval refused");
        var exact = Evidence(exactPath, approved, []);
        checks.Add("actual read-only diagnostic of previously verified invented candidate: zero mismatch labels, independent raw evidence exactly equal, no full decode, executable/archive or candidate-ready receipt");
        var changed = Evidence(changedPath, changedApproval, ["copiedPackets[0].sha256"]);
        checks.Add("separately approved synthetic copied-packet hash mismatch: exactly copiedPackets[0].sha256, actual raw evidence unchanged, no full decode/eligibility");
        Unchanged();
        string outputPath = Path.Combine(home, "readonly-hevc-diagnostic-" + profile + "-evidence.json");
        Write(outputPath, ExecutionContract.Serialize(new { passed = true, syntheticOnly = true, profile,
            sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
            previouslyVerifiedCandidateEvidence = candidateEvidence, exact, changed,
            checks, fullDecodePerformed = false, executable = false, archiveEligible = false, production = false }));
        Console.WriteLine("PASS invented HEVC read-only diagnostic " + profile + ": " + outputPath);
        return outputPath;
    }
}
