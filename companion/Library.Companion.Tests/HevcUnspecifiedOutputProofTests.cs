using System.Text;
using System.Text.Json;
using Library.Companion;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;

public sealed class HevcUnspecifiedOutputProofTests
{
    static string H(char c) => new(c, 64);
    static WorkerSource Candidate() => new("stage", "invented-hevc.mkv", new(2048, 1, "invented-output"), H('a'));
    static AvcUnspecifiedSourceReview Review() => new(new("source", "invented.mkv", new(4096, 1, "invented-source"), H('b')),
        1, 1, ["eng"], [new(1, "eng", "main"), new(2, "eng", "subtitle")], true);
    static JsonElement Probe(bool output, string color = "unknown", string range = "tv", string chroma = "left",
        string sar = "1:1", string chapterTitle = "invented", string audioCodec = "pcm_s16le", int forced = 1,
        string audioLanguage = "eng") =>
        JsonSerializer.SerializeToElement(new
        {
            @format = new { format_name = "matroska,webm", duration = "1.000000" },
            streams = new object[]
            {
                new { index = 0, codec_type = "video", codec_name = output ? "hevc" : "h264", profile = output ? "Main" : "High",
                    pix_fmt = "yuv420p", field_order = "progressive", width = 1920, height = 1080,
                    sample_aspect_ratio = sar, r_frame_rate = "24/1", color_range = range, color_primaries = color,
                    color_transfer = color, color_space = color, chroma_location = chroma, extradata_hash = "SHA256:" + H('c'),
                    disposition = new { @default = 0 } },
                new { index = 1, codec_type = "audio", codec_name = audioCodec, sample_rate = "48000", channels = 2,
                    sample_fmt = "s16", disposition = new { @default = 1 }, tags = new { language = audioLanguage } },
                new { index = 2, codec_type = "subtitle", codec_name = "subrip", disposition = new { forced },
                    tags = new { language = "eng" } }
            },
            chapters = new[] { new { start_time = "0.000000", end_time = "1.000000", tags = new { title = chapterTitle } } }
        });
    static AvcUnspecifiedSourceProof Source(JsonElement probe)
    {
        var review = Review();
        SelectedStream[] selected = [new(0, "video", "h264", "", []), new(1, "audio", "pcm_s16le", "eng", ["default"]),
            new(2, "subtitle", "subrip", "eng", ["forced"])];
        return new(AvcUnspecifiedProofPolicy.Algorithm, AvcUnspecifiedProofPolicy.Digest(review), review.Source,
            NativeMediaProcessor.FfmpegSha256, NativeMediaProcessor.FfprobeSha256, AvcUnspecifiedProofPolicy.Digest(probe), H('2'),
            0, selected, 3, "1:1",
            new(1,1,"V_MPEG4/ISO/AVC",H('c'),H('d'),H('e'),4,1920,1080,"absent","matrix=absent;transfer=absent;primaries=absent",
                H('f'),20,4096,40,100,3,24,2000,H('1'),24,H('2')),
            new(H('3'),2500,27,1,1,24,0,H('4'),"inferred-limited","omitted-unspecified",1920,1080,H('d'),H('e'),24,H('2')),
            new(24,2000,H('7'),H('1')),new(24,H('5'),H('6')),[new(1,20,H('8')),new(2,1,H('9'))]);
    }

    static HevcMatroskaColourProof Container() => new(1,1,"V_MPEGH/ISO/HEVC",H('c'),H('d'),H('e'),H('f'),
        4,1920,1080,"broadcast-limited","matrix=absent;transfer=absent;primaries=absent",H('1'),20,2048,40,100,
        3,24,1000,H('2'),24,H('3'),"explicit-left");
    static HevcBitstreamProof Bits() => new(H('4'),1500,27,1,1,1,24,0,H('5'),"explicit-limited","explicit-unspecified",
        1920,1080,H('d'),H('e'),H('f'),24,H('3'),"inferred-left");

    [Fact]
    public void ExactApprovedReviewIsReadOnlyAndMustReferToSeparateCandidate()
    {
        var review = new HevcUnspecifiedOutputReview(Review(), H('8'), Candidate());
        HashSet<string> Approve(HevcUnspecifiedOutputReview r) => [AvcUnspecifiedProofPolicy.Digest(r)];
        HevcUnspecifiedOutputPolicy.ValidateReview(review, Approve(review));
        Assert.Throws<IOException>(() => HevcUnspecifiedOutputPolicy.ValidateReview(review, new HashSet<string>()));
        foreach (var candidate in new[] {
            Candidate() with { RootId = review.SourceReview.Source.RootId },
            Candidate() with { Observation = review.SourceReview.Source.Observation },
            Candidate() with { Observation = Candidate().Observation with { Bytes = 4097 } }
        })
        {
            var changed = review with { Candidate = candidate };
            Assert.Throws<IOException>(() => HevcUnspecifiedOutputPolicy.ValidateReview(changed, Approve(changed)));
        }
        Assert.Throws<IOException>(()=>HevcUnspecifiedOutputPolicy.ValidateReview(review with { SourceProofSha256 = H('9') },Approve(review)));
    }

    [Fact]
    public void ExactInventoryPreservesChaptersTrackMetadataAndNeverManufacturesColour()
    {
        var original = Probe(false); var source = Source(original); var container = Container();
        var digest = HevcUnspecifiedOutputPolicy.ValidateInventory(source, original, Probe(true), container, out _);
        Assert.Equal(64, digest.Length);
        foreach(var output in new[] {
            Probe(true,color:"bt709"),Probe(true,range:"pc"),Probe(true,range:"unknown"),Probe(true,chroma:"center"),
            Probe(true,sar:"4:3"),Probe(true,chapterTitle:"changed"),Probe(true,audioCodec:"aac"),
            Probe(true,forced:0),Probe(true,audioLanguage:"jpn")
        })
            Assert.Throws<IOException>(()=>HevcUnspecifiedOutputPolicy.ValidateInventory(source,original,output,container,out _));
        Assert.Throws<IOException>(()=>HevcUnspecifiedOutputPolicy.ValidateInventory(source,Probe(false,range:"unknown"),Probe(true),container,out _));
        Assert.Throws<IOException>(()=>HevcUnspecifiedOutputPolicy.ValidateInventory(source,original,Probe(true),container with { CodecPrivateSha256=H('0') },out _));
    }

    [Fact]
    public void IndependentOutputProofRefusesAllConflictingOrIncompleteEvidence()
    {
        var source=Source(Probe(false)); var candidate=Candidate(); var container=Container(); var bits=Bits();
        var packets=new AvcVideoPacketProof(24,1000,H('a'),H('2')); var frames=new AvcFrameProof(24,H('b'),source.Frames.SemanticSha256);
        void Match(HevcMatroskaColourProof c,HevcBitstreamProof b,AvcVideoPacketProof p,AvcFrameProof f,Rf20StreamProof[] copied) =>
            HevcUnspecifiedOutputPolicy.Match(source,candidate,c,b,p,f,copied);
        Match(container,bits,packets,frames,source.CopiedPackets);
        foreach(var bad in new[] {
            container with { VideoBlockCount=23 },container with { VideoPayloadSha256=H('0') },
            container with { NonConfigNalSha256=H('0') },container with { VpsSha256=H('0') },
            container with { RangeEvidence="full" },container with { ColourTripletEvidence="matrix=code1;transfer=code2;primaries=code2" },
            container with { ChromaSitingEvidence="conflict" }
        }) Assert.Throws<IOException>(()=>Match(bad,bits,packets,frames,source.CopiedPackets));
        foreach(var bad in new[] {
            bits with { Vps=0 },bits with { RangeEvidence="inferred-limited" },bits with { ColourTripletEvidence="bt709" },
            bits with { SpsSha256=H('0') },bits with { Pictures=23 },bits with { NonConfigNals=23 },bits with { ChromaSitingEvidence="center" }
        }) Assert.Throws<IOException>(()=>Match(container,bad,packets,frames,source.CopiedPackets));
        Assert.Throws<IOException>(()=>Match(container,bits,packets with { Bytes=1001 },frames,source.CopiedPackets));
        Assert.Throws<IOException>(()=>Match(container,bits,packets,frames with { Count=23 },source.CopiedPackets));
        Assert.Throws<IOException>(()=>Match(container,bits,packets,frames with { SemanticSha256=H('0') },source.CopiedPackets));
        Assert.Throws<IOException>(()=>Match(container,bits,packets,frames,[new(1,20,H('0')),source.CopiedPackets[1]]));
    }

    [Fact]
    public void StructuralMismatchDiagnosticNamesIndividualFieldsAndKeepsTheOldRefusal()
    {
        var source = Source(Probe(false)); var candidate = Candidate(); var container = Container(); var bits = Bits();
        var packets = new AvcVideoPacketProof(24,1000,H('a'),H('2'));
        var frames = new AvcFrameProof(24,H('b'),source.Frames.SemanticSha256);
        string[] Labels(HevcMatroskaColourProof? c = null, HevcBitstreamProof? b = null,
            AvcVideoPacketProof? p = null, AvcFrameProof? f = null, Rf20StreamProof[]? copied = null) =>
            HevcUnspecifiedOutputPolicy.Mismatches(source,candidate,c??container,b??bits,p??packets,f??frames,copied??source.CopiedPackets);
        const string oldRefusal = "HEVC output does not preserve complete source frame/timeline/track and limited-unspecified semantics.";
        void Refuses(HevcMatroskaColourProof c, HevcBitstreamProof b, AvcVideoPacketProof p, AvcFrameProof f, Rf20StreamProof[] copied)
        {
            Assert.NotEmpty(Labels(c,b,p,f,copied));
            var ex = Assert.Throws<IOException>(() => HevcUnspecifiedOutputPolicy.Match(source,candidate,c,b,p,f,copied));
            Assert.Equal(oldRefusal,ex.Message);
        }

        Assert.Empty(Labels());
        HevcUnspecifiedOutputPolicy.Match(source,candidate,container,bits,packets,frames,source.CopiedPackets);

        var badFrames = frames with { Count=23, SemanticSha256=H('0'), EditorialClockFrames=0 };
        Assert.Equal(new[] { "bitstream.pictures-vs-frames.count", "frames.count-vs-source",
            "frames.editorialClockFrames", "frames.semanticSha256-vs-source" }, Labels(f:badFrames));
        Refuses(container,bits,packets,badFrames,source.CopiedPackets);

        var badPackets = packets with { Count=23, Bytes=2049, PayloadSha256=H('0') };
        Assert.Equal(new[] { "bitstream.pictures-vs-packets.count", "packets.bytes", "container.videoPayloadBytes-vs-packets.bytes",
            "container.videoPayloadSha256-vs-packets.payloadSha256" },Labels(p:badPackets));
        Refuses(container,bits,badPackets,frames,source.CopiedPackets);

        var badContainer = container with { CodecId="invented", RangeEvidence="full",
            ColourTripletEvidence="matrix=code1;transfer=code2;primaries=code2", ChromaSitingEvidence="center",
            VpsSha256=H('0'), SpsSha256=H('0'), PpsSha256=H('0'), Width=1280, Height=720,
            VideoBlockCount=23, NonConfigNals=0, NonConfigNalSha256=H('0'), SeiNals=1, PictureTimingSeiPayloads=1 };
        Assert.Equal(new[] { "container.codecId", "container.rangeEvidence", "container.colourTripletEvidence", "container.chromaSitingEvidence",
            "container.vpsSha256-vs-bitstream", "container.spsSha256-vs-bitstream", "container.ppsSha256-vs-bitstream",
            "container.width-vs-source", "container.height-vs-source", "bitstream.width-vs-container", "bitstream.height-vs-container",
            "bitstream.pictures-vs-container.videoBlockCount", "container.nonConfigNals", "container.nonConfigNals-vs-bitstream",
            "container.nonConfigNalSha256-vs-bitstream", "container.seiNals-vs-bitstream.sei",
            "container.pictureTimingSeiPayloads-vs-bitstream" },Labels(c:badContainer));
        Refuses(badContainer,bits,packets,frames,source.CopiedPackets);

        var badBits = bits with { ChromaSitingEvidence="center", RangeEvidence="full", ColourTripletEvidence="bt709",
            Vps=0, Sps=0, Pps=0, Nals=0, Bytes=0, Pictures=0, Sei=-1, NonConfigNals=0,
            PictureTimingAuCpbDelayBits=1, PictureTimingDpbOutputDelayBits=1,
            ShortTermSpsSelectedSlices=1, IdrPictures=1, ShortTermSpsNegativePictures=1, ShortTermSliceExplicitSets=1 };
        Assert.Equal(new[] { "bitstream.chromaSitingEvidence", "bitstream.rangeEvidence", "bitstream.colourTripletEvidence",
            "bitstream.vps", "bitstream.sps", "bitstream.pps", "bitstream.nals", "bitstream.bytes", "bitstream.pictures",
            "bitstream.pictures-vs-frames.count", "bitstream.pictures-vs-packets.count", "bitstream.pictures-vs-container.videoBlockCount",
            "container.nonConfigNals-vs-bitstream", "bitstream.sei", "container.seiNals-vs-bitstream.sei",
            "bitstream.pictureTimingAuCpbDelayBits", "bitstream.pictureTimingDpbOutputDelayBits", "bitstream.shortTermSpsSelectedSlices",
            "bitstream.idrPictures", "bitstream.shortTermSpsNegativePictures", "bitstream.shortTermSliceExplicitSets" }, Labels(b:badBits));
        Refuses(container,badBits,packets,frames,source.CopiedPackets);

        Rf20StreamProof[] badCopied = [new(9,21,H('0'))];
        Assert.Equal(new[] { "copiedPackets.length", "copiedPackets[0].index", "copiedPackets[0].count", "copiedPackets[0].sha256" },
            Labels(copied:badCopied));
        Refuses(container,bits,packets,frames,badCopied);
        Assert.Equal(new[] { "copiedPackets[1].count" },Labels(copied:[source.CopiedPackets[0],source.CopiedPackets[1] with { Count=2 }]));
    }

    [Fact]
    public void DiagnosticIsNotAReplacementForExistingHashValidation()
    {
        var source=Source(Probe(false)); var candidate=Candidate(); var container=Container(); var bits=Bits();
        var packets=new AvcVideoPacketProof(24,1000,H('a'),H('2'));
        var frames=new AvcFrameProof(24,H('b'),source.Frames.SemanticSha256);
        var malformed=bits with { AnnexBSha256="invalid" }; // not compared to another observation in the structural gate
        Assert.Empty(HevcUnspecifiedOutputPolicy.Mismatches(source,candidate,container,malformed,packets,frames,source.CopiedPackets));
        Assert.Equal("Invalid SHA-256.",Assert.Throws<ArgumentException>(()=>
            HevcUnspecifiedOutputPolicy.Match(source,candidate,container,malformed,packets,frames,source.CopiedPackets)).Message);
        var alsoMismatched=frames with { SemanticSha256=H('0') };
        Assert.Equal("HEVC output does not preserve complete source frame/timeline/track and limited-unspecified semantics.",
            Assert.Throws<IOException>(()=>HevcUnspecifiedOutputPolicy.Match(source,candidate,container,malformed,packets,alsoMismatched,source.CopiedPackets)).Message);
    }

    [Fact]
    public void DeclaredTimingProofRequiresIndependentExactSeiCountsAndCompletePictureAssociation()
    {
        var source = Source(Probe(false)); var candidate = Candidate();
        var container = Container() with { NonConfigNals = 48, SeiNals = 24, PictureTimingSeiPayloads = 24 };
        var bits = Bits() with { Nals = 51, NonConfigNals = 48, Sei = 24, PictureTimingSeiPayloads = 24,
            PictureTimingAuCpbDelayBits = 16, PictureTimingDpbOutputDelayBits = 6 };
        var packets = new AvcVideoPacketProof(24,1000,H('a'),H('2'));
        var frames = new AvcFrameProof(24,H('b'),source.Frames.SemanticSha256);
        void Match(HevcMatroskaColourProof c, HevcBitstreamProof b) =>
            HevcUnspecifiedOutputPolicy.Match(source,candidate,c,b,packets,frames,source.CopiedPackets);
        Match(container,bits);
        Assert.Throws<IOException>(()=>Match(container with { SeiNals=23 },bits));
        Assert.Throws<IOException>(()=>Match(container with { PictureTimingSeiPayloads=23 },bits));
        Assert.Throws<IOException>(()=>Match(container,bits with { PictureTimingAuCpbDelayBits=0 }));
        Assert.Throws<IOException>(()=>Match(container,bits with { PictureTimingDpbOutputDelayBits=33 }));
        Assert.Throws<IOException>(()=>Match(container with { PictureTimingSeiPayloads=23 },bits with { PictureTimingSeiPayloads=23 }));
        Assert.Throws<IOException>(()=>Match(container with { SeiNals=25, NonConfigNals=49 },bits with { Sei=25, NonConfigNals=49, Nals=52 }));
        Assert.Throws<IOException>(()=>Match(Container(),Bits() with { PictureTimingAuCpbDelayBits=16 }));
        var rps = bits with { ShortTermSpsSets=1, ShortTermSpsNegativePictures=5, ShortTermSliceExplicitSets=23, IdrPictures=1 };
        Match(container,rps);
        Assert.Throws<IOException>(()=>Match(container,rps with { ShortTermSpsSelectedSlices=1 }));
        Assert.Throws<IOException>(()=>Match(container,rps with { ShortTermSliceExplicitSets=22 }));
        Assert.Throws<IOException>(()=>Match(container,rps with { ShortTermSpsNegativePictures=4 }));
        Assert.Throws<IOException>(()=>Match(container,rps with { IdrPictures=25 }));
        Assert.Throws<IOException>(()=>Match(Container(),Bits() with { ShortTermSpsSets=1, ShortTermSpsNegativePictures=5, ShortTermSliceExplicitSets=23, IdrPictures=1 }));
    }

    [Fact]
    public void ExactCandidateProfilesRefuseDifferentEncoderTiming()
    {
        var cpu=Bits();
        var gpu=cpu with { Sei=24, PictureTimingSeiPayloads=24, PictureTimingAuCpbDelayBits=16, PictureTimingDpbOutputDelayBits=6,
            ShortTermSpsSets=1, ShortTermSpsNegativePictures=5, ShortTermSliceExplicitSets=23, IdrPictures=1 };
        ReviewedPpsCandidatePolicy.CheckProfileTiming(ReviewedPpsCandidatePolicy.Cpu,cpu);
        ReviewedPpsCandidatePolicy.CheckProfileTiming(ReviewedPpsCandidatePolicy.Gpu,gpu);
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.CheckProfileTiming(ReviewedPpsCandidatePolicy.Cpu,gpu));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.CheckProfileTiming(ReviewedPpsCandidatePolicy.Gpu,cpu));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.CheckProfileTiming(ReviewedPpsCandidatePolicy.Gpu,gpu with { PictureTimingAuCpbDelayBits=15 }));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.CheckProfileTiming(ReviewedPpsCandidatePolicy.Gpu,gpu with { PictureTimingDpbOutputDelayBits=7 }));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.CheckProfileTiming(ReviewedPpsCandidatePolicy.Gpu,gpu with { PictureTimingSeiPayloads=23 }));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.CheckProfileTiming(ReviewedPpsCandidatePolicy.Gpu,gpu with { Sei=25 }));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.CheckProfileTiming(ReviewedPpsCandidatePolicy.Gpu,gpu with { ShortTermSpsSets=0 }));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.CheckProfileTiming(ReviewedPpsCandidatePolicy.Gpu,gpu with { ShortTermSpsNegativePictures=4 }));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.CheckProfileTiming(ReviewedPpsCandidatePolicy.Gpu,gpu with { ShortTermSpsSelectedSlices=1 }));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.CheckProfileTiming(ReviewedPpsCandidatePolicy.Gpu,gpu with { ShortTermSliceExplicitSets=22 }));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.CheckProfileTiming(ReviewedPpsCandidatePolicy.Gpu,gpu with { IdrPictures=0 }));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.CheckProfileTiming(ReviewedPpsCandidatePolicy.Cpu,cpu with { ShortTermSpsSets=1 }));
    }

    [Fact]
    public void ReviewedPpsReceiptBindsFullSourceProofAndDistinctNonArchiveOutput()
    {
        var sourceReview = new AvcReviewedPpsSourceReview(Review(), AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm);
        var coreSource = Source(Probe(false)) with { Algorithm = AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm };
        var pps = new AvcReviewedPpsEvidence(coreSource.Container.PpsSha256, 2, H('a'), 1, H('b'), 24, H('c'));
        var source = new AvcReviewedPpsSourceProof(AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm,
            AvcUnspecifiedProofPolicy.Digest(sourceReview), coreSource, pps, pps);
        var approved = AvcUnspecifiedProofPolicy.Digest(source);
        var candidate = Candidate() with { RelativePath = "invented-hevc.mkv.partial" };
        var review = new HevcUnspecifiedOutputReview(sourceReview.Review, approved, candidate);
        var algorithm = HevcUnspecifiedOutputPolicy.ReviewedPpsAlgorithm;
        var reviewSha = AvcUnspecifiedProofPolicy.Digest(review);
        var core = new HevcUnspecifiedOutputProof(algorithm, reviewSha, approved, coreSource.Source, candidate,
            NativeMediaProcessor.FfmpegSha256, NativeMediaProcessor.FfprobeSha256, H('d'), H('e'), Container(), Bits(),
            new(24,1000,H('a'),H('2')), new(24,H('b'),coreSource.Frames.SemanticSha256), coreSource.CopiedPackets);
        var wrapper = new HevcReviewedPpsOutputProof(algorithm, reviewSha, approved, core);
        void Match(HevcReviewedPpsOutputProof output) =>
            HevcUnspecifiedOutputPolicy.MatchReviewedPpsOutput(sourceReview, source, approved, candidate, output);
        Match(wrapper);
        foreach (var bad in new[] {
            wrapper with { Algorithm = HevcUnspecifiedOutputPolicy.Algorithm },
            wrapper with { ArchiveEligible = true }, wrapper with { Executable = true },
            wrapper with { SourceProofSha256 = H('0') }, wrapper with { ReviewSha256 = H('0') },
            wrapper with { Core = core with { Algorithm = HevcUnspecifiedOutputPolicy.Algorithm } },
            wrapper with { Core = core with { SourceProofSha256 = H('0') } },
            wrapper with { Core = core with { ReviewSha256 = H('0') } },
            wrapper with { Core = core with { ArchiveEligible = true } },
            wrapper with { Core = core with { Executable = true } },
            wrapper with { Core = core with { FfmpegSha256 = H('0') } },
            wrapper with { Core = core with { Candidate = candidate with { RelativePath = "invented-hevc.mkv" } } },
            wrapper with { Core = core with { Candidate = candidate with { Sha256 = H('0') } } },
            wrapper with { Core = core with { Frames = core.Frames with { SemanticSha256 = H('0') } } },
            wrapper with { Core = core with { Bitstream = core.Bitstream with { ColourTripletEvidence = "omitted-unspecified" } } },
            wrapper with { Core = core with { Container = core.Container with { VideoBlockCount = 23 } } }
        }) Assert.Throws<IOException>(() => Match(bad));
        Assert.Throws<IOException>(() => HevcUnspecifiedOutputPolicy.MatchReviewedPpsOutput(sourceReview,
            source with { ContainerPps = pps with { ActivePpsSequenceSha256 = H('0') } }, approved, candidate, wrapper));
        Assert.Throws<IOException>(() => HevcUnspecifiedOutputPolicy.MatchReviewedPpsOutput(sourceReview,
            source, AvcUnspecifiedProofPolicy.Digest(coreSource), candidate, wrapper));
    }

    [Fact]
    public void ReviewedPpsCandidateCommandsBindExactProfileAndProofAndRetainUnknownColour()
    {
        var review = new AvcReviewedPpsSourceReview(Review(), AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm);
        var core = Source(Probe(false)) with { Algorithm = review.Algorithm };
        var pps = new AvcReviewedPpsEvidence(core.Container.PpsSha256, 2, H('a'), 1, H('b'), 24, H('c'));
        var proof = new AvcReviewedPpsSourceProof(review.Algorithm, AvcUnspecifiedProofPolicy.Digest(review), core, pps, pps);
        var cpu = new ReviewedPpsCandidateCommand(review, AvcUnspecifiedProofPolicy.Digest(proof),
            Guid.NewGuid().ToString("N"), "stage", ReviewedPpsCandidatePolicy.Cpu, true);
        var gpu = cpu with { Profile = ReviewedPpsCandidatePolicy.Gpu };
        HashSet<string> Approved(ReviewedPpsCandidateCommand c) => [ReviewedPpsCandidatePolicy.Digest(c)];
        ReviewedPpsCandidatePolicy.Validate(cpu, Approved(cpu));
        ReviewedPpsCandidatePolicy.Validate(gpu, Approved(gpu));
        Assert.Throws<IOException>(() => ReviewedPpsCandidatePolicy.Validate(gpu, Approved(cpu)));
        Assert.Throws<IOException>(() => ReviewedPpsCandidatePolicy.Validate(cpu with { ConfirmFullTitle = false }, Approved(cpu)));
        foreach (var bad in new[] { cpu with { Profile = Rf20CandidatePolicy.Profile },
            cpu with { Profile = AvcUnspecifiedProofPolicy.CpuPreview }, cpu with { TargetRootId = "source" } })
            Assert.Throws<IOException>(() => ReviewedPpsCandidatePolicy.Validate(bad, Approved(bad)));
        Assert.Throws<IOException>(() => ReviewedPpsCandidatePolicy.Arguments(cpu with { SourceProofSha256 = H('0') }, proof));
        Assert.Throws<IOException>(() => ReviewedPpsCandidatePolicy.Arguments(cpu, proof with { AnnexBPps = pps with { ActivePpsSequenceSha256 = H('0') } }));
        ReviewedPpsCandidatePolicy.CheckSourceInventory(proof, Probe(false));
        Assert.Throws<IOException>(() => ReviewedPpsCandidatePolicy.CheckSourceInventory(proof, Probe(false,chroma:"center")));
        var conflicting = Probe(false,chroma:"center");
        var internallyMatched = proof with { Core = proof.Core with { ProbeSha256 = AvcUnspecifiedProofPolicy.Digest(conflicting) } };
        Assert.Throws<IOException>(() => ReviewedPpsCandidatePolicy.CheckSourceInventory(internallyMatched, conflicting));
        foreach (var c in new[] { cpu, gpu })
        {
            var args = ReviewedPpsCandidatePolicy.Arguments(c, proof);
            Assert.Equal("fd:", args.Last()); Assert.Equal(2, args.Count(a => a == "fd:"));
            Assert.Contains("hevc_metadata=video_full_range_flag=0:colour_primaries=2:transfer_characteristics=2:matrix_coefficients=2", args);
            Assert.Contains("passthrough", args); Assert.Contains("demux", args); Assert.Contains("-copyts", args);
            Assert.Equal("copy", args[Array.IndexOf(args, "-c") + 1]); Assert.Equal("0", args[Array.IndexOf(args, "-map_chapters") + 1]);
            Assert.DoesNotContain("bt709", args); Assert.DoesNotContain("bt2020", args);
            Assert.DoesNotContain("invented.mkv", args); Assert.Contains("4096", args);
            Assert.Equal("2", args[Array.IndexOf(args, "-color_primaries") + 1]);
            Assert.Equal("2", args[Array.IndexOf(args, "-color_trc") + 1]);
            Assert.Equal("2", args[Array.IndexOf(args, "-colorspace") + 1]);
        }
        var cpuArgs = ReviewedPpsCandidatePolicy.Arguments(cpu, proof);
        Assert.Contains("libx265", cpuArgs); Assert.Contains("20", cpuArgs); Assert.Contains("slow", cpuArgs);
        Assert.Contains(cpuArgs, a => a.Contains("colorprim=2:transfer=2:colormatrix=2:info=0", StringComparison.Ordinal));
        var gpuArgs = ReviewedPpsCandidatePolicy.Arguments(gpu, proof);
        Assert.Contains("hevc_nvenc", gpuArgs); Assert.Contains("p7", gpuArgs); Assert.Contains("hq", gpuArgs); Assert.Contains("24", gpuArgs);
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.GpuQuality(cpu.Profile));
        Assert.Throws<IOException>(() => Rf20CandidatePolicy.GpuQuality(gpu.Profile));
    }

    [Fact]
    public void OptionalEditorialClockPolicyIsBoundThroughCandidateCommandAndOnlyGpuDiscardFlagChanges()
    {
        var strict = new AvcReviewedPpsSourceReview(Review(), AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm);
        var optional = strict with { EditorialClockPolicy = AvcUnspecifiedProofPolicy.OptionalEditorialClockPolicy };
        var core = Source(Probe(false)) with { Algorithm = strict.Algorithm };
        var pps = new AvcReviewedPpsEvidence(core.Container.PpsSha256, 2, H('a'), 1, H('b'), 24, H('c'));
        var sourceClock = new AvcEditorialClockEvidence(optional.EditorialClockPolicy!, 1001, 48000, 24, 24, H('d'));
        var strictProof = new AvcReviewedPpsSourceProof(strict.Algorithm, AvcUnspecifiedProofPolicy.Digest(strict), core, pps, pps);
        var optionalProof = new AvcReviewedPpsSourceProof(optional.Algorithm, AvcUnspecifiedProofPolicy.Digest(optional),
            core with { Frames = core.Frames with { EditorialClockFrames = 24 } }, pps, pps,
            ContainerEditorialClock: sourceClock, AnnexBEditorialClock: sourceClock);
        var strictGpu = new ReviewedPpsCandidateCommand(strict, AvcUnspecifiedProofPolicy.Digest(strictProof),
            Guid.NewGuid().ToString("N"), "stage", ReviewedPpsCandidatePolicy.Gpu, true);
        var optedGpu = strictGpu with { SourceReview = optional, SourceProofSha256 = AvcUnspecifiedProofPolicy.Digest(optionalProof) };
        Assert.NotEqual(ReviewedPpsCandidatePolicy.Digest(strictGpu),ReviewedPpsCandidatePolicy.Digest(optedGpu));
        HashSet<string> strictApprovals = [ReviewedPpsCandidatePolicy.Digest(strictGpu)];
        HashSet<string> optionalApprovals = [ReviewedPpsCandidatePolicy.Digest(optedGpu)];
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.Validate(optedGpu,strictApprovals));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.Validate(strictGpu,optionalApprovals));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.MatchSource(optedGpu,strictProof));
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.MatchSource(strictGpu,optionalProof));
        // Pinned recomputation output is matched against the immutable proof digest.
        var changed = sourceClock with { SemanticSha256 = H('e') };
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.MatchSource(optedGpu,
            optionalProof with { ContainerEditorialClock = changed, AnnexBEditorialClock = changed }));
        ReviewedPpsCandidatePolicy.Validate(optedGpu,optionalApprovals);
        var strictArgs = ReviewedPpsCandidatePolicy.Arguments(strictGpu,strictProof);
        var optionalArgs = ReviewedPpsCandidatePolicy.Arguments(optedGpu,optionalProof);
        var index = Array.IndexOf(optionalArgs,"-s12m_tc");
        Assert.True(index>=0);Assert.Equal("0",optionalArgs[index+1]);
        Assert.DoesNotContain("-s12m_tc",strictArgs);
        Assert.Equal(strictArgs,optionalArgs.Where((_,i)=>i!=index&&i!=index+1).ToArray());
        Assert.Equal(
            ReviewedPpsCandidatePolicy.Arguments(strictGpu with { Profile=ReviewedPpsCandidatePolicy.Cpu },strictProof),
            ReviewedPpsCandidatePolicy.Arguments(optedGpu with { Profile=ReviewedPpsCandidatePolicy.Cpu },optionalProof));
        // Output proof still does not accept HEVC editorial clock metadata.
        Assert.Throws<IOException>(()=>HevcUnspecifiedOutputPolicy.Match(optionalProof.Core,Candidate(),Container(),Bits(),
            new(24,1000,H('a'),H('2')), new(24,H('b'),core.Frames.SemanticSha256,24),core.CopiedPackets));
    }

    [Fact]
    public void ReviewedPpsCandidateReceiptCannotSubstituteApprovalProfileOrProof()
    {
        var review = new AvcReviewedPpsSourceReview(Review(), AvcUnspecifiedProofPolicy.ReviewedPpsAlgorithm);
        var core = Source(Probe(false)) with { Algorithm = review.Algorithm };
        var pps = new AvcReviewedPpsEvidence(core.Container.PpsSha256, 2, H('a'), 1, H('b'), 24, H('c'));
        var proof = new AvcReviewedPpsSourceProof(review.Algorithm, AvcUnspecifiedProofPolicy.Digest(review), core, pps, pps);
        var command = new ReviewedPpsCandidateCommand(review, AvcUnspecifiedProofPolicy.Digest(proof),
            Guid.NewGuid().ToString("N"), "stage", ReviewedPpsCandidatePolicy.Cpu, true);
        var final = ReviewedPpsCandidatePolicy.Destination(command);
        var candidate = Candidate() with { RelativePath = final + ".partial" };
        var outputReview = new HevcUnspecifiedOutputReview(review.Review, command.SourceProofSha256, candidate);
        var sha = AvcUnspecifiedProofPolicy.Digest(outputReview); var algorithm = HevcUnspecifiedOutputPolicy.ReviewedPpsAlgorithm;
        var output = new HevcUnspecifiedOutputProof(algorithm, sha, command.SourceProofSha256, core.Source, candidate,
            NativeMediaProcessor.FfmpegSha256, NativeMediaProcessor.FfprobeSha256, H('d'), H('e'), Container(), Bits(),
            new(24,1000,H('a'),H('2')), new(24,H('b'),core.Frames.SemanticSha256), core.CopiedPackets);
        var wrapper = new HevcReviewedPpsOutputProof(algorithm, sha, command.SourceProofSha256, output);
        var receipt = new ReviewedPpsCandidateResult(ReviewedPpsCandidatePolicy.Digest(command), command.Profile, core.Source,
            "stage", final, candidate.Observation, candidate.Sha256, proof, wrapper, 1024);
        ReviewedPpsCandidatePolicy.Match(command, receipt);
        foreach (var bad in new[] { receipt with { ArchiveEligible = true }, receipt with { Profile = ReviewedPpsCandidatePolicy.Gpu },
            receipt with { CommandSha256 = H('0') }, receipt with { RelativePath = "wrong.mkv" },
            receipt with { TargetRootId = "source" }, receipt with { Sha256 = H('0') }, receipt with { PeakCommittedBytes = 0 },
            receipt with { Output = receipt.Output with { Identity = core.Source.Observation.Identity } },
            receipt with { SourceProof = proof with { ArchiveEligible = true } },
            receipt with { OutputProof = wrapper with { Core = output with { Frames = output.Frames with { Count = 23 } } } } })
            Assert.Throws<IOException>(() => ReviewedPpsCandidatePolicy.Match(command, bad));
    }

    [Fact]
    public void EveryOutputDecodedFrameMustExplicitlyReportLimitedRangeAndNoOpaqueSideData()
    {
        const string row="frame|best_effort_timestamp_time=0.000000|width=1920|height=1080|pix_fmt=yuv420p|sample_aspect_ratio=1:1|interlaced_frame=0";
        AvcFrameProof Frame(string line)
        {
            using var sink=new AvcUnspecifiedFramePacketProof(true,0,1920,1080,"1:1",requireExplicitLimited:true);
            sink.Write(Encoding.UTF8.GetBytes(line+"\n")); return sink.CompleteFrames();
        }
        Assert.Equal(1,Frame(row+"|color_range=tv").Count);
        foreach(var bad in new[] { row,row+"|color_range=unknown",row+"|color_range=pc",row+"|color_range=tv|color_space=bt709",
            row+"|color_range=tv|side_data_type=H.26[45] User Data Unregistered SEI message",
            row+"|color_range=tv|side_data_type=HDR Dynamic Metadata SMPTE2094-40 (HDR10+)" })
            Assert.Throws<IOException>(()=>Frame(bad));
    }
}
