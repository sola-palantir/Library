using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Library.Companion;
using Library.Execution;

// Invented fixtures only. This is a test entry point, not a candidate worker.
public static class HevcOutputProofHarness
{
    const long Cap = 64L << 20;
    static void Require(bool ok, string reason) { if (!ok) throw new IOException(reason); }
    static string Hash(string path) { using var f = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(f)); }
    static string Digest<T>(T value) => DerivedMedia.Digest(ExecutionContract.Serialize(value));
    static void Write(string path, string data)
    { using var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); f.Write(Encoding.UTF8.GetBytes(data)); f.Flush(true); }

    static async Task Tool(string executable, string working, string[] arguments, CancellationToken ct)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = working };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Cannot start invented fixture generator.");
        try
        {
            if (!process.HasExited) process.PriorityClass = ProcessPriorityClass.BelowNormal;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            async Task<string> Read(StreamReader r)
            {
                var b = new char[4096]; var text = new StringBuilder(); int n;
                while ((n = await r.ReadAsync(b.AsMemory(), timeout.Token)) > 0)
                { if (n > 65536 - text.Length) throw new IOException("Invented fixture log limit."); text.Append(b, 0, n); }
                return text.ToString();
            }
            var error = Read(process.StandardError); var stdout = Read(process.StandardOutput);
            await process.WaitForExitAsync(timeout.Token); await Task.WhenAll(error, stdout);
            Require(process.ExitCode == 0 && string.IsNullOrWhiteSpace(error.Result), "Invented fixture tool failed: " + error.Result);
        }
        finally { if (!process.HasExited) { process.Kill(true); process.WaitForExit(5000); } }
    }

    public static string Run(string testParent, string toolsRoot) => RunAsync(testParent, toolsRoot).GetAwaiter().GetResult();
    static async Task<string> RunAsync(string testParent, string toolsRoot)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException();
        testParent = Path.GetFullPath(testParent); toolsRoot = Path.GetFullPath(toolsRoot);
        using var parent = new Scope(testParent); using var tools = new Scope(toolsRoot);
        var drive = new DriveInfo(Path.GetPathRoot(testParent)!);
        Require(drive.DriveFormat == "NTFS" && drive.AvailableFreeSpace >= 1L << 30, "Isolated local NTFS scratch required.");
        Require(!testParent.Equals(toolsRoot, StringComparison.OrdinalIgnoreCase) &&
            !testParent.StartsWith(toolsRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "Scratch cannot be inside pinned tool root.");
        using var ffmpeg = tools.Read("bin/ffmpeg.exe"); using var ffprobe = tools.Read("bin/ffprobe.exe");
        Require(Convert.ToHexStringLower(SHA256.HashData(ffmpeg)) == NativeMediaProcessor.FfmpegSha256 &&
            Convert.ToHexStringLower(SHA256.HashData(ffprobe)) == NativeMediaProcessor.FfprobeSha256, "Synthetic generator tools not pinned.");
        var home = Path.Combine(testParent, "hevc-output-proof-synthetic-" + Guid.NewGuid().ToString("N"));
        Require(!Directory.Exists(home) && !File.Exists(home), "Fixture directory collision.");
        Directory.CreateDirectory(home); using var homeScope = new Scope(home);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(20)); var ct = deadline.Token;
        var checks = new List<string>(); var cases = new List<object>(); var hashes = new Dictionary<string, string>();
        async Task Refused(Func<Task> action, string label)
        { try { await action(); } catch (IOException e) { checks.Add(label + ": " + e.Message); return; } throw new IOException("Expected refusal not observed: " + label); }
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(home, "source")).FullName;
            var stage = Directory.CreateDirectory(Path.Combine(home, "stage")).FullName;
            var state = Directory.CreateDirectory(Path.Combine(home, "state")).FullName;
            var srt = Path.Combine(source, "invented.srt"); var chapter = Path.Combine(source, "invented.ffmeta");
            Write(srt, "1\n00:00:00,100 --> 00:00:00,900\nInvented subtitle.\n");
            Write(chapter, ";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=500\ntitle=Invented one\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=500\nEND=1000\ntitle=Invented two\n");
            var original = Path.Combine(source, "invented.mkv");
            string[] prefix = ["-nostdin", "-hide_banner", "-v", "error", "-xerror"];
            await Tool(tools.Resolve("bin/ffmpeg.exe"), source, [..prefix, "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=24:duration=1",
                "-f", "lavfi", "-i", "anullsrc=channel_layout=stereo:sample_rate=48000:duration=1", "-f", "srt", "-i", srt, "-f", "ffmetadata", "-i", chapter,
                "-map", "0:v:0", "-map", "1:a:0", "-map", "2:s:0", "-map_chapters", "3", "-t", "1", "-c:v", "libx264", "-preset", "ultrafast",
                "-crf", "12", "-threads:v", "1", "-pix_fmt", "yuv420p", "-vf",
                "setparams=field_mode=prog:range=unspecified:color_primaries=unknown:color_trc=unknown:colorspace=unknown",
                "-x264-params", "threads=1", "-c:a", "pcm_s16le", "-c:s", "srt", "-metadata:s:a:0", "language=eng",
                "-metadata:s:s:0", "language=eng", "-disposition:a:0", "default", "-disposition:s:0", "forced",
                "-fs", Cap.ToString(System.Globalization.CultureInfo.InvariantCulture), "-n", original], ct);
            Require(new FileInfo(original).Length is > 0 and < Cap, "Invented original size.");
            hashes.Add(original, Hash(original));
            var config = new WindowsWorkerConfiguration(state, [new("source", source, "source"), new("stage", stage, "staging")]);
            var worker = new WindowsMediaWorker(config);
            var sourceIdentity = await worker.InspectAsync("source", "invented.mkv", ct);
            var sourceReview = new AvcUnspecifiedSourceReview(sourceIdentity, 1, 1, ["eng"], [new(1, "eng", "main"), new(2, "eng", "subtitle")], true);
            var sourceProof = await new WindowsAvcUnspecifiedSourceInspector(config, toolsRoot).InspectAsync(sourceReview, ct);
            Require(sourceProof.Frames.Count == 24 && sourceProof.CopiedPackets.Length == 2, "Invented source proof incomplete.");
            var verifier = new WindowsHevcUnspecifiedOutputInspector(config, toolsRoot);
            foreach (var mode in new[] { "valid", "fabricated-bt709", "full-range", "changed-chapters" })
            {
                var candidate = Path.Combine(stage, mode + ".mkv");
                var colour = mode switch
                {
                    "fabricated-bt709" => "range=limited:colorprim=bt709:transfer=bt709:colormatrix=bt709",
                    "full-range" => "range=full:colorprim=2:transfer=2:colormatrix=2",
                    _ => "range=limited:colorprim=2:transfer=2:colormatrix=2"
                };
                string[] colorArgs = mode switch
                {
                    "fabricated-bt709" => ["-color_range", "tv", "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709"],
                    "full-range" => ["-color_range", "pc"],
                    _ => ["-color_range", "tv"]
                };
                await Tool(tools.Resolve("bin/ffmpeg.exe"), stage, [..prefix, "-copyts", "-i", original, "-map", "0:v:0", "-map", "0:a:0",
                    "-map", "0:s:0", "-map_chapters", mode == "changed-chapters" ? "-1" : "0",
                    "-c", "copy", "-c:v", "libx265", "-preset", "fast", "-crf", "20", "-pix_fmt", "yuv420p",
                    "-x265-params", "info=0:pools=2:frame-threads=1:log-level=error:" + colour,
                    ..colorArgs, "-fps_mode:v:0", "passthrough", "-enc_time_base:v:0", "demux", "-avoid_negative_ts", "disabled",
                    "-fs", Cap.ToString(System.Globalization.CultureInfo.InvariantCulture), "-n", candidate], ct);
                hashes.Add(candidate, Hash(candidate));
                // Observe existing invented staged output read-only. No catalog entry.
                WorkerSource candidateIdentity;
                using (var scope = new Scope(stage))
                using (var file = scope.Read(mode + ".mkv"))
                    candidateIdentity = new("stage", mode + ".mkv", WindowsPublication.Observe(file, true), hashes[candidate]);
                var review = new HevcUnspecifiedOutputReview(sourceReview, Digest(sourceProof), candidateIdentity);
                HashSet<string> Approved(HevcUnspecifiedOutputReview r) => [Digest(r)];
                if (mode != "valid")
                {
                    await Refused(() => verifier.VerifyAsync(review, Approved(review), ct), mode + " refused");
                    cases.Add(new { mode, rejected = true });
                    continue;
                }
                var result = await verifier.VerifyAsync(review, Approved(review), ct);
                Require(result.Source == sourceIdentity && result.Candidate == candidateIdentity && result.Frames.Count == 24 &&
                    result.Bitstream.Pictures == 24 && result.VideoPackets.Count == 24 && result.Container.VideoBlockCount == 24 &&
                    result.Frames.SemanticSha256 == sourceProof.Frames.SemanticSha256 && result.CopiedPackets.SequenceEqual(sourceProof.CopiedPackets) &&
                    result.Bitstream.RangeEvidence == "explicit-limited" && !result.Executable && !result.ArchiveEligible,
                    "Incomplete output proof, changed semantics or executable/archive flag.");
                checks.Add("valid finite 24-frame HEVC proof: raw payload and nonconfig NAL cross-check, exact timeline, SAR, copied audio/subtitle packets and chapters");
                cases.Add(new { mode, sourceProofSha256 = Digest(sourceProof), result });
                await Refused(() => verifier.VerifyAsync(review, new HashSet<string>(), ct), "unapproved review refused");
                var badProof = review with { SourceProofSha256 = new string('0', 64) };
                await Refused(() => verifier.VerifyAsync(badProof, Approved(badProof), ct), "approved forged source proof refused");
                var badCandidate = review with { Candidate = candidateIdentity with { Sha256 = new string('0', 64) } };
                await Refused(() => verifier.VerifyAsync(badCandidate, Approved(badCandidate), ct), "approved forged output SHA refused");
            }
            Require(hashes.All(item => Hash(item.Key) == item.Value), "Invented file changed during verification.");
            checks.Add("all invented source and output hashes unchanged");
            var evidence = Path.Combine(home, "evidence.json");
            Write(evidence, ExecutionContract.Serialize(new { passed = true, sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
                syntheticOnly = true, candidateWorkerExecution = false, production = false, archiveEligible = false, checks, cases }));
            Console.WriteLine("PASS invented HEVC output proof: " + evidence); return evidence;
        }
        catch (Exception error)
        {
            Write(Path.Combine(home, "failure.json"), ExecutionContract.Serialize(new { passed = false, sourceCommit = QualificationProvenance.Commit,
                tree = QualificationProvenance.Tree, syntheticOnly = true, checks, cases, error = error.Message,
                inventedFilesUnchanged = hashes.All(item => File.Exists(item.Key) && Hash(item.Key) == item.Value) }));
            throw;
        }
    }
}
