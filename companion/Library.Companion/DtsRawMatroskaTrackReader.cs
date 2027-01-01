using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Library.Companion;

// Supplementary raw metadata observation only. The ordinary full Matroska
// grammar proof must still succeed; this reader never validates video bytes
// or replaces that proof. The same read-only pinned input must be used by both.
internal sealed record DtsRawTrack(long Number, int Ordinal, ulong TimestampScale, bool ExplicitTimestampScale,
    string CodecId, ulong? DefaultDuration, ulong? FlagLacing, int SampleRate, int Channels, string RawMetadataSha256);
internal static class DtsRawMatroskaTrackReader
{
    readonly record struct Element(uint Id, long Start, long Data, long End);
    internal static DtsRawTrack Read(Stream pinned, int ordinal, long number) => ReadCore(pinned, ordinal, number);

    // Worker path: derive the raw TrackNumber from the independently parsed
    // TrackEntry ordinal. Never infer TrackNumber from ordinal + 1 or accept a
    // caller-selected number. Both overloads retain the same grammar/budgets.
    internal static DtsRawTrack Read(Stream pinned, int ordinal) => ReadCore(pinned, ordinal, null);

    private static DtsRawTrack ReadCore(Stream pinned, int ordinal, long? expectedNumber)
    {
        if (!pinned.CanRead || !pinned.CanSeek || pinned.Length is <= 0 or > Rf20CandidatePolicy.MaximumSourceBytes ||
            ordinal < 0 || expectedNumber is <= 0) throw new IOException("Bounded pinned Matroska required.");
        var before = pinned.Position;
        try
        {
            pinned.Position = 0; var ebml = Next(pinned, pinned.Length); if (ebml.Id != 0x1a45dfa3) Fail();
            pinned.Position = ebml.End; var segment = Next(pinned, pinned.Length, true);
            if (segment.Id != 0x18538067 || segment.End != pinned.Length) Fail();
            Element? info = null, tracks = null; int budget = 0;
            foreach (var e in Children(pinned, segment))
            {
                if (++budget > 8_000_000) Fail();
                if (e.Id == 0x1549a966) { if (info != null) Fail(); info=e; }
                if (e.Id == 0x1654ae6b) { if (tracks != null) Fail(); tracks=e; }
            }
            if (info is null || tracks is null) throw new IOException("Missing raw Matroska metadata.");
            if (info.Value.End-info.Value.Start > (64L<<20) || tracks.Value.End-tracks.Value.Start > (64L<<20)) Fail();
            var scale = Unique(pinned, info.Value, 0x2ad7b1);
            var scaleValue = scale is null ? 1000000UL : UInt(pinned, scale.Value);
            var entries = Children(pinned, tracks.Value).Where(e => e.Id == 0xae).Take(257).ToArray();
            if (entries.Length > 256 || ordinal >= entries.Length) Fail();
            var track = entries[ordinal];
            var nums = entries.Select(e => UInt(pinned, Required(pinned,e,0xd7))).ToArray();
            if (nums.Any(n => n is 0 or > long.MaxValue) || nums.Distinct().Count() != nums.Length ||
                expectedNumber is long expected && nums[ordinal] != (ulong)expected) Fail();
            var number = checked((long)nums[ordinal]);
            if (UInt(pinned, Required(pinned,track,0x83)) != 2) Fail();
            var codec = Encoding.ASCII.GetString(Bytes(pinned,Required(pinned,track,0x86),64));
            var duration = Unique(pinned,track,0x23e383); var lacing = Unique(pinned,track,0x9c);
            var audio = Required(pinned,track,0xe1);
            var sampleRate = Rate(pinned, Required(pinned,audio,0xb5));
            var outputRate = Unique(pinned,audio,0x78b5);
            if (outputRate != null && Rate(pinned,outputRate.Value) != sampleRate) Fail();
            var ch = UInt(pinned,Required(pinned,audio,0x9f)); if (ch > 64) Fail();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var e in new[] { info.Value, track })
            {
                var n=e.End-e.Start; if (n is <= 0 or > (64L<<20)) Fail();
                pinned.Position=e.Start; var buffer=new byte[8192];
                while(n>0) { var len=(int)Math.Min(buffer.Length,n); pinned.ReadExactly(buffer.AsSpan(0,len));hash.AppendData(buffer.AsSpan(0,len));n-=len; }
            }
            return new(number, ordinal, scaleValue, scale != null, codec,
                duration is null?null:UInt(pinned,duration.Value),lacing is null?null:UInt(pinned,lacing.Value),
                sampleRate,(int)ch,Convert.ToHexStringLower(hash.GetHashAndReset()));
        }
        finally { pinned.Position=before; }
    }
    static void Fail() => throw new IOException("Unqualified raw DTS Matroska track metadata.");
    static Element Required(Stream s, Element parent, uint id) =>
        Unique(s,parent,id) ?? throw new IOException("Required raw DTS element missing.");
    static Element? Unique(Stream s, Element parent, uint id)
    {
        Element? result=null; int count=0;
        foreach(var e in Children(s,parent)) { if (++count>4096) Fail();if(e.Id==id){if(result!=null)Fail();result=e;} }
        return result;
    }
    static IEnumerable<Element> Children(Stream s, Element parent)
    {
        var pos=parent.Data;
        while(pos<parent.End)
        { s.Position=pos;var e=Next(s,parent.End);pos=e.End;yield return e; }
        if(pos!=parent.End) Fail();
    }
    static Element Next(Stream s,long end,bool allowUnknown=false)
    {
        var start=s.Position;var (id,_)=Vint(s,end,true);var (size,unknown)=Vint(s,end,false);var data=s.Position;
        if (unknown && !allowUnknown || !unknown && size>(ulong)(end-data)) Fail();
        return new((uint)id,start,data,unknown?end:checked(data+(long)size));
    }
    static (ulong,bool) Vint(Stream s,long end,bool id)
    {
        if(s.Position>=end)Fail();var b=s.ReadByte();if(b<=0)Fail();
        var marker=128;var n=1;while((b&marker)==0){marker>>=1;n++;}
        if(n>(id?4:8)||s.Position+n-1>end)Fail();
        ulong v=(ulong)(id?b:b&(marker-1));
        for(int i=1;i<n;i++)v=(v<<8)|(uint)s.ReadByte();
        return(v,!id&&v==((1UL<<(7*n))-1));
    }
    static byte[] Bytes(Stream s,Element e,int max)
    {
        if(e.End-e.Data is <=0 || e.End-e.Data>max)Fail();
        s.Position=e.Data;var b=new byte[e.End-e.Data];s.ReadExactly(b);return b;
    }
    static ulong UInt(Stream s,Element e)
    { ulong v=0;foreach(var b in Bytes(s,e,8))v=(v<<8)|b;return v; }
    static int Rate(Stream s,Element e)
    {
        var b=Bytes(s,e,8);double v=b.Length switch {4=>BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(b)),
            8=>BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(b)),_=>double.NaN};
        if (!double.IsFinite(v)||v<1||v>384000||Math.Truncate(v)!=v)Fail();return (int)v;
    }
}
