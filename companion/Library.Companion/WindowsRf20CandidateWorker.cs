using System.Security.Cryptography;
using System.Text.Json;
using Library.Execution;

namespace Library.Companion;

// A local, explicitly approved candidate producer. Not IMediaExecutor: no API
// or catalog result consumer accepts its distinct receipt type. A separate
// application/transport/production activation review is still required.
public sealed class WindowsRf20CandidateWorker
{
    readonly WindowsWorkerConfiguration configuration;
    readonly string toolsRoot;
    readonly HashSet<string> approvals;
    readonly IProgress<Rf20Progress>? progress;
    readonly Action<string>? checkpoint;
    public WindowsRf20CandidateWorker(WindowsWorkerConfiguration configuration, string toolsRoot,
        IEnumerable<string> locallyApprovedCommandSha256, IProgress<Rf20Progress>? progress = null,
        Action<string>? checkpoint = null)
    {
        this.configuration = configuration with { Roots = configuration.Roots.ToArray() };
        this.toolsRoot = toolsRoot;
        this.approvals = locallyApprovedCommandSha256.ToHashSet(StringComparer.Ordinal);
        if (approvals.Count is < 1 or > 32) throw new ArgumentException("Explicit bounded locally approved command list required.");
        foreach (var hash in approvals) ExecutionContract.Hash(hash);
        this.progress = progress; this.checkpoint = checkpoint;
    }
    WorkerRoot Root(string id) => configuration.Roots.SingleOrDefault(r => r.Id == id) ?? throw new ArgumentException("Unknown worker-owned root.");
    static async Task<string> Hash(FileStream file, CancellationToken ct)
    {
        file.Position = 0;
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
        file.Position = 0;
        return hash;
    }
    // The process runner already bounds stderr to 64 KiB. Return a short
    // sanitized diagnostic to the local operator, never the command/path list.
    internal static string NativeFailure(string phase, NativeProcessEvidence run)
    {
        var detail = new string(run.Stderr.Where(c => !char.IsControl(c) || c is '\n' or '\t').Take(1024).ToArray()).Trim();
        return $"Native tool failed during {phase} (exit {unchecked((int)run.ExitCode)}); candidate retained and ineligible." +
            (detail.Length == 0 ? "" : " " + detail);
    }

    public Task<Rf20CandidateResult> ExecuteAsync(Rf20CandidateCommand command, CancellationToken ct) => Run(command, false, ct);
    public Task<Rf20CandidateResult> ReconcileAsync(Rf20CandidateCommand command, CancellationToken ct) => Run(command, true, ct);

    async Task<Rf20CandidateResult> Run(Rf20CandidateCommand input, bool reconcileOnly, CancellationToken cancellation)
    {
        var command = JsonSerializer.Deserialize<Rf20CandidateCommand>(ExecutionContract.Serialize(input), ExecutionContract.Json)!;
        Rf20CandidatePolicy.Validate(command, approvals);
        WindowsMediaWorker.ValidateRoots(configuration);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromHours(12)); var ct = timeout.Token;
        ct.ThrowIfCancellationRequested();
        var review = command.ReviewedSource; var digest = Rf20CandidatePolicy.Digest(command);
        var sourceRoot = Root(review.Source.RootId); var targetRoot = Root(review.TargetRootId);
        if (sourceRoot.Role is not ("source" or "library") || targetRoot.Role != "staging")
            throw new ArgumentException("Candidate must read a source/library root and target isolated staging.");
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
                    "encoding" => 4, "verify-inventory" => 5, "verify-frames" => 6, "verify-packets" => 7,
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
            if (WindowsPublication.Observe(original) != review.Source.Observation || await Hash(original, ct) != review.Source.Sha256)
                throw new IOException("Pinned source differs from the approved identity/hash.");
        }
        await CheckOriginal();
        var journal = new WorkerJournal(state);
        var id = "rf20-" + review.JobId;
        var intentName = id + ".candidate-intent.json";
        var validatedName = id + ".candidate-validated.json";
        var completedName = id + ".candidate-completed.json";
        var intent = journal.Read<Rf20CandidateCommand>(intentName);
        if (intent != null && Rf20CandidatePolicy.Digest(intent) != digest)
            throw new IOException("Candidate ID belongs to another immutable command.");
        foreach (var name in Directory.EnumerateFiles(state.Root, "rf20-*.candidate-intent.json").Select(Path.GetFileName))
        {
            var other = journal.Read<Rf20CandidateCommand>(name!) ?? throw new IOException("Invalid candidate reservation.");
            ExecutionContract.Validate(other.ReviewedSource);
            if (name != "rf20-" + other.ReviewedSource.JobId + ".candidate-intent.json")
                throw new IOException("Reservation filename differs from candidate command.");
            if (other.ReviewedSource.JobId != review.JobId &&
                (other.ReviewedSource.Plan.SourceAssetId == review.Plan.SourceAssetId || other.ReviewedSource.Source.Observation.Identity == review.Source.Observation.Identity))
                throw new IOException("Another candidate already reserves this source.");
        }
        // Both offline full-title worker types use the same media-worker lease
        // and durable source/job reservation envelope. Existing strict encode
        // profile, source/color gate and output verification are unchanged.
        ReviewedPpsCandidatePolicy.CheckReviewedReservations(state, journal, review.Plan.SourceAssetId,
            review.Plan.Request.SourceCopyId, review.Source.Observation.Identity, review.JobId, sameWorker: false);
        var finalName = Rf20CandidatePolicy.Destination(command); var partialName = finalName + ".partial";
        var finalExists = File.Exists(target.Resolve(finalName)); var partialExists = File.Exists(target.Resolve(partialName));
        var validated = journal.Read<Rf20CandidateResult>(validatedName);
        var completed = journal.Read<Rf20CandidateResult>(completedName);
        if (validated != null || completed != null)
        {
            if (intent == null || validated == null || completed != null && ExecutionContract.Serialize(validated) != ExecutionContract.Serialize(completed))
                throw new IOException("Inconsistent candidate journal; retained files require review.");
            Rf20CandidatePolicy.Match(command, validated);
            if (finalExists == partialExists || completed != null && !finalExists)
                throw new IOException("Candidate output missing or ambiguous.");
            Report("reconciling", validated.Output.Bytes);
            using (var retained = WindowsPublication.Open(target, finalExists ? finalName : partialName, true))
            {
                if (WindowsPublication.Observe(retained, true) != validated.Output || await Hash(retained, ct) != validated.Sha256)
                    throw new IOException("Retained candidate differs from its validated checkpoint.");
                ct.ThrowIfCancellationRequested();
                if (!finalExists) WindowsPublication.Publish(target, retained, finalName);
                checkpoint?.Invoke("published");
            }
            using (var retained = WindowsPublication.Open(target, finalName, true))
                if (WindowsPublication.Observe(retained, true) != validated.Output || await Hash(retained, ct) != validated.Sha256)
                    throw new IOException("Reopened candidate differs from its validated checkpoint.");
            if (completed == null) journal.Write(completedName, validated);
            Report("candidate-ready", validated.Output.Bytes);
            return validated;
        }
        if (reconcileOnly || intent != null || finalExists || partialExists)
            throw new IOException("Unvalidated or interrupted candidate retained; no automatic retry, delete or overwrite.");
        if (new DriveInfo(Path.GetPathRoot(target.Root)!).AvailableFreeSpace < max + Rf20CandidatePolicy.ReserveBytes)
            throw new IOException("Candidate staging requires source-size capacity plus 50 GiB free-space reserve.");

        using var tools = new Scope(toolsRoot);
        using var ffmpeg = tools.Read("bin/ffmpeg.exe"); using var ffprobe = tools.Read("bin/ffprobe.exe");
        if (await Hash(ffmpeg, ct) != NativeMediaProcessor.FfmpegSha256 || await Hash(ffprobe, ct) != NativeMediaProcessor.FfprobeSha256)
            throw new IOException("Only the pinned qualified tool binaries are accepted.");
        long peak = 0;
        async Task Tool(bool probe, string[] args, FileStream file, Stream output, long bound, FileStream? partial = null)
        {
            var run = await NativeProcess.RunFullTitle(tools.Resolve(probe ? "bin/ffprobe.exe" : "bin/ffmpeg.exe"),
                args, file, output, bound, ct, partial, partial == null ? null : bytes =>
                {
                    if (new DriveInfo(Path.GetPathRoot(target.Root)!).AvailableFreeSpace < Rf20CandidatePolicy.ReserveBytes)
                        throw new IOException("Candidate free-space reserve exhausted.");
                    Report("encoding", bytes);
                }, partial == null ? null : telemetry => Report("encoding", telemetry: telemetry));
            peak = Math.Max(peak, run.PeakCommittedBytes);
            if (run.ExitCode != 0 || !string.IsNullOrWhiteSpace(run.Stderr))
                throw new IOException(NativeFailure(currentPhase, run));
        }
        string[] ProbeArgs(string[] args) => new[] { "-v", "error", "-max_alloc", "67108864", "-threads", "2",
            "-protocol_whitelist", "fd", "-format_whitelist", "matroska,webm" }.Concat(args).ToArray();
        async Task<JsonElement> Inspect(FileStream file)
        {
            using var sink = new MemoryStream();
            await Tool(true, ProbeArgs(["-show_streams", "-show_format", "-show_chapters", "-show_data_hash", "sha256", "-of", "json", "fd:"]), file, sink, 4 << 20);
            using var doc = JsonDocument.Parse(sink.ToArray(), new JsonDocumentOptions { MaxDepth = 64 });
            return doc.RootElement.Clone();
        }
        async Task<Rf20StreamProof[]> Evidence(FileStream file, JsonElement probe, bool staged, bool frames)
        {
            var video = probe.GetProperty("streams").EnumerateArray().Single(s => DerivedMedia.Text(s, "codec_type") == "video");
            using var sink = new Rf20EvidenceSink(review.Plan.Streams, staged, frames, video,
                probe.GetProperty("streams").EnumerateArray().Select(s => s.GetProperty("index").GetInt32()));
            await Tool(true, ProbeArgs(Rf20EvidenceSink.Arguments(frames)), file, sink, Rf20CandidatePolicy.EvidenceBytes);
            return sink.Complete();
        }

        Report("preflight-inventory");
        var before = await Inspect(original);
        Rf20CandidatePolicy.CheckSource(command, before);
        // Full source scan BEFORE encoding: no absent or changing range/format
        // assumptions from the opening header; all decoded frame metadata checked.
        Report("preflight-frames");
        var sourceFrames = (await Evidence(original, before, false, true)).Single();
        totalFrames = sourceFrames.Count;
        Report("preflight-packets");
        var sourcePackets = await Evidence(original, before, false, false);
        ct.ThrowIfCancellationRequested();
        journal.Write(intentName, command); checkpoint?.Invoke("reserved");
        using (var output = WindowsPublication.Open(target, partialName))
        {
            Report("encoding");
            await Tool(false, ["-progress", "pipe:2", "-stats_period", "1", "-nostats", .. Rf20CandidatePolicy.Arguments(command)], original, Stream.Null, max, output);
            output.Flush(true); output.Position = 0;
            var size = WindowsPublication.Observe(output, true).Bytes;
            if (size <= 0 || size > max) throw new IOException("Candidate size exceeds approved bound.");
            Report("verify-inventory", size);
            var after = await Inspect(output);
            Rf20CandidatePolicy.CheckOutput(command, before, after);
            Report("verify-frames", size);
            if ((await Evidence(output, after, true, true)).Single() != sourceFrames)
                throw new IOException("Full-title frame count, timing or format/color evidence changed.");
            Report("verify-packets", size);
            if (!(await Evidence(output, after, true, false)).SequenceEqual(sourcePackets))
                throw new IOException("Full-title copied packet count, payload or timing changed.");
            Report("verify-decode", size);
            await Tool(false, ["-nostdin", "-v", "error", "-xerror", "-max_alloc", "67108864", "-threads", "2",
                "-protocol_whitelist", "fd", "-format_whitelist", "matroska,webm", "-i", "fd:", "-map", "0:v",
                "-map", "0:a", "-threads", "2", "-f", "null", "-"], output, Stream.Null, 65536);
            Report("verify-hashes", size);
            await CheckOriginal();
            var observation = WindowsPublication.Observe(output, true);
            var outputHash = await Hash(output, ct);
            if (WindowsPublication.Observe(output, true) != observation) throw new IOException("Candidate changed during hash verification.");
            var result = new Rf20CandidateResult(digest, review.Source, review.TargetRootId, finalName, observation, outputHash,
                sourceFrames, sourcePackets, NativeMediaProcessor.FfmpegSha256, NativeMediaProcessor.FfprobeSha256, peak);
            Rf20CandidatePolicy.Match(command, result);
            ct.ThrowIfCancellationRequested();
            journal.Write(validatedName, result); checkpoint?.Invoke("validated");
            Report("publishing", size);
            ct.ThrowIfCancellationRequested();
            WindowsPublication.Publish(target, output, finalName); checkpoint?.Invoke("published");
        }
        var expected = journal.Read<Rf20CandidateResult>(validatedName)!;
        Rf20CandidatePolicy.Match(command, expected);
        using (var published = WindowsPublication.Open(target, finalName, true))
            if (WindowsPublication.Observe(published, true) != expected.Output || await Hash(published, ct) != expected.Sha256)
                throw new IOException("Published candidate differs from checkpoint.");
        ct.ThrowIfCancellationRequested();
        journal.Write(completedName, expected);
        Report("candidate-ready", expected.Output.Bytes);
        return expected;
    }
}
