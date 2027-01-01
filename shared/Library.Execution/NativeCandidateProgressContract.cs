namespace Library.Execution;

// Observational metadata, not a receipt or permission to publish, archive, or
// mark a job successful. All snapshots belong to a single claimed execution.
public sealed record NativeCandidateProgress(long Sequence, string Phase, long CandidateBytes,
    long MaximumBytes, int CompletedMilestones, int TotalMilestones, long? FramesEncoded = null,
    long? TotalFrames = null, double? FramesPerSecond = null, double? EncodeEtaSeconds = null);

public static class NativeCandidateProgressContract
{
    public const int MilestoneCount = 11;

    // Corresponds exactly to the native Rf20Progress phase mapping. Rank is
    // completed milestones, not elapsed time or predicted overall percentage.
    private static int Rank(string? phase) => phase switch
    {
        "hashing-source" => 0,
        "preflight-inventory" => 1,
        "preflight-frames" => 2,
        "preflight-packets" => 3,
        "encoding" => 4,
        "verify-inventory" => 5,
        "verify-frames" => 6,
        "verify-packets" or "verify-dts-packets" or "verify-dts-frames" => 7,
        "verify-decode" => 8,
        "verify-hashes" => 9,
        "publishing" or "reconciling" => 10,
        "candidate-ready" => 11,
        _ => -1
    };

    public static void Validate(NativeCandidateProgress current, NativeCandidateProgress? previous,
        long expectedMaximumBytes)
    {
        if (expectedMaximumBytes <= 0 || expectedMaximumBytes > ReviewedPpsCandidateContract.MaximumSourceBytes)
            throw new InvalidDataException("Progress requires the immutable approved source byte bound.");
        ValidateSnapshot(current, expectedMaximumBytes);
        if (previous is null) return;
        ValidateSnapshot(previous, expectedMaximumBytes);

        var before = Rank(previous.Phase);
        var after = Rank(current.Phase);
        if (current.Sequence <= previous.Sequence || after < before || before == MilestoneCount ||
            (before == 10 && after == 10 && current.Phase != previous.Phase) ||
            (current.Phase == "reconciling" && before is > 0 and < 10) ||
            (before == 7 && previous.Phase != "verify-packets" && current.Phase == "verify-packets"))
            throw new InvalidDataException("Progress sequence or phase regressed or changed execution path.");

        // A native seekable muxer can update its live file length in either
        // direction. Finalized bytes are fixed from independent verification
        // onward (or the already-validated reconciliation checkpoint).
        if (before >= 5 && current.CandidateBytes != previous.CandidateBytes)
            throw new InvalidDataException("Finalized candidate byte count changed.");

        if (before == 4 && after == 4 &&
            (current.TotalFrames != previous.TotalFrames ||
             (previous.FramesEncoded is { } prior &&
              (current.FramesEncoded is not { } next || next < prior))))
            throw new InvalidDataException("Encoding frame count regressed or total frame count changed.");

        // DTS normalization may read packets, frames, packets, frames for the
        // two independently pinned sides, all within completed milestone 7.
        // Sequence gaps and skipped observed phases are valid (delivery may be
        // sampled); never derive a successful result from even rank 11.
    }

    private static void ValidateSnapshot(NativeCandidateProgress? value, long maximum)
    {
        if (value is null || value.Sequence <= 0 || value.MaximumBytes != maximum ||
            value.CandidateBytes < 0 || value.CandidateBytes > maximum ||
            value.TotalMilestones != MilestoneCount)
            throw new InvalidDataException("Malformed progress counters.");
        var rank = Rank(value.Phase);
        if (rank < 0 || value.CompletedMilestones != rank ||
            (rank < 4 && value.CandidateBytes != 0) ||
            (rank >= 5 && value.CandidateBytes <= 0))
            throw new InvalidDataException("Malformed progress phase or milestone evidence.");

        if (rank != 4)
        {
            if (value.FramesEncoded != null || value.TotalFrames != null ||
                value.FramesPerSecond != null || value.EncodeEtaSeconds != null)
                throw new InvalidDataException("Frame-rate and ETA evidence is encode-only.");
            return;
        }

        if (value.TotalFrames is not { } total || total <= 0 ||
            value.FramesEncoded is { } frames && (frames < 0 || frames > total))
            throw new InvalidDataException("Malformed encoding frame counts.");
        if (value.FramesPerSecond is not { } fps)
        {
            if (value.EncodeEtaSeconds != null)
                throw new InvalidDataException("Encoding ETA requires measured positive FPS.");
            return;
        }

        if (value.FramesEncoded is not { } encoded || !double.IsFinite(fps) || fps <= 0)
            throw new InvalidDataException("Malformed measured FPS or missing frame count.");
        var expectedEta = (total - encoded) / fps;
        if (double.IsFinite(expectedEta))
        {
            if (value.EncodeEtaSeconds is not { } eta || !double.IsFinite(eta) || eta < 0 || eta != expectedEta)
                throw new InvalidDataException("ETA does not match measured encode-only remaining time.");
        }
        else if (value.EncodeEtaSeconds != null)
            throw new InvalidDataException("Non-finite ETA must remain unknown.");
    }
}
