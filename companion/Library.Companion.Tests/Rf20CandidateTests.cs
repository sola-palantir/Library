using System.Text;
using System.Text.Json;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;

public class Rf20CandidateTests
{
    const string Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    static JsonElement Probe(string range = "tv", string transfer = "bt709", int width = 1920)
    {
        return JsonSerializer.SerializeToElement(new {
            streams = new object[] {
                new { index = 0, codec_type = "video", codec_name = "h264", pix_fmt = "yuv420p", color_range = range,
                    color_space = "bt709", color_primaries = "bt709", color_transfer = transfer, width, height = 1080,
                    field_order = "progressive", r_frame_rate = "24/1", sample_aspect_ratio = "1:1", disposition = new { } },
                new { index = 1, codec_type = "audio", codec_name = "dts", disposition = new { @default = 1 } },
                new { index = 2, codec_type = "audio", codec_name = "dts", disposition = new { } },
                new { index = 3, codec_type = "subtitle", codec_name = "hdmv_pgs_subtitle", disposition = new { forced = 1 } }
            },
            format = new { format_name = "matroska", duration = "120" },
            chapters = Array.Empty<object>()
        });
    }
    static Rf20CandidateCommand Command(JsonElement? probe = null)
    {
        var source = new WorkerSource("source", "synthetic.mkv", new(1 << 20, 10, "fixture"), Hash);
        var request = new SampleRequest(1, "stage", 8, ["jpn"], [new(1, "jpn", "main"), new(2, "jpn", "commentary"), new(3, "eng", "subtitle")], true, true, DerivedMedia.EncodeMode);
        var actual = probe ?? Probe();
        var plan = new SamplePlan(request, 1, source.Observation, DerivedMedia.Select(actual, request),
            "verified fixture", DerivedMedia.ProbeSignature(actual), Encoding: DerivedMedia.SdrEncoding);
        return new(new(1, Guid.NewGuid().ToString("N"), source, "stage", plan), true, Rf20CandidatePolicy.Profile);
    }
    static HashSet<string> Approval(Rf20CandidateCommand command) => [Rf20CandidatePolicy.Digest(command)];

    [Fact]
    public void ExistingSampleContractAndNativeEnvelopeStayUnchanged()
    {
        var command = Command();
        ExecutionContract.Validate(command.ReviewedSource);
        Assert.Equal(22, command.ReviewedSource.Plan.Encoding!.Crf);
        Assert.Equal(268435456, ExecutionContract.MaximumOutputBytes);
        NativeProcessLimits.Sample.Validate();
        Assert.Throws<ArgumentException>(NativeProcessLimits.FullTitle.Validate);
        NativeProcessLimits.FullTitle.ValidateFullTitle();
        Assert.Throws<ArgumentException>((NativeProcessLimits.FullTitle with { CpuRate = 10000 }).ValidateFullTitle);
    }

    [Fact]
    public void OnlyExactLocalApprovalBindsSourceAndTrackPlan()
    {
        var command = Command();
        var approved = Approval(command);
        Rf20CandidatePolicy.Validate(command, approved);
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.Validate(command, new HashSet<string>()));
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.Validate(command with { ConfirmFullTitle = false }, approved));
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.Validate(command with { Profile = "other" }, approved));
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.Validate(command with { ReviewedSource = command.ReviewedSource with { Source = command.ReviewedSource.Source with { Sha256 = new string('b', 64) } } }, approved));
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.Validate(command with { ReviewedSource = command.ReviewedSource with { Plan = command.ReviewedSource.Plan with { Streams = [.. command.ReviewedSource.Plan.Streams.Reverse()] } } }, approved));
    }

    [Fact]
    public void UnknownAndUnqualifiedColorNeverFallBack()
    {
        var command = Command();
        Rf20CandidatePolicy.CheckSource(command, Probe());
        Assert.Throws<ArgumentException>(() => Rf20CandidatePolicy.CheckSource(command, Probe("unknown")));
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.CheckSource(Command(Probe("pc")), Probe("pc")));
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.CheckSource(Command(Probe(transfer: "unknown")), Probe(transfer: "unknown")));
        Assert.Throws<ArgumentException>(() => Rf20CandidatePolicy.CheckSource(command, Probe(transfer: "smpte2084")));
        Assert.Throws<ArgumentException>(() => Rf20CandidatePolicy.CheckSource(command, Probe(width: 3840)));
    }

    [Fact]
    public void FullTitleEncodeMapsOnlyApprovedStreamsAndUsesSeekableInheritedDescriptor()
    {
        var command = Command();
        var args = Rf20CandidatePolicy.Arguments(command);
        Assert.Equal("20", args[Array.IndexOf(args, "-crf:v:0") + 1]);
        Assert.Equal("slow", args[Array.IndexOf(args, "-preset:v:0") + 1]);
        Assert.Equal("tv", args[Array.IndexOf(args, "-color_range") + 1]);
        Assert.Equal("pools=6:frame-threads=2:range=limited:log-level=warning", args[Array.IndexOf(args, "-x265-params") + 1]);
        Assert.Equal("4", args[Array.IndexOf(args, "-threads") + 1]);
        Assert.Equal("copy", args[Array.IndexOf(args, "-c") + 1]);
        Assert.Equal("0", args[Array.IndexOf(args, "-map_chapters") + 1]);
        Assert.Contains("0:0", args); Assert.Contains("0:1", args); Assert.Contains("0:3", args);
        Assert.DoesNotContain("0:2", args);
        Assert.DoesNotContain("-t", args); Assert.DoesNotContain("-vf", args); Assert.DoesNotContain("-live", args);
        Assert.DoesNotContain("file", args); Assert.Equal("fd:", args[^1]);
        Assert.Equal(command.ReviewedSource.Source.Observation.Bytes.ToString(), args[Array.IndexOf(args, "-fs") + 1]);
    }

    [Theory]
    [InlineData(Rf20CandidatePolicy.GpuCq24, "24")]
    [InlineData(Rf20CandidatePolicy.GpuCq25, "25")]
    [InlineData(Rf20CandidatePolicy.GpuCq26, "26")]
    public void NvencCandidateProfileIsBoundAndCannotOverrideSourceProtection(string profile, string cq)
    {
        var cpu = Command();
        var gpu = cpu with { Profile = profile };
        Assert.NotEqual(Rf20CandidatePolicy.Digest(cpu), Rf20CandidatePolicy.Digest(gpu));
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.Validate(gpu, Approval(cpu)));
        Rf20CandidatePolicy.Validate(gpu, Approval(gpu));
        Assert.StartsWith($"nvenc-cq{cq}-", Rf20CandidatePolicy.Destination(gpu));
        var args = Rf20CandidatePolicy.Arguments(gpu);
        string Value(string option) => args[Array.IndexOf(args, option) + 1];
        Assert.Equal("hevc_nvenc", Value("-c:v:0"));
        Assert.Equal("p7", Value("-preset:v:0"));
        Assert.Equal("hq", Value("-tune:v:0"));
        Assert.Equal("vbr", Value("-rc:v:0"));
        Assert.Equal(cq, Value("-cq:v:0"));
        Assert.Equal("0", Value("-b:v:0"));
        Assert.Equal("copy", Value("-c"));
        Assert.Equal("passthrough", Value("-fps_mode:v:0"));
        Assert.DoesNotContain("-crf:v:0", args);
        Assert.DoesNotContain("-x265-params", args);
        Assert.Equal("fd:", args[^1]);
        Assert.Throws<ArgumentException>(() => Rf20CandidatePolicy.CheckSource(gpu, Probe(transfer: "smpte2084")));
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.CheckSource(Command(Probe(transfer: "unknown")) with { Profile = profile }, Probe(transfer: "unknown")));
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.Validate(gpu with { Profile = "protected-full-title-1080-nvenc-p7-hq-cq27-v1" }, Approval(gpu with { Profile = "protected-full-title-1080-nvenc-p7-hq-cq27-v1" })));
    }

    [Fact]
    public void NativeFailureIncludesPhaseSignedExitAndBoundedSanitizedStderr()
    {
        var run = new NativeProcessEvidence(1, unchecked((uint)-13), 0, 0, 0,
            "Permission denied\0\u001b" + new string('x', 2048));
        var message = WindowsRf20CandidateWorker.NativeFailure("encoding", run);
        Assert.Contains("during encoding (exit -13)", message);
        Assert.Contains("Permission denied", message);
        Assert.DoesNotContain('\0', message);
        Assert.DoesNotContain('\u001b', message);
        Assert.True(message.Length < 1200);
    }

    static JsonElement Video => Probe().GetProperty("streams")[0];
    static string Frame(string time, string range = "tv") =>
        $"frame|best_effort_timestamp_time={time}|width=1920|height=1080|pix_fmt=yuv420p|sample_aspect_ratio=1:1|interlaced_frame=0|color_range={range}|color_space=bt709|color_primaries=bt709|color_transfer=bt709";
    static string Packet(int index, string time, string hash = Hash) =>
        $"packet|stream_index={index}|pts_time={time}|dts_time={time}|duration_time=0.020000|size=1024|data_hash=SHA256:{hash}\n";
    static Rf20StreamProof[] Proof(Rf20CandidateCommand command, string evidence, bool output, bool frames)
    {
        using var sink = new Rf20EvidenceSink(command.ReviewedSource.Plan.Streams, output, frames, Video, [0, 1, 2, 3]);
        // Exercise boundaries in the middle of fields and rows.
        var bytes = Encoding.UTF8.GetBytes(evidence);
        for (var i = 0; i < bytes.Length; i += 7) sink.Write(bytes.AsSpan(i, Math.Min(7, bytes.Length - i)));
        return sink.Complete();
    }

    [Fact]
    public void WholeTitleFramesMatchExactCountAndTimingAndRejectChangingMetadata()
    {
        var command = Command();
        var first = Frame("0.000000"); var second = Frame("0.042000");
        var proof = Proof(command, first + "\n" + second + "\n", false, true);
        Assert.Equal(2L, proof.Single().Count);
        Assert.Equal(proof, Proof(command, first + "|side_data_type=H.26[45] User Data Unregistered SEI message\n" + second + "\n", true, true));
        Assert.NotEqual(proof.Single(), Proof(command, first + "\n", true, true).Single());
        Assert.NotEqual(proof.Single(), Proof(command, first + "\n" + Frame("0.043000") + "\n", true, true).Single());
        Assert.Throws<IOException>(() => Proof(command, first + "\n" + first + "\n", true, true));
        Assert.Throws<IOException>(() => Proof(command, first + "\n" + Frame("0.042000", "pc") + "\n", false, true));
        Assert.Throws<IOException>(() => Proof(command, first + "|side_data_type=HDR Dynamic Metadata\n", true, true));
        Assert.Throws<IOException>(() => Proof(command, first.Replace("width=1920", "width=1280") + "\n", false, true));
        Assert.Throws<IOException>(() => Proof(command, first, true, true));
    }

    [Fact]
    public void CopiedPacketsCompareMappedStreamsPayloadTimingAndOrder()
    {
        var command = Command();
        var source = Proof(command, Packet(1, "0.0") + Packet(2, "0.0") + Packet(1, "0.02") + Packet(3, "1.0"), false, false);
        var output = Proof(command, Packet(1, "0.0") + Packet(1, "0.02") + Packet(2, "1.0"), true, false);
        Assert.Equal(source, output);
        Assert.False(source.SequenceEqual(Proof(command, Packet(1, "0.0") + Packet(2, "1.0"), true, false)));
        Assert.False(source.SequenceEqual(Proof(command, Packet(1, "0.0") + Packet(1, "0.02", new string('b', 64)) + Packet(2, "1.0"), true, false)));
        Assert.False(source.SequenceEqual(Proof(command, Packet(1, "0.02") + Packet(1, "0.0") + Packet(2, "1.0"), true, false)));
        Assert.Throws<IOException>(() => Proof(command, Packet(3, "1.0"), true, false));
        Assert.Throws<IOException>(() => Proof(command, Packet(17, "1.0"), false, false));
        Assert.Throws<IOException>(() => Proof(command, Packet(2, "1.0"), true, false));
        Assert.Throws<IOException>(() => Proof(command, Packet(1, "0.0").Replace("size=1024", "size=-1"), true, false));
        Assert.Throws<IOException>(() => Proof(command, new string('a', 4097), true, false));
    }

    [Fact]
    public void CandidateReceiptIsNeverArchiveEligibleAndMustBindExactEvidence()
    {
        var command = Command();
        var review = command.ReviewedSource;
        var result = new Rf20CandidateResult(Rf20CandidatePolicy.Digest(command), review.Source, review.TargetRootId,
            Rf20CandidatePolicy.Destination(command), new(10, 1, "candidate"), Hash, new(0, 10, Hash), [new(1, 10, Hash), new(3, 0, Hash)],
            NativeMediaProcessor.FfmpegSha256, NativeMediaProcessor.FfprobeSha256, 1024);
        Rf20CandidatePolicy.Match(command, result);
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.Match(command, result with { ArchiveEligible = true }));
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.Match(command, result with { Output = result.Output with { Bytes = review.Source.Observation.Bytes + 1 } }));
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.Match(command, result with { CopiedStreams = [new(1, 0, Hash), new(3, 0, Hash)] }));
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.Match(command, result with { RelativePath = "other.mkv" }));
    }
    // Windows-only synthetic filesystem tests. No real media or native tools
    // needed: the fixture exercises checkpoint/recovery, never encoding.
    sealed class NativeFixture : IDisposable
    {
        readonly string root = Path.Combine(Path.GetTempPath(), "library-rf20-" + Guid.NewGuid().ToString("N"));
        public string State { get; }
        public string Stage { get; }
        public string SourceFile { get; }
        public WindowsWorkerConfiguration Config { get; }
        public Rf20CandidateCommand Candidate { get; }
        public string Final => Path.Combine(Stage, Rf20CandidatePolicy.Destination(Candidate));
        public string Partial => Final + ".partial";
        public NativeFixture()
        {
            State = Path.Combine(root, "state"); Stage = Path.Combine(root, "stage");
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(State); Directory.CreateDirectory(Stage); Directory.CreateDirectory(source);
            SourceFile = Path.Combine(source, "synthetic.mkv"); File.WriteAllBytes(SourceFile, new byte[128]);
            using var scope = new Scope(source); using var stream = scope.Read("synthetic.mkv");
            var observation = WindowsPublication.Observe(stream);
            var original = new WorkerSource("source", "synthetic.mkv", observation, Digest(File.ReadAllBytes(SourceFile)));
            var command = Command();
            Candidate = command with { ReviewedSource = command.ReviewedSource with { Source = original, Plan = command.ReviewedSource.Plan with { SourceObservation = observation } } };
            Config = new(State, [new("source", source, "source"), new("stage", Stage, "staging")]);
        }
        static string Digest(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        public WindowsRf20CandidateWorker Worker(Action<string>? checkpoint = null) => new(Config, Path.Combine(root, "nonexistent-tools"), Approval(Candidate), checkpoint: checkpoint);
        public void Reserve(bool validated)
        {
            using var scope = new Scope(State); using var stage = new Scope(Stage);
            var journal = new WorkerJournal(scope); var name = "rf20-" + Candidate.ReviewedSource.JobId;
            journal.Write(name + ".candidate-intent.json", Candidate);
            var synthetic = new byte[] { 2, 4, 6, 8 };
            using var file = WindowsPublication.Open(stage, Path.GetFileName(Partial));
            file.Write(synthetic); file.Flush(true);
            if (validated)
            {
                var review = Candidate.ReviewedSource;
                var result = new Rf20CandidateResult(Rf20CandidatePolicy.Digest(Candidate), review.Source, review.TargetRootId,
                    Path.GetFileName(Final), WindowsPublication.Observe(file, true), Digest(synthetic), new(0, 2, Hash),
                    [new(1, 2, Hash), new(3, 0, Hash)], NativeMediaProcessor.FfmpegSha256, NativeMediaProcessor.FfprobeSha256, 1024);
                journal.Write(name + ".candidate-validated.json", result);
            }
        }
        public void Dispose() => Directory.Delete(root, true);
    }

    [Fact]
    public async Task NativeCandidateRecoveryNeverReencodesOrOverwrites()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new NativeFixture();
        fixture.Reserve(true);
        Assert.True(File.Exists(fixture.Partial));
        await Assert.ThrowsAsync<IOException>(() => fixture.Worker(point => { if (point == "published") throw new IOException("simulated interruption"); }).ReconcileAsync(fixture.Candidate, default));
        Assert.False(File.Exists(fixture.Partial)); Assert.True(File.Exists(fixture.Final));
        var result = await fixture.Worker().ReconcileAsync(fixture.Candidate, default);
        Assert.False(result.ArchiveEligible); Assert.Equal(new byte[] { 2, 4, 6, 8 }, File.ReadAllBytes(fixture.Final));
        File.WriteAllBytes(fixture.Final, [9, 9, 9, 9]);
        await Assert.ThrowsAsync<IOException>(() => fixture.Worker().ReconcileAsync(fixture.Candidate, default));
        Assert.Equal(new byte[] { 9, 9, 9, 9 }, File.ReadAllBytes(fixture.Final));
        Assert.Equal(new byte[128], File.ReadAllBytes(fixture.SourceFile));
    }

    [Fact]
    public async Task NativeCandidateCollisionUnvalidatedPartialAndCancellationStayUntouched()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new NativeFixture();
        fixture.Reserve(false); File.WriteAllBytes(fixture.Final, [7]);
        await Assert.ThrowsAsync<IOException>(() => fixture.Worker().ExecuteAsync(fixture.Candidate, default));
        await Assert.ThrowsAsync<IOException>(() => fixture.Worker().ReconcileAsync(fixture.Candidate, default));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Worker().ExecuteAsync(fixture.Candidate, cancelled.Token));
        Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(fixture.Final));
        Assert.Equal(new byte[] { 2, 4, 6, 8 }, File.ReadAllBytes(fixture.Partial));
        Assert.Equal(new byte[128], File.ReadAllBytes(fixture.SourceFile));
    }

    [Fact]
    public async Task NativeCandidateChangedSourceStopsBeforePublication()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new NativeFixture();
        fixture.Reserve(true); File.WriteAllBytes(fixture.SourceFile, [3]);
        await Assert.ThrowsAsync<IOException>(() => fixture.Worker().ReconcileAsync(fixture.Candidate, default));
        Assert.False(File.Exists(fixture.Final)); Assert.Equal(new byte[] { 2, 4, 6, 8 }, File.ReadAllBytes(fixture.Partial));
        Assert.Equal(new byte[] { 3 }, File.ReadAllBytes(fixture.SourceFile));
    }

    [Fact]
    public void SeekableOutputGrantsOnlyFileReadAttributesBeyondPipeWrite()
    {
        Assert.Equal(0x120116u, NativeProcess.PipeOutputAccess);
        Assert.Equal(0x120196u, NativeProcess.SeekableOutputAccess);
        Assert.Equal(0x80u, NativeProcess.PipeOutputAccess ^ NativeProcess.SeekableOutputAccess);
        Assert.Equal(0u, NativeProcess.SeekableOutputAccess & 0x10001u); // No DELETE or FILE_READ_DATA.
    }

    [Fact]
    public async Task NativeCandidateDirectDescriptorWritesAndBoundsSyntheticStdout()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new NativeFixture();
        using var source = new Scope(Path.GetDirectoryName(fixture.SourceFile)!);
        using var stage = new Scope(fixture.Stage);
        using var input = source.Read("synthetic.mkv");
        var exe = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        string[] args = ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "[Console]::Out.Write('RF20');[Console]::Out.Flush()"];
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using (var output = WindowsPublication.Open(stage, "native-stdout.partial"))
        {
            // The fixed, invented test string exercises a real inherited disk
            // descriptor. No shell or arbitrary command is used by media code.
            var run = await NativeProcess.RunFullTitle(exe, args, input, Stream.Null, 64, ct.Token, output);
            Assert.Equal(0u, run.ExitCode);
            output.Position = 0;
            using var reader = new StreamReader(output, leaveOpen: true);
            Assert.Equal("RF20", (await reader.ReadToEndAsync(ct.Token)).Trim());
            Assert.Equal(output.Length, run.OutputBytes);
        }
        using (var output = WindowsPublication.Open(stage, "native-overflow.partial"))
        {
            await Assert.ThrowsAsync<IOException>(() => NativeProcess.RunFullTitle(exe, args,
                input, Stream.Null, 2, ct.Token, output));
            Assert.True(output.Length > 2); // oversized partial retained, never published
        }
    }

    [Fact]
    public async Task NativeCandidateLiveMonitorDoesNotResetChildWriteOffset()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new NativeFixture();
        using var source = new Scope(Path.GetDirectoryName(fixture.SourceFile)!);
        using var stage = new Scope(fixture.Stage);
        using var input = source.Read("synthetic.mkv");
        using var output = WindowsPublication.Open(stage, "offset-regression.partial");
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var exe = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        // Multiple separated flushes force monitor ticks after an initial write.
        // The old FileStream handle getter rewound the inherited descriptor to
        // offset zero; 'tail' then overwrote 'head'. This proves the mechanism
        // without needing FFmpeg installed on the CI machine.
        // Direct CLR delay avoids PowerShell cmdlet/module loading under the
        // intentionally stripped child environment. The original cmdlet-only
        // fixture stalled after 'head' on hosted Windows, while the CLR delay
        // passed the exact same live monitor assertions.
        const string delay = "[System.Threading.Thread]::Sleep(1500)";
        string[] args = ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
            "[Console]::Out.Write('head');[Console]::Out.Flush();" + delay + ";[Console]::Out.Write('tail');[Console]::Out.Flush()"];
        var positiveTicks = 0;
        var samples = new List<string>();
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        NativeProcessEvidence result;
        try
        {
            result = await NativeProcess.RunFullTitle(exe, args, input, Stream.Null, 64, ct.Token, output,
                bytes =>
                {
                    if (bytes > 0) Interlocked.Increment(ref positiveTicks);
                    lock (samples) { if (samples.Count < 128) samples.Add($"{elapsed.ElapsedMilliseconds}ms={bytes}B"); }
                });
        }
        catch (OperationCanceledException ex)
        {
            lock (samples)
                throw new IOException($"Synthetic offset monitor timeout after {elapsed.ElapsedMilliseconds}ms; delay={delay}; final bytes={output.Length}; ticks={positiveTicks}; samples={string.Join(",", samples)}", ex);
        }
        Assert.Equal(0u, result.ExitCode);
        Assert.True(positiveTicks >= 2, "Expected multiple live size observations after the first flush.");
        Assert.Equal(8L, result.OutputBytes);
        output.Position = 0;
        using var reader = new StreamReader(output, leaveOpen: true);
        Assert.Equal("headtail", await reader.ReadToEndAsync(ct.Token));
    }

}
