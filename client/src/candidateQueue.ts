// Candidate-only presentation contract. The durable controller is the authority;
// a browser never issues a claim, approval, receipt, or media operation.
export type CandidateMode = "invented-queue" | "native-evidence";
export type CandidateAction = "pause" | "resume" | "cancel";
type Observation = { bytes: number; ticks: number; identity: string };
type Source = {
  rootId: string;
  relativePath: string;
  observation: Observation;
  sha256: string;
};
type ReviewedTrack = { index: number; language: string; role: string };
export type CandidateCommand = {
  sourceReview: {
    review: {
      source: Source;
      sourceAssetId: number;
      sourceCopyId: number;
      originalLanguages: string[];
      tracks: ReviewedTrack[];
      confirmSourceComplete: boolean;
    };
    algorithm: string;
    editorialClockPolicy?: string | null;
  };
  sourceProofSha256: string;
  jobId: string;
  targetRootId: string;
  profile: string;
  confirmFullTitle: boolean;
  dtsDurationPolicy?: string | null;
};
export type CandidateProgress = {
  sequence: number;
  phase: string;
  candidateBytes: number;
  maximumBytes: number;
  completedMilestones: number;
  totalMilestones: number;
  framesEncoded?: number | null;
  totalFrames?: number | null;
  framesPerSecond?: number | null;
  encodeEtaSeconds?: number | null;
};
export type CandidateSnapshot = {
  state: {
    jobId: string;
    status: string;
    revision: number;
    commandSha256: string;
    approvalId: string;
    grantId: string;
    workerId: string;
    approvalSha256: string;
    grantSha256: string;
  };
  claim?: {
    claimId: string;
    claimedUtc: string;
    expiresUtc: string;
    command: CandidateCommand;
  } | null;
  progress?: CandidateProgress | null;
  lastContactUtc?: string | null;
  reviewReason?: string | null;
  completedCandidate?: {
    version: number;
    pairingSha256: string;
    authorizationSha256: string;
    signedReceiptSha256: string;
    proposalSha256: string;
    nativeResultSha256: string;
    candidate: Source;
    acceptedUtc: string;
    archiveEligible: boolean;
    executable: boolean;
  } | null;
  quarantinedResult?: {
    proposalSha256: string;
    receivedUtc: string;
    proposal?: { candidate?: Source };
  } | null;
};
export type CandidateJob = {
  jobId: string;
  sourceLabel: string;
  sourceSha256: string;
  commandSha256: string;
  sourceProofSha256: string;
  profile: string;
  command: CandidateCommand;
  snapshot: CandidateSnapshot;
};
export type CandidateQueueView = {
  mode: CandidateMode;
  label: string;
  controlToken: string | null;
  jobs: CandidateJob[];
};

export const validMode = (value: unknown): value is CandidateMode =>
  value === "invented-queue" || value === "native-evidence";
const nonnegativeInt = (value: unknown): value is number =>
  typeof value === "number" && Number.isSafeInteger(value) && value >= 0;
const positiveInt = (value: unknown): value is number =>
  nonnegativeInt(value) && value > 0;
const finitePositive = (value: unknown): value is number =>
  typeof value === "number" && Number.isFinite(value) && value > 0;
const finiteNonnegative = (value: unknown): value is number =>
  typeof value === "number" && Number.isFinite(value) && value >= 0;
const digestShape = (value: unknown): value is string =>
  typeof value === "string" &&
  /^[a-f0-9]{64}$/.test(value) &&
  /[^0]/.test(value);
const idShape = (value: unknown): value is string =>
  typeof value === "string" &&
  /^[a-f0-9]{32}$/.test(value) &&
  /[^0]/.test(value);
const object = (value: unknown): value is Record<string, unknown> =>
  value !== null && typeof value === "object" && !Array.isArray(value);
const optionalString = (value: unknown) =>
  value === null || value === undefined || typeof value === "string";
const sourceShape = (value: unknown) =>
  object(value) &&
  typeof value.rootId === "string" &&
  typeof value.relativePath === "string" &&
  digestShape(value.sha256) &&
  object(value.observation) &&
  positiveInt(value.observation.bytes) &&
  typeof value.observation.identity === "string";
const knownProfile = (value: unknown) =>
  value === "protected-reviewed-pps-v2-1080-rf20-slow-v1" ||
  value === "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1";

// Fail closed for an incorrect or inconsistent response envelope. This checks
// presentation structure, not native proof validity or sender authority.
export function parseCandidateQueue(value: unknown): CandidateQueueView {
  if (
    !object(value) ||
    !validMode(value.mode) ||
    typeof value.label !== "string" ||
    !Array.isArray(value.jobs) ||
    value.jobs.length > 256 ||
    (value.mode === "invented-queue"
      ? typeof value.controlToken !== "string" ||
        !/^[a-f0-9]{64}$/.test(value.controlToken)
      : value.controlToken !== null)
  )
    throw new Error("Candidate queue response unavailable or inconsistent.");
  const ids = new Set<string>();
  for (const row of value.jobs) {
    if (
      !object(row) ||
      !idShape(row.jobId) ||
      ids.has(row.jobId) ||
      typeof row.sourceLabel !== "string" ||
      !knownProfile(row.profile) ||
      !digestShape(row.sourceSha256) ||
      !digestShape(row.commandSha256) ||
      !digestShape(row.sourceProofSha256) ||
      !object(row.command) ||
      row.command.jobId !== row.jobId ||
      row.command.profile !== row.profile ||
      row.command.sourceProofSha256 !== row.sourceProofSha256 ||
      typeof row.command.targetRootId !== "string" ||
      row.command.confirmFullTitle !== true ||
      !optionalString(row.command.dtsDurationPolicy) ||
      !object(row.command.sourceReview) ||
      !optionalString(row.command.sourceReview.editorialClockPolicy) ||
      !object(row.command.sourceReview.review) ||
      row.command.sourceReview.review.confirmSourceComplete !== true ||
      !positiveInt(row.command.sourceReview.review.sourceAssetId) ||
      !positiveInt(row.command.sourceReview.review.sourceCopyId) ||
      !Array.isArray(row.command.sourceReview.review.originalLanguages) ||
      !row.command.sourceReview.review.originalLanguages.every(
        (lang) => typeof lang === "string",
      ) ||
      !Array.isArray(row.command.sourceReview.review.tracks) ||
      !row.command.sourceReview.review.tracks.every(
        (track) =>
          object(track) &&
          nonnegativeInt(track.index) &&
          typeof track.language === "string" &&
          typeof track.role === "string",
      ) ||
      !object(row.command.sourceReview.review.source) ||
      !sourceShape(row.command.sourceReview.review.source) ||
      row.command.sourceReview.review.source.sha256 !== row.sourceSha256 ||
      !object(row.snapshot) ||
      !object(row.snapshot.state) ||
      row.snapshot.state.jobId !== row.jobId ||
      row.snapshot.state.commandSha256 !== row.commandSha256 ||
      typeof row.snapshot.state.status !== "string" ||
      !nonnegativeInt(row.snapshot.state.revision) ||
      !idShape(row.snapshot.state.approvalId) ||
      !idShape(row.snapshot.state.grantId) ||
      !idShape(row.snapshot.state.workerId) ||
      !optionalString(row.snapshot.reviewReason) ||
      !optionalString(row.snapshot.lastContactUtc) ||
      (row.snapshot.claim != null &&
        (!object(row.snapshot.claim) ||
          !idShape(row.snapshot.claim.claimId) ||
          typeof row.snapshot.claim.claimedUtc !== "string" ||
          typeof row.snapshot.claim.expiresUtc !== "string")) ||
      (row.snapshot.quarantinedResult != null &&
        (!object(row.snapshot.quarantinedResult) ||
          !digestShape(row.snapshot.quarantinedResult.proposalSha256) ||
          typeof row.snapshot.quarantinedResult.receivedUtc !== "string" ||
          (row.snapshot.quarantinedResult.proposal != null &&
            (!object(row.snapshot.quarantinedResult.proposal) ||
              (row.snapshot.quarantinedResult.proposal.candidate != null &&
                !sourceShape(
                  row.snapshot.quarantinedResult.proposal.candidate,
                ))))))
    )
      throw new Error("Candidate queue response unavailable or inconsistent.");
    ids.add(row.jobId);
  }
  return value as unknown as CandidateQueueView;
}

export function candidateActions(
  mode: CandidateMode,
  snapshot: CandidateSnapshot,
): CandidateAction[] {
  if (mode !== "invented-queue" || !nonnegativeInt(snapshot.state.revision))
    return [];
  switch (snapshot.state.status) {
    case "queued":
      return ["pause", "cancel"];
    case "paused":
      return ["resume", "cancel"];
    case "running":
      return ["cancel"];
    default:
      return [];
  }
}

// Presentation guard only. Never infer receipt acceptance from 11/11 progress
// or a proposed result; both are distinct from an accepted durable receipt.
export function completedCandidate(snapshot: CandidateSnapshot) {
  const receipt = snapshot.completedCandidate;
  const candidate = receipt?.candidate;
  return (
    snapshot.state.status === "candidate-completed" &&
    receipt?.version === 1 &&
    receipt.archiveEligible === false &&
    receipt.executable === false &&
    [
      receipt.signedReceiptSha256,
      receipt.nativeResultSha256,
      receipt.proposalSha256,
      receipt.pairingSha256,
      receipt.authorizationSha256,
      candidate?.sha256,
    ].every(digestShape) &&
    typeof candidate?.rootId === "string" &&
    candidate.rootId.length > 0 &&
    typeof candidate.relativePath === "string" &&
    candidate.relativePath.endsWith(".mkv") &&
    positiveInt(candidate.observation?.bytes) &&
    typeof receipt.acceptedUtc === "string" &&
    Number.isFinite(Date.parse(receipt.acceptedUtc))
  );
}

const statuses: Record<string, [string, string]> = {
  queued: ["Queued", ""],
  paused: ["Paused", "warning"],
  running: ["Running", "active"],
  "cancel-requested": ["Cancel requested", "warning"],
  cancelled: ["Cancelled", ""],
  "review-required": ["Review required", "review"],
  "candidate-completed": ["Candidate completed", "accepted"],
};
export function candidateStatus(snapshot: CandidateSnapshot): [string, string] {
  if (
    snapshot.state.status === "candidate-completed" &&
    !completedCandidate(snapshot)
  )
    return ["Completion unconfirmed", "review"];
  return Object.hasOwn(statuses, snapshot.state.status)
    ? statuses[snapshot.state.status]
    : ["Unknown state", "review"];
}
const phases: Record<string, [number, string]> = {
  "hashing-source": [0, "Hashing pinned source"],
  "preflight-inventory": [1, "Reviewing source inventory"],
  "preflight-frames": [2, "Verifying source frames"],
  "preflight-packets": [3, "Verifying copied source packets"],
  encoding: [4, "Encoding protected candidate"],
  "verify-inventory": [5, "Checking candidate inventory"],
  "verify-frames": [6, "Checking candidate frames"],
  "verify-packets": [7, "Checking copied packet evidence"],
  "verify-dts-packets": [7, "Checking DTS packet representation"],
  "verify-dts-frames": [7, "Checking decoded DTS frame evidence"],
  "verify-decode": [8, "Decoding candidate for verification"],
  "verify-hashes": [9, "Verifying source and candidate digests"],
  publishing: [10, "Publishing verified staging candidate"],
  reconciling: [10, "Reconciling retained checkpoint"],
  "candidate-ready": [11, "Candidate-ready telemetry · receipt separate"],
};
export function candidateProgress(snapshot: CandidateSnapshot) {
  const p = snapshot.progress;
  const phase =
    p && Object.hasOwn(phases, p.phase) ? phases[p.phase] : undefined;
  const milestones =
    p && phase && p.totalMilestones === 11 && p.completedMilestones === phase[0]
      ? { value: phase[0], max: 11 }
      : null;
  const bytes =
    p &&
    nonnegativeInt(p.candidateBytes) &&
    positiveInt(p.maximumBytes) &&
    p.candidateBytes <= p.maximumBytes
      ? { value: p.candidateBytes, max: p.maximumBytes }
      : null;
  const frames =
    p?.phase === "encoding" &&
    nonnegativeInt(p.framesEncoded) &&
    positiveInt(p.totalFrames) &&
    p.framesEncoded <= p.totalFrames
      ? { value: p.framesEncoded, max: p.totalFrames }
      : null;
  const fps =
    frames && finitePositive(p?.framesPerSecond) ? p.framesPerSecond : null;
  const eta =
    fps !== null && finiteNonnegative(p?.encodeEtaSeconds)
      ? p.encodeEtaSeconds
      : null;
  return {
    label: phase?.[1],
    phase: p?.phase,
    milestones,
    bytes,
    frames,
    fps,
    eta,
  };
}
export function candidateProfile(profile: string) {
  switch (profile) {
    case "protected-reviewed-pps-v2-1080-rf20-slow-v1":
      return "CPU Archive · x265 RF20";
    case "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1":
      return "GPU Fast · NVENC P7/HQ · CQ24";
    default:
      return "Unrecognized profile";
  }
}
export function encodeDuration(value: number | null) {
  if (!finiteNonnegative(value)) return "Unavailable";
  const seconds = Math.ceil(value);
  const hours = Math.floor(seconds / 3600);
  const minutes = Math.floor((seconds % 3600) / 60);
  return (
    (hours ? hours + "h " : "") +
    (minutes || hours ? minutes + "m " : "") +
    (seconds % 60) +
    "s"
  );
}
