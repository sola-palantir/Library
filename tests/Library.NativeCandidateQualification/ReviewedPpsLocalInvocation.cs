using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Companion;
using Library.Execution;

// Explicitly approved, local-only qualification entry point. Not a production
// service, API, catalog operation, arbitrary command line or archive consumer.
public static class ReviewedPpsLocalInvocation
{
    const string Algorithm = "reviewed-pps-local-full-title-invocation-v1";
    const string SourceAlgorithm = "avc-unspecified-colour-reviewed-pps-whole-title-v2";
    const string DtsDurationPolicy = "diagnostic-dts-hdma-matroska-default-duration-v1";
    const string OptionalClock = "discard-validated-progressive-avc-editorial-clock-v1";
    const string Cpu = "protected-reviewed-pps-v2-1080-rf20-slow-v1";
    const string Gpu = "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1";
    const int MaxJson = 131072;
    public sealed record Invocation(WindowsWorkerConfiguration Configuration, ReviewedPpsCandidateCommand Command, string ToolsRoot);
    sealed record Loaded(Invocation Value, string InvocationBytesSha256, string InvocationSha256, string CommandSha256);
    static readonly JsonSerializerOptions StrictJson = new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 32
    };
    static void Require([DoesNotReturnIf(false)] bool ok, string reason) { if (!ok) throw new IOException(reason); }
    static string Digest<T>(T value) => DerivedMedia.Digest(ExecutionContract.Serialize(value));

    // Lexical validation only here. Preview must not access source, tool, state
    // or staging directories. Native Scope below verifies existing local roots.
    static string LocalAbsolute(string path)
    {
        Require(!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path), "Explicit absolute local path required.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        Require(full == path && Path.GetPathRoot(full) != full, "Canonical absolute non-root path without trailing separators required.");
        if (OperatingSystem.IsWindows())
            Require(full.Length >= 4 && char.IsAsciiLetter(full[0]) && full[1] == ':' && full[2] == '\\' &&
                !full[3..].Contains(':') && !full.Contains('/'), "Local Windows drive path required.");
        return full;
    }
    static bool SameOrUnder(string path, string parent)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return path.Equals(parent, comparison) || path.StartsWith(parent + Path.DirectorySeparatorChar, comparison);
    }
    static Loaded Read(string invocationPath)
    {
        invocationPath = LocalAbsolute(invocationPath);
        using var file = new FileStream(invocationPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(file.Length is > 0 and <= MaxJson, "Bounded invocation JSON required.");
        var bytes = new byte[checked((int)file.Length)]; file.ReadExactly(bytes);
        Require(file.ReadByte() == -1, "Invocation changed while reading.");
        var value = JsonSerializer.Deserialize<Invocation>(bytes, StrictJson) ?? throw new IOException("Missing invocation JSON.");
        var config = value.Configuration;
        var command = value.Command;
        Require(config != null && config.Roots is { Length: 2 } && config.Roots.All(r => r != null) &&
            command != null && command.SourceReview?.Review?.Source?.Observation != null,
            "Exactly one source and one staging root and a complete immutable command required.");
        var review = command!.SourceReview.Review;
        Require(command.SourceReview.Algorithm == SourceAlgorithm && command.ConfirmFullTitle &&
            command.Profile is Cpu or Gpu && Guid.TryParseExact(command.JobId, "N", out _) &&
            review.Source.Observation.Bytes is > 0 and <= (100L << 30) && !string.IsNullOrWhiteSpace(review.Source.Observation.Identity) &&
            review.SourceAssetId > 0 && review.SourceCopyId > 0 && review.ConfirmSourceComplete &&
            review.OriginalLanguages is { Length: <= 10 } && review.Tracks is { Length: <= 256 } &&
            review.OriginalLanguages.All(l => l != null) && review.Tracks.All(t => t != null),
            "Explicit qualified full-title profile, review and source observation required.");
        Require(command.SourceReview.EditorialClockPolicy is null ||
            command.SourceReview.EditorialClockPolicy == OptionalClock && command.Profile == Gpu,
            "Only the exact reviewed optional editorial clock policy with the GPU profile is qualified by this runner.");
        Require(command.DtsDurationPolicy is null or DtsDurationPolicy,
            "Only the exact reviewed DTS DefaultDuration normalization policy is qualified.");
        ExecutionContract.Hash(command.SourceProofSha256); ExecutionContract.Hash(review.Source.Sha256);
        Scope.Relative(review.Source.RelativePath);
        Require(!string.IsNullOrWhiteSpace(command.TargetRootId) && !string.IsNullOrWhiteSpace(review.Source.RootId) &&
            !command.TargetRootId.Equals(review.Source.RootId, StringComparison.OrdinalIgnoreCase) &&
            config!.Roots.Count(r => r.Role is "source" or "library" && r.Id == review.Source.RootId) == 1 &&
            config.Roots.Count(r => r.Role == "staging" && r.Id == command.TargetRootId) == 1,
            "Distinct review-bound source and staging root IDs/roles required.");
        var roots = config.Roots.Select(r => LocalAbsolute(r.Path)).Append(LocalAbsolute(config.StateRoot))
            .Append(LocalAbsolute(value.ToolsRoot)).ToArray();
        for (int i=0;i<roots.Length;i++)
        {
            Require(!SameOrUnder(invocationPath, roots[i]), "Invocation JSON must be outside all media, state and tool roots.");
            for (int j=i+1;j<roots.Length;j++)
                Require(!SameOrUnder(roots[i],roots[j]) && !SameOrUnder(roots[j],roots[i]), "Source, staging, state and tool roots must not overlap.");
        }
        string commandSha = Digest(command);
        Require(ExecutionContract.Serialize(command).Length <= 65536, "Oversized immutable command.");
        string bytesSha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        // Raw bytes plus exact package provenance: even formatting edits or a
        // rebuild/rebase require renewed local approval; also bind the actual
        // invocation JSON path, so a changed path cannot reuse approval.
        string invocationSha = Digest(new { algorithm = Algorithm, sourceCommit = QualificationProvenance.Commit,
            tree = QualificationProvenance.Tree, invocationPath, invocationBytesSha256 = bytesSha, commandSha256 = commandSha });
        return new(value, bytesSha, invocationSha, commandSha);
    }

    public static string ShowDigest(string invocationPath)
    {
        var reviewed = Read(invocationPath);
        return ExecutionContract.Serialize(new {
            scope = "digest-only; no source/media or output access; candidate execution requires both exact local approvals",
            algorithm = Algorithm, sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
            invocationBytesSha256 = reviewed.InvocationBytesSha256, invocationSha256 = reviewed.InvocationSha256,
            commandSha256 = reviewed.CommandSha256, invocation = reviewed.Value,
            executable = false, archiveEligible = false
        });
    }

    public static string ShowCompletedDtsInspectionDigest(string invocationPath)
    {
        var reviewed=Read(invocationPath);
        Require(reviewed.Value.Command.DtsDurationPolicy==DtsDurationPolicy,
            "Exact reviewed normalized DTS policy required for completed read-only inspection.");
        return ExecutionContract.Serialize(new {
            scope="digest-only; no source/media/worker-root access; separately approved completed DTS final-path read-only inspection",
            algorithm=Algorithm,sourceCommit=QualificationProvenance.Commit,tree=QualificationProvenance.Tree,
            invocationBytesSha256=reviewed.InvocationBytesSha256,invocationSha256=reviewed.InvocationSha256,
            commandSha256=reviewed.CommandSha256,invocation=reviewed.Value,
            terminalReceiptEligible=false,executable=false,archiveEligible=false });
    }

    public static string InspectCompletedDts(string invocationPath,string approvedInvocationSha256,string approvedCommandSha256)
    {
        var reviewed=Read(invocationPath);
        ExecutionContract.Hash(approvedInvocationSha256);ExecutionContract.Hash(approvedCommandSha256);
        Require(reviewed.InvocationSha256==approvedInvocationSha256&&reviewed.CommandSha256==approvedCommandSha256&&
            reviewed.Value.Command.DtsDurationPolicy==DtsDurationPolicy,
            "Exact independently supplied normalized completed invocation and command approvals required.");
        var evidence=WindowsHevcUnspecifiedOutputInspector.InspectCompletedNormalizedDtsFinalPathAsync(invocationPath,
            QualificationProvenance.Commit,QualificationProvenance.Tree,approvedInvocationSha256,approvedCommandSha256,
            CancellationToken.None,phase=>Console.Error.WriteLine(phase)).GetAwaiter().GetResult();
        return ExecutionContract.Serialize(evidence);
    }

    public static string Run(string invocationPath, string approvedInvocationSha256, string approvedCommandSha256) =>
        RunAsync(invocationPath, approvedInvocationSha256, approvedCommandSha256).GetAwaiter().GetResult();

    static async Task<string> RunAsync(string invocationPath, string approvedInvocationSha256, string approvedCommandSha256)
    {
        var reviewed = Read(invocationPath);
        ExecutionContract.Hash(approvedInvocationSha256); ExecutionContract.Hash(approvedCommandSha256);
        Require(reviewed.InvocationSha256 == approvedInvocationSha256 && reviewed.CommandSha256 == approvedCommandSha256,
            "Exact independently supplied invocation and command approvals required.");
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException("Windows x64 only.");
        var value = reviewed.Value;
        var stage = value.Configuration.Roots.Single(r => r.Id == value.Command.TargetRootId).Path;
        // Existing dedicated empty directories only. Never create an output
        // root, use a live catalog, or claim/retry an interrupted invocation.
        // Scope holds all parent directories and rejects reparse points.
        using var stateScope = new Scope(value.Configuration.StateRoot);
        using var stageScope = new Scope(stage);
        using var sourceScope = new Scope(value.Configuration.Roots.Single(r => r.Id == value.Command.SourceReview.Review.Source.RootId).Path);
        using var toolsScope = new Scope(value.ToolsRoot);
        // Resolve physical NTFS paths while all reviewed roots are pinned by
        // live Scope handles. This catches drive aliases and short-name paths
        // that would evade a lexical non-overlap check.
        var physical = new[] { stateScope.Root, stageScope.Root, sourceScope.Root, toolsScope.Root }.Select(PhysicalDirectory).ToArray();
        for (int i=0;i<physical.Length;i++)
            for (int j=i+1;j<physical.Length;j++)
                Require(!SameOrUnder(physical[i],physical[j]) && !SameOrUnder(physical[j],physical[i]),
                    "Physical source, staging, state and tool directories overlap.");
        Require(!Directory.EnumerateFileSystemEntries(stateScope.Root).Any() &&
            !Directory.EnumerateFileSystemEntries(stageScope.Root).Any(),
            "Fresh isolated empty state and staging roots required; retained work is not automatically retried.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromHours(12));
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; deadline.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            var progress = new LocalProgress();
            var worker = new WindowsReviewedPpsCandidateWorker(value.Configuration, value.ToolsRoot,
                [approvedCommandSha256], progress);
            var result = await worker.ExecuteAsync(value.Command, deadline.Token);
            Require(result.CommandSha256 == approvedCommandSha256 && !result.ArchiveEligible &&
                !result.OutputProof.ArchiveEligible && !result.OutputProof.Executable &&
                result.Source == value.Command.SourceReview.Review.Source &&
                Digest(result.SourceProof) == value.Command.SourceProofSha256,
                "Protected worker receipt differs from exact approved command.");
            bool optionalClock = value.Command.SourceReview.EditorialClockPolicy == OptionalClock;
            Require(result.OutputProof.Core.Frames.EditorialClockFrames is null &&
                (optionalClock
                    ? result.SourceProof.ContainerEditorialClock is { } sourceClock &&
                      sourceClock == result.SourceProof.AnnexBEditorialClock && sourceClock.Policy == OptionalClock &&
                      result.SourceProof.Core.Frames.EditorialClockFrames == sourceClock.Clocks && sourceClock.Clocks > 0
                    : result.SourceProof.ContainerEditorialClock is null && result.SourceProof.AnnexBEditorialClock is null &&
                      result.SourceProof.Core.Frames.EditorialClockFrames is null),
                "Editorial clock source/disposition evidence differs from the exact local review.");
            var finalProgress = progress.Snapshot();
            Require(finalProgress.Last is { Phase: "candidate-ready", CompletedMilestones: 11, TotalMilestones: 11 },
                "Protected worker has not returned verified candidate-ready progress.");
            return ExecutionContract.Serialize(new {
                scope = "locally approved full-title candidate qualification only; not catalog, archive or production",
                algorithm = Algorithm, sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
                invocationBytesSha256 = reviewed.InvocationBytesSha256,
                invocationSha256 = approvedInvocationSha256, commandSha256 = approvedCommandSha256,
                editorialClockDisposition = optionalClock ? "approved-discard-validated-editorial-clock" : "strict-no-editorial-clock",
                dtsDurationDisposition = result.OutputProof.DtsNormalization is null ? "strict-copied-packet-digests" : "approved-dts-default-duration-normalization",
                resultSha256 = Digest(result), result, progress = finalProgress, archiveEligible = false
            });
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    static string PhysicalDirectory(string root)
    {
        Require(new DriveInfo(Path.GetPathRoot(root)!).DriveFormat == "NTFS", "Only local NTFS roots are qualified.");
        using var handle = CreateFile(root, 0, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var path = new StringBuilder(32768);
        uint size = GetFinalPathNameByHandle(handle, path, (uint)path.Capacity, 1); // normalized name with volume GUID
        if (size == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        Require(size < path.Capacity && path.ToString().StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase),
            "Only canonical local volume physical paths are qualified.");
        return path.ToString().TrimEnd('\\');
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint size, uint flags);

    // Callback runs synchronously on worker threads. Rate-limited bounded
    // diagnostics to stderr, complete final receipt to stdout; no log files
    // created by this entry point. ETA/fps come only from worker telemetry.
    sealed record ProgressReceipt(long Reports, int Emitted, Rf20Progress? Last);
    sealed class LocalProgress : IProgress<Rf20Progress>
    {
        readonly object gate = new();
        readonly Stopwatch clock = Stopwatch.StartNew();
        long reports;
        int emitted;
        Rf20Progress? last;
        long lastEmit = -5000;
        public void Report(Rf20Progress value)
        {
            lock (gate)
            {
                reports++;
                bool changed = last?.Phase != value.Phase;
                last = value;
                if (emitted >= 9000 || !changed && clock.ElapsedMilliseconds - lastEmit < 5000) return;
                emitted++; lastEmit = clock.ElapsedMilliseconds;
                try { Console.Error.WriteLine(ExecutionContract.Serialize(new { kind = "candidate-progress", value })); }
                catch (IOException) { /* A detached console must not corrupt protected media work. */ }
            }
        }
        public ProgressReceipt Snapshot() { lock (gate) return new(reports, emitted, last); }
    }
}
