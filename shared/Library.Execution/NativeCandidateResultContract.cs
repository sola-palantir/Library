namespace Library.Execution;

// Trusted controller supplies the exact persisted claim binding, not a second
// set of caller-declared values from the proposal. No credentials or media.
public sealed record NativeCandidateResultBinding(string QueueInstanceId, string ClaimId,
    long ClaimRevision, DateTimeOffset ClaimedUtc, DateTimeOffset ExpiresUtc,
    ReviewedPpsCandidateCommand Command, NativeCandidateCapability Capability,
    NativeCandidateGrant Grant, NativeCandidateApproval Approval);

// A bounded structural proposal only: the evidence digests and full-decode
// flag are claims, not validated native receipts or proof of successful work.
public sealed record NativeCandidateResultProposal(int Version, string ProposalId, string Kind,
    string QueueInstanceId, string JobId, string ClaimId, long ClaimRevision,
    string CommandSha256, string WorkerId, string CapabilitySha256, string GrantSha256,
    string ApprovalSha256, string InstallationCommit, string FfmpegSha256, string FfprobeSha256,
    string Profile, long SourceAssetId, long SourceCopyId, WorkerSource Source,
    string SourceProofSha256, WorkerSource Candidate, string OutputProofAlgorithm,
    string OutputProofSha256, string NativeResultSha256, string IntentJournalSha256,
    string ValidatedJournalSha256, string CompletedJournalSha256, bool FullDecodePerformed,
    string FullDecodeEvidenceSha256, bool ArchiveEligible = false, bool Executable = false,
    string? DtsNormalizationSha256 = null);

// Pure structural correlation. This does not authenticate the sender,
// establish that a native result, journal, decode or candidate exists, verify
// evidence bytes, issue a receipt, transition queue state, or release a slot.
// The inactive consumer must quarantine proposals pending a separate reviewed
// authentication and native reconciliation protocol. Even successful Validate
// says nothing about actual media or catalog eligibility.
public static class NativeCandidateResultContract
{
    public const int Version = 1;
    public const string Kind = "reviewed-pps-native-completed-proposal-v1";
    public const string OutputProofAlgorithm = "hevc-unspecified-colour-reviewed-pps-output-proof-v2";

    public static string Digest<T>(T value) => DerivedMedia.Digest(ExecutionContract.Serialize(value));

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidDataException("Native candidate result proposal: " + detail);
    }

    private static bool Id(string? value) => value is not null &&
        Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty && value == id.ToString("N");

    private static bool EvidenceHash(string? value) => value is { Length: 64 } &&
        value.All(c => "0123456789abcdef".Contains(c)) && value.Any(c => c != '0');

    private static bool Observation(FileObservation? observation, long maximum) =>
        observation is not null && observation.Bytes > 0 && observation.Bytes <= maximum &&
        observation.Ticks > 0 && observation.Ticks <= DateTime.MaxValue.Ticks &&
        observation.Identity is { Length: > 0 and <= 256 } &&
        !string.IsNullOrWhiteSpace(observation.Identity) && observation.Identity.All(c => !char.IsControl(c));

    public static void Validate(NativeCandidateResultProposal proposal, NativeCandidateResultBinding binding,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentNullException.ThrowIfNull(binding);
        var command = binding.Command;
        var capability = binding.Capability;
        var grant = binding.Grant;
        var approval = binding.Approval;
        // The claim is exactly the persisted receipt: its expiry equals the
        // approval expiry. Still-valid grant/approval must have been active at
        // claim time too, not merely at the time the proposal arrives.
        Require(Id(binding.QueueInstanceId) && Id(binding.ClaimId) && binding.ClaimRevision > 0 &&
            binding.ClaimedUtc.Offset == TimeSpan.Zero && binding.ExpiresUtc.Offset == TimeSpan.Zero &&
            now.Offset == TimeSpan.Zero && binding.ClaimedUtc <= now && now < binding.ExpiresUtc &&
            approval is not null && binding.ExpiresUtc == approval.ExpiresUtc,
            "invalid, expired or mismatched persisted claim");
        NativeCandidateSupervision.ValidateApproval(command, capability, grant, approval!, binding.ClaimedUtc);
        NativeCandidateSupervision.ValidateApproval(command, capability, grant, approval!, now);

        var review = command.SourceReview.Review;
        var source = review.Source;
        var commandSha = ReviewedPpsCandidateContract.Digest(command);
        Require(proposal.Version == Version && proposal.Kind == Kind && Id(proposal.ProposalId) &&
            proposal.QueueInstanceId == binding.QueueInstanceId && proposal.ClaimId == binding.ClaimId &&
            proposal.ClaimRevision == binding.ClaimRevision && proposal.JobId == command.JobId &&
            proposal.WorkerId == capability.WorkerId && proposal.CommandSha256 == commandSha &&
            proposal.CapabilitySha256 == NativeCandidateSupervision.Digest(capability) &&
            proposal.GrantSha256 == NativeCandidateSupervision.Digest(grant) &&
            proposal.ApprovalSha256 == NativeCandidateSupervision.Digest(approval) &&
            proposal.InstallationCommit == capability.InstallationCommit &&
            proposal.FfmpegSha256 == capability.FfmpegSha256 && proposal.FfprobeSha256 == capability.FfprobeSha256 &&
            proposal.Profile == command.Profile,
            "proposal differs from the exact claimed immutable command, worker or permissions");

        Require(proposal.SourceAssetId == review.SourceAssetId && proposal.SourceCopyId == review.SourceCopyId &&
            proposal.Source == source && proposal.SourceProofSha256 == command.SourceProofSha256 &&
            EvidenceHash(source.Sha256) && EvidenceHash(proposal.SourceProofSha256) &&
            Observation(source.Observation, ReviewedPpsCandidateContract.MaximumSourceBytes),
            "proposal differs from the approved source observation and proof");

        var candidate = proposal.Candidate;
        Require(candidate is not null && candidate.RootId == command.TargetRootId &&
            candidate.RelativePath == ReviewedPpsCandidateContract.Destination(command) &&
            Observation(candidate.Observation, source.Observation.Bytes) &&
            !string.Equals(candidate.Observation.Identity, source.Observation.Identity, StringComparison.OrdinalIgnoreCase) &&
            EvidenceHash(candidate.Sha256) && candidate.Sha256 != source.Sha256,
            "only a distinct bounded candidate at the exact final isolated staging path can be proposed");

        Require(proposal.OutputProofAlgorithm == OutputProofAlgorithm &&
            EvidenceHash(proposal.OutputProofSha256) && EvidenceHash(proposal.NativeResultSha256) &&
            proposal.IntentJournalSha256 == commandSha &&
            proposal.ValidatedJournalSha256 == proposal.NativeResultSha256 &&
            proposal.CompletedJournalSha256 == proposal.NativeResultSha256 &&
            proposal.FullDecodePerformed && EvidenceHash(proposal.FullDecodeEvidenceSha256) &&
            !proposal.ArchiveEligible && !proposal.Executable &&
            (proposal.DtsNormalizationSha256 is null ||
                command.DtsDurationPolicy == ReviewedPpsCandidateContract.DtsDurationPolicy &&
                EvidenceHash(proposal.DtsNormalizationSha256)),
            "missing or inconsistent claimed native evidence, or prohibited authority");
    }
}
