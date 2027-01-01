using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Library.Companion;
using Library.Execution;

// Invented-only qualification for the distinct v2 dynamic PPS source proof.
public static class AvcReviewedPpsProofHarness
{
    private const string Algorithm = "avc-unspecified-colour-reviewed-pps-whole-title-v2";
    private const long Cap = 64L << 20;
    static string Hash(string file) { using var read = File.OpenRead(file); return Convert.ToHexStringLower(SHA256.HashData(read)); }
    static string Digest<T>(T value) => DerivedMedia.Digest(ExecutionContract.Serialize(value));
    static void Require(bool condition, string reason) { if (!condition) throw new IOException(reason); }
    static void Write(string path, string data)
    { using var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); f.Write(Encoding.UTF8.GetBytes(data)); f.Flush(true); }
    static async Task Tool(string executable, string working, string[] arguments, CancellationToken ct)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = working };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Cannot start pinned invented fixture generator.");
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
            Require(process.ExitCode == 0 && string.IsNullOrWhiteSpace(error.Result), "Invented fixture generation failed: " + error.Result);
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
        var home = Path.Combine(testParent, "avc-reviewed-pps-synthetic-" + Guid.NewGuid().ToString("N"));
        Require(!Directory.Exists(home) && !File.Exists(home), "Fixture directory collision.");
        Directory.CreateDirectory(home); using var homeScope = new Scope(home);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(15)); var ct = deadline.Token;
        var checks = new List<string>(); var hashes = new Dictionary<string, string>();
        async Task Refused(Func<Task> action, string label)
        { try { await action(); } catch (IOException e) { checks.Add(label + ": " + e.Message); return; } throw new IOException("Expected refusal not observed: " + label); }
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(home, "source")).FullName;
            var stage = Directory.CreateDirectory(Path.Combine(home, "stage")).FullName;
            var state = Directory.CreateDirectory(Path.Combine(home, "state")).FullName;
            var paths = new[] { Path.Combine(source, "part0.h264"), Path.Combine(source, "part1.h264") };
            string[] prefix = ["-nostdin", "-hide_banner", "-v", "error", "-xerror"];
            for (var n = 0; n < paths.Length; n++)
            {
                await Tool(tools.Resolve("bin/ffmpeg.exe"), source, [..prefix,
                    "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=24:duration=1",
                    "-c:v", "libx264", "-preset", "fast", "-tune", "zerolatency", "-crf", "18", "-threads:v", "1", "-pix_fmt", "yuv420p",
                    "-vf", "setparams=field_mode=prog:range=unspecified:color_primaries=unknown:color_trc=unknown:colorspace=unknown",
                    "-x264-params", $"threads=1:weightp={n}:bframes=0:keyint=24:min-keyint=24:scenecut=0:repeat-headers=1:aud=1:sliced-threads=0",
                    "-f", "h264", "-fs", Cap.ToString(System.Globalization.CultureInfo.InvariantCulture), "-n", paths[n]], ct);
                Require(new FileInfo(paths[n]).Length is >0 and < Cap / 2, "Invented AVC segment exceeds cap.");
                hashes.Add(paths[n], Hash(paths[n]));
            }
            var elementary = Path.Combine(source, "invented.h264");
            using (var output = new FileStream(elementary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                foreach (var part in paths) { using var read = File.OpenRead(part); await read.CopyToAsync(output, ct); }
                output.Flush(true);
            }
            hashes.Add(elementary, Hash(elementary));
            var srt = Path.Combine(source, "invented.srt");
            Write(srt, "1\n00:00:00,100 --> 00:00:01,900\nInvented subtitle.\n"); hashes.Add(srt, Hash(srt));
            var remux = Path.Combine(source, "invented-remux.mkv");
            var fixture = Path.Combine(source, "invented.mkv");
            await Tool(tools.Resolve("bin/ffmpeg.exe"), source, [..prefix,
                "-f", "h264", "-r", "24", "-i", elementary, "-f", "lavfi", "-i", "anullsrc=channel_layout=stereo:sample_rate=48000:duration=2",
                "-f", "srt", "-i", srt, "-map", "0:v:0", "-map", "1:a:0", "-map", "2:s:0", "-t", "2",
                "-c:v", "copy", "-c:a", "pcm_s16le", "-c:s", "srt", "-metadata:s:a:0", "language=eng", "-metadata:s:s:0", "language=eng",
                "-disposition:a:0", "default", "-disposition:s:0", "forced", "-write_crc32", "0", "-fs", Cap.ToString(System.Globalization.CultureInfo.InvariantCulture), "-n", remux], ct);
            Require(new FileInfo(remux).Length is >0 and < Cap, "Invented source exceeds cap.");
            hashes.Add(remux, Hash(remux));
            // The raw-H264 remux may explicitly write a left chroma pair.
            // Existing v1/v2 source proof refuses such container assertions.
            // To generate the intended *invented* unspecified container case,
            // use a separate copy of CRC-free fixture and replace only the
            // unique exact Colour element's two one-byte fields with code 0.
            // No codec payload, offsets, original fixture or user media changes.
            var bytes = File.ReadAllBytes(remux);
            byte[] left = [0x55,0xb0,0x88,0x55,0xb7,0x81,0x01,0x55,0xb8,0x81,0x02];
            var at = bytes.AsSpan().IndexOf(left);
            if (at >= 0)
            {
                Require(at < 65536 && bytes.AsSpan(at + left.Length).IndexOf(left) < 0,
                    "Invented exact Colour element must be unique and in bounded header.");
                bytes[at + 6] = 0; bytes[at + 10] = 0;
                checks.Add("invented CRC-free fixture copy generated with exact unique left-siting fields changed to unspecified; original remux retained");
            }
            else checks.Add("invented remux does not contain the exact explicit left Colour pair; unchanged copy");
            using (var copy = new FileStream(fixture, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { await copy.WriteAsync(bytes, ct); copy.Flush(true); }
            hashes.Add(fixture, Hash(fixture));
            var configuration = new WindowsWorkerConfiguration(state, [new("source", source, "source"), new("stage", stage, "staging")]);
            var identity = await new WindowsMediaWorker(configuration).InspectAsync("source", "invented.mkv", ct);
            var review = new AvcUnspecifiedSourceReview(identity, 1, 1, ["eng"], [new(1, "eng", "main"), new(2, "eng", "subtitle")], true);
            var inspector = new WindowsAvcUnspecifiedSourceInspector(configuration, toolsRoot);
            // Deliberately verify original v1 behavior is still strict.
            await Refused(() => inspector.InspectAsync(review, ct), "v1 refuses changed PPS");
            var v2Review = new AvcReviewedPpsSourceReview(review, Algorithm);
            HashSet<string> Approve(AvcReviewedPpsSourceReview r) => [Digest(r)];
            await Refused(() => inspector.InspectReviewedPpsAsync(v2Review, new HashSet<string>(), ct), "v2 without exact approval refused");
            var wrong = v2Review with { Review = review with { Source = identity with { Sha256 = new string('0',64) } } };
            await Refused(() => inspector.InspectReviewedPpsAsync(wrong, Approve(wrong), ct), "approved forged source SHA refused");
            var proof = await inspector.InspectReviewedPpsAsync(v2Review, Approve(v2Review), ct);
            Require(proof.Algorithm == Algorithm && proof.ReviewSha256 == Digest(v2Review) && proof.Core.Algorithm == Algorithm &&
                proof.Core.Source == identity && proof.Core.Frames.Count == 48 && proof.Core.VideoPackets.Count == 48 &&
                proof.Core.Container.VideoBlockCount == 48 && proof.Core.Bitstream.Pictures == 48 &&
                proof.ContainerPps == proof.AnnexBPps && proof.ContainerPps.VariantCount == 2 &&
                proof.ContainerPps.Transitions == 1 && proof.ContainerPps.VclNals == 48 &&
                proof.Core.CopiedPackets.Length == 2 && !proof.Executable && !proof.ArchiveEligible,
                "Invented v2 proof did not independently establish both PPS states and exact active configuration sequence.");
            checks.Add("48 matching frames/packets/pictures/Blocks; two validated PPS variants; one transition; 48 matching active PPS slice states");
            var v1Plan = new AvcUnspecifiedCandidateRequest(review, Digest(proof.Core), "protected-proof-bound-avc-unspecified-rf20-preview-v1",
                Guid.NewGuid().ToString("N"), "stage", true);
            await Refused(() => inspector.PrepareCandidateAsync(v1Plan, new HashSet<string> { Digest(v1Plan) }, ct), "v2 evidence cannot activate v1 candidate plan");
            Require(!Directory.EnumerateFileSystemEntries(stage).Any() && hashes.All(item => Hash(item.Key) == item.Value),
                "Invented files changed or v2 proof created stage output.");
            checks.Add("all invented source bytes unchanged; staging empty");
            var result = Path.Combine(home, "evidence.json");
            Write(result, ExecutionContract.Serialize(new { passed = true, sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
                syntheticOnly = true, candidateExecution = false, archiveEligible = false, checks, proof }));
            Console.WriteLine("PASS invented reviewed-PPS source v2 proof: " + result); return result;
        }
        catch (Exception error)
        {
            Write(Path.Combine(home, "failure.json"), ExecutionContract.Serialize(new { passed = false, sourceCommit = QualificationProvenance.Commit,
                tree = QualificationProvenance.Tree, syntheticOnly = true, checks, error = error.Message,
                inventedFilesUnchanged = hashes.All(item => File.Exists(item.Key) && Hash(item.Key) == item.Value) }));
            throw;
        }
    }
}
