using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Companion;
using Library.Execution;

// Exact source-specific inspection entry point only. Accepts no source file
// until the operator has an existing complete observation/SHA and explicit
// track review, and approves the exact local invocation digest. No files are
// created, changed, encoded, or registered by this harness.
public static class AvcSourceReadOnlyHarness
{
    public sealed record Invocation(WindowsWorkerConfiguration Configuration, AvcUnspecifiedSourceReview Review, string ToolsRoot,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EditorialClockPolicy = null);
    static Invocation Read(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Absolute invocation JSON path required.");
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is <= 0 or > 65536) throw new IOException("Bounded invocation JSON required.");
        var bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        var value = JsonSerializer.Deserialize<Invocation>(bytes, ExecutionContract.Json)
            ?? throw new IOException("Missing AVC invocation.");
        if (value.Configuration is null || value.Configuration.Roots is null || value.Review is null ||
            value.Review.Source is null || value.Review.Source.Observation is null ||
            value.Configuration.Roots.Length != 1 || value.Configuration.Roots[0].Role is not ("source" or "library") ||
            value.Configuration.Roots[0].Id != value.Review.Source.RootId ||
            !Path.IsPathFullyQualified(value.Configuration.Roots[0].Path) ||
            !Path.IsPathFullyQualified(value.Configuration.StateRoot) || !Path.IsPathFullyQualified(value.ToolsRoot))
            throw new IOException("Exact one source root, separate existing state/tool roots, and source observation required.");
        return value;
    }
    static string Digest(Invocation value)
    {
        if (value.EditorialClockPolicy is not null) throw new IOException("Source-v1 does not allow editorial clock omission.");
        return DerivedMedia.Digest(ExecutionContract.Serialize(value));
    }
    // No source/media access, only returns digest of the explicit review JSON.
    public static string ReviewDigest(string invocationPath) => Digest(Read(invocationPath));
    public static string Run(string invocationPath, string approvedInvocationSha256) =>
        RunAsync(invocationPath, approvedInvocationSha256).GetAwaiter().GetResult();
    // A distinct v2 invocation combines the exact v1 source/root/tool review with
    // a fixed algorithm identity; existing v1 digest and execution stay unchanged.
    const string ReviewedPpsAlgorithm = "avc-unspecified-colour-reviewed-pps-whole-title-v2";
    static string ReviewedPpsDigest(Invocation value)
    {
        if (value.EditorialClockPolicy is not (null or "discard-validated-progressive-avc-editorial-clock-v1"))
            throw new IOException("Unsupported editorial clock policy.");
        return DerivedMedia.Digest(ExecutionContract.Serialize(new { algorithm = ReviewedPpsAlgorithm, invocation = value }));
    }
    public static string ReviewedPpsReviewDigest(string invocationPath) => ReviewedPpsDigest(Read(invocationPath));
    public static string RunReviewedPps(string invocationPath, string approvedInvocationSha256) =>
        RunReviewedPpsAsync(invocationPath, approvedInvocationSha256).GetAwaiter().GetResult();
    static async Task<string> RunReviewedPpsAsync(string invocationPath, string approvedInvocationSha256)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException("Windows x64 only.");
        var invocation = Read(invocationPath); ExecutionContract.Hash(approvedInvocationSha256);
        if (ReviewedPpsDigest(invocation) != approvedInvocationSha256)
            throw new IOException("Exact source/root/tool and reviewed-PPS v2 invocation approval differs.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromHours(12));
        var inspector = new WindowsAvcUnspecifiedSourceInspector(invocation.Configuration, invocation.ToolsRoot);
        var review = new AvcReviewedPpsSourceReview(invocation.Review, ReviewedPpsAlgorithm, invocation.EditorialClockPolicy);
        var proof = await inspector.InspectReviewedPpsAsync(review,
            new HashSet<string>(StringComparer.Ordinal) { DerivedMedia.Digest(ExecutionContract.Serialize(review)) }, deadline.Token);
        return ExecutionContract.Serialize(new {
            scope = "read-only reviewed-PPS v2 source proof; not a candidate execution approval",
            sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
            invocationSha256 = approvedInvocationSha256, proofSha256 = DerivedMedia.Digest(ExecutionContract.Serialize(proof)),
            proof, executable = false, archiveEligible = false
        });
    }
    static async Task<string> RunAsync(string invocationPath, string approvedInvocationSha256)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException("Windows x64 only.");
        var invocation = Read(invocationPath);
        ExecutionContract.Hash(approvedInvocationSha256);
        if (Digest(invocation) != approvedInvocationSha256) throw new IOException("Exact source/root/tool invocation approval differs.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromHours(12));
        var inspector = new WindowsAvcUnspecifiedSourceInspector(invocation.Configuration, invocation.ToolsRoot);
        var proof = await inspector.InspectAsync(invocation.Review, deadline.Token);
        return ExecutionContract.Serialize(new {
            scope = "read-only source proof; not a candidate execution approval",
            sourceCommit = QualificationProvenance.Commit, tree = QualificationProvenance.Tree,
            invocationSha256 = approvedInvocationSha256, proofSha256 = DerivedMedia.Digest(ExecutionContract.Serialize(proof)),
            proof, executable = false, archiveEligible = false
        });
    }
}
