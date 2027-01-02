using System.Diagnostics;
using System.IO.Compression;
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

    // Invented fixture only: parse local generated Annex-B parameter sets,
    // requiring all instances of each requested type to be byte-identical.
    static byte[] ParameterSet(string path, int type)
    {
        byte[] data = File.ReadAllBytes(path);
        Require(data.LongLength is > 0 and < Cap / 2, "Invented elementary segment exceeds cap.");
        byte[]? result = null;
        int start = -1, zeros = 0;
        void End(int end)
        {
            if (start < 0 || end <= start || (data[start] & 31) != type) return;
            var raw = data.AsSpan(start, end - start);
            Require(raw.Length <= 65535 && raw.Length >= 2, "Invented reviewed parameter set length invalid.");
            if (result == null) result = raw.ToArray();
            else Require(raw.SequenceEqual(result), "Invented parameter set changed inside segment.");
        }
        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            if (b == 0) { zeros++; continue; }
            if (b == 1 && zeros >= 2) { End(i - zeros); start = i + 1; }
            zeros = 0;
        }
        End(data.Length - zeros);
        return result ?? throw new IOException("Missing invented parameter set.");
    }
    static byte[] AvcConfigTail(byte[] sps, byte[] pps) =>
        [(byte)(sps.Length >> 8), (byte)sps.Length, .. sps, 1, (byte)(pps.Length >> 8), (byte)pps.Length, .. pps];

    public static string Run(string testParent, string toolsRoot) => RunAsync(testParent, toolsRoot, false).GetAwaiter().GetResult();
    // The actual catalog scan must observe exactly one generated media leaf.
    // Keep the separate invented remux reference outside the authorized
    // source directory; retain it and its hash, never delete the reference.
    public static string RunCatalogFixture(string testParent,string toolsRoot) =>
        RunAsync(testParent,toolsRoot,false,true).GetAwaiter().GetResult();
    public static string RunInitialVariant(string testParent, string toolsRoot) => RunAsync(testParent, toolsRoot, true).GetAwaiter().GetResult();
    // Explicit invented-only path. The exact build package contains one
    // immutable generated clock fixture, never a user-selected media path.
    public static string RunOptionalEditorialClock(string testParent, string toolsRoot, string packageRoot) =>
        RunOptionalEditorialClockAsync(testParent, toolsRoot, packageRoot, false).GetAwaiter().GetResult();

    // Independent fixed larger generated fixture; the tiny source-proof case
    // remains the default and is never passed to NVENC.
    public static string RunOptionalEditorialClockGpu(string testParent, string toolsRoot, string packageRoot) =>
        RunOptionalEditorialClockAsync(testParent, toolsRoot, packageRoot, true).GetAwaiter().GetResult();

    static async Task<string> RunOptionalEditorialClockAsync(string testParent, string toolsRoot, string packageRoot, bool gpu)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException();
        testParent = Path.GetFullPath(testParent); toolsRoot = Path.GetFullPath(toolsRoot); packageRoot = Path.GetFullPath(packageRoot);
        using var parent = new Scope(testParent); using var package = new Scope(packageRoot);
        var drive = new DriveInfo(Path.GetPathRoot(testParent)!);
        Require(drive.DriveFormat == "NTFS" && drive.AvailableFreeSpace >= 1L << 30, "Isolated local NTFS scratch required.");
        Require(!testParent.Equals(toolsRoot, StringComparison.OrdinalIgnoreCase) &&
            !testParent.StartsWith(toolsRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            "Scratch cannot be inside pinned tool root.");
        string fixtureHash = gpu ? "4cfa11087e4137182c3c1c2742d4ae4e98599ccdb87feaca7eadcc1200fa4736" : "8b2d06908f0c698727b5c7487d4a3a930af797cad8dab69573babd45d27db915";
        string compressedHash = gpu ? "220e78ca25b193f57b6a1619ffa44f88a4b4b45c0a157e6087cb08c1694f3530" : "74bd5c7ded7b093111a7923bfc7cdaf7f3945f6e043f5ba0ce421367235ca7a0";
        string clockHash = gpu ? "441b985fada7e3135020cee8c0b69262e7d151b8b5995cef28747fc1eaf8b7a5" : "0c5cfcaa9246a10fd25910bedf97df59ec951d2f147391a9a9d023772de45919";
        const string clockPolicy = "discard-validated-progressive-avc-editorial-clock-v1";
        const int expectedFrames = 48;
        int expectedWidth = gpu ? 1920 : 128, expectedHeight = gpu ? 1080 : 72;
        int expandedBytes = gpu ? 4545857 : 141419, compressedBytes = gpu ? 4465774 : 129354;
        var bytes = new byte[expandedBytes];
        using (var pinned = package.Read(gpu ? "fixtures/optional-editorial-clock-gpu/invented.mkv.gz" : "fixtures/optional-editorial-clock/invented.mkv.gz"))
        {
            Require(pinned.Length == compressedBytes && Convert.ToHexStringLower(SHA256.HashData(pinned)) == compressedHash,
                "Exact packaged invented editorial fixture required.");
            pinned.Position = 0;
            using var compressed = new GZipStream(pinned, CompressionMode.Decompress, true);
            compressed.ReadExactly(bytes);
            Require(compressed.ReadByte() < 0 && Convert.ToHexStringLower(SHA256.HashData(bytes)) == fixtureHash,
                "Invented editorial fixture identity or expansion changed.");
        }
        var home = Path.Combine(testParent, "avc-editorial-clock-synthetic-" + Guid.NewGuid().ToString("N"));
        Require(!Directory.Exists(home) && !File.Exists(home), "Fixture directory collision.");
        Directory.CreateDirectory(home);
        using var homeScope = new Scope(home);
        var source = Directory.CreateDirectory(Path.Combine(home, "source")).FullName;
        var state = Directory.CreateDirectory(Path.Combine(home, "state")).FullName;
        var fixture = Path.Combine(source, "invented-clock.mkv");
        using (var copy = new FileStream(fixture, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { await copy.WriteAsync(bytes); copy.Flush(true); }
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var ct = deadline.Token;
        var checks = new List<string>();
        async Task Refused(Func<Task> action, string expected, string label)
        {
            try { await action(); }
            catch (IOException e) when (e.Message.Contains(expected, StringComparison.Ordinal))
            { checks.Add(label + ": " + e.Message); return; }
            throw new IOException("Expected refusal not observed: " + label);
        }
        try
        {
            var configuration = new WindowsWorkerConfiguration(state, [new("source", source, "source")]);
            var identity = await new WindowsMediaWorker(configuration).InspectAsync("source", "invented-clock.mkv", ct);
            Require(identity.Sha256 == fixtureHash && identity.Observation.Bytes == bytes.Length, "Invented source identity changed.");
            var review = new AvcUnspecifiedSourceReview(identity, 1, 1, ["eng"], [new(1, "eng", "main"), new(2, "eng", "subtitle")], true);
            var inspector = new WindowsAvcUnspecifiedSourceInspector(configuration, toolsRoot);
            var strict = new AvcReviewedPpsSourceReview(review, Algorithm);
            var optional = strict with { EditorialClockPolicy = clockPolicy };
            HashSet<string> Approve(AvcReviewedPpsSourceReview r) => [Digest(r)];
            await Refused(() => inspector.InspectAsync(review, ct), "unqualified timestamp", "strict v1 rejects invented embedded clocks");
            await Refused(() => inspector.InspectReviewedPpsAsync(strict, Approve(strict), ct), "unqualified timestamp", "default reviewed-PPS v2 rejects invented embedded clocks");
            await Refused(() => inspector.InspectReviewedPpsAsync(optional, Approve(strict), ct), "Exact locally approved", "strict v2 approval cannot authorize optional clocks");
            var forged = optional with { Review = review with { Source = identity with { Sha256 = new string('0',64) } } };
            await Refused(() => inspector.InspectReviewedPpsAsync(forged, Approve(forged), ct), "Pinned source changed", "forged approved source SHA refused");
            var proof = await inspector.InspectReviewedPpsAsync(optional, Approve(optional), ct);
            Require(proof.Algorithm == Algorithm && proof.ReviewSha256 == Digest(optional) &&
                proof.Core.Source == identity && proof.Core.Frames.Count == expectedFrames && proof.Core.Frames.EditorialClockFrames == expectedFrames &&
                proof.Core.VideoPackets.Count == expectedFrames && proof.Core.Container.VideoBlockCount == expectedFrames && proof.Core.Bitstream.Pictures == expectedFrames &&
                proof.Core.Container.Width == expectedWidth && proof.Core.Container.Height == expectedHeight &&
                proof.ContainerPps == proof.AnnexBPps && proof.ContainerEditorialClock is { } c &&
                c == proof.AnnexBEditorialClock && c.Policy == clockPolicy && c.Clocks == expectedFrames && c.TimeOffsetBits == 24 &&
                c.NumUnitsInTick == 1001 && c.TimeScale == 48000 && c.SemanticSha256 == clockHash &&
                proof.Core.CopiedPackets.Length == 2 && !proof.Executable && !proof.ArchiveEligible,
                "Invented optional clock proof does not match exact complete independently traced histories.");
            checks.Add($"{expectedFrames} matching decoded/packet/block/picture/clock records, exact independent signed offset history and copied packet evidence");
            Require(Hash(fixture) == fixtureHash && Directory.EnumerateFileSystemEntries(source).Count() == 1,
                "Invented original changed or proof created a media output.");
            checks.Add("invented original bytes unchanged, no candidate output");
            var result = Path.Combine(home, "evidence.json");
            Write(result, ExecutionContract.Serialize(new { passed = true, sourceCommit = QualificationProvenance.Commit,
                tree = QualificationProvenance.Tree, syntheticOnly = true, candidateExecution = false, archiveEligible = false,
                fixtureSha256 = fixtureHash, gpuFixture = gpu, checks, proof }));
            Console.WriteLine("PASS invented optional editorial clock source proof: " + result);
            return result;
        }
        catch (Exception error)
        {
            Write(Path.Combine(home, "failure.json"), ExecutionContract.Serialize(new { passed = false, sourceCommit = QualificationProvenance.Commit,
                tree = QualificationProvenance.Tree, syntheticOnly = true, fixtureSha256 = fixtureHash, checks,
                error = error.Message, inventedFilesUnchanged = Hash(fixture) == fixtureHash }));
            throw;
        }
    }

    static async Task<string> RunAsync(string testParent, string toolsRoot, bool initialVariant,bool catalogFixture=false)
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
                    "-x264-params", initialVariant ?
                        $"threads=1:weightp={n}:bframes=0:keyint=12:min-keyint=12:scenecut=0:repeat-headers=1:aud=1:sliced-threads=0:slices=4:nal-hrd=vbr:vbv-maxrate=30000:vbv-bufsize=30000:pic-struct=1:intra-refresh=1" :
                        $"threads=1:weightp={n}:bframes=0:keyint=24:min-keyint=24:scenecut=0:repeat-headers=1:aud=1:sliced-threads=0",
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
            var remux = Path.Combine(catalogFixture?home:source, "invented-remux.mkv");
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
                proof.ContainerPps.Transitions == 1 && proof.ContainerPps.VclNals == (initialVariant ? 192 : 48) &&
                proof.Core.CopiedPackets.Length == 2 && !proof.Executable && !proof.ArchiveEligible,
                "Invented v2 proof did not independently establish both PPS states and exact active configuration sequence.");
            checks.Add(initialVariant ?
                "48 matching frames/packets/pictures/Blocks; two validated PPS variants; one transition; 192 matching active PPS slice states (four per picture)" :
                "48 matching frames/packets/pictures/Blocks; two validated PPS variants; one transition; 48 matching active PPS slice states");
            AvcReviewedPpsSourceProof? shiftedProof = null;
            if (initialVariant)
            {
                // Second invented copy: the avcC header now declares the *second*
                // segment's legal PPS as baseline. First in-band PPS remains the
                // first segment's real weighted-prediction variant, before its
                // first VCL. Replace only the unique exact bounded header tuple,
                // never touching coded packets or the original invented fixture.
                byte[] sps0 = ParameterSet(paths[0], 7), sps1 = ParameterSet(paths[1], 7);
                byte[] pps0 = ParameterSet(paths[0], 8), pps1 = ParameterSet(paths[1], 8);
                Require(sps0.AsSpan().SequenceEqual(sps1) && pps0.Length == pps1.Length && !pps0.AsSpan().SequenceEqual(pps1),
                    "Invented fixture needs identical SPS and distinct same-size legal PPS variants.");
                byte[] oldTail = AvcConfigTail(sps0, pps0), newTail = AvcConfigTail(sps1, pps1);
                var configAt = bytes.AsSpan().IndexOf(oldTail);
                Require(configAt >= 0 && configAt < 65536 && bytes.AsSpan(configAt + oldTail.Length).IndexOf(oldTail) < 0,
                    "Invented avcC tuple must be unique and in bounded header.");
                newTail.CopyTo(bytes, configAt);
                var shifted = Path.Combine(source, "invented-initial-variant.mkv");
                using (var copy = new FileStream(shifted, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { await copy.WriteAsync(bytes, ct); copy.Flush(true); }
                hashes.Add(shifted, Hash(shifted));
                var shiftedIdentity = await new WindowsMediaWorker(configuration).InspectAsync("source", "invented-initial-variant.mkv", ct);
                var shiftedReview = review with { Source = shiftedIdentity };
                var shiftedV2Review = v2Review with { Review = shiftedReview };
                await Refused(() => inspector.InspectAsync(shiftedReview, ct), "v1 refuses initial in-band PPS variant");
                shiftedProof = await inspector.InspectReviewedPpsAsync(shiftedV2Review, Approve(shiftedV2Review), ct);
                string baseline0 = Convert.ToHexStringLower(SHA256.HashData(pps0)), baseline1 = Convert.ToHexStringLower(SHA256.HashData(pps1));
                Require(proof.ContainerPps.BaselinePpsSha256 == baseline0 && shiftedProof.ContainerPps.BaselinePpsSha256 == baseline1 &&
                    shiftedProof.Core.Container.PpsSha256 == baseline1 && shiftedProof.Core.Bitstream.PpsSha256 == baseline1 &&
                    shiftedProof.ContainerPps == shiftedProof.AnnexBPps && shiftedProof.ContainerPps.VariantCount == 2 &&
                    shiftedProof.ContainerPps.Transitions == 2 && shiftedProof.ContainerPps.VclNals == 192 &&
                    shiftedProof.ContainerPps.VariantSetSha256 == proof.ContainerPps.VariantSetSha256 &&
                    shiftedProof.ContainerPps.ActivePpsSequenceSha256 == proof.ContainerPps.ActivePpsSequenceSha256 &&
                    shiftedProof.ContainerPps.TransitionSha256 != proof.ContainerPps.TransitionSha256 &&
                    shiftedProof.Core.Container.VideoPayloadSha256 == proof.Core.Container.VideoPayloadSha256 &&
                    shiftedProof.Core.Bitstream.NonConfigNalSha256 == proof.Core.Bitstream.NonConfigNalSha256 &&
                    shiftedProof.Core.VideoPackets == proof.Core.VideoPackets && shiftedProof.Core.Frames == proof.Core.Frames &&
                    shiftedProof.Core.CopiedPackets.SequenceEqual(proof.Core.CopiedPackets),
                    "Initial variant must keep exact independent PPS state, raw payload, timeline and copied packet evidence.");
                checks.Add("initial in-band PPS differs legally from exact header baseline; two transitions, 192 active VCL states, unchanged raw packet and frame timeline evidence");
            }
            var v1Plan = new AvcUnspecifiedCandidateRequest(review, Digest(proof.Core), "protected-proof-bound-avc-unspecified-rf20-preview-v1",
                Guid.NewGuid().ToString("N"), "stage", true);
            await Refused(() => inspector.PrepareCandidateAsync(v1Plan, new HashSet<string> { Digest(v1Plan) }, ct), "v2 evidence cannot activate v1 candidate plan");
            Require(!Directory.EnumerateFileSystemEntries(stage).Any() && hashes.All(item => Hash(item.Key) == item.Value),
                "Invented files changed or v2 proof created stage output.");
            checks.Add("all invented source bytes unchanged; staging empty");
            var result = Path.Combine(home, "evidence.json");
            if (initialVariant)
                Write(result, ExecutionContract.Serialize(new { passed = true, sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
                    syntheticOnly = true, candidateExecution = false, archiveEligible = false, checks, proof, shiftedProof }));
            else Write(result, ExecutionContract.Serialize(new { passed = true, sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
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
