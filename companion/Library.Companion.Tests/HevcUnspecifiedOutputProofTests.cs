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
