using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Companion;
using Library.Execution;

// Trusted local forensic inspection only. No encode worker, output creation,
// publication, retry, archive eligibility or candidate-ready result.
public static class DtsDurationDiagnosticHarness
{
    const string Algorithm = "diagnostic-dts-hdma-matroska-default-duration-v1";
    const int MaxJson = 524288;
    public sealed record Invocation(WindowsWorkerConfiguration Configuration, DtsDurationReview Review, HevcReviewedPpsDiagnosticReview StrictReview,
        AvcReviewedPpsSourceProof SourceProof, HevcReviewedPpsDiagnosticEvidence Diagnostic, string ToolsRoot);
    sealed record Loaded(Invocation Value, string RawSha256, string InvocationSha256, string ReviewSha256);
    static readonly JsonSerializerOptions StrictJson = new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, MaxDepth = 64
    };
    static void Require([DoesNotReturnIf(false)] bool ok, string reason) { if (!ok) throw new IOException(reason); }
    static string Digest<T>(T value) => DerivedMedia.Digest(ExecutionContract.Serialize(value));

    static string Absolute(string path)
    {
        Require(!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path), "Exact absolute local path required.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        Require(path == full && Path.GetPathRoot(full) != full, "Canonical non-root local path required.");
        if (OperatingSystem.IsWindows())
            Require(full.Length >= 4 && char.IsAsciiLetter(full[0]) && full[1] == ':' && full[2] == '\\' &&
                !full[3..].Contains(':') && !full.Contains('/'), "Local Windows drive path required.");
        return full;
    }
    static bool Under(string child, string parent)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return child.Equals(parent, comparison) || child.StartsWith(parent + Path.DirectorySeparatorChar, comparison);
    }
    static Loaded Read(string path)
    {
        path = Absolute(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(file.Length is > 0 and <= MaxJson, "Bounded diagnostic invocation JSON required.");
        var raw = new byte[checked((int)file.Length)]; file.ReadExactly(raw);
        Require(file.ReadByte() == -1, "Diagnostic invocation changed while reading.");
        var inv = JsonSerializer.Deserialize<Invocation>(raw, StrictJson) ?? throw new IOException("Missing diagnostic invocation.");
        var review = inv.Review;
        Require(inv.Configuration?.Roots is { Length: 2 } && inv.Configuration.Roots.All(r => r != null) &&
            review?.Policy == Algorithm && review.Source?.Observation != null &&
            review.Candidate?.Observation != null && inv.SourceProof?.Core != null && inv.StrictReview?.SourceReview != null && inv.Diagnostic != null,
            "Exact source review/proof and retained output observation required.");
        Require(!string.IsNullOrWhiteSpace(review.Candidate.RelativePath) && review.Candidate.RelativePath.EndsWith(".mkv.partial", StringComparison.OrdinalIgnoreCase),
            "Only retained candidate partials may be diagnosed by this entry point.");
        Scope.Relative(review.Candidate.RelativePath); Scope.Relative(review.Source.RelativePath);
        ExecutionContract.Hash(review.SourceProofSha256); ExecutionContract.Hash(review.DiagnosticSha256); ExecutionContract.Hash(review.Candidate.Sha256);
        ExecutionContract.Hash(review.Source.Sha256);
        Require(Digest(inv.SourceProof) == review.SourceProofSha256 &&
            inv.SourceProof.ReviewSha256 == Digest(inv.StrictReview.SourceReview) &&
            inv.SourceProof.Core.Source == review.Source &&
            !inv.SourceProof.Executable && !inv.SourceProof.ArchiveEligible &&
            inv.StrictReview.SourceReview.Review.Source == review.Source && inv.StrictReview.Candidate == review.Candidate &&
            inv.StrictReview.SourceProofSha256 == review.SourceProofSha256 && Digest(inv.Diagnostic) == review.DiagnosticSha256 &&
            inv.Diagnostic.SourceProofSha256 == review.SourceProofSha256 && inv.Diagnostic.ReviewSha256 == Digest(inv.StrictReview) &&
            inv.Diagnostic.Source == review.Source && inv.Diagnostic.Candidate == review.Candidate &&
            !inv.Diagnostic.FullDecodePerformed && !inv.Diagnostic.Executable && !inv.Diagnostic.ArchiveEligible,
            "Provided exact source proof/review does not match approved digest.");
        Require(review.Candidate.Observation.Bytes > 0 &&
            review.Candidate.Observation.Bytes <= review.Source.Observation.Bytes &&
            !string.IsNullOrEmpty(review.Candidate.Observation.Identity) &&
            !string.IsNullOrWhiteSpace(review.Candidate.RootId) && !string.IsNullOrWhiteSpace(review.Source.RootId) &&
            review.Candidate.Observation.Identity != review.Source.Observation.Identity &&
            !review.Candidate.RootId.Equals(review.Source.RootId, StringComparison.OrdinalIgnoreCase) &&
            inv.Configuration.Roots.Count(r => r.Role is "source" or "library" && r.Id == review.Source.RootId) == 1 &&
            inv.Configuration.Roots.Count(r => r.Role == "staging" && r.Id == review.Candidate.RootId) == 1,
            "Distinct explicit source and retained staging roles required.");
        var roots = inv.Configuration.Roots.Select(r => Absolute(r.Path)).Append(Absolute(inv.Configuration.StateRoot))
            .Append(Absolute(inv.ToolsRoot)).ToArray();
        for (int i=0;i<roots.Length;i++)
        {
            Require(!Under(path, roots[i]), "Diagnostic invocation must be outside media/state/tool roots.");
            for(int j=i+1;j<roots.Length;j++)
                Require(!Under(roots[i],roots[j]) && !Under(roots[j],roots[i]), "Diagnostic roots must not overlap.");
        }
        string rawSha = Convert.ToHexStringLower(SHA256.HashData(raw)), revSha = Digest(review);
        return new(inv,rawSha,Digest(new {algorithm=Algorithm,sourceCommit=QualificationProvenance.Commit,
            tree=QualificationProvenance.Tree, invocationPath=path,invocationBytesSha256=rawSha,reviewSha256=revSha}),revSha);
    }
    public static string ShowDigest(string path)
    {
        var loaded = Read(path);
        return ExecutionContract.Serialize(new {scope="digest-only; no media access",sourceCommit=QualificationProvenance.Commit,
            tree=QualificationProvenance.Tree,invocationBytesSha256=loaded.RawSha256,invocationSha256=loaded.InvocationSha256,
            reviewSha256=loaded.ReviewSha256,review=loaded.Value.Review,configuration=loaded.Value.Configuration,
            toolsRoot=loaded.Value.ToolsRoot,executable=false,archiveEligible=false});
    }
    public static string Run(string path, string approvedInvocationSha256, string approvedReviewSha256,
        string approvedSourceProofSha256, string approvedDiagnosticSha256) => RunAsync(path,approvedInvocationSha256,approvedReviewSha256,approvedSourceProofSha256,approvedDiagnosticSha256).GetAwaiter().GetResult();
    static async Task<string> RunAsync(string path, string approvedInvocationSha256, string approvedReviewSha256, string approvedSourceProofSha256, string approvedDiagnosticSha256)
    {
        var loaded=Read(path);
        ExecutionContract.Hash(approvedInvocationSha256); ExecutionContract.Hash(approvedReviewSha256); ExecutionContract.Hash(approvedSourceProofSha256); ExecutionContract.Hash(approvedDiagnosticSha256);
        Require(loaded.InvocationSha256==approvedInvocationSha256 && loaded.ReviewSha256==approvedReviewSha256 &&
            loaded.Value.Review.SourceProofSha256==approvedSourceProofSha256 && loaded.Value.Review.DiagnosticSha256==approvedDiagnosticSha256,
            "Exact independently supplied diagnostic invocation, review, source proof and strict diagnostic SHA-256 approvals required.");
        if(!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException("Windows x64 only.");
        using var deadline=new CancellationTokenSource(TimeSpan.FromHours(12));
        ConsoleCancelEventHandler cancel=(_,e)=>{e.Cancel=true;deadline.Cancel();};
        Console.CancelKeyPress+=cancel;
        try
        {
            var inspector=new WindowsHevcUnspecifiedOutputInspector(loaded.Value.Configuration,loaded.Value.ToolsRoot);
            var diagnostic=await inspector.DiagnoseDtsDefaultDurationAsync(loaded.Value.Review,loaded.Value.StrictReview,loaded.Value.SourceProof,loaded.Value.Diagnostic,
                new HashSet<string>(StringComparer.Ordinal){approvedReviewSha256},deadline.Token,
                phase=>Console.Error.WriteLine(ExecutionContract.Serialize(new {kind="readonly-diagnostic-phase",phase})));
            Require(!diagnostic.ArchiveEligible && !diagnostic.Executable &&
                diagnostic.Review.SourceProofSha256==approvedSourceProofSha256 && diagnostic.Review.DiagnosticSha256==approvedDiagnosticSha256 && diagnostic.ReviewSha256==approvedReviewSha256,
                "Diagnostic evidence is not a complete verification or candidate receipt.");
            return ExecutionContract.Serialize(new {scope="DTS duration-only read-only diagnosis; never candidate-ready",
                sourceCommit=QualificationProvenance.Commit,tree=QualificationProvenance.Tree,
                invocationBytesSha256=loaded.RawSha256,invocationSha256=approvedInvocationSha256,reviewSha256=approvedReviewSha256,
                sourceProofSha256=approvedSourceProofSha256,strictDiagnosticSha256=approvedDiagnosticSha256,diagnosticSha256=Digest(diagnostic),diagnostic,
                executable=false,archiveEligible=false});
        }
        finally { Console.CancelKeyPress-=cancel; }
    }
}
