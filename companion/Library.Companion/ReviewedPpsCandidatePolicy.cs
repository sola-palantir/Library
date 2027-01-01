using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;

namespace Library.Companion;

// Distinct local-only candidate contracts. Neither implements the media API or
// produces WorkerResult/Archive validation evidence.
public record ReviewedPpsCandidateCommand(AvcReviewedPpsSourceReview SourceReview, string SourceProofSha256,
    string JobId, string TargetRootId, string Profile, bool ConfirmFullTitle,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DtsDurationPolicy = null);
public record ReviewedPpsCandidateResult(string CommandSha256, string Profile, WorkerSource Source,
    string TargetRootId, string RelativePath, FileObservation Output, string Sha256,
    AvcReviewedPpsSourceProof SourceProof, HevcReviewedPpsOutputProof OutputProof, long PeakCommittedBytes,
    bool ArchiveEligible = false);

internal static class ReviewedPpsCandidatePolicy
{
    internal const string Cpu = "protected-reviewed-pps-v2-1080-rf20-slow-v1";
    internal const string Gpu = "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1";
    internal const string JournalPrefix = "reviewed-pps-";
    internal static string Digest(ReviewedPpsCandidateCommand command) => AvcUnspecifiedProofPolicy.Digest(command);
    internal static string Destination(ReviewedPpsCandidateCommand command) =>
        $"{(command.Profile == Gpu ? "reviewed-pps-nvenc-cq24" : "reviewed-pps-rf20")}-{command.JobId}.mkv";

    internal static void Validate(ReviewedPpsCandidateCommand command, IReadOnlySet<string> approvals)
    {
        if (command is null || command.SourceReview is null || command.SourceReview.Review is null ||
            !command.ConfirmFullTitle || command.Profile is not (Cpu or Gpu) ||
            command.DtsDurationPolicy is not (null or DtsDefaultDurationNormalizationProof.Algorithm) ||
            !Guid.TryParseExact(command.JobId, "N", out _) || string.IsNullOrWhiteSpace(command.TargetRootId) ||
            command.TargetRootId == command.SourceReview.Review.Source?.RootId ||
            ExecutionContract.Serialize(command).Length > 65536 || !approvals.Contains(Digest(command)))
            throw new IOException("Exact locally approved immutable reviewed-PPS v2 full-title candidate required.");
        ExecutionContract.Hash(command.SourceProofSha256);
        // The exact worker command approval includes the entire source review.
        // This digest is derived locally only after the command is approved.
        AvcUnspecifiedProofPolicy.ValidateReviewedPpsReview(command.SourceReview,
            new HashSet<string>(StringComparer.Ordinal) { AvcUnspecifiedProofPolicy.Digest(command.SourceReview) });
    }

    internal static void MatchSource(ReviewedPpsCandidateCommand command, AvcReviewedPpsSourceProof proof)
    {
        AvcUnspecifiedProofPolicy.MatchReviewedPpsProof(command.SourceReview, proof,
            new HashSet<string>(StringComparer.Ordinal) { AvcUnspecifiedProofPolicy.Digest(command.SourceReview) });
        if (AvcUnspecifiedProofPolicy.Digest(proof) != command.SourceProofSha256)
            throw new IOException("Fresh pinned v2 source proof differs from exact approved command.");
    }

    // The independent output verifier only qualifies left chroma location.
    // Refuse an otherwise valid v2 source that would be ineligible before
    // reserving or encoding, not after spending a full-title encode.
    internal static void CheckSourceInventory(AvcReviewedPpsSourceProof proof, JsonElement inventory)
    {
        if (AvcUnspecifiedProofPolicy.Digest(inventory) != proof.Core.ProbeSha256)
            throw new IOException("Current encode inventory differs from exact pinned source proof.");
        var video = inventory.GetProperty("streams").EnumerateArray()
            .Single(s => s.GetProperty("index").GetInt32() == proof.Core.VideoStreamIndex);
        if (DerivedMedia.Text(video, "chroma_location") != "left")
            throw new IOException("Only independently observed left chroma siting is qualified for this candidate encoder.");
    }

    internal static string[] Arguments(ReviewedPpsCandidateCommand command, AvcReviewedPpsSourceProof proof)
    {
        MatchSource(command, proof);
        var selection = proof.Core.SelectedStreams;
        var args = new List<string> { "-nostdin", "-hide_banner", "-v", "error", "-xerror", "-max_alloc", "67108864",
            "-protocol_whitelist", "fd", "-format_whitelist", "matroska,webm", "-noautorotate", "-threads", "4",
            "-copyts", "-i", "fd:" };
        foreach (var stream in selection) args.AddRange(["-map", $"0:{stream.Index}"]);
        args.AddRange(["-map_metadata", "0", "-map_chapters", "0", "-c", "copy"]);
        switch (command.Profile)
        {
            case Gpu:
                args.AddRange(["-c:v:0", "hevc_nvenc", "-preset:v:0", "p7", "-tune:v:0", "hq",
                    "-rc:v:0", "vbr", "-cq:v:0", "24", "-b:v:0", "0", "-profile:v:0", "main",
                    "-extra_sei", "0", "-udu_sei", "0"]);
                if (command.SourceReview.EditorialClockPolicy == AvcUnspecifiedProofPolicy.OptionalEditorialClockPolicy)
                    args.AddRange(["-s12m_tc", "0"]); // explicit approved editorial clock omission only
                break;
            case Cpu:
                args.AddRange(["-c:v:0", "libx265", "-crf:v:0", "20", "-preset:v:0", "slow",
                    "-profile:v:0", "main", "-x265-params",
                    "pools=6:frame-threads=2:range=limited:colorprim=2:transfer=2:colormatrix=2:info=0:log-level=error",
                    "-a53cc", "0", "-udu_sei", "0"]); break;
            default: throw new IOException("Unknown reviewed-PPS candidate profile.");
        }
        // Source proof independently establishes limited range plus an unspecified
        // triplet. Numeric 2 encodes H.265 unspecified, never BT.709 or HDR.
        // hevc_metadata makes the permitted range/triplet explicit even for an
        // encoder that omits the VUI. Output parser must prove the actual syntax.
        args.AddRange(["-pix_fmt:v:0", "yuv420p", "-fps_mode:v:0", "passthrough", "-enc_time_base:v:0", "demux",
            "-color_range", "tv", "-color_primaries", "2", "-color_trc", "2", "-colorspace", "2",
            "-bsf:v:0", "hevc_metadata=video_full_range_flag=0:colour_primaries=2:transfer_characteristics=2:matrix_coefficients=2",
            "-max_muxing_queue_size", "512", "-muxing_queue_data_threshold", "16777216", "-avoid_negative_ts", "disabled"]);
        for (var i = 0; i < selection.Length; i++)
        {
            var stream = selection[i];
            args.AddRange([$"-disposition:{i}", stream.Dispositions.Length == 0 ? "0" : string.Join('+', stream.Dispositions)]);
            if (stream.Language.Length > 0) args.AddRange([$"-metadata:s:{i}", $"language={stream.Language}"]);
        }
        args.AddRange(["-fs", command.SourceReview.Review.Source.Observation.Bytes.ToString(CultureInfo.InvariantCulture),
            "-f", "matroska", "-y", "fd:"]);
        return args.ToArray();
    }

    internal static void Match(ReviewedPpsCandidateCommand command, ReviewedPpsCandidateResult result)
    {
        if (result is null || result.SourceProof is null || result.OutputProof is null || result.Output is null ||
            result.ArchiveEligible || result.CommandSha256 != Digest(command) || result.Profile != command.Profile ||
            result.Source != command.SourceReview.Review.Source || result.TargetRootId != command.TargetRootId ||
            result.RelativePath != Destination(command) || result.Output.Bytes <= 0 ||
            result.Output.Bytes > result.Source.Observation.Bytes || string.IsNullOrEmpty(result.Output.Identity) ||
            result.Output.Identity == result.Source.Observation.Identity ||
            result.PeakCommittedBytes is <= 0 or > (8L << 30) || ExecutionContract.Serialize(result).Length > 131072)
            throw new IOException("Reviewed-PPS candidate receipt does not match immutable command.");
        ExecutionContract.Hash(result.Sha256);
        MatchSource(command, result.SourceProof);
        var candidate = new WorkerSource(command.TargetRootId, Destination(command) + ".partial", result.Output, result.Sha256);
        HevcUnspecifiedOutputPolicy.MatchReviewedPpsOutput(command.SourceReview, result.SourceProof,
            command.SourceProofSha256, candidate, result.OutputProof, command.DtsDurationPolicy);
        if (result.OutputProof.Core.Bitstream.ColourTripletEvidence != "explicit-unspecified")
            throw new IOException("Candidate encoder must produce explicit code-2 unknown colour triplet.");
        CheckProfileTiming(command.Profile, result.OutputProof.Core.Bitstream);
    }

    // Candidate-specific qualification is narrower than generic syntax proof.
    // The pinned x265 profile must not introduce HRD timing; the independently
    // observed pinned NVENC output emits one 16/6-bit timing payload per picture.
    internal static void CheckProfileTiming(string profile, HevcBitstreamProof bits)
    {
        if (profile == Cpu && bits.PictureTimingSeiPayloads == 0 &&
            bits.PictureTimingAuCpbDelayBits == 0 && bits.PictureTimingDpbOutputDelayBits == 0 &&
            bits.ShortTermSpsSets == 0 && bits.ShortTermSpsNegativePictures == 0 &&
            bits.ShortTermSpsSelectedSlices == 0 && bits.ShortTermSliceExplicitSets == 0) return;
        if (profile == Gpu && bits.Pictures > 0 && bits.PictureTimingSeiPayloads == bits.Pictures &&
            bits.Sei == bits.Pictures && bits.PictureTimingAuCpbDelayBits == 16 && bits.PictureTimingDpbOutputDelayBits == 6 &&
            bits.ShortTermSpsSets == 1 && bits.ShortTermSpsNegativePictures == 5 && bits.ShortTermSpsSelectedSlices == 0 &&
            bits.IdrPictures > 0 && bits.IdrPictures <= bits.Pictures && bits.ShortTermSliceExplicitSets == bits.Pictures - bits.IdrPictures) return;
        throw new IOException("Encoder timing/reference syntax differs from the exact qualified candidate profile.");
    }

    // Global exclusive media-worker lease prevents concurrent work; durable
    // reservations also refuse any different command targeting this same source.
    internal static void CheckReservations(Scope state, WorkerJournal journal, ReviewedPpsCandidateCommand command)
    {
        var source = command.SourceReview.Review.Source;
        var asset = command.SourceReview.Review.SourceAssetId;
        var copy = command.SourceReview.Review.SourceCopyId;
        CheckReviewedReservations(state, journal, asset, copy, source.Observation.Identity, command.JobId, sameWorker: true);
        foreach (var path in Directory.EnumerateFiles(state.Root, "rf20-*.candidate-intent.json"))
        {
            var name = Path.GetFileName(path);
            var other = journal.Read<Rf20CandidateCommand>(name) ?? throw new IOException("Invalid strict candidate reservation.");
            Rf20CandidatePolicy.Validate(other, new HashSet<string>(StringComparer.Ordinal) { Rf20CandidatePolicy.Digest(other) });
            if (name != "rf20-" + other.ReviewedSource.JobId + ".candidate-intent.json")
                throw new IOException("Strict reservation filename differs from immutable command.");
            if (other.ReviewedSource.JobId == command.JobId || other.ReviewedSource.Plan.SourceAssetId == asset ||
                other.ReviewedSource.Plan.Request.SourceCopyId == copy || other.ReviewedSource.Source.Observation.Identity == source.Observation.Identity)
                throw new IOException("A strict candidate already reserves this source or job identity.");
        }
    }

    internal static void CheckReviewedReservations(Scope state, WorkerJournal journal, long asset, long copy,
        string identity, string jobId, bool sameWorker)
    {
        foreach (var path in Directory.EnumerateFiles(state.Root, JournalPrefix + "*.candidate-intent.json"))
        {
            var name = Path.GetFileName(path);
            var other = journal.Read<ReviewedPpsCandidateCommand>(name) ?? throw new IOException("Invalid reviewed-PPS reservation.");
            Validate(other, new HashSet<string>(StringComparer.Ordinal) { Digest(other) });
            if (name != JournalPrefix + other.JobId + ".candidate-intent.json")
                throw new IOException("Reviewed-PPS reservation filename differs from immutable command.");
            if (sameWorker && other.JobId == jobId) continue; // caller separately matched immutable same-job intent
            if (other.JobId == jobId || other.SourceReview.Review.SourceAssetId == asset ||
                other.SourceReview.Review.SourceCopyId == copy || other.SourceReview.Review.Source.Observation.Identity == identity)
                throw new IOException("Another reviewed-PPS candidate already reserves this source or job identity.");
        }
    }
}
