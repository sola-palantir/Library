using Xunit;

namespace Library.Tests;

public class NativeCandidateProgressContractTests
{
    private const long Max = 10000;

    private static NativeCandidateProgress Phase(long sequence, string phase, int milestone, long bytes = 0) =>
        new(sequence, phase, bytes, Max, milestone, 11);

    private static NativeCandidateProgress Encode(long sequence, long bytes = 100, long? frames = 20,
        long total = 100, double? fps = 10) =>
        new(sequence, "encoding", bytes, Max, 4, 11, frames, total, fps,
            frames.HasValue && fps.HasValue ? (total - frames.Value) / fps.Value : null);

    private static void Accept(NativeCandidateProgress value, NativeCandidateProgress? previous = null) =>
        NativeCandidateProgressContract.Validate(value, previous, Max);

    private static void Refuse(NativeCandidateProgress value, NativeCandidateProgress? previous = null) =>
        Assert.Throws<InvalidDataException>(() => Accept(value, previous));

    [Fact]
    public void NativePhasesAndDtsAlternationAreTruthfulMetadata()
    {
        NativeCandidateProgress[] snapshots =
        [
            Phase(1, "hashing-source", 0),
            Phase(2, "preflight-inventory", 1),
            Phase(3, "preflight-frames", 2),
            Phase(4, "preflight-packets", 3),
            Encode(5, 0, null, fps: null),
            Encode(6, 100, 20),
            Encode(7, 90, 40), // muxer can seek/truncate live output
            Encode(8, 300, 100, fps: null), // sub-second encode, unknown FPS
            Phase(9, "verify-inventory", 5, 310),
            Phase(10, "verify-frames", 6, 310),
            Phase(11, "verify-packets", 7, 310),
            Phase(12, "verify-dts-packets", 7, 310),
            Phase(13, "verify-dts-frames", 7, 310),
            Phase(14, "verify-dts-packets", 7, 310),
            Phase(15, "verify-dts-frames", 7, 310),
            Phase(16, "verify-decode", 8, 310),
            Phase(17, "verify-hashes", 9, 310),
            Phase(18, "publishing", 10, 310),
            Phase(19, "candidate-ready", 11, 310)
        ];
        NativeCandidateProgress? previous = null;
        foreach (var value in snapshots) { Accept(value, previous); previous = value; }
        Refuse(Phase(20, "candidate-ready", 11, 310), previous);
    }

    [Fact]
    public void ReconciliationAndSampledDeliveryDoNotInventEncoding()
    {
        var hash = Phase(1, "hashing-source", 0);
        var reconciling = Phase(4, "reconciling", 10, 310);
        Accept(hash);
        Accept(reconciling, hash);
        Accept(Phase(8, "candidate-ready", 11, 310), reconciling);
        Accept(Encode(20)); // first observed snapshot need not be initial
        Accept(Phase(22, "verify-frames", 6, 310), Encode(20));
        Refuse(Phase(5, "publishing", 10, 310), reconciling);
        Refuse(reconciling, Encode(2));
    }

    [Fact]
    public void RefusesSequencePhaseAndMilestoneRegressionOrFabrication()
    {
        var previous = Encode(10);
        Refuse(previous, previous);
        Refuse(Encode(9), previous);
        Refuse(Encode(0));
        Refuse(Phase(11, "preflight-packets", 3), previous);
        Refuse(previous with { Phase = "completed" });
        Refuse(previous with { Phase = "Encoding" });
        Refuse(previous with { CompletedMilestones = 11 });
        Refuse(previous with { TotalMilestones = 12 });
        Refuse(Phase(11, "candidate-ready", 10, 300));
        Refuse(Phase(11, "verify-packets", 7, 300), Phase(10, "verify-dts-frames", 7, 300));
    }

    [Fact]
    public void RefusesWrongByteBoundAndMutatedFinalizedCandidate()
    {
        var value = Encode(1);
        Refuse(value with { MaximumBytes = Max + 1 });
        Refuse(value with { CandidateBytes = -1 });
        Refuse(value with { CandidateBytes = Max + 1 });
        Refuse(Phase(1, "preflight-frames", 2, 1));
        Refuse(Phase(1, "verify-inventory", 5));
        Refuse(Phase(2, "verify-frames", 6, 301), Phase(1, "verify-inventory", 5, 300));
        Assert.Throws<InvalidDataException>(() => NativeCandidateProgressContract.Validate(value, null, 0));
    }

    [Fact]
    public void RefusesInvalidFrameCountsRatesAndEta()
    {
        var value = Encode(2);
        Refuse(value with { FramesEncoded = -1 });
        Refuse(value with { FramesEncoded = 101 });
        Refuse(value with { TotalFrames = null });
        Refuse(value with { TotalFrames = 0 });
        Refuse(value with { FramesEncoded = null });
        Refuse(value with { FramesPerSecond = double.NaN });
        Refuse(value with { FramesPerSecond = double.PositiveInfinity });
        Refuse(value with { FramesPerSecond = -1 });
        Refuse(value with { FramesPerSecond = 0 });
        Refuse(value with { FramesPerSecond = null }); // stale ETA
        Refuse(value with { EncodeEtaSeconds = null });
        Refuse(value with { EncodeEtaSeconds = double.PositiveInfinity });
        Refuse(value with { EncodeEtaSeconds = double.NaN });
        Refuse(value with { EncodeEtaSeconds = -1 });
        Refuse(value with { EncodeEtaSeconds = 9 });
        Refuse(Encode(3, frames: 19), value);
        Refuse(Encode(3, frames: null, fps: null), value);
        Refuse(Encode(3, frames: 21, total: 101), value);
        Refuse(Phase(3, "verify-inventory", 5, 300) with { TotalFrames = 100 });
        Refuse(Phase(3, "verify-inventory", 5, 300) with { EncodeEtaSeconds = 0 });
        Accept(Encode(3, frames: 100), value); // zero encode ETA is not job completion
        Accept(value with { FramesPerSecond = double.Epsilon, EncodeEtaSeconds = null });
    }
}
