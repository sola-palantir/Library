using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Api;
using Library.Companion;
using Library.Execution;
using Microsoft.Data.Sqlite;

// Invented-only, no listener, no server process or production registration.
// The single local process holds an ephemeral signing key and an isolated
// queue. The real Windows worker must create and independently reverify the
// complete candidate before the signed receipt is quarantined.
internal static class NativeReceiptQualification
{
    private const string InvocationAlgorithm = "reviewed-pps-local-full-title-invocation-v1";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static string Id() => Guid.NewGuid().ToString("N");
    private static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }
    private static string Digest<T>(T value) => NativeReceiptRoundtrip.Digest(value);
    private static void Require([DoesNotReturnIf(false)] bool ok, string reason)
    {
        if (!ok) throw new IOException(reason);
    }
    private static void WriteNew(string path, string text)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(Utf8.GetBytes(text)); file.Flush(true);
    }
    private static string Absolute(string path)
    {
        Require(Path.IsPathFullyQualified(path), "Explicit absolute local scratch/tool paths required.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        Require(Path.GetPathRoot(full) != full && !full.StartsWith(@"\\") && full.Length >= 4 &&
            char.IsAsciiLetter(full[0]) && full[1] == ':' && full[2] == '\\' &&
            !full[3..].Contains(':') && !full.Contains('/'), "Local non-root Windows drive path required.");
        return full;
    }
    private static bool Overlaps(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase) ||
        a.StartsWith(b + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
        b.StartsWith(a + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    // Resolve actual local NTFS volume paths while the original Scope
    // handles are alive. Refuse drive-letter/short-name aliases before the
    // generated fixture or any worker output can be created.
    private static string PhysicalDirectory(string root)
    {
        Require(new DriveInfo(Path.GetPathRoot(root)!).DriveFormat=="NTFS","Local NTFS root required.");
        using var handle=CreateFile(root,0,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
        if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
        var buffer=new StringBuilder(32768);
        uint count=GetFinalPathNameByHandle(handle,buffer,(uint)buffer.Capacity,1);
        if(count==0)throw new Win32Exception(Marshal.GetLastWin32Error());
        Require(count<buffer.Capacity && buffer.ToString().StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase),
            "Canonical local volume physical path required.");
        return buffer.ToString().TrimEnd('\\');
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle,StringBuilder path,uint size,uint flags);

    private static Dictionary<string, string> Files(string root)
    {
        var paths = Directory.GetFiles(root);
        Require(paths.Length <= 64 && !Directory.EnumerateDirectories(root).Any(), "Invented fixture file count or structure differs.");
        return paths.ToDictionary(file => Path.GetFileName(file), Hash, StringComparer.Ordinal);
    }
    private static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(item => b.TryGetValue(item.Key, out var hash) && hash == item.Value);

    // Synchronous persistence of actual observed native status only. Sample
    // exact boundary observations so a fast fixture does not invent telemetry
    // or spend most of its runtime writing progress transactions.
    private sealed class Progress(NativeCandidateQueueStore store, NativeCandidateClaimReceipt claim) : IProgress<Rf20Progress>
    {
        private readonly List<NativeCandidateProgress> values = [];
        private long sequence;
        public NativeCandidateProgress[] Read() => values.ToArray();
        public void Report(Rf20Progress value)
        {
            if (value.Phase is not ("hashing-source" or "candidate-ready")) return;
            Require(values.Count < 2, "Unexpected duplicate initial/final native progress phase.");
            var progress = new NativeCandidateProgress(++sequence, value.Phase, value.CandidateBytes, value.MaximumBytes,
                value.CompletedMilestones, value.TotalMilestones, value.FramesEncoded, value.TotalFrames,
                value.FramesPerSecond, value.EncodeEtaSeconds);
            var state = store.ReportProgress(claim.JobId, claim.ClaimId, claim.WorkerId, progress, DateTimeOffset.UtcNow);
            Require(state.State.Status == "running" && state.Progress == progress, "Native observation unexpectedly released the active queue claim.");
            values.Add(progress);
            Console.WriteLine($"Observed {progress.Phase}: {progress.CompletedMilestones}/{progress.TotalMilestones}");
        }
    }
    private static void AssertSlot(string database, string job)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        using var connection = new SqliteConnection(cs.ConnectionString); connection.Open();
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT job_id FROM active_slot WHERE slot=1";
        Require(query.ExecuteScalar() is string id && id == job, "Active slot must remain reserved by quarantined claim.");
    }

    public static async Task<int> Main(string[] args)
    {
        if (args.Length is not (2 or 3) || args.Length == 3 && args[2] is not ("CPU" or "GPU"))
        {
            Console.Error.WriteLine("Usage: NativeReceiptQualification <isolated NTFS test parent> <pinned native tools root> [CPU|GPU]");
            return 2;
        }
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException("Windows x64 only.");
        string parent = Absolute(args[0]), tools = Absolute(args[1]);
        string label = args.Length == 3 ? args[2] : "CPU";
        string profile = label == "CPU" ? ReviewedPpsCandidateContract.Cpu : ReviewedPpsCandidateContract.Gpu;
        using var parentScope = new Scope(parent);
        using var toolScope = new Scope(tools);
        Require(!Overlaps(parent, tools) && !Overlaps(PhysicalDirectory(parentScope.Root),PhysicalDirectory(toolScope.Root)),
            "Isolated test parent and pinned tool root must not overlap physically.");
        var drive = new DriveInfo(Path.GetPathRoot(parent)!);
        Require(drive.DriveFormat == "NTFS" && drive.AvailableFreeSpace >= 51L << 30, "Local NTFS scratch with 51 GiB free required.");
        string? home = null;
        var checks = new List<string>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(25));
        var ct = timeout.Token;
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; timeout.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            // Generate exact two-segment dynamic-PPS AVC/PCM/SRT. This helper
            // has its own pinned generator and strict source-proof checks.
            var sourceEvidence = AvcReviewedPpsProofHarness.Run(parent, tools);
            home = Path.GetDirectoryName(sourceEvidence)!;
            using var homeScope = new Scope(home);
            Require(new FileInfo(sourceEvidence).Length is > 0 and <= 131072, "Bounded generated source proof required.");
            using var doc = JsonDocument.Parse(File.ReadAllBytes(sourceEvidence), new JsonDocumentOptions { MaxDepth = 64 });
            Require(doc.RootElement.GetProperty("passed").GetBoolean(), "Invented source proof failed.");
            var proof = doc.RootElement.GetProperty("proof").Deserialize<AvcReviewedPpsSourceProof>(ExecutionContract.Json)!;
            string source = Path.Combine(home, "source");
            string fixture = Path.Combine(source, "invented.mkv");
            Require(proof.Algorithm == ReviewedPpsCandidateContract.SourceAlgorithm && proof.Core.Source.RelativePath == "invented.mkv" &&
                proof.Core.Source.RootId == "source" && proof.Core.Source.Sha256 == Hash(fixture) && proof.Core.Frames.Count == 48 &&
                proof.ContainerPps.VariantCount == 2 && proof.ContainerPps == proof.AnnexBPps && !proof.ArchiveEligible && !proof.Executable,
                "Exact freshly generated dynamic PPS proof required.");
            var sourceFiles = Files(source);
            var review = new AvcUnspecifiedSourceReview(proof.Core.Source, 1, 1, ["eng"], [new(1,"eng","main"),new(2,"eng","subtitle")], true);
            var reviewV2 = new AvcReviewedPpsSourceReview(review, ReviewedPpsCandidateContract.SourceAlgorithm);
            Require(Digest(reviewV2) == proof.ReviewSha256, "Generated exact source review changed.");
            checks.Add("generated whole-title reviewed PPS proof: 48 frames, two variants, original bytes preserved");

            string state = Path.Combine(home, "receipt-worker-state"), stage = Path.Combine(home, "receipt-worker-stage");
            Require(!Directory.Exists(state) && !Directory.Exists(stage), "Fresh isolated worker roots required.");
            Directory.CreateDirectory(state); Directory.CreateDirectory(stage);
            using var stateScope = new Scope(state); using var stageScope = new Scope(stage);
            var configuration = new WindowsWorkerConfiguration(state, [new("source", source, "source"), new("stage", stage, "staging")]);
            var command = new ReviewedPpsCandidateCommand(reviewV2, Digest(proof), Id(), "stage", profile, true);
            string commandSha256 = ReviewedPpsCandidateContract.Digest(command);
            var invocation = new NativeReceiptLocalInvocation(configuration, command, tools);
            string invocationPath = Path.Combine(home, "receipt-invocation.json");
            WriteNew(invocationPath, ExecutionContract.Serialize(invocation));
            string invocationBytesSha256 = Hash(invocationPath);
            string invocationSha256 = Digest(new { algorithm = InvocationAlgorithm, sourceCommit = QualificationProvenance.Commit,
                tree = QualificationProvenance.Tree, invocationPath, invocationBytesSha256, commandSha256 });

            // Exact generated command admission, no real grant issuer or
            // installed-worker registration. Trusted fixture controller only.
            string database = Path.Combine(home, "receipt-queue.sqlite");
            var store = NativeCandidateQueueStore.Create(database);
            string instance = store.InstanceId;
            var capability = new NativeCandidateCapability(1, Id(), QualificationProvenance.Commit,
                NativeCandidateSupervision.FfmpegSha256, NativeCandidateSupervision.FfprobeSha256, [profile],
                [new("source", NativeCandidateSupervision.SourceRole), new("stage", NativeCandidateSupervision.StageRole)]);
            var now = DateTimeOffset.UtcNow;
            var grant = new NativeCandidateGrant(1, Id(), capability.WorkerId, Digest(capability), "source", "stage", now, now.AddHours(1));
            var approval = new NativeCandidateApproval(1, Id(), grant.GrantId, commandSha256, command.SourceProofSha256,
                NativeCandidateSupervision.HdrAbsent, NativeCandidateSupervision.NativeEvidence, now, now.AddHours(1), Digest(grant));
            var admitted = store.Admit(command, capability, grant, approval, now);
            Require(admitted.State.Status == "queued" && admitted.State.Revision == 0 && admitted.Claim is null, "Fresh durable admission differs.");
            var claim = store.Claim(command.JobId, admitted.State.Revision, capability.WorkerId, DateTimeOffset.UtcNow);
            var binding = new NativeCandidateResultBinding(instance, claim.ClaimId, claim.Revision, claim.ClaimedUtc, claim.ExpiresUtc,
                command, capability, grant, approval);
            AssertSlot(database, command.JobId);
            checks.Add("actual durable SQLite admission and one reserved claim");
            var progress = new Progress(store, claim);
            var result = await new WindowsReviewedPpsCandidateWorker(configuration, tools, [commandSha256], progress)
                .ExecuteAsync(command, ct);
            string final = Path.Combine(stage, result.RelativePath);
            Require(!result.ArchiveEligible && result.CommandSha256 == commandSha256 && result.Source == proof.Core.Source &&
                result.RelativePath == ReviewedPpsCandidateContract.Destination(command) && result.Output.Bytes > 0 &&
                result.OutputProof.Core.Frames.Count == 48 && result.Sha256 == Hash(final) && !File.Exists(final + ".partial") &&
                Same(sourceFiles, Files(source)), "Native worker result or source/candidate identities differ.");
            var actualProgress = progress.Read();
            Require(actualProgress.Length == 2 && actualProgress[0].Phase == "hashing-source" &&
                actualProgress[1].Phase == "candidate-ready" && actualProgress[1].CandidateBytes == result.Output.Bytes,
                "Actual native boundary progress missing or inconsistent.");
            var running = store.Get(command.JobId);
            Require(running.State.Status == "running" && running.QuarantinedResult is null &&
                running.Progress == actualProgress[^1], "Native result unexpectedly completed durable queue state.");
            checks.Add("actual protected Windows candidate publication with native hashing/final-ready observation; controller still running");

            var journalFiles = Files(state); var stagedFiles = Files(stage);
            string prefix = ReviewedPpsCandidateContract.JournalPrefix + command.JobId;
            Require(journalFiles.ContainsKey(prefix + ".candidate-intent.json") &&
                journalFiles.ContainsKey(prefix + ".candidate-validated.json") &&
                journalFiles.ContainsKey(prefix + ".candidate-completed.json") && stagedFiles.Count == 1,
                "Actual native journal intent/validated/completed files required.");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var session = NativeReceiptLocalSession.Create(store, binding, invocationSha256, key.ExportSubjectPublicKeyInfo(), DateTimeOffset.UtcNow);
            var challenge = session.Challenge;
            var phases = new List<string>();
            async Task<NativeSignedReceipt> Export() => await WindowsHevcUnspecifiedOutputInspector.ExportCompletedReceiptAsync(
                invocationPath, QualificationProvenance.Commit, QualificationProvenance.Tree, invocationSha256, commandSha256,
                challenge, key, ct, phase => { if (phases.Count >= 128) throw new IOException("Receipt phase budget exceeded."); phases.Add(phase); });

            // An invented torn-journal marker is the only deliberately
            // created invalid state. Existing journals/media remain untouched.
            var marker = Path.Combine(state, "receipt-invented.journal.partial");
            WriteNew(marker, "invented incomplete journal marker");
            try
            {
                bool refused = false;
                try { await Export(); }
                catch (IOException e) when (e.Message.Contains("torn journal", StringComparison.OrdinalIgnoreCase) ||
                    e.Message == "Interrupted journal write requires review; no output will be changed.") { refused = true; }
                Require(refused && store.Get(command.JobId).State == running.State, "Actual torn-journal marker was not refused or queue changed.");
            }
            finally { File.Delete(marker); }
            Require(Same(journalFiles, Files(state)), "Original invented journal bytes changed during refusal.");
            checks.Add("actual torn-journal marker refused before receipt creation; untouched original journal bytes");
            phases.Clear();

            var signed = await Export();
            var json = ExecutionContract.Serialize(signed);
            Require(Utf8.GetByteCount(json) <= 512 * 1024 && signed.Payload.Proposal.FullDecodePerformed &&
                signed.Payload.Proposal.Candidate.Sha256 == result.Sha256 && signed.Payload.Proposal.Candidate.RelativePath == result.RelativePath &&
                signed.Payload.Proposal.NativeResultSha256 == Digest(result) &&
                signed.Payload.Proposal.IntentJournalSha256 == journalFiles[prefix + ".candidate-intent.json"] &&
                signed.Payload.Proposal.ValidatedJournalSha256 == journalFiles[prefix + ".candidate-validated.json"] &&
                signed.Payload.Proposal.CompletedJournalSha256 == journalFiles[prefix + ".candidate-completed.json"] &&
                !signed.Payload.Proposal.ArchiveEligible && !signed.Payload.Proposal.Executable &&
                Same(sourceFiles, Files(source)) && Same(stagedFiles, Files(stage)) && Same(journalFiles, Files(state)) &&
                Hash(invocationPath) == invocationBytesSha256, "Read-only receipt export changed actual source/stage/journal/invocation evidence.");
            NativeReceiptRoundtrip.Verify(signed, challenge, key.ExportSubjectPublicKeyInfo(), DateTimeOffset.UtcNow);
            checks.Add("actual read-only full native re-verification and ECDSA-signed bounded receipt; every source/stage/journal byte hash unchanged");

            var badSignature = Convert.FromBase64String(signed.Signature); badSignature[0] ^= 1;
            var tampered = ExecutionContract.Serialize(signed with { Signature = Convert.ToBase64String(badSignature) });
            bool badRefused = false;
            try { session.AcceptJson(tampered, running.State.Revision, DateTimeOffset.UtcNow); }
            catch (InvalidDataException) { badRefused = true; }
            Require(badRefused && store.Get(command.JobId).State == running.State && store.Get(command.JobId).QuarantinedResult is null,
                "Bad signature changed or consumed exact running claim.");
            var accepted = session.AcceptJson(json, running.State.Revision, DateTimeOffset.UtcNow);
            var proposalSha256 = NativeCandidateResultContract.Digest(signed.Payload.Proposal);
            Require(accepted.State.Status == "review-required" && accepted.ReviewReason == "unverified-result-proposal" &&
                accepted.QuarantinedResult?.ProposalSha256 == proposalSha256 && accepted.Claim?.ClaimId == claim.ClaimId &&
                accepted.Progress == actualProgress[^1], "Valid receipt did not produce quarantine with retained claim/progress.");
            AssertSlot(database, command.JobId);
            bool replayRefused = false;
            try { session.AcceptJson(json, accepted.State.Revision, DateTimeOffset.UtcNow); }
            catch (InvalidDataException) { replayRefused = true; }
            Require(replayRefused, "Single-use receipt challenge replay accepted.");
            var reopened = NativeCandidateQueueStore.Open(database, instance).Get(command.JobId);
            Require(reopened.State == accepted.State && reopened.QuarantinedResult?.ProposalSha256 == proposalSha256 &&
                reopened.QuarantinedResult is not null &&
                Digest(reopened.QuarantinedResult.Proposal) == proposalSha256 && reopened.Claim?.ClaimId == claim.ClaimId,
                "Durable quarantine/proposal evidence not preserved after reopen.");
            AssertSlot(database, command.JobId);
            Require(Same(sourceFiles, Files(source)) && Same(stagedFiles, Files(stage)) && Same(journalFiles, Files(state)),
                "Original source/candidate/journal changed during ingress or restart.");
            checks.Add("bad signature/state unchanged; valid signed receipt quarantined; replay refused; exact persisted proposal and active slot preserved after reopen");
            WriteNew(Path.Combine(home, "signed-receipt.json"), json);
            var evidence = Path.Combine(home, "receipt-roundtrip-evidence.json");
            WriteNew(evidence, ExecutionContract.Serialize(new { passed = true, syntheticOnly = true,
                sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree, profile, commandSha256, invocationSha256,
                proposalSha256, candidate = signed.Payload.Proposal.Candidate, checks, actualProgress, receiptPhases = phases,
                nativeResultSha256 = signed.Payload.Proposal.NativeResultSha256,
                durableStatus = reopened.State.Status, activeSlotRetained = true, archiveEligible = false, executable = false }));
            Console.WriteLine("PASS isolated native receipt quarantine roundtrip: " + evidence);
            return 0;
        }
        catch (Exception error)
        {
            if (home != null)
                WriteNew(Path.Combine(home, "receipt-roundtrip-failure.json"), ExecutionContract.Serialize(new {
                    passed = false, syntheticOnly = true, sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
                    profile, checks, errorType = error.GetType().FullName, error = error.Message }));
            Console.Error.WriteLine("FAIL isolated native receipt qualification: " + error.Message);
            return 1;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }
}
