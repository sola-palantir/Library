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
