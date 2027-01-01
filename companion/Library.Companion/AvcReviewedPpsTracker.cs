using System.Security.Cryptography;
using System.Text;

namespace Library.Companion;

/// <summary>Exact PPS replacement/activation evidence; never substitutes for a complete independent decode.</summary>
public sealed record AvcReviewedPpsEvidence(string BaselinePpsSha256, int VariantCount, string VariantSetSha256,
    long Transitions, string TransitionSha256, long VclNals, string ActivePpsSequenceSha256);

// Source-v2 ONLY: same PPS id 0 -> SPS id 0, CABAC, unchanged complete PPS syntax except
// weighted_pred_flag and pic_init_qp_minus26. H.264 7.3.2.2, 7.4.2.2. All other syntax
// including scaling-list presence and signed delta values must be bit-for-bit identical
// after removing these two fields and RBSP trailing alignment. No normalization of other
// equivalent encodings and no guesswork about decoder state.
internal sealed class AvcReviewedPpsTracker : IDisposable
{
    private const int MaxPpsBytes = 65536;
    private const int MaximumVariants = 104; // 2 * 52 legal QP values for 8-bit AVC
    private const long MaximumNals = 20_000_000;
    private readonly string baselineSyntax;
    private readonly byte baselineHeader;
    private readonly IncrementalHash transitionsHash;
    private readonly IncrementalHash activeHash;
    private readonly HashSet<string> variants = new(StringComparer.Ordinal);
    private string active;
    private long transitions, vclNals, ppsNals;
    private bool transitionSinceVcl, failed, complete, disposed;
    private readonly string baselineHash;
    internal AvcReviewedPpsTracker(ReadOnlySpan<byte> baselinePps)
    {
        baselineSyntax = ReviewedSyntax(baselinePps);
        baselineHeader = baselinePps[0];
        baselineHash = Hash(baselinePps); active = baselineHash;
        transitionsHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        activeHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        variants.Add(active); Append(transitionsHash, active);
    }
    private static string Hash(ReadOnlySpan<byte> raw) => Convert.ToHexStringLower(SHA256.HashData(raw));
    private static void Append(IncrementalHash h, string lowercaseSha256) =>
        h.AppendData(Encoding.ASCII.GetBytes(lowercaseSha256 + "\n"));
    private static IOException Refusal(string reason) => new("Reviewed AVC PPS evidence refused: " + reason);
    private static void Require(bool ok, string reason) { if (!ok) throw Refusal(reason); }
    private void EnsureOpen()
    {
        if (complete || failed || disposed) throw new InvalidOperationException("Reviewed PPS tracker is closed or refused.");
    }
    internal void ObservePps(ReadOnlySpan<byte> raw)
    {
        EnsureOpen();
        try
        {
            Require(++ppsNals <= MaximumNals, "PPS count exceeds budget");
            Require(raw.Length is >= 2 and <= MaxPpsBytes && raw[0] == baselineHeader, "PPS NAL header changed");
            string digest = Hash(raw);
            if (digest == active) return; // exact redundant injected config is the only ignored PPS event
            if (!variants.Contains(digest))
            {
                Require(variants.Count < MaximumVariants && ReviewedSyntax(raw) == baselineSyntax,
                    "unreviewed PPS syntax change or variant budget exceeded");
                variants.Add(digest);
            }
            active = digest;
            transitions++;
            transitionSinceVcl = true;
            Append(transitionsHash, active);
        }
        catch { failed = true; throw; }
    }
    internal void ObserveVcl(int ppsId, bool firstSlice)
    {
        EnsureOpen();
        try
        {
            Require(ppsId == 0 && vclNals < MaximumNals, "slice references unreviewed PPS id or exceeds budget");
            Require(firstSlice || (vclNals > 0 && !transitionSinceVcl),
                "PPS changed within a picture or first slice absent");
            Append(activeHash, active);
            vclNals++;
            transitionSinceVcl = false;
        }
        catch { failed = true; throw; }
    }
    /// <summary>
    /// Container path: inspect just the bounded prefix of an exact raw VCL NAL (including header).
    /// Annex-B path independently validates the additional picture-identity fields.
    /// </summary>
    internal bool ObserveVcl(ReadOnlySpan<byte> rawPrefix)
    {
        EnsureOpen();
        try
        {
            Require(rawPrefix.Length >= 2 && (rawPrefix[0] & 0x80) == 0 && (rawPrefix[0] & 31) is 1 or 5,
                "invalid VCL prefix header");
            Span<byte> rbsp = stackalloc byte[63];
            var prefix = rawPrefix[1..Math.Min(64, rawPrefix.Length)];
            int length = Unescape(prefix, rbsp, allowTruncatedPrefix: true);
            var r = new Bits(rbsp[..length]);
            int firstMb = r.Ue(1_000_000), sliceType = r.Ue(9) % 5;
            Require(sliceType is 0 or 1 or 2 && ((rawPrefix[0] & 31) != 5 || sliceType == 2), "unsupported VCL slice type");
            ObserveVcl(r.Ue(255), firstMb == 0);
            return firstMb == 0;
        }
        catch { failed = true; throw; }
    }
    internal AvcReviewedPpsEvidence Complete()
    {
        EnsureOpen();
        try
        {
            Require(vclNals > 0 && !transitionSinceVcl, "no slices or unused trailing PPS transition");
            using var set = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (string digest in variants.OrderBy(v => v, StringComparer.Ordinal)) Append(set, digest);
            complete = true;
            return new(baselineHash, variants.Count, Convert.ToHexStringLower(set.GetHashAndReset()),
                transitions, Convert.ToHexStringLower(transitionsHash.GetHashAndReset()), vclNals,
                Convert.ToHexStringLower(activeHash.GetHashAndReset()));
        }
        catch { failed = true; throw; }
    }
    private static int Unescape(ReadOnlySpan<byte> ebsp, Span<byte> output, bool allowTruncatedPrefix = false)
    {
        int zeros = 0, length = 0;
        for (int i = 0; i < ebsp.Length; i++)
        {
            byte b = ebsp[i];
            if (zeros >= 2)
            {
                if (b == 3)
                {
                    Require(i + 1 < ebsp.Length ? ebsp[i + 1] <= 3 : allowTruncatedPrefix, "invalid emulation-prevention byte");
                    zeros = 0; continue;
                }
                Require(b > 2, "unescaped start-code emulation");
            }
            output[length++] = b;
            zeros = b == 0 ? zeros + 1 : 0;
        }
        return length;
    }
    private ref struct Bits
    {
        private readonly ReadOnlySpan<byte> data;
        internal int Position { get; private set; }
        internal int Remaining => data.Length * 8 - Position;
        internal Bits(ReadOnlySpan<byte> data) => this.data = data;
        internal uint U(int count)
        {
            Require(count >= 0 && count <= 32 && count <= Remaining, "truncated bit field");
            uint value = 0;
            while (count-- > 0)
            {
                value = (value << 1) | (uint)((data[Position >> 3] >> (7 - (Position & 7))) & 1);
                Position++;
            }
            return value;
        }
        internal bool Flag() => U(1) != 0;
        internal int Ue(int maximum = int.MaxValue)
        {
            int leading = 0;
            while (!Flag()) Require(++leading <= 30, "oversized Exp-Golomb field");
            uint value = ((1U << leading) - 1U) + U(leading);
            Require(value <= maximum, "Exp-Golomb field outside qualified range");
            return (int)value;
        }
        internal int Se(int minimum, int maximum)
        {
            int code = Ue(), value = (code & 1) == 1 ? code / 2 + 1 : -(code / 2);
            Require(value >= minimum && value <= maximum, "signed Exp-Golomb field outside qualified range");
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
            Require(Remaining is >= 1 and <= 8 && Flag(), "invalid trailing stop bit");
            while (Remaining > 0) Require(!Flag(), "invalid trailing alignment");
        }
    }
    private static void ScalingList(ref Bits r, int count)
    {
        int last = 8, next = 8;
        for (int i = 0; i < count; i++)
        {
            if (next != 0) next = (last + r.Se(-128, 127) + 256) % 256;
            last = next == 0 ? last : next;
        }
    }
    private static string ReviewedSyntax(ReadOnlySpan<byte> raw)
    {
        Require(raw.Length is >= 2 and <= MaxPpsBytes && (raw[0] & 0x80) == 0 &&
            (raw[0] & 31) == 8 && (raw[0] & 0x60) != 0, "invalid PPS header or length");
        byte[] rbsp = new byte[raw.Length - 1];
        int length = Unescape(raw[1..], rbsp);
        var r = new Bits(rbsp.AsSpan(0, length));
        Require(r.Ue(255) == 0 && r.Ue(31) == 0 && r.Flag(), "PPS id/SPS id not 0 or CABAC absent");
        r.Flag(); // bottom_field_pic_order_in_frame_present_flag
        Require(r.Ue(7) == 0, "slice groups/FMO unsupported");
        r.Ue(31); r.Ue(31);
        int weightedStart = r.Position;
        r.Flag(); // only this flag may vary
        int weightedEnd = r.Position;
        Require(r.U(2) <= 2, "invalid weighted_bipred_idc");
        int qpStart = r.Position;
        r.Se(-26,25); // only this QP field may vary, 8-bit bounds
        int qpEnd = r.Position;
        r.Se(-26,25); r.Se(-12,12); // init_qs and chroma_qp offset remain exact
        r.Flag(); r.Flag(); Require(!r.Flag(), "redundant coded pictures unsupported");
        if (r.MoreRbspData())
        {
            bool transform8 = r.Flag();
            if (r.Flag()) for (int i = 0; i < (transform8 ? 8 : 6); i++) if (r.Flag()) ScalingList(ref r, i < 6 ? 16 : 64);
            r.Se(-12,12); // second chroma offset remains exact
        }
        int syntaxEnd = r.Position;
        r.Trailing();
        // Canonical representation contains ALL original syntax bits except the two explicitly
        // permitted fields and trailing alignment, whose width can change with Exp-Golomb QP length.
        // Segment boundaries are included so no ambiguous concatenation can match.
        var canonical = new StringBuilder(syntaxEnd + 3);
        AddBits(canonical, rbsp, 0, weightedStart); canonical.Append('|');
        AddBits(canonical, rbsp, weightedEnd, qpStart); canonical.Append('|');
        AddBits(canonical, rbsp, qpEnd, syntaxEnd);
        return canonical.ToString();
    }
    private static void AddBits(StringBuilder dest, byte[] bytes, int start, int end)
    {
        for (int i = start; i < end; i++) dest.Append((bytes[i >> 3] & (1 << (7 - (i & 7)))) != 0 ? '1' : '0');
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        transitionsHash.Dispose(); activeHash.Dispose();
    }
}
