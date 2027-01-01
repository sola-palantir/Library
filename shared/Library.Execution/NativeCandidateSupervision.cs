using System.Globalization;

namespace Library.Execution;

// Versioned control data only. No credential, absolute path, executable, URL,
// media payload, or proof from a browser. These records do not issue grants.
public record CandidateRootScope(string RootId, string Role);
public record NativeCandidateCapability(int Version, string WorkerId, string InstallationCommit,
    string FfmpegSha256, string FfprobeSha256, string[] Profiles, CandidateRootScope[] Roots);
public record NativeCandidateGrant(int Version, string GrantId, string WorkerId, string CapabilitySha256,
    string SourceRootId, string TargetRootId, DateTimeOffset IssuedUtc, DateTimeOffset ExpiresUtc,
    bool Revoked = false);
public record NativeCandidateApproval(int Version, string ApprovalId, string GrantId, string CommandSha256,
    string SourceProofSha256, string HdrEvidence, string EvidenceOrigin,
    DateTimeOffset IssuedUtc, DateTimeOffset ExpiresUtc, string GrantSha256, bool Revoked = false);
public record NativeCandidateQueueState(string JobId, string CommandSha256, string ApprovalId,
    string GrantId, string WorkerId, string Status, long Revision, string ApprovalSha256, string GrantSha256);

// Pure structural checks over TRUSTED persisted approval, capability, grant and
// queue records. Hashes bind data; they are not authentication. No endpoint,
// service, database, credentials, or execution permission is registered here.
public static class NativeCandidateSupervision
{
    public const int Version = 1;
    public const string SourceRole = "read-only-source";
    public const string StageRole = "exclusive-staging";
    public const string HdrAbsent = "whole-title-proved-absent";
    public const string NativeEvidence = "native-pinned-proof";
    public const string FfmpegSha256 = "3256173f3f8bffd7df12227c68adf68025edb1832273a9530688a7bb1ed8edec";
    public const string FfprobeSha256 = "f0d36ecbbdd3bcfac3efa078c96c7271c2e68b3810595552ac3b7f17e9a65c52";
    public static string Digest<T>(T value) => DerivedMedia.Digest(ExecutionContract.Serialize(value));

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidDataException("Native candidate supervision: " + detail);
    }

    private static bool Id(string? value) => value is not null &&
        Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty && value == id.ToString("N");
    private static bool Hex(string? value, int length) => value?.Length == length &&
        value.All(c => "0123456789abcdef".Contains(c));
    private static bool Root(string? value) => value is not null && value.Length is > 0 and <= 128 &&
        char.IsAsciiLetterOrDigit(value[0]) && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    private static bool Profile(string? value) => value is ReviewedPpsCandidateContract.Cpu or ReviewedPpsCandidateContract.Gpu;
    private static bool Relative(string? path) => path is not null && path.Length is > 0 and <= 1024 &&
        !path.Contains('\\') && !path.StartsWith('/') &&
        path.Split('/').All(p => p.Length is > 0 and <= 255 && p is not ("." or "..") &&
            !p.EndsWith('.') && !p.EndsWith(' ') && p.All(c => !char.IsControl(c) && !"<>:\"|?*".Contains(c)) && !Device(p));
    private static bool Device(string path)
    {
        var stem = path.Split('.')[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 &&
            (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
            char.IsDigit(stem[3]);
    }
    private static bool Active(DateTimeOffset issued, DateTimeOffset expires, DateTimeOffset now) =>
        issued.Offset == TimeSpan.Zero && expires.Offset == TimeSpan.Zero && now.Offset == TimeSpan.Zero &&
        issued <= now && now < expires && expires > issued && expires - issued <= TimeSpan.FromHours(24);

    public static void ValidateApproval(ReviewedPpsCandidateCommand command, NativeCandidateCapability capability,
        NativeCandidateGrant grant, NativeCandidateApproval approval, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(capability);
        ArgumentNullException.ThrowIfNull(grant);
        ArgumentNullException.ThrowIfNull(approval);
        ReviewedPpsCandidateContract.Validate(command);
        Require(command.SourceReview.EditorialClockPolicy is null ||
            command.Profile == ReviewedPpsCandidateContract.Gpu,
            "optional editorial clock omission is qualified only for the exact GPU profile");
        var source = command.SourceReview.Review.Source;
        Require(Id(command.JobId) && Root(source.RootId) && Root(command.TargetRootId) &&
            !string.Equals(source.RootId, command.TargetRootId, StringComparison.OrdinalIgnoreCase) &&
            Relative(source.RelativePath) && source.Observation.Identity.Length <= 256 &&
            source.Observation.Identity.All(c => !char.IsControl(c)) && source.Observation.Ticks > 0,
            "source observation and scoped relative roots required");
        Require(capability.Version == Version && Id(capability.WorkerId) &&
            Hex(capability.InstallationCommit, 40) && capability.InstallationCommit.Any(c => c != '0') &&
            capability.FfmpegSha256 == FfmpegSha256 && capability.FfprobeSha256 == FfprobeSha256 &&
            capability.Profiles is { Length: >= 1 and <= 2 } && capability.Profiles.All(Profile) &&
            capability.Profiles.Distinct(StringComparer.Ordinal).Count() == capability.Profiles.Length &&
            capability.Profiles.Contains(command.Profile, StringComparer.Ordinal) &&
            capability.Roots is { Length: >= 2 and <= 32 } &&
            capability.Roots.All(r => r is not null && Root(r.RootId) && r.Role is SourceRole or StageRole) &&
            capability.Roots.Select(r => r.RootId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == capability.Roots.Length &&
            capability.Roots.Any(r => r.RootId == source.RootId && r.Role == SourceRole) &&
            capability.Roots.Any(r => r.RootId == command.TargetRootId && r.Role == StageRole),
            "exact native capability, pinned tools, profile and distinct root roles required");
        Require(grant.Version == Version && Id(grant.GrantId) && !grant.Revoked &&
            grant.WorkerId == capability.WorkerId && grant.CapabilitySha256 == Digest(capability) &&
            grant.SourceRootId == source.RootId && grant.TargetRootId == command.TargetRootId &&
            Active(grant.IssuedUtc, grant.ExpiresUtc, now),
            "active exact-scoped grant required");
        Require(approval.Version == Version && Id(approval.ApprovalId) && !approval.Revoked &&
            approval.GrantId == grant.GrantId && approval.GrantSha256 == Digest(grant) && approval.CommandSha256 == ReviewedPpsCandidateContract.Digest(command) &&
            approval.SourceProofSha256 == command.SourceProofSha256 && approval.HdrEvidence == HdrAbsent &&
            approval.EvidenceOrigin == NativeEvidence && approval.IssuedUtc >= grant.IssuedUtc &&
            approval.ExpiresUtc <= grant.ExpiresUtc && Active(approval.IssuedUtc, approval.ExpiresUtc, now),
            "active exact per-file approval and native whole-title absence of HDR required");
    }

    // All three keys must be reserved atomically with job/approval IDs and state.
    // Never use these as a replacement for local physical handle/identity locks.
    public static string[] SourceReservationKeys(ReviewedPpsCandidateCommand command)
    {
        ReviewedPpsCandidateContract.Validate(command);
        var review = command.SourceReview.Review;
        return ["asset:" + review.SourceAssetId.ToString(CultureInfo.InvariantCulture),
            "copy:" + review.SourceCopyId.ToString(CultureInfo.InvariantCulture),
            "file:" + DerivedMedia.Digest(review.Source.Observation.Identity)];
    }

    // Caller must persist admission in a single transaction with unique
    // constraints, not perform a read-check-write using these sets.
    public static NativeCandidateQueueState Admit(ReviewedPpsCandidateCommand command, NativeCandidateCapability capability,
        NativeCandidateGrant grant, NativeCandidateApproval approval, DateTimeOffset now,
        IReadOnlySet<string> reservedApprovalIds, IReadOnlySet<string> reservedJobIds, IReadOnlySet<string> reservedSourceKeys)
    {
        ArgumentNullException.ThrowIfNull(reservedApprovalIds);
        ArgumentNullException.ThrowIfNull(reservedJobIds);
        ArgumentNullException.ThrowIfNull(reservedSourceKeys);
        ValidateApproval(command, capability, grant, approval, now);
        Require(!reservedApprovalIds.Contains(approval.ApprovalId) && !reservedJobIds.Contains(command.JobId) &&
            !SourceReservationKeys(command).Any(reservedSourceKeys.Contains),
            "approval/job replay or already-reserved source");
        return new(command.JobId, ReviewedPpsCandidateContract.Digest(command), approval.ApprovalId,
            grant.GrantId, capability.WorkerId, "queued", 0, Digest(approval), Digest(grant));
    }

    private static void CheckRevision(NativeCandidateQueueState state, long expectedRevision)
    {
        ArgumentNullException.ThrowIfNull(state);
        Require(state.Revision >= 0 && state.Revision < long.MaxValue && state.Revision == expectedRevision &&
            Id(state.JobId) && Hex(state.CommandSha256, 64) && Id(state.ApprovalId) &&
            Id(state.GrantId) && Id(state.WorkerId) && Hex(state.ApprovalSha256, 64) && Hex(state.GrantSha256, 64), "stale or invalid queue state");
    }

    // authenticatedWorkerId must come from a separately authenticated native
    // transport/session, never from a field in the request body.
    public static NativeCandidateQueueState Claim(NativeCandidateQueueState state, long expectedRevision,
        ReviewedPpsCandidateCommand command, NativeCandidateCapability capability, NativeCandidateGrant grant,
        NativeCandidateApproval approval, DateTimeOffset now, string authenticatedWorkerId)
    {
        CheckRevision(state, expectedRevision);
        ValidateApproval(command, capability, grant, approval, now);
        Require(state.Status == "queued" && state.JobId == command.JobId &&
            state.CommandSha256 == ReviewedPpsCandidateContract.Digest(command) && state.ApprovalId == approval.ApprovalId &&
            state.GrantId == grant.GrantId && state.GrantSha256 == Digest(grant) &&
            state.ApprovalSha256 == Digest(approval) && state.WorkerId == capability.WorkerId &&
            state.WorkerId == authenticatedWorkerId, "claim differs from admitted job or authenticated worker");
        return state with { Status = "running", Revision = checked(state.Revision + 1) };
    }

    // No successful receipt, retry, release of reservations or active-process
    // suspension is modeled here. Those require durable, authenticated native
    // reconciliation. A persisted CAS is mandatory for every transition.
    public static NativeCandidateQueueState Transition(NativeCandidateQueueState state, long expectedRevision, string action)
    {
        CheckRevision(state, expectedRevision);
        var next = (state.Status, action) switch
        {
            ("queued", "pause") => "paused",
            ("paused", "resume") => "queued",
            ("queued" or "paused", "cancel") => "cancelled",
            ("running", "cancel") => "cancel-requested",
            ("running" or "cancel-requested", "mark-uncertain") => "review-required",
            _ => throw new InvalidDataException("Native candidate supervision: unsupported or unsafe queue transition.")
        };
        return state with { Status = next, Revision = checked(state.Revision + 1) };
    }
}
