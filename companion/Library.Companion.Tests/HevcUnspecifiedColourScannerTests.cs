using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Library.Companion.Tests;

// Invented structural fixtures only; slice prefixes are not valid complete coded pictures.
public sealed class HevcUnspecifiedColourScannerTests
{
    private sealed class Bits
    {
        private readonly List<bool> bits = [];
        internal void U(uint value, int count) { for (int i = count - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0); }
        internal void F(bool flag = false) => U(flag ? 1U : 0U, 1);
        internal void Ue(uint value) { uint code = value + 1; int size = 0; for (uint n = code; n > 0; n >>= 1) size++; U(0, size - 1); U(code, size); }
        internal byte[] Finish()
        {
            F(true); while (bits.Count % 8 != 0) F();
            byte[] data = new byte[bits.Count / 8];
            for (int i = 0; i < bits.Count; i++) if (bits[i]) data[i / 8] |= (byte)(1 << (7 - i % 8));
            return data;
        }
    }
    private static byte[] Nal(int type, byte[] rbsp, byte second = 1)
    {
        List<byte> raw = [(byte)(type << 1), second]; int zeros = 0;
        foreach (byte b in rbsp)
        {
            if (zeros >= 2 && b <= 3) { raw.Add(3); zeros = 0; }
            raw.Add(b); zeros = b == 0 ? zeros + 1 : 0;
        }
        return [.. raw];
    }
    private static void Profile(Bits b, bool progressive = true)
    {
        b.U(0, 2); b.F(); b.U(1, 5); b.U(0x60000000U, 32);
        b.F(progressive); b.F(!progressive); b.F(); b.F(true);
        b.U(0, 32); b.U(0, 11); b.F(); b.U(120, 8);
    }
    private static void Ordering(Bits b) { b.F(true); b.Ue(4); b.Ue(2); b.Ue(5); }
    private static byte[] Vps(int id = 0)
    {
        var b = new Bits(); b.U((uint)id, 4); b.F(true); b.F(true); b.U(0, 6); b.U(0, 3); b.F(true); b.U(65535, 16);
        Profile(b); Ordering(b); b.U(0, 6); b.Ue(0); b.F(); b.F(); return Nal(32, b.Finish());
    }
    private static byte[] Sps(bool vui = true, bool signal = true, bool full = false, int[]? colour = null,
        bool progressive = true, bool field = false, uint bitDepth = 0, uint chroma = 1, uint id = 0, int vps = 0, uint[]? chromaLoc = null)
    {
        var b = new Bits(); b.U((uint)vps, 4); b.U(0, 3); b.F(true); Profile(b, progressive); b.Ue(id); b.Ue(chroma);
        b.Ue(1920); b.Ue(1080); b.F(); b.Ue(bitDepth); b.Ue(bitDepth); b.Ue(4);
        Ordering(b); b.Ue(0); b.Ue(3); b.Ue(0); b.Ue(3); b.Ue(0); b.Ue(0);
        b.F(); b.F(); b.F(true); b.F(); b.Ue(0); b.F(); b.F(true); b.F(true);
        b.F(vui);
        if (vui)
        {
            b.F(false); b.F(false); b.F(signal);
            if (signal)
            {
                b.U(5, 3); b.F(full); b.F(colour != null);
                if (colour != null) foreach (int c in colour) b.U((uint)c, 8);
            }
            b.F(chromaLoc != null); if (chromaLoc != null) foreach (uint location in chromaLoc) b.Ue(location);
            b.F(); b.F(field); b.F(); b.F(); b.F(); b.F();
        }
        b.F(); return Nal(33, b.Finish());
    }
    private static byte[] Pps(uint id = 0, uint sps = 0)
    {
        var b = new Bits(); b.Ue(id); b.Ue(sps); b.F(); b.F(); b.U(0, 3); b.F(true); b.F();
        b.Ue(0); b.Ue(0); b.Ue(0); b.F(); b.F(); b.F(true); b.Ue(1);
        b.Ue(0); b.Ue(0); b.F(); b.F(true); b.F(); b.F(); b.F();
        b.F(true); b.F(true); b.F(); b.F(); b.F(); b.Ue(0); b.F(); b.F(); return Nal(34, b.Finish());
    }
    private static byte[] Slice(int type = 20, bool first = true, uint pps = 0, byte content = 0)
    {
        var b = new Bits(); b.F(first); if (type >= 16 && type <= 21) b.F(); b.Ue(pps); b.Ue(type >= 16 ? 2U : 0U); b.U(content, 8);
        return Nal(type, b.Finish());
    }
    private static byte[] Annex(params byte[][] nals)
    {
        List<byte> result = []; int i = 0;
        foreach (var n in nals) { result.AddRange(i++ % 2 == 0 ? new byte[] {0,0,0,1} : new byte[] {0,0,1}); result.AddRange(n); }
        result.AddRange(new byte[] {0,0}); return [.. result];
    }
    private static HevcBitstreamProof Scan(byte[] data, int chunk = 5)
    {
        using var scanner = new HevcUnspecifiedColourScanner(data.Length);
        for (int i = 0; i < data.Length; i += chunk) scanner.Write(data.AsSpan(i, Math.Min(chunk, data.Length - i)));
        return scanner.Complete();
    }
    [Theory]
    [InlineData(false, false, false, "inferred-limited", "omitted-unspecified")]
    [InlineData(true, false, false, "inferred-limited", "omitted-unspecified")]
    [InlineData(true, true, false, "explicit-limited", "omitted-unspecified")]
    [InlineData(true, true, true, "explicit-limited", "explicit-unspecified")]
    public void ExactChunkedProof(bool vui, bool signal, bool explicitTriplet, string range, string colour)
    {
        byte[] v = Vps(), s = Sps(vui, signal, colour: explicitTriplet ? [2,2,2] : null), p = Pps();
        byte[] a = Slice(), z = Slice(1);
        byte[] stream = Annex(v,s,p,a,v,s,p,z);
        var actual = Scan(stream, 1);
        Assert.Equal(actual, Scan(stream, 13)); Assert.Equal(actual, Scan(stream, stream.Length));
        Assert.Equal(1920, actual.Width); Assert.Equal(1080, actual.Height);
        Assert.Equal(range, actual.RangeEvidence); Assert.Equal(colour, actual.ColourTripletEvidence);
        Assert.Equal("inferred-left", actual.ChromaSitingEvidence);
        Assert.Equal(2, actual.Pictures); Assert.Equal(2, actual.Vps); Assert.Equal(2, actual.Sps); Assert.Equal(2, actual.Pps);
        Assert.Equal(stream.Length, actual.Bytes); Assert.Equal(8, actual.Nals); Assert.Equal(2, actual.NonConfigNals);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(stream)), actual.AnnexBSha256);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(v)), actual.VpsSha256);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(s)), actual.SpsSha256);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(p)), actual.PpsSha256);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(v.Concat(s).Concat(p).ToArray())), actual.ParameterSetSha256);
        string canonical = string.Concat(new[] {a,z}.Select(n => n.Length.ToString(CultureInfo.InvariantCulture) + "|" + Convert.ToHexStringLower(SHA256.HashData(n)) + "\n"));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(canonical))), actual.NonConfigNalSha256);
        Assert.Equal(actual.NonConfigNalSha256, Scan(Annex(v,s,p,a,z)).NonConfigNalSha256);
        Assert.NotEqual(actual.NonConfigNalSha256, Scan(Annex(v,s,p,a,Slice(1, content: 1))).NonConfigNalSha256);
    }
    [Fact]
    public void ChromaLocationMustBeNormativeOrExplicitLeft()
    {
        Assert.Equal("explicit-left", Scan(Annex(Vps(),Sps(chromaLoc:[0,0]),Pps(),Slice())).ChromaSitingEvidence);
        foreach (var location in new uint[][] { [1,1], [0,1], [1,0], [2,2], [5,5], [6,6] })
            Assert.Throws<IOException>(() => Scan(Annex(Vps(),Sps(chromaLoc:location),Pps(),Slice())));
    }
    [Fact]
    public void RejectsEveryConflictingColourAndUnsupportedFormat()
    {
        foreach (byte[] s in new[]
        {
            Sps(full: true), Sps(colour: [1,2,2]), Sps(colour: [2,16,2]), Sps(colour: [2,2,9]),
            Sps(progressive: false), Sps(field: true), Sps(bitDepth: 2), Sps(chroma: 2), Sps(vps: 1)
        }) Assert.Throws<IOException>(() => Scan(Annex(Vps(),s,Pps(),Slice())));
    }
    [Fact]
    public void RejectsUnknownNalHeaderConfigAndPictureTransitions()
    {
        byte[] v = Vps(), s = Sps(), p = Pps(), a = Slice();
        foreach (byte[][] data in new[]
        {
            new[] {v,s,p,a,Nal(62,[0x80])}, new[] {v,s,p,a,Nal(63,[0x80])}, new[] {v,s,p,a,Slice(2)}, new[] {v,s,p,a,Slice(5)},
            new[] {v,s,p,a,Nal(2,[0x80],9)}, new[] {v,s,p,a,Nal(2,[0x80],0)},
            new[] {v,s,p,a,Nal(2,[0x80],2)}, new[] {v,s,p,a,new byte[] {0x80,1,0x80}},
            new[] {v,s,p,a,Vps(1)}, new[] {v,s,p,a,Sps(id:1)}, new[] {v,s,p,a,Pps(id:1)},
            new[] {v,s,Pps(sps:1),a}, new[] {v,s,p,Slice(1)}, new[] {v,s,p,Slice(21)},
            new[] {v,s,p,a,Slice(1,first:false)}, new[] {v,s,p,Slice(pps:1)}, new[] {s,p,a},
            new[] {v,s,p}, new[] {v,s,p,a,new byte[] {0x4e}}
        }) Assert.Throws<IOException>(() => Scan(Annex(data)));
    }
    [Fact]
    public void RejectsHdrOpaqueAndMalformedSeiButPermitsExactFiller()
    {
        byte[] v = Vps(), s = Sps(), p = Pps(), a = Slice();
        // T.35 / user_data_unregistered / mastering display / content light / alternative transfer / arbitrary reserved type.
        foreach (byte type in new byte[] {4,5,137,144,147,254})
            Assert.Throws<IOException>(() => Scan(Annex(v,s,p,a,Nal(39,[type,1,0xaa,0x80]))));
        // HDR10+ registered ITU-T T.35 identifying prefix (synthetic payload, not a valid complete HDR message).
        Assert.Throws<IOException>(() => Scan(Annex(v,s,p,a,Nal(39,[4,7,0xb5,0x00,0x3c,0x00,0x01,0x04,0x01,0x80]))));
        Assert.Throws<IOException>(() => Scan(Annex(v,s,p,a,Nal(40,[4,7,0xb5,0x00,0x3c,0x00,0x01,0x04,0x01,0x80]))));
        Assert.Throws<IOException>(() => Scan(Annex(v,s,p,a,Nal(39,[3,2,0xff,0x80]))));
        Assert.Throws<IOException>(() => Scan(Annex(v,s,p,a,Nal(39,[3,1,0xee,0x80]))));
        var result = Scan(Annex(v,s,p,Nal(39,[3,2,0xff,0xff,0x80]),a));
        Assert.Equal(1,result.Sei); Assert.Equal(2,result.NonConfigNals);
    }
    [Fact]
    public void RefusesBudgetOverflowAndIncompleteStream()
    {
        byte[] data = Annex(Vps(),Sps(),Pps(),Slice());
        using var limited = new HevcUnspecifiedColourScanner(data.Length - 1);
        Assert.Throws<IOException>(() => limited.Write(data));
        Assert.Throws<InvalidOperationException>(() => limited.Complete());
        using var oversize = new HevcUnspecifiedColourScanner(20 * 1024 * 1024);
        oversize.Write(new byte[] {0,0,1,0x26,1});
        byte[] block = Enumerable.Repeat((byte)0xff, 1024 * 1024).ToArray();
        for(int i=0;i<15;i++) oversize.Write(block);
        Assert.Throws<IOException>(() => oversize.Write(block));
        Assert.Throws<IOException>(() => Scan(new byte[] { 0,0,1 }));
    }
}
