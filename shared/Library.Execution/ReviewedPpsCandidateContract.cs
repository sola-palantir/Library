using System.Text.Json.Serialization;

namespace Library.Execution;

// Immutable local candidate control data. These contracts do not authorize
// execution, qualify output, or substitute for native pinned-source proofs.
public record AvcUnspecifiedSourceReview(WorkerSource Source, long SourceAssetId, long SourceCopyId,
    string[] OriginalLanguages, ReviewedTrack[] Tracks, bool ConfirmSourceComplete);
public record AvcReviewedPpsSourceReview(AvcUnspecifiedSourceReview Review, string Algorithm,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EditorialClockPolicy = null);
public record ReviewedPpsCandidateCommand(AvcReviewedPpsSourceReview SourceReview, string SourceProofSha256,
    string JobId, string TargetRootId, string Profile, bool ConfirmFullTitle,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DtsDurationPolicy = null);

public static class ReviewedPpsCandidateContract
{
    public const string Cpu = "protected-reviewed-pps-v2-1080-rf20-slow-v1";
    public const string Gpu = "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1";
    public const string SourceAlgorithm = "avc-unspecified-colour-reviewed-pps-whole-title-v2";
    public const string OptionalEditorialClockPolicy = "discard-validated-progressive-avc-editorial-clock-v1";
    public const string DtsDurationPolicy = "diagnostic-dts-hdma-matroska-default-duration-v1";
    public const string JournalPrefix = "reviewed-pps-";
    public const long MaximumSourceBytes = 100L << 30;
    public static string Digest<T>(T value) => DerivedMedia.Digest(ExecutionContract.Serialize(value));
    public static string Destination(ReviewedPpsCandidateCommand command) => Destination(command.Profile,command.JobId);
    internal static string Destination(string profile,string jobId) =>
        $"{(profile == Gpu ? "reviewed-pps-nvenc-cq24" : "reviewed-pps-rf20")}-{jobId}.mkv";

    // Shape validation alone is never an execution approval. The native
    // worker additionally checks exact locally approved command digests and
    // independently establishes the complete pinned source and output proofs.
    public static void Validate(ReviewedPpsCandidateCommand command)
    {
        ValidateCommandEnvelope(command, null);
        ValidateSourceReview(command.SourceReview);
    }

    public static void ValidateApproved(ReviewedPpsCandidateCommand command, IReadOnlySet<string> approvals)
    {
        ArgumentNullException.ThrowIfNull(approvals);
        ValidateCommandEnvelope(command, approvals);
        // A local exact command approval includes its entire source review.
        ValidateSourceReview(command.SourceReview);
    }

    static void ValidateCommandEnvelope(ReviewedPpsCandidateCommand command, IReadOnlySet<string>? approvals)
    {
        if (command is null || command.SourceReview is null || command.SourceReview.Review is null ||
            !command.ConfirmFullTitle || command.Profile is not (Cpu or Gpu) ||
            command.DtsDurationPolicy is not (null or DtsDurationPolicy) ||
            !Guid.TryParseExact(command.JobId, "N", out _) || string.IsNullOrWhiteSpace(command.TargetRootId) ||
            command.TargetRootId == command.SourceReview.Review.Source?.RootId ||
            ExecutionContract.Serialize(command).Length > 65536 || approvals is not null && !approvals.Contains(Digest(command)))
            throw new IOException("Exact locally approved immutable reviewed-PPS v2 full-title candidate required.");
        ExecutionContract.Hash(command.SourceProofSha256);
    }

    public static void ValidateSourceReview(AvcReviewedPpsSourceReview review)
    {
        if (review is null || review.Algorithm != SourceAlgorithm ||
            review.EditorialClockPolicy is not (null or OptionalEditorialClockPolicy))
            throw new IOException("Exact locally approved reviewed-PPS v2 source review required.");
        ValidateSourceReview(review.Review);
    }

    public static void ValidateApprovedSourceReview(AvcReviewedPpsSourceReview review, IReadOnlySet<string> approvals)
    {
        if (review is null || review.Algorithm != SourceAlgorithm ||
            review.EditorialClockPolicy is not (null or OptionalEditorialClockPolicy) || !approvals.Contains(Digest(review)))
            throw new IOException("Exact locally approved reviewed-PPS v2 source review required.");
        ValidateSourceReview(review.Review);
    }

    public static void ValidateSourceReview(AvcUnspecifiedSourceReview review)
    {
        if (review is null || review.Source is null || review.Source.Observation is null ||
            review.SourceAssetId <= 0 || review.SourceCopyId <= 0 || !review.ConfirmSourceComplete ||
            review.OriginalLanguages is null || review.OriginalLanguages.Length > 10 ||
            review.Tracks is null || review.Tracks.Length > 256 ||
            string.IsNullOrEmpty(review.Source.RootId) || string.IsNullOrEmpty(review.Source.RelativePath) ||
            string.IsNullOrEmpty(review.Source.Observation.Identity) ||
            review.Source.Observation.Bytes is <= 0 or > MaximumSourceBytes ||
            ExecutionContract.Serialize(review).Length > 65536)
            throw new ArgumentException("Complete bounded immutable AVC source review required.");
        ExecutionContract.Hash(review.Source.Sha256);
    }
}
