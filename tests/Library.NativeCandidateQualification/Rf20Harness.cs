using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Companion;
using Library.Execution;

public static class Rf20Harness
{
    private const string PrHead = QualificationProvenance.Commit;
    private const string SourceTree = QualificationProvenance.Tree;
    private const string Profile = "protected-full-title-1080-rf20-slow-v1";
    private const string GpuProfile = "protected-full-title-1080-nvenc-p7-hq-cq24-v1";
    private static readonly UTF8Encoding Utf8 = new(false);
    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
    private static void Require(bool passed, string message)
    {
        if (!passed) throw new IOException(message);
    }
    private static void WriteNew(string path, string text)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(Utf8.GetBytes(text)); file.Flush(true);
    }
    private static void Log(string text) => Console.WriteLine($"{DateTimeOffset.UtcNow:O} {text}");
    private static async Task Refused<T>(Func<Task> action, string label) where T : Exception
    {
        try { await action(); } catch (T) { Log("PASS " + label); return; }
        throw new IOException("Expected refusal not observed: " + label);
    }
    private sealed class Progress : IProgress<Rf20Progress>
    {
        readonly object gate = new();
        readonly Action<Rf20Progress>? callback;
        readonly List<Rf20Progress> values = [];
        string? before;
        bool overflow;
        public Progress(Action<Rf20Progress>? callback = null) => this.callback = callback;
        public void Report(Rf20Progress value)
        {
            lock (gate)
            {
                if (values.Count < 8192) values.Add(value); else overflow = true;
                if (before != value.Phase) { Log($"{value.Phase}; bytes={value.CandidateBytes}/{value.MaximumBytes}"); before = value.Phase; }
                callback?.Invoke(value);
            }
        }
        public Rf20Progress[] Snapshot() { lock (gate) return values.ToArray(); }
        public bool Overflowed { get { lock (gate) return overflow; } }
    }

    private static async Task Generate(string source, string tools, int durationSeconds, CancellationToken cancel)
    {
        using var toolScope = new Scope(tools);
        using var ffmpegPin = toolScope.Read("bin/ffmpeg.exe");
        using var ffprobePin = toolScope.Read("bin/ffprobe.exe");
        Require(Convert.ToHexStringLower(await SHA256.HashDataAsync(ffmpegPin, cancel)) == NativeMediaProcessor.FfmpegSha256,
            "FFmpeg hash differs from pinned project binary.");
        Require(Convert.ToHexStringLower(await SHA256.HashDataAsync(ffprobePin, cancel)) == NativeMediaProcessor.FfprobeSha256,
            "FFprobe hash differs from pinned project binary.");
        var srt = Path.Combine(source, "test.srt");
        var chapters = Path.Combine(source, "chapter.ffmeta");
        var fixture = Path.Combine(source, "invented.mkv");
        var half = durationSeconds / 2;
        var duration = durationSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var sourceCap = durationSeconds == 4 ? 67108864L : 134217728L;
        WriteNew(srt, $"1\n00:00:00,200 --> 00:00:01,200\nInvented one.\n\n2\n00:00:{half:00},200 --> 00:00:{half + 1:00},200\nInvented two.\n");
        WriteNew(chapters, $";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND={half * 1000}\ntitle=Invented one\n[CHAPTER]\nTIMEBASE=1/1000\nSTART={half * 1000}\nEND={durationSeconds * 1000}\ntitle=Invented two\n");
        string[] args = ["-nostdin", "-hide_banner", "-v", "error", "-xerror", "-f", "lavfi", "-i", $"testsrc2=size=1920x1080:rate=24:duration={duration}",
            "-f", "lavfi", "-i", $"anullsrc=channel_layout=stereo:sample_rate=48000:duration={duration}",
            "-f", "srt", "-i", srt, "-f", "ffmetadata", "-i", chapters,
            "-map", "0:v:0", "-map", "1:a:0", "-map", "1:a:0", "-map", "2:0", "-map_chapters", "3",
            "-t", duration, "-c:v", "libx264", "-preset", "ultrafast", "-crf", "12", "-threads:v", "1",
            // testsrc2 produces synthetic YUV samples. Stamp their known SDR tags on
            // the input frames and the encoded SPS, not merely the output codec context.
            "-vf", "setparams=field_mode=prog:range=limited:color_primaries=bt709:color_trc=bt709:colorspace=bt709",
            "-pix_fmt", "yuv420p", "-color_range", "tv", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
            "-x264-params", "threads=1:colorprim=bt709:transfer=bt709:colormatrix=bt709:fullrange=off",
            "-bsf:v", "h264_metadata=video_full_range_flag=0:colour_primaries=1:transfer_characteristics=1:matrix_coefficients=1",
            "-c:a", "pcm_s16le", "-c:s", "srt", "-metadata:s:a:0", "language=eng", "-metadata:s:a:1", "language=eng",
            "-metadata:s:s:0", "language=eng", "-disposition:a:0", "default", "-disposition:a:1", "comment", "-disposition:s:0", "forced",
            "-fs", sourceCap.ToString(System.Globalization.CultureInfo.InvariantCulture), "-n", fixture];
        var start = new ProcessStartInfo(toolScope.Resolve("bin/ffmpeg.exe")) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = source
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var p = Process.Start(start) ?? throw new IOException("Cannot start the pinned fixture generator.");
        try
        {
            if (!p.HasExited) p.PriorityClass = ProcessPriorityClass.BelowNormal;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel); deadline.CancelAfter(TimeSpan.FromSeconds(90));
            async Task<string> ReadLimited(StreamReader reader)
            {
                var output = new StringBuilder(); var buffer = new char[4096]; int n;
                while ((n = await reader.ReadAsync(buffer.AsMemory(), deadline.Token)) != 0)
                {
                    if (n > 65536 - output.Length) { if (!p.HasExited) p.Kill(true); throw new IOException("Fixture log limit exceeded."); }
                    output.Append(buffer, 0, n);
                }
                return output.ToString();
            }
            var stdout = ReadLimited(p.StandardOutput); var stderr = ReadLimited(p.StandardError);
            await p.WaitForExitAsync(deadline.Token); await Task.WhenAll(stdout, stderr);
            Require(p.ExitCode == 0 && string.IsNullOrWhiteSpace(stderr.Result), "Invented fixture generation failed: " + stderr.Result);
            var length = new FileInfo(fixture).Length;
            Require(length > 0 && length < sourceCap, "Fixture source exceeded invented-source byte limit.");
        }
        finally { if (!p.HasExited) { p.Kill(true); p.WaitForExit(5000); } }
    }

    private static object ValidateTelemetry(string label, Rf20Progress[] values, int expectedFrames, bool encoded, bool complete, bool requireLive)
    {
        Require(values.Length > 0, $"{label}: missing progress snapshots.");
        var priorMilestone = 0;
        long priorFrame = 0;
        var measured = 0;
        var positiveLive = 0;
        double? peakFps = null;
        var phases = new List<string>();
        foreach (var value in values)
        {
            if (phases.Count == 0 || phases[^1] != value.Phase) phases.Add(value.Phase);
            var milestone = value.Phase switch
            {
                "hashing-source" => 0, "preflight-inventory" => 1, "preflight-frames" => 2, "preflight-packets" => 3,
                "encoding" => 4, "verify-inventory" => 5, "verify-frames" => 6, "verify-packets" => 7,
                "verify-decode" => 8, "verify-hashes" => 9, "reconciling" or "publishing" => 10,
                "candidate-ready" => 11, _ => -1
            };
            Require(milestone >= priorMilestone && value.CompletedMilestones == milestone && value.TotalMilestones == 11,
                $"{label}: invalid phase/milestone sequence.");
            Require(value.CandidateBytes >= 0 && value.CandidateBytes <= value.MaximumBytes && value.MaximumBytes > 0,
                $"{label}: invalid candidate byte evidence.");
            priorMilestone = milestone;
            if (value.Phase != "encoding")
            {
                Require(value.FramesEncoded == null && value.TotalFrames == null && value.FramesPerSecond == null && value.EncodeEtaSeconds == null,
                    $"{label}: encoding-only metrics leaked outside encode phase.");
                continue;
            }
            Require(encoded && value.TotalFrames == expectedFrames, $"{label}: wrong preflight frame denominator.");
            if (value.FramesEncoded is not { } frames)
            {
                Require(value.FramesPerSecond == null && value.EncodeEtaSeconds == null, $"{label}: rate without measured frames.");
                continue;
            }
            Require(frames >= priorFrame && frames <= expectedFrames, $"{label}: frame count regressed or exceeded source.");
            priorFrame = frames;
            measured++;
            if (value.FramesPerSecond is not { } fps)
            {
                Require(value.EncodeEtaSeconds == null, $"{label}: ETA invented without a measured rate.");
                continue;
            }
            Require(double.IsFinite(fps) && fps > 0 && value.EncodeEtaSeconds is { } eta && double.IsFinite(eta) && eta >= 0 &&
                Math.Abs(eta - (expectedFrames - frames) / fps) < 0.000001,
                $"{label}: invalid measured FPS or encode-only ETA formula.");
            peakFps = Math.Max(peakFps ?? 0, fps);
            if (frames > 0 && frames < expectedFrames && value.EncodeEtaSeconds is > 0) positiveLive++;
        }
        Require(complete == (values[^1].Phase == "candidate-ready") &&
            (complete ? values.Count(v => v.Phase == "candidate-ready") == 1 : values.All(v => v.Phase != "candidate-ready")),
            $"{label}: 11/11 milestone appeared before journal-ready or terminal progress was missing.");
        if (encoded)
        {
            string[] expectedPhases = ["hashing-source", "preflight-inventory", "preflight-frames", "preflight-packets",
                "encoding", "verify-inventory", "verify-frames", "verify-packets", "verify-decode", "verify-hashes"];
            Require(phases.Take(expectedPhases.Length).SequenceEqual(expectedPhases) && measured > 0 && priorFrame == expectedFrames,
                $"{label}: encode/verification phase evidence or final measured frame missing.");
            if (requireLive) Require(positiveLive > 0, $"{label}: longer fixture did not produce a positive mid-encode FPS and ETA.");
        }
        else Require(measured == 0 && !phases.Contains("encoding"), $"{label}: recovery must not encode again.");
        return new { label, encoded, complete, expectedFrames, measured, finalEncodedFrames = encoded ? priorFrame : (long?)null,
            positiveLive, peakFps, phases, snapshots = values.Length, lastMilestone = values[^1].CompletedMilestones };
    }

    // Call from an isolated process in PowerShell 7/.NET >=10. No media input
    // parameter exists; the only media processed is the synthetic source above.
    public static string Run(string parent, string toolsRoot) => Run(parent, toolsRoot, 4);
    public static string Run(string parent, string toolsRoot, int durationSeconds) => RunAsync(parent, toolsRoot, durationSeconds).GetAwaiter().GetResult();
    private static async Task<string> RunAsync(string parent, string toolsRoot, int durationSeconds)
    {
        if (durationSeconds is not (4 or 20)) throw new ArgumentException("Only the 4-second or 20-second invented fixture is supported.");
        var expectedFrames = durationSeconds * 24;
        var requireLive = durationSeconds == 20;
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException("Windows x64 only.");
        parent = Path.GetFullPath(parent); toolsRoot = Path.GetFullPath(toolsRoot);
        using var parentScope = new Scope(parent); using var toolScope = new Scope(toolsRoot);
        Require(new DriveInfo(Path.GetPathRoot(parent)!).DriveFormat == "NTFS" &&
            new DriveInfo(Path.GetPathRoot(parent)!).AvailableFreeSpace >= 51L * 1024 * 1024 * 1024,
            "Need local NTFS and 51 GiB free in the isolated test parent.");
        Require(!parent.Equals(toolsRoot, StringComparison.OrdinalIgnoreCase) &&
            !parent.StartsWith(toolsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "Fixture parent must not be within the pinned tool folder.");
        var home = Path.Combine(parent, "rf20-cq24-paired-synthetic-" + Guid.NewGuid().ToString("N"));
        Require(!Directory.Exists(home) && !File.Exists(home), "Synthetic home collision.");
        Directory.CreateDirectory(home);
        using var homeScope = new Scope(home);
        var source = Directory.CreateDirectory(Path.Combine(home, "source")).FullName;
        var checks = new List<string>(); var progress = new Progress(); var gpuProgress = new Progress();
        var telemetryChecks = new List<object>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10)); var ct = timeout.Token;
        string? sourceHash = null;
        try
        {
            Log($"Begin isolated synthetic RF20 test ({durationSeconds}s/{expectedFrames} frames); qualification source tree {SourceTree}; home={home}");
            await Generate(source, toolsRoot, durationSeconds, ct);
            var fixture = Path.Combine(source, "invented.mkv"); sourceHash = Hash(fixture);
            WindowsWorkerConfiguration Config(string label)
            {
                var stage = Directory.CreateDirectory(Path.Combine(home, label + "-stage")).FullName;
                var state = Directory.CreateDirectory(Path.Combine(home, label + "-state")).FullName;
                return new(state, [new("source", source, "source"), new("stage", stage, "staging")]);
            }
            string Stage(WindowsWorkerConfiguration config) => config.Roots.Single(x => x.Id == "stage").Path;
            var mainConfig = Config("positive");
            var observed = await new WindowsMediaWorker(mainConfig).InspectAsync("source", "invented.mkv", ct);
            Require(observed.Sha256 == sourceHash, "Pinned observation hash differs.");
            JsonElement probe;
            using (var adapter = new NativeMediaProcessor(toolsRoot, [sourceHash]))
            using (var scope = new Scope(source))
            using (var pinned = scope.Read("invented.mkv"))
                probe = await adapter.InspectAsync(pinned, ct);
            var inventory = probe.GetProperty("streams").EnumerateArray().ToArray();
            Require(inventory.Length == 4, "Unexpected synthetic source inventory.");
            var video = inventory[0];
            foreach (var (field, value) in new[] { ("codec_name", "h264"), ("pix_fmt", "yuv420p"), ("field_order", "progressive"),
                ("color_range", "tv"), ("color_space", "bt709"), ("color_primaries", "bt709"), ("color_transfer", "bt709"), ("width", "1920"), ("height", "1080") })
                Require(DerivedMedia.Text(video, field) == value, $"Unqualified synthetic metadata: {field}.");
            checks.Add("pinned-tools, invented 1080p/24fps SDR, known color, four streams and source digest");
            var request = new SampleRequest(1, "stage", 2, ["eng"], [new(1, "eng", "main"), new(2, "eng", "commentary"), new(3, "eng", "subtitle")],
                true, true, DerivedMedia.EncodeMode);
            var selected = DerivedMedia.Select(probe, request);
            Require(selected.Select(x => x.Index).SequenceEqual(new[] { 0, 1, 3 }), "Unexpected approved map.");
            var plan = new SamplePlan(request, 1, observed.Observation, selected, "9.0.2-essentials_build-www.gyan.dev", DerivedMedia.ProbeSignature(probe), Encoding: DerivedMedia.SdrEncoding);
            Rf20CandidateCommand Command(WorkerSource? matchingSource = null) =>
                new(new(1, Guid.NewGuid().ToString("N"), matchingSource ?? observed, "stage", plan), true, Profile);
            string Digest(Rf20CandidateCommand command) => DerivedMedia.Digest(ExecutionContract.Serialize(command));
            string Final(WindowsWorkerConfiguration config, Rf20CandidateCommand command) => Path.Combine(Stage(config), (command.Profile == GpuProfile ? "nvenc-cq24-" : "rf20-") + command.ReviewedSource.JobId + ".mkv");
            WindowsRf20CandidateWorker Worker(WindowsWorkerConfiguration config, Rf20CandidateCommand command, Progress? notices = null, Action<string>? checkpoint = null) =>
                new(config, toolsRoot, [Digest(command)], notices, checkpoint);
            var command = Command();
            WriteNew(Path.Combine(home, "approved-synthetic-command.json"), ExecutionContract.Serialize(command));
            WriteNew(Path.Combine(home, "approved-command-sha256.txt"), Digest(command) + "\n");

            var wrongCfg = Config("wrong-approval");
            await Refused<IOException>(() => new WindowsRf20CandidateWorker(wrongCfg, toolsRoot, [new string('0', 64)]).ExecuteAsync(command, ct), "wrong approval digest");
            Require(!Directory.EnumerateFileSystemEntries(Stage(wrongCfg)).Any(), "Wrong approval created output.");
            checks.Add("wrong exact command approval denied without output");

            var mismatchCfg = Config("wrong-source-hash");
            var mismatch = Command(observed with { Sha256 = new string('0', 64) });
            await Refused<IOException>(() => Worker(mismatchCfg, mismatch).ExecuteAsync(mismatch, ct), "wrong source hash");
            Require(!Directory.EnumerateFileSystemEntries(Stage(mismatchCfg)).Any(), "Wrong source created output.");
            checks.Add("wrong source hash denied without output");

            var collisionCfg = Config("collision");
            var collision = Command();
            var occupant = Final(collisionCfg, collision); WriteNew(occupant, "Synthetic collision occupant.");
            var occupantHash = Hash(occupant);
            await Refused<IOException>(() => Worker(collisionCfg, collision).ExecuteAsync(collision, ct), "existing final collision");
            Require(Hash(occupant) == occupantHash && !File.Exists(occupant + ".partial"), "Collision occupant changed.");
            checks.Add("no overwrite of occupied candidate path");

            var cancelCfg = Config("cancelled");
            var cancelCommand = Command();
            using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var cancelProgress = new Progress(p => { if (p.Phase == "encoding") cancel.Cancel(); });
                await Refused<OperationCanceledException>(() => Worker(cancelCfg, cancelCommand, cancelProgress).ExecuteAsync(cancelCommand, cancel.Token), "cancellation at candidate reservation/encode boundary");
            }
            var cancelledName = Final(cancelCfg, cancelCommand);
            Require(File.Exists(cancelledName + ".partial") && !File.Exists(cancelledName), "Cancelled partial missing or erroneously published.");
            await Refused<IOException>(() => Worker(cancelCfg, cancelCommand).ExecuteAsync(cancelCommand, ct), "no retry of unvalidated cancelled partial");
            checks.Add("cancelled partial retained; automatic retry denied");

            // Exactly ONE native encode. Intentionally fail after the verified
            // checkpoint. Reconcile by its receipt (no re-encode), interrupt
            // again just after publication, then reopen/hash into completed.
            bool validated = false;
            var cpuWatch = Stopwatch.StartNew();
            var interrupted = Worker(mainConfig, command, progress, point => {
                if (point == "validated") { validated = true; throw new IOException("Synthetic checkpoint validated interruption."); }
            });
            try { await interrupted.ExecuteAsync(command, ct); }
            catch (IOException e) when (validated && e.Message == "Synthetic checkpoint validated interruption.") { }
            cpuWatch.Stop();
            Require(validated, "Native RF20 did not reach the actual validated checkpoint.");
            var final = Final(mainConfig, command);
            Require(File.Exists(final + ".partial") && !File.Exists(final), "Validated partial not retained exclusively.");
            var partialHash = Hash(final + ".partial");
            checks.Add("actual native encode and full validators reached validated checkpoint");
            var cpuEncodeProgress = progress.Snapshot();
            telemetryChecks.Add(ValidateTelemetry("CPU encode to validated checkpoint", cpuEncodeProgress, expectedFrames, true, false, requireLive));
            bool published = false;
            try { await Worker(mainConfig, command, progress, point => {
                if (point == "published") { published = true; throw new IOException("Synthetic checkpoint published interruption."); }
            }).ReconcileAsync(command, ct); }
            catch (IOException e) when (published && e.Message == "Synthetic checkpoint published interruption.") { }
            Require(published && File.Exists(final) && !File.Exists(final + ".partial") && Hash(final) == partialHash, "Publication/recovery hash mismatch.");
            checks.Add("validated partial recovered by no-overwrite publication; interruption retained exact final");
            var cpuPublicationProgress = progress.Snapshot();
            telemetryChecks.Add(ValidateTelemetry("CPU interrupted publication reconciliation", cpuPublicationProgress[cpuEncodeProgress.Length..], expectedFrames, false, false, false));
            var result = await Worker(mainConfig, command, progress).ReconcileAsync(command, ct);
            telemetryChecks.Add(ValidateTelemetry("CPU completed reconciliation", progress.Snapshot()[cpuPublicationProgress.Length..], expectedFrames, false, true, false));
            var duplicate = await Worker(mainConfig, command).ExecuteAsync(command, ct);
            Require(ExecutionContract.Serialize(result) == ExecutionContract.Serialize(duplicate), "Completed candidate replay receipt differs.");
            Require(result.Source.Sha256 == sourceHash && result.Sha256 == Hash(final) && result.Sha256 == partialHash,
                "Completed source/output digest mismatch.");
            Require(result.Frames.Count == expectedFrames && result.CopiedStreams.Select(p => p.Index).SequenceEqual(new[] { 1, 3 }) &&
                result.CopiedStreams.All(p => p.Count > 0) && !result.ArchiveEligible &&
                result.Output.Bytes == new FileInfo(final).Length && result.Output.Bytes <= observed.Observation.Bytes,
                "Completed evidence incomplete or outside candidate envelope.");
            Require(Hash(fixture) == sourceHash, "Invented source was changed.");
            checks.Add($"completed receipt idempotent; exact {expectedFrames} frames/copied streams, source/output hash verified, non-archive-eligible");
            // Compare on the exact same pinned synthetic bytes. The separate candidate
            // command/profile digest and worker state are mandatory; no cross-approval.
            var gpuConfig = Config("gpu-cq24");
            var gpu = Command() with { Profile = GpuProfile };
            WriteNew(Path.Combine(home, "approved-gpu-synthetic-command.json"), ExecutionContract.Serialize(gpu));
            WriteNew(Path.Combine(home, "approved-gpu-command-sha256.txt"), Digest(gpu) + "\n");
            await Refused<IOException>(() => new WindowsRf20CandidateWorker(gpuConfig, toolsRoot, [Digest(command)]).ExecuteAsync(gpu, ct),
                "CPU approval cannot authorize CQ24 GPU command");
            Require(!Directory.EnumerateFileSystemEntries(Stage(gpuConfig)).Any(), "CPU digest mismatch wrote GPU output.");
            checks.Add("CPU approval cannot authorize distinct CQ24 GPU command");
            var gpuWatch = Stopwatch.StartNew();
            var gpuResult = await Worker(gpuConfig, gpu, gpuProgress).ExecuteAsync(gpu, ct);
            gpuWatch.Stop();
            var gpuFinal = Final(gpuConfig, gpu);
            Require(gpuResult.Source.Sha256 == sourceHash && gpuResult.Sha256 == Hash(gpuFinal) &&
                gpuResult.Frames == result.Frames && gpuResult.CopiedStreams.SequenceEqual(result.CopiedStreams) &&
                gpuResult.Output.Bytes == new FileInfo(gpuFinal).Length && gpuResult.Output.Bytes <= observed.Observation.Bytes &&
                !gpuResult.ArchiveEligible && Hash(fixture) == sourceHash,
                "Paired CQ24 candidate failed exact source/frame/copied-stream/size verification.");
            checks.Add("CQ24 GPU candidate independently validated against same source and exact CPU frame/packet evidence");
            telemetryChecks.Add(ValidateTelemetry("GPU CQ24 full candidate", gpuProgress.Snapshot(), expectedFrames, true, true, requireLive));
            Require(!progress.Overflowed && !gpuProgress.Overflowed, "Truncated telemetry snapshots are not qualification evidence.");
            var evidence = ExecutionContract.Serialize(new { passed = true, sourceCommit = PrHead, tree = SourceTree, durationSeconds, expectedFrames, requireLive, telemetryChecks,
                commandSha256 = Digest(command), syntheticOnly = true, toolSha256 = result.FfmpegSha256, probeSha256 = result.FfprobeSha256,
                sourceHash, sourceBytes = observed.Observation.Bytes, outputBytes = result.Output.Bytes,
                result, checks, progress = progress.Snapshot(), gpuCommandSha256 = Digest(gpu), gpuResult,
                gpuProfile = GpuProfile, gpuElapsedSeconds = gpuWatch.Elapsed.TotalSeconds,
                cpuElapsedSeconds = cpuWatch.Elapsed.TotalSeconds, gpuProgress = gpuProgress.Snapshot(), root = home });
            WriteNew(Path.Combine(home, "evidence.json"), evidence);
            Log("PASS paired RF20 CPU / CQ24 GPU synthetic native qualification: " + home);
            return evidence;
        }
        catch (Exception error)
        {
            var evidence = ExecutionContract.Serialize(new { passed = false, sourceCommit = PrHead, tree = SourceTree,
                syntheticOnly = true, durationSeconds, expectedFrames, requireLive, sourceHash, checks, telemetryChecks,
                progress = progress.Snapshot(), gpuProgress = gpuProgress.Snapshot(), root = home,
                error = error.ToString() });
            WriteNew(Path.Combine(home, "failure.json"), evidence);
            Log("FAIL (all fixture outputs retained): " + home);
            throw;
        }
    }
}
