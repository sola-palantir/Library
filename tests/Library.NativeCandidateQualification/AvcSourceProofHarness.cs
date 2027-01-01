using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Library.Companion;
using Library.Execution;

// Runs only on locally selected isolated NTFS scratch with invented media.
// No candidate encode, catalog registration or user media access.
public static class AvcSourceProofHarness
{
    private const string CpuProfile = "protected-proof-bound-avc-unspecified-rf20-preview-v1";
    private const string GpuProfile = "protected-proof-bound-avc-unspecified-nvenc-cq24-preview-v1";
    private const long SourceCap = 67108864;
    private static readonly UTF8Encoding Utf8 = new(false);
    private static void Require(bool condition, string description)
    {
        if (!condition) throw new IOException(description);
    }
    private static string Hash(string file)
    {
        using var input = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(input));
    }
    private static string Digest<T>(T value) => DerivedMedia.Digest(ExecutionContract.Serialize(value));
    private static void WriteNew(string path, string content)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(Utf8.GetBytes(content)); file.Flush(true);
    }

    private static async Task Generate(string source, string toolsRoot, string mode, CancellationToken ct)
    {
        using var tools = new Scope(toolsRoot);
        using var ffmpeg = tools.Read("bin/ffmpeg.exe");
        using var ffprobe = tools.Read("bin/ffprobe.exe");
        Require(Convert.ToHexStringLower(await SHA256.HashDataAsync(ffmpeg, ct)) == NativeMediaProcessor.FfmpegSha256 &&
            Convert.ToHexStringLower(await SHA256.HashDataAsync(ffprobe, ct)) == NativeMediaProcessor.FfprobeSha256,
            "Synthetic generator's native media tool hashes differ.");
        var srt = Path.Combine(source, "invented.srt");
        WriteNew(srt, "1\n00:00:00,100 --> 00:00:00,900\nInvented subtitle.\n");
        var fixture = Path.Combine(source, "invented.mkv");
        string[] color = mode switch
        {
            "absent" => ["-vf", "setparams=field_mode=prog:range=unspecified:color_primaries=unknown:color_trc=unknown:colorspace=unknown",
                "-x264-params", "threads=1"],
            "explicit" => ["-vf", "setparams=field_mode=prog:range=unspecified:color_primaries=unknown:color_trc=unknown:colorspace=unknown",
                "-x264-params", "threads=1", "-bsf:v", "h264_metadata=video_full_range_flag=0:colour_primaries=2:transfer_characteristics=2:matrix_coefficients=2",
                "-color_range", "tv"],
            "known-bt709" => ["-vf", "setparams=field_mode=prog:range=limited:color_primaries=bt709:color_trc=bt709:colorspace=bt709",
                "-x264-params", "threads=1:colorprim=bt709:transfer=bt709:colormatrix=bt709:fullrange=off",
                "-bsf:v", "h264_metadata=video_full_range_flag=0:colour_primaries=1:transfer_characteristics=1:matrix_coefficients=1",
                "-color_range", "tv", "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709"],
            _ => throw new ArgumentException("Unknown invented fixture mode.")
        };
        string[] args = ["-nostdin", "-hide_banner", "-v", "error", "-xerror", "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=24:duration=1",
            "-f", "lavfi", "-i", "anullsrc=channel_layout=stereo:sample_rate=48000:duration=1",
            "-f", "srt", "-i", srt, "-map", "0:v:0", "-map", "1:a:0", "-map", "2:0", "-t", "1",
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", "12", "-threads:v", "1", "-pix_fmt", "yuv420p",
            .. color, "-c:a", "pcm_s16le", "-c:s", "srt", "-metadata:s:a:0", "language=eng", "-metadata:s:s:0", "language=eng",
            "-disposition:a:0", "default", "-disposition:s:0", "forced",
            "-fs", SourceCap.ToString(System.Globalization.CultureInfo.InvariantCulture), "-n", fixture];
        var start = new ProcessStartInfo(tools.Resolve("bin/ffmpeg.exe")) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = source
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Cannot start pinned synthetic fixture generator.");
        try
        {
            if (!process.HasExited) process.PriorityClass = ProcessPriorityClass.BelowNormal;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(90));
            async Task<string> ReadBounded(StreamReader reader)
            {
                var result = new StringBuilder(); var buffer = new char[4096]; int n;
                while ((n = await reader.ReadAsync(buffer.AsMemory(), deadline.Token)) != 0)
                {
                    if (n > 65536 - result.Length) { if (!process.HasExited) process.Kill(true); throw new IOException("Synthetic fixture log exceeds limit."); }
                    result.Append(buffer, 0, n);
                }
                return result.ToString();
            }
            var stdout = ReadBounded(process.StandardOutput); var stderr = ReadBounded(process.StandardError);
            await process.WaitForExitAsync(deadline.Token); await Task.WhenAll(stdout, stderr);
            Require(process.ExitCode == 0 && string.IsNullOrWhiteSpace(stderr.Result), "Invented AVC fixture generation failed: " + stderr.Result);
            Require(new FileInfo(fixture).Length is > 0 and < SourceCap, "Invented source exceeds byte limit.");
        }
        finally { if (!process.HasExited) { process.Kill(true); process.WaitForExit(5000); } }
    }

    public static string Run(string testParent, string toolsRoot) => RunAsync(testParent, toolsRoot).GetAwaiter().GetResult();
    private static async Task<string> RunAsync(string testParent, string toolsRoot)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException("Windows x64 required.");
        testParent = Path.GetFullPath(testParent); toolsRoot = Path.GetFullPath(toolsRoot);
        using var parentScope = new Scope(testParent); using var toolScope = new Scope(toolsRoot);
        var drive = new DriveInfo(Path.GetPathRoot(testParent)!);
        Require(drive.DriveFormat == "NTFS" && drive.AvailableFreeSpace >= 1024L * 1024 * 1024, "Isolated local NTFS with at least 1 GiB free required.");
        Require(!testParent.Equals(toolsRoot, StringComparison.OrdinalIgnoreCase) &&
            !testParent.StartsWith(toolsRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "Fixture parent must not be inside pinned tool root.");
        var home = Path.Combine(testParent, "avc-source-proof-synthetic-" + Guid.NewGuid().ToString("N"));
        Require(!Directory.Exists(home) && !File.Exists(home), "Synthetic home collision.");
        Directory.CreateDirectory(home);
        using var homeScope = new Scope(home);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var ct = timeout.Token;
        var checks = new List<string>();
        var cases = new List<object>();
        var originalHashes = new Dictionary<string, string>();
        var stagePaths = new List<string>();
        async Task Refused(Func<Task> action, string label)
        {
            try { await action(); }
            catch (IOException) { checks.Add(label); return; }
            throw new IOException("Expected source proof refusal was not observed: " + label);
        }
        try
        {
            foreach (var mode in new[] { "absent", "explicit", "known-bt709" })
            {
                var source = Directory.CreateDirectory(Path.Combine(home, mode + "-source")).FullName;
                var stage = Directory.CreateDirectory(Path.Combine(home, mode + "-stage")).FullName;
                var state = Directory.CreateDirectory(Path.Combine(home, mode + "-state")).FullName;
                stagePaths.Add(stage);
                await Generate(source, toolsRoot, mode, ct);
                var fixture = Path.Combine(source, "invented.mkv");
                var hash = Hash(fixture); originalHashes.Add(fixture, hash);
                var configuration = new WindowsWorkerConfiguration(state, [new("source", source, "source"), new("stage", stage, "staging")]);
                var observed = await new WindowsMediaWorker(configuration).InspectAsync("source", "invented.mkv", ct);
                Require(observed.Sha256 == hash, "Pinned observation differs from invented source hash.");
                var review = new AvcUnspecifiedSourceReview(observed, 1, 1, ["eng"], [new(1, "eng", "main"), new(2, "eng", "subtitle")], true);
                var inspector = new WindowsAvcUnspecifiedSourceInspector(configuration, toolsRoot);
                if (mode == "known-bt709")
                {
                    // Confirm the negative really contains known color signaling before
                    // asking the source-proof policy to reject it.
                    using (var adapter = new NativeMediaProcessor(toolsRoot, [hash]))
                    using (var scope = new Scope(source))
                    using (var pinned = scope.Read("invented.mkv"))
                    {
                        var inventory = await adapter.InspectAsync(pinned, ct);
                        var video = inventory.GetProperty("streams")[0];
                        Require(DerivedMedia.Text(video, "color_space") == "bt709" &&
                            DerivedMedia.Text(video, "color_primaries") == "bt709" &&
                            DerivedMedia.Text(video, "color_transfer") == "bt709", "Negative fixture is not actually known BT.709.");
                    }
                    await Refused(() => inspector.InspectAsync(review, ct), "known BT.709 source refused by unspecified-only profile");
                    cases.Add(new { mode, sourceSha256 = hash, rejected = true });
                    continue;
                }
                var proof = await inspector.InspectAsync(review, ct);
                Require(proof.Source == observed && proof.ReviewSha256 == Digest(review) && proof.StreamCount == 3 &&
                    proof.Container.Width == 1920 && proof.Container.Height == 1080 && proof.Container.VideoBlockCount == 24 &&
                    proof.Bitstream.Pictures == 24 && proof.Frames.Count == 24 && proof.VideoPackets.Count == 24 &&
                    proof.SelectedStreams.Select(s => s.Index).SequenceEqual(new[] { 0, 1, 2 }) &&
                    proof.CopiedPackets.Length == 2 && proof.CopiedPackets.All(p => p.Count > 0) &&
                    proof.CopiedPackets.Single(p => p.Index == 2).Count == 1,
                    "Incomplete source-bound invented frame, packet or selected-stream evidence.");
                Require(proof.Bitstream.RangeEvidence == (mode == "explicit" ? "explicit-limited" : "inferred-limited") &&
                    proof.Bitstream.ColourTripletEvidence == (mode == "explicit" ? "explicit-unspecified" : "omitted-unspecified") &&
                    proof.Container.ColourTripletEvidence.Split(';').All(t => t.EndsWith("=absent", StringComparison.Ordinal) || t.EndsWith("=code2", StringComparison.Ordinal)),
                    "Actual source metadata does not match intended invented VUI case.");
                checks.Add(mode + ": 24 matching pictures/frames/packets/blocks, two copied streams and exact unknown color semantics");
                var plans = new List<AvcUnspecifiedCandidatePlan>();
                foreach (var profile in new[] { CpuProfile, GpuProfile })
                {
                    var request = new AvcUnspecifiedCandidateRequest(review, Digest(proof), profile, Guid.NewGuid().ToString("N"), "stage", true);
                    var approval = new HashSet<string>(StringComparer.Ordinal) { Digest(request) };
                    var plan = await inspector.PrepareCandidateAsync(request, approval, ct);
                    Require(plan.CommandSha256 == Digest(request) && plan.ProofSha256 == Digest(proof) &&
                        plan.Profile == profile && plan.Source == observed && plan.TargetRootId == "stage" &&
                        Digest(plan.SelectedStreams) == Digest(proof.SelectedStreams) && plan.Frames == 24 &&
                        plan.FrameSemanticSha256 == proof.Frames.SemanticSha256 && plan.EffectiveRange == "limited" &&
                        plan.ColourPrimaries == "unspecified" && plan.TransferCharacteristics == "unspecified" &&
                        plan.MatrixCoefficients == "unspecified" && !plan.Executable && !plan.ArchiveEligible,
                        "Proof-bound method plan changed reviewed source semantics or offered execution/archive eligibility.");
                    plans.Add(plan);
                    checks.Add(mode + ": " + profile + " recomputed exact proof, non-executable/non-archive plan only");
                    if (profile == CpuProfile && mode == "absent")
                    {
                        await Refused(() => inspector.PrepareCandidateAsync(request, new HashSet<string> { new string('0', 64) }, ct),
                            "wrong exact command approval refused");
                        var wrongProof = request with { ProofSha256 = new string('0', 64) };
                        await Refused(() => inspector.PrepareCandidateAsync(wrongProof, new HashSet<string> { Digest(wrongProof) }, ct),
                            "forged approved proof digest refused after recomputation");
                        var wrongSource = request with { Review = review with { Source = observed with { Sha256 = new string('0', 64) } } };
                        await Refused(() => inspector.PrepareCandidateAsync(wrongSource, new HashSet<string> { Digest(wrongSource) }, ct),
                            "wrong approved source SHA refused");
                    }
                }
                cases.Add(new { mode, sourceSha256 = hash, proofSha256 = Digest(proof), proof, plans });
                Require(!Directory.EnumerateFileSystemEntries(stage).Any(), "Proof-only qualification created staging output.");
            }
            Require(originalHashes.All(item => Hash(item.Key) == item.Value), "An invented source changed.");
            Require(stagePaths.All(path => !Directory.EnumerateFileSystemEntries(path).Any()), "A proof or refusal created staging output.");
            checks.Add("all three invented sources unchanged; every isolated staging directory empty");
            var evidence = Path.Combine(home, "evidence.json");
            WriteNew(evidence, ExecutionContract.Serialize(new { passed = true, sourceCommit = QualificationProvenance.Commit,
                tree = QualificationProvenance.Tree, syntheticOnly = true, candidateExecution = false, archiveEligible = false, checks, cases }));
            Console.WriteLine("PASS source-bound AVC unspecified-color synthetic proof: " + evidence); return evidence;
        }
        catch (Exception error)
        {
            WriteNew(Path.Combine(home, "failure.json"), ExecutionContract.Serialize(new { passed = false,
                sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree, syntheticOnly = true, checks, cases,
                errorType = error.GetType().FullName, error = error.Message,
                inventedSourcesUnchanged = originalHashes.All(item => File.Exists(item.Key) && Hash(item.Key) == item.Value),
                stageDirectoriesEmpty = stagePaths.All(path => !Directory.EnumerateFileSystemEntries(path).Any()) }));
            throw;
        }
    }
}
