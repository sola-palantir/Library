using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Library.Companion.Tests;

// Invented syntax fixtures: no media or source-specific identifiers.
public sealed class AvcReviewedPpsTrackerTests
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
    private static byte[] Pps(bool weighted = false, int qp = 0, uint id = 0, uint sps = 0,
        bool cabac = true, bool bottom = false, uint groups = 0, uint ref0 = 0, uint ref1 = 0,
        uint bipred = 0, int qs = 0, int chroma = 0, bool deblock = true, bool constrained = false,
        bool redundant = false, bool extension = true, bool transform8 = true, bool scaling = true,
        int delta = 0, int chroma2 = 0, byte header = 0x68)
    {
        var b = new Bits();
        b.Ue(id); b.Ue(sps); b.F(cabac); b.F(bottom); b.Ue(groups); b.Ue(ref0); b.Ue(ref1);
        b.F(weighted); b.U(bipred, 2); b.Se(qp); b.Se(qs); b.Se(chroma); b.F(deblock); b.F(constrained); b.F(redundant);
        if (extension)
        {
            b.F(transform8); b.F(scaling);
            if (scaling)
            {
                for (int i = 0; i < (transform8 ? 8 : 6); i++)
                {
                    b.F(i == 0);
                    if (i == 0) for (int j = 0; j < 16; j++) b.Se(j == 0 ? delta : 0);
                }
            }
            b.Se(chroma2);
        }
        return Nal(header, b.Finish());
    }
    private static byte[] Sps(uint level = 41)
    {
        var b = new Bits(); b.U(100, 8); b.U(0, 8); b.U(level, 8); b.Ue(0);
        b.Ue(1); b.Ue(0); b.Ue(0); b.F(); b.F();
        b.Ue(0); b.Ue(0); b.Ue(0); b.Ue(4); b.F(); b.Ue(119); b.Ue(67); b.F(true);
        b.F(true); b.F(true); b.Ue(0); b.Ue(0); b.Ue(0); b.Ue(4); b.F();
        return Nal(0x67, b.Finish());
    }
    private static byte[] Slice(bool idr = true, uint frame = 0, uint firstMb = 0, uint ppsId = 0)
    {
        var b = new Bits(); b.Ue(firstMb); b.Ue(idr ? 2U : 0U); b.Ue(ppsId); b.U(frame, 4);
        if (idr) b.Ue(0);
        b.U(frame * 2, 4); b.F(); b.F(true);
        return Nal(idr ? (byte)0x65 : (byte)0x41, b.Finish());
    }
    private static byte[] Annex(params byte[][] nals)
    {
        List<byte> bytes = [];
        foreach (byte[] n in nals) { bytes.AddRange(new byte[] {0,0,0,1}); bytes.AddRange(n); }
        return [.. bytes];
    }
    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    private static string Chain(params string[] hashes) => Hash(Encoding.ASCII.GetBytes(string.Join("\n", hashes) + "\n"));
    [Fact]
    public void ExactVariantSetTransitionAndPerVclHashes()
    {
        byte[] basePps = Pps(), alt = Pps(weighted:true, qp:-23);
        using var tracker = new AvcReviewedPpsTracker(basePps);
        string b = Hash(basePps), a = Hash(alt);
        tracker.ObservePps(basePps); tracker.ObserveVcl(Slice());
        tracker.ObservePps(alt); tracker.ObservePps(alt);
        tracker.ObserveVcl(Slice(false,1)); tracker.ObserveVcl(Slice(false,1,12));
        tracker.ObservePps(basePps); tracker.ObserveVcl(Slice(false,2));
        var proof = tracker.Complete();
        Assert.Equal(b, proof.BaselinePpsSha256); Assert.Equal(2, proof.VariantCount);
        Assert.Equal(Chain(new[] { a,b }.OrderBy(s => s,StringComparer.Ordinal).ToArray()), proof.VariantSetSha256);
        Assert.Equal(2, proof.Transitions); Assert.Equal(Chain(b,a,b), proof.TransitionSha256);
        Assert.Equal(4, proof.VclNals); Assert.Equal(Chain(b,a,a,b), proof.ActivePpsSequenceSha256);
        Assert.Throws<InvalidOperationException>(() => tracker.Complete());
    }
    [Fact]
    public void EveryLegalWeightedAndEightBitQpCombinationIsBounded()
    {
        using var tracker = new AvcReviewedPpsTracker(Pps());
        for (int weighted = 0; weighted <= 1; weighted++)
            for (int qp = -26; qp <= 25; qp++)
            {
                tracker.ObservePps(Pps(weighted != 0, qp)); tracker.ObserveVcl(0,true);
            }
        Assert.Equal(104, tracker.Complete().VariantCount);
    }
    [Fact]
    public void AllOtherPpsSyntaxIncludingScalingMustRemainExact()
    {
        foreach (byte[] variant in new[]
        {
            Pps(id:1), Pps(sps:1), Pps(cabac:false), Pps(bottom:true), Pps(groups:1), Pps(ref0:1), Pps(ref1:1),
            Pps(bipred:1), Pps(qs:1), Pps(chroma:1), Pps(deblock:false), Pps(constrained:true), Pps(redundant:true),
            Pps(extension:false), Pps(transform8:false), Pps(scaling:false), Pps(delta:1), Pps(chroma2:1), Pps(header:0x48),
            Pps(qp:-27), Pps(qp:26), Pps().Concat(new byte[]{0x80}).ToArray(), Pps()[..^1]
        })
        {
            using var tracker = new AvcReviewedPpsTracker(Pps());
            Assert.Throws<IOException>(() => tracker.ObservePps(variant));
            Assert.Throws<InvalidOperationException>(() => tracker.Complete());
        }
        Assert.Throws<IOException>(() => new AvcReviewedPpsTracker(Pps(cabac:false)));
        Assert.Throws<IOException>(() => new AvcReviewedPpsTracker(Pps(id:1)));
    }
    [Fact]
    public void RejectsChangedOrChangedBackPpsBetweenSlicesAndUnusedTrailingChange()
    {
        byte[] b = Pps(), a = Pps(weighted:true);
        foreach (bool revert in new[]{false,true})
        {
            using var tracker = new AvcReviewedPpsTracker(b);
            tracker.ObserveVcl(Slice());
            tracker.ObservePps(a); if (revert) tracker.ObservePps(b);
            Assert.Throws<IOException>(() => tracker.ObserveVcl(Slice(true,0,1)));
        }
        using var dangling = new AvcReviewedPpsTracker(b);
        dangling.ObserveVcl(Slice()); dangling.ObservePps(a);
        Assert.Throws<IOException>(() => dangling.Complete());
        using var wrongId = new AvcReviewedPpsTracker(b);
        Assert.Throws<IOException>(() => wrongId.ObserveVcl(Slice(ppsId:1)));
    }
    [Fact]
    public void ExactOptInScannerAndDefaultRefusal()
    {
        byte[] s = Sps(), b = Pps(), a = Pps(weighted:true,qp:1);
        byte[] data = Annex(s,b,Slice(),s,a,Slice(false,1),Slice(false,1,12),b,Slice(false,2));
        using var strict = new AvcUnspecifiedColourScanner(data.Length);
        Assert.Throws<IOException>(() => strict.Write(data));
        using var reviewed = new AvcUnspecifiedColourScanner(data.Length,s,b);
        Assert.Throws<InvalidOperationException>(() => reviewed.GetReviewedPpsEvidence());
        for(int i=0;i<data.Length;i++) reviewed.Write(data.AsSpan(i,1));
        var proof = reviewed.Complete(); var pps = reviewed.GetReviewedPpsEvidence();
        Assert.Equal(Hash(b), proof.PpsSha256); Assert.Equal(Hash(s.Concat(b).ToArray()), proof.ParameterSetSha256);
        Assert.Equal(3,proof.Pictures); Assert.Equal(4,pps.VclNals); Assert.Equal(2,pps.Transitions);
        using var tracker = new AvcReviewedPpsTracker(b);
        tracker.ObservePps(b); tracker.ObserveVcl(Slice());
        tracker.ObservePps(a); tracker.ObserveVcl(Slice(false,1)); tracker.ObserveVcl(Slice(false,1,12));
        tracker.ObservePps(b); tracker.ObserveVcl(Slice(false,2));
        Assert.Equal(tracker.Complete(),pps);
    }
    [Fact]
    public void OptInRefusesUnreviewedInitialParameterSetsAndPpsChangesInsidePicture()
    {
        byte[] s = Sps(), b = Pps(), a = Pps(weighted:true);
        foreach (byte[] data in new[]
        {
            Annex(s,Pps(cabac:false),Slice()), Annex(s,Pps(delta:1),Slice()), Annex(s,Pps(id:1),Slice()),
            Annex(s,Pps(qp:26),Slice()), Annex(Sps(level:42),a,Slice()), Annex(s,Slice()),
            Annex(a,Slice()), Annex(Sps(level:42),b,Slice()), Annex(s,b,Slice(),Sps(level:42),Slice(false,1)),
            Annex(s,b,Slice(),a,Slice(true,0,1)), Annex(s,b,Slice(),a,b,Slice(true,0,1))
        })
        {
            using var scanner = new AvcUnspecifiedColourScanner(data.Length,s,b);
            Assert.Throws<IOException>(() => { scanner.Write(data); scanner.Complete(); });
            Assert.Throws<InvalidOperationException>(() => scanner.GetReviewedPpsEvidence());
        }
    }

    [Fact]
    public void FirstInBandPpsMayBeReviewedVariantAndBaselineHashRemainsExact()
    {
        byte[] s = Sps(), b = Pps(), a = Pps(weighted:true, qp:-23);
        var data = Annex(s,a,Slice(),Slice(true,0,12),Slice(true,0,24),Slice(true,0,36),
            s,b,Slice(false,1),Slice(false,1,12),Slice(false,1,24),Slice(false,1,36));
        using var reviewed = new AvcUnspecifiedColourScanner(data.Length,s,b);
        reviewed.Write(data);
        var proof = reviewed.Complete();
        var pps = reviewed.GetReviewedPpsEvidence();
        Assert.Equal(Hash(b), proof.PpsSha256);
        Assert.Equal(Hash(s.Concat(b).ToArray()), proof.ParameterSetSha256);
        Assert.Equal(2,proof.Pictures); Assert.Equal(8,pps.VclNals);
        Assert.Equal(2,pps.VariantCount); Assert.Equal(2,pps.Transitions);
        Assert.Equal(Chain(Hash(b),Hash(a),Hash(b)),pps.TransitionSha256);
        Assert.Equal(Chain(Hash(a),Hash(a),Hash(a),Hash(a),Hash(b),Hash(b),Hash(b),Hash(b)),pps.ActivePpsSequenceSha256);
        using var direct = new AvcReviewedPpsTracker(b);
        direct.ObservePps(a);
        foreach (uint mb in new uint[]{0,12,24,36}) direct.ObserveVcl(Slice(true,0,mb));
        direct.ObservePps(b);
        foreach (uint mb in new uint[]{0,12,24,36}) direct.ObserveVcl(Slice(false,1,mb));
        Assert.Equal(direct.Complete(),pps);
        using var wrongBaseline = new AvcUnspecifiedColourScanner(data.Length,s,a);
        wrongBaseline.Write(data);
        wrongBaseline.Complete();
        Assert.NotEqual(pps,wrongBaseline.GetReviewedPpsEvidence());
        using var strict = new AvcUnspecifiedColourScanner(data.Length);
        Assert.Throws<IOException>(() => { strict.Write(data); strict.Complete(); });

        // No in-band instance of the exact avcC baseline is necessary;
        // the first legal replacement still needs an actual observed SPS/PPS.
        byte[] onlyVariant = Annex(s,a,Slice());
        using var variantOnly = new AvcUnspecifiedColourScanner(onlyVariant.Length,s,b);
        variantOnly.Write(onlyVariant);
        Assert.Equal(Hash(b), variantOnly.Complete().PpsSha256);
        var onlyProof = variantOnly.GetReviewedPpsEvidence();
        Assert.Equal(2, onlyProof.VariantCount);
        Assert.Equal(1, onlyProof.Transitions);
        Assert.Equal(Chain(Hash(a)), onlyProof.ActivePpsSequenceSha256);
    }

    [Fact]
    public void ReviewedBaselineIsIndependentlyValidatedBeforeReadingAnnexB()
    {
        Assert.Throws<IOException>(() => new AvcUnspecifiedColourScanner(4096,Sps()[..^1],Pps()));
        Assert.Throws<IOException>(() => new AvcUnspecifiedColourScanner(4096,Pps(),Pps()));
        Assert.Throws<IOException>(() => new AvcUnspecifiedColourScanner(4096,Sps(),Pps(sps:1)));
        Assert.Throws<IOException>(() => new AvcUnspecifiedColourScanner(4096,Sps(),Pps(delta:1)[..^1]));
    }
}
