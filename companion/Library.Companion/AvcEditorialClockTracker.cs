using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Library.Companion;

/// <summary>Exact coded-picture-order editorial clock evidence (not playback timestamps).</summary>
public sealed record AvcEditorialClockEvidence(string Policy, uint NumUnitsInTick, uint TimeScale, int TimeOffsetBits,
    long Clocks, string SemanticSha256);

internal sealed record AvcEditorialClockTiming(uint NumUnitsInTick, uint TimeScale, int RemovalDelayBits, int OutputDelayBits, int TimeOffsetBits);

// This narrow opt-in recognizes one complete source clock per progressive
// picture only: H.264 Annex D.1.2/D.2.2. It does not claim generic timecode,
// independently preserve editorial clocks in output, or accept opaque SEI.
internal sealed class AvcEditorialClockTracker(AvcEditorialClockTiming timing) : IDisposable
{
    private const long MaximumClocks = 20_000_000;
    private readonly IncrementalHash history = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private byte[]? pending;
    private long clocks;
    private bool closed, failed;
    private static IOException Refuse(string reason) => new("Optional AVC editorial clock proof refused: " + reason);
    private static void Require(bool ok, string reason) { if (!ok) throw Refuse(reason); }
    private void EnsureOpen() { if (closed || failed) throw new InvalidOperationException("Editorial clock tracker is closed or refused."); }

    // The independently walked length-prefixed Matroska path uses this
    // bounded SEI envelope. Other types remain subject to the whole-Annex-B
    // whitelist and exact raw non-config NAL hashes; no type is waived here.
    internal void ObserveSeiNal(ReadOnlySpan<byte> nal)
    {
        EnsureOpen();
        try
        {
            Require(nal.Length is >= 3 and <= 65536 && nal[0] == 6, "invalid SEI header or size");
            var rbsp = new byte[nal.Length - 1];
            int count = 0, zeros = 0;
            for (int i = 1; i < nal.Length; i++)
            {
                var b = nal[i];
                if (zeros == 2)
                {
                    if (b == 3)
                    {
                        Require(i + 1 < nal.Length && nal[i + 1] <= 3, "malformed emulation prevention");
                        zeros = 0; continue;
                    }
                    Require(b > 2, "unescaped start-code emulation");
                }
                rbsp[count++] = b; zeros = b == 0 ? zeros + 1 : 0;
            }
            Require(count > 1 && rbsp[count - 1] == 0x80, "invalid SEI RBSP trailing bits");
            int offset = 0, end = count - 1, messages = 0;
            int Extended()
            {
                int value = 0; byte next;
                do
                {
                    Require(offset < end && value <= 65536 - 255, "truncated SEI header");
                    next = rbsp[offset++]; value += next;
                } while (next == 255);
                return value;
            }
            while (offset < end)
            {
                Require(++messages <= 256, "unbounded SEI message count");
                int type = Extended(), length = Extended();
                Require(length <= end - offset, "truncated SEI payload");
                if (type == 1) ObservePictureTiming(rbsp.AsSpan(offset, length));
                offset += length;
            }
            Require(offset == end && messages > 0, "invalid SEI payload envelope");
        }
        catch { failed = true; throw; }
    }

    internal void ObservePictureTiming(ReadOnlySpan<byte> payload)
    {
        EnsureOpen();
        try
        {
            Require(pending is null && clocks < MaximumClocks, "duplicate pending clock or count limit");
            Require(timing.NumUnitsInTick == 1001 && timing.TimeScale == 48000 && timing.TimeOffsetBits == 24 &&
                timing.RemovalDelayBits is >= 1 and <= 32 && timing.OutputDelayBits is >= 1 and <= 32,
                "unqualified clock timing profile");
            var b = new Bits(payload);
            // Transport/decoder timing is not editorial metadata. The exact
            // bytes remain bound by the original non-config NAL history.
            b.U(timing.RemovalDelayBits); b.U(timing.OutputDelayBits);
            Require(b.U(4) == 0 && b.U(1) == 1, "one progressive frame clock required");
            Require(b.U(2) == 0 && b.U(1) == 1 && b.U(5) == 1 && b.U(1) == 1 &&
                b.U(1) == 1 && b.U(1) == 0, "unsupported clock scan/counting/full/discontinuity/drop flags");
            var frames = b.U(8); var seconds = b.U(6); var minutes = b.U(6); var hours = b.U(5);
            Require(frames < 24 && seconds < 60 && minutes < 60 && hours < 24, "editorial clock value out of range");
            var offset = unchecked((int)(b.U(24) << 8)) >> 8; // H.264 i(v), two's complement
            b.EndPayload();
            // Fixed binary canonical record in coded-picture order: exact
            // semantic flags 0,1,0,1,1,1,1,0 are encoded explicitly, then
            // HH/MM/SS/frame and signed offset big-endian. No arbitrary bytes.
            pending = [0,1,0,1,1,1,1,0,(byte)hours,(byte)minutes,(byte)seconds,(byte)frames,0,0,0,0];
            BinaryPrimitives.WriteInt32BigEndian(pending.AsSpan(12), offset);
        }
        catch { failed = true; throw; }
    }

    internal long Clocks => clocks;
    internal void ObserveVcl(bool firstSlice)
    {
        EnsureOpen();
        try
        {
            if (firstSlice)
            {
                Require(pending is not null && clocks < MaximumClocks, "missing clock for coded picture");
                history.AppendData(pending!);
                clocks++;
                pending = null;
            }
            else Require(pending is null && clocks > 0, "clock inserted between slices");
        }
        catch { failed = true; throw; }
    }
    internal void CheckBoundary()
    {
        EnsureOpen();
        try { Require(pending is null, "unconsumed clock at picture/access-unit boundary"); }
        catch { failed = true; throw; }
    }
    internal AvcEditorialClockEvidence Complete(long pictures)
    {
        CheckBoundary();
        if (pictures <= 0 || clocks != pictures) { failed = true; throw Refuse("clock sequence does not cover all pictures"); }
        closed = true;
        return new(AvcUnspecifiedProofPolicy.OptionalEditorialClockPolicy, timing.NumUnitsInTick, timing.TimeScale,
            timing.TimeOffsetBits, clocks, Convert.ToHexStringLower(history.GetHashAndReset()));
    }
    private ref struct Bits
    {
        readonly ReadOnlySpan<byte> data;
        int pos;
        internal Bits(ReadOnlySpan<byte> data) => this.data = data;
        int Remaining => data.Length * 8 - pos;
        internal uint U(int n)
        {
            Require(n is >= 0 and <= 32 && n <= Remaining, "truncated clock field");
            uint result = 0;
            while (n-- > 0) { result = (result << 1) | (uint)((data[pos / 8] >> (7 - pos % 8)) & 1); pos++; }
            return result;
        }
        internal void EndPayload()
        {
            if (Remaining == 0) return;
            Require(Remaining <= 7 && U(1) == 1, "invalid clock payload alignment or trailing bytes");
            while (Remaining > 0) Require(U(1) == 0, "invalid clock payload alignment");
        }
    }
    public void Dispose() { closed = true; history.Dispose(); }
}
