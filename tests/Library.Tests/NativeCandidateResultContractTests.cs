using Xunit;

namespace Library.Tests;

public sealed class NativeCandidateResultContractTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 18, 0, 0, TimeSpan.Zero);
    private static string H(char value) => new(value, 64);
    private static string I(char value) => new(value, 32);
    private static string D<T>(T value) => NativeCandidateResultContract.Digest(value);

    private static (NativeCandidateResultBinding Binding, NativeCandidateResultProposal Proposal) Fixture(
        string profile = ReviewedPpsCandidateContract.Gpu, bool dts = false)
    {
        var source = new WorkerSource("source", "invented/source.mkv", new(10000, 1, "123:4:5"), H('1'));
        var review = new AvcUnspecifiedSourceReview(source, 11, 22, ["eng"], [new(1, "eng", "main")], true);
        var command = new ReviewedPpsCandidateCommand(new(review, ReviewedPpsCandidateContract.SourceAlgorithm),
            H('2'), I('e'), "stage", profile, true, dts ? ReviewedPpsCandidateContract.DtsDurationPolicy : null);
        var capability = new NativeCandidateCapability(1, I('a'), new string('b', 40),
            NativeCandidateSupervision.FfmpegSha256, NativeCandidateSupervision.FfprobeSha256,
            [profile], [new("source", NativeCandidateSupervision.SourceRole), new("stage", NativeCandidateSupervision.StageRole)]);
        var grant = new NativeCandidateGrant(1, I('c'), capability.WorkerId, D(capability),
            "source", "stage", Now.AddHours(-2), Now.AddHours(2));
        var approval = new NativeCandidateApproval(1, I('d'), grant.GrantId, D(command), command.SourceProofSha256,
            NativeCandidateSupervision.HdrAbsent, NativeCandidateSupervision.NativeEvidence,
            Now.AddHours(-1), Now.AddHours(1), D(grant));
        var binding = new NativeCandidateResultBinding(I('9'), I('8'), 1,
            Now.AddMinutes(-10), approval.ExpiresUtc, command, capability, grant, approval);
        var candidate = new WorkerSource("stage", ReviewedPpsCandidateContract.Destination(command),
            new(8000, 2, "123:4:6"), H('3'));
        var proposal = new NativeCandidateResultProposal(NativeCandidateResultContract.Version, I('7'),
            NativeCandidateResultContract.Kind, binding.QueueInstanceId, command.JobId, binding.ClaimId,
            binding.ClaimRevision, D(command), capability.WorkerId, D(capability), D(grant), D(approval),
            capability.InstallationCommit, capability.FfmpegSha256, capability.FfprobeSha256, profile,
            review.SourceAssetId, review.SourceCopyId, source, command.SourceProofSha256, candidate,
            NativeCandidateResultContract.OutputProofAlgorithm, H('4'), H('5'), D(command), H('5'), H('5'),
            true, H('6'), DtsNormalizationSha256: dts ? H('7') : null);
        return (binding, proposal);
    }

    private static void Accept(NativeCandidateResultProposal proposal, NativeCandidateResultBinding binding,
        DateTimeOffset? now = null) => NativeCandidateResultContract.Validate(proposal, binding, now ?? Now);

    private static void Refuse(NativeCandidateResultProposal proposal, NativeCandidateResultBinding binding,
        DateTimeOffset? now = null)
    {
        var exception = Record.Exception(() => Accept(proposal, binding, now));
        Assert.True(exception is InvalidDataException or IOException or ArgumentException,
            "Malformed proposal/binding must be refused by validation.");
    }

    [Theory]
    [InlineData(ReviewedPpsCandidateContract.Cpu)]
    [InlineData(ReviewedPpsCandidateContract.Gpu)]
    public void FullyCorrelatedClaimsPassStructurallyButCannotAuthorize(string profile)
    {
        var (b, p) = Fixture(profile);
        Accept(p, b);
        // These invented hashes correspond to no native execution/evidence.
        // Even a caller substituting fabricated well-shaped digests can pass
        // this structural check; it is not an authenticated receipt verifier.
        var fabricated = p with
        {
            ProposalId = I('6'), OutputProofSha256 = H('a'), NativeResultSha256 = H('b'),
            ValidatedJournalSha256 = H('b'), CompletedJournalSha256 = H('b'), FullDecodeEvidenceSha256 = H('c')
        };
        Accept(fabricated, b);
        Assert.NotEqual(D(p), D(fabricated));
        Assert.False(p.ArchiveEligible);
        Assert.False(p.Executable);
        Refuse(fabricated with { ArchiveEligible = true }, b);
        Refuse(fabricated with { Executable = true }, b);
    }

    [Fact]
    public void RefusesReplayOrChangeToClaimWorkerOrImmutablePermissions()
    {
        var (b, p) = Fixture();
        foreach (var changed in new[]
        {
            p with { Version = 2 }, p with { Kind = "sample-completed" },
            p with { Kind = "reviewed-pps-retained-readonly-dts-requalification-v1" },
            p with { ProposalId = I('0') }, p with { ProposalId = I('A') },
            p with { QueueInstanceId = I('6') }, p with { JobId = I('1') },
            p with { ClaimId = I('1') }, p with { ClaimRevision = 2 },
            p with { WorkerId = I('1') }, p with { CommandSha256 = H('a') },
            p with { CapabilitySha256 = H('a') }, p with { GrantSha256 = H('a') },
            p with { ApprovalSha256 = H('a') }, p with { InstallationCommit = new string('f', 40) },
            p with { FfmpegSha256 = H('a') }, p with { FfprobeSha256 = H('a') },
            p with { Profile = ReviewedPpsCandidateContract.Cpu }, p with { Profile = "unqualified" }
        }) Refuse(changed, b);

        Refuse(p, b with { QueueInstanceId = I('6') });
        Refuse(p, b with { ClaimId = I('6') });
        Refuse(p, b with { ClaimRevision = 2 });
        Refuse(p with { ClaimRevision = 0 }, b with { ClaimRevision = 0 });
        Refuse(p, b with { Capability = b.Capability with { InstallationCommit = new string('c', 40) } });
        Refuse(p, b with { Approval = b.Approval with { Revoked = true } });
        Refuse(p, b with { Grant = b.Grant with { Revoked = true } });
        Refuse(p, b with { Approval = b.Approval with { IssuedUtc = Now.AddMinutes(-5) } });
        Refuse(p, b with { Grant = b.Grant with { ExpiresUtc = Now.AddHours(3) } });
    }

    [Fact]
    public void ClaimAndBothApprovalTimesMustBeCurrentAndUtc()
    {
        var (b, p) = Fixture();
        Refuse(p, b, b.ExpiresUtc);
        Refuse(p, b, b.ClaimedUtc.AddTicks(-1));
        Refuse(p, b, Now.ToOffset(TimeSpan.FromHours(-6)));
        Refuse(p, b with { ClaimedUtc = b.ClaimedUtc.ToOffset(TimeSpan.FromHours(-6)) });
        Refuse(p, b with { ExpiresUtc = b.ExpiresUtc.ToOffset(TimeSpan.FromHours(-6)) });
        Refuse(p, b with { ExpiresUtc = b.ExpiresUtc.AddMinutes(1) });
        Refuse(p, b with { ExpiresUtc = b.ExpiresUtc.AddMinutes(-1) });
        Refuse(p, b with { ClaimedUtc = b.Approval.IssuedUtc.AddTicks(-1) });
        Accept(p, b, b.ClaimedUtc);
        Accept(p, b, b.ExpiresUtc.AddTicks(-1));
    }

    [Fact]
    public void RefusesChangedSourceAndUnsafeOrUnboundCandidate()
    {
        var (b, p) = Fixture();
        Refuse(p with { SourceAssetId = 999 }, b);
        Refuse(p with { SourceCopyId = 999 }, b);
        Refuse(p with { SourceProofSha256 = H('f') }, b);
        Refuse(p with { Source = p.Source with { RootId = "other" } }, b);
        Refuse(p with { Source = p.Source with { RelativePath = "other.mkv" } }, b);
        Refuse(p with { Source = p.Source with { Sha256 = H('f') } }, b);
        Refuse(p with { Source = p.Source with { Observation = p.Source.Observation with { Ticks = 2 } } }, b);
        Refuse(p with { Source = p.Source with { Observation = p.Source.Observation with { Bytes = 999 } } }, b);
        Refuse(p with { Source = p.Source with { Observation = p.Source.Observation with { Identity = "a" } } }, b);
        var c = p.Candidate;
        foreach (var candidate in new[]
        {
            c with { RootId = p.Source.RootId },
            c with { RootId = "STAGE" },
            c with { RelativePath = c.RelativePath + ".partial" },
            c with { RelativePath = "../" + c.RelativePath },
            c with { RelativePath = "sample.mkv" },
            c with { Observation = c.Observation with { Bytes = 0 } },
            c with { Observation = c.Observation with { Bytes = p.Source.Observation.Bytes + 1 } },
            c with { Observation = c.Observation with { Ticks = 0 } },
            c with { Observation = c.Observation with { Ticks = long.MaxValue } },
            c with { Observation = c.Observation with { Identity = "" } },
            c with { Observation = c.Observation with { Identity = " " } },
            c with { Observation = c.Observation with { Identity = "bad\nname" } },
            c with { Observation = c.Observation with { Identity = new string('x', 257) } },
            c with { Observation = c.Observation with { Identity = p.Source.Observation.Identity } },
            c with { Sha256 = p.Source.Sha256 },
            c with { Sha256 = H('0') },
            c with { Sha256 = H('A') },
            c with { Sha256 = "not a sha256" }
        }) Refuse(p with { Candidate = candidate }, b);
    }

    [Fact]
    public void EvidenceClaimsMustBeExactConsistentAndBoundToNamedPolicy()
    {
        var (b, p) = Fixture();
        foreach (var changed in new[]
        {
            p with { OutputProofAlgorithm = "sample-proof" },
            p with { OutputProofSha256 = H('0') }, p with { OutputProofSha256 = H('A') },
            p with { NativeResultSha256 = H('a') },
            p with { NativeResultSha256 = H('0'), ValidatedJournalSha256 = H('0'), CompletedJournalSha256 = H('0') },
            p with { IntentJournalSha256 = H('a') }, p with { ValidatedJournalSha256 = H('a') },
            p with { CompletedJournalSha256 = H('a') },
            p with { FullDecodePerformed = false }, p with { FullDecodeEvidenceSha256 = H('0') },
            p with { FullDecodeEvidenceSha256 = "" }, p with { DtsNormalizationSha256 = H('7') }
        }) Refuse(changed, b);
        var (named, normalized) = Fixture(dts: true);
        Accept(normalized, named);
        // A named permission permits normalization; it need not be exercised
        // if strict output packet evidence matched independently.
        Accept(normalized with { DtsNormalizationSha256 = null }, named);
        Refuse(normalized with { DtsNormalizationSha256 = H('0') }, named);
        Refuse(normalized with { DtsNormalizationSha256 = H('A') }, named);
        Refuse(normalized, b);
    }
}
