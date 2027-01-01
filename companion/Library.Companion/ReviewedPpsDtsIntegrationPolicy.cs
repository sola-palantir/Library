using System.Globalization;
using Library.Execution;

namespace Library.Companion;

// Pure evidence consistency checks. Only the native caller can establish the
// evidence from pinned handles; this policy never treats a submitted digest as
// authorization, rewrites raw packet digests, or grants archive eligibility.
internal static class ReviewedPpsDtsIntegrationPolicy
{
    internal const string DiagnosticAlgorithm = "hevc-reviewed-pps-readonly-mismatch-diagnostic-v1";

    static void Require(bool pass, string reason)
    {
        if (!pass) throw new IOException("Reviewed-PPS DTS integration refused: " + reason);
    }

    internal static (int CopiedPosition, int SourceIndex, int CandidateIndex) SelectMismatch(
        AvcUnspecifiedSourceProof source, WorkerSource candidate, HevcMatroskaColourProof container,
        HevcBitstreamProof bits, AvcVideoPacketProof packets, AvcFrameProof frames, Rf20StreamProof[] copied)
    {
        var selected = source.SelectedStreams;
        Require(selected.Length > 1 && selected.Select(s => s.Index).Distinct().Count() == selected.Length &&
            selected.All(s => s.Index >= 0 && s.Index < source.StreamCount) &&
            selected.Count(s => s.Type == "video") == 1 &&
            selected.Single(s => s.Type == "video").Index == source.VideoStreamIndex &&
            selected.All(s => s.Type is "video" or "audio" or "subtitle") &&
            container.TrackCount == selected.Length, "ambiguous selected-track mapping");
        var nonvideo = selected.Where(s => s.Type != "video").Select(s => s.Index).ToArray();
        Require(source.CopiedPackets.Length == nonvideo.Length && copied.Length == nonvideo.Length &&
            source.CopiedPackets.All(p => p is not null) && copied.All(p => p is not null) &&
            source.CopiedPackets.Select(p => p.Index).SequenceEqual(nonvideo) &&
            copied.Select(p => p.Index).SequenceEqual(nonvideo), "copied-track order differs");
        foreach (var p in source.CopiedPackets.Concat(copied)) ExecutionContract.Hash(p.Sha256);
        var differing = Enumerable.Range(0, copied.Length).Where(i => copied[i] != source.CopiedPackets[i]).ToArray();
        Require(differing.Length == 1, "exactly one copied track must differ");
        int position = differing[0], index = nonvideo[position];
        int destination = Array.FindIndex(selected, s => s.Index == index);
        var map = selected[destination];
        Require(map.Type == "audio" && map.Codec == "dts" &&
            copied[position].Count == source.CopiedPackets[position].Count &&
            copied[position].Count is > 0 and <= 20_000_000 &&
            copied[position].Sha256 != source.CopiedPackets[position].Sha256,
            "not an exact mapped DTS packet digest mismatch");
        var labels = HevcUnspecifiedOutputPolicy.Mismatches(source, candidate, container, bits, packets, frames, copied);
        Require(labels.SequenceEqual(new[] { "copiedPackets[" + position.ToString(CultureInfo.InvariantCulture) + "].sha256" }),
            "additional strict mismatch");
        // Independently preserve the existing structural and hash-format
        // checks. Passing the source's own copied array here intentionally
        // verifies only the other predicates; the candidate's raw array is
        // never changed, and its one difference requires independent proof.
        HevcUnspecifiedOutputPolicy.Match(source, candidate, container, bits, packets, frames, source.CopiedPackets);
        return (position, index, destination);
    }

    // The historic default is still a reserved partial. The only final-path
    // exception is the internal completed-receipt re-verifier, whose caller
    // has already checked independent local approval and exact completed
    // journal/handle identity. Recheck its immutable command bindings here;
    // a bare policy string or plausible final filename is never sufficient.
    internal static void ValidateFinalDtsCommand(ReviewedPpsCandidateCommand command,
        AvcReviewedPpsSourceReview sr, string sourceProofSha, WorkerSource candidate)
    {
        ReviewedPpsCandidateContract.Validate(command);
        ExecutionContract.Hash(sourceProofSha);
        Require(command.DtsDurationPolicy==DtsDefaultDurationNormalizationProof.Algorithm &&
            ExecutionContract.Serialize(command.SourceReview)==ExecutionContract.Serialize(sr) &&
            command.SourceProofSha256==sourceProofSha &&
            candidate.RootId==command.TargetRootId &&
            candidate.RelativePath==ReviewedPpsCandidateContract.Destination(command),
            "final DTS evidence requires the exact reviewed command, source proof and deterministic final candidate");
    }

    internal static HevcReviewedPpsDiagnosticEvidence BuildStrictDiagnostic(AvcReviewedPpsSourceReview sr,
        AvcReviewedPpsSourceProof sourceProof, string sourceProofSha, HevcUnspecifiedOutputProof core,
        ReviewedPpsCandidateCommand? finalDtsCommand = null)
    {
        ExecutionContract.Hash(sourceProofSha);
        Require(AvcUnspecifiedProofPolicy.Digest(sourceProof) == sourceProofSha, "source proof differs from approved digest");
        AvcUnspecifiedProofPolicy.MatchReviewedPpsProof(sr, sourceProof,
            new HashSet<string>(StringComparer.Ordinal) { AvcUnspecifiedProofPolicy.Digest(sr) });
        var envelope = new HevcUnspecifiedOutputReview(sr.Review, sourceProofSha, core.Candidate);
        HevcUnspecifiedOutputPolicy.ValidateReviewEnvelope(envelope);
        if(finalDtsCommand is not null)ValidateFinalDtsCommand(finalDtsCommand,sr,sourceProofSha,core.Candidate);
        Require(core.Algorithm == HevcUnspecifiedOutputPolicy.ReviewedPpsAlgorithm &&
            core.ReviewSha256 == AvcUnspecifiedProofPolicy.Digest(envelope) &&
            core.SourceProofSha256 == sourceProofSha && core.Source == sourceProof.Core.Source &&
            (finalDtsCommand is not null || core.Candidate.RelativePath.EndsWith(".mkv.partial", StringComparison.OrdinalIgnoreCase)) &&
            core.Source.Sha256 != core.Candidate.Sha256 &&
            core.FfmpegSha256 == NativeMediaProcessor.FfmpegSha256 &&
            core.FfprobeSha256 == NativeMediaProcessor.FfprobeSha256 &&
            !core.ArchiveEligible && !core.Executable && core.Bitstream.ColourTripletEvidence == "explicit-unspecified",
            "output proof envelope differs");
        ExecutionContract.Hash(core.ProbeSha256);
        ExecutionContract.Hash(core.ChapterSha256);
        _ = SelectMismatch(sourceProof.Core, core.Candidate, core.Container, core.Bitstream, core.VideoPackets, core.Frames, core.CopiedPackets);
        var diagnosticReview = new HevcReviewedPpsDiagnosticReview(DiagnosticAlgorithm, sr, sourceProofSha, core.Candidate);
        return new(DiagnosticAlgorithm, AvcUnspecifiedProofPolicy.Digest(diagnosticReview), sourceProofSha, core.Source, core.Candidate,
            core.FfmpegSha256, core.FfprobeSha256, core.ProbeSha256, core.ChapterSha256, core.Container, core.Bitstream,
            core.VideoPackets, core.Frames, core.CopiedPackets,
            HevcUnspecifiedOutputPolicy.Mismatches(sourceProof.Core, core.Candidate, core.Container, core.Bitstream,
                core.VideoPackets, core.Frames, core.CopiedPackets));
    }

    static bool Track(DtsTrackObservation track, int index, long number) =>
        track.TrackNumber == number && number > 0 && track.StreamIndex == index &&
        track.TimestampScale == 1000000 && track.ExplicitTimestampScale &&
        track.CodecId == "A_DTS" && track.CodecName == "dts" && track.Profile == "DTS-HD MA" &&
        track.SampleRate == 48000 && track.Channels == 6 && track.ChannelLayout == "5.1(side)" &&
        track.SampleFormat == "s32p" && track.TimeBase == "1/1000";

    static long Timestamp(string value)
    {
        Require(decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var sec) &&
            sec >= 0 && sec <= 21600 && sec * 1000 == decimal.Truncate(sec * 1000) &&
            sec.ToString("0.000000", CultureInfo.InvariantCulture) == value, "noncanonical timestamp");
        return checked((long)(sec * 1000));
    }

    internal static void ValidateReceipt(AvcReviewedPpsSourceReview sr, AvcReviewedPpsSourceProof sourceProof,
        string sourceProofSha, HevcUnspecifiedOutputProof core, DtsDurationDiagnostic evidence, string evidenceSha,
        ReviewedPpsCandidateCommand? finalDtsCommand = null)
    {
        ExecutionContract.Hash(evidenceSha);
        Require(AvcUnspecifiedProofPolicy.Digest(evidence) == evidenceSha, "evidence digest differs");
        var strict = BuildStrictDiagnostic(sr, sourceProof, sourceProofSha, core, finalDtsCommand);
        var (position, sourceIndex, candidateIndex) = SelectMismatch(sourceProof.Core, core.Candidate, core.Container,
            core.Bitstream, core.VideoPackets, core.Frames, core.CopiedPackets);
        var review = evidence.Review;
        Require(evidence.Algorithm == DtsDefaultDurationNormalizationProof.Algorithm &&
            review.Policy == evidence.Algorithm && !evidence.Executable && !evidence.ArchiveEligible &&
            evidence.ReviewSha256 == DtsDefaultDurationNormalizationProof.ReviewDigest(review) &&
            review.SourceProofSha256 == sourceProofSha && review.DiagnosticSha256 == AvcUnspecifiedProofPolicy.Digest(strict) &&
            evidence.Source == core.Source && evidence.Candidate == core.Candidate &&
            review.Source == core.Source && review.Candidate == core.Candidate &&
            review.FfmpegSha256 == core.FfmpegSha256 && review.FfprobeSha256 == core.FfprobeSha256 &&
            review.SourceIndex == sourceIndex && review.CandidateIndex == candidateIndex,
            "exact diagnostic review or source/candidate linkage differs");
        Require(Track(evidence.SourceTrack, sourceIndex, review.SourceTrackNumber) &&
            Track(evidence.CandidateTrack, candidateIndex, review.CandidateTrackNumber) &&
            evidence.SourceTrack.DefaultDuration == 10666667 && evidence.SourceTrack.FlagLacing is null &&
            evidence.CandidateTrack.DefaultDuration is null && evidence.CandidateTrack.FlagLacing == 0,
            "unqualified DTS metadata transition");
        foreach (var hash in new[] { evidence.SourceTrack.RawMetadataSha256, evidence.CandidateTrack.RawMetadataSha256,
            evidence.PacketSemanticSha256, evidence.AudioFrameSemanticSha256 }) ExecutionContract.Hash(hash);
        Require(evidence.SourceTrack.RawMetadataSha256 != evidence.CandidateTrack.RawMetadataSha256,
            "raw metadata transition not independently recorded");
        Require(evidence.SourceRawPackets == sourceProof.Core.CopiedPackets[position] &&
            evidence.CandidateRawPackets == core.CopiedPackets[position],
            "raw packet proofs differ");
        long n = evidence.SourceRawPackets.Count;
        Require(evidence.Packets == n && evidence.AudioFrames == n && evidence.Candidate10ms == n &&
            evidence.SamplesPerChannel == checked(n * 512) &&
            evidence.Source10ms > 0 && evidence.Source10ms < n &&
            evidence.Source11ms == n - evidence.Source10ms &&
            evidence.PtsDelta10ms >= 0 && evidence.PtsDelta10ms < n &&
            evidence.PtsDelta11ms >= 0 && evidence.PtsDelta11ms < n &&
            evidence.PtsDelta12ms >= 0 && evidence.PtsDelta12ms < n &&
            evidence.PtsDelta10ms + evidence.PtsDelta11ms + evidence.PtsDelta12ms == n - 1,
            "incomplete duration, cadence or frame counts");
        long first = Timestamp(evidence.FirstTimestamp), last = Timestamp(evidence.LastTimestamp);
        Require(last - first == 10 * evidence.PtsDelta10ms + 11 * evidence.PtsDelta11ms + 12 * evidence.PtsDelta12ms,
            "timestamp span disagrees with exact cadence");
    }
}
