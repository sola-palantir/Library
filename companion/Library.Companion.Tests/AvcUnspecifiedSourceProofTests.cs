using System.Text;
using System.Text.Json;
using Library.Companion;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;

public sealed class AvcUnspecifiedSourceProofTests
{
    static string Hash(char c) => new(c, 64);
    static AvcUnspecifiedSourceReview Review() =>
        new(new("source", "invented.mkv", new(4096, 1, "invented-file-id"), Hash('a')), 1, 1,
            ["eng"], [new(1, "eng", "main"), new(2, "eng", "subtitle")], true);
    static AvcUnspecifiedSourceProof Proof(AvcUnspecifiedSourceReview review)
    {
        var container = new MatroskaColourProof(1, 1, "V_MPEG4/ISO/AVC", Hash('b'), Hash('c'), Hash('d'),
            4, 1920, 1080, "absent", "matrix=absent;transfer=absent;primaries=absent", Hash('e'),
            20, 4096, 40, 100, 3, 1, 500, Hash('8'), 2, Hash('9'));
        var bits = new AvcBitstreamProof(Hash('f'), 1000, 4, 1, 1, 1, 1, Hash('a'),
            "inferred-limited", "omitted-unspecified", 1920, 1080, Hash('c'), Hash('d'), 2, Hash('9'));
        SelectedStream[] selected = [new(0, "video", "h264", "", []), new(1, "audio", "pcm_s16le", "eng", ["default"]), new(2, "subtitle", "subrip", "eng", ["forced"])];
        return new(AvcUnspecifiedProofPolicy.Algorithm, AvcUnspecifiedProofPolicy.Digest(review), review.Source,
            NativeMediaProcessor.FfmpegSha256, NativeMediaProcessor.FfprobeSha256, Hash('1'), Hash('2'), 0, selected, 3, "1:1",
            container, bits, new(1, 500, Hash('3'), Hash('8')), new(1, Hash('4'), Hash('5')), [new(1, 20, Hash('6')), new(2, 1, Hash('7'))]);
    }
    static AvcUnspecifiedCandidateRequest Request(AvcUnspecifiedSourceReview review, AvcUnspecifiedSourceProof proof) =>
        new(review, AvcUnspecifiedProofPolicy.Digest(proof), AvcUnspecifiedProofPolicy.CpuPreview, Guid.NewGuid().ToString("N"), "stage", true);
    static HashSet<string> Approve(AvcUnspecifiedCandidateRequest request) => [AvcUnspecifiedProofPolicy.Digest(request)];

    [Fact]
    public void ApprovedPlanPreservesUnknownTripletAndCannotExecuteOrArchive()
    {
        var review = Review(); var proof = Proof(review); var request = Request(review, proof);
        var plan = AvcUnspecifiedProofPolicy.BuildPlan(request, proof, Approve(request));
        Assert.Equal("limited", plan.EffectiveRange);
        Assert.Equal("unspecified", plan.ColourPrimaries);
        Assert.Equal("unspecified", plan.TransferCharacteristics);
        Assert.Equal("unspecified", plan.MatrixCoefficients);
        Assert.False(plan.Executable);
        Assert.False(plan.ArchiveEligible);
        var gpu = request with { Profile = AvcUnspecifiedProofPolicy.GpuPreview };
        Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.BuildPlan(gpu, proof, Approve(request)));
        Assert.False(AvcUnspecifiedProofPolicy.BuildPlan(gpu, proof, Approve(gpu)).Executable);
        // Existing production-disconnected candidate worker cannot recognize either preview profile.
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.GpuQuality(request.Profile));
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.GpuQuality(gpu.Profile));
    }

    [Fact]
    public void ExactCommandProofAndSourceIdentityCannotBeSubstituted()
    {
        var review = Review(); var proof = Proof(review); var request = Request(review, proof);
        Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.BuildPlan(request, proof, new HashSet<string>()));
        Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.BuildPlan(request with { ConfirmFullTitle = false }, proof, Approve(request)));
        var modified = proof with { Frames = proof.Frames with { RawSha256 = Hash('8') } }; // structurally valid but not exact
        Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.BuildPlan(request, modified, Approve(request)));
        Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.BuildPlan(request,
            proof with { Source = proof.Source with { Sha256 = Hash('9') } }, Approve(request)));
        Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.BuildPlan(request,
            proof with { Source = proof.Source with { Observation = proof.Source.Observation with { Identity = "different-id" } } }, Approve(request)));
        Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.BuildPlan(request,
            proof with { FfmpegSha256 = Hash('9') }, Approve(request)));
    }

    [Fact]
    public void ConflictingOrIncompleteFullTitleEvidenceRefusesEvenAnApprovedDigest()
    {
        var review = Review(); var proof = Proof(review);
        foreach (var bad in new[] {
            proof with { Container = proof.Container with { RangeEvidence = "full" } },
            proof with { Container = proof.Container with { ColourTripletEvidence = "matrix=bt709;transfer=absent;primaries=absent" } },
            proof with { Bitstream = proof.Bitstream with { RangeEvidence = "explicit-full" } },
            proof with { Bitstream = proof.Bitstream with { ColourTripletEvidence = "bt709" } },
            proof with { Bitstream = proof.Bitstream with { SpsSha256 = Hash('9') } },
            proof with { Frames = proof.Frames with { Count = 2 } },
            proof with { VideoPackets = proof.VideoPackets with { Count = 2 } },
            proof with { Container = proof.Container with { VideoBlockCount = 2 } },
            proof with { Container = proof.Container with { VideoPayloadSha256 = Hash('0') } },
            proof with { Bitstream = proof.Bitstream with { NonConfigNalSha256 = Hash('0') } },
            proof with { Bitstream = proof.Bitstream with { NonConfigNals = 3 } },
            proof with { CopiedPackets = [new(1, 0, Hash('6')), new(2, 1, Hash('7'))] }
        })
        {
            var request = Request(review, bad);
            Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.BuildPlan(request, bad, Approve(request)));
        }
    }

    [Fact]
    public void ReviewedPpsV2ProofRequiresExactIndependentHistoryAndCannotBecomeV1Plan()
    {
        var review = Review();
        var core = Proof(review) with { Algorithm = AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm };
        core = core with { Bitstream = core.Bitstream with { Pps = 2 } };
        var v2 = new AvcReviewedPpsSourceReview(review, AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm);
        var evidence = new AvcReviewedPpsEvidence(core.Container.PpsSha256, 2, Hash('a'), 1, Hash('b'), 1, Hash('c'));
        var proof = new AvcReviewedPpsSourceProof(v2.Algorithm, AvcUnspecifiedProofPolicy.Digest(v2), core, evidence, evidence);
        HashSet<string> approved = [AvcUnspecifiedProofPolicy.Digest(v2)];
        AvcUnspecifiedProofPolicy.MatchReviewedPpsProof(v2, proof, approved);
        Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.MatchProof(review, core));
        var plan = Request(review, core);
        Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.BuildPlan(plan, core, Approve(plan)));
        Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.MatchReviewedPpsProof(v2, proof, new HashSet<string>()));
        foreach (var bad in new[] {
            proof with { Executable = true }, proof with { ArchiveEligible = true },
            proof with { AnnexBPps = evidence with { TransitionSha256 = Hash('0') } },
            proof with { AnnexBPps = evidence with { ActivePpsSequenceSha256 = Hash('0') } },
            proof with { AnnexBPps = evidence with { VariantSetSha256 = Hash('0') } },
            proof with { ContainerPps = evidence with { BaselinePpsSha256 = Hash('0') } },
            proof with { Core = core with { Algorithm = AvcUnspecifiedProofPolicy.Algorithm } }
        }) Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.MatchReviewedPpsProof(v2, bad, approved));
        foreach (var bad in new[] { evidence with { VariantCount = 129 }, evidence with { Transitions = 0 },
            evidence with { VclNals = 0 }, evidence with { VclNals = 3 } })
            Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.MatchReviewedPpsProof(v2,
                proof with { ContainerPps = bad, AnnexBPps = bad }, approved));
    }

    [Fact]
    public void OptionalClockRequiresDistinctExactApprovalAndMatchingCompleteHistories()
    {
        var review = Review();
        var core = Proof(review) with { Algorithm = AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm };
        var strict = new AvcReviewedPpsSourceReview(review, AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm);
        var policy = AvcUnspecifiedProofPolicy.OptionalEditorialClockPolicy;
        var optional = strict with { EditorialClockPolicy = policy };
        var pps = new AvcReviewedPpsEvidence(core.Container.PpsSha256, 1, Hash('a'), 0, Hash('b'), 1, Hash('c'));
        var clock = new AvcEditorialClockEvidence(policy, 1001, 48000, 24, 1, Hash('d'));
        var accepted = new AvcReviewedPpsSourceProof(optional.Algorithm, AvcUnspecifiedProofPolicy.Digest(optional),
            core with { Frames = core.Frames with { EditorialClockFrames = 1 } }, pps, pps,
            ContainerEditorialClock: clock, AnnexBEditorialClock: clock);
        HashSet<string> approvals = [AvcUnspecifiedProofPolicy.Digest(optional)];
        HashSet<string> strictApprovals = [AvcUnspecifiedProofPolicy.Digest(strict)];
        Assert.NotEqual(strictApprovals.Single(), approvals.Single());
        Assert.DoesNotContain("editorialClock", ExecutionContract.Serialize(strict));
        AvcUnspecifiedProofPolicy.MatchReviewedPpsProof(optional, accepted, approvals);
        Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.MatchReviewedPpsProof(optional, accepted, strictApprovals));
        Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.MatchReviewedPpsProof(strict,
            accepted with { ReviewSha256 = AvcUnspecifiedProofPolicy.Digest(strict) }, strictApprovals));
        var unknown = strict with { EditorialClockPolicy = "anything" };
        Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.ValidateReviewedPpsReview(unknown, new HashSet<string> { AvcUnspecifiedProofPolicy.Digest(unknown) }));
        foreach (var bad in new[] {
            accepted with { ContainerEditorialClock = null },
            accepted with { AnnexBEditorialClock = clock with { SemanticSha256 = Hash('f') } },
            accepted with { Core = accepted.Core with { Frames = core.Frames } },
            accepted with { ContainerEditorialClock = clock with { Clocks = 2 }, AnnexBEditorialClock = clock with { Clocks = 2 } },
            accepted with { ContainerEditorialClock = clock with { TimeScale = 24000 }, AnnexBEditorialClock = clock with { TimeScale = 24000 } },
            accepted with { ContainerEditorialClock = clock with { TimeOffsetBits = 0 }, AnnexBEditorialClock = clock with { TimeOffsetBits = 0 } },
            accepted with { ContainerEditorialClock = clock with { Policy = "discard-anything" }, AnnexBEditorialClock = clock with { Policy = "discard-anything" } },
        }) Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.MatchReviewedPpsProof(optional, bad, approvals));
        Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.MatchProof(review,
            Proof(review) with { Frames = core.Frames with { EditorialClockFrames = 1 } }));
    }

    [Fact]
    public void OptionalClockCompactParserRequiresExactKnownSmpteGrammarAndPreservesPlaybackDigest()
    {
        const string side = "|tag:timecode=23:59:59:23|side_datum/smpte_12_1_timecode:side_data_type=SMPTE 12-1 timecode|timecode|value=23:59:59:23";
        string f = Frame("0.000000").TrimEnd('\n');
        var valid = f + side + "\n\n";
        AvcFrameProof Read(string text, bool opt)
        {
            using var sink = new AvcUnspecifiedFramePacketProof(true, 0, 1920, 1080, "1:1", optionalEditorialClock: opt);
            foreach (var b in Encoding.UTF8.GetBytes(text)) sink.Write(new byte[] { b });
            return sink.CompleteFrames();
        }
        var evidence = Read(valid, true);
        Assert.Equal(1, evidence.EditorialClockFrames);
        Assert.Equal(Frames(f + "\n").SemanticSha256, evidence.SemanticSha256);
        Assert.NotEqual(Frames(f + "\n").RawSha256, evidence.RawSha256);
        Assert.Throws<IOException>(() => Read(valid, false));
        Assert.Throws<IOException>(() => Read(f + "\n", true));
        Assert.Equal(1, Read(f + side + "\r\n\r\n", true).EditorialClockFrames);
        foreach (var bad in new[] {
            valid.Replace("23:59:59:23","24:59:59:23"),
            valid.Replace("23:59:59:23","23:59:59:24"),
            valid.Replace("23:59:59:23","23:59:59;23"),
            valid.Replace("value=23:59:59:23","value=23:59:59:22"),
            valid.Replace("|timecode|value=23:59:59:23",""),
            valid.Replace("|tag:timecode=23:59:59:23",""),
            valid.Replace("SMPTE 12-1 timecode","HDR Dynamic Metadata SMPTE2094-40"),
            valid.Replace("\n\n","|side_data_type=unknown\n\n"),
            valid.Replace("\n\n",side + "\n\n"),
            valid + "\n",
            valid[..^1],
            "\n" + valid,
        }) Assert.Throws<IOException>(() => Read(bad, true));
    }

    static JsonElement Video(string codec = "hevc", string range = "tv", string matrix = "unknown",
        string primaries = "unknown", string transfer = "unknown", string sar = "1:1", string pixFmt = "yuv420p") =>
        JsonSerializer.SerializeToElement(new { codec_type = "video", codec_name = codec, pix_fmt = pixFmt, field_order = "progressive",
            width = 1920, height = 1080, sample_aspect_ratio = sar, r_frame_rate = "24/1", color_range = range,
            color_space = matrix, color_primaries = primaries, color_transfer = transfer });
    [Fact]
    public void FutureOutputInventoryRejectsManufacturedColorAndUnknownOrFullRange()
    {
        var proof = Proof(Review());
        AvcUnspecifiedProofPolicy.ValidateOutputUnspecifiedInventory(Video(), proof);
        foreach (var bad in new[] { Video(matrix: "bt709"), Video(primaries: "bt709"), Video(transfer: "bt709"),
            Video(transfer: "smpte2084"), Video(range: "pc"), Video(range: "unknown"), Video(sar: "4:3"), Video(pixFmt: "yuv420p10le") })
            Assert.Throws<IOException>(() => AvcUnspecifiedProofPolicy.ValidateOutputUnspecifiedInventory(bad, proof));
        // This preliminary filter does not prove an output bitstream.
        var request = Request(Review(), proof);
        Assert.False(AvcUnspecifiedProofPolicy.BuildPlan(request, proof, Approve(request)).Executable);
    }

    static string Frame(string time, string colour = "") =>
        $"frame|best_effort_timestamp_time={time}|width=1920|height=1080|pix_fmt=yuv420p|sample_aspect_ratio=1:1|interlaced_frame=0{colour}\n";
    static AvcFrameProof Frames(string data)
    {
        using var sink = new AvcUnspecifiedFramePacketProof(true, 0, 1920, 1080, "1:1");
        var bytes = Encoding.UTF8.GetBytes(data);
        for (int i = 0; i < bytes.Length; i += 11) sink.Write(bytes.AsSpan(i, Math.Min(11, bytes.Length - i)));
        return sink.CompleteFrames();
    }
    [Fact]
    public void RawAndSemanticFrameEvidenceDistinguishUnspecifiedFromProvenLimited()
    {
        var absent = Frames(Frame("0.000000") + Frame("0.042000"));
        var knownRange = Frames(Frame("0.000000", "|color_range=tv|color_space=unknown|color_primaries=unknown|color_transfer=unknown") +
            Frame("0.042000", "|color_range=tv"));
        Assert.Equal(2, absent.Count);
        Assert.Equal(absent.SemanticSha256, knownRange.SemanticSha256);
        Assert.NotEqual(absent.RawSha256, knownRange.RawSha256);
        Assert.Throws<IOException>(() => Frames(Frame("0.000000", "|color_primaries=bt709")));
        Assert.Throws<IOException>(() => Frames(Frame("0.000000", "|color_range=pc")));
        Assert.Throws<IOException>(() => Frames(Frame("0.000000", "|side_data_type=HDR Dynamic Metadata SMPTE2094-40")));
        Assert.Throws<IOException>(() => Frames(Frame("0.000000") + Frame("0.000000")));
        Assert.Throws<IOException>(() => Frames(Frame("0.000000").TrimEnd('\n')));
    }

    static string Packet(int index = 0) => $"packet|stream_index={index}|pts_time=0.000000|dts_time=N/A|duration_time=0.042000|size=100|data_hash=SHA256:{Hash('a')}\n";
    [Fact]
    public void WholeVideoPacketEvidenceRejectsUnknownSideDataWrongStreamAndTruncatedRows()
    {
        using var valid = new AvcUnspecifiedFramePacketProof(false, 0, 1920, 1080, "1:1");
        valid.Write(Encoding.UTF8.GetBytes(Packet()));
        var proof = valid.CompletePackets(); Assert.Equal(1, proof.Count); Assert.Equal(100, proof.Bytes);
        Assert.Equal(DerivedMedia.Digest("100|" + Hash('a') + "\n"), proof.PayloadSha256);
        using var wrongIndex = new AvcUnspecifiedFramePacketProof(false, 0, 1920, 1080, "1:1");
        Assert.Throws<IOException>(() => wrongIndex.Write(Encoding.UTF8.GetBytes(Packet(1))));
        using var side = new AvcUnspecifiedFramePacketProof(false, 0, 1920, 1080, "1:1");
        Assert.Throws<IOException>(() => side.Write(Encoding.UTF8.GetBytes(Packet().TrimEnd('\n') + "|side_data_type=unknown\n")));
        using var incomplete = new AvcUnspecifiedFramePacketProof(false, 0, 1920, 1080, "1:1");
        incomplete.Write(Encoding.UTF8.GetBytes(Packet().TrimEnd('\n')));
        Assert.Throws<IOException>(() => incomplete.CompletePackets());
    }
}
