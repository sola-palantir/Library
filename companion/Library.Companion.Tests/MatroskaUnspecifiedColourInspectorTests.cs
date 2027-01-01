using System.Security.Cryptography;
using System.Text;
using Library.Companion;
using Xunit;

namespace Library.Companion.Tests;

public sealed class MatroskaUnspecifiedColourInspectorTests
{
    private static byte[] Join(params byte[][] values) => values.SelectMany(v => v).ToArray();
    private static byte[] Id(uint id)
    {
        var bytes = new List<byte>();
        while (id > 0) { bytes.Insert(0, (byte)id); id >>= 8; }
        return bytes.ToArray();
    }
    private static byte[] Size(int size)
    {
        for (var n = 1; n <= 4; n++)
        {
            if (size >= (1L << (7 * n)) - 1) continue;
            var result = new byte[n];
            var value = size;
            for (var k = n - 1; k >= 0; k--) { result[k] = (byte)value; value >>= 8; }
            result[0] |= (byte)(1 << (8 - n));
            return result;
        }
        throw new ArgumentException("Test element too large.");
    }
    private static byte[] E(uint id, params byte[][] data)
    {
        var payload = Join(data);
        return Join(Id(id), Size(payload.Length), payload);
    }
    private static byte[] U(uint id, ulong value)
    {
        var bytes = new List<byte>();
        do { bytes.Insert(0, (byte)value); value >>= 8; } while (value != 0);
        return E(id, bytes.ToArray());
    }
    private static byte[] T(uint id, string value) => E(id, Encoding.UTF8.GetBytes(value));

    // Invented avcC framing bytes only. Actual SPS/PPS syntax is checked by
    // the independent AVC scanner; these tests exercise container parsing.
    private static readonly byte[] Sps = [0x67, 0x64, 0x00, 0x28, 0x80];
    private static readonly byte[] Pps = [0x68, 0x80];
    private static readonly byte[] AvcC = Join([1, 0x64, 0, 0x28, 0xFF, 0xE1, 0, 5], Sps, [1, 0, 2], Pps, [0xFD, 0xF8, 0xF8, 0]);
    private static byte[] Header() => E(0x1A45DFA3, U(0x4286, 1), U(0x42F7, 1), U(0x42F2, 4),
        U(0x42F3, 8), T(0x4282, "matroska"), U(0x4287, 4), U(0x4285, 2));
    private static byte[] Info() => E(0x1549A966, U(0x2AD7B1, 1_000_000), T(0x4D80, "invented"), T(0x5741, "invented"));
    private static byte[] Video(params byte[][] extra) => E(0xE0, Join(U(0xB0, 1920), U(0xBA, 1080), Join(extra)));
    private static byte[] Entry(byte[]? video = null, byte[]? config = null, params byte[][] extra) => E(0xAE,
        Join(U(0xD7, 1), U(0x73C5, 9), U(0x83, 1), T(0x86, "V_MPEG4/ISO/AVC"), E(0x63A2, config ?? AvcC), video ?? Video(), Join(extra)));
    private static byte[] Audio(ulong number = 2) => E(0xAE, U(0xD7, number), U(0x73C5, 10), U(0x83, 2), T(0x86, "A_PCM/INT/LIT"),
        E(0xE1, U(0x9F, 1), U(0x6264, 16)));
    private static byte[] Tracks(params byte[][] entries) => E(0x1654AE6B, entries);
    private static readonly byte[] InventedNal = [0x65, 0x80, 0x01];
    private static byte[] Avcc(params byte[][] nals) => Join(nals.Select(n =>
        Join([(byte)(n.Length >> 24), (byte)(n.Length >> 16), (byte)(n.Length >> 8), (byte)n.Length], n)).ToArray());
    private static byte[] Block(byte flags = 0x80, byte track = 0x81, byte[]? payload = null) =>
        E(0xA3, [track, 0, 0, flags], payload ?? (track == 0x81 ? Avcc(InventedNal) : [1, 2, 3]));
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static string Aggregate(params byte[][] chunks) =>
        Hash(Encoding.ASCII.GetBytes(string.Concat(chunks.Select(data => data.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + Hash(data) + "\n"))));
    private static byte[] Cluster(params byte[][] blocks) => E(0x1F43B675, Join(U(0xE7, 0), Join(blocks)));
    private static byte[] File(params byte[][] segment) => Join(Header(), E(0x18538067, segment));
    private static byte[] Default(byte[]? entry = null) => File(Info(), Tracks(entry ?? Entry(), Audio()), Cluster(Block(), Block(0, 0x82)));
    private static MatroskaColourProof Inspect(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        return MatroskaUnspecifiedColourInspector.Inspect(input);
    }
    private static void Refused(byte[] bytes) => Assert.ThrowsAny<IOException>(() => Inspect(bytes));

    [Fact]
    public void OptionalEditorialClockDirectContainerAndAnnexHistoriesMatchOnlyCompletePictureBlocks()
    {
        var sps = AvcEditorialClockTrackerTests.Sps(); var pps = AvcEditorialClockTrackerTests.Pps();
        var config = Join([1,sps[1],sps[2],sps[3],0xFF,0xE1,0,(byte)sps.Length],sps,[1,0,(byte)pps.Length],pps,[0xFD,0xF8,0xF8,0]);
        var c1 = AvcEditorialClockTrackerTests.Sei(AvcEditorialClockTrackerTests.Payload(offset:-3));
        var c2 = AvcEditorialClockTrackerTests.Sei(AvcEditorialClockTrackerTests.Payload(frame:0,sec:0,min:0,hour:0,offset:1));
        var v1 = AvcEditorialClockTrackerTests.Slice(); var v2 = AvcEditorialClockTrackerTests.Slice(1);
        byte[] Build(params byte[][] payloads) => File(Info(), Tracks(Entry(config:config), Audio()),
            Cluster(payloads.Select(x=>Block(payload:x)).ToArray()));
        var file = Build(Avcc(sps,pps,c1,v1),Avcc(c2,v2));
        using var ms = new MemoryStream(file);
        var direct = MatroskaUnspecifiedColourInspector.InspectReviewedPpsWithOptionalEditorialClock(ms);
        byte[] raw = AvcEditorialClockTrackerTests.Annex(sps,pps,c1,v1,c2,v2);
        using var scanner = new AvcUnspecifiedColourScanner(raw.Length,sps,pps,true);
        scanner.Write(raw); var bitstream = scanner.Complete();
        Assert.Equal(direct.Clock,scanner.GetEditorialClockEvidence());
        Assert.Equal(direct.PpsEvidence,scanner.GetReviewedPpsEvidence());
        Assert.Equal(direct.Container.NonConfigNalSha256,bitstream.NonConfigNalSha256);
        foreach(var bad in new[] {
            Build(Avcc(sps,pps,c1,v1,c2,v2),Avcc(v2)),
            Build(Avcc(sps,pps,c1),Avcc(v1)),
            Build(Avcc(sps,pps,c1,c2,v1),Avcc(c2,v2)),
            Build(Avcc(sps,pps,v1),Avcc(c2,v2))
        })
        {
            using var badInput=new MemoryStream(bad);
            Assert.Throws<IOException>(()=>MatroskaUnspecifiedColourInspector.InspectReviewedPpsWithOptionalEditorialClock(badInput));
        }
    }

    // Invented hvcC framing only; separate HEVC scanner verifies RBSP syntax.
    private static readonly byte[] Vps = [0x40, 0x01, 0x80];
    private static readonly byte[] HevcSps = [0x42, 0x01, 0x80];
    private static readonly byte[] HevcPps = [0x44, 0x01, 0x80];
    private static readonly byte[] HevcPicture = [0x26, 0x01, 0x80];
    private static byte[] HevcArray(byte type, byte[] nal) => Join([type, 0, 1,
        (byte)(nal.Length >> 8), (byte)nal.Length], nal);
    private static readonly byte[] Hvcc = Join(
        [1, 1, 0x60, 0, 0, 0, 0x90, 0, 0, 0, 0, 0, 0x1e, 0xf0, 0, 0xfc, 0xfd, 0xf8, 0xf8, 0, 0, 0x0f, 3],
        HevcArray(32, Vps), HevcArray(33, HevcSps), HevcArray(34, HevcPps));
    private static byte[] HevcEntry(byte[]? video = null, byte[]? config = null, params byte[][] extra) => E(0xAE,
        Join(U(0xD7, 1), U(0x73C5, 9), U(0x83, 1), T(0x86, "V_MPEGH/ISO/HEVC"),
            E(0x63A2, config ?? Hvcc), video ?? Video(), Join(extra)));
    private static byte[] HevcFile(byte[]? entry = null, params byte[][] blocks) =>
        File(Info(), Tracks(entry ?? HevcEntry(), Audio()), Cluster(blocks.Length == 0
            ? [Block(payload: Avcc(HevcPicture)), Block(track: 0x82)] : blocks));
    private static HevcMatroskaColourProof InspectHevc(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        return MatroskaUnspecifiedColourInspector.InspectHevc(input);
    }
    private static void HevcRefused(byte[] bytes) => Assert.ThrowsAny<IOException>(() => InspectHevc(bytes));

    [Fact]
    public void HevcProofIsIndependentOfAvcAndHashesExactPhysicalVideo()
    {
        var first = Avcc(Vps, HevcSps, HevcPps, HevcPicture);
        var second = Avcc([0x02, 0x01, 0x80]);
        var file = HevcFile(HevcEntry(Video(E(0x55B0, U(0x55B9, 1), U(0x55BB, 2)))),
            Block(payload: first), Block(track: 0x82), Block(payload: second));
        using var input = new MemoryStream(file);
        input.Position = 4;
        var proof = MatroskaUnspecifiedColourInspector.InspectHevc(input);
        Assert.Equal(4, input.Position);
        Assert.Equal("V_MPEGH/ISO/HEVC", proof.CodecId);
        Assert.Equal(Hash(Hvcc), proof.CodecPrivateSha256);
        Assert.Equal(Hash(Vps), proof.VpsSha256);
        Assert.Equal(Hash(HevcSps), proof.SpsSha256);
        Assert.Equal(Hash(HevcPps), proof.PpsSha256);
        Assert.Equal("broadcast-limited", proof.RangeEvidence);
        Assert.Equal("matrix=absent;transfer=absent;primaries=code2", proof.ColourTripletEvidence);
        Assert.Equal(2, proof.VideoBlockCount);
        Assert.Equal(first.Length + second.Length, proof.VideoPayloadBytes);
        Assert.Equal(Aggregate(first, second), proof.VideoPayloadSha256);
        Assert.Equal(2, proof.NonConfigNals);
        Assert.Equal(Aggregate(HevcPicture, [0x02, 0x01, 0x80]), proof.NonConfigNalSha256);
        Assert.Equal(proof, InspectHevc(file));
        var bound = MatroskaUnspecifiedColourInspector.InspectHevcWithConfig(input);
        Assert.Equal(4, input.Position);
        Assert.Equal(proof, bound.Container);
        Assert.Equal(Vps, bound.BaselineVps);
        Assert.Equal(HevcSps, bound.BaselineSps);
        Assert.Equal(HevcPps, bound.BaselinePps);
        Refused(file); // HEVC cannot masquerade as AVC
        HevcRefused(Default()); // AVC cannot masquerade as a HEVC candidate
        var reversed = InspectHevc(HevcFile(HevcEntry(), Block(payload: second), Block(payload: first)));
        Assert.NotEqual(proof.VideoPayloadSha256, reversed.VideoPayloadSha256);
        Assert.NotEqual(proof.NonConfigNalSha256, reversed.NonConfigNalSha256);
        var mutated = InspectHevc(HevcFile(HevcEntry(), Block(payload: first), Block(payload: Avcc([0x02, 0x01, 0x81]))));
        Assert.NotEqual(proof.NonConfigNalSha256, mutated.NonConfigNalSha256);
    }

    [Fact]
    public void HevcDirectSeiCountsPictureTimingAndRetainsKnownNonTimingPayloads()
    {
        byte[] timing = [0x4e, 1, 1, 3, 0, 0, 3, 0, 0x80]; // escaped three-byte timing RBSP
        byte[] secondTimingAndFiller = [0x4e, 1, 1, 3, 0xa0, 0x10, 0x90, 3, 2, 0xff, 0xff, 0x80];
        byte[] recovery = [0x4e, 1, 6, 1, 0x80, 0x80];
        byte[] suffixHash = [0x50, 1, 132, 7, 1, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x80];
        byte[] suffixFiller = [0x50, 1, 3, 1, 0xff, 0x80];
        var proof = InspectHevc(HevcFile(HevcEntry(), Block(payload: Avcc(timing, recovery, HevcPicture, suffixHash)),
            Block(payload: Avcc(secondTimingAndFiller, HevcPicture, suffixFiller))));
        Assert.Equal(5, proof.SeiNals);
        Assert.Equal(2, proof.PictureTimingSeiPayloads);
        Assert.Equal(7, proof.NonConfigNals);
        Assert.Equal(Aggregate(timing, recovery, HevcPicture, suffixHash, secondTimingAndFiller, HevcPicture, suffixFiller),
            proof.NonConfigNalSha256);
        var noTiming = InspectHevc(HevcFile(HevcEntry(), Block(payload: Avcc(recovery, HevcPicture, suffixHash))));
        Assert.Equal(2, noTiming.SeiNals);
        Assert.Equal(0, noTiming.PictureTimingSeiPayloads);
        Assert.Equal(0, InspectHevc(HevcFile()).SeiNals);
    }

    [Fact]
    public void HevcDirectSeiRejectsOpaqueHdrMalformedOrUnsupportedPayloads()
    {
        foreach (var nal in new byte[][] {
            [0x50, 1, 1, 3, 0x11, 0x22, 0x33, 0x80], // suffix timing
            [0x4e, 1, 1, 0, 0x80], // empty timing
            [0x4e, 1, 1, 4, 0x11, 0x22, 0x33, 0x80], // size exceeds payload
            [0x4e, 1, 1, 3, 0x11, 0x22, 0x33, 0x00], // invalid trailing bits
            [0x4e, 1, 1, 3, 0, 0, 0x03, 0x04, 0x80], // invalid emulation prevention
            [0x4e, 1, 1, 3, 0, 0, 0, 0x80], // unescaped reserved sequence
            [0x4e, 1, 0xff, 0x80], // truncated extended header
            [0x4e, 1, 3, 1, 0x00, 0x80], // invalid filler
            [0x50, 1, 6, 1, 0x80, 0x80], // suffix recovery point
            [0x4e, 1, 132, 7, 1, 1, 2, 3, 4, 5, 6, 0x80], // prefix decoded hash
            [0x50, 1, 132, 2, 1, 1, 0x80], // invalid decoded hash size
            [0x4e, 1, 0, 1, 0x80, 0x80], // unsupported buffering period
            [0x4e, 1, 4, 1, 0x80, 0x80], // registered user-data
            [0x4e, 1, 5, 1, 0x80, 0x80], // unregistered user-data
            [0x4e, 1, 137, 1, 0x80, 0x80], // mastering display
            [0x4e, 1, 144, 1, 0x80, 0x80], // content light
            [0x4e, 1, 1, 17, .. Enumerable.Repeat((byte)0x11,17), 0x80]
        })
            HevcRefused(HevcFile(HevcEntry(), Block(payload: Avcc(nal, HevcPicture))));
    }

    [Fact]
    public void HevcOnlyRecordsExactLeftChromaPairAndRefusesConflict()
    {
        Assert.Equal("absent", InspectHevc(HevcFile()).ChromaSitingEvidence);
        var left = E(0x55B0, U(0x55B7, 1), U(0x55B8, 2));
        Assert.Equal("explicit-left", InspectHevc(HevcFile(HevcEntry(Video(left)))).ChromaSitingEvidence);
        var unspecified = E(0x55B0, U(0x55B7, 0), U(0x55B8, 0));
        Assert.Equal("explicit-unspecified", InspectHevc(HevcFile(HevcEntry(Video(unspecified)))).ChromaSitingEvidence);
        Refused(Default(Entry(Video(left)))); // AVC source policy unchanged
        foreach (var fields in new byte[][] {
            E(0x55B0, U(0x55B7, 1)), E(0x55B0, U(0x55B8, 2)),
            E(0x55B0, U(0x55B7, 0)), E(0x55B0, U(0x55B7, 0), U(0x55B8, 2)),
            E(0x55B0, U(0x55B7, 2), U(0x55B8, 2)), E(0x55B0, U(0x55B7, 1), U(0x55B8, 1)),
            E(0x55B0, U(0x55B7, 3), U(0x55B8, 2)),
            E(0x55B0, U(0x55B7, 1), U(0x55B7, 1), U(0x55B8, 2))
        }) HevcRefused(HevcFile(HevcEntry(Video(fields))));
    }

    [Fact]
    public void HevcRejectsMalformedConfigArraysAndConflictingProfile()
    {
        foreach (var config in new[]
        {
            Hvcc[..^1], Join(Hvcc, [0]), Hvcc[..22],
            Hvcc.Select((b, i) => i == 1 ? (byte)2 : b).ToArray(), // Main10
            Hvcc.Select((b, i) => i == 17 ? (byte)0xfa : b).ToArray(), // depth10
            Hvcc.Select((b, i) => i == 16 ? (byte)0xfe : b).ToArray(), // 4:2:2
            Hvcc.Select((b, i) => i == 13 ? (byte)0x00 : b).ToArray(), // reserved
            Hvcc.Select((b, i) => i == 6 ? (byte)0xd0 : b).ToArray(), // interlaced
            Hvcc.Select((b, i) => i == 21 ? (byte)0x17 : b).ToArray(), // two temporal layers
            Hvcc.Select((b, i) => i == 21 ? (byte)0x0e : b).ToArray(), // reserved length width
            Hvcc.Select((b, i) => i == 21 ? (byte)0x0b : b).ToArray(), // temporal-id nesting absent
            Hvcc.Select((b, i) => i == 21 ? (byte)0xcf : b).ToArray(), // reserved constantFrameRate
            Hvcc.Select((b, i) => i == 23 ? (byte)0x60 : b).ToArray(), // reserved array bit
            Hvcc.Select((b, i) => i == 23 ? (byte)39 : b).ToArray(), // SEI array
            Hvcc.Select((b, i) => i == 25 ? (byte)2 : b).ToArray(), // duplicate VPS count
            Hvcc.Select((b, i) => i == 28 ? (byte)0x42 : b).ToArray(), // array type mismatch
            Hvcc.Select((b, i) => i == 29 ? (byte)2 : b).ToArray(), // temporal sublayer
            Hvcc.Select((b, i) => i == 31 ? (byte)32 : b).ToArray(), // duplicate array type
        }) HevcRefused(HevcFile(HevcEntry(config: config)));
    }

    [Fact]
    public void HevcRejectsUnknownNalAndInBandConfigChangesAndMalformedLengths()
    {
        foreach (var raw in new byte[][] {
            [0, 0], [0, 0, 0, 0], [0, 0, 0, 4, 0x26, 1, 0x80], Avcc([0x26, 1]),
            Avcc([0x7e, 1, 0x80]), Avcc([0x94, 1, 0x80]), Avcc([0x26, 2, 0x80]),
            Avcc([0x27, 1, 0x80]), Avcc([0x26, 9, 0x80]), Avcc([0x40, 1, 0x81], HevcPicture),
            Avcc([0x42, 1, 0x81], HevcPicture), Avcc([0x44, 1, 0x81], HevcPicture),
            Avcc(Vps, HevcSps, HevcPps)
        }) HevcRefused(HevcFile(HevcEntry(), Block(payload: raw)));
    }

    [Fact]
    public void HevcRejectsConflictingContainerMetadataAndOpaqueBlocks()
    {
        foreach (var field in new[] { U(0x55B9, 2), U(0x55BB, 9), U(0x55BA, 16), U(0x55BA, 18),
            U(0x55B1, 1), U(0x55B2, 10), U(0x55BC, 100), E(0x55D0), E(0x55BE) })
            HevcRefused(HevcFile(HevcEntry(Video(E(0x55B0, field)))));
        HevcRefused(HevcFile(HevcEntry(null, null, E(0x41E4))));
        HevcRefused(HevcFile(HevcEntry(null, null, E(0x6D80))));
        HevcRefused(HevcFile(HevcEntry(), Block(0x82, payload: Avcc(HevcPicture))));
        var plainBlock = E(0xA1, [0x81, 0, 0, 0], Avcc(HevcPicture));
        HevcRefused(HevcFile(HevcEntry(), E(0xA0, plainBlock, E(0x75A1))));
        HevcRefused(HevcFile(HevcEntry(), E(0xA0, plainBlock, E(0xA4, [1]))));
        Assert.Equal(1, InspectHevc(HevcFile(HevcEntry(), E(0xA0, plainBlock))).VideoBlockCount);
    }

    // Invented valid baseline PPS and two variants: only weighted_pred_flag
    // and/or legal pic_init_qp_minus26 vary. SPS framing is invented here;
    // the independent full Annex-B scanner checks actual SPS syntax.
    private static readonly byte[] ReviewedBaseline = [0x68, 0xee, 0x3c, 0x80];
    private static readonly byte[] ReviewedWeighted = [0x68, 0xef, 0x06, 0xf2];
    private static readonly byte[] ReviewedQp = [0x68, 0xee, 0x0d, 0xc8];
    private static readonly byte[] UnreviewedCabac = [0x68, 0xce, 0x3c, 0x80];
    private static readonly byte[] ReviewedSlice = [0x65, 0xb8, 0x41, 0x80];
    private static readonly byte[] ContinuationSlice = [0x65, 0x1a, 0xe1, 0x06];
    private static readonly byte[] WrongPpsSlice = [0x65, 0xb4, 0x10, 0x60];
    private static byte[] ReviewedEntry(byte[]? baseline = null)
    {
        var pps = baseline ?? ReviewedBaseline;
        return Entry(config: Join([1, 0x64, 0, 0x28, 0xff, 0xe1, 0, 5], Sps,
            [1, (byte)(pps.Length >> 8), (byte)pps.Length], pps, [0xfd, 0xf8, 0xf8, 0]));
    }
    private static byte[] ReviewedFile(params byte[][] blocks) => File(Info(), Tracks(ReviewedEntry()), Cluster(blocks));
    private static (MatroskaColourProof Container, AvcReviewedPpsEvidence PpsEvidence, byte[] BaselineSps, byte[] BaselinePps)
        InspectReviewed(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return MatroskaUnspecifiedColourInspector.InspectReviewedPps(stream);
    }

    [Fact]
    public void ReviewedPpsV2TracksTransitionsAndActiveSequenceWhileV1IsStrict()
    {
        var first = Block(payload: Avcc(ReviewedBaseline, ReviewedSlice));
        var second = Block(payload: Avcc(ReviewedWeighted, ReviewedWeighted, ReviewedSlice));
        var third = Block(payload: Avcc(ReviewedQp, ReviewedSlice));
        var file = ReviewedFile(first, second, third);
        var proof = InspectReviewed(file);
        Assert.Equal(Sps, proof.BaselineSps);
        Assert.Equal(ReviewedBaseline, proof.BaselinePps);
        Assert.Equal(Hash(ReviewedBaseline), proof.Container.PpsSha256);
        Assert.Equal(Hash(ReviewedBaseline), proof.PpsEvidence.BaselinePpsSha256);
        Assert.Equal(3, proof.PpsEvidence.VariantCount);
        Assert.Equal(2, proof.PpsEvidence.Transitions);
        Assert.Equal(3, proof.PpsEvidence.VclNals);
        Assert.Equal(3, proof.Container.VideoBlockCount);
        Assert.Equal(Aggregate(ReviewedSlice, ReviewedSlice, ReviewedSlice), proof.Container.NonConfigNalSha256);
        var reordered = InspectReviewed(ReviewedFile(first, third, second));
        Assert.Equal(proof.PpsEvidence.VariantSetSha256, reordered.PpsEvidence.VariantSetSha256);
        Assert.NotEqual(proof.PpsEvidence.TransitionSha256, reordered.PpsEvidence.TransitionSha256);
        Assert.NotEqual(proof.PpsEvidence.ActivePpsSequenceSha256, reordered.PpsEvidence.ActivePpsSequenceSha256);
        Assert.NotEqual(proof.Container.VideoPayloadSha256, reordered.Container.VideoPayloadSha256);
        Refused(file);
        Assert.Equal(1, Inspect(ReviewedFile(first)).VideoBlockCount);
        // In-band redundant retransmission must not make a new transition.
        var withoutRepeat = InspectReviewed(ReviewedFile(first, Block(payload: Avcc(ReviewedWeighted, ReviewedSlice)), third));
        Assert.Equal(proof.PpsEvidence, withoutRepeat.PpsEvidence);
        Assert.NotEqual(proof.Container.VideoPayloadSha256, withoutRepeat.Container.VideoPayloadSha256);
    }

    [Fact]
    public void ReviewedPpsV2RejectsUnreviewedSyntaxAndPictureState()
    {
        foreach (var payload in new[]
        {
            Avcc(UnreviewedCabac, ReviewedSlice), Avcc([0x68, 0], ReviewedSlice),
            Avcc(Pps, ReviewedSlice), Avcc(WrongPpsSlice),
            Avcc([0x67, 0x64, 0, 0x28, 0x81], ReviewedSlice),
            Avcc(ReviewedSlice, ReviewedWeighted, ContinuationSlice),
            Avcc(ReviewedSlice, ReviewedWeighted, ReviewedBaseline, ContinuationSlice),
        })
            Assert.ThrowsAny<IOException>(() => InspectReviewed(ReviewedFile(Block(payload: payload))));
        Assert.ThrowsAny<IOException>(() => InspectReviewed(File(Info(), Tracks(ReviewedEntry([0x68, 0])), Cluster(Block(payload: Avcc(ReviewedSlice))))));
    }

    [Fact]
    public void AbsentColourIsNotInventedAndConfigurationNalHashesAreBound()
    {
        var bytes = Default();
        using var input = new MemoryStream(bytes);
        input.Position = 5;
        var proof = MatroskaUnspecifiedColourInspector.Inspect(input);
        Assert.Equal(5, input.Position);
        Assert.Equal(1, proof.TrackNumber);
        Assert.Equal(9UL, proof.TrackUid);
        Assert.Equal(2, proof.TrackCount);
        Assert.Equal(1, proof.VideoBlockCount);
        Assert.Equal(7, proof.VideoPayloadBytes);
        Assert.Equal(Aggregate(Avcc(InventedNal)), proof.VideoPayloadSha256);
        Assert.Equal(1, proof.NonConfigNals);
        Assert.Equal(Aggregate(InventedNal), proof.NonConfigNalSha256);
        Assert.Equal(1920, proof.Width);
        Assert.Equal(1080, proof.Height);
        Assert.Equal("absent", proof.RangeEvidence);
        Assert.Equal("matrix=absent;transfer=absent;primaries=absent", proof.ColourTripletEvidence);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(AvcC)), proof.CodecPrivateSha256);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Sps)), proof.SpsSha256);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Pps)), proof.PpsSha256);
        Assert.Equal(4, proof.NaluLengthBytes);
        Assert.Equal(bytes.Length, proof.SegmentEndOffset);
        Assert.Equal(proof, Inspect(bytes));
        Assert.Equal(bytes, input.ToArray());
    }

    [Fact]
    public void RawBlockAndNonConfigOrderedDigestsDetectPayloadChanges()
    {
        byte[] sei = [0x06, 0x80];
        var first = Avcc(Sps, Pps, sei, InventedNal);
        var second = Avcc(InventedNal);
        var proof = Inspect(File(Info(), Tracks(Entry()), Cluster(Block(payload: first), Block(payload: second))));
        Assert.Equal(first.Length + second.Length, proof.VideoPayloadBytes);
        Assert.Equal(Aggregate(first, second), proof.VideoPayloadSha256);
        Assert.Equal(3, proof.NonConfigNals);
        Assert.Equal(Aggregate(sei, InventedNal, InventedNal), proof.NonConfigNalSha256);
        var reordered = Inspect(File(Info(), Tracks(Entry()), Cluster(Block(payload: second), Block(payload: first))));
        Assert.NotEqual(proof.VideoPayloadSha256, reordered.VideoPayloadSha256);
        Assert.NotEqual(proof.NonConfigNalSha256, reordered.NonConfigNalSha256);
        var tampered = Inspect(File(Info(), Tracks(Entry()), Cluster(Block(payload: first), Block(payload: Avcc([0x65, 0x80, 0x02])))));
        Assert.NotEqual(proof.VideoPayloadSha256, tampered.VideoPayloadSha256);
        Assert.NotEqual(proof.NonConfigNalSha256, tampered.NonConfigNalSha256);
    }

    [Fact]
    public void InvalidAvccLengthUnknownNalAndMismatchedConfigurationRefuse()
    {
        foreach (var payload in new byte[][] {
            [0, 0], [0, 0, 0, 0], [0, 0, 0, 4, 0x65, 0x80], [1, 0, 0, 1, 0x65],
            Avcc([0x7f, 0x80]), Avcc([0xe5, 0x80]), Avcc([0x67, 0x64, 0x00, 0x28, 0x81]),
            Avcc([0x68, 0x81]), Avcc(Sps, Pps)
        })
            Refused(File(Info(), Tracks(Entry()), Cluster(Block(payload: payload))));
    }

    [Fact]
    public void ExplicitCode2LimitedAndAbsentTripletMembersRemainDistinct()
    {
        var proof = Inspect(Default(Entry(Video(E(0x55B0, U(0x55B1, 2), U(0x55BA, 2), U(0x55BB, 2), U(0x55B9, 1))))));
        Assert.Equal("broadcast-limited", proof.RangeEvidence);
        Assert.Equal("matrix=code2;transfer=code2;primaries=code2", proof.ColourTripletEvidence);
        var unspecified = Inspect(Default(Entry(Video(E(0x55B0, U(0x55BA, 2), U(0x55B9, 0))))));
        Assert.Equal("unspecified", unspecified.RangeEvidence);
        Assert.Equal("matrix=absent;transfer=code2;primaries=absent", unspecified.ColourTripletEvidence);
        Assert.NotEqual(proof.MetadataSha256, unspecified.MetadataSha256);
    }

    [Theory]
    [InlineData(0x55B1u, 1UL)] // BT.709 must not be manufactured
    [InlineData(0x55BBu, 9UL)] // BT.2020
    [InlineData(0x55BAu, 16UL)] // PQ
    [InlineData(0x55BAu, 18UL)] // HLG
    [InlineData(0x55BAu, 3UL)] // reserved
    [InlineData(0x55B9u, 2UL)] // full
    [InlineData(0x55B9u, 3UL)] // transfer-defined
    [InlineData(0x55BCu, 0UL)] // CLL metadata even if zero
    [InlineData(0x55BDu, 0UL)]
    [InlineData(0x55B2u, 10UL)]
    [InlineData(0x55B7u, 1UL)] // conflicting siting needs separate proof
    public void KnownReservedAndHdrColourFieldsRefuse(uint id, ulong value) =>
        Refused(Default(Entry(Video(E(0x55B0, U(id, value))))));

    [Fact]
    public void UnknownColourDuplicateColourAndConflictingTripletRefuse()
    {
        Refused(Default(Entry(Video(E(0x55B0, E(0x55D0))))));
        Refused(Default(Entry(Video(E(0x55B0, U(0x55BE, 0))))));
        Refused(Default(Entry(Video(E(0x55B0, U(0x55B1, 2), U(0x55B1, 2))))));
        Refused(Default(Entry(Video(E(0x55B0), E(0x55B0)))));
        Refused(Default(Entry(Video(E(0x7670)))));
    }

    [Fact]
    public void TracksAndOpaqueContainerMetadataRefuseBeforeAnyProof()
    {
        Refused(File(Info(), Tracks(Entry()), Cluster(Block()), Tracks(Entry())));
        Refused(File(Info(), Cluster(Block()), Tracks(Entry())));
        Refused(File(Info(), Tracks(Entry(), Audio(1)), Cluster(Block())));
        Refused(File(Info(), Tracks(Entry(), Entry()), Cluster(Block())));
        Refused(Default(Entry(null, null, E(0x41E4))));
        Refused(Default(Entry(null, null, U(0x55EE, 1))));
        Refused(Default(Entry(null, null, E(0x6D80)))); // ContentEncodings
        Refused(File(Info(), Tracks(Entry()), E(0x1941A469), Cluster(Block()))); // attachments
        Refused(File(Info(), Tracks(Entry()), Cluster(Block()), E(0x1254C367, E(0x7373, E(0x67C8, T(0x45A3, "HDR10Plus"))))));
    }

    [Fact]
    public void HiddenBlockAdditionsCodecStateAndLacingAreRefused()
    {
        var plainBlock = E(0xA1, [0x81, 0, 0, 0], Avcc(InventedNal));
        Refused(File(Info(), Tracks(Entry()), Cluster(E(0xA0, plainBlock, E(0x75A1))))); // BlockAdditions
        Refused(File(Info(), Tracks(Entry()), Cluster(E(0xA0, plainBlock, E(0xA4, [1]))))); // CodecState
        Refused(File(Info(), Tracks(Entry()), Cluster(Block(), E(0xAF, [1])))); // EncryptedBlock
        Refused(File(Info(), Tracks(Entry()), Cluster(Block(0x82)))); // Xiph laced AVC
        Refused(File(Info(), Tracks(Entry()), Cluster(Block(track: 0x82)))); // unknown track
        var proof = Inspect(File(Info(), Tracks(Entry()), Cluster(E(0xA0, plainBlock, U(0x9B, 1)))));
        Assert.Equal(1, proof.VideoBlockCount);
    }

    [Fact]
    public void MalformedSizesUnknownSizesAndUnexpectedTopLevelRefuse()
    {
        var valid = Default();
        Refused(valid[..^1]);
        Refused(Join(valid, [0]));
        Refused(Join(Header(), Id(0x18538067), [0xFF], Info(), Tracks(Entry()), Cluster(Block())));
        Refused(File(Info(), Tracks(Entry()), Join(Id(0x1F43B675), [0xFF], Block())));
        Refused(File(Info(), Tracks(Entry()), E(0x11ABCDEF), Cluster(Block())));
        Refused(File(Info(), Tracks(Entry()), E(0x1F43B675, [0xA3, 0x88, 1])));
    }

    [Fact]
    public void StrictConfigurationRejectsMalformedMultipleOrTrailingNalData()
    {
        foreach (var invalid in new[]
        {
            AvcC[..^1], Join(AvcC, [0]), AvcC[..8],
            AvcC.Select((v,i) => i == 5 ? (byte)0xE2 : v).ToArray(), // multiple SPS
            AvcC.Select((v,i) => i == 13 ? (byte)2 : v).ToArray(), // multiple PPS
            AvcC.Select((v,i) => i == 8 ? (byte)0x68 : v).ToArray(), // bad SPS type
            AvcC.Select((v,i) => i == 4 ? (byte)0xFE : v).ToArray(), // reserved 3-byte lengths
            AvcC.Select((v,i) => i == AvcC.Length - 2 ? (byte)0xF9 : v).ToArray() // higher bit depth
        })
            Refused(Default(Entry(config: invalid)));
        Refused(Default(Entry(config: new byte[1024 * 1024 + 1])));
    }

    [Fact]
    public void SeekReferencesMustLandOnVerifiedTopLevelBoundaries()
    {
        var info = Info();
        var tracks = Tracks(Entry());
        var placeholder = E(0x114D9B74, E(0x4DBB, E(0x53AB, Id(0x1654AE6B)), U(0x53AC, 0)));
        var tracksOffset = (ulong)(placeholder.Length + info.Length);
        var seek = E(0x114D9B74, E(0x4DBB, E(0x53AB, Id(0x1654AE6B)), U(0x53AC, tracksOffset)));
        Assert.Equal(placeholder.Length, seek.Length);
        Assert.Equal(1, Inspect(File(seek, info, tracks, Cluster(Block()))).VideoBlockCount);
        var wrong = E(0x114D9B74, E(0x4DBB, E(0x53AB, Id(0x1654AE6B)), U(0x53AC, tracksOffset + 1)));
        Refused(File(wrong, info, tracks, Cluster(Block())));
    }

    [Fact]
    public void CancellationDoesNotReturnPartialEvidenceAndRestoresPosition()
    {
        using var input = new MemoryStream(Default());
        input.Position = 3;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => MatroskaUnspecifiedColourInspector.Inspect(input, cancellation.Token));
        Assert.Equal(3, input.Position);
    }
}
