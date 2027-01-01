using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Library.Companion;

/// <summary>Exact bounded HEVC Annex-B structural evidence, not a decoder or a claim about actual colorimetry.</summary>
public sealed record HevcBitstreamProof(string AnnexBSha256, long Bytes, long Nals, long Vps, long Sps, long Pps, long Pictures,
    long Sei, string ParameterSetSha256, string RangeEvidence, string ColourTripletEvidence, int Width, int Height,
    string VpsSha256, string SpsSha256, string PpsSha256, long NonConfigNals, string NonConfigNalSha256, string ChromaSitingEvidence);

// Narrow HEVC Main single-layer 8-bit progressive 4:2:0 evidence. This parser checks
// the complete Annex-B stream and the syntax carrying colour/SEI signaling; the
// caller MUST also compare its picture count with a complete independent decode.
// It intentionally does not implement entropy decoding of VCL coding units.
internal sealed class HevcUnspecifiedColourScanner : Stream
{
    private const int MaximumNalBytes = 16 * 1024 * 1024;
    private const long MaximumNals = 20_000_000;
    private readonly long maximumBytes;
    private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly IncrementalHash nonConfigHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly MemoryStream nal = new();
    private bool started, completed, failed, ended;
    private int pendingZeros;
    private long bytes, nals, vpsCount, spsCount, ppsCount, pictures, seiCount, nonConfigNals;
    private Sequence? sequence;
    private PictureParameters? pictureParameters;
    private byte[]? vpsBytes, spsBytes, ppsBytes;
    private int? vpsId;
    private bool needsIdr = true;
    private sealed record Sequence(int Id, int Width, int Height, string RangeEvidence, string ColourEvidence, string ChromaSitingEvidence);
    private sealed record PictureParameters(int Id, int SpsId);
    private static IOException Refusal(string reason) => new("Unspecified-colour HEVC evidence refused: " + reason);
    private static void Require(bool ok, string reason) { if (!ok) throw Refusal(reason); }

    internal HevcUnspecifiedColourScanner(long maximumBytes)
    {
        if (maximumBytes <= 0 || maximumBytes > 200L * 1024 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        this.maximumBytes = maximumBytes;
    }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => !completed && !failed;
    public override long Length => bytes;
    public override long Position { get => bytes; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (completed || failed) throw new InvalidOperationException("Scanner is closed or refused.");
        try
        {
            Require(buffer.Length <= maximumBytes - bytes, "Annex-B byte budget exceeded");
            bytes += buffer.Length;
            hash.AppendData(buffer);
            int index = 0;
            while (index < buffer.Length)
            {
                var b = buffer[index++];
                if (b == 0)
                {
                    Require(pendingZeros < MaximumNalBytes, "unbounded zero run");
                    pendingZeros++;
                    continue;
                }
                if (b == 1 && pendingZeros >= 2)
                {
                    if (started) ConsumeNal();
                    if (ended) throw Refusal("NAL found after end-of-stream");
                    started = true;
                    pendingZeros = 0;
                    continue;
                }
                Require(started, "nonzero data before first Annex-B start code");
                // Nonzero run is copied at once for large slice payloads.
                int runStart = index - 1;
                var nextZero = buffer[index..].IndexOf((byte)0);
                int runEnd = nextZero < 0 ? buffer.Length : index + nextZero;
                Require(nal.Length + pendingZeros + runEnd - runStart <= MaximumNalBytes, "NAL byte budget exceeded");
                if (pendingZeros != 0)
                {
                    // SetLength guarantees new bytes are zeros, including after a reused buffer.
                    nal.SetLength(nal.Length + pendingZeros);
                    nal.Position = nal.Length;
                    pendingZeros = 0;
                }
                nal.Write(buffer[runStart..runEnd]);
                index = runEnd;
            }
        }
        catch { failed = true; throw; }
    }
    internal HevcBitstreamProof Complete()
    {
        if (completed || failed) throw new InvalidOperationException("Scanner is closed or refused.");
        try
        {
            Require(started, "missing start code");
            ConsumeNal(); // Annex B trailing_zero_8bits are hashed but not part of the final NAL.
            Require(sequence != null && pictureParameters != null && pictures > 0 && vpsBytes != null && spsBytes != null && ppsBytes != null,
                "missing VPS/SPS/PPS or coded picture");
            completed = true;
            using var sets = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            sets.AppendData(vpsBytes!); sets.AppendData(spsBytes!); sets.AppendData(ppsBytes!);
            return new(Convert.ToHexStringLower(hash.GetHashAndReset()), bytes, nals, vpsCount, spsCount, ppsCount, pictures, seiCount,
                Convert.ToHexStringLower(sets.GetHashAndReset()), sequence!.RangeEvidence, sequence.ColourEvidence, sequence.Width, sequence.Height,
                Convert.ToHexStringLower(SHA256.HashData(vpsBytes!)), Convert.ToHexStringLower(SHA256.HashData(spsBytes!)), Convert.ToHexStringLower(SHA256.HashData(ppsBytes!)), nonConfigNals, Convert.ToHexStringLower(nonConfigHash.GetHashAndReset()), sequence.ChromaSitingEvidence);
        }
        catch { failed = true; throw; }
    }
    private void ConsumeNal()
    {
        Require(nal.Length >= 2 && ++nals <= MaximumNals, "truncated NAL header or NAL-count budget exceeded");
        var raw = nal.GetBuffer().AsSpan(0, checked((int)nal.Length));
        int type = (raw[0] >> 1) & 63;
        Require((raw[0] & 0x81) == 0 && raw[1] == 1, "forbidden bit, nonzero layer or unsupported temporal id");
        // TSA/STSA types require a nonzero temporal layer, outside this single-sublayer profile.
        Require(type is 0 or 1 or >= 6 and <= 9 or >= 16 and <= 21 or >= 32 and <= 40, $"unsupported NAL type {type}");
        bool vcl = type <= 31;
        var rented = ArrayPool<byte>.Shared.Rent(Math.Max(1, raw.Length - 2));
        try
        {
            int length = Unescape(raw[2..], rented, vcl);
            var rbsp = rented.AsSpan(0, length);
            if (type is >= 32 and <= 34) Require(raw.Length <= 65536, "parameter set exceeds strict size budget");
            switch (type)
            {
                case 32:
                    Require(vpsBytes == null || raw.SequenceEqual(vpsBytes), "non-identical VPS");
                    if (vpsBytes == null) { vpsId = ParseVps(rbsp); vpsBytes = raw.ToArray(); }
                    vpsCount++;
                    break;
                case 33:
                    Require(vpsId.HasValue && (spsBytes == null || raw.SequenceEqual(spsBytes)), "missing VPS or non-identical SPS");
                    if (spsBytes == null) { sequence = ParseSps(rbsp, vpsId!.Value); spsBytes = raw.ToArray(); }
                    spsCount++;
                    break;
                case 34:
                    Require(sequence != null && (ppsBytes == null || raw.SequenceEqual(ppsBytes)), "missing SPS or non-identical PPS");
                    if (ppsBytes == null) { pictureParameters = ParsePps(rbsp, sequence!); ppsBytes = raw.ToArray(); }
                    ppsCount++;
                    break;
                case 35:
                    Require(rbsp.Length == 1 && rbsp[0] >> 5 <= 2 && (rbsp[0] & 31) == 16, "malformed access unit delimiter");
                    break;
                case 36:
                    Require(rbsp.SequenceEqual(new byte[] { 0x80 }) && pictures > 0, "malformed end of sequence");
                    needsIdr = true; break;
                case 37:
                    Require(rbsp.SequenceEqual(new byte[] { 0x80 }) && pictures > 0, "malformed end of bitstream");
                    ended = true; break;
                case 38:
                    Require(rbsp.Length > 0 && rbsp[^1] == 0x80, "malformed filler");
                    foreach (byte b in rbsp[..^1]) Require(b == 255, "non-filler data");
                    break;
                case 39: case 40:
                    ParseSei(rbsp, type == 40); seiCount++;
                    break;
                default:
                    ParseSlice(rbsp, type);
                    break;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(rented); }
        if (type is not (32 or 33 or 34))
        {
            string entry = raw.Length.ToString(CultureInfo.InvariantCulture) + "|" + Convert.ToHexStringLower(SHA256.HashData(raw)) + "\n";
            nonConfigHash.AppendData(Encoding.ASCII.GetBytes(entry));
            nonConfigNals++;
        }
        nal.SetLength(0); nal.Position = 0;
    }
    private static int Unescape(ReadOnlySpan<byte> ebsp, Span<byte> output, bool terminalCabacZeroWord)
    {
        int zeros = 0, length = 0;
        for (int i = 0; i < ebsp.Length; i++)
        {
            byte value = ebsp[i];
            if (zeros >= 2)
            {
                if (value == 3)
                {
                    // H.265 NAL unit syntax permits a final 00 00 03 sequence for CABAC zero-word padding.
                    Require(i + 1 < ebsp.Length ? ebsp[i + 1] <= 3 : terminalCabacZeroWord, "invalid emulation-prevention byte");
                    zeros = 0; continue;
                }
                Require(value > 2, "unescaped start-code emulation");
            }
            output[length++] = value;
            zeros = value == 0 ? zeros + 1 : 0;
        }
        return length;
    }

    private ref struct BitReader
    {
        private readonly ReadOnlySpan<byte> data;
        private int position;
        internal BitReader(ReadOnlySpan<byte> data) => this.data = data;
        internal int Remaining => checked(data.Length * 8 - position);
        internal uint U(int count)
        {
            Require(count is >= 0 and <= 32 && count <= Remaining, "truncated RBSP bit field");
            uint result = 0;
            while (count-- > 0) { result = (result << 1) | (uint)((data[position >> 3] >> (7 - (position & 7))) & 1); position++; }
            return result;
        }
        internal bool Flag() => U(1) != 0;
        internal int Ue(int maximum = int.MaxValue)
        {
            int leading = 0;
            while (!Flag()) Require(++leading <= 30, "oversized Exp-Golomb code");
            uint value = ((1U << leading) - 1U) + U(leading);
            Require(value <= maximum, "Exp-Golomb value out of permitted range");
            return (int)value;
        }
        internal int Se(int minimum = int.MinValue, int maximum = int.MaxValue)
        {
            int code = Ue();
            int value = (code & 1) == 1 ? code / 2 + 1 : -(code / 2);
            Require(value >= minimum && value <= maximum, "signed Exp-Golomb value out of permitted range");
            return value;
        }
        internal bool MoreRbspData()
        {
            if (Remaining == 0) return false;
            var copy = this;
            if (!copy.Flag()) return true;
            while (copy.Remaining > 0) if (copy.Flag()) return true;
            return false;
        }
        internal void Trailing()
        {
            Require(Remaining is >= 1 and <= 8 && Flag(), "missing or invalid RBSP trailing stop bit");
            while (Remaining > 0) Require(!Flag(), "invalid RBSP alignment");
        }
        internal void PayloadEnd()
        {
            if (Remaining > 0) Trailing(); // standard SEI payload bit alignment; no opaque extension bytes
        }
    }
    // Main profile only; Main10 compatibility is permitted but actual sample depth is checked independently.
    // See H.265 (07/2024) §§7.3.3 and 7.4.4, Annex E. No profile/sublayer extensions admitted.
    private static void ProfileTierLevel(ref BitReader r)
    {
        Require(r.U(2) == 0, "unsupported profile space");
        r.Flag(); // tier
        Require(r.U(5) == 1, "not HEVC Main profile");
        uint compatibility = r.U(32);
        Require((compatibility & 0x40000000U) != 0 && (compatibility & ~0x60000000U) == 0, "unsupported profile compatibility flags");
        Require(r.Flag() && !r.Flag(), "progressive source not explicitly established");
        r.Flag(); // non-packed constraint
        Require(r.Flag(), "frame-only constraint absent");
        Require(r.U(32) == 0 && r.U(11) == 0, "unsupported profile constraint bits");
        r.Flag(); // general_inbld_flag
        Require(r.U(8) is 30 or 60 or 63 or 90 or 93 or 120 or 123 or 150 or 153 or 156 or 180 or 183 or 186, "unsupported level");
    }
    private static void SubLayerOrdering(ref BitReader r)
    {
        r.Flag(); // only sublayer 0, so syntax is identical whether flag is set
        int buffering = r.Ue(15);
        r.Ue(buffering); r.Ue(); // max reorder and latency
    }
    private static int ParseVps(ReadOnlySpan<byte> data)
    {
        var r = new BitReader(data);
        int id = (int)r.U(4);
        Require(r.Flag() && r.Flag() && r.U(6) == 0 && r.U(3) == 0 && r.Flag() && r.U(16) == 65535,
            "VPS not single-layer/single-sublayer or invalid reserved bits");
        ProfileTierLevel(ref r); SubLayerOrdering(ref r);
        Require(r.U(6) == 0 && r.Ue(0) == 0, "unsupported VPS layer sets");
        if (r.Flag())
        {
            Require(r.U(32) != 0 && r.U(32) != 0, "invalid VPS timing");
            if (r.Flag()) r.Ue();
            Require(r.Ue(0) == 0, "VPS HRD unsupported");
        }
        Require(!r.Flag(), "VPS extension unsupported"); r.Trailing(); return id;
    }
    private static Sequence ParseSps(ReadOnlySpan<byte> data, int vpsId)
    {
        var r = new BitReader(data);
        Require(r.U(4) == vpsId && r.U(3) == 0 && r.Flag(), "SPS VPS mismatch or unsupported temporal layers");
        ProfileTierLevel(ref r);
        int id = r.Ue(15);
        Require(r.Ue(3) == 1, "not 4:2:0");
        int width = r.Ue(2048), height = r.Ue(1152);
        Require(width > 0 && height > 0 && width % 2 == 0 && height % 2 == 0, "invalid coded dimensions");
        if (r.Flag())
        {
            int left = r.Ue(1024), right = r.Ue(1024), top = r.Ue(576), bottom = r.Ue(576);
            width -= 2 * (left + right); height -= 2 * (top + bottom);
        }
        Require(width is > 0 and <= 1920 && height is > 0 and <= 1080, "unsupported display dimensions");
        Require(r.Ue(0) == 0 && r.Ue(0) == 0, "not 8-bit luma/chroma");
        r.Ue(12); // log2_max_pic_order_cnt_lsb_minus4
        SubLayerOrdering(ref r);
        int minCb = r.Ue(3), diffCb = r.Ue(3);
        Require(minCb + diffCb <= 3, "invalid coding block sizes");
        int minTb = r.Ue(3), diffTb = r.Ue(3);
        Require(minTb + diffTb <= 3 && minTb <= minCb + 1, "invalid transform block sizes");
        r.Ue(4); r.Ue(4); // transform hierarchy depths
        Require(!r.Flag(), "custom or default enabled scaling lists unsupported");
        r.Flag(); r.Flag(); // amp and sao
        Require(!r.Flag(), "PCM mode unsupported");
        // Bound the initial scope to encoder-generated SPS with no SPS-level RPS or long-term references.
        // Slice-level reference syntax is independently checked by the full decode, not interpreted here.
        Require(r.Ue(0) == 0 && !r.Flag(), "SPS reference picture sets unsupported");
        r.Flag(); r.Flag(); // temporal MVP and strong intra smoothing
        string range = "inferred-limited", colour = "omitted-unspecified", chroma = "inferred-left";
        if (r.Flag()) (range, colour, chroma) = ParseVui(ref r);
        Require(!r.Flag(), "SPS extensions unsupported"); r.Trailing();
        return new(id, width, height, range, colour, chroma);
    }
    private static (string Range, string Colour, string Chroma) ParseVui(ref BitReader r)
    {
        if (r.Flag())
        {
            uint aspect = r.U(8);
            Require(aspect <= 16 || aspect == 255, "unknown aspect-ratio id");
            if (aspect == 255) Require(r.U(16) != 0 && r.U(16) != 0, "invalid extended aspect ratio");
        }
        if (r.Flag()) r.Flag();
        string range = "inferred-limited", colour = "omitted-unspecified", chroma = "inferred-left";
        if (r.Flag())
        {
            Require(r.U(3) <= 5 && !r.Flag(), "unsupported video format or full range");
            range = "explicit-limited";
            if (r.Flag())
            {
                Require(r.U(8) == 2 && r.U(8) == 2 && r.U(8) == 2, "specified or conflicting colour triplet");
                colour = "explicit-unspecified";
            }
        }
        // H.265 Annex E: absent top/bottom chroma location means type 0.
        // Progressive 4:2:0 output is qualified only for left siting (both type 0).
        if (r.Flag())
        {
            Require(r.Ue(5) == 0 && r.Ue(5) == 0, "unsupported or conflicting chroma siting");
            chroma = "explicit-left";
        }
        r.Flag(); // neutral_chroma_indication_flag
        Require(!r.Flag() && !r.Flag(), "field sequence or frame/field timing unsupported");
        Require(!r.Flag(), "default display window unsupported");
        if (r.Flag())
        {
            Require(r.U(32) != 0 && r.U(32) != 0, "invalid VUI timing");
            if (r.Flag()) r.Ue();
            Require(!r.Flag(), "VUI HRD unsupported");
        }
        if (r.Flag())
        {
            r.Flag(); r.Flag(); r.Flag();
            r.Ue(4095); r.Ue(16); r.Ue(16); r.Ue(15); r.Ue(15);
        }
        return (range, colour, chroma);
    }
    private static PictureParameters ParsePps(ReadOnlySpan<byte> data, Sequence sequence)
    {
        var r = new BitReader(data);
        int id = r.Ue(63);
        Require(r.Ue(15) == sequence.Id && !r.Flag() && !r.Flag() && r.U(3) == 0,
            "PPS SPS mismatch or dependent/output/extra slice header flags unsupported");
        r.Flag(); r.Flag(); // sign_data_hiding and cabac_init
        r.Ue(14); r.Ue(14); r.Se(-26, 25);
        r.Flag(); r.Flag(); // constrained intra and transform skip
        if (r.Flag()) r.Ue(3);
        r.Se(-12, 12); r.Se(-12, 12);
        r.Flag(); r.Flag(); r.Flag();
        Require(!r.Flag() && !r.Flag(), "transquant bypass or tiles unsupported");
        r.Flag(); r.Flag(); // entropy coding sync and loop filter across slices
        if (r.Flag())
        {
            r.Flag();
            if (!r.Flag()) { r.Se(-6, 6); r.Se(-6, 6); }
        }
        Require(!r.Flag(), "PPS scaling-list data unsupported");
        r.Flag(); r.Ue(4);
        Require(!r.Flag() && !r.Flag(), "slice header extension or PPS extension unsupported");
        r.Trailing(); return new(id, sequence.Id);
    }
    private void ParseSlice(ReadOnlySpan<byte> data, int type)
    {
        Require(sequence != null && pictureParameters != null, "slice before parameter sets");
        var r = new BitReader(data);
        // Single slice per picture is deliberately required for the first qualified profile.
        Require(r.Flag(), "non-first or multiple slice segments unsupported");
        bool irap = type is >= 16 and <= 21;
        if (irap) r.Flag();
        Require(r.Ue(63) == pictureParameters!.Id, "slice PPS mismatch");
        if (needsIdr) Require(type is 19 or 20, "coded sequence must begin with IDR");
        int sliceType = r.Ue(2);
        Require(!irap || sliceType == 2, "IRAP picture is not I slice");
        Require(r.Remaining > 0, "empty slice data");
        pictures++;
        needsIdr = false;
        // Remaining CABAC syntax is checked by a separate complete decode, not interpreted here.
    }
    private static int ExtendedSeiValue(ReadOnlySpan<byte> data, ref int pos)
    {
        int value = 0;
        byte b;
        do
        {
            Require(pos < data.Length && value <= 65535, "truncated or oversized SEI header");
            b = data[pos++]; value += b;
        } while (b == 255);
        return value;
    }
    private static void ParseSei(ReadOnlySpan<byte> data, bool suffix)
    {
        Require(data.Length > 1 && data.Length <= 65536 && data[^1] == 0x80, "malformed or oversized SEI RBSP");
        int pos = 0;
        while (pos < data.Length - 1)
        {
            int type = ExtendedSeiValue(data[..^1], ref pos), size = ExtendedSeiValue(data[..^1], ref pos);
            Require(size <= data.Length - 1 - pos, "truncated SEI payload");
            var payload = data.Slice(pos, size); pos += size;
            switch (type)
            {
                case 3: // filler payload
                    foreach (byte b in payload) Require(b == 255, "malformed SEI filler");
                    break;
                case 6: // recovery point (prefix only)
                    Require(!suffix && payload.Length > 0, "invalid recovery point placement");
                    var r = new BitReader(payload); r.Se(); r.Flag(); r.Flag(); r.PayloadEnd();
                    break;
                case 132: // decoded picture hash (suffix only), exactly three 4:2:0 components
                    Require(suffix && payload.Length > 0 && payload[0] <= 2 &&
                        payload.Length == 1 + 3 * (payload[0] == 0 ? 16 : payload[0] == 1 ? 2 : 4),
                        "invalid decoded-picture hash");
                    break;
                default:
                    throw Refusal($"unsupported SEI payload type {type}; dynamic/static HDR and opaque user data are forbidden");
            }
        }
        Require(pos == data.Length - 1, "SEI payload boundary mismatch");
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { hash.Dispose(); nonConfigHash.Dispose(); nal.Dispose(); }
        base.Dispose(disposing);
    }
}
