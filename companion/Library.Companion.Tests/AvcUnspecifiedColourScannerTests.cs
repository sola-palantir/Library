using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using Xunit;

namespace Library.Companion.Tests;

// Invented structural fixtures: VCL prefixes exercise only the proof parser.
// A separate whole-title decode is always required for real media.
public sealed class AvcUnspecifiedColourScannerTests
{
    private sealed class Bits
    {
        private readonly List<bool> bits = [];
        internal void U(uint value, int count) { for (int i = count - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0); }
        internal void F(bool flag = false) => U(flag ? 1U : 0U, 1);
        internal void Ue(uint value) { uint code = value + 1; int size = 0; for (uint n = code; n > 0; n >>= 1) size++; U(0, size - 1); U(code, size); }
        internal void Se(int value) => Ue((uint)(value > 0 ? value * 2 - 1 : -value * 2));
        internal byte[] Finish()
        {
            F(true); while (bits.Count % 8 != 0) F();
            byte[] data = new byte[bits.Count / 8];
            for (int i = 0; i < bits.Count; i++) if (bits[i]) data[i / 8] |= (byte)(1 << (7 - i % 8));
            return data;
        }
    }
    private static byte[] Nal(byte header, byte[] rbsp)
    {
        List<byte> raw = [header]; int zeros = 0;
        foreach (byte b in rbsp)
        {
            if (zeros >= 2 && b <= 3) { raw.Add(3); zeros = 0; }
            raw.Add(b); zeros = b == 0 ? zeros + 1 : 0;
        }
        return [.. raw];
    }
    private static byte[] Sps(bool vui = false, bool signal = false, bool full = false, int? colour = null, bool progressive = true)
    {
        var b = new Bits(); b.U(100, 8); b.U(0, 8); b.U(41, 8); b.Ue(0); // High profile, SPS id 0
        b.Ue(1); b.Ue(0); b.Ue(0); b.F(); b.F(); // 4:2:0, eight bit, no transform bypass/scaling list
        b.Ue(0); b.Ue(0); b.Ue(0); // 4-bit frame_num and 4-bit POC
        b.Ue(4); b.F(); b.Ue(119); b.Ue(67); b.F(progressive);
        if (!progressive) b.F();
        b.F(true); b.F(true); b.Ue(0); b.Ue(0); b.Ue(0); b.Ue(4); // crop 1088 to 1080
        b.F(vui);
        if (vui)
        {
            b.F(); b.F(); b.F(signal);
            if (signal)
            {
                b.U(5, 3); b.F(full); b.F(colour.HasValue);
                if (colour.HasValue) { b.U((uint)colour.Value, 8); b.U((uint)colour.Value, 8); b.U((uint)colour.Value, 8); }
            }
            b.F(); b.F(); b.F(); b.F(); b.F(); b.F(); // chroma loc, timing, NAL HRD, VCL HRD, pic struct, restriction
        }
        return Nal(0x67, b.Finish());
    }
    private static byte[] Pps(uint id = 0, uint spsId = 0, uint groups = 0, bool cabac = false)
    {
        var b = new Bits(); b.Ue(id); b.Ue(spsId); b.F(cabac); b.F(); b.Ue(groups); b.Ue(0); b.Ue(0); b.F(); b.U(0, 2);
        b.Se(0); b.Se(0); b.Se(0); b.F(true); b.F(); b.F(); return Nal(0x68, b.Finish());
    }
    private static byte[] Slice(bool idr = true, uint frame = 0, uint firstMb = 0, uint pps = 0)
    {
        var b = new Bits(); b.Ue(firstMb); b.Ue(idr ? 2U : 0U); b.Ue(pps); b.U(frame, 4);
        if (idr) b.Ue(0); b.U(frame * 2, 4); b.F(); b.F(true); // invented residual prefix, not decoder-qualified
        return Nal(idr ? (byte)0x65 : (byte)0x41, b.Finish());
    }
    private static byte[] Annex(params byte[][] nals)
    {
        List<byte> bytes = []; int i = 0;
        foreach (byte[] nal in nals) { bytes.AddRange(i++ % 2 == 0 ? new byte[] { 0, 0, 0, 1 } : new byte[] { 0, 0, 1 }); bytes.AddRange(nal); }
        bytes.AddRange(new byte[] { 0, 0 }); // legal Annex-B trailing zeros
        return [.. bytes];
    }
    private static AvcBitstreamProof Scan(byte[] data, int chunk = 3)
    {
        using var reader = new AvcUnspecifiedColourScanner(data.Length);
        for (int offset = 0; offset < data.Length; offset += chunk) reader.Write(data.AsSpan(offset, Math.Min(chunk, data.Length - offset)));
        return reader.Complete();
    }
    [Theory]
    [InlineData(false, false, null, "inferred-limited", "omitted-unspecified")]
    [InlineData(true, false, null, "inferred-limited", "omitted-unspecified")]
    [InlineData(true, true, null, "explicit-limited", "omitted-unspecified")]
    [InlineData(true, true, 2, "explicit-limited", "explicit-unspecified")]
    public void ExactChunkedEvidenceWithoutFabricatedColour(bool vui, bool signal, int? colour, string range, string triplet)
    {
        var sps = Sps(vui, signal, false, colour); var pps = Pps();
        var data = Annex(sps, pps, Slice(), Slice(true, 0, 12), sps, pps, Slice(false, 1));
        AvcBitstreamProof proof = Scan(data, 1);
        Assert.Equal(proof, Scan(data, 17)); Assert.Equal(proof, Scan(data, data.Length));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(data)), proof.AnnexBSha256);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(sps)), proof.SpsSha256);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(pps)), proof.PpsSha256);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(sps.Concat(pps).ToArray())), proof.ParameterSetSha256);
        Assert.Equal(data.Length, proof.Bytes); Assert.Equal(7, proof.Nals); Assert.Equal(2, proof.Sps); Assert.Equal(2, proof.Pps);
        Assert.Equal(2, proof.Pictures); Assert.Equal(1920, proof.Width); Assert.Equal(1080, proof.Height);
        Assert.Equal(3, proof.NonConfigNals);
        var nonConfig = new[] { Slice(), Slice(true, 0, 12), Slice(false, 1) };
        var canonical = string.Concat(nonConfig.Select(n => n.Length.ToString(CultureInfo.InvariantCulture) + "|" + Convert.ToHexStringLower(SHA256.HashData(n)) + "\n"));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(canonical))), proof.NonConfigNalSha256);
        Assert.Equal(proof.NonConfigNalSha256, Scan(Annex(sps, pps, Slice(), Slice(true, 0, 12), Slice(false, 1))).NonConfigNalSha256);
        Assert.NotEqual(proof.NonConfigNalSha256, Scan(Annex(sps, pps, Slice(), Slice(true, 0, 12), Slice(false, 2))).NonConfigNalSha256);
        Assert.Equal(range, proof.RangeEvidence); Assert.Equal(triplet, proof.ColourTripletEvidence);
    }
    [Theory]
    [InlineData(true, 2)] // full-range
    [InlineData(false, 1)] // BT.709 must never gain admission to unspecified proof
    [InlineData(false, 9)] // BT.2020
    [InlineData(false, 16)] // PQ
    [InlineData(false, 0)] // reserved
    public void RejectFullRangeKnownAndReservedTriplets(bool full, int colour)
    {
        Assert.Throws<IOException>(() => Scan(Annex(Sps(true, true, full, colour), Pps(), Slice())));
    }
    [Fact]
    public void RejectChangedSpsPpsAndUnqualifiedSlices()
    {
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Slice(), Sps(true, true, false, 2), Slice(false, 1))));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Slice(), Pps(1), Slice(false, 1, pps: 1))));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(spsId: 1), Slice())));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(groups: 1), Slice())));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Slice(pps: 1))));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Slice(false, 1))));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Slice(), Slice(true, 1, 12))));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(progressive: false), Pps(), Slice())));
    }
    private static byte[] Sei(int type, byte[] payload)
    {
        Assert.InRange(type, 0, 254); Assert.InRange(payload.Length, 0, 254);
        return Nal(0x06, [(byte)type, (byte)payload.Length, .. payload, 0x80]);
    }
    [Fact]
    public void KnownTextualX264SignatureAndFillerAreExplicitlyParsed()
    {
        byte[] uuid = [0xdc, 0x45, 0xe9, 0xbd, 0xe6, 0xd9, 0x48, 0xb7, 0x96, 0x2c, 0xd8, 0x20, 0xd9, 0x23, 0xee, 0xef];
        const string header = "x264 - core 100 r1000 abcdef0 - H.264/MPEG-4 AVC codec - Copyleft 2003-2020 - http://www.videolan.org/x264.html - options: ";
        const string options = "cabac=0 ref=1 threads=1 interlaced=0 rc=crf";
        var data = Annex(Sps(), Pps(), Sei(5, [.. uuid, .. Encoding.ASCII.GetBytes(header + options), 0]), Sei(3, [0xff]),
            [0x09, 0x10], Slice(), [0x0a], [0x0b]);
        Assert.Equal(2, Scan(data).Sei);
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Sei(5, [.. uuid, .. Encoding.ASCII.GetBytes("x264 - core 100 synthetic text"), 0]), Slice())));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Sei(5, [.. uuid, .. Encoding.ASCII.GetBytes(header + options + " unknown=opaque"), 0]), Slice())));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Sei(5, [.. uuid, .. Encoding.ASCII.GetBytes(header + options + " ref=2"), 0]), Slice())));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Sei(5, [.. uuid, .. Encoding.ASCII.GetBytes(header + options + " analyse=HDR10"), 0]), Slice())));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Sei(5, new byte[32]), Slice())));
    }
    [Theory]
    [InlineData(4)] // registered ITU-T T.35, potential HDR10+
    [InlineData(137)] // mastering display
    [InlineData(144)] // content light level
    [InlineData(147)] // alternative transfer characteristics
    [InlineData(200)] // unknown
    public void RejectEveryUnqualifiedSeiType(int type) => Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Slice(), Sei(type, [1]))));
    [Fact]
    public void RejectMalformedNalAndEvidenceBudgets()
    {
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Slice(), [0x06, 4, 20, 1, 0x80])));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Slice(), [0x06, 3, 1, 0xff, 0x81])));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Slice(), [0x7e, 0x80]))); // Dolby/proprietary NAL
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Slice(), [0x81, 0x80])));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), Slice(), [0x06, 0, 0, 3, 4])));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps(), [.. Slice(), 0, 0, 3]))); // terminal EPB is only qualified for CABAC VCL
        Assert.Equal(1, Scan(Annex(Sps(), Pps(cabac: true), [.. Slice(), 0, 0, 3])).Pictures);
        Assert.Throws<IOException>(() => Scan(Annex(Sps()[..^1], Pps(), Slice())));
        Assert.Throws<IOException>(() => Scan(Annex(Sps(), Pps())));
        Assert.Throws<IOException>(() => Scan([1, 2, 0, 0, 1, 0x67]));
        Assert.Throws<IOException>(() => Scan([0, 0, 1]));
        using var byteLimited = new AvcUnspecifiedColourScanner(12);
        Assert.Throws<IOException>(() => byteLimited.Write(new byte[13]));
        Assert.Throws<InvalidOperationException>(() => byteLimited.Complete());
        using var nalLimited = new AvcUnspecifiedColourScanner(20L * 1024 * 1024);
        nalLimited.Write(new byte[] { 0, 0, 1, 0x61 });
        Assert.Throws<IOException>(() => nalLimited.Write(Enumerable.Repeat((byte)0xff, 16 * 1024 * 1024).ToArray()));
    }
}
