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
// complete candidate before signed receipt quarantine or explicitly paired candidate-only completion.
internal static partial class NativeReceiptQualification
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
    private static void AssertSlot(string database, string? job)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        using var connection = new SqliteConnection(cs.ConnectionString); connection.Open();
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT job_id FROM active_slot WHERE slot=1";
        var active = query.ExecuteScalar();
        Require(job is null ? active is null : active is string id && id == job,
            "Active queue slot does not match exact expected claim/absence.");
    }

    private static void AssertPermanentReservations(string database, ReviewedPpsCandidateCommand command, NativeCandidateApproval approval)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        using var connection = new SqliteConnection(cs.ConnectionString); connection.Open();
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT key FROM source_reservations WHERE job_id=$job";
        query.Parameters.AddWithValue("$job", command.JobId);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        using (var rows = query.ExecuteReader()) while (rows.Read()) keys.Add(rows.GetString(0));
        Require(keys.SetEquals(NativeCandidateSupervision.SourceReservationKeys(command)), "Permanent source reservations changed.");
        query.CommandText = "SELECT approval_id,stage_key,status FROM jobs WHERE id=$job";
        using var row = query.ExecuteReader();
        Require(row.Read() && row.GetString(0) == approval.ApprovalId && !string.IsNullOrWhiteSpace(row.GetString(1)) &&
            row.GetString(2) == "candidate-completed" && !row.Read(), "Permanent completed job/approval/stage reservation changed.");
    }

    private static void AssertExactTerminalReceipt(string database, string job, string session, string json, string signedSha256)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        using var connection = new SqliteConnection(cs.ConnectionString); connection.Open();
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT session_id,signed_sha256,receipt_json FROM terminal_receipts WHERE job_id=$job";
        query.Parameters.AddWithValue("$job", job);
        using var row = query.ExecuteReader();
        Require(row.Read() && row.GetString(0) == session && row.GetString(1) == signedSha256 &&
            row.GetString(2) == json && !row.Read(), "Exact signed terminal receipt bytes/digest did not persist.");
    }

    public static async Task<int> Main(string[] args)
    {
        if(args.Length>0&&args[0]=="--dispatch-child")return await ManagedDispatchWorker.RunAsync(args);
        if(args.Length>0&&args[0]=="--prepare-managed-recovery-refusal")return PrepareManagedRecoveryRefusal(args);
        if(args.Length>0&&args[0]=="--prepare-managed-app")return PrepareManagedApp(args);
        if(args.Length>0&&args[0] is "--prepare-managed-full-title" or "--prepare-managed-catalog" or "--prepare-managed-installed-catalog")return PrepareManagedFullTitle(args);
        if(args.Length>0&&args[0]=="--verify-managed-slot")return VerifyManagedSlot(args);
        if(args.Length>0&&args[0]=="--qualify-installed-review-access")return await QualifyInstalledReviewAccess(args);
        if(args.Length>0&&args[0]=="--qualify-catalog-promotion-from-installed")return await QualifyCatalogPromotionFromInstalled(args);
        if (args.Length is < 2 or > 4 || args.Length >= 3 && args[2] is not ("CPU" or "GPU") ||
            args.Length == 4 && args[3] is not ("TERMINAL" or "DISPATCH" or "DISPATCH-CANCEL" or "DISPATCH-DISCONNECT" or "DISPATCH-CANCEL-REPROOF"))
        {
            Console.Error.WriteLine("Usage: NativeReceiptQualification <isolated NTFS test parent> <pinned native tools root> [CPU|GPU] [TERMINAL|DISPATCH|DISPATCH-CANCEL|DISPATCH-DISCONNECT|DISPATCH-CANCEL-REPROOF]");
            return 2;
        }
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException("Windows x64 only.");
        string parent = Absolute(args[0]), tools = Absolute(args[1]);
        string label = args.Length >= 3 ? args[2] : "CPU";
        bool terminal = args.Length == 4;
        string mode=args.Length==4?args[3]:"QUARANTINE";
        bool dispatched=mode.StartsWith("DISPATCH",StringComparison.Ordinal);
        string profile = label == "CPU" ? ReviewedPpsCandidateContract.Cpu : ReviewedPpsCandidateContract.Gpu;
        using var parentScope = new Scope(parent);
        using var toolScope = new Scope(tools);
        Require(!Overlaps(parent, tools) && !Overlaps(PhysicalDirectory(parentScope.Root),PhysicalDirectory(toolScope.Root)),
            "Isolated test parent and pinned tool root must not overlap physically.");
        var drive = new DriveInfo(Path.GetPathRoot(parent)!);
        Require(drive.DriveFormat == "NTFS" && drive.AvailableFreeSpace >= 51L << 30, "Local NTFS scratch with 51 GiB free required.");
        string? home = null;
        NativeCandidateQueueStore? managedStore=null;
        NativeCandidateClaimReceipt? managedClaim=null;
        ManagedCandidateDispatchController? managedDispatch=null;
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
            string nextPath = Path.Combine(source, "invented-next.mkv");
            if (terminal)
            {
                using var fixtureScope = new Scope(source);
                using var read = fixtureScope.Read("invented.mkv");
                using var copy = new FileStream(nextPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await read.CopyToAsync(copy, ct); copy.Flush(true);
            }
            var sourceFiles = Files(source);
            Require(!terminal || sourceFiles.ContainsKey("invented-next.mkv"), "Second source must be inside original paired root before baseline.");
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
            string? witness = null;
            using var signer = terminal&&!dispatched ? new NativeReceiptQualificationSigner() : null;
            await using var dispatch = dispatched ? await ManagedDispatchController.StartAsync(home,tools,invocationSha256,commandSha256,ct) : null;
            managedDispatch=dispatch;
            byte[]? receiptKey=dispatch?.ReceiptKey??signer?.PublicKeySpki;
            if(dispatched)checks.Add("distinct self-contained Companion child authenticated over private inherited stdio pipe");
            if (terminal)
            {
                // External admin witness is in its own dedicated sibling
                // directory, not within SQLite/controller state or worker roots.
                var queueDirectory = Directory.CreateDirectory(Path.Combine(home, "receipt-controller-state")).FullName;
                var witnessDirectory = Directory.CreateDirectory(Path.Combine(home, "receipt-admin-witness")).FullName;
                database = Path.Combine(queueDirectory, "queue.sqlite");
                witness = Path.Combine(witnessDirectory, "witness.json");
                Require(!Overlaps(queueDirectory, witnessDirectory), "Admin witness must be outside queue state.");
            }
            var store = terminal ? NativeCandidateQueueStore.CreateTerminalQualification(database, witness!) :
                NativeCandidateQueueStore.Create(database);
            string instance = store.InstanceId;
            var capability = new NativeCandidateCapability(1, Id(), QualificationProvenance.Commit,
                NativeCandidateSupervision.FfmpegSha256, NativeCandidateSupervision.FfprobeSha256, [profile],
                [new("source", NativeCandidateSupervision.SourceRole), new("stage", NativeCandidateSupervision.StageRole)]);
            var now = DateTimeOffset.UtcNow;
            NativeCandidateTerminalPairing? pairing = null;
            if (terminal)
            {
                pairing = new NativeCandidateTerminalPairing(1, Id(), instance, capability, QualificationProvenance.Tree,
                    "source", "stage", Convert.ToBase64String(receiptKey!), now, now.AddHours(1));
                store.ProvisionTerminalPairing(pairing, Digest(pairing), now);
                checks.Add("explicit fixture admin pairing binds exact queue, installation tree, worker capability, roots and inaccessible signer key");
            }
            var grant = new NativeCandidateGrant(1, Id(), capability.WorkerId, Digest(capability), "source", "stage", now, now.AddHours(1));
            var approval = new NativeCandidateApproval(1, Id(), grant.GrantId, commandSha256, command.SourceProofSha256,
                NativeCandidateSupervision.HdrAbsent, NativeCandidateSupervision.NativeEvidence, now, now.AddHours(1), Digest(grant));
            var admitted = store.Admit(command, capability, grant, approval, now);
            Require(admitted.State.Status == "queued" && admitted.State.Revision == 0 && admitted.Claim is null, "Fresh durable admission differs.");
            var claim = store.Claim(command.JobId, admitted.State.Revision, capability.WorkerId, DateTimeOffset.UtcNow);
            var binding = new NativeCandidateResultBinding(instance, claim.ClaimId, claim.Revision, claim.ClaimedUtc, claim.ExpiresUtc,
                command, capability, grant, approval);
            AssertSlot(database, command.JobId);
            if(dispatched){managedStore=store;managedClaim=claim;}
            checks.Add("actual durable SQLite admission and one reserved claim");
            var progress = new Progress(store, claim);
            ReviewedPpsCandidateResult result;
            NativeCandidateProgress[] actualProgress;
            if(dispatch is not null)
            {
                var execution=await dispatch.RunAsync<ReviewedPpsCandidateResult>(store,claim,binding,row=>
                    mode=="DISPATCH-CANCEL"&&row.Progress?.Phase=="hashing-source"?ManagedDispatchControl.Cancel:
                    mode=="DISPATCH-DISCONNECT"&&row.Progress?.Phase=="hashing-source"?ManagedDispatchControl.Disconnect:
                    ManagedDispatchControl.Continue,ct);
                actualProgress=execution.Progress;
                if(mode is "DISPATCH-CANCEL" or "DISPATCH-DISCONNECT")
                {
                    var unresolved=store.Get(command.JobId);
                    Require(execution.Result is null&&unresolved.State.Status=="review-required"&&
                        unresolved.CompletedCandidate is null&&Same(sourceFiles,Files(source)),"Uncertain dispatch released claim or changed original.");
                    AssertSlot(database,command.JobId);
                    var reopenedUnresolved=NativeCandidateQueueStore.OpenTerminalQualification(database,instance,witness!).Get(command.JobId);
                    Require(reopenedUnresolved.State==unresolved.State&&Digest(reopenedUnresolved.Claim)==Digest(unresolved.Claim),"Uncertain dispatch changed after reopen.");
                    WriteNew(Path.Combine(home,"managed-dispatch-failure-evidence.json"),ExecutionContract.Serialize(new {
                        passed=true,syntheticOnly=true,mode,sourceCommit=QualificationProvenance.Commit,tree=QualificationProvenance.Tree,
                        commandSha256,invocationSha256,controllerProcessId=Environment.ProcessId,workerProcessId=dispatch.ProcessId,
                        durableStatus=unresolved.State.Status,unresolved.ReviewReason,activeSlotRetained=true,archiveEligible=false,
                        actualProgress,sourceHashesUnchanged=true,workerExitCode=dispatch.ExitCode,authenticatedCancelReview=mode=="DISPATCH-CANCEL",
                        noTerminalResult=true,checks,childDiagnostics=dispatch.Diagnostics}));
                    Console.WriteLine("PASS isolated dispatch uncertainty proof: "+home);
                    return 0;
                }
                result=execution.Result??throw new IOException("Missing dispatched result.");
            }
            else
            {
                result=await new WindowsReviewedPpsCandidateWorker(configuration,tools,[commandSha256],progress).ExecuteAsync(command,ct);
                actualProgress=progress.Read();
            }
            string final = Path.Combine(stage, result.RelativePath);
            Require(!result.ArchiveEligible && result.CommandSha256 == commandSha256 && result.Source == proof.Core.Source &&
                result.RelativePath == ReviewedPpsCandidateContract.Destination(command) && result.Output.Bytes > 0 &&
                result.OutputProof.Core.Frames.Count == 48 && result.Sha256 == Hash(final) && !File.Exists(final + ".partial") &&
                Same(sourceFiles, Files(source)), "Native worker result or source/candidate identities differ.");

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
            using var key = terminal ? null : ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var session = terminal ? null : NativeReceiptLocalSession.Create(store, binding, invocationSha256,
                key!.ExportSubjectPublicKeyInfo(), DateTimeOffset.UtcNow);
            NativeReceiptChallenge challenge;
            string? authorizationSha256 = null;
            if (terminal)
            {
                now = DateTimeOffset.UtcNow;
                var authorization = new NativeCandidateTerminalAuthorization(1, Id(), Digest(pairing!), binding,
                    invocationSha256, now, now.AddMinutes(5));
                authorizationSha256 = Digest(authorization);
                challenge = store.AuthorizeTerminalReceipt(authorization, authorizationSha256, now);
                running = store.Get(command.JobId);
                Require(running.State.Status == "running" && running.CompletedCandidate is null && running.Progress == actualProgress[^1],
                    "Terminal authorization changed native claim status or progress.");
                checks.Add("explicit durable fixture admin authorization binds exact native invocation and claimed command");
            }
            else challenge = session!.Challenge;
            var phases = new List<string>();
            void Phase(string phase)
            {
                if(phases.Count>=128)throw new IOException("Receipt phase budget exceeded.");
                phases.Add(phase);
                // Deterministic cancellation in the same controller callback
                // which follows first actual authenticated persisted phase.
                // No sleep, injected delay, native mutation, or fake phase.
                if(mode=="DISPATCH-CANCEL-REPROOF"&&phases.Count==1)
                {
                    var observed=store.Get(command.JobId);
                    Require(phase==NativeReceiptVerificationContract.FirstPhase&&observed.State.Status=="running"&&
                        observed.ReceiptVerification is {Sequence:1,Phase:NativeReceiptVerificationContract.FirstPhase}&&
                        observed.CompletedCandidate is null,"Actual first receipt verification observation required before cancel.");
                    store.Control(command.JobId,observed.State.Revision,"cancel",DateTimeOffset.UtcNow);
                }
            }
            async Task<NativeSignedReceipt> Export() => dispatch is not null
                ? await dispatch.ExportAsync(store,claim,challenge,Phase,ct)
                : terminal ? await signer!.ExportAsync(invocationPath, QualificationProvenance.Commit, QualificationProvenance.Tree,
                    invocationSha256, commandSha256, challenge, ct, Phase)
                : await WindowsHevcUnspecifiedOutputInspector.ExportCompletedReceiptAsync(invocationPath,
                    QualificationProvenance.Commit, QualificationProvenance.Tree, invocationSha256, commandSha256,
                    challenge, key!, ct, Phase);

            if (terminal&&!dispatched)
            {
                Require(challenge.InstallationTree == QualificationProvenance.Tree, "Challenge omitted exact paired installation tree.");
                var wrongTree = QualificationProvenance.Tree == new string('a',40) ? new string('b',40) : new string('a',40);
                bool refused = false;
                try { await signer!.ExportAsync(invocationPath, QualificationProvenance.Commit, wrongTree,
                    invocationSha256, commandSha256, challenge, ct, Phase); }
                catch (IOException e) when (e.Message.Contains("installation provenance", StringComparison.Ordinal)) { refused = true; }
                Require(refused && phases.Count == 0 && store.Get(command.JobId).State == running.State,
                    "Native exporter accepted wrong paired installation tree or began proof.");
                checks.Add("paired installation tree mismatch refused before native proof");
            }

            // An invented torn-journal marker is the only deliberately
            // created invalid state. Existing journals/media remain untouched.
            if(!dispatched)
            {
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
            }

            if(mode=="DISPATCH-CANCEL-REPROOF")
            {
                bool cancelled=false;
                try{_ = await Export();}
                catch(OperationCanceledException){cancelled=true;}
                var unresolved=store.Get(command.JobId);
                Require(cancelled&&phases.Count==1&&unresolved.State.Status=="review-required"&&
                    unresolved.ReviewReason=="cancelled-unconfirmed"&&unresolved.Claim?.ClaimId==claim.ClaimId&&
                    unresolved.ReceiptVerification is {Sequence:1,Phase:NativeReceiptVerificationContract.FirstPhase} observed&&
                    observed.SessionId==challenge.SessionId&&observed.ExpiresUtc==challenge.ExpiresUtc&&
                    observed.ObservedUtc==unresolved.LastContactUtc&&unresolved.CompletedCandidate is null&&
                    unresolved.QuarantinedResult is null&&dispatch!.ExitCode!=0&&
                    Same(sourceFiles,Files(source))&&Same(stagedFiles,Files(stage))&&Same(journalFiles,Files(state)),
                    "Exact authenticated reproof cancellation did not retain candidate, claim, source and journal bytes.");
                AssertSlot(database,command.JobId);
                var reopenedReproof=NativeCandidateQueueStore.OpenTerminalQualification(database,instance,witness!).Get(command.JobId);
                Require(Digest(reopenedReproof)==Digest(unresolved),"Retained disposition or reproof observation changed after reopening.");
                checks.Add("first actual witnessed receipt reproof phase triggered cooperative cancellation; source, completed staging candidate, original journals and active slot retained");
                WriteNew(Path.Combine(home,"managed-dispatch-reproof-cancel-evidence.json"),ExecutionContract.Serialize(new{
                    passed=true,syntheticOnly=true,mode,sourceCommit=QualificationProvenance.Commit,tree=QualificationProvenance.Tree,
                    commandSha256,invocationSha256,controllerProcessId=Environment.ProcessId,workerProcessId=dispatch.ProcessId,
                    durableStatus=unresolved.State.Status,unresolved.ReviewReason,unresolved.ReceiptVerification,activeSlotRetained=true,
                    archiveEligible=false,executable=false,actualProgress,sourceHashesUnchanged=true,stageAndJournalUnchanged=true,
                    workerExitCode=dispatch.ExitCode,authenticatedCancelReview=true,noTerminalResult=true,checks,childDiagnostics=dispatch.Diagnostics}));
                Console.WriteLine("PASS isolated dispatch receipt reproof cancellation: "+home);
                return 0;
            }
            var signed = await Export();
            if(dispatched)
            {
                var observed=store.Get(command.JobId);
                Require(observed.State.Status=="running"&&observed.State.Revision>running.State.Revision&&
                    observed.Claim?.ClaimId==claim.ClaimId&&observed.Progress==actualProgress[^1]&&
                    observed.ReceiptVerification is {Phase:NativeReceiptVerificationContract.LastPhase} reproof&&
                    reproof.SessionId==challenge.SessionId&&reproof.ExpiresUtc==challenge.ExpiresUtc&&
                    reproof.ObservedUtc==observed.LastContactUtc&&observed.CompletedCandidate is null,
                    "Authenticated receipt re-verification must be durable, current, exact and nonterminal.");
                running=observed;
                checks.Add("actual signed receipt reproof phase history witnessed without extending challenge or completing candidate");
            }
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
            NativeReceiptRoundtrip.Verify(signed, challenge, terminal ? receiptKey! : key!.ExportSubjectPublicKeyInfo(), DateTimeOffset.UtcNow);
            checks.Add("actual read-only full native re-verification and ECDSA-signed bounded receipt; every source/stage/journal byte hash unchanged");

            var badSignature = Convert.FromBase64String(signed.Signature); badSignature[0] ^= 1;
            var tampered = ExecutionContract.Serialize(signed with { Signature = Convert.ToBase64String(badSignature) });
            NativeCandidateQueueSnapshot Accept(string value, long revision) => terminal
                ? store.AcceptTerminalReceipt(value, revision, DateTimeOffset.UtcNow)
                : session!.AcceptJson(value, revision, DateTimeOffset.UtcNow);
            bool badRefused = false;
            var witnessBefore = terminal ? Hash(witness!) : null;
            try { Accept(tampered, running.State.Revision); }
            catch (InvalidDataException) { badRefused = true; }
            Require(badRefused && store.Get(command.JobId).State == running.State && store.Get(command.JobId).QuarantinedResult is null &&
                (!terminal || Hash(witness!) == witnessBefore),
                "Bad signature changed or consumed exact running claim or admin witness.");
            var accepted = Accept(json, running.State.Revision);
            var proposalSha256 = NativeCandidateResultContract.Digest(signed.Payload.Proposal);
            var signedSha256 = Digest(signed);
            if (terminal)
            {
                Require(accepted.State.Status == "candidate-completed" && accepted.CompletedCandidate is not null &&
                    accepted.QuarantinedResult is null && accepted.Claim?.ClaimId == claim.ClaimId &&
                    accepted.Progress == actualProgress[^1] && accepted.CompletedCandidate.PairingSha256 == Digest(pairing!) &&
                    accepted.CompletedCandidate.AuthorizationSha256 == authorizationSha256 &&
                    accepted.CompletedCandidate.SessionId == challenge.SessionId &&
                    accepted.CompletedCandidate.SignedReceiptSha256 == signedSha256 &&
                    accepted.CompletedCandidate.ProposalSha256 == proposalSha256 &&
                    accepted.CompletedCandidate.NativeResultSha256 == signed.Payload.Proposal.NativeResultSha256 &&
                    accepted.CompletedCandidate.Candidate == signed.Payload.Proposal.Candidate &&
                    !accepted.CompletedCandidate.ArchiveEligible && !accepted.CompletedCandidate.Executable,
                    "Valid terminal receipt did not complete exact candidate-only state.");
                AssertExactTerminalReceipt(database, command.JobId, challenge.SessionId, json, signedSha256);
                AssertSlot(database, null);
                AssertPermanentReservations(database, command, approval);
            }
            else
            {
                Require(accepted.State.Status == "review-required" && accepted.ReviewReason == "unverified-result-proposal" &&
                    accepted.QuarantinedResult?.ProposalSha256 == proposalSha256 && accepted.Claim?.ClaimId == claim.ClaimId &&
                    accepted.Progress == actualProgress[^1], "Valid receipt did not produce quarantine with retained claim/progress.");
                AssertSlot(database, command.JobId);
            }
            bool replayRefused = false;
            var witnessAfterAcceptance = terminal ? Hash(witness!) : null;
            try { Accept(json, accepted.State.Revision); }
            catch (InvalidDataException) { replayRefused = true; }
            Require(replayRefused && (!terminal || Hash(witness!) == witnessAfterAcceptance),
                "Single-use receipt challenge replay accepted or changed admin witness.");
            var reopenedStore = terminal ? NativeCandidateQueueStore.OpenTerminalQualification(database, instance, witness!) :
                NativeCandidateQueueStore.Open(database, instance);
            var reopened = reopenedStore.Get(command.JobId);
            string? nextClaimId = null;
            if (terminal)
            {
                Require(reopened.State == accepted.State && reopened.CompletedCandidate is not null &&
                    Digest(reopened.CompletedCandidate) == Digest(accepted.CompletedCandidate) &&
                    reopened.Claim?.ClaimId == claim.ClaimId, "Exact durable terminal receipt record not preserved after reopen.");
                AssertExactTerminalReceipt(database, command.JobId, challenge.SessionId, json, signedSha256);
                AssertSlot(database, null);
                AssertPermanentReservations(database, command, approval);
                // Re-admitting the completed source with new job/approval IDs
                // remains forbidden even after release of the singleton slot.
                var duplicate = command with { JobId = Id() };
                var duplicateApproval = approval with { ApprovalId = Id(), CommandSha256 = Digest(duplicate) };
                bool duplicateRefused = false;
                try { reopenedStore.Admit(duplicate, capability, grant, duplicateApproval, DateTimeOffset.UtcNow); }
                catch (InvalidDataException) { duplicateRefused = true; }
                catch (SqliteException error) when (error.SqliteErrorCode == 19) { duplicateRefused = true; }
                Require(duplicateRefused, "Terminal completion released a permanent source reservation.");

                // Independently observed second invented file identity and
                // fresh native source proof. This is a claim-only test; do
                // not run a second worker or manufacture a second result.
                string nextState = Directory.CreateDirectory(Path.Combine(home, "receipt-next-proof-state")).FullName;
                var nextConfiguration = new WindowsWorkerConfiguration(nextState, configuration.Roots);
                Require(nextConfiguration.Roots.SequenceEqual(configuration.Roots) &&
                    sourceFiles["invented-next.mkv"] == Hash(nextPath), "Second source must retain exact original paired root mapping.");
                var nextObserved = await new WindowsMediaWorker(nextConfiguration).InspectAsync("source", "invented-next.mkv", ct);
                Require(nextObserved.Observation.Identity != proof.Core.Source.Observation.Identity &&
                    nextObserved.Sha256 == proof.Core.Source.Sha256 && nextObserved.Sha256 == Hash(nextPath),
                    "Second invented identity is not a distinct exact observed file.");
                var nextReview = new AvcReviewedPpsSourceReview(review with
                { Source = nextObserved, SourceAssetId = 2, SourceCopyId = 2 }, ReviewedPpsCandidateContract.SourceAlgorithm);
                var nextProof = await new WindowsAvcUnspecifiedSourceInspector(nextConfiguration, tools).InspectReviewedPpsAsync(
                    nextReview, new HashSet<string>(StringComparer.Ordinal) { Digest(nextReview) }, ct);
                Require(nextProof.Core.Source == nextObserved && nextProof.Core.Frames.Count == 48 &&
                    nextProof.ReviewSha256 == Digest(nextReview) && !nextProof.Executable && !nextProof.ArchiveEligible,
                    "Second invented native source proof differs.");
                var nextCommand = new ReviewedPpsCandidateCommand(nextReview, Digest(nextProof), Id(), "stage", profile, true);
                now = DateTimeOffset.UtcNow;
                var nextApproval = new NativeCandidateApproval(1, Id(), grant.GrantId, Digest(nextCommand), nextCommand.SourceProofSha256,
                    NativeCandidateSupervision.HdrAbsent, NativeCandidateSupervision.NativeEvidence, now, grant.ExpiresUtc, Digest(grant));
                var next = reopenedStore.Admit(nextCommand, capability, grant, nextApproval, now);
                var nextClaim = reopenedStore.Claim(nextCommand.JobId, next.State.Revision, capability.WorkerId, DateTimeOffset.UtcNow);
                nextClaimId = nextClaim.ClaimId;
                Require(reopenedStore.Get(nextCommand.JobId).State.Status == "running" &&
                    reopenedStore.Get(nextCommand.JobId).Progress is null && Hash(nextPath) == nextObserved.Sha256,
                    "Distinct next claim missing or unexpected second native execution.");
                AssertSlot(database, nextCommand.JobId);
                AssertPermanentReservations(database, command, approval);
                Require(reopenedStore.Get(command.JobId).State == accepted.State, "Second claim rewrote completed candidate state.");
                AssertExactTerminalReceipt(database, command.JobId, challenge.SessionId, json, signedSha256);
                checks.Add("valid signed receipt completed candidate-only; replay/source re-admit refused; immutable terminal record/witness reopened; distinct actual source proof claimed next, no second encode");
            }
            else
            {
                Require(reopened.State == accepted.State && reopened.QuarantinedResult?.ProposalSha256 == proposalSha256 &&
                    reopened.QuarantinedResult is not null && Digest(reopened.QuarantinedResult.Proposal) == proposalSha256 &&
                    reopened.Claim?.ClaimId == claim.ClaimId, "Durable quarantine/proposal evidence not preserved after reopen.");
                AssertSlot(database, command.JobId);
                checks.Add("bad signature/state unchanged; valid signed receipt quarantined; replay refused; exact persisted proposal and active slot preserved after reopen");
            }
            Require(Same(sourceFiles, Files(source)) && Same(stagedFiles, Files(stage)) && Same(journalFiles, Files(state)),
                "Original source/candidate/journal changed during ingress or restart.");
            WriteNew(Path.Combine(home, "signed-receipt.json"), json);
            var evidence = Path.Combine(home, "receipt-roundtrip-evidence.json");
            WriteNew(evidence, ExecutionContract.Serialize(new { passed = true, syntheticOnly = true,
                sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree, profile, commandSha256, invocationSha256,
                proposalSha256, candidate = signed.Payload.Proposal.Candidate, checks, actualProgress, receiptPhases = phases,
                nativeResultSha256 = signed.Payload.Proposal.NativeResultSha256,
                durableStatus = reopened.State.Status, terminalQualification = terminal, activeSlotRetained = !terminal,
                nextClaimId, signedReceiptSha256 = signedSha256, completedCandidate = reopened.CompletedCandidate,
                adminWitnessSha256 = terminal ? Hash(witness!) : null, archiveEligible = false, executable = false,
                managedDispatch=dispatched,controllerProcessId=Environment.ProcessId,workerProcessId=dispatch?.ProcessId,
                childDiagnostics=dispatch?.Diagnostics }));
            Console.WriteLine("PASS isolated native receipt " + (terminal ? "candidate-only completion" : "quarantine") + " roundtrip: " + evidence);
            return 0;
        }
        catch (Exception error)
        {
            // A failure after a durable managed claim always retains its
            // reservation. If it is still active and authority is current,
            // record explicit uncertainty; otherwise leave it fail-closed.
            if(managedStore is not null&&managedClaim is not null)
            {
                try
                {
                    var unresolved=managedStore.Get(managedClaim.JobId);
                    if(unresolved.State.Status is "running" or "cancel-requested")
                        managedStore.ReportReview(managedClaim.JobId,managedClaim.ClaimId,managedClaim.WorkerId,"disconnected",DateTimeOffset.UtcNow);
                }
                catch{/* no repair, retry or release of existing durable state */}
            }
            if (home != null)
                WriteNew(Path.Combine(home, "receipt-roundtrip-failure.json"), ExecutionContract.Serialize(new {
                    passed = false, syntheticOnly = true, sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
                    profile, checks, errorType = error.GetType().FullName, error = error.Message,
                    childDiagnostics=managedDispatch?.Diagnostics??(error as ManagedDispatchLaunchException)?.Diagnostics }));
            Console.Error.WriteLine("FAIL isolated native receipt qualification: " + error.Message);
            return 1;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }
}
