using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Library.Execution;

namespace Library.Companion;

// Bounded observation of one exact side of the DTS diagnostic. Internal-only:
// caller owns continuously pinned handles and independently obtained strict raw
// copied-track evidence. Streaming is necessary for a reserved exclusive output
// handle; native packet and frame probes run sequentially, never sharing cursors.
internal sealed record DtsSequentialSideEvidence(
    bool Candidate, DtsTrackObservation Track, Rf20StreamProof RawPackets,
    string PacketSemanticSha256, string PacketPtsSha256, string AudioFrameSemanticSha256, string FramePtsSha256,
    long Packets, long AudioFrames, long Duration10ms, long Duration11ms,
    long PtsDelta10ms, long PtsDelta11ms, long PtsDelta12ms,
    string FirstTimestamp, string LastTimestamp, string FirstFrameTimestamp, string LastFrameTimestamp,
    long SamplesPerChannel);

internal sealed class DtsSequentialSideBuilder : IDisposable
{
    readonly DtsTrackObservation track;
    readonly Rf20StreamProof strictRaw;
    readonly bool candidate;
    readonly IncrementalHash raw = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    readonly IncrementalHash packets = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    readonly IncrementalHash frames = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    readonly Timeline packetPts = new(), framePts = new();
    bool complete, failed, disposed;
    long tens, elevens;

    internal DtsSequentialSideBuilder(DtsTrackObservation track, Rf20StreamProof strictRaw, bool candidate)
    {
        this.track = track;
        this.strictRaw = strictRaw;
        this.candidate = candidate;
        try
        {
            DtsSequentialNormalizationProof.ValidateTrack(track, candidate);
            DtsSequentialNormalizationProof.Require(strictRaw.Index >= 0 &&
                strictRaw.Count is > 0 and <= DtsSequentialNormalizationProof.MaximumRows, "strict copied-track packet count/index outside bound");
            ExecutionContract.Hash(strictRaw.Sha256);
        }
        catch { Dispose(); throw; }
    }

    void EnsureOpen()
    {
        if (complete || failed || disposed) throw new InvalidOperationException("DTS sequential evidence collector closed or refused.");
    }
    internal void ObservePacket(DtsPacketRow row)
    {
        EnsureOpen();
        try
        {
            DtsSequentialNormalizationProof.Require(packetPts.Count < strictRaw.Count, "packet count exceeds strict evidence");
            DtsSequentialNormalizationProof.Require(row.Dts == row.Pts, "audio packet PTS/DTS differs");
            packetPts.Observe(row.Pts);
            DtsSequentialNormalizationProof.Require(candidate ? row.Duration == "0.010000" :
                row.Duration is "0.010000" or "0.011000", "duration outside exact observed normalization");
            if (row.Duration == "0.010000") tens++; else elevens++;
            DtsSequentialNormalizationProof.Require(row.Size is { Length: <= 8 } &&
                long.TryParse(row.Size, NumberStyles.None, CultureInfo.InvariantCulture, out long size) &&
                size > 0 && size <= 64L * 1024 * 1024 && size.ToString(CultureInfo.InvariantCulture) == row.Size &&
                row.PayloadHash is { Length: 71 } && row.PayloadHash.StartsWith("SHA256:", StringComparison.Ordinal),
                "copied audio payload outside exact syntax");
            ExecutionContract.Hash(row.PayloadHash[7..]);
            DtsSequentialNormalizationProof.Require(row.Flags == "K__" && row.SideData is { Length: 0 },
                "packet flags or side data changed");
            // Exact PR15 raw/semantic digest grammars; only duration omitted from
            // the separate normalized packet digest, never from raw evidence.
            DtsSequentialNormalizationProof.Append(raw, row.Pts, row.Dts, row.Duration, row.Size, row.PayloadHash);
            DtsSequentialNormalizationProof.Append(packets, row.Pts, row.Dts, row.Size, row.PayloadHash, row.Flags, "no-packet-side-data");
        }
        catch { failed = true; throw; }
    }
    internal void ObserveFrame(DtsFrameRow row)
    {
        EnsureOpen();
        try
        {
            DtsSequentialNormalizationProof.Require(framePts.Count < strictRaw.Count, "audio frame count exceeds strict evidence");
            DtsSequentialNormalizationProof.Require(row.Dts == row.Pts && row.BestEffort == row.Pts && row.Samples == 512 &&
                row.SampleFormat == track.SampleFormat && row.Channels == 6 && row.ChannelLayout == "5.1(side)" &&
                row.SideData is { Length: 1 } && row.SideData[0] == "AVMatrixEncoding", "decoded audio frame differs");
            framePts.Observe(row.Pts);
            DtsSequentialNormalizationProof.Append(frames, row.Pts, row.Dts, row.BestEffort,
                row.Samples.ToString(CultureInfo.InvariantCulture), row.SampleFormat, row.Channels.ToString(CultureInfo.InvariantCulture),
                row.ChannelLayout, string.Join(',', row.SideData));
        }
        catch { failed = true; throw; }
    }
    internal DtsSequentialSideEvidence Complete()
    {
        EnsureOpen();
        try
        {
            DtsSequentialNormalizationProof.Require(packetPts.Count == strictRaw.Count && framePts.Count == strictRaw.Count,
                "missing/extra audio evidence");
            string rawSha = DtsSequentialNormalizationProof.Finish(raw);
            DtsSequentialNormalizationProof.Require(rawSha == strictRaw.Sha256, "raw packet digest not the strict copied-track evidence");
            string packetPtsSha = packetPts.Finish(), framePtsSha = framePts.Finish();
            var result = new DtsSequentialSideEvidence(candidate, track, new(strictRaw.Index, packetPts.Count, rawSha),
                DtsSequentialNormalizationProof.Finish(packets), packetPtsSha,
                DtsSequentialNormalizationProof.Finish(frames), framePtsSha, packetPts.Count, framePts.Count,
                tens, elevens, packetPts.Tens, packetPts.Elevens, packetPts.Twelves,
                packetPts.First!, packetPts.Last!, framePts.First!, framePts.Last!, checked(framePts.Count * 512));
            DtsSequentialNormalizationProof.ValidateSide(result, candidate);
            DtsSequentialNormalizationProof.Require(packetPts.Tens == framePts.Tens && packetPts.Elevens == framePts.Elevens &&
                packetPts.Twelves == framePts.Twelves, "packet/frame cadence differs");
            complete = true;
            return result;
        }
        catch { failed = true; throw; }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        raw.Dispose(); packets.Dispose(); frames.Dispose(); packetPts.Dispose(); framePts.Dispose();
    }

    sealed class Timeline : IDisposable
    {
        readonly IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long? previous;
        internal long Count { get; private set; }
        internal long Tens { get; private set; }
        internal long Elevens { get; private set; }
        internal long Twelves { get; private set; }
        internal string? First { get; private set; }
        internal string? Last { get; private set; }
        internal void Observe(string value)
        {
            long pts = DtsSequentialNormalizationProof.Timestamp(value);
            if (previous is long prior)
            {
                switch (pts - prior)
                {
                    case 10: Tens++; break;
                    case 11: Elevens++; break;
                    case 12: Twelves++; break;
                    default: throw new IOException("DTS duration diagnostic refused: packet cadence outside exact observed 10/11/12ms steps");
                }
            }
            DtsSequentialNormalizationProof.Append(digest, value);
            previous = pts; First ??= value; Last = value; Count++;
        }
        internal string Finish() => DtsSequentialNormalizationProof.Finish(digest);
        public void Dispose() => digest.Dispose();
    }
}

// Separate pure comparator for bounded sequential observations. Its accepted
// per-side row syntax, hash framing, review, raw track envelope, cross-side
// equality and emitted diagnostic are identical to the PR15 pairwise comparator.
// PTS hashes are additional internal bridge evidence, never a timestamp tolerance.
// No media access and no execution or archive eligibility.
internal static class DtsSequentialNormalizationProof
{
    internal const long MaximumRows = 20_000_000;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    internal static void Require(bool pass, string message)
    { if (!pass) throw new IOException("DTS duration diagnostic refused: " + message); }

    internal static void ValidateTrack(DtsTrackObservation track, bool candidate)
    {
        Require(track.TrackNumber > 0 && track.StreamIndex >= 0 && track.CodecId == "A_DTS" &&
            track.CodecName == "dts" && track.Profile == "DTS-HD MA" && track.SampleRate == 48000 &&
            track.Channels == 6 && track.ChannelLayout == "5.1(side)" && track.SampleFormat == "s32p" &&
            track.TimeBase == "1/1000", (candidate ? "candidate" : "source") + " DTS-HD MA codec/inventory profile differs");
        ExecutionContract.Hash(track.RawMetadataSha256);
        Require(track.TimestampScale == 1000000 && track.ExplicitTimestampScale,
            (candidate ? "candidate" : "source") + " explicit 1ms TimestampScale required");
        if (candidate)
        {
            Require(track.DefaultDuration is null, "candidate DefaultDuration omission required");
            Require(track.FlagLacing == 0, "candidate explicit disabled lacing required");
        }
        else
        {
            Require(track.DefaultDuration == 10666667, "source DefaultDuration 10666667ns required");
            Require(track.FlagLacing is null or 1, "source default/permitted lacing required");
        }
    }
    internal static void ValidateSide(DtsSequentialSideEvidence side, bool candidate)
    {
        Require(side.Candidate == candidate, "wrong source/candidate sequential evidence side");
        ValidateTrack(side.Track, candidate);
        long count = side.Packets;
        Require(count is > 0 and <= MaximumRows && side.AudioFrames == count && side.RawPackets.Count == count &&
            side.RawPackets.Index >= 0 && side.SamplesPerChannel == checked(count * 512), "missing/extra audio evidence");
        foreach (string hash in new[] { side.RawPackets.Sha256, side.PacketSemanticSha256, side.PacketPtsSha256,
            side.AudioFrameSemanticSha256, side.FramePtsSha256 }) ExecutionContract.Hash(hash);
        Require(side.PacketPtsSha256 == side.FramePtsSha256 &&
            side.FirstTimestamp == side.FirstFrameTimestamp && side.LastTimestamp == side.LastFrameTimestamp,
            "packet/decoded frame PTS sequence differs");
        Require(side.Duration10ms >= 0 && side.Duration10ms <= count && side.Duration11ms >= 0 && side.Duration11ms <= count &&
            side.Duration10ms + side.Duration11ms == count &&
            (candidate ? side.Duration10ms == count && side.Duration11ms == 0 : side.Duration10ms > 0 && side.Duration11ms > 0),
            "duration outside exact observed normalization or no exact mixed duration transition");
        Require(side.PtsDelta10ms >= 0 && side.PtsDelta10ms < count &&
            side.PtsDelta11ms >= 0 && side.PtsDelta11ms < count &&
            side.PtsDelta12ms >= 0 && side.PtsDelta12ms < count &&
            side.PtsDelta10ms + side.PtsDelta11ms + side.PtsDelta12ms == count - 1,
            "incomplete or unbounded packet cadence");
        long first = Timestamp(side.FirstTimestamp), last = Timestamp(side.LastTimestamp);
        Require(last - first == side.PtsDelta10ms * 10 + side.PtsDelta11ms * 11 + side.PtsDelta12ms * 12,
            "first/last timestamp differs from exact cadence");
    }

    internal static DtsDurationDiagnostic Compare(DtsDurationReview review, IReadOnlySet<string> approvals,
        DtsSequentialSideEvidence source, DtsSequentialSideEvidence candidate)
    {
        return Compare(review, approvals, source.RawPackets, candidate.RawPackets, source, candidate);
    }

    // Callers with separately retained raw evidence may also supply it explicitly;
    // the bounded observations must exactly match these independent originals.
    internal static DtsDurationDiagnostic Compare(DtsDurationReview review, IReadOnlySet<string> approvals,
        Rf20StreamProof originalSourcePackets, Rf20StreamProof originalCandidatePackets,
        DtsSequentialSideEvidence source, DtsSequentialSideEvidence candidate)
    {
        ArgumentNullException.ThrowIfNull(review);
        Require(review.Policy == DtsDefaultDurationNormalizationProof.Algorithm &&
            approvals.Contains(DtsDefaultDurationNormalizationProof.ReviewDigest(review)), "exact separately approved review required");
        foreach (var hash in new[] { review.Source.Sha256, review.Candidate.Sha256, review.SourceProofSha256,
            review.DiagnosticSha256, review.FfmpegSha256, review.FfprobeSha256, source.Track.RawMetadataSha256,
            candidate.Track.RawMetadataSha256, originalSourcePackets.Sha256, originalCandidatePackets.Sha256 })
            ExecutionContract.Hash(hash);
        Require(review.FfmpegSha256 == NativeMediaProcessor.FfmpegSha256 &&
            review.FfprobeSha256 == NativeMediaProcessor.FfprobeSha256, "unpinned tools");
        Require(review.Source.Observation.Bytes is > 0 and <= Rf20CandidatePolicy.MaximumSourceBytes &&
            review.Candidate.Observation.Bytes > 0 && review.Candidate.Observation.Bytes <= review.Source.Observation.Bytes &&
            !string.IsNullOrWhiteSpace(review.Source.RootId) && !string.IsNullOrWhiteSpace(review.Candidate.RootId) &&
            !string.IsNullOrWhiteSpace(review.Source.RelativePath) && !string.IsNullOrWhiteSpace(review.Candidate.RelativePath) &&
            !string.IsNullOrWhiteSpace(review.Source.Observation.Identity) && !string.IsNullOrWhiteSpace(review.Candidate.Observation.Identity) &&
            review.Source.RootId != review.Candidate.RootId && review.Source.Observation.Identity != review.Candidate.Observation.Identity &&
            review.Source.Sha256 != review.Candidate.Sha256, "source/candidate must be distinct pinned identities");
        ValidateSide(source, false); ValidateSide(candidate, true);
        Require(source.Track.TrackNumber == review.SourceTrackNumber && candidate.Track.TrackNumber == review.CandidateTrackNumber &&
            source.Track.StreamIndex == review.SourceIndex && candidate.Track.StreamIndex == review.CandidateIndex,
            "raw TrackNumber or mapped stream index differs");
        Require(source.RawPackets == originalSourcePackets && candidate.RawPackets == originalCandidatePackets &&
            originalSourcePackets.Index == review.SourceIndex && originalCandidatePackets.Index == review.SourceIndex &&
            originalSourcePackets.Count == originalCandidatePackets.Count && originalSourcePackets.Count is > 0 and <= MaximumRows &&
            originalSourcePackets.Sha256 != originalCandidatePackets.Sha256, "not one mapped copied packet mismatch or raw evidence differs");
        Require(source.Packets == candidate.Packets && source.AudioFrames == candidate.AudioFrames &&
            source.PacketPtsSha256 == candidate.PacketPtsSha256 && source.FramePtsSha256 == candidate.FramePtsSha256 &&
            source.FirstTimestamp == candidate.FirstTimestamp && source.LastTimestamp == candidate.LastTimestamp &&
            source.PtsDelta10ms == candidate.PtsDelta10ms && source.PtsDelta11ms == candidate.PtsDelta11ms &&
            source.PtsDelta12ms == candidate.PtsDelta12ms && source.SamplesPerChannel == candidate.SamplesPerChannel,
            "audio packet/frame PTS/DTS, count or cadence differs");
        Require(source.PacketSemanticSha256 == candidate.PacketSemanticSha256, "copied audio payload changed");
        Require(source.AudioFrameSemanticSha256 == candidate.AudioFrameSemanticSha256, "decoded audio frame differs");
        return new(DtsDefaultDurationNormalizationProof.Algorithm, DtsDefaultDurationNormalizationProof.ReviewDigest(review),
            review, review.Source, review.Candidate, source.Track, candidate.Track, originalSourcePackets, originalCandidatePackets,
            source.PacketSemanticSha256, source.Packets, source.Duration10ms, source.Duration11ms, candidate.Duration10ms,
            source.PtsDelta10ms, source.PtsDelta11ms, source.PtsDelta12ms, source.AudioFrameSemanticSha256,
            source.AudioFrames, source.SamplesPerChannel, source.FirstTimestamp, source.LastTimestamp);
    }

    // Exact canonical timestamp and digest grammar used by the original PR15
    // pairwise proof. Length bound is redundant with canonical 0.000000 format
    // and the existing six-hour limit; it prevents oversized standalone rows.
    internal static long Timestamp(string time)
    {
        Require(time is { Length: <= 12 } &&
            decimal.TryParse(time, NumberStyles.AllowDecimalPoint, Inv, out var sec) && sec >= 0 && sec <= 21600 &&
            sec * 1000 == decimal.Truncate(sec * 1000) && sec.ToString("0.000000", Inv) == time,
            "noncanonical/unbounded timestamp");
        return checked((long)(decimal.Parse(time, Inv) * 1000));
    }
    internal static void Append(IncrementalHash hash, params string[] fields) =>
        hash.AppendData(Encoding.UTF8.GetBytes(string.Join('|', fields) + "\n"));
    internal static string Finish(IncrementalHash hash) => Convert.ToHexStringLower(hash.GetHashAndReset());
}
