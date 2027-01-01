using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Library.Companion;

/// <summary>Exact bounded Annex-B structural evidence, not a decoder or a claim about actual colorimetry.</summary>
public sealed record AvcBitstreamProof(string AnnexBSha256, long Bytes, long Nals, long Sps, long Pps, long Pictures,
    long Sei, string ParameterSetSha256, string RangeEvidence, string ColourTripletEvidence, int Width, int Height,
    string SpsSha256, string PpsSha256, long NonConfigNals, string NonConfigNalSha256);

// Narrow AVC baseline/main/high 8-bit progressive 4:2:0 evidence. This parser checks
// the complete Annex-B stream and the syntax carrying colour/SEI signaling; the
// caller MUST also compare its picture count with a complete independent decode.
// It intentionally does not implement entropy decoding of VCL macroblocks.
internal sealed class AvcUnspecifiedColourScanner : Stream
{
    private const int MaximumNalBytes = 16 * 1024 * 1024;
    private const long MaximumNals = 20_000_000;
    private readonly long maximumBytes;
    private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly IncrementalHash nonConfigHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly MemoryStream nal = new();
    private bool started, completed, failed, ended;
    private int pendingZeros;
    private long bytes, nals, spsCount, ppsCount, pictures, seiCount, nonConfigNals;
    private Sequence? sequence;
    private PictureParameters? pictureParameters;
    private byte[]? spsBytes, ppsBytes;
    private readonly byte[]? reviewedBaselineSps, reviewedBaselinePps;
    private readonly PictureParameters? reviewedBaselinePictureParameters;
    private readonly AvcReviewedPpsTracker? reviewedPps;
    private AvcReviewedPpsEvidence? reviewedPpsEvidence;
    private readonly AvcEditorialClockTracker? editorialClocks;
    private AvcEditorialClockEvidence? editorialClockEvidence;
    private PictureIdentity? identity;
    private int lastMb = -1;
    private bool needsIdr = true;
    private sealed record Hrd(int CpbCount, int InitialDelayBits, int RemovalDelayBits, int OutputDelayBits, int TimeOffsetBits);
    private sealed record Sequence(int Id, int Width, int Height, int MaxMacroblocks, int FrameNumBits, int PocType,
        int PocBits, bool DeltaAlwaysZero, string RangeEvidence, string ColourEvidence, Hrd? NalHrd, Hrd? VclHrd, bool PicStruct, uint NumUnitsInTick, uint TimeScale, bool FixedFrameRate);
    private sealed record PictureParameters(int Id, int SpsId, bool BottomFieldPocPresent, bool Cabac);
    private sealed record PictureIdentity(int FrameNum, bool Idr, int IdrId, int RefClass, int Poc, int Delta0, int Delta1);
    private static IOException Refusal(string reason) => new("Unspecified-colour AVC evidence refused: " + reason);
    private static void Require(bool ok, string reason) { if (!ok) throw Refusal(reason); }

    internal AvcUnspecifiedColourScanner(long maximumBytes)
    {
        if (maximumBytes <= 0 || maximumBytes > 200L * 1024 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        this.maximumBytes = maximumBytes;
    }
    /// <summary>Separate source-v2 opt-in. Strict source-v1 constructor remains unchanged.</summary>
    internal AvcUnspecifiedColourScanner(long maximumBytes, ReadOnlySpan<byte> baselineSps, ReadOnlySpan<byte> baselinePps, bool allowOptionalEditorialClocks = false)
        : this(maximumBytes)
    {
        Require(baselineSps.Length is >= 2 and <= 65536 && baselinePps.Length is >= 2 and <= 65536,
            "invalid reviewed baseline parameter set lengths");
        reviewedBaselineSps = baselineSps.ToArray();
        reviewedBaselinePps = baselinePps.ToArray();
        // Validate the exact avcC baseline independently before observing any
        // Annex-B NAL. The tracker starts in this reviewed PPS state even when
        // the converter encounters an in-band replacement and injects no
        // baseline PPS. Do not expose decoded configuration until actual
        // in-band SPS/PPS have been observed (same ordering gate as v1).
        var baselineSequence = ParseSps(BaselineRbsp(reviewedBaselineSps, 7));
        reviewedBaselinePictureParameters = ParsePps(BaselineRbsp(reviewedBaselinePps, 8), baselineSequence);
        reviewedPps = new AvcReviewedPpsTracker(reviewedBaselinePps);
        if (allowOptionalEditorialClocks) editorialClocks = new AvcEditorialClockTracker(EditorialClockTiming(baselineSequence));
    }
    private static byte[] BaselineRbsp(ReadOnlySpan<byte> nal, int type)
    {
        byte header = nal[0];
        Require((header & 0x80) == 0 && (header & 31) == type && (header & 0x60) != 0,
            "invalid reviewed baseline NAL header");
        var rbsp = new byte[nal.Length - 1];
        return rbsp[..Unescape(nal[1..], rbsp, false)];
    }
    internal AvcReviewedPpsEvidence GetReviewedPpsEvidence()
    {
        if (!completed || failed || reviewedPpsEvidence == null)
            throw new InvalidOperationException("Reviewed PPS evidence requires a successfully completed opt-in scanner.");
        return reviewedPpsEvidence;
    }
    internal AvcEditorialClockEvidence GetEditorialClockEvidence()
    {
        if (!completed || failed || editorialClockEvidence is null)
            throw new InvalidOperationException("Editorial clock evidence requires completed approved source-v2 analysis.");
        return editorialClockEvidence;
    }
    internal static AvcEditorialClockTiming EditorialClockTiming(ReadOnlySpan<byte> baselineSps) =>
        EditorialClockTiming(ParseSps(BaselineRbsp(baselineSps, 7)));
    private static AvcEditorialClockTiming EditorialClockTiming(Sequence sequence)
    {
        var hrd = sequence.NalHrd ?? sequence.VclHrd;
        Require(sequence.PicStruct && sequence.FixedFrameRate && sequence.NumUnitsInTick == 1001 &&
            sequence.TimeScale == 48000 && hrd is not null && hrd.TimeOffsetBits == 24,
            "optional editorial clock requires fixed progressive 1001/48000 VUI and HRD signed 24-bit offset");
        return new(sequence.NumUnitsInTick, sequence.TimeScale, hrd!.RemovalDelayBits, hrd.OutputDelayBits, hrd.TimeOffsetBits);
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
    internal AvcBitstreamProof Complete()
    {
        if (completed || failed) throw new InvalidOperationException("Scanner is closed or refused.");
        try
        {
            Require(started, "missing start code");
            ConsumeNal(); // Annex B trailing_zero_8bits are hashed but not part of the final NAL.
            Require(sequence != null && pictureParameters != null && pictures > 0 && spsBytes != null && ppsBytes != null,
                "missing SPS/PPS or coded picture");
            reviewedPpsEvidence = reviewedPps?.Complete();
            editorialClockEvidence = editorialClocks?.Complete(pictures);
            completed = true;
            using var sets = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            sets.AppendData(spsBytes!); sets.AppendData(ppsBytes!);
            return new(Convert.ToHexStringLower(hash.GetHashAndReset()), bytes, nals, spsCount, ppsCount, pictures, seiCount,
                Convert.ToHexStringLower(sets.GetHashAndReset()), sequence!.RangeEvidence, sequence.ColourEvidence, sequence.Width, sequence.Height,
                Convert.ToHexStringLower(SHA256.HashData(spsBytes!)), Convert.ToHexStringLower(SHA256.HashData(ppsBytes!)), nonConfigNals, Convert.ToHexStringLower(nonConfigHash.GetHashAndReset()));
        }
        catch { failed = true; throw; }
    }
    private void ConsumeNal()
    {
        Require(nal.Length > 0 && ++nals <= MaximumNals, "empty NAL or NAL-count budget exceeded");
        var raw = nal.GetBuffer().AsSpan(0, checked((int)nal.Length));
        var header = raw[0];
        Require((header & 0x80) == 0, "forbidden_zero_bit set");
        int type = header & 31, reference = (header >> 5) & 3;
        Require(type is 1 or 5 or 6 or 7 or 8 or 9 or 10 or 11 or 12, $"unsupported NAL type {type}");
        Require(type is not (5 or 7 or 8) || reference != 0, "invalid reference indicator");
        Require(type is not (6 or 9 or 10 or 11 or 12) || reference == 0, "unexpected non-VCL reference indicator");
        var rented = ArrayPool<byte>.Shared.Rent(Math.Max(1, raw.Length - 1));
        try
        {
            int length = Unescape(raw[1..], rented, type is 1 or 5 && pictureParameters?.Cabac == true);
            var rbsp = rented.AsSpan(0, length);
            if (type is 7 or 8) Require(raw.Length <= 65536, "parameter set exceeds strict size budget");
            switch (type)
            {
                case 7:
                    Require(spsBytes == null || raw.SequenceEqual(spsBytes), "non-identical SPS encountered");
                    if (reviewedBaselineSps != null) Require(raw.SequenceEqual(reviewedBaselineSps), "SPS differs from reviewed avcC baseline");
                    if (spsBytes == null) { sequence = ParseSps(rbsp); spsBytes = raw.ToArray(); }
                    spsCount++;
                    break;
                case 8:
                    Require(sequence != null, "PPS before SPS");
                    if (reviewedPps == null)
                    {
                        Require(ppsBytes == null || raw.SequenceEqual(ppsBytes), "non-identical PPS encountered");
                        if (ppsBytes == null) { pictureParameters = ParsePps(rbsp, sequence!); ppsBytes = raw.ToArray(); }
                    }
                    else
                    {
                        reviewedPps.ObservePps(raw);
                        if (ppsBytes == null)
                        {
                            // The first in-band PPS need not equal avcC. Its
                            // complete syntax must still be accepted by the
                            // already-seeded tracker, and only the reviewed
                            // baseline contributes to the core proof hash.
                            pictureParameters = reviewedBaselinePictureParameters!;
                            ppsBytes = reviewedBaselinePps!;
                        }
                        // Tracker proves the complete immutable slice-prefix semantics (including PPS id,
                        // CABAC and bottom field order) across all allowed replacements.
                    }
                    ppsCount++;
                    break;
                case 1: case 5:
                    ParseSlice(rbsp, type == 5, reference);
                    break;
                case 6:
                    ParseSei(rbsp); seiCount++;
                    break;
                case 9:
                    Require(rbsp.Length == 1 && (rbsp[0] & 31) == 0x10, "malformed access-unit delimiter");
                    editorialClocks?.CheckBoundary();
                    break;
                case 10:
                    Require(rbsp.Length == 0 && pictures > 0, "malformed end-of-sequence");
                    editorialClocks?.CheckBoundary();
                    // EOS marks sequence termination. If another coded sequence follows it must begin with an IDR.
                    needsIdr = true; identity = null; lastMb = -1;
                    break;
                case 11:
                    Require(rbsp.Length == 0 && pictures > 0, "malformed end-of-stream");
                    editorialClocks?.CheckBoundary();
                    ended = true; break;
                case 12:
                    Require(rbsp.Length > 0 && rbsp[^1] == 0x80, "malformed filler RBSP");
                    foreach (var b in rbsp[..^1]) Require(b == 0xff, "non-filler payload");
                    break;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(rented); }
        // Bind every non-configuration NAL to the independently parsed AVCC sequence.
        // Only byte-identical validated SPS/PPS may have been injected by the bitstream filter.
        if (type is not (7 or 8))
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
                    // H.264 §7.4.1.1 permits a final 00 00 03 sequence for CABAC zero-word padding.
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
    private static void ScalingList(ref BitReader r, int count)
    {
        int last = 8, next = 8;
        for (int i = 0; i < count; i++)
        {
            if (next != 0) next = (last + r.Se(-128, 127) + 256) % 256;
            last = next == 0 ? last : next;
        }
    }
    private static Sequence ParseSps(ReadOnlySpan<byte> data)
    {
        var r = new BitReader(data);
        uint profile = r.U(8), constraints = r.U(8), level = r.U(8);
        Require(profile is 66 or 77 or 100 && (constraints & 3) == 0 && level is >= 9 and <= 62, "unsupported AVC profile/level or reserved SPS bits");
        int spsId = r.Ue(31);
        if (profile == 100)
        {
            Require(r.Ue(3) == 1 && r.Ue(6) == 0 && r.Ue(6) == 0, "requires 8-bit 4:2:0 chroma");
            Require(!r.Flag(), "transform bypass not qualified");
            if (r.Flag()) for (int i = 0; i < 8; i++) if (r.Flag()) ScalingList(ref r, i < 6 ? 16 : 64);
        }
        int frameNumBits = r.Ue(12) + 4, pocType = r.Ue(2), pocBits = 0;
        bool deltaAlwaysZero = false;
        if (pocType == 0) pocBits = r.Ue(12) + 4;
        else if (pocType == 1)
        {
            deltaAlwaysZero = r.Flag(); r.Se(); r.Se();
            for (int i = 0, count = r.Ue(255); i < count; i++) r.Se();
        }
        r.Ue(16); // max_num_ref_frames
        Require(!r.Flag(), "gaps in frame numbers not qualified");
        int mbw = r.Ue(119) + 1, mbh = r.Ue(67) + 1;
        Require(r.Flag(), "interlaced/field coding not qualified");
        r.Flag(); // direct_8x8_inference_flag
        int width = mbw * 16, height = mbh * 16;
        if (r.Flag())
        {
            int left = r.Ue(960), right = r.Ue(960), top = r.Ue(540), bottom = r.Ue(540);
            width -= 2 * (left + right); height -= 2 * (top + bottom);
        }
        Require(width is >= 16 and <= 1920 && height is >= 16 and <= 1080 && (width & 1) == 0 && (height & 1) == 0, "invalid/unsupported cropped dimensions");
        string range = "inferred-limited", colour = "omitted-unspecified";
        Hrd? nalHrd = null, vclHrd = null; bool picStruct = false, fixedFrameRate = false;
        uint numUnitsInTick = 0, timeScale = 0;
        if (r.Flag()) // vui_parameters_present_flag
        {
            if (r.Flag())
            {
                uint idc = r.U(8);
                Require(idc <= 16 || idc == 255, "reserved aspect-ratio idc");
                if (idc == 255) Require(r.U(16) > 0 && r.U(16) > 0, "invalid extended SAR");
            }
            if (r.Flag()) r.Flag(); // overscan
            if (r.Flag()) // video_signal_type_present_flag
            {
                Require(r.U(3) <= 5 && !r.Flag(), "reserved video format or explicit full range");
                range = "explicit-limited";
                if (r.Flag())
                {
                    Require(r.U(8) == 2 && r.U(8) == 2 && r.U(8) == 2, "colour triplet is not wholly unspecified (code 2)");
                    colour = "explicit-unspecified";
                }
            }
            if (r.Flag()) { r.Ue(5); r.Ue(5); }
            if (r.Flag())
            {
                numUnitsInTick = r.U(32);
                // Preserve existing short-circuit refusal on invalid timing.
                Require(numUnitsInTick > 0, "invalid VUI timing");
                timeScale = r.U(32);
                Require(timeScale > 0, "invalid VUI timing");
                fixedFrameRate = r.Flag();
            }
            if (r.Flag()) nalHrd = ParseHrd(ref r);
            if (r.Flag()) vclHrd = ParseHrd(ref r);
            if (nalHrd != null || vclHrd != null) r.Flag();
            if (nalHrd != null && vclHrd != null)
                Require(nalHrd.RemovalDelayBits == vclHrd.RemovalDelayBits && nalHrd.OutputDelayBits == vclHrd.OutputDelayBits && nalHrd.TimeOffsetBits == vclHrd.TimeOffsetBits,
                    "inconsistent NAL/VCL HRD timing fields");
            picStruct = r.Flag();
            if (r.Flag())
            {
                r.Flag(); r.Ue(16); r.Ue(16); r.Ue(16); r.Ue(16);
                int reorder = r.Ue(16), buffering = r.Ue(16);
                Require(reorder <= buffering, "invalid VUI decoding buffer restriction");
            }
        }
        r.Trailing();
        return new(spsId, width, height, mbw * mbh, frameNumBits, pocType, pocBits, deltaAlwaysZero, range, colour, nalHrd, vclHrd, picStruct, numUnitsInTick, timeScale, fixedFrameRate);
    }
    private static Hrd ParseHrd(ref BitReader r)
    {
        int count = r.Ue(31) + 1; r.U(4); r.U(4);
        for (int i = 0; i < count; i++) { r.Ue(); r.Ue(); r.Flag(); }
        return new(count, (int)r.U(5) + 1, (int)r.U(5) + 1, (int)r.U(5) + 1, (int)r.U(5));
    }
    private static PictureParameters ParsePps(ReadOnlySpan<byte> data, Sequence s)
    {
        var r = new BitReader(data);
        int id = r.Ue(255), sps = r.Ue(31);
        Require(sps == s.Id, "PPS references absent SPS");
        bool cabac = r.Flag(); bool bottom = r.Flag();
        Require(r.Ue(7) == 0, "slice groups/FMO not qualified");
        r.Ue(31); r.Ue(31); r.Flag(); Require(r.U(2) <= 2, "invalid weighted bipred idc");
        r.Se(-26, 25); r.Se(-26, 25); r.Se(-12, 12);
        r.Flag(); r.Flag(); Require(!r.Flag(), "redundant coded pictures not qualified");
        if (r.MoreRbspData())
        {
            bool transform8 = r.Flag();
            if (r.Flag()) for (int i = 0; i < (transform8 ? 8 : 6); i++) if (r.Flag()) ScalingList(ref r, i < 6 ? 16 : 64);
            r.Se(-12, 12);
        }
        r.Trailing(); return new(id, sps, bottom, cabac);
    }
    private void ParseSlice(ReadOnlySpan<byte> data, bool idr, int reference)
    {
        Require(sequence != null && pictureParameters != null, "slice before SPS/PPS");
        var s = sequence!; var p = pictureParameters!; var r = new BitReader(data);
        int mb = r.Ue(s.MaxMacroblocks - 1), sliceType = r.Ue(9) % 5;
        Require(sliceType is 0 or 1 or 2 && (!idr || sliceType == 2), "unsupported slice type");
        int ppsId = r.Ue(255);
        Require(ppsId == p.Id, "slice references absent PPS");
        int frameNum = (int)r.U(s.FrameNumBits), idrId = idr ? r.Ue(65535) : -1;
        int poc = 0, delta0 = 0, delta1 = 0;
        if (s.PocType == 0)
        {
            poc = (int)r.U(s.PocBits);
            if (p.BottomFieldPocPresent) delta0 = r.Se();
        }
        else if (s.PocType == 1 && !s.DeltaAlwaysZero)
        {
            delta0 = r.Se(); if (p.BottomFieldPocPresent) delta1 = r.Se();
        }
        Require(r.Remaining > 0, "truncated slice prefix");
        var current = new PictureIdentity(frameNum, idr, idrId, reference == 0 ? 0 : 1, poc, delta0, delta1);
        if (mb == 0)
        {
            Require(!needsIdr || idr, "sequence did not begin with IDR");
            Require(identity == null || current != identity || idr, "ambiguous duplicate picture start");
            identity = current; lastMb = 0; pictures++; needsIdr = false;
        }
        else
        {
            Require(!needsIdr && identity == current && mb > lastMb, "slice does not belong to current ordered picture");
            lastMb = mb;
        }
        reviewedPps?.ObserveVcl(ppsId, mb == 0);
        editorialClocks?.ObserveVcl(mb == 0);
    }
    private void ParseSei(ReadOnlySpan<byte> data)
    {
        Require(data.Length > 1 && data[^1] == 0x80, "invalid SEI trailing bits");
        int offset = 0, payloads = 0, end = data.Length - 1;
        while (offset < end)
        {
            Require(++payloads <= 256, "too many SEI messages");
            int type = ReadExtended(data, ref offset, end), size = ReadExtended(data, ref offset, end);
            Require(size <= end - offset, "truncated SEI payload");
            var payload = data.Slice(offset, size); offset += size;
            switch (type)
            {
                case 0: // Buffering period: parsed against the already proved SPS.
                    Require(sequence != null, "buffering period before SPS");
                    var buffer = new BitReader(payload);
                    Require(buffer.Ue(31) == sequence!.Id && (sequence.NalHrd != null || sequence.VclHrd != null), "unbound buffering-period SPS/HRD");
                    foreach (var hrd in new[] { sequence.NalHrd, sequence.VclHrd })
                        if (hrd != null) for (int i = 0; i < hrd.CpbCount; i++) { buffer.U(hrd.InitialDelayBits); buffer.U(hrd.InitialDelayBits); }
                    buffer.PayloadEnd(); break;
                case 1: // Strict default; exact clock grammar only through approved source-v2 tracker.
                    Require(sequence != null, "picture timing before SPS");
                    if (editorialClocks is not null) { editorialClocks.ObservePictureTiming(payload); break; }
                    var timing = new BitReader(payload); var delays = sequence!.NalHrd ?? sequence.VclHrd;
                    if (delays != null) { timing.U(delays.RemovalDelayBits); timing.U(delays.OutputDelayBits); }
                    if (sequence.PicStruct) Require(timing.U(4) == 0 && !timing.Flag(), "non-frame picture structure or unqualified timestamp");
                    timing.PayloadEnd(); break;
                case 3: // Filler payload, every octet is FF.
                    foreach (var b in payload) Require(b == 0xff, "invalid SEI filler");
                    break;
                case 5: // x264's conventional printable encoder-options signature only.
                    Require(KnownX264Signature(payload), "unrecognized unregistered SEI payload");
                    break;
                case 6: // Recovery point syntax, no switching slice group.
                    var recovery = new BitReader(payload);
                    recovery.Ue(); recovery.Flag(); recovery.Flag();
                    Require(recovery.U(2) == 0, "unqualified recovery-point slice group");
                    recovery.PayloadEnd(); break;
                default: throw Refusal($"unqualified SEI payload type {type}"); // includes HDR/WCG, registered T.35 and unknown vendor metadata
            }
        }
        Require(offset == end && payloads > 0, "incomplete SEI payload sequence");
    }
    private static int ReadExtended(ReadOnlySpan<byte> data, ref int offset, int end)
    {
        int value = 0;
        byte next;
        do
        {
            Require(offset < end && value <= MaximumNalBytes - 255, "truncated or oversized SEI field");
            next = data[offset++]; value += next;
        } while (next == 0xff);
        return value;
    }
    // The conventional x264 UUID is not enough by itself. Accept only the
    // canonical encoder-options record, with known option names and bounded
    // printable token values. Do not allow arbitrary ASCII or binary user data.
    private static readonly HashSet<string> X264Options = new(StringComparer.Ordinal)
    {
        "cabac", "ref", "deblock", "analyse", "me", "subme", "psy", "psy_rd", "mixed_ref", "me_range", "chroma_me",
        "trellis", "8x8dct", "cqm", "deadzone", "fast_pskip", "chroma_qp_offset", "threads", "lookahead_threads", "sliced_threads",
        "slices", "slices_max", "slice_max_size", "slice_max_mbs", "slice_min_mbs", "nr", "decimate", "interlaced", "bluray_compat",
        "constrained_intra", "bframes", "b_pyramid", "b_adapt", "b_bias", "direct", "weightb", "open_gop", "weightp", "keyint",
        "keyint_min", "scenecut", "intra_refresh", "rc_lookahead", "rc", "mbtree", "crf", "bitrate", "ratetol", "qcomp", "qp",
        "qpmin", "qpmax", "qpstep", "cplxblur", "qblur", "vbv_maxrate", "vbv_bufsize", "crf_max", "nal_hrd", "filler", "aud",
        "ip_ratio", "pb_ratio", "aq", "pass", "sync_lookahead", "pic_struct", "fake_interlaced", "stitchable", "fast_pskip"
    };
    private static bool KnownX264Signature(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> uuid = [0xdc, 0x45, 0xe9, 0xbd, 0xe6, 0xd9, 0x48, 0xb7, 0x96, 0x2c, 0xd8, 0x20, 0xd9, 0x23, 0xee, 0xef];
        if (data.Length is < 100 or > 4096 || !data[..16].SequenceEqual(uuid) || data[^1] != 0) return false;
        foreach (var b in data[16..^1]) if (b is < 0x20 or > 0x7e) return false;
        string signature = Encoding.ASCII.GetString(data[16..^1]);
        if (new[] { "hdr", "dolby", "mastering", "smpte", "t35", "dovi" }.Any(x => signature.Contains(x, StringComparison.OrdinalIgnoreCase))) return false;
        const string prefix = "x264 - core ", marker = " - H.264/MPEG-4 AVC codec - Copyleft 2003-";
        if (!signature.StartsWith(prefix, StringComparison.Ordinal)) return false;
        int separator = signature.IndexOf(marker, StringComparison.Ordinal);
        if (separator <= prefix.Length) return false;
        string revision = signature[prefix.Length..separator];
        if (!System.Text.RegularExpressions.Regex.IsMatch(revision, @"^[0-9]{1,4}(?: r[0-9]{1,8}M?(?: [a-fA-F0-9]{5,40}M?)?)?$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))) return false;
        string tail = signature[(separator + marker.Length)..];
        if (tail.Length < 4 || !int.TryParse(tail[..4], out int year) || year is < 2003 or > 2099) return false;
        tail = tail[4..];
        const string http = " - http://www.videolan.org/x264.html - options: ";
        const string https = " - https://www.videolan.org/x264.html - options: ";
        if (tail.StartsWith(http, StringComparison.Ordinal)) tail = tail[http.Length..];
        else if (tail.StartsWith(https, StringComparison.Ordinal)) tail = tail[https.Length..];
        else return false;
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string token in tail.Split(' '))
        {
            int equals = token.IndexOf('=');
            if (equals <= 0 || token.Length > 160 || !X264Options.Contains(token[..equals]) || equals == token.Length - 1) return false;
            string value = token[(equals + 1)..];
            if (!value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or ':' or ',' or '+' or '-' or '_' or '/') || !options.TryAdd(token[..equals], value)) return false;
        }
        return options.TryGetValue("cabac", out var cabac) && cabac is "0" or "1" &&
            options.TryGetValue("threads", out var threads) && int.TryParse(threads, out var threadCount) && threadCount is >= 1 and <= 256 &&
            options.TryGetValue("ref", out var references) && int.TryParse(references, out var referenceCount) && referenceCount is >= 1 and <= 16 &&
            options.TryGetValue("interlaced", out var interlaced) && interlaced == "0" &&
            options.TryGetValue("rc", out var rc) && rc is "crf" or "cqp" or "abr" or "2pass" or "cbr";
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { hash.Dispose(); nonConfigHash.Dispose(); nal.Dispose(); reviewedPps?.Dispose(); editorialClocks?.Dispose(); }
        base.Dispose(disposing);
    }
}
