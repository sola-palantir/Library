using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Library.Companion;

/// <summary>Exact bounded HEVC Annex-B structural evidence, not a decoder or a claim about actual colorimetry.</summary>
public sealed record HevcBitstreamProof(string AnnexBSha256, long Bytes, long Nals, long Vps, long Sps, long Pps, long Pictures,
    long Sei, string ParameterSetSha256, string RangeEvidence, string ColourTripletEvidence, int Width, int Height,
    string VpsSha256, string SpsSha256, string PpsSha256, long NonConfigNals, string NonConfigNalSha256, string ChromaSitingEvidence,
    long PictureTimingSeiPayloads = 0, int PictureTimingAuCpbDelayBits = 0, int PictureTimingDpbOutputDelayBits = 0,
    int ShortTermSpsSets = 0, int ShortTermSpsNegativePictures = 0, long ShortTermSpsSelectedSlices = 0,
    long ShortTermSliceExplicitSets = 0, long IdrPictures = 0);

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
    private long bytes, nals, vpsCount, spsCount, ppsCount, pictures, seiCount, nonConfigNals, pictureTimingSeiPayloads, otherSeiPayloads;
    private long shortTermSliceExplicitSets, idrPictures;
    private bool pendingPictureTiming;
    private readonly bool seededConfiguration;
    private Sequence? sequence;
    private PictureParameters? pictureParameters;
    private byte[]? vpsBytes, spsBytes, ppsBytes;
    private int? vpsId;
    private bool needsIdr = true;
    private sealed record Hrd(int AuCpbDelayBits, int DpbOutputDelayBits);
    private sealed record Sequence(int Id, int Width, int Height, string RangeEvidence, string ColourEvidence,
        string ChromaSitingEvidence, Hrd? TimingHrd, int PocBits, int DpbBufferingMinus1, int ShortTermSpsSets, int ShortTermSpsNegativePictures);
    private sealed record PictureParameters(int Id, int SpsId);
    private static IOException Refusal(string reason) => new("Unspecified-colour HEVC evidence refused: " + reason);
    private static void Require(bool ok, string reason) { if (!ok) throw Refusal(reason); }

    internal HevcUnspecifiedColourScanner(long maximumBytes)
    {
        if (maximumBytes <= 0 || maximumBytes > 200L * 1024 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        this.maximumBytes = maximumBytes;
    }
    // hevc_mp4toannexb may emit an original prefix SEI before injecting the
    // hvcC parameter sets. Only directly inspected exact hvcC bytes may seed
    // the parser; every actual in-band config remains byte-bound to these.
    internal HevcUnspecifiedColourScanner(long maximumBytes, ReadOnlySpan<byte> baselineVps,
        ReadOnlySpan<byte> baselineSps, ReadOnlySpan<byte> baselinePps) : this(maximumBytes)
    {
        try
        {
            vpsId = ParseVps(ConfigRbsp(baselineVps, 32));
            sequence = ParseSps(ConfigRbsp(baselineSps, 33), vpsId.Value);
            pictureParameters = ParsePps(ConfigRbsp(baselinePps, 34), sequence);
            vpsBytes = baselineVps.ToArray();
            spsBytes = baselineSps.ToArray();
            ppsBytes = baselinePps.ToArray();
            seededConfiguration = true;
        }
        catch { Dispose(); throw; }
    }

    private static byte[] ConfigRbsp(ReadOnlySpan<byte> raw, int type)
    {
        Require(raw.Length is >= 3 and <= 65536 && raw[0] == type << 1 && raw[1] == 1,
            "invalid hvcC baseline parameter-set header/length");
        byte[] rbsp = new byte[raw.Length - 2];
        int length = Unescape(raw[2..], rbsp, false);
        return rbsp[..length];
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
            Require(sequence != null && pictureParameters != null && pictures > 0 && vpsBytes != null && spsBytes != null && ppsBytes != null &&
                vpsCount > 0 && spsCount > 0 && ppsCount > 0,
                "missing VPS/SPS/PPS or coded picture");
            Require(!pendingPictureTiming && pictureTimingSeiPayloads == (sequence!.TimingHrd != null ? pictures : 0),
                "missing or unassociated picture timing SEI");
            if (sequence!.ShortTermSpsSets != 0)
                Require(shortTermSliceExplicitSets == pictures - idrPictures, "missing explicit non-IDR slice reference sets");
            completed = true;
            using var sets = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            sets.AppendData(vpsBytes!); sets.AppendData(spsBytes!); sets.AppendData(ppsBytes!);
            return new(Convert.ToHexStringLower(hash.GetHashAndReset()), bytes, nals, vpsCount, spsCount, ppsCount, pictures, seiCount,
                Convert.ToHexStringLower(sets.GetHashAndReset()), sequence!.RangeEvidence, sequence.ColourEvidence, sequence.Width, sequence.Height,
                Convert.ToHexStringLower(SHA256.HashData(vpsBytes!)), Convert.ToHexStringLower(SHA256.HashData(spsBytes!)), Convert.ToHexStringLower(SHA256.HashData(ppsBytes!)), nonConfigNals, Convert.ToHexStringLower(nonConfigHash.GetHashAndReset()), sequence.ChromaSitingEvidence, pictureTimingSeiPayloads,
                sequence.TimingHrd?.AuCpbDelayBits ?? 0, sequence.TimingHrd?.DpbOutputDelayBits ?? 0,
                sequence.ShortTermSpsSets, sequence.ShortTermSpsNegativePictures, 0, shortTermSliceExplicitSets, idrPictures);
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
            if (type is >= 35 and <= 37 || !seededConfiguration && type is >= 32 and <= 34)
                Require(!pendingPictureTiming, "picture timing SEI precedes a parameter set or access-unit/sequence boundary");
            // In seeded mode only byte-identical hvcC injections may sit between
            // prefix timing and VCL. The individual cases below enforce equality.
            switch (type)
            {
                case 32:
                    Require(vpsBytes == null || raw.SequenceEqual(vpsBytes), "non-identical VPS");
                    if (vpsBytes == null) { vpsId = ParseVps(rbsp); vpsBytes = raw.ToArray(); }
                    vpsCount++;
                    break;
                case 33:
                    Require(vpsId.HasValue && vpsCount > 0 && (spsBytes == null || raw.SequenceEqual(spsBytes)), "missing VPS or non-identical SPS");
                    if (spsBytes == null)
                    {
                        sequence = ParseSps(rbsp, vpsId!.Value);
                        Require(sequence.TimingHrd == null || otherSeiPayloads == 0, "non-timing SEI in NAL-HRD stream");
                        spsBytes = raw.ToArray();
                    }
                    spsCount++;
                    break;
                case 34:
                    Require(sequence != null && spsCount > 0 && (ppsBytes == null || raw.SequenceEqual(ppsBytes)), "missing SPS or non-identical PPS");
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
    private static int SubLayerOrdering(ref BitReader r)
    {
        r.Flag(); // only sublayer 0, so syntax is identical whether flag is set
        int buffering = r.Ue(15);
        r.Ue(buffering); r.Ue(); // max reorder and latency
        return buffering;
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
        int pocBits = r.Ue(12) + 4;
        int bufferingMinus1 = SubLayerOrdering(ref r);
        int minCb = r.Ue(3), diffCb = r.Ue(3);
        Require(minCb + diffCb <= 3, "invalid coding block sizes");
        int minTb = r.Ue(3), diffTb = r.Ue(3);
        Require(minTb + diffTb <= 3 && minTb <= minCb + 1, "invalid transform block sizes");
        r.Ue(4); r.Ue(4); // transform hierarchy depths
        Require(!r.Flag(), "custom or default enabled scaling lists unsupported");
        r.Flag(); r.Flag(); // amp and sao
        Require(!r.Flag(), "PCM mode unsupported");
        // Keep the previous zero-SPS-RPS path. The only additional admitted SPS
        // pattern is the observed bounded NAL-HRD GPU syntax: one explicit set,
        // five consecutive earlier pictures, first four used, fifth unused.
        // It is never selected directly; each non-IDR slice supplies its own set.
        int spsSets = r.Ue(1), spsNegatives = 0;
        if (spsSets == 1)
        {
            Require(bufferingMinus1 == 5, "unqualified SPS reference buffer size");
            spsNegatives = r.Ue(5);
            Require(spsNegatives == 5 && r.Ue(0) == 0, "unqualified SPS short-term reference picture set");
            for (int i = 0; i < spsNegatives; i++)
                Require(r.Ue(0) == 0 && r.Flag() == (i < 4), "unqualified SPS short-term reference delta or use flag");
            Require(spsNegatives < (1 << pocBits), "SPS reference delta exceeds POC modulus");
        }
        Require(!r.Flag(), "SPS long-term reference pictures unsupported");
        bool temporalMvp = r.Flag(); r.Flag(); // temporal MVP and strong intra smoothing
        Require(spsSets == 0 || !temporalMvp, "SPS short-term RPS with temporal MVP unsupported");
        string range = "inferred-limited", colour = "omitted-unspecified", chroma = "inferred-left";
        Hrd? hrd = null;
        if (r.Flag()) (range, colour, chroma, hrd) = ParseVui(ref r);
        Require(!r.Flag(), "SPS extensions unsupported"); r.Trailing();
        Require(spsSets == 0 || hrd != null, "SPS short-term reference set requires qualified NAL HRD");
        return new(id, width, height, range, colour, chroma, hrd, pocBits, bufferingMinus1, spsSets, spsNegatives);
    }
    private static (string Range, string Colour, string Chroma, Hrd? Hrd) ParseVui(ref BitReader r)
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
        Hrd? hrd = null;
        if (r.Flag())
        {
            Require(r.U(32) != 0 && r.U(32) != 0, "invalid VUI timing");
            if (r.Flag()) r.Ue();
            if (r.Flag()) hrd = ParseNalHrd(ref r);
        }
        if (r.Flag())
        {
            r.Flag(); r.Flag(); r.Flag();
            r.Ue(4095); r.Ue(16); r.Ue(16); r.Ue(15); r.Ue(15);
        }
        return (range, colour, chroma, hrd);
    }

    // H.265 Annex E.2.2: complete NAL-only, single-sublayer, single-CPB
    // HRD syntax. Sub-picture/DU operation, VCL HRD and multiple CPBs are
    // deliberately unqualified. This proves syntax/SEI framing, not CPB timing
    // model conformance; independent output frame/timestamp proof is still required.
    private static Hrd ParseNalHrd(ref BitReader r)
    {
        Require(r.Flag() && !r.Flag(), "only declared NAL HRD is qualified");
        Require(!r.Flag(), "sub-picture HRD/decoding units unsupported");
        r.U(4); r.U(4); // bit_rate_scale, cpb_size_scale
        r.U(5); // initial_cpb_removal_delay_length_minus1 (buffering-period SEI not qualified)
        int auDelayBits = (int)r.U(5) + 1;
        int dpbDelayBits = (int)r.U(5) + 1;
        bool fixedRateGeneral = r.Flag();
        bool fixedRateWithin = fixedRateGeneral || r.Flag(); // inferred true if general flag is true
        bool lowDelay = false;
        if (fixedRateWithin) r.Ue(2047); // elemental_duration_in_tc_minus1
        else lowDelay = r.Flag();
        if (!lowDelay) Require(r.Ue(31) == 0, "multiple HRD CPB entries unsupported");
        // sub_layer_hrd_parameters(0), exactly one NAL CPB and no DU parameters.
        r.Ue(); r.Ue(); r.Flag(); // bit_rate_value_minus1, cpb_size_value_minus1, cbr_flag
        return new(auDelayBits, dpbDelayBits);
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
        Require(sequence != null && pictureParameters != null && vpsCount > 0 && spsCount > 0 && ppsCount > 0, "slice before in-band parameter sets");
        var r = new BitReader(data);
        // Single slice per picture is deliberately required for the first qualified profile.
        Require(r.Flag(), "non-first or multiple slice segments unsupported");
        bool irap = type is >= 16 and <= 21;
        if (irap) r.Flag();
        Require(r.Ue(63) == pictureParameters!.Id, "slice PPS mismatch");
        if (needsIdr) Require(type is 19 or 20, "coded sequence must begin with IDR");
        int sliceType = r.Ue(2);
        Require(!irap || sliceType == 2, "IRAP picture is not I slice");
        bool idr = type is 19 or 20;
        if (sequence!.ShortTermSpsSets != 0 && !idr)
        {
            Require(!irap && sliceType is 0 or 1, "unqualified non-IDR intra/IRAP slice in NAL-HRD reference path");
            r.U(sequence.PocBits); // slice_pic_order_cnt_lsb
            Require(!r.Flag(), "direct SPS short-term reference-set selection unsupported");
            ParseExplicitSliceReferences(ref r, sequence);
            shortTermSliceExplicitSets++;
        }
        if (idr) idrPictures++;
        Require(r.Remaining > 0, "empty slice data");
        Require(pendingPictureTiming == (sequence!.TimingHrd != null), "NAL-HRD picture lacks its exact prefix timing SEI");
        pendingPictureTiming = false;
        pictures++;
        needsIdr = false;
        // Remaining CABAC syntax is checked by a separate complete decode, not interpreted here.
    }
    // H.265 7.3.6.1 and 7.3.7 / 7.4.8: one prior SPS set exists, so the
    // slice-local inter_ref_pic_set_prediction_flag is present and must be zero.
    // Only the observed explicit bounded set family is qualified. This verifies
    // syntax and bounds, not actual decoded-picture-buffer reference semantics.
    private static void ParseExplicitSliceReferences(ref BitReader r, Sequence sequence)
    {
        Require(!r.Flag(), "inter-predicted short-term reference set unsupported");
        int negative = r.Ue(sequence.DpbBufferingMinus1);
        Require(negative >= 1, "empty earlier-picture reference set unsupported");
        int positive = r.Ue(Math.Min(2, sequence.DpbBufferingMinus1 - negative));
        int negativeMagnitude = 0, positiveMagnitude = 0, used = 0;
        int pocModulus = 1 << sequence.PocBits;
        for (int i = 0; i < negative; i++)
        {
            negativeMagnitude += r.Ue(3) + 1;
            Require(negativeMagnitude < pocModulus, "earlier-picture reference delta exceeds POC modulus");
            if (r.Flag()) used++;
        }
        for (int i = 0; i < positive; i++)
        {
            positiveMagnitude += r.Ue(1) + 1;
            Require(positiveMagnitude < pocModulus && r.Flag(), "unqualified later-picture reference delta or use flag");
            used++;
        }
        Require(used > 0, "inter slice reference set has no used references");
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
    private void ParseSei(ReadOnlySpan<byte> data, bool suffix)
    {
        Require(data.Length > 1 && data.Length <= 65536 && data[^1] == 0x80, "malformed or oversized SEI RBSP");
        int pos = 0;
        while (pos < data.Length - 1)
        {
            int type = ExtendedSeiValue(data[..^1], ref pos), size = ExtendedSeiValue(data[..^1], ref pos);
            Require(size <= data.Length - 1 - pos, "truncated SEI payload");
            var payload = data.Slice(pos, size); pos += size;
            if (type != 1)
            {
                Require(sequence?.TimingHrd == null, "non-timing SEI in NAL-HRD stream");
                otherSeiPayloads++;
            }
            switch (type)
            {
                case 1: // picture timing, Annex D.2.3, only declared NAL HRD and no frame-field/DU fields
                    var hrd = sequence?.TimingHrd;
                    Require(!suffix && hrd != null && !pendingPictureTiming, "undeclared, duplicate or misplaced picture timing SEI");
                    int fieldBits = hrd!.AuCpbDelayBits + hrd.DpbOutputDelayBits;
                    Require(payload.Length == (fieldBits + 7) / 8, "picture timing payload length differs from declared HRD");
                    var timing = new BitReader(payload);
                    timing.U(hrd.AuCpbDelayBits); timing.U(hrd.DpbOutputDelayBits);
                    // No extra extension bytes; if not byte-aligned, require exactly one stop bit and zero padding.
                    timing.PayloadEnd();
                    pendingPictureTiming = true;
                    pictureTimingSeiPayloads++;
                    break;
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
