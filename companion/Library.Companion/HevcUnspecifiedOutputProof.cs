using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;

namespace Library.Companion;

// Verification evidence only; not a worker result, publication or archive approval.
public record HevcUnspecifiedOutputReview(AvcUnspecifiedSourceReview SourceReview, string SourceProofSha256,
    WorkerSource Candidate);
public record HevcUnspecifiedOutputProof(string Algorithm, string ReviewSha256, string SourceProofSha256,
    WorkerSource Source, WorkerSource Candidate, string FfmpegSha256, string FfprobeSha256, string ProbeSha256,
    string ChapterSha256, HevcMatroskaColourProof Container, HevcBitstreamProof Bitstream,
    AvcVideoPacketProof VideoPackets, AvcFrameProof Frames, Rf20StreamProof[] CopiedPackets,
    bool ArchiveEligible = false, bool Executable = false);

// Separate v2 wrapper. It binds the exact full reviewed-PPS source proof
// (including parameter-set history), not just its reusable core observations.
public record HevcReviewedPpsOutputProof(string Algorithm, string ReviewSha256, string SourceProofSha256,
    HevcUnspecifiedOutputProof Core, bool ArchiveEligible = false, bool Executable = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DtsDurationDiagnostic? DtsNormalization = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DtsNormalizationSha256 = null);

internal static class HevcUnspecifiedOutputPolicy
{
    internal const string Algorithm = "hevc-unspecified-colour-output-proof-v1";
    internal const string ReviewedPpsAlgorithm = "hevc-unspecified-colour-reviewed-pps-output-proof-v2";

    internal static void ValidateReview(HevcUnspecifiedOutputReview review, IReadOnlySet<string> approvals)
    {
        if (review is null || !approvals.Contains(AvcUnspecifiedProofPolicy.Digest(review)))
            throw new IOException("Exact locally approved read-only HEVC verification review required.");
        ValidateReviewEnvelope(review);
    }

    // The v2 worker already checked its immutable candidate command approval,
    // and holds the freshly created reserved handle. No synthetic output
    // approval is manufactured from its newly observed candidate.
    internal static void ValidateReviewEnvelope(HevcUnspecifiedOutputReview review)
    {
        if (review is null || review.Candidate is null || review.Candidate.Observation is null ||
            review.SourceReview is null || string.IsNullOrWhiteSpace(review.Candidate.RootId) ||
            string.IsNullOrWhiteSpace(review.Candidate.RelativePath) || string.IsNullOrEmpty(review.Candidate.Observation.Identity) ||
            review.Candidate.Observation.Bytes <= 0 || review.Candidate.Observation.Bytes > Rf20CandidatePolicy.MaximumSourceBytes)
            throw new IOException("Exact locally approved read-only HEVC verification review required.");
        AvcUnspecifiedProofPolicy.ValidateReview(review.SourceReview);
        ExecutionContract.Hash(review.SourceProofSha256); ExecutionContract.Hash(review.Candidate.Sha256);
        if (review.Candidate.RootId == review.SourceReview.Source.RootId ||
            review.Candidate.Observation.Identity == review.SourceReview.Source.Observation.Identity ||
            review.Candidate.Observation.Bytes > review.SourceReview.Source.Observation.Bytes)
            throw new IOException("Output must be separately staged and within the source byte envelope.");
    }

    static string ChapterDigest(JsonElement probe)
    {
        if (!probe.TryGetProperty("chapters", out var chapters) || chapters.ValueKind != JsonValueKind.Array ||
            chapters.GetArrayLength() > 4096) throw new IOException("Complete chapter inventory required.");
        return AvcUnspecifiedProofPolicy.Digest(chapters.EnumerateArray().Select(c => new
        {
            start = DerivedMedia.Text(c, "start_time"), end = DerivedMedia.Text(c, "end_time"),
            tags = c.TryGetProperty("tags", out var tags) ? tags.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal)
                .Select(p => new { p.Name, value = p.Value.ToString() }).ToArray() : []
        }).ToArray());
    }

    internal static string ValidateInventory(AvcUnspecifiedSourceProof proof, JsonElement source, JsonElement output,
        HevcMatroskaColourProof container, out JsonElement video)
    {
        if (AvcUnspecifiedProofPolicy.Digest(source) != proof.ProbeSha256)
            throw new IOException("Source inventory differs from the complete immutable AVC proof.");
        if (!output.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array ||
            streams.GetArrayLength() != container.TrackCount || streams.GetArrayLength() != proof.SelectedStreams.Length ||
            !output.TryGetProperty("format", out var format) ||
            !DerivedMedia.Text(format, "format_name").Split(',').Contains("matroska"))
            throw new IOException("Output inventory differs from the approved track mapping.");
        var actual = streams.EnumerateArray().ToArray();
        var originals = source.GetProperty("streams").EnumerateArray().ToDictionary(s => s.GetProperty("index").GetInt32());
        if (!actual.Select(v => v.GetProperty("index").GetInt32()).SequenceEqual(Enumerable.Range(0, actual.Length)) ||
            actual.Count(v => DerivedMedia.Text(v, "codec_type") == "video") != 1)
            throw new IOException("Ambiguous output stream mapping.");
        video = actual.Single(v => DerivedMedia.Text(v, "codec_type") == "video");
        AvcUnspecifiedProofPolicy.ValidateOutputUnspecifiedInventory(video, proof);
        var sourceVideo = originals[proof.VideoStreamIndex];
        if (DerivedMedia.Text(sourceVideo, "chroma_location") != "left" ||
            DerivedMedia.Text(video, "chroma_location") != "left")
            throw new IOException("Output may not change the independently observed left chroma location.");
        if (DerivedMedia.Text(video, "profile") != "Main" ||
            !DerivedMedia.Text(video, "extradata_hash").Equals("SHA256:" + container.CodecPrivateSha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("HEVC Main output or codec config evidence differs.");
        for (var i = 0; i < actual.Length; i++)
        {
            var expected = proof.SelectedStreams[i];
            var before = originals[expected.Index];
            var after = actual[i];
            if (DerivedMedia.Text(after, "codec_type") != expected.Type)
                throw new IOException("Output track changed type or order.");
            if (expected.Type != "video")
            {
                foreach (var key in new[] { "codec_name", "profile", "sample_rate", "channels", "channel_layout", "sample_fmt",
                    "bits_per_sample", "bits_per_raw_sample", "extradata_hash" })
                    if (DerivedMedia.Text(before, key) != DerivedMedia.Text(after, key))
                        throw new IOException("Output copied track changed " + key + ".");
            }
            var flags = after.GetProperty("disposition").EnumerateObject().Where(p => p.Value.ToString() == "1").Select(p => p.Name).ToHashSet();
            if (!flags.SetEquals(expected.Dispositions)) throw new IOException("Output track dispositions changed.");
            string Tag(JsonElement stream, string key) => stream.TryGetProperty("tags", out var tags) ? DerivedMedia.Text(tags, key) : "";
            if (expected.Language.Length > 0 && DerivedMedia.Language(Tag(after, "language")) != expected.Language ||
                Tag(before, "title") != Tag(after, "title"))
                throw new IOException("Output track language or title changed.");
        }
        if (Math.Abs(Rf20CandidatePolicy.Duration(source) - Rf20CandidatePolicy.Duration(output)) > 0.050 ||
            ChapterDigest(source) != ChapterDigest(output))
            throw new IOException("Output duration or chapter timing/tags changed.");
        return ChapterDigest(output);
    }

    // Pure diagnostic of the existing structural preservation gate. Labels
    // contain field names and copied-packet positions only, never media data,
    // paths, hashes or track metadata values. This is not an eligibility proof:
    // Match still performs the original independent hash-format validation.
    internal static string[] Mismatches(AvcUnspecifiedSourceProof source, WorkerSource candidate,
        HevcMatroskaColourProof container, HevcBitstreamProof bits, AvcVideoPacketProof packets,
        AvcFrameProof frames, Rf20StreamProof[] copied)
    {
        var labels = new List<string>();
        void Bad(bool mismatch, string label) { if (mismatch) labels.Add(label); }

        Bad(container.CodecId != "V_MPEGH/ISO/HEVC", "container.codecId");
        Bad(container.RangeEvidence is not ("absent" or "unspecified" or "broadcast-limited"), "container.rangeEvidence");
        Bad(!AvcUnspecifiedProofPolicy.ContainerTriplet(container.ColourTripletEvidence), "container.colourTripletEvidence");
        Bad(container.ChromaSitingEvidence is not ("absent" or "explicit-unspecified" or "explicit-left"), "container.chromaSitingEvidence");
        Bad(bits.ChromaSitingEvidence is not ("inferred-left" or "explicit-left"), "bitstream.chromaSitingEvidence");
        Bad(bits.RangeEvidence != "explicit-limited", "bitstream.rangeEvidence");
        Bad(bits.ColourTripletEvidence is not ("explicit-unspecified" or "omitted-unspecified"), "bitstream.colourTripletEvidence");
        Bad(container.VpsSha256 != bits.VpsSha256, "container.vpsSha256-vs-bitstream");
        Bad(container.SpsSha256 != bits.SpsSha256, "container.spsSha256-vs-bitstream");
        Bad(container.PpsSha256 != bits.PpsSha256, "container.ppsSha256-vs-bitstream");
        Bad(container.Width != source.Container.Width, "container.width-vs-source");
        Bad(container.Height != source.Container.Height, "container.height-vs-source");
        Bad(bits.Width != container.Width, "bitstream.width-vs-container");
        Bad(bits.Height != container.Height, "bitstream.height-vs-container");
        Bad(bits.Vps <= 0, "bitstream.vps");
        Bad(bits.Sps <= 0, "bitstream.sps");
        Bad(bits.Pps <= 0, "bitstream.pps");
        Bad(bits.Nals <= 0, "bitstream.nals");
        Bad(bits.Bytes <= 0 || bits.Bytes > candidate.Observation.Bytes, "bitstream.bytes");
        Bad(bits.Pictures <= 0, "bitstream.pictures");
        Bad(bits.Pictures != frames.Count, "bitstream.pictures-vs-frames.count");
        Bad(bits.Pictures != packets.Count, "bitstream.pictures-vs-packets.count");
        Bad(bits.Pictures != container.VideoBlockCount, "bitstream.pictures-vs-container.videoBlockCount");
        Bad(frames.Count != source.Frames.Count, "frames.count-vs-source");
        Bad(frames.EditorialClockFrames is not null, "frames.editorialClockFrames");
        Bad(frames.SemanticSha256 != source.Frames.SemanticSha256, "frames.semanticSha256-vs-source");
        Bad(packets.Bytes <= 0 || packets.Bytes > candidate.Observation.Bytes, "packets.bytes");
        Bad(container.VideoPayloadBytes != packets.Bytes, "container.videoPayloadBytes-vs-packets.bytes");
        Bad(container.VideoPayloadSha256 != packets.PayloadSha256, "container.videoPayloadSha256-vs-packets.payloadSha256");
        Bad(container.NonConfigNals <= 0, "container.nonConfigNals");
        Bad(container.NonConfigNals != bits.NonConfigNals, "container.nonConfigNals-vs-bitstream");
        Bad(container.NonConfigNalSha256 != bits.NonConfigNalSha256, "container.nonConfigNalSha256-vs-bitstream");
        Bad(bits.Sei < 0, "bitstream.sei");
        Bad(container.SeiNals != bits.Sei, "container.seiNals-vs-bitstream.sei");
        Bad(bits.NonConfigNals < bits.Pictures, "bitstream.nonConfigNals-vs-pictures");
        Bad(bits.Sei > bits.NonConfigNals - bits.Pictures, "bitstream.sei-vs-nonConfigNals-minus-pictures");
        Bad(container.PictureTimingSeiPayloads != bits.PictureTimingSeiPayloads, "container.pictureTimingSeiPayloads-vs-bitstream");
        if (bits.PictureTimingSeiPayloads == 0)
        {
            Bad(bits.PictureTimingAuCpbDelayBits != 0, "bitstream.pictureTimingAuCpbDelayBits");
            Bad(bits.PictureTimingDpbOutputDelayBits != 0, "bitstream.pictureTimingDpbOutputDelayBits");
        }
        else
        {
            Bad(bits.PictureTimingSeiPayloads != bits.Pictures, "bitstream.pictureTimingSeiPayloads-vs-pictures");
            Bad(bits.Sei != bits.Pictures, "bitstream.sei-vs-pictures");
            Bad(bits.PictureTimingAuCpbDelayBits is < 1 or > 32, "bitstream.pictureTimingAuCpbDelayBits");
            Bad(bits.PictureTimingDpbOutputDelayBits is < 1 or > 32, "bitstream.pictureTimingDpbOutputDelayBits");
        }
        Bad(bits.ShortTermSpsSelectedSlices != 0, "bitstream.shortTermSpsSelectedSlices");
        Bad(bits.IdrPictures < 0 || bits.IdrPictures > bits.Pictures, "bitstream.idrPictures");
        if (bits.ShortTermSpsSets == 0)
        {
            Bad(bits.ShortTermSpsNegativePictures != 0, "bitstream.shortTermSpsNegativePictures");
            Bad(bits.ShortTermSliceExplicitSets != 0, "bitstream.shortTermSliceExplicitSets");
        }
        else
        {
            Bad(bits.ShortTermSpsSets != 1, "bitstream.shortTermSpsSets");
            Bad(bits.ShortTermSpsNegativePictures != 5, "bitstream.shortTermSpsNegativePictures");
            Bad(bits.PictureTimingSeiPayloads != bits.Pictures, "bitstream.shortTermRps-pictureTimingSeiPayloads-vs-pictures");
            Bad(bits.IdrPictures <= 0, "bitstream.shortTermRps-idrPictures");
            Bad(bits.ShortTermSliceExplicitSets != bits.Pictures - bits.IdrPictures, "bitstream.shortTermSliceExplicitSets");
        }

        // Retain the exact existing record-sequence equality gate, while exposing
        // individual mismatching positions and fields. In particular, equal
        // fields on different record subtypes must not bypass SequenceEqual.
        if (!copied.SequenceEqual(source.CopiedPackets))
        {
            int before = labels.Count;
            Bad(copied.Length != source.CopiedPackets.Length, "copiedPackets.length");
            for (int i = 0; i < Math.Min(copied.Length, source.CopiedPackets.Length); i++)
            {
                var actual = copied[i];
                var expected = source.CopiedPackets[i];
                if (actual == expected) continue;
                string position = "copiedPackets[" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "].";
                int fields = labels.Count;
                if (actual is not null && expected is not null)
                {
                    Bad(actual.Index != expected.Index, position + "index");
                    Bad(actual.Count != expected.Count, position + "count");
                    Bad(actual.Sha256 != expected.Sha256, position + "sha256");
                }
                if (labels.Count == fields) labels.Add(position + "record");
            }
            if (labels.Count == before) labels.Add("copiedPackets.sequence");
        }
        return labels.ToArray();
    }

    internal static void Match(AvcUnspecifiedSourceProof source, WorkerSource candidate,
        HevcMatroskaColourProof container, HevcBitstreamProof bits, AvcVideoPacketProof packets,
        AvcFrameProof frames, Rf20StreamProof[] copied)
    {
        if (Mismatches(source, candidate, container, bits, packets, frames, copied).Length != 0)
            throw new IOException("HEVC output does not preserve complete source frame/timeline/track and limited-unspecified semantics.");
        foreach (var hash in new[] { container.CodecPrivateSha256, container.MetadataSha256, container.VpsSha256,
            container.SpsSha256, container.PpsSha256, container.VideoPayloadSha256, container.NonConfigNalSha256,
            bits.AnnexBSha256, bits.ParameterSetSha256, bits.NonConfigNalSha256, frames.RawSha256, frames.SemanticSha256,
            packets.PayloadSha256, packets.Sha256 }) ExecutionContract.Hash(hash);
    }

    // Durable receipt/reconciliation check. The exact original reservation
    // path and candidate observation are part of the immutable review digest.
    // The caller separately checks that the published name still identifies
    // that same file and the complete receipt/command has exact approval.
    internal static void MatchReviewedPpsOutput(AvcReviewedPpsSourceReview sourceReview,
        AvcReviewedPpsSourceProof freshSourceProof, string approvedSourceProofSha256,
        WorkerSource candidate, HevcReviewedPpsOutputProof wrapper, string? dtsDurationPolicy = null,
        ReviewedPpsCandidateCommand? finalDtsCommand = null)
    {
        ExecutionContract.Hash(approvedSourceProofSha256);
        if (sourceReview is null || freshSourceProof is null ||
            AvcUnspecifiedProofPolicy.Digest(freshSourceProof) != approvedSourceProofSha256)
            throw new IOException("Reviewed-PPS output receipt source proof differs from exact approval.");
        AvcUnspecifiedProofPolicy.MatchReviewedPpsProof(sourceReview, freshSourceProof,
            new HashSet<string>(StringComparer.Ordinal) { AvcUnspecifiedProofPolicy.Digest(sourceReview) });
        var review = new HevcUnspecifiedOutputReview(sourceReview.Review, approvedSourceProofSha256, candidate);
        ValidateReviewEnvelope(review);
        var reviewSha = AvcUnspecifiedProofPolicy.Digest(review);
        if (wrapper is null || wrapper.Algorithm != ReviewedPpsAlgorithm ||
            wrapper.ArchiveEligible || wrapper.Executable || wrapper.ReviewSha256 != reviewSha ||
            wrapper.SourceProofSha256 != approvedSourceProofSha256 || wrapper.Core is null)
            throw new IOException("Invalid reviewed-PPS output wrapper or immutable review digest.");
        var core = wrapper.Core;
        if (core.Algorithm != ReviewedPpsAlgorithm || core.ReviewSha256 != reviewSha ||
            core.SourceProofSha256 != approvedSourceProofSha256 || core.ArchiveEligible || core.Executable ||
            core.Source != freshSourceProof.Core.Source || core.Candidate != candidate ||
            core.FfmpegSha256 != NativeMediaProcessor.FfmpegSha256 || core.FfprobeSha256 != NativeMediaProcessor.FfprobeSha256 ||
            core.Container is null || core.Bitstream is null || core.VideoPackets is null || core.Frames is null || core.CopiedPackets is null ||
            core.Bitstream.ColourTripletEvidence != "explicit-unspecified")
            throw new IOException("Invalid reviewed-PPS candidate output proof or unqualified output metadata.");
        if (dtsDurationPolicy is not (null or DtsDefaultDurationNormalizationProof.Algorithm) ||
            (wrapper.DtsNormalization is null) != (wrapper.DtsNormalizationSha256 is null))
            throw new IOException("Unqualified or incomplete DTS duration normalization receipt.");
        if(finalDtsCommand is not null)
        {
            if(dtsDurationPolicy!=DtsDefaultDurationNormalizationProof.Algorithm || wrapper.DtsNormalization is null)
                throw new IOException("Final DTS evidence requires the exact immutable normalization policy and actual DTS discrepancy.");
            ReviewedPpsDtsIntegrationPolicy.ValidateFinalDtsCommand(finalDtsCommand,sourceReview,approvedSourceProofSha256,candidate);
        }
        if (wrapper.DtsNormalization is null)
            Match(freshSourceProof.Core, candidate, core.Container, core.Bitstream, core.VideoPackets, core.Frames, core.CopiedPackets);
        else
        {
            if (dtsDurationPolicy != DtsDefaultDurationNormalizationProof.Algorithm)
                throw new IOException("Exact immutable DTS duration normalization policy approval required.");
            ReviewedPpsDtsIntegrationPolicy.ValidateReceipt(sourceReview, freshSourceProof, approvedSourceProofSha256, core,
                wrapper.DtsNormalization, wrapper.DtsNormalizationSha256!, finalDtsCommand);
        }
        ExecutionContract.Hash(core.ProbeSha256); ExecutionContract.Hash(core.ChapterSha256);
        foreach (var copied in core.CopiedPackets) ExecutionContract.Hash(copied.Sha256);
    }

}

// Diagnostic evidence is distinct from a verification proof or worker receipt.
// It is never executable or archive-eligible, even if all collected predicates match.
public record HevcReviewedPpsDiagnosticReview(string Algorithm, AvcReviewedPpsSourceReview SourceReview,
    string SourceProofSha256, WorkerSource Candidate);
public record HevcReviewedPpsDiagnosticEvidence(string Algorithm, string ReviewSha256, string SourceProofSha256,
    WorkerSource Source, WorkerSource Candidate, string FfmpegSha256, string FfprobeSha256,
    string ProbeSha256, string ChapterSha256, HevcMatroskaColourProof Container, HevcBitstreamProof Bitstream,
    AvcVideoPacketProof VideoPackets, AvcFrameProof Frames, Rf20StreamProof[] CopiedPackets,
    string[] Mismatches, bool FullDecodePerformed = false, bool ArchiveEligible = false, bool Executable = false);

// Isolated read-only verification. No encoding, approval of candidate creation,
// staging publication, worker command, file writes, catalog or transport integration.
public sealed partial class WindowsHevcUnspecifiedOutputInspector
{
    readonly WindowsWorkerConfiguration configuration;
    readonly string toolsRoot;
    readonly WindowsAvcUnspecifiedSourceInspector sourceInspector;

    public WindowsHevcUnspecifiedOutputInspector(WindowsWorkerConfiguration configuration, string toolsRoot)
    {
        this.configuration = configuration with { Roots = configuration.Roots.ToArray() };
        this.toolsRoot = Path.GetFullPath(toolsRoot);
        sourceInspector = new(this.configuration, this.toolsRoot);
    }

    static async Task<string> Hash(FileStream file, CancellationToken ct)
    {
        file.Position = 0;
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
        file.Position = 0; return hash;
    }

    static async Task Check(FileStream file, WorkerSource expected, bool singleLink, CancellationToken ct)
    {
        if (WindowsPublication.Observe(file, singleLink) != expected.Observation ||
            await Hash(file, ct) != expected.Sha256 ||
            WindowsPublication.Observe(file, singleLink) != expected.Observation)
            throw new IOException("Pinned source/output differs from exact approved SHA and observation.");
    }

    public async Task<HevcUnspecifiedOutputProof> VerifyAsync(HevcUnspecifiedOutputReview input,
        IReadOnlySet<string> approvedReviewDigests, CancellationToken cancellation)
    {
        var review = JsonSerializer.Deserialize<HevcUnspecifiedOutputReview>(ExecutionContract.Serialize(input), ExecutionContract.Json)!;
        HevcUnspecifiedOutputPolicy.ValidateReview(review, approvedReviewDigests.ToHashSet(StringComparer.Ordinal));
        WindowsMediaWorker.ValidateRoots(configuration);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromHours(12)); var ct = deadline.Token;
        var root = configuration.Roots.SingleOrDefault(r => r.Id == review.Candidate.RootId && r.Role == "staging")
            ?? throw new IOException("Explicit separate staging root required.");
        var sourceRoot = configuration.Roots.SingleOrDefault(r => r.Id == review.SourceReview.Source.RootId && r.Role is "source" or "library")
            ?? throw new IOException("Explicit source root required.");
        using var sourceScope = new Scope(sourceRoot.Path);
        using var original = sourceScope.Read(review.SourceReview.Source.RelativePath);
        using var stage = new Scope(root.Path);
        using var candidate = stage.Read(review.Candidate.RelativePath);
        await Check(original, review.SourceReview.Source, false, ct);
        await Check(candidate, review.Candidate, true, ct);
        var proof = await sourceInspector.InspectAsync(review.SourceReview, ct);
        if (AvcUnspecifiedProofPolicy.Digest(proof) != review.SourceProofSha256)
            throw new IOException("Fresh source proof differs from exact review.");
        using var tools = new Scope(toolsRoot);
        using var ffmpeg = tools.Read("bin/ffmpeg.exe"); using var ffprobe = tools.Read("bin/ffprobe.exe");
        return await VerifyPinnedCoreAsync(review, proof, HevcUnspecifiedOutputPolicy.Algorithm,
            original, candidate, tools, ffmpeg, ffprobe, ct);
    }

    // Trusted worker-only entry point. The caller owns (and retains) all
    // handles and both source and staging directory chains for the job.
    // Candidate is observed from the original reservation, not opened by path.
    internal async Task<HevcReviewedPpsOutputProof> VerifyReviewedPpsPinnedAsync(
        AvcReviewedPpsSourceReview sourceReview, AvcReviewedPpsSourceProof freshSourceProof,
        string approvedSourceProofSha256, WorkerSource candidate,
        Scope sourceScope, FileStream original, Scope targetScope, FileStream reservedCandidate,
        Scope toolsScope, FileStream ffmpeg, FileStream ffprobe, CancellationToken ct, Action<string>? phase = null, string? dtsDurationPolicy = null)
    {
        // Freeze mutable caller-owned records/arrays before asynchronous work.
        sourceReview = JsonSerializer.Deserialize<AvcReviewedPpsSourceReview>(
            ExecutionContract.Serialize(sourceReview), ExecutionContract.Json)!;
        freshSourceProof = JsonSerializer.Deserialize<AvcReviewedPpsSourceProof>(
            ExecutionContract.Serialize(freshSourceProof), ExecutionContract.Json)!;
        ExecutionContract.Hash(approvedSourceProofSha256);
        if (AvcUnspecifiedProofPolicy.Digest(freshSourceProof) != approvedSourceProofSha256)
            throw new IOException("Fresh pinned reviewed-PPS source proof differs from exact approved digest.");
        // Approval of the full v2 source proof above binds its review digest.
        AvcUnspecifiedProofPolicy.MatchReviewedPpsProof(sourceReview, freshSourceProof,
            new HashSet<string>(StringComparer.Ordinal) { AvcUnspecifiedProofPolicy.Digest(sourceReview) });
        var review = new HevcUnspecifiedOutputReview(sourceReview.Review, approvedSourceProofSha256, candidate);
        HevcUnspecifiedOutputPolicy.ValidateReviewEnvelope(review);
        WindowsMediaWorker.ValidateRoots(configuration);
        var sourceRoot = configuration.Roots.SingleOrDefault(r => r.Id == sourceReview.Review.Source.RootId && r.Role is "source" or "library")
            ?? throw new IOException("Explicit source root required.");
        var stagingRoot = configuration.Roots.SingleOrDefault(r => r.Id == candidate.RootId && r.Role == "staging")
            ?? throw new IOException("Explicit separate staging root required.");
        static bool SameRoot(string a, string b) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(a))
            .Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
        void AssertScopes()
        {
            if (!SameRoot(sourceScope.Root, sourceRoot.Path) || !SameRoot(targetScope.Root, stagingRoot.Path) ||
                !SameRoot(toolsScope.Root, toolsRoot))
                throw new IOException("Pinned source, staging or tool scope differs from worker configuration.");
            sourceScope.AssertPinnedRead(sourceReview.Review.Source.RelativePath, original);
            targetScope.AssertLive();
            WindowsPublication.AssertReserved(targetScope, candidate.RelativePath, reservedCandidate);
            toolsScope.AssertPinnedRead("bin/ffmpeg.exe", ffmpeg);
            toolsScope.AssertPinnedRead("bin/ffprobe.exe", ffprobe);
        }
        AssertScopes();
        await Check(original, sourceReview.Review.Source, false, ct);
        await Check(reservedCandidate, candidate, true, ct);
        var wrapper = await VerifyReviewedPpsCoreAsync(review, sourceReview, freshSourceProof,
            original, reservedCandidate, toolsScope, ffmpeg, ffprobe, dtsDurationPolicy, ct, phase);
        AssertScopes();
        HevcUnspecifiedOutputPolicy.MatchReviewedPpsOutput(sourceReview, freshSourceProof,
            approvedSourceProofSha256, candidate, wrapper, dtsDurationPolicy);
        return wrapper;
    }

    const string DiagnosticAlgorithm = "hevc-reviewed-pps-readonly-mismatch-diagnostic-v1";

    // Separate trusted-local, read-only entry. Exact original and retained
    // candidate observations/SHA plus an already approved source proof bind
    // all evidence. No worker lease, reservation, writes, decode, publication
    // or success receipt; even zero mismatches is NOT verification.
    public async Task<HevcReviewedPpsDiagnosticEvidence> DiagnoseReviewedPpsAsync(
        HevcReviewedPpsDiagnosticReview input, AvcReviewedPpsSourceProof approvedSourceProof,
        IReadOnlySet<string> approvedDiagnosticDigests, CancellationToken cancellation,
        Action<string>? phase = null)
    {
        var review = JsonSerializer.Deserialize<HevcReviewedPpsDiagnosticReview>(
            ExecutionContract.Serialize(input), ExecutionContract.Json)!;
        var proof = JsonSerializer.Deserialize<AvcReviewedPpsSourceProof>(
            ExecutionContract.Serialize(approvedSourceProof), ExecutionContract.Json)!;
        string digest = AvcUnspecifiedProofPolicy.Digest(review);
        if (review is null || review.Algorithm != DiagnosticAlgorithm || !approvedDiagnosticDigests.Contains(digest))
            throw new IOException("Exact locally approved read-only HEVC diagnostic required.");
        ExecutionContract.Hash(review.SourceProofSha256);
        if (proof is null || AvcUnspecifiedProofPolicy.Digest(proof) != review.SourceProofSha256)
            throw new IOException("Provided source proof differs from exact approved digest.");
        AvcUnspecifiedProofPolicy.MatchReviewedPpsProof(review.SourceReview, proof,
            new HashSet<string>(StringComparer.Ordinal) { AvcUnspecifiedProofPolicy.Digest(review.SourceReview) });
        var envelope = new HevcUnspecifiedOutputReview(review.SourceReview.Review, review.SourceProofSha256, review.Candidate);
        HevcUnspecifiedOutputPolicy.ValidateReviewEnvelope(envelope);
        WindowsMediaWorker.ValidateRoots(configuration);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromHours(12)); var ct = deadline.Token;
        var sourceRoot = configuration.Roots.SingleOrDefault(r => r.Id == envelope.SourceReview.Source.RootId && r.Role is "source" or "library")
            ?? throw new IOException("Explicit read-only source root required.");
        var stageRoot = configuration.Roots.SingleOrDefault(r => r.Id == envelope.Candidate.RootId && r.Role == "staging")
            ?? throw new IOException("Explicit separate retained staging root required.");
        using var source = new Scope(sourceRoot.Path); using var stage = new Scope(stageRoot.Path);
        using var tools = new Scope(toolsRoot);
        using var original = source.Read(envelope.SourceReview.Source.RelativePath);
        using var candidate = stage.Read(envelope.Candidate.RelativePath);
        using var ffmpeg = tools.Read("bin/ffmpeg.exe"); using var ffprobe = tools.Read("bin/ffprobe.exe");
        phase?.Invoke("diagnostic-hash-before");
        await Check(original, envelope.SourceReview.Source, false, ct);
        await Check(candidate, envelope.Candidate, true, ct);
        var collected = await CollectPinnedEvidenceAsync(envelope, proof.Core, original, candidate, tools, ffmpeg, ffprobe, ct, phase);
        var mismatches = HevcUnspecifiedOutputPolicy.Mismatches(proof.Core, envelope.Candidate, collected.Container,
            collected.Bitstream, collected.VideoPackets, collected.Frames, collected.CopiedPackets);
        phase?.Invoke("diagnostic-hash-after");
        await Check(original, envelope.SourceReview.Source, false, ct);
        await Check(candidate, envelope.Candidate, true, ct);
        if (await Hash(ffmpeg, ct) != NativeMediaProcessor.FfmpegSha256 || await Hash(ffprobe, ct) != NativeMediaProcessor.FfprobeSha256)
            throw new IOException("Pinned diagnostic tool digest changed.");
        return new(DiagnosticAlgorithm, digest, review.SourceProofSha256, proof.Core.Source, review.Candidate,
            NativeMediaProcessor.FfmpegSha256, NativeMediaProcessor.FfprobeSha256, collected.ProbeSha256, collected.ChapterSha256,
            collected.Container, collected.Bitstream, collected.VideoPackets, collected.Frames, collected.CopiedPackets, mismatches);
    }

    // Shared, unmodified native evidence collection; verification still calls
    // the exact original Match, sample/decode and final hash gates below.
    sealed record CollectedEvidence(string ProbeSha256, string ChapterSha256, HevcMatroskaColourProof Container,
        HevcBitstreamProof Bitstream, AvcVideoPacketProof VideoPackets, AvcFrameProof Frames, Rf20StreamProof[] CopiedPackets,
        JsonElement SourceInventory, JsonElement OutputInventory);
    private async Task<CollectedEvidence> CollectPinnedEvidenceAsync(HevcUnspecifiedOutputReview review,
        AvcUnspecifiedSourceProof proof, FileStream original, FileStream candidate, Scope tools,
        FileStream ffmpeg, FileStream ffprobe, CancellationToken ct, Action<string>? phase = null)
    {
        if (await Hash(ffmpeg, ct) != NativeMediaProcessor.FfmpegSha256 || await Hash(ffprobe, ct) != NativeMediaProcessor.FfprobeSha256)
            throw new IOException("Pinned output verification tools required.");
        phase?.Invoke("verify-inventory");
        var (container, baselineVps, baselineSps, baselinePps) = MatroskaUnspecifiedColourInspector.InspectHevcWithConfig(candidate, ct);
        async Task Probe(FileStream file, string[] args, Stream sink, long bound)
        {
            var result = await NativeProcess.RunFullTitle(tools.Resolve("bin/ffprobe.exe"), ["-v", "error", "-max_alloc", "67108864",
                "-threads", "2", "-protocol_whitelist", "fd", "-format_whitelist", "matroska,webm", .. args],
                file, sink, bound, ct);
            if (result.ExitCode != 0 || !string.IsNullOrWhiteSpace(result.Stderr))
                throw new IOException(WindowsRf20CandidateWorker.NativeFailure("HEVC output proof", result));
        }
        async Task<JsonElement> Inventory(FileStream file)
        {
            using var sink = new MemoryStream();
            await Probe(file, ["-show_format", "-show_streams", "-show_chapters", "-show_data_hash", "sha256", "-of", "json", "fd:"], sink, 4 << 20);
            using var parsed = JsonDocument.Parse(sink.ToArray(), new JsonDocumentOptions { MaxDepth = 64 });
            return parsed.RootElement.Clone();
        }
        var sourceProbe = await Inventory(original); var outputProbe = await Inventory(candidate);
        var chapterSha = HevcUnspecifiedOutputPolicy.ValidateInventory(proof, sourceProbe, outputProbe, container, out var video);
        var index = video.GetProperty("index").GetInt32();
        HevcBitstreamProof bits;
        using (var scanner = new HevcUnspecifiedColourScanner(review.Candidate.Observation.Bytes, baselineVps, baselineSps, baselinePps))
        {
            var result = await NativeProcess.RunHevcUnspecifiedProof(tools.Resolve("bin/ffmpeg.exe"), candidate, scanner, review.Candidate.Observation.Bytes, ct);
            if (result.ExitCode != 0 || !string.IsNullOrWhiteSpace(result.Stderr))
                throw new IOException(WindowsRf20CandidateWorker.NativeFailure("HEVC Annex-B proof", result));
            bits = scanner.Complete();
            if (bits.Bytes != result.OutputBytes) throw new IOException("Incomplete HEVC Annex-B proof byte accounting.");
        }
        phase?.Invoke("verify-frames");
        AvcFrameProof frames;
        using (var sink = new AvcUnspecifiedFramePacketProof(true, index, container.Width, container.Height, proof.SampleAspectRatio, requireExplicitLimited: true))
        {
            await Probe(candidate, AvcUnspecifiedFramePacketProof.Arguments(true), sink, Rf20CandidatePolicy.EvidenceBytes);
            frames = sink.CompleteFrames();
        }
        phase?.Invoke("verify-packets");
        AvcVideoPacketProof packets;
        using (var sink = new AvcUnspecifiedFramePacketProof(false, index, container.Width, container.Height, proof.SampleAspectRatio, requireExplicitLimited: true))
        {
            await Probe(candidate, AvcUnspecifiedFramePacketProof.Arguments(false), sink, Rf20CandidatePolicy.EvidenceBytes);
            packets = sink.CompletePackets();
        }
        Rf20StreamProof[] copied;
        using (var sink = new Rf20EvidenceSink(proof.SelectedStreams, true, false, video,
            outputProbe.GetProperty("streams").EnumerateArray().Select(s => s.GetProperty("index").GetInt32())))
        {
            await Probe(candidate, Rf20EvidenceSink.Arguments(false), sink, Rf20CandidatePolicy.EvidenceBytes);
            copied = sink.Complete();
        }
        return new(AvcUnspecifiedProofPolicy.Digest(outputProbe), chapterSha, container, bits, packets, frames, copied, sourceProbe, outputProbe);
    }

    private async Task<HevcUnspecifiedOutputProof> VerifyPinnedCoreAsync(HevcUnspecifiedOutputReview review,
        AvcUnspecifiedSourceProof proof, string algorithm, FileStream original, FileStream candidate,
        Scope tools, FileStream ffmpeg, FileStream ffprobe, CancellationToken ct, Action<string>? phase = null)
    {
        var collected = await CollectPinnedEvidenceAsync(review, proof, original, candidate, tools, ffmpeg, ffprobe, ct, phase);
        HevcUnspecifiedOutputPolicy.Match(proof, review.Candidate, collected.Container, collected.Bitstream,
            collected.VideoPackets, collected.Frames, collected.CopiedPackets);
        await DecodeAndRecheckAsync(review, algorithm, original, candidate, tools, ffmpeg, ffprobe, ct, phase);
        return BuildCore(review, proof, algorithm, collected);
    }

    static HevcUnspecifiedOutputProof BuildCore(HevcUnspecifiedOutputReview review, AvcUnspecifiedSourceProof proof,
        string algorithm, CollectedEvidence collected) =>
        new(algorithm, AvcUnspecifiedProofPolicy.Digest(review), review.SourceProofSha256,
            proof.Source, review.Candidate, NativeMediaProcessor.FfmpegSha256, NativeMediaProcessor.FfprobeSha256,
            collected.ProbeSha256, collected.ChapterSha256, collected.Container, collected.Bitstream,
            collected.VideoPackets, collected.Frames, collected.CopiedPackets);

    private async Task<HevcReviewedPpsOutputProof> VerifyReviewedPpsCoreAsync(HevcUnspecifiedOutputReview review,
        AvcReviewedPpsSourceReview sourceReview, AvcReviewedPpsSourceProof sourceProof, FileStream original,
        FileStream candidate, Scope tools, FileStream ffmpeg, FileStream ffprobe, string? dtsDurationPolicy,
        CancellationToken ct, Action<string>? phase = null, ReviewedPpsCandidateCommand? finalDtsCommand = null)
    {
        if (dtsDurationPolicy is not (null or DtsDefaultDurationNormalizationProof.Algorithm))
            throw new IOException("Unqualified DTS duration normalization policy.");
        if(finalDtsCommand is not null)
        {
            // Final-path normalization is reachable only from the internal
            // read-only completed-receipt inspector, never a writable worker
            // reservation or a generic retained diagnostic.
            if(dtsDurationPolicy!=DtsDefaultDurationNormalizationProof.Algorithm ||
                !candidate.CanRead || !candidate.CanSeek || candidate.CanWrite)
                throw new IOException("Final DTS evidence requires exact policy and a read-only candidate handle.");
            ReviewedPpsDtsIntegrationPolicy.ValidateFinalDtsCommand(finalDtsCommand,sourceReview,review.SourceProofSha256,review.Candidate);
        }
        var collected = await CollectPinnedEvidenceAsync(review, sourceProof.Core, original, candidate, tools, ffmpeg, ffprobe, ct, phase);
        var core = BuildCore(review, sourceProof.Core, HevcUnspecifiedOutputPolicy.ReviewedPpsAlgorithm, collected);
        DtsDurationDiagnostic? dts = null; string? dtsSha = null;
        var mismatches = HevcUnspecifiedOutputPolicy.Mismatches(sourceProof.Core, review.Candidate, core.Container, core.Bitstream,
            core.VideoPackets, core.Frames, core.CopiedPackets);
        if(finalDtsCommand is not null && mismatches.Length==0)
            throw new IOException("Final normalized DTS proof requires the actual copied DTS discrepancy.");
        if (mismatches.Length == 0 || dtsDurationPolicy is null)
            HevcUnspecifiedOutputPolicy.Match(sourceProof.Core, review.Candidate, core.Container, core.Bitstream,
                core.VideoPackets, core.Frames, core.CopiedPackets);
        else
        {
            // Only the exact independently validated DTS representation transition
            // may explain ONE strict copied digest mismatch. No generic tolerance.
            dts = await CollectDtsNormalizationAsync(sourceReview, sourceProof, review.SourceProofSha256, core, collected,
                original, candidate, tools, ct, phase, finalDtsCommand);
            dtsSha = AvcUnspecifiedProofPolicy.Digest(dts);
            ReviewedPpsDtsIntegrationPolicy.ValidateReceipt(sourceReview, sourceProof, review.SourceProofSha256, core, dts, dtsSha, finalDtsCommand);
        }
        // The unchanged complete decode and final original/candidate/tool hash
        // checks remain mandatory even after normalized DTS evidence.
        await DecodeAndRecheckAsync(review, HevcUnspecifiedOutputPolicy.ReviewedPpsAlgorithm,
            original, candidate, tools, ffmpeg, ffprobe, ct, phase);
        return new(HevcUnspecifiedOutputPolicy.ReviewedPpsAlgorithm, core.ReviewSha256, review.SourceProofSha256, core,
            DtsNormalization: dts, DtsNormalizationSha256: dtsSha);
    }

    private async Task DecodeAndRecheckAsync(HevcUnspecifiedOutputReview review, string algorithm,
        FileStream original, FileStream candidate, Scope tools, FileStream ffmpeg, FileStream ffprobe,
        CancellationToken ct, Action<string>? phase)
    {
        phase?.Invoke("verify-decode");
        var decode = await NativeProcess.RunFullTitle(tools.Resolve("bin/ffmpeg.exe"),
            ["-nostdin", "-v", "error", "-xerror", "-max_alloc", "67108864", "-threads", "2", "-protocol_whitelist", "fd",
            "-format_whitelist", "matroska,webm", "-i", "fd:", "-map", "0:v", "-map", "0:a", "-threads", "2", "-f", "null", "-"],
            candidate, Stream.Null, 65536, ct);
        if (decode.ExitCode != 0 || !string.IsNullOrWhiteSpace(decode.Stderr))
            throw new IOException(WindowsRf20CandidateWorker.NativeFailure("HEVC decode proof", decode));
        phase?.Invoke("verify-hashes");
        await Check(original, review.SourceReview.Source, false, ct);
        await Check(candidate, review.Candidate, true, ct);
        if (algorithm == HevcUnspecifiedOutputPolicy.ReviewedPpsAlgorithm &&
            (await Hash(ffmpeg, ct) != NativeMediaProcessor.FfmpegSha256 || await Hash(ffprobe, ct) != NativeMediaProcessor.FfprobeSha256))
            throw new IOException("Pinned output verification tool digest changed.");
    }
}
