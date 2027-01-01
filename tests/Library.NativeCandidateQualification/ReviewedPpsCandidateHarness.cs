using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Companion;
using Library.Execution;

// Separate local qualification entry point. Generates ALL source media itself.
// No source paths, external candidate command, catalog or production activation.
public static class ReviewedPpsCandidateHarness
{
    const string Cpu = "protected-reviewed-pps-v2-1080-rf20-slow-v1";
    const string Gpu = "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1";
    const string Algorithm = "avc-unspecified-colour-reviewed-pps-whole-title-v2";
    static string Digest<T>(T value) => DerivedMedia.Digest(ExecutionContract.Serialize(value));
    static string Hash(string path) { using var f = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(f)); }
    static void Require(bool ok, string reason) { if (!ok) throw new IOException(reason); }
    static void Write(string path, string data)
    { using var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); f.Write(Encoding.UTF8.GetBytes(data)); f.Flush(true); }
    sealed class ProgressLog : IProgress<Rf20Progress>
    {
        readonly object gate = new();
        readonly List<Rf20Progress> values = [];
        public void Report(Rf20Progress value) { lock (gate) values.Add(value); }
        public Rf20Progress[] Read() { lock (gate) return values.ToArray(); }
    }
    public static string Run(string testParent, string toolsRoot, string profile) =>
        RunAsync(testParent, toolsRoot, profile).GetAwaiter().GetResult();

    static async Task<string> RunAsync(string testParent, string toolsRoot, string profile)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException();
        var id = profile switch { "CPU" => Cpu, "GPU" => Gpu, _ => throw new ArgumentException("Explicit CPU or GPU fixture profile required.") };
        testParent = Path.GetFullPath(testParent); toolsRoot = Path.GetFullPath(toolsRoot);
        Require(new DriveInfo(Path.GetPathRoot(testParent)!).AvailableFreeSpace >= (51L << 30),
            "Isolated NTFS test scratch with at least 51 GiB free required.");
        // Reuse exact existing generated source proof entry point. The preliminary
        // fixture checks strict-v1 refusal, v2 PPS history and unchanged source.
        var evidence = AvcReviewedPpsProofHarness.Run(testParent, toolsRoot);
        var home = Path.GetDirectoryName(evidence)!;
        using var homeScope = new Scope(home);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(evidence), new JsonDocumentOptions { MaxDepth = 64 });
        Require(doc.RootElement.GetProperty("passed").GetBoolean(), "Invented reviewed PPS source proof failed.");
        var sourceProof = doc.RootElement.GetProperty("proof").Deserialize<AvcReviewedPpsSourceProof>(ExecutionContract.Json)!;
        var source = Path.Combine(home, "source"); var fixture = Path.Combine(source, "invented.mkv");
        Require(sourceProof.Algorithm == Algorithm && sourceProof.Core.Source.RelativePath == "invented.mkv" &&
            sourceProof.Core.Source.Sha256 == Hash(fixture) && sourceProof.Core.Frames.Count == 48 && sourceProof.ContainerPps.VariantCount == 2,
            "Exact invented dynamic PPS proof missing.");
        var hashes = Directory.GetFiles(source).ToDictionary(path => path, Hash);
        var review = new AvcUnspecifiedSourceReview(sourceProof.Core.Source, 1, 1, ["eng"],
            [new(1, "eng", "main"), new(2, "eng", "subtitle")], true);
        var reviewV2 = new AvcReviewedPpsSourceReview(review, Algorithm);
        Require(Digest(reviewV2) == sourceProof.ReviewSha256, "Invented source review digest differs.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(20)); var ct = deadline.Token;
        var checks = new List<string>(); var log = new ProgressLog();
        ReviewedPpsCandidateResult? result = null;
        var configCount = 0;
        WindowsWorkerConfiguration Config(string label)
        {
            var tag = $"{++configCount}-{label}";
            var state = Directory.CreateDirectory(Path.Combine(home, tag + "-state")).FullName;
            var stage = Directory.CreateDirectory(Path.Combine(home, tag + "-stage")).FullName;
            return new(state, [new("source", source, "source"), new("stage", stage, "staging")]);
        }
        string Stage(WindowsWorkerConfiguration c) => c.Roots.Single(x => x.Id == "stage").Path;
        string Final(ReviewedPpsCandidateCommand c) =>
            $"{(c.Profile == Gpu ? "reviewed-pps-nvenc-cq24" : "reviewed-pps-rf20")}-{c.JobId}.mkv";
        string Intent(ReviewedPpsCandidateCommand c) => "reviewed-pps-" + c.JobId + ".candidate-intent.json";
        ReviewedPpsCandidateCommand Command() => new(reviewV2, Digest(sourceProof), Guid.NewGuid().ToString("N"), "stage", id, true);
        WindowsReviewedPpsCandidateWorker Worker(WindowsWorkerConfiguration c, ReviewedPpsCandidateCommand command,
            IProgress<Rf20Progress>? progress = null, Action<string>? checkpoint = null) =>
            new(c, toolsRoot, [Digest(command)], progress, checkpoint);
        async Task Refused(Func<Task> action, string label, string? expected = null)
        {
            try { await action(); }
            catch (Exception ex) when (ex is IOException or Win32Exception or ArgumentException)
            { Require(expected == null || ex.Message.Contains(expected, StringComparison.OrdinalIgnoreCase), label + " refused for unexpected reason: " + ex.Message); checks.Add(label + ": " + ex.Message); return; }
            throw new IOException("Expected refusal not observed: " + label);
        }
        async Task Cancelled(Func<Task> action, string label)
        {
            try { await action(); } catch (OperationCanceledException) { checks.Add(label); return; }
            throw new IOException("Expected cancellation not observed: " + label);
        }
        void Empty(WindowsWorkerConfiguration c) => Require(!Directory.EnumerateFileSystemEntries(Stage(c)).Any(), "Refusal touched staging.");
        Rf20CandidateCommand StrictCommand()
        {
            var plan = new SamplePlan(new(review.SourceCopyId, "stage", 1, review.OriginalLanguages, review.Tracks, true, true, DerivedMedia.EncodeMode),
                review.SourceAssetId, review.Source.Observation, sourceProof.Core.SelectedStreams, "invented-pinned", sourceProof.Core.StreamsSha256,
                Encoding: DerivedMedia.SdrEncoding);
            var worker = new WorkerCommand(1, Guid.NewGuid().ToString("N"), review.Source, "stage", plan);
            return new(worker, true, "protected-full-title-1080-rf20-slow-v1");
        }
        try
        {
            var c = Config("unapproved"); var command = Command();
            var wrongProfile = command with { Profile = id == Cpu ? Gpu : Cpu };
            await Refused(() => Worker(c, command).ExecuteAsync(wrongProfile, ct), "wrong-profile exact command approval refused", "exact locally approved");
            await Refused(() => Worker(c, command).ExecuteAsync(command with { ConfirmFullTitle = false }, ct), "changed confirmation approval refused", "exact locally approved");
            Empty(c);

            c = Config("forged-proof"); command = Command() with { SourceProofSha256 = new string('0',64) };
            await Refused(() => Worker(c, command).ExecuteAsync(command, ct), "approved forged source proof refused after pinned recomputation", "fresh pinned v2 source proof differs"); Empty(c);
            c = Config("forged-source"); command = Command() with { SourceReview = reviewV2 with { Review = review with { Source = review.Source with { Sha256 = new string('0',64) } } } };
            await Refused(() => Worker(c, command).ExecuteAsync(command, ct), "approved forged source SHA refused", "pinned source differs"); Empty(c);

            c = Config("collision"); command = Command();
            var collision = Path.Combine(Stage(c), Final(command) + ".partial");
            Write(collision, "invented pre-existing collision"); var collisionHash = Hash(collision);
            await Refused(() => Worker(c, command).ExecuteAsync(command, ct), "pre-existing partial collision refused", "unvalidated or interrupted candidate retained");
            Require(Hash(collision) == collisionHash && !File.Exists(Path.Combine(Stage(c), Final(command))), "Collision changed.");

            c = Config("cancel-before"); command = Command();
            using (var cancel = new CancellationTokenSource())
            { cancel.Cancel(); await Cancelled(() => Worker(c, command).ExecuteAsync(command, cancel.Token), "pre-cancel produced no staging"); } Empty(c);

            c = Config("cancel-reserved"); command = Command();
            using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                await Cancelled(() => Worker(c, command, checkpoint: phase => { if (phase == "reserved") cancel.Cancel(); })
                    .ExecuteAsync(command, cancel.Token), "cancellation after durable reservation stopped before encode");
            }
            Require(File.Exists(Path.Combine(c.StateRoot, Intent(command))), "Cancellation discarded durable reservation.");
            Empty(c);
            await Refused(() => Worker(c, command).ReconcileAsync(command, ct), "unvalidated cancellation cannot reconcile", "unvalidated or interrupted candidate retained"); Empty(c);
            var wrong = command with { Profile = id == Cpu ? Gpu : Cpu };
            await Refused(() => Worker(c, wrong).ExecuteAsync(wrong, ct), "same job different profile reservation refused", "candidate ID belongs to another immutable command");

            // Bidirectional source/asset/copy reservation tests under shared lease.
            c = Config("strict-reserved"); command = Command(); var strict = StrictCommand();
            Write(Path.Combine(c.StateRoot, "rf20-" + strict.ReviewedSource.JobId + ".candidate-intent.json"), ExecutionContract.Serialize(strict));
            await Refused(() => Worker(c, command).ExecuteAsync(command, ct), "existing strict candidate blocks v2 reservation", "strict candidate already reserves"); Empty(c);
            c = Config("v2-reserved"); command = Command(); strict = StrictCommand();
            Write(Path.Combine(c.StateRoot, Intent(command)), ExecutionContract.Serialize(command));
            await Refused(() => new WindowsRf20CandidateWorker(c, toolsRoot, [Digest(strict)]).ExecuteAsync(strict, ct),
                "existing v2 candidate blocks strict reservation", "reviewed-PPS candidate already reserves"); Empty(c);

            c = Config("validated-recovery"); command = Command();
            var second = Command(); var raced = false;
            var interrupted = false;
            var activeConfig = c; var activeCommand = command;
            var active = Worker(c, command, log, phase =>
            {
                if (phase == "reserved")
                {
                    try { Worker(activeConfig, second).ExecuteAsync(second, ct).GetAwaiter().GetResult(); }
                    catch (Exception e) when (e is IOException or Win32Exception) { raced = true; }
                    if (!raced) throw new IOException("Concurrent worker acquired the shared lease.");
                    Require(!File.Exists(Path.Combine(activeConfig.StateRoot, Intent(second))), "Concurrent worker acquired intent.");
                }
                if (phase == "validated") { interrupted = true; throw new IOException("Invented interruption after full validated checkpoint."); }
            });
            await Refused(() => active.ExecuteAsync(command, ct), "validated checkpoint interrupted", "invented interruption after full validated checkpoint");
            Require(interrupted && raced, "No verified checkpoint reached; encode/verification may have failed before publication.");
            checks.Add("interleaved distinct job refused by exclusive shared lease; no second reservation");
            var partial = Path.Combine(Stage(c), Final(command) + ".partial");
            var final = Path.Combine(Stage(c), Final(command));
            Require(File.Exists(partial) && !File.Exists(final) && new FileInfo(partial).Length > 0, "Validated interruption did not retain candidate-only partial.");
            var validatedHash = Hash(partial);
            result = await Worker(c, command, log).ReconcileAsync(command, ct);
            Require(!File.Exists(partial) && File.Exists(final) && Hash(final) == validatedHash && result.Sha256 == validatedHash &&
                result.CommandSha256 == Digest(command) && result.Profile == id && result.Source == review.Source &&
                Digest(result.SourceProof) == command.SourceProofSha256 && result.OutputProof.Core.Frames.Count == sourceProof.Core.Frames.Count &&
                result.OutputProof.Core.Frames.SemanticSha256 == sourceProof.Core.Frames.SemanticSha256 &&
                result.OutputProof.Core.CopiedPackets.SequenceEqual(sourceProof.Core.CopiedPackets) &&
                result.OutputProof.Core.Bitstream.RangeEvidence == "explicit-limited" &&
                result.OutputProof.Core.Bitstream.ColourTripletEvidence == "explicit-unspecified" &&
                !result.ArchiveEligible && !result.OutputProof.ArchiveEligible && !result.OutputProof.Executable,
                "Reconciled candidate receipt did not preserve full proof.");
            checks.Add("fully verified partial recovered to no-overwrite candidate; exact source/output hashes, frames, copied packets and explicit range/code2");
            var repeat = await Worker(c, command, log).ExecuteAsync(command, ct);
            Require(Digest(repeat) == Digest(result) && Hash(final) == validatedHash, "Completed command reran or modified output.");
            checks.Add("completed same command idempotent; no re-encode");
            // Explicit retained-output corruption test: only our invented candidate,
            // not the source; no automatic repairs or deletion of the altered output.
            using (var corrupt = new FileStream(final, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            { var originalByte = corrupt.ReadByte(); corrupt.Position = 0; corrupt.WriteByte((byte)(originalByte ^ 1)); corrupt.Flush(true); }
            var corruptHash = Hash(final);
            await Refused(() => Worker(c, command).ReconcileAsync(command, ct), "changed retained output refused on recovery", "retained candidate differs");
            Require(corruptHash != validatedHash && Hash(final) == corruptHash, "Corrupted candidate was overwritten/deleted.");

            var phases = log.Read();
            Require(phases.Any(p => p.Phase == "encoding") && phases.Any(p => p.Phase == "verify-inventory") &&
                phases.Any(p => p.Phase == "verify-frames") && phases.Any(p => p.Phase == "verify-packets") &&
                phases.Any(p => p.Phase == "verify-decode") && phases.Any(p => p.Phase == "verify-hashes") &&
                phases.Any(p => p.Phase == "candidate-ready" && p.CompletedMilestones == 11) &&
                phases.All(p => p.CompletedMilestones < 11 || p.Phase == "candidate-ready") &&
                phases.Where(p => p.Phase != "encoding").All(p => p.FramesEncoded == null && p.FramesPerSecond == null && p.EncodeEtaSeconds == null),
                "Invalid progress or premature completion.");
            checks.Add("truthful phase milestones/encoding-only telemetry; only ready reports 11/11");
            Require(hashes.All(item => Hash(item.Key) == item.Value), "Invented source changed during candidate testing.");
            checks.Add("all generated source files unchanged");
            var receipt = Path.Combine(home, "candidate-worker-" + profile + "-evidence.json");
            Write(receipt, ExecutionContract.Serialize(new { passed = true, profile, sourceCommit = QualificationProvenance.Commit,
                tree = QualificationProvenance.Tree, syntheticOnly = true, production = false, archiveEligible = false,
                checks, result, progress = phases, corruptedOutputRetained = true }));
            Console.WriteLine("PASS invented reviewed-PPS candidate worker " + profile + ": " + receipt); return receipt;
        }
        catch (Exception e)
        {
            Write(Path.Combine(home, "candidate-worker-" + profile + "-failure.json"), ExecutionContract.Serialize(new {
                passed = false, profile, sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
                syntheticOnly = true, checks, result, error = e.Message, progress = log.Read(),
                inventedSourceUnchanged = hashes.All(item => File.Exists(item.Key) && Hash(item.Key) == item.Value) }));
            throw;
        }
    }
}
