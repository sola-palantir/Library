using System.Security.Cryptography;
using System.Text.Json;
using Library.Execution;

namespace Library.Companion;

// Offline candidate-only worker. Trusted local callers must approve the exact
// full-title command. No worker transport, catalog, API, UI or archive consumer.
public sealed class WindowsReviewedPpsCandidateWorker
{
    readonly WindowsWorkerConfiguration configuration;
    readonly string toolsRoot;
    readonly HashSet<string> approvals;
    readonly IProgress<Rf20Progress>? progress;
    readonly Action<string>? checkpoint;
    readonly WindowsAvcUnspecifiedSourceInspector sourceInspector;
    readonly WindowsHevcUnspecifiedOutputInspector outputInspector;

    public WindowsReviewedPpsCandidateWorker(WindowsWorkerConfiguration configuration, string toolsRoot,
        IEnumerable<string> locallyApprovedCommandSha256, IProgress<Rf20Progress>? progress = null,
        Action<string>? checkpoint = null)
    {
        this.configuration = configuration with { Roots = configuration.Roots.ToArray() };
        if (!Path.IsPathFullyQualified(toolsRoot)) throw new ArgumentException("Explicit pinned tool root required.");
        this.toolsRoot = Path.GetFullPath(toolsRoot);
        sourceInspector = new(this.configuration, this.toolsRoot);
        outputInspector = new(this.configuration, this.toolsRoot);
        approvals = locallyApprovedCommandSha256.ToHashSet(StringComparer.Ordinal);
        if (approvals.Count is < 1 or > 32) throw new ArgumentException("Explicit bounded locally approved command list required.");
        foreach (var hash in approvals) ExecutionContract.Hash(hash);
        this.progress = progress; this.checkpoint = checkpoint;
    }

    WorkerRoot Root(string id) => configuration.Roots.SingleOrDefault(r => r.Id == id) ?? throw new ArgumentException("Unknown worker-owned root.");
    static async Task<string> Hash(FileStream file, CancellationToken ct)
    {
        file.Position = 0;
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
        file.Position = 0; return hash;
    }
    public Task<ReviewedPpsCandidateResult> ExecuteAsync(ReviewedPpsCandidateCommand command, CancellationToken ct) => Run(command, false, ct);
    public Task<ReviewedPpsCandidateResult> ReconcileAsync(ReviewedPpsCandidateCommand command, CancellationToken ct) => Run(command, true, ct);

    async Task<ReviewedPpsCandidateResult> Run(ReviewedPpsCandidateCommand input, bool reconcileOnly, CancellationToken cancellation)
    {
        var command = JsonSerializer.Deserialize<ReviewedPpsCandidateCommand>(ExecutionContract.Serialize(input), ExecutionContract.Json)!;
        ReviewedPpsCandidatePolicy.Validate(command, approvals);
        WindowsMediaWorker.ValidateRoots(configuration);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromHours(12)); var ct = timeout.Token;
        ct.ThrowIfCancellationRequested();
        var review = command.SourceReview.Review;
        var digest = ReviewedPpsCandidatePolicy.Digest(command);
        var sourceRoot = Root(review.Source.RootId); var targetRoot = Root(command.TargetRootId);
        if (sourceRoot.Role is not ("source" or "library") || targetRoot.Role != "staging")
            throw new ArgumentException("Candidate must read a source/library root and target isolated staging.");
        NativeCandidatePathBudget.ValidateWorkerPaths(configuration.StateRoot,targetRoot.Path);
        NativeCandidatePathBudget.ValidateInputs(sourceRoot.Path,review.Source.RelativePath,toolsRoot);
        using var state = new Scope(configuration.StateRoot);
        using var lease = WindowsPublication.Open(state, "media-worker.lock", File.Exists(state.Resolve("media-worker.lock")));
        using var source = new Scope(sourceRoot.Path); using var target = new Scope(targetRoot.Path);
        using var original = source.Read(review.Source.RelativePath);
        var max = review.Source.Observation.Bytes;
        var currentPhase = "initializing";
        long? totalFrames = null;
        EncoderTelemetry? encoder = null;
        long candidateBytes = 0;
        var progressGate = new object();
        void Report(string phase, long? bytes = null, EncoderTelemetry? telemetry = null)
        {
            lock (progressGate)
            {
                currentPhase = phase;
                if (bytes != null) candidateBytes = bytes.Value;
                if (telemetry != null) encoder = telemetry;
                if (phase != "encoding") encoder = null;
                var milestones = phase switch
                {
                    "hashing-source" => 0, "preflight-inventory" => 1, "preflight-frames" => 2, "preflight-packets" => 3,
                    "encoding" => 4, "verify-inventory" => 5, "verify-frames" => 6, "verify-packets" or "verify-dts-packets" or "verify-dts-frames" => 7,
                    "verify-decode" => 8, "verify-hashes" => 9, "reconciling" or "publishing" => 10,
                    "candidate-ready" => 11, _ => 0
                };
                var frames = encoder is { } e && totalFrames is { } count && e.Frames <= count ? e.Frames : (long?)null;
                var fps = frames != null ? encoder?.FramesPerSecond : null;
                var eta = frames != null && totalFrames != null && fps is > 0 ? (totalFrames.Value - frames.Value) / fps.Value : (double?)null;
                if (eta is { } seconds && !double.IsFinite(seconds)) eta = null;
                progress?.Report(new(phase, candidateBytes, max, milestones, 11, frames, phase == "encoding" ? totalFrames : null, fps, eta));
            }
        }
        Report("hashing-source");
        async Task CheckOriginal()
        {
            if (WindowsPublication.Observe(original) != review.Source.Observation || await Hash(original, ct) != review.Source.Sha256 ||
                WindowsPublication.Observe(original) != review.Source.Observation)
                throw new IOException("Pinned source differs from approved exact identity/hash.");
        }
        await CheckOriginal();
        var journal = new WorkerJournal(state);
        var id = ReviewedPpsCandidatePolicy.JournalPrefix + command.JobId;
        var intentName = id + ".candidate-intent.json";
        var validatedName = id + ".candidate-validated.json";
        var completedName = id + ".candidate-completed.json";
        var intent = journal.Read<ReviewedPpsCandidateCommand>(intentName);
        if (intent != null && ReviewedPpsCandidatePolicy.Digest(intent) != digest)
            throw new IOException("Candidate ID belongs to another immutable command.");
        ReviewedPpsCandidatePolicy.CheckReservations(state, journal, command);
        var finalName = ReviewedPpsCandidatePolicy.Destination(command); var partialName = finalName + ".partial";
        var finalExists = File.Exists(target.Resolve(finalName)); var partialExists = File.Exists(target.Resolve(partialName));
        var validated = journal.Read<ReviewedPpsCandidateResult>(validatedName);
        var completed = journal.Read<ReviewedPpsCandidateResult>(completedName);
        if (validated != null || completed != null)
        {
            if (intent == null || validated == null || completed != null &&
                ExecutionContract.Serialize(validated) != ExecutionContract.Serialize(completed))
                throw new IOException("Inconsistent candidate journal; retained files require review.");
            ReviewedPpsCandidatePolicy.Match(command, validated);
            if (finalExists == partialExists || completed != null && !finalExists)
                throw new IOException("Candidate output missing or ambiguous.");
            Report("reconciling", validated.Output.Bytes);
            using (var retained = WindowsPublication.Open(target, finalExists ? finalName : partialName, true))
            {
                if (WindowsPublication.Observe(retained, true) != validated.Output || await Hash(retained, ct) != validated.Sha256 ||
                    WindowsPublication.Observe(retained, true) != validated.Output)
                    throw new IOException("Retained candidate differs from its fully verified checkpoint.");
                await CheckOriginal();
                ct.ThrowIfCancellationRequested();
                if (!finalExists) WindowsPublication.Publish(target, retained, finalName);
                checkpoint?.Invoke("published");
            }
            using (var retained = WindowsPublication.Open(target, finalName, true))
                if (WindowsPublication.Observe(retained, true) != validated.Output || await Hash(retained, ct) != validated.Sha256)
                    throw new IOException("Reopened candidate differs from its validated checkpoint.");
            ct.ThrowIfCancellationRequested();
            if (completed == null) journal.Write(completedName, validated);
            Report("candidate-ready", validated.Output.Bytes);
            return validated;
        }
        if (reconcileOnly || intent != null || finalExists || partialExists)
            throw new IOException("Unvalidated or interrupted candidate retained; no automatic retry, delete or overwrite.");
        if (new DriveInfo(Path.GetPathRoot(target.Root)!).AvailableFreeSpace < max + Rf20CandidatePolicy.ReserveBytes)
            throw new IOException("Candidate staging requires source-size capacity plus 50 GiB free-space reserve.");

        // Pin tool binaries for the entire fresh proof, encode, output proof and publication.
        using var tools = new Scope(toolsRoot);
        using var ffmpeg = tools.Read("bin/ffmpeg.exe"); using var ffprobe = tools.Read("bin/ffprobe.exe");
        if (await Hash(ffmpeg, ct) != NativeMediaProcessor.FfmpegSha256 || await Hash(ffprobe, ct) != NativeMediaProcessor.FfprobeSha256)
            throw new IOException("Only the pinned qualified tool binaries are accepted.");
        // This derived source-review approval is effective only because exact
        // caller command approval has already bound every source/review/proof field.
        var reviewApprovals = new HashSet<string>(StringComparer.Ordinal) { AvcUnspecifiedProofPolicy.Digest(command.SourceReview) };
        var proof = await sourceInspector.InspectReviewedPpsPinnedAsync(command.SourceReview, reviewApprovals,
            source, original, tools, ffmpeg, ffprobe, ct, phase => Report(phase));
        ReviewedPpsCandidatePolicy.MatchSource(command, proof);
        // Independently repeat bounded inventory on the same pinned source,
        // refusing unsupported chroma location before creating a reservation.
        using (var inventory = new MemoryStream())
        {
            var probe = await NativeProcess.RunFullTitle(tools.Resolve("bin/ffprobe.exe"),
                ["-v", "error", "-max_alloc", "67108864", "-threads", "2", "-protocol_whitelist", "fd",
                    "-format_whitelist", "matroska,webm", "-show_format", "-show_streams", "-show_chapters",
                    "-show_data_hash", "sha256", "-of", "json", "fd:"], original, inventory, 4 << 20, ct);
            if (probe.ExitCode != 0 || !string.IsNullOrWhiteSpace(probe.Stderr))
                throw new IOException(WindowsRf20CandidateWorker.NativeFailure("candidate-source-inventory", probe));
            using var parsed = JsonDocument.Parse(inventory.ToArray(), new JsonDocumentOptions { MaxDepth = 64 });
            ReviewedPpsCandidatePolicy.CheckSourceInventory(proof, parsed.RootElement);
        }
        totalFrames = proof.Core.Frames.Count;
        var encodeArgs = ReviewedPpsCandidatePolicy.Arguments(command, proof);
        ct.ThrowIfCancellationRequested();
        journal.Write(intentName, command); checkpoint?.Invoke("reserved");
        ct.ThrowIfCancellationRequested();
        using (var output = WindowsPublication.Open(target, partialName))
        {
            Report("encoding");
            var run = await NativeProcess.RunFullTitle(tools.Resolve("bin/ffmpeg.exe"),
                ["-progress", "pipe:2", "-stats_period", "1", "-nostats", .. encodeArgs], original, Stream.Null, max, ct, output,
                bytes =>
                {
                    if (new DriveInfo(Path.GetPathRoot(target.Root)!).AvailableFreeSpace < Rf20CandidatePolicy.ReserveBytes)
                        throw new IOException("Candidate free-space reserve exhausted.");
                    Report("encoding", bytes);
                }, telemetry => Report("encoding", telemetry: telemetry));
            if (run.ExitCode != 0 || !string.IsNullOrWhiteSpace(run.Stderr))
                throw new IOException(WindowsRf20CandidateWorker.NativeFailure(currentPhase, run));
            output.Flush(true); output.Position = 0;
            var observation = WindowsPublication.Observe(output, true);
            if (observation.Bytes <= 0 || observation.Bytes > max || run.OutputBytes != observation.Bytes)
                throw new IOException("Candidate size/byte accounting exceeds approved bound.");
            var hash = await Hash(output, ct);
            if (WindowsPublication.Observe(output, true) != observation)
                throw new IOException("Candidate changed before independent output proof.");
            var candidate = new WorkerSource(command.TargetRootId, partialName, observation, hash);
            Report("verify-inventory", observation.Bytes);
            // Critical: verification consumes the SAME exclusive, worker-owned
            // output handle; it cannot reopen by path or release our reservation.
            var outputProof = await outputInspector.VerifyReviewedPpsPinnedAsync(command.SourceReview, proof,
                command.SourceProofSha256, candidate, source, original, target, output, tools, ffmpeg, ffprobe, ct, phase => Report(phase), command.DtsDurationPolicy);
            await CheckOriginal();
            if (WindowsPublication.Observe(output, true) != observation || await Hash(output, ct) != hash ||
                WindowsPublication.Observe(output, true) != observation)
                throw new IOException("Candidate changed during independent output evidence.");
            var result = new ReviewedPpsCandidateResult(digest, command.Profile, review.Source, command.TargetRootId,
                finalName, observation, hash, proof, outputProof, run.PeakCommittedBytes);
            ReviewedPpsCandidatePolicy.Match(command, result);
            ct.ThrowIfCancellationRequested();
            journal.Write(validatedName, result); checkpoint?.Invoke("validated");
            Report("publishing", observation.Bytes);
            ct.ThrowIfCancellationRequested();
            WindowsPublication.Publish(target, output, finalName); checkpoint?.Invoke("published");
        }
        var expected = journal.Read<ReviewedPpsCandidateResult>(validatedName) ??
            throw new IOException("Validated candidate journal disappeared.");
        ReviewedPpsCandidatePolicy.Match(command, expected);
        using (var published = WindowsPublication.Open(target, finalName, true))
            if (WindowsPublication.Observe(published, true) != expected.Output || await Hash(published, ct) != expected.Sha256)
                throw new IOException("Published candidate differs from checkpoint.");
        ct.ThrowIfCancellationRequested();
        journal.Write(completedName, expected);
        Report("candidate-ready", expected.Output.Bytes);
        return expected;
    }
}
