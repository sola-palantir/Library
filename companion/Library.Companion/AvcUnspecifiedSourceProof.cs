using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;

namespace Library.Companion;

// Source review is independent of the strict RF20 sample contract. No
// synthetic color values or source-specific exceptions appear in the plan.
public record AvcUnspecifiedSourceReview(WorkerSource Source, long SourceAssetId, long SourceCopyId,
    string[] OriginalLanguages, ReviewedTrack[] Tracks, bool ConfirmSourceComplete);
public record AvcUnspecifiedSourceProof(string Algorithm, string ReviewSha256, WorkerSource Source,
    string FfmpegSha256, string FfprobeSha256, string ProbeSha256, string StreamsSha256,
    int VideoStreamIndex, SelectedStream[] SelectedStreams, int StreamCount, string SampleAspectRatio,
    MatroskaColourProof Container, AvcBitstreamProof Bitstream, AvcVideoPacketProof VideoPackets,
    AvcFrameProof Frames, Rf20StreamProof[] CopiedPackets);
// Explicit, independently approved v2 read-only review. It can never supply a
// v1 candidate plan; the v1 proof shape and default policy remain unchanged.
public record AvcReviewedPpsSourceReview(AvcUnspecifiedSourceReview Review, string Algorithm,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EditorialClockPolicy = null);
public record AvcReviewedPpsSourceProof(string Algorithm, string ReviewSha256, AvcUnspecifiedSourceProof Core,
    AvcReviewedPpsEvidence ContainerPps, AvcReviewedPpsEvidence AnnexBPps,
    bool Executable = false, bool ArchiveEligible = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AvcEditorialClockEvidence? ContainerEditorialClock = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AvcEditorialClockEvidence? AnnexBEditorialClock = null);
public record AvcUnspecifiedCandidateRequest(AvcUnspecifiedSourceReview Review, string ProofSha256,
    string Profile, string JobId, string TargetRootId, bool ConfirmFullTitle);
public record AvcUnspecifiedCandidatePlan(string CommandSha256, string ProofSha256, string Profile,
    WorkerSource Source, string TargetRootId, SelectedStream[] SelectedStreams,
    string EffectiveRange, string ColourPrimaries, string TransferCharacteristics, string MatrixCoefficients,
    long Frames, string FrameSemanticSha256, bool Executable = false, bool ArchiveEligible = false);

internal static class AvcUnspecifiedProofPolicy
{
    internal const string Algorithm = "avc-unspecified-colour-whole-title-v1";
    internal const string ReviewedPpsAlgorithm = "avc-unspecified-colour-reviewed-pps-whole-title-v2";
    // This affirmative review-bound value authorizes omission ONLY of the parsed
    // progressive clock payload; it is not an encoding or archive authorization.
    internal const string OptionalEditorialClockPolicy = "discard-validated-progressive-avc-editorial-clock-v1";
    // These are explicit planned candidate identities, NOT recognized by the
    // existing native encoder. Separate output-parser qualification is required.
    internal const string CpuPreview = "protected-proof-bound-avc-unspecified-rf20-preview-v1";
    internal const string GpuPreview = "protected-proof-bound-avc-unspecified-nvenc-cq24-preview-v1";
    internal static string Digest<T>(T value) => DerivedMedia.Digest(ExecutionContract.Serialize(value));
    internal static bool Unspecified(string value) => value is "" or "unknown" or "unspecified" or "N/A";
    internal static bool LimitedOrUnspecified(string value) => value == "tv" || Unspecified(value);
    internal static bool ValidSar(string sar)
    {
        var ratio = sar.Split(':');
        return ratio.Length == 2 && int.TryParse(ratio[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n) &&
            int.TryParse(ratio[1], NumberStyles.None, CultureInfo.InvariantCulture, out var d) && n > 0 && d > 0;
    }
    internal static void ValidateReview(AvcUnspecifiedSourceReview review)
    {
        if (review is null || review.Source is null || review.Source.Observation is null ||
            review.SourceAssetId <= 0 || review.SourceCopyId <= 0 || !review.ConfirmSourceComplete ||
            review.OriginalLanguages is null || review.OriginalLanguages.Length > 10 ||
            review.Tracks is null || review.Tracks.Length > 256 ||
            string.IsNullOrEmpty(review.Source.RootId) || string.IsNullOrEmpty(review.Source.RelativePath) ||
            string.IsNullOrEmpty(review.Source.Observation.Identity) ||
            review.Source.Observation.Bytes is <= 0 or > Rf20CandidatePolicy.MaximumSourceBytes ||
            ExecutionContract.Serialize(review).Length > 65536)
            throw new ArgumentException("Complete bounded immutable AVC source review required.");
        ExecutionContract.Hash(review.Source.Sha256);
    }

    internal static void CheckVideoInventory(JsonElement video, string codec, int width, int height, bool requireExplicitLimited)
    {
        var desc = video.GetRawText();
        var sar = DerivedMedia.Text(video, "sample_aspect_ratio");
        var rate = DerivedMedia.Text(video, "r_frame_rate").Split('/');
        if (DerivedMedia.Text(video, "codec_type") != "video" || DerivedMedia.Text(video, "codec_name") != codec ||
            DerivedMedia.Text(video, "pix_fmt") != "yuv420p" || DerivedMedia.Text(video, "field_order") != "progressive" ||
            width is < 16 or > 1920 || height is < 16 or > 1080 || width % 2 != 0 || height % 2 != 0 ||
            DerivedMedia.Text(video, "width") != width.ToString(CultureInfo.InvariantCulture) ||
            DerivedMedia.Text(video, "height") != height.ToString(CultureInfo.InvariantCulture) || !ValidSar(sar) ||
            rate.Length != 2 || !double.TryParse(rate[0], CultureInfo.InvariantCulture, out var n) ||
            !double.TryParse(rate[1], CultureInfo.InvariantCulture, out var d) || d <= 0 ||
            !double.IsFinite(n / d) || n / d is <= 0 or > 60 ||
            !(requireExplicitLimited ? DerivedMedia.Text(video, "color_range") == "tv" : LimitedOrUnspecified(DerivedMedia.Text(video, "color_range"))) ||
            new[] { "color_space", "color_primaries", "color_transfer" }.Any(f => !Unspecified(DerivedMedia.Text(video, f))) ||
            new[] { "HDR", "Dolby", "DOVI", "Mastering display", "Content light", "SMPTE2094", "bt2020", "smpte2084", "arib-std-b67",
                "Display Matrix", "Stereo 3D" }.Any(marker => desc.Contains(marker, StringComparison.OrdinalIgnoreCase)) ||
            video.TryGetProperty("side_data_list", out var sides) &&
                (sides.ValueKind != JsonValueKind.Array || sides.GetArrayLength() != 0))
            throw new IOException("Inventory conflicts with conservative eight-bit limited AVC / unspecified color envelope.");
    }

    internal static bool ContainerTriplet(string value)
    {
        var parts = value.Split(';');
        return parts.Length == 3 &&
            parts[0] is "matrix=absent" or "matrix=code2" &&
            parts[1] is "transfer=absent" or "transfer=code2" &&
            parts[2] is "primaries=absent" or "primaries=code2";
    }
    internal static string ValidateInventory(JsonElement probe, MatroskaColourProof container, out JsonElement video)
    {
        if (!probe.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array ||
            streams.GetArrayLength() is < 1 or > 256 || streams.GetArrayLength() != container.TrackCount ||
            !probe.TryGetProperty("format", out var format) || !DerivedMedia.Text(format, "format_name").Split(',').Contains("matroska"))
            throw new IOException("Bounded verified Matroska inventory required.");
        var actual = streams.EnumerateArray().ToArray();
        if (actual.Select(s => s.GetProperty("index").GetInt32()).Distinct().Count() != actual.Length ||
            actual.Any(s => DerivedMedia.Text(s, "codec_type") is not ("video" or "audio" or "subtitle")) ||
            actual.Count(s => DerivedMedia.Text(s, "codec_type") == "video") != 1)
            throw new IOException("Unsupported or ambiguous Matroska stream inventory.");
        video = actual.Single(s => DerivedMedia.Text(s, "codec_type") == "video");
        CheckVideoInventory(video, "h264", container.Width, container.Height, false);
        if (!DerivedMedia.Text(video, "extradata_hash").Equals("SHA256:" + container.CodecPrivateSha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("FFprobe codec config differs from raw Matroska TrackEntry.");
        if (!probe.TryGetProperty("chapters", out var chapters) || chapters.ValueKind != JsonValueKind.Array || chapters.GetArrayLength() > 4096)
            throw new IOException("Complete bounded chapter inventory required.");
        var duration = Rf20CandidatePolicy.Duration(probe);
        if (duration > 21600) throw new IOException("Whole-title proof exceeds six-hour envelope.");
        return DerivedMedia.ProbeSignature(probe);
    }

    internal static SelectedStream[] SelectReviewed(JsonElement probe, AvcUnspecifiedSourceReview review)
    {
        // Reuse track-role policy only. Explicit stream-copy mode does not
        // manufacture missing range or modify strict RF20 encode eligibility.
        var request = new SampleRequest(review.SourceCopyId, "proof-only", 1, review.OriginalLanguages, review.Tracks,
            true, true, "stream-copy");
        return DerivedMedia.Select(probe, request);
    }

    internal static void MatchProof(AvcUnspecifiedSourceReview review, AvcUnspecifiedSourceProof proof)
    {
        MatchProofCore(review, proof, Algorithm);
        if (proof.Frames.EditorialClockFrames is not null)
            throw new IOException("Strict source-v1 never authorizes editorial clock omission.");
    }

    private static void MatchProofCore(AvcUnspecifiedSourceReview review, AvcUnspecifiedSourceProof proof, string algorithm)
    {
        ValidateReview(review);
        if (proof is null || proof.Source != review.Source || proof.ReviewSha256 != Digest(review) ||
            proof.Algorithm != algorithm || proof.FfmpegSha256 != NativeMediaProcessor.FfmpegSha256 ||
            proof.FfprobeSha256 != NativeMediaProcessor.FfprobeSha256 || proof.SelectedStreams is null ||
            proof.Container is null || proof.Bitstream is null || proof.VideoPackets is null || proof.Frames is null || proof.CopiedPackets is null ||
            proof.StreamCount != proof.Container.TrackCount || proof.StreamCount is < 1 or > 256 ||
            !ValidSar(proof.SampleAspectRatio) ||
            proof.Container.CodecId != "V_MPEG4/ISO/AVC" ||
            proof.Container.RangeEvidence is not ("absent" or "unspecified" or "broadcast-limited") ||
            !ContainerTriplet(proof.Container.ColourTripletEvidence) ||
            proof.Bitstream.RangeEvidence is not ("explicit-limited" or "inferred-limited") ||
            proof.Bitstream.ColourTripletEvidence is not ("explicit-unspecified" or "omitted-unspecified") ||
            proof.Container.SpsSha256 != proof.Bitstream.SpsSha256 || proof.Container.PpsSha256 != proof.Bitstream.PpsSha256 ||
            proof.Container.Width != proof.Bitstream.Width || proof.Container.Height != proof.Bitstream.Height ||
            proof.Bitstream.Bytes <= 0 || proof.Bitstream.Bytes > review.Source.Observation.Bytes ||
            proof.Bitstream.Nals <= 0 || proof.Bitstream.Sps <= 0 || proof.Bitstream.Pps <= 0 ||
            proof.Bitstream.Pictures <= 0 || proof.Bitstream.Pictures != proof.Frames.Count ||
            proof.Bitstream.Pictures != proof.VideoPackets.Count || proof.Bitstream.Pictures != proof.Container.VideoBlockCount ||
            proof.VideoPackets.Bytes <= 0 || proof.VideoPackets.Bytes > review.Source.Observation.Bytes ||
            proof.Container.VideoPayloadBytes != proof.VideoPackets.Bytes ||
            proof.Container.VideoPayloadSha256 != proof.VideoPackets.PayloadSha256 ||
            proof.Container.NonConfigNals <= 0 || proof.Container.NonConfigNals != proof.Bitstream.NonConfigNals ||
            proof.Container.NonConfigNalSha256 != proof.Bitstream.NonConfigNalSha256 ||
            proof.SelectedStreams.Length is < 2 or > 256 ||
            proof.SelectedStreams.Select(s => s.Index).Distinct().Count() != proof.SelectedStreams.Length ||
            proof.SelectedStreams.Count(s => s.Type == "video" && s.Index == proof.VideoStreamIndex) != 1 ||
            proof.SelectedStreams.Count(s => s.Type == "video") != 1 ||
            proof.SelectedStreams.All(s => s.Type != "audio") ||
            proof.SelectedStreams.Any(s => s.Type is not ("video" or "audio" or "subtitle")) ||
            !proof.CopiedPackets.Select(p => p.Index).SequenceEqual(proof.SelectedStreams.Where(s => s.Type != "video").Select(s => s.Index)) ||
            proof.CopiedPackets.Any(p => p.Count < 0) ||
            proof.SelectedStreams.Where(s => s.Type == "audio").Any(s => proof.CopiedPackets.Single(p => p.Index == s.Index).Count == 0))
            throw new IOException("AVC source evidence does not establish complete matching limited/unspecified semantics.");
        foreach (var digest in new[] { proof.ProbeSha256, proof.StreamsSha256, proof.Container.CodecPrivateSha256,
            proof.Container.MetadataSha256, proof.Container.SpsSha256, proof.Container.PpsSha256, proof.Bitstream.AnnexBSha256,
            proof.Bitstream.ParameterSetSha256, proof.VideoPackets.Sha256, proof.VideoPackets.PayloadSha256, proof.Container.VideoPayloadSha256,
            proof.Container.NonConfigNalSha256, proof.Bitstream.NonConfigNalSha256, proof.Frames.RawSha256, proof.Frames.SemanticSha256 })
            ExecutionContract.Hash(digest);
        foreach (var proofPacket in proof.CopiedPackets) ExecutionContract.Hash(proofPacket.Sha256);
    }

    internal static void ValidateReviewedPpsReview(AvcReviewedPpsSourceReview review, IReadOnlySet<string> approvals)
    {
        if (review is null || review.Algorithm != ReviewedPpsAlgorithm ||
            review.EditorialClockPolicy is not (null or OptionalEditorialClockPolicy) || !approvals.Contains(Digest(review)))
            throw new IOException("Exact locally approved reviewed-PPS v2 source review required.");
        ValidateReview(review.Review);
    }

    internal static void MatchReviewedPpsProof(AvcReviewedPpsSourceReview review, AvcReviewedPpsSourceProof proof,
        IReadOnlySet<string> approvals)
    {
        ValidateReviewedPpsReview(review, approvals);
        if (proof is null || proof.Algorithm != ReviewedPpsAlgorithm || proof.ReviewSha256 != Digest(review) ||
            proof.Core is null || proof.ContainerPps is null || proof.AnnexBPps is null || proof.Executable || proof.ArchiveEligible)
            throw new IOException("Incomplete non-executable reviewed-PPS v2 proof.");
        MatchProofCore(review.Review, proof.Core, ReviewedPpsAlgorithm);
        var p = proof.ContainerPps;
        if (p != proof.AnnexBPps || p.BaselinePpsSha256 != proof.Core.Container.PpsSha256 ||
            p.BaselinePpsSha256 != proof.Core.Bitstream.PpsSha256 ||
            p.VariantCount is < 1 or > 104 || p.Transitions < p.VariantCount - 1 ||
            p.Transitions > proof.Core.Bitstream.Pps || p.VclNals < proof.Core.Frames.Count ||
            p.VclNals > proof.Core.Bitstream.NonConfigNals)
            throw new IOException("Independent Matroska and Annex-B reviewed-PPS histories do not match.");
        foreach (var hash in new[] { p.BaselinePpsSha256, p.VariantSetSha256, p.TransitionSha256, p.ActivePpsSequenceSha256 })
            ExecutionContract.Hash(hash);
        if (review.EditorialClockPolicy is null)
        {
            if (proof.ContainerEditorialClock is not null || proof.AnnexBEditorialClock is not null ||
                proof.Core.Frames.EditorialClockFrames is not null)
                throw new IOException("Strict reviewed-PPS source review does not authorize editorial clock omission.");
        }
        else
        {
            var clock = proof.ContainerEditorialClock;
            if (clock is null || clock != proof.AnnexBEditorialClock ||
                clock.Policy != OptionalEditorialClockPolicy || clock.NumUnitsInTick != 1001 ||
                clock.TimeScale != 48000 || clock.TimeOffsetBits != 24 ||
                clock.Clocks <= 0 || clock.Clocks != proof.Core.Frames.Count ||
                clock.Clocks != proof.Core.Frames.EditorialClockFrames)
                throw new IOException("Independent source clock histories and decoded clock count do not establish complete authorized optional editorial metadata.");
            ExecutionContract.Hash(clock.SemanticSha256);
        }
    }

    internal static void ValidateCandidate(AvcUnspecifiedCandidateRequest request, IReadOnlySet<string> approvals)
    {
        if (request is null || !request.ConfirmFullTitle || request.Profile is not (CpuPreview or GpuPreview) ||
            !Guid.TryParseExact(request.JobId, "N", out _) || string.IsNullOrWhiteSpace(request.TargetRootId) ||
            !approvals.Contains(Digest(request)))
            throw new IOException("Exact locally approved proof-bound candidate preview required.");
        ValidateReview(request.Review);
        ExecutionContract.Hash(request.ProofSha256);
    }

    internal static AvcUnspecifiedCandidatePlan BuildPlan(AvcUnspecifiedCandidateRequest request,
        AvcUnspecifiedSourceProof freshlyRecomputedProof, IReadOnlySet<string> approvals)
    {
        ValidateCandidate(request, approvals);
        MatchProof(request.Review, freshlyRecomputedProof);
        if (Digest(freshlyRecomputedProof) != request.ProofSha256)
            throw new IOException("Current pinned source proof differs from immutable local approval.");
        return new(Digest(request), request.ProofSha256, request.Profile, request.Review.Source, request.TargetRootId,
            freshlyRecomputedProof.SelectedStreams, "limited", "unspecified", "unspecified", "unspecified",
            freshlyRecomputedProof.Frames.Count, freshlyRecomputedProof.Frames.SemanticSha256);
    }

    // Preliminary output inventory requirement for the future separate HEVC
    // proof gate. This function cannot certify an encoded candidate on its own.
    // Explicit limited range can represent the proven source default; all three
    // unknown color descriptors must remain unknown rather than becoming BT.709.
    internal static void ValidateOutputUnspecifiedInventory(JsonElement outputVideo, AvcUnspecifiedSourceProof proof)
    {
        CheckVideoInventory(outputVideo, "hevc", proof.Container.Width, proof.Container.Height, true);
        if (DerivedMedia.Text(outputVideo, "sample_aspect_ratio") != proof.SampleAspectRatio)
            throw new IOException("Output sample aspect ratio changed.");
    }
}

// Offline read-only inspection only. Neither this class nor its proof-bound
// plan creates a file, writes a catalog, starts encoding or registers media.
public sealed class WindowsAvcUnspecifiedSourceInspector
{
    readonly WindowsWorkerConfiguration configuration;
    readonly string toolsRoot;
    public WindowsAvcUnspecifiedSourceInspector(WindowsWorkerConfiguration configuration, string toolsRoot)
    {
        this.configuration = configuration with { Roots = configuration.Roots.ToArray() };
        if (string.IsNullOrWhiteSpace(toolsRoot) || !Path.IsPathFullyQualified(toolsRoot))
            throw new ArgumentException("Pinned tool root required.");
        this.toolsRoot = Path.GetFullPath(toolsRoot).TrimEnd('\\', '/');
        foreach (var path in this.configuration.Roots.Select(r => r.Path).Append(this.configuration.StateRoot))
        {
            var other = Path.GetFullPath(path).TrimEnd('\\', '/');
            if (other.Equals(this.toolsRoot, StringComparison.OrdinalIgnoreCase) ||
                other.StartsWith(this.toolsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                this.toolsRoot.StartsWith(other + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Pinned tool root must be separate from source, staging and state roots.");
        }
    }
    static async Task<string> Hash(FileStream file, CancellationToken ct)
    {
        file.Position = 0;
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
        file.Position = 0; return hash;
    }
    public async Task<AvcUnspecifiedSourceProof> InspectAsync(AvcUnspecifiedSourceReview input, CancellationToken cancellation) =>
        (await InspectCoreAsync(input, false, false, cancellation)).Core;

    public async Task<AvcReviewedPpsSourceProof> InspectReviewedPpsAsync(AvcReviewedPpsSourceReview input,
        IReadOnlySet<string> approvedReviewDigests, CancellationToken cancellation)
    {
        var review = JsonSerializer.Deserialize<AvcReviewedPpsSourceReview>(ExecutionContract.Serialize(input), ExecutionContract.Json)!;
        var approvals = approvedReviewDigests.ToHashSet(StringComparer.Ordinal);
        AvcUnspecifiedProofPolicy.ValidateReviewedPpsReview(review, approvals);
        var result = await InspectCoreAsync(review.Review, true, review.EditorialClockPolicy == AvcUnspecifiedProofPolicy.OptionalEditorialClockPolicy, cancellation);
        return ReviewedProof(review, approvals, result);
    }

    // The isolated candidate owns the source, scope and tool read handles for its
    // entire lifetime. Recompute the same approved read-only proof on those exact
    // handles, never release them or reopen the source pathname.
    internal async Task<AvcReviewedPpsSourceProof> InspectReviewedPpsPinnedAsync(AvcReviewedPpsSourceReview input,
        IReadOnlySet<string> approvedReviewDigests, Scope source, FileStream original,
        Scope tools, FileStream ffmpeg, FileStream ffprobe, CancellationToken cancellation, Action<string>? phase = null)
    {
        var review = JsonSerializer.Deserialize<AvcReviewedPpsSourceReview>(ExecutionContract.Serialize(input), ExecutionContract.Json)!;
        var approvals = approvedReviewDigests.ToHashSet(StringComparer.Ordinal);
        AvcUnspecifiedProofPolicy.ValidateReviewedPpsReview(review, approvals);
        var result = await InspectPinnedCoreAsync(review.Review, true, review.EditorialClockPolicy == AvcUnspecifiedProofPolicy.OptionalEditorialClockPolicy, source, original, tools, ffmpeg, ffprobe, cancellation, phase);
        return ReviewedProof(review, approvals, result);
    }

    private static AvcReviewedPpsSourceProof ReviewedProof(AvcReviewedPpsSourceReview review, IReadOnlySet<string> approvals,
        (AvcUnspecifiedSourceProof Core, AvcReviewedPpsEvidence? ContainerPps, AvcReviewedPpsEvidence? AnnexBPps,
            AvcEditorialClockEvidence? ContainerClock, AvcEditorialClockEvidence? AnnexBClock) result)
    {
        var proof = new AvcReviewedPpsSourceProof(AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm,
            AvcUnspecifiedProofPolicy.Digest(review), result.Core, result.ContainerPps!, result.AnnexBPps!,
            ContainerEditorialClock: result.ContainerClock, AnnexBEditorialClock: result.AnnexBClock);
        AvcUnspecifiedProofPolicy.MatchReviewedPpsProof(review, proof, approvals);
        return proof;
    }

    private WorkerRoot SourceRoot(AvcUnspecifiedSourceReview review) =>
        configuration.Roots.SingleOrDefault(r => r.Id == review.Source.RootId && r.Role is "source" or "library")
        ?? throw new ArgumentException("Proof requires an explicit source/library root.");

    private async Task<(AvcUnspecifiedSourceProof Core, AvcReviewedPpsEvidence? ContainerPps, AvcReviewedPpsEvidence? AnnexBPps,
        AvcEditorialClockEvidence? ContainerClock, AvcEditorialClockEvidence? AnnexBClock)>
        InspectCoreAsync(AvcUnspecifiedSourceReview input, bool reviewedPps, bool optionalEditorialClock, CancellationToken cancellation)
    {
        var review = JsonSerializer.Deserialize<AvcUnspecifiedSourceReview>(ExecutionContract.Serialize(input), ExecutionContract.Json)!;
        AvcUnspecifiedProofPolicy.ValidateReview(review);
        WindowsMediaWorker.ValidateRoots(configuration);
        cancellation.ThrowIfCancellationRequested();
        using var source = new Scope(SourceRoot(review).Path);
        using var original = source.Read(review.Source.RelativePath);
        using var tools = new Scope(toolsRoot);
        using var ffmpeg = tools.Read("bin/ffmpeg.exe"); using var ffprobe = tools.Read("bin/ffprobe.exe");
        return await InspectPinnedCoreAsync(review, reviewedPps, optionalEditorialClock, source, original, tools, ffmpeg, ffprobe, cancellation, null);
    }

    private async Task<(AvcUnspecifiedSourceProof Core, AvcReviewedPpsEvidence? ContainerPps, AvcReviewedPpsEvidence? AnnexBPps,
        AvcEditorialClockEvidence? ContainerClock, AvcEditorialClockEvidence? AnnexBClock)>
        InspectPinnedCoreAsync(AvcUnspecifiedSourceReview review, bool reviewedPps, bool optionalEditorialClock, Scope source, FileStream original,
            Scope tools, FileStream ffmpeg, FileStream ffprobe, CancellationToken cancellation, Action<string>? phase)
    {
        AvcUnspecifiedProofPolicy.ValidateReview(review);
        WindowsMediaWorker.ValidateRoots(configuration);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromHours(12)); var ct = deadline.Token;
        ct.ThrowIfCancellationRequested();
        static string NormalizeRoot(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');
        if (!NormalizeRoot(source.Root).Equals(NormalizeRoot(SourceRoot(review).Path), StringComparison.Ordinal) ||
            !NormalizeRoot(tools.Root).Equals(toolsRoot, StringComparison.Ordinal))
            throw new IOException("Pinned source or tool scope differs from the configured roots.");
        async Task CheckOriginal()
        {
            source.AssertPinnedRead(review.Source.RelativePath, original);
            if (WindowsPublication.Observe(original) != review.Source.Observation ||
                await Hash(original, ct) != review.Source.Sha256 ||
                WindowsPublication.Observe(original) != review.Source.Observation)
                throw new IOException("Pinned source changed or differs from the exact reviewed SHA-256/observation.");
        }
        tools.AssertPinnedRead("bin/ffmpeg.exe", ffmpeg);
        tools.AssertPinnedRead("bin/ffprobe.exe", ffprobe);
        var ffmpegObservation = WindowsPublication.Observe(ffmpeg);
        var ffprobeObservation = WindowsPublication.Observe(ffprobe);
        async Task CheckTools()
        {
            tools.AssertPinnedRead("bin/ffmpeg.exe", ffmpeg);
            tools.AssertPinnedRead("bin/ffprobe.exe", ffprobe);
            if (WindowsPublication.Observe(ffmpeg) != ffmpegObservation || WindowsPublication.Observe(ffprobe) != ffprobeObservation ||
                await Hash(ffmpeg, ct) != NativeMediaProcessor.FfmpegSha256 || await Hash(ffprobe, ct) != NativeMediaProcessor.FfprobeSha256 ||
                WindowsPublication.Observe(ffmpeg) != ffmpegObservation || WindowsPublication.Observe(ffprobe) != ffprobeObservation)
                throw new IOException("Only the unchanged pinned native media tools are accepted.");
        }
        await CheckOriginal();
        await CheckTools();
        phase?.Invoke("preflight-inventory");
        MatroskaColourProof container;
        AvcReviewedPpsEvidence? containerPps = null, annexBPps = null;
        AvcEditorialClockEvidence? containerClock = null, annexBClock = null;
        byte[]? baselineSps = null, baselinePps = null;
        if (optionalEditorialClock)
            (container, containerPps, baselineSps, baselinePps, containerClock) =
                MatroskaUnspecifiedColourInspector.InspectReviewedPpsWithOptionalEditorialClock(original, ct);
        else if (reviewedPps)
            (container, containerPps, baselineSps, baselinePps) = MatroskaUnspecifiedColourInspector.InspectReviewedPps(original, ct);
        else container = MatroskaUnspecifiedColourInspector.Inspect(original, ct);
        string[] ProbeArgs(string[] args) => ["-v", "error", "-max_alloc", "67108864", "-threads", "2",
            "-protocol_whitelist", "fd", "-format_whitelist", "matroska,webm", .. args];
        async Task Probe(string[] args, Stream sink, long bound)
        {
            var result = await NativeProcess.RunFullTitle(tools.Resolve("bin/ffprobe.exe"), ProbeArgs(args),
                original, sink, bound, ct);
            if (result.ExitCode != 0 || !string.IsNullOrWhiteSpace(result.Stderr))
                throw new IOException(WindowsRf20CandidateWorker.NativeFailure("AVC source proof", result));
        }
        JsonElement probe;
        using (var inventory = new MemoryStream())
        {
            await Probe(["-show_format", "-show_streams", "-show_chapters", "-show_data_hash", "sha256", "-of", "json", "fd:"], inventory, 4 << 20);
            using var parsed = JsonDocument.Parse(inventory.ToArray(), new JsonDocumentOptions { MaxDepth = 64 });
            probe = parsed.RootElement.Clone();
        }
        var streamSignature = AvcUnspecifiedProofPolicy.ValidateInventory(probe, container, out var video);
        if (optionalEditorialClock && DerivedMedia.Text(video, "r_frame_rate") != "24000/1001")
            throw new IOException("Optional editorial metadata is qualified only against the exact 24000/1001 progressive source rate.");
        var selected = AvcUnspecifiedProofPolicy.SelectReviewed(probe, review);
        var videoIndex = video.GetProperty("index").GetInt32();
        var sar = DerivedMedia.Text(video, "sample_aspect_ratio");

        phase?.Invoke("preflight-frames");
        AvcBitstreamProof bits;
        using (var scanner = reviewedPps
            ? new AvcUnspecifiedColourScanner(review.Source.Observation.Bytes, baselineSps!, baselinePps!, optionalEditorialClock)
            : new AvcUnspecifiedColourScanner(review.Source.Observation.Bytes))
        {
            var result = await NativeProcess.RunAvcUnspecifiedProof(tools.Resolve("bin/ffmpeg.exe"), original, scanner,
                review.Source.Observation.Bytes, ct);
            if (result.ExitCode != 0 || !string.IsNullOrWhiteSpace(result.Stderr))
                throw new IOException(WindowsRf20CandidateWorker.NativeFailure("AVC Annex-B proof", result));
            bits = scanner.Complete();
            if (reviewedPps) annexBPps = scanner.GetReviewedPpsEvidence();
            if (optionalEditorialClock) annexBClock = scanner.GetEditorialClockEvidence();
            if (result.OutputBytes != bits.Bytes) throw new IOException("Incomplete Annex-B proof byte accounting.");
        }
        AvcFrameProof frames;
        using (var frameSink = new AvcUnspecifiedFramePacketProof(true, videoIndex, container.Width, container.Height, sar, optionalEditorialClock: optionalEditorialClock))
        {
            await Probe(AvcUnspecifiedFramePacketProof.Arguments(true, optionalEditorialClock), frameSink, Rf20CandidatePolicy.EvidenceBytes);
            frames = frameSink.CompleteFrames();
        }
        phase?.Invoke("preflight-packets");
        AvcVideoPacketProof packets;
        using (var packetSink = new AvcUnspecifiedFramePacketProof(false, videoIndex, container.Width, container.Height, sar))
        {
            await Probe(AvcUnspecifiedFramePacketProof.Arguments(false), packetSink, Rf20CandidatePolicy.EvidenceBytes);
            packets = packetSink.CompletePackets();
        }
        Rf20StreamProof[] copied;
        using (var copiedSink = new Rf20EvidenceSink(selected, false, false, video,
            probe.GetProperty("streams").EnumerateArray().Select(s => s.GetProperty("index").GetInt32())))
        {
            await Probe(Rf20EvidenceSink.Arguments(false), copiedSink, Rf20CandidatePolicy.EvidenceBytes);
            copied = copiedSink.Complete();
        }
        await CheckOriginal();
        await CheckTools();
        var proof = new AvcUnspecifiedSourceProof(reviewedPps ? AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm : AvcUnspecifiedProofPolicy.Algorithm,
            AvcUnspecifiedProofPolicy.Digest(review),
            review.Source, NativeMediaProcessor.FfmpegSha256, NativeMediaProcessor.FfprobeSha256,
            AvcUnspecifiedProofPolicy.Digest(probe), streamSignature, videoIndex, selected, probe.GetProperty("streams").GetArrayLength(),
            sar, container, bits, packets, frames, copied);
        if (!reviewedPps) AvcUnspecifiedProofPolicy.MatchProof(review, proof);
        return (proof, containerPps, annexBPps, containerClock, annexBClock);
    }

    public async Task<AvcUnspecifiedCandidatePlan> PrepareCandidateAsync(AvcUnspecifiedCandidateRequest input,
        IReadOnlySet<string> approvedCommandDigests, CancellationToken ct)
    {
        var request = JsonSerializer.Deserialize<AvcUnspecifiedCandidateRequest>(ExecutionContract.Serialize(input), ExecutionContract.Json)!;
        var approvals = approvedCommandDigests.ToHashSet(StringComparer.Ordinal);
        AvcUnspecifiedProofPolicy.ValidateCandidate(request, approvals);
        if (!configuration.Roots.Any(r => r.Id == request.TargetRootId && r.Role == "staging"))
            throw new ArgumentException("Explicit isolated staging root required for candidate plan.");
        var fresh = await InspectAsync(request.Review, ct);
        return AvcUnspecifiedProofPolicy.BuildPlan(request, fresh, approvals);
    }
}
