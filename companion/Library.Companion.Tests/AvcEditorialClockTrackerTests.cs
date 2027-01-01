using System.Buffers.Binary;
using System.Security.Cryptography;
using System.IO.Compression;
using Xunit;

namespace Library.Companion.Tests;

public sealed class AvcEditorialClockTrackerTests
{
    private static readonly AvcEditorialClockTiming Timing = new(1001, 48000, 8, 6, 24);
    private sealed class Bits
    {
        readonly List<bool> data = [];
        internal void U(uint value, int n) { for (int i = n - 1; i >= 0; i--) data.Add(((value >> i) & 1) != 0); }
        internal void Flag(bool value = false) => U(value ? 1U : 0U, 1);
        internal void Ue(uint value)
        {
            uint code = value + 1; int width = 0;
            for (var n = code; n > 0; n >>= 1) width++;
            U(0, width - 1); U(code, width);
        }
        internal byte[] Finish(bool alwaysTrailing = false)
        {
            if (alwaysTrailing || data.Count % 8 != 0)
            {
                Flag(true); while (data.Count % 8 != 0) Flag();
            }
            byte[] bytes = new byte[data.Count / 8];
            for (int i = 0; i < data.Count; i++) if (data[i]) bytes[i / 8] |= (byte)(1 << (7 - i % 8));
            return bytes;
        }
    }
    internal static byte[] Nal(byte header, byte[] rbsp)
    {
        List<byte> raw = [header]; int zeros = 0;
        foreach (byte b in rbsp)
        {
            if (zeros == 2 && b <= 3) { raw.Add(3); zeros = 0; }
            raw.Add(b); zeros = b == 0 ? zeros + 1 : 0;
        }
        return [.. raw];
    }
    internal static byte[] Sps(uint tick = 1001, uint scale = 48000, uint offsetBits = 24, bool fixedRate = true)
    {
        var b = new Bits(); b.U(100,8); b.U(0,8); b.U(41,8); b.Ue(0);
        b.Ue(1); b.Ue(0); b.Ue(0); b.Flag(); b.Flag();
        b.Ue(0); b.Ue(0); b.Ue(0); b.Ue(4); b.Flag(); b.Ue(119); b.Ue(67);
        b.Flag(true); b.Flag(true); b.Flag(true); b.Ue(0); b.Ue(0); b.Ue(0); b.Ue(4); // dimensions 1920x1080
        b.Flag(true); // VUI
        b.Flag(); b.Flag(); b.Flag(); b.Flag(); // aspect, overscan, signal, chroma
        b.Flag(true); b.U(tick,32); b.U(scale,32); b.Flag(fixedRate);
        b.Flag(true); Hrd(); b.Flag(true); Hrd(); b.Flag(); // both HRDs and low delay
        b.Flag(true); b.Flag(); // pic_struct present, no restriction
        return Nal(0x67,b.Finish(true));
        void Hrd()
        {
            b.Ue(0); b.U(0,4); b.U(0,4); b.Ue(0); b.Ue(0); b.Flag();
            b.U(7,5); b.U(7,5); b.U(5,5); b.U(offsetBits,5);
        }
    }
    internal static byte[] Pps()
    {
        // CABAC id0 / SPS0, ordinary one-slice group, zero QP deltas.
        var b = new Bits(); b.Ue(0); b.Ue(0); b.Flag(true); b.Flag(); b.Ue(0); b.Ue(0); b.Ue(0);
        b.Flag(); b.U(0,2); b.Ue(0); b.Ue(0); b.Ue(0); b.Flag(true); b.Flag(); b.Flag();
        return Nal(0x68,b.Finish(true));
    }
    internal static byte[] Slice(uint frame=0, uint firstMb=0)
    {
        var b=new Bits(); b.Ue(firstMb); b.Ue(frame==0?2U:0U); b.Ue(0); b.U(frame,4);
        if(frame==0)b.Ue(0);
        b.U(frame*2,4); b.Flag(); b.Flag(true);
        return Nal(frame==0?(byte)0x65:(byte)0x41,b.Finish(true));
    }
    internal static byte[] Payload(uint pic=0,uint flag=1,uint ct=0,uint field=1,uint counting=1,
        uint full=1,uint disc=1,uint drop=0,uint frame=23,uint sec=59,uint min=59,uint hour=23,int offset=-3)
    {
        var b = new Bits(); b.U(12,8); b.U(4,6); b.U(pic,4); b.U(flag,1); b.U(ct,2);
        b.U(field,1); b.U(counting,5); b.U(full,1); b.U(disc,1); b.U(drop,1);
        b.U(frame,8); b.U(sec,6); b.U(min,6); b.U(hour,5); b.U(unchecked((uint)offset),24);
        return b.Finish();
    }
    internal static byte[] Sei(byte[] payload,byte type=1) => Nal(6,[type,(byte)payload.Length,..payload,0x80]);
    internal static byte[] Annex(params byte[][] nals) => nals.SelectMany(n => new byte[] {0,0,0,1}.Concat(n)).ToArray();

    private static byte[] Fixture(string name)
    {
        var asm=typeof(AvcEditorialClockTrackerTests).Assembly;
        var resource=asm.GetManifestResourceNames().Single(n=>n.EndsWith("OptionalEditorialClock."+name+".gz",StringComparison.Ordinal));
        using var input=asm.GetManifestResourceStream(resource)!;
        using var gzip=new GZipStream(input,CompressionMode.Decompress);
        using var output=new MemoryStream();gzip.CopyTo(output);
        return output.ToArray();
    }

    [Fact]
    public void ActualInventedProgressiveAvcWithReorderedPicturesAndCompleteEditorialClocks()
    {
        var mkv=Fixture("invented.mkv"); var annex=Fixture("invented.h264"); var rows=Fixture("invented-frames.txt");
        using var file=new MemoryStream(mkv);
        var direct=MatroskaUnspecifiedColourInspector.InspectReviewedPpsWithOptionalEditorialClock(file);
        using var scanner=new AvcUnspecifiedColourScanner(annex.Length,direct.BaselineSps,direct.BaselinePps,true);
        scanner.Write(annex);
        var bitstream=scanner.Complete();
        Assert.Equal(48,direct.Clock.Clocks);
        Assert.Equal("0c5cfcaa9246a10fd25910bedf97df59ec951d2f147391a9a9d023772de45919",direct.Clock.SemanticSha256);
        Assert.Equal(direct.Clock,scanner.GetEditorialClockEvidence());
        Assert.Equal(direct.PpsEvidence,scanner.GetReviewedPpsEvidence());
        Assert.Equal(direct.Container.NonConfigNalSha256,bitstream.NonConfigNalSha256);
        Assert.Equal(48,bitstream.Pictures);
        using var frames=new AvcUnspecifiedFramePacketProof(true,0,128,72,"1:1",optionalEditorialClock:true);
        frames.Write(rows);
        var decoded=frames.CompleteFrames();
        Assert.Equal(48,decoded.Count);
        Assert.Equal(48,decoded.EditorialClockFrames);
        using var strictV2=new AvcUnspecifiedColourScanner(annex.Length,direct.BaselineSps,direct.BaselinePps);
        Assert.Throws<IOException>(()=>{ strictV2.Write(annex);strictV2.Complete(); });
    }

    [Fact]
    public void CanonicalSignedOffsetDigestMatchesExactTwoPictureHistoryAndDefaultRefuses()
    {
        var seq = Sps(); var pps = Pps();
        var data = Annex(seq, pps, Sei(Payload(offset:-8388608)), Slice(), Sei(Payload(frame:0,sec:0,min:0,hour:0,offset:8388607)), Slice(1));
        using var strict = new AvcUnspecifiedColourScanner(data.Length);
        Assert.Throws<IOException>(() => { strict.Write(data); strict.Complete(); });
        using var strictV2 = new AvcUnspecifiedColourScanner(data.Length,seq,pps);
        Assert.Throws<IOException>(() => { strictV2.Write(data); strictV2.Complete(); });
        using var opted = new AvcUnspecifiedColourScanner(data.Length,seq,pps,true);
        foreach(var x in data) opted.Write(new byte[]{x});
        Assert.Equal(2,opted.Complete().Pictures);
        var evidence = opted.GetEditorialClockEvidence();
        byte[] canonical = [0,1,0,1,1,1,1,0,23,59,59,23,0,0,0,0,0,1,0,1,1,1,1,0,0,0,0,0,0,0,0,0];
        BinaryPrimitives.WriteInt32BigEndian(canonical.AsSpan(12,4), -8388608);
        BinaryPrimitives.WriteInt32BigEndian(canonical.AsSpan(28,4), 8388607);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(canonical)),evidence.SemanticSha256);
        Assert.Equal(2,evidence.Clocks);
    }

    [Fact]
    public void StrictSyntaxRefusesTruncationInvalidFieldsIncorrectClockProfileAndUnknownSei()
    {
        var s=Sps(); var p=Pps();
        foreach (var n in new[] {
            Sei(Payload(pic:1)), Sei(Payload(flag:0)), Sei(Payload(ct:1)), Sei(Payload(field:0)),
            Sei(Payload(counting:2)), Sei(Payload(full:0)), Sei(Payload(disc:0)), Sei(Payload(drop:1)),
            Sei(Payload(frame:24)), Sei(Payload(sec:60)), Sei(Payload(min:60)), Sei(Payload(hour:24)),
            Sei(Payload()[..^1]), Sei([..Payload(),0x80]), Sei(Payload(),4), Sei(Payload(),137), Sei(Payload(),5)
        })
        {
            var data=Annex(s,p,n,Slice());
            using var scanner=new AvcUnspecifiedColourScanner(data.Length,s,p,true);
            Assert.Throws<IOException>(()=> { scanner.Write(data); scanner.Complete(); });
            Assert.Throws<InvalidOperationException>(()=>scanner.GetEditorialClockEvidence());
        }
        foreach (var bad in new[] {Sps(tick:1000),Sps(scale:24000),Sps(offsetBits:23),Sps(fixedRate:false)})
            Assert.Throws<IOException>(()=>new AvcUnspecifiedColourScanner(1,bad,p,true));
    }

    [Fact]
    public void MissingDuplicateUnusedAndBetweenSliceClockRefuse()
    {
        var s=Sps();var p=Pps();var c=Sei(Payload());
        foreach(var data in new[]{
            Annex(s,p,Slice()), Annex(s,p,c,c,Slice()), Annex(s,p,c,Slice(),c),
            Annex(s,p,c,Slice(),c,Slice(firstMb:12)), Annex(s,p,c,Slice(),Slice(1))
        })
        {
            using var scanner=new AvcUnspecifiedColourScanner(data.Length,s,p,true);
            Assert.Throws<IOException>(()=> { scanner.Write(data); scanner.Complete(); });
        }
        var valid=Annex(s,p,c,Slice(),Slice(firstMb:12),c,Slice(1));
        using var ok=new AvcUnspecifiedColourScanner(valid.Length,s,p,true);
        ok.Write(valid);
        Assert.Equal(2,ok.Complete().Pictures);
        Assert.Equal(2,ok.GetEditorialClockEvidence().Clocks);
    }
}
