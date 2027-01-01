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
    private static void Ordering(Bits b, uint buffering = 4) { b.F(true); b.Ue(buffering); b.Ue(2); b.Ue(5); }
    private static byte[] Vps(int id = 0)
    {
        var b = new Bits(); b.U((uint)id, 4); b.F(true); b.F(true); b.U(0, 6); b.U(0, 3); b.F(true); b.U(65535, 16);
        Profile(b); Ordering(b); b.U(0, 6); b.Ue(0); b.F(); b.F(); return Nal(32, b.Finish());
    }
    private static byte[] Sps(bool vui = true, bool signal = true, bool full = false, int[]? colour = null,
        bool progressive = true, bool field = false, uint bitDepth = 0, uint chroma = 1, uint id = 0, int vps = 0, uint[]? chromaLoc = null, bool hrd = false, bool nalHrd = true, bool vclHrd = false,
        bool subpic = false, uint cpbCountMinus1 = 0, int auBits = 16, int dpbBits = 6, bool frameFieldInfo = false,
        bool fixedGeneral = true, bool fixedWithin = true, bool lowDelay = false,
        uint spsRpsCount = 0, uint spsNeg = 5, uint spsPos = 0, uint spsDelta = 0, bool spsLastUsed = false,
        bool longTerm = false, bool temporalMvp = false, uint buffering = 5)
    {
        var b = new Bits(); b.U((uint)vps, 4); b.U(0, 3); b.F(true); Profile(b, progressive); b.Ue(id); b.Ue(chroma);
        b.Ue(1920); b.Ue(1080); b.F(); b.Ue(bitDepth); b.Ue(bitDepth); b.Ue(4);
        Ordering(b, spsRpsCount > 0 ? buffering : 4); b.Ue(0); b.Ue(3); b.Ue(0); b.Ue(3); b.Ue(0); b.Ue(0);
        b.F(); b.F(); b.F(true); b.F(); b.Ue(spsRpsCount);
        if (spsRpsCount > 0)
        {
            b.Ue(spsNeg); b.Ue(spsPos);
            for (uint i = 0; i < spsNeg; i++) { b.Ue(spsDelta); b.F(i != spsNeg - 1 || spsLastUsed); }
            for (uint i = 0; i < spsPos; i++) { b.Ue(0); b.F(true); }
        }
        b.F(longTerm); b.F(spsRpsCount == 0 || temporalMvp); b.F(true);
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
            b.F(); b.F(field); b.F(frameFieldInfo); b.F();
            b.F(hrd);
            if (hrd)
            {
                b.U(1,32); b.U(24,32); b.F(); b.F(true);
                b.F(nalHrd); b.F(vclHrd); b.F(subpic);
                b.U(0,4); b.U(0,4); b.U(23,5); b.U((uint)(auBits - 1),5); b.U((uint)(dpbBits - 1),5);
                b.F(fixedGeneral);
                if (!fixedGeneral) b.F(fixedWithin);
                if (fixedGeneral || fixedWithin) b.Ue(0);
                else b.F(lowDelay);
                if (fixedGeneral || fixedWithin || !lowDelay) b.Ue(cpbCountMinus1);
                for (int i = 0; i <= cpbCountMinus1; i++) { b.Ue(1000); b.Ue(1000); b.F(false); }
            }
            b.F(); // bitstream restriction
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
    private static byte[] Timing(uint au, uint dpb, int type = 39) =>
        Nal(type, [1,3,(byte)(au >> 8),(byte)au,(byte)((dpb << 2) | 2),0x80]);
    [Fact]
    public void DeclaredNalHrdTimingExactPrefixAndOnePerPicture()
    {
        byte[] v=Vps(), s=Sps(hrd:true), p=Pps();
        byte[] data=Annex(v,s,p,Timing(0,2),Slice(),Timing(1,5),Slice(1));
        var proof=Scan(data,1);
        Assert.Equal(proof,Scan(data,17));
        Assert.Equal(2,proof.Pictures); Assert.Equal(2,proof.Sei); Assert.Equal(2,proof.PictureTimingSeiPayloads);
        Assert.Equal(16,proof.PictureTimingAuCpbDelayBits); Assert.Equal(6,proof.PictureTimingDpbOutputDelayBits);
        Assert.Equal(4,proof.NonConfigNals);
        // Fixed rate not general; explicit fixed within; and low-delay inference branches.
        foreach (byte[] alternative in new[] { Sps(hrd:true,fixedGeneral:false), Sps(hrd:true,fixedGeneral:false,fixedWithin:false),
            Sps(hrd:true,fixedGeneral:false,fixedWithin:false,lowDelay:true) })
            Assert.Equal(1,Scan(Annex(v,alternative,p,Timing(0,2),Slice())).PictureTimingSeiPayloads);
        byte[] aligned = Nal(39,[1,2,1,2,0x80]);
        var byteAligned=Scan(Annex(v,Sps(hrd:true,auBits:8,dpbBits:8),p,aligned,Slice()));
        Assert.Equal(1,byteAligned.PictureTimingSeiPayloads);
        Assert.Equal(8,byteAligned.PictureTimingAuCpbDelayBits);
    }
    [Fact]
    public void PictureTimingMustBeDeclaredExactAndBoundToEachPicture()
    {
        byte[] v=Vps(), s=Sps(hrd:true), p=Pps(), a=Slice(), t=Timing(0,2);
        foreach(byte[][] data in new[]
        {
            new[] {v,Sps(),p,t,a}, new[] {v,s,p,a}, new[] {v,s,p,t,t,a},
            new[] {v,s,p,t,a,Slice(1)}, new[] {v,s,p,t,a,t}, new[] {v,s,p,Timing(0,2,40),a},
            new[] {v,s,p,Nal(39,[1,2,0,2,0x80]),a}, new[] {v,s,p,Nal(39,[1,4,0,0,10,0x80,0x80]),a},
            new[] {v,s,p,Nal(39,[1,3,0,0,8,0x80]),a}, new[] {v,s,p,Nal(39,[1,3,0,0,11,0x80]),a},
            new[] {v,s,p,Nal(39,[1,3,0,0,10,1,3,0,1,6,0x80]),a},
            new[] {v,s,p,t,Nal(39,[4,1,0xb5,0x80]),a}, new[] {v,s,p,t,Nal(39,[3,1,0xff,0x80]),a},
            new[] {v,s,p,t,Nal(35,[0x10]),a},
            new[] {v,Sps(hrd:true,nalHrd:false),p,t,a}, new[] {v,Sps(hrd:true,vclHrd:true),p,t,a},
            new[] {v,Sps(hrd:true,subpic:true),p,t,a}, new[] {v,Sps(hrd:true,cpbCountMinus1:1),p,t,a},
            new[] {v,Sps(hrd:true,frameFieldInfo:true),p,t,a},
            new[] {v,Sps(hrd:true,auBits:8,dpbBits:8),p,Nal(39,[1,3,1,2,0x80,0x80]),a}
        }) Assert.Throws<IOException>(()=>Scan(Annex(data)));
    }
    [Fact]
    public void DirectHvcCSeedAllowsPrefixTimingBeforeOnlyExactInjectedConfig()
    {
        byte[] v=Vps(), s=Sps(hrd:true), p=Pps(), t=Timing(0,2), a=Slice();
        byte[] data=Annex(t,v,s,p,a,Timing(1,5),Slice(1));
        Assert.Throws<IOException>(()=>Scan(data));
        using var seeded=new HevcUnspecifiedColourScanner(data.Length,v,s,p);
        seeded.Write(data);
        var proof=seeded.Complete();
        Assert.Equal(2,proof.PictureTimingSeiPayloads);
        Assert.Equal(1,proof.Vps); Assert.Equal(1,proof.Sps); Assert.Equal(1,proof.Pps);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(data)),proof.AnnexBSha256);
        foreach(byte[][] bad in new[] {new[] {t,v,Sps(hrd:true,dpbBits:5),p,a},new[] {t,v,s,a},
            new[] {t,v,p,s,a},new[] {t,a},new[] {t,Vps(1),s,p,a},new[] {t,v,s,Pps(id:1),a}})
        {
            byte[] bytes=Annex(bad);
            using var scanner=new HevcUnspecifiedColourScanner(bytes.Length,v,s,p);
            Assert.Throws<IOException>(()=>{scanner.Write(bytes);scanner.Complete();});
        }
        Assert.Throws<IOException>(()=>new HevcUnspecifiedColourScanner(data.Length,v,Sps(hrd:true,vclHrd:true),p));
        using var undeclared=new HevcUnspecifiedColourScanner(data.Length,v,Sps(),p);
        Assert.Throws<IOException>(()=>undeclared.Write(data));
    }
    private static byte[] ExplicitRpsSlice(uint[] negatives, uint[] positives, bool selectSps = false,
        bool predicted = false, bool positiveUsed = true, bool truncated = false, uint poc = 6)
    {
        var b = new Bits();
        b.F(true); b.Ue(0); b.Ue(0); b.U(poc, 8);
        b.F(selectSps);
        if (!selectSps)
        {
            b.F(predicted);
            if (!predicted)
            {
                b.Ue((uint)negatives.Length); b.Ue((uint)positives.Length);
                if (truncated) return Nal(1,b.Finish());
                foreach (uint delta in negatives) { b.Ue(delta); b.F(true); }
                foreach (uint delta in positives) { b.Ue(delta); b.F(positiveUsed); }
            }
        }
        b.U(0xaa,8); return Nal(1,b.Finish());
    }

    [Fact]
    public void ExplicitShortTermReferenceSyntaxIsBoundedAndSeeded()
    {
        byte[] v = Vps(), s = Sps(hrd:true,spsRpsCount:1), p = Pps();
        byte[] data = Annex(Timing(0,2),v,s,p,Slice(),Timing(1,5),ExplicitRpsSlice([0,1,1],[0,1]));
        using var scanner = new HevcUnspecifiedColourScanner(data.Length,v,s,p);
        scanner.Write(data);
        var result = scanner.Complete();
        Assert.Equal(2,result.Pictures);
        Assert.Equal(2,result.PictureTimingSeiPayloads);
        Assert.Equal(1,result.ShortTermSpsSets);
        Assert.Equal(5,result.ShortTermSpsNegativePictures);
        Assert.Equal(1,result.ShortTermSliceExplicitSets);
        Assert.Equal(1,result.IdrPictures);
    }

    [Fact]
    public void ExplicitShortTermReferenceSyntaxRefusesUnsupportedSetsAndSlices()
    {
        byte[] v = Vps(), s = Sps(hrd:true,spsRpsCount:1), p = Pps(), a = Slice();
        foreach (byte[] badSps in new[] {
            Sps(hrd:false,spsRpsCount:1), Sps(hrd:true,spsRpsCount:2),
            Sps(hrd:true,spsRpsCount:1,spsNeg:6), Sps(hrd:true,spsRpsCount:1,spsNeg:4),
            Sps(hrd:true,spsRpsCount:1,spsPos:1), Sps(hrd:true,spsRpsCount:1,spsDelta:1),
            Sps(hrd:true,spsRpsCount:1,spsLastUsed:true), Sps(hrd:true,spsRpsCount:1,longTerm:true),
            Sps(hrd:true,spsRpsCount:1,temporalMvp:true), Sps(hrd:true,spsRpsCount:1,buffering:4)
        }) Assert.Throws<IOException>(()=>Scan(Annex(v,badSps,p,Timing(0,2),a)));
        foreach (byte[] badSlice in new[] {
            ExplicitRpsSlice([0],[0],selectSps:true), ExplicitRpsSlice([0],[0],predicted:true),
            ExplicitRpsSlice([0,0,0,0,0,0],[]), ExplicitRpsSlice([0,0,0,0],[0,0]),
            ExplicitRpsSlice([0],[0,0,0]), ExplicitRpsSlice([0],[0],positiveUsed:false),
            ExplicitRpsSlice([256],[]), ExplicitRpsSlice([0,0,0],[0,0],truncated:true)
        }) Assert.Throws<IOException>(()=>Scan(Annex(v,s,p,Timing(0,2),a,Timing(1,5),badSlice)));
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
