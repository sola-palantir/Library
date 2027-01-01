// Candidate-only presentation contract. The durable controller is the authority;
// a browser cannot create a claim, approval, receipt or arbitrary media
// operation. Managed mode requests launch of an exact preapproved plan only.
export type CandidateMode =
  | "invented-queue"
  | "native-evidence"
  | "managed-native";
export const fullTitleScope = "admin-reviewed-strict-full-title-v1" as const;
export type CandidateScope = typeof fullTitleScope;
export type CandidateAction = "pause" | "resume" | "cancel";
export type CandidateRequestAction = CandidateAction | "start";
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
export type ReceiptVerification = {
  sessionId: string;
  sequence: number;
  phase: string;
  observedUtc: string;
  expiresUtc: string;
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
  receiptVerification?: ReceiptVerification | null;
  lastContactUtc?: string | null;
  reviewReason?: string | null;
  completedCandidate?: {
    version: number;
    pairingSha256: string;
    authorizationSha256: string;
    sessionId?: string;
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
  launchAllowed?: boolean;
  launchPending?: boolean;
};
export type CandidateQueueView = {
  mode: CandidateMode;
  label: string;
  controlToken: string | null;
  jobs: CandidateJob[];
  scope?: CandidateScope | null;
  approvedFromUtc?: string | null;
  approvedUntilUtc?: string | null;
  approvedPlanSha256?: string | null;
};

export const validMode = (value: unknown): value is CandidateMode =>
  value === "invented-queue" ||
  value === "native-evidence" ||
  value === "managed-native";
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

// These are the exact current strict native receipt-reproof phases. This
// presentation allowlist intentionally does not expand to unqualified DTS
// reproof, arbitrary phase strings, or user-provided progress percentages.
const receiptPhases = [
  ["receipt-hash-before", "Checking source, candidate and journal hashes"],
  ["preflight-inventory", "Rechecking source inventory"],
  ["preflight-frames", "Rechecking source frames"],
  ["preflight-packets", "Rechecking source packet evidence"],
  ["verify-inventory", "Rechecking candidate inventory"],
  ["verify-frames", "Rechecking candidate frames"],
  ["verify-packets", "Rechecking copied candidate packets"],
  ["verify-decode", "Repeating complete candidate decode"],
  ["verify-hashes", "Rechecking source and candidate hashes"],
  ["receipt-hash-after", "Final pinned source and journal hash checks"],
] as const;
const utcMilliseconds = (value: unknown): number | null => {
  // Native UTC DateTimeOffset JSON is either Z or +00:00, with optional
  // seven-digit fractional seconds. Don't accept local/ambiguous offsets.
  if (
    typeof value !== "string" ||
    !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|\+00:00)$/.test(
      value,
    )
  )
    return null;
  const time = Date.parse(value);
  return Number.isFinite(time) &&
    new Date(time).toISOString().slice(0, 19) === value.slice(0, 19)
    ? time
    : null;
};
function receiptShape(value: unknown): value is ReceiptVerification {
  if (
    !object(value) ||
    !idShape(value.sessionId) ||
    !positiveInt(value.sequence) ||
    value.sequence > 2048 ||
    typeof value.phase !== "string" ||
    Object.keys(value).length !== 5
  )
    return false;
  const rank = receiptPhases.findIndex(([phase]) => phase === value.phase);
  const observed = utcMilliseconds(value.observedUtc);
  const expires = utcMilliseconds(value.expiresUtc);
  return (
    rank >= 0 &&
    value.sequence >= rank + 1 &&
    observed !== null &&
    expires !== null &&
    observed < expires &&
    expires - observed <= 12 * 60 * 60 * 1000
  );
}
function receiptSnapshotShape(snapshot: Record<string, unknown>) {
  if (snapshot.receiptVerification == null) return true;
  const receipt = snapshot.receiptVerification;
  const claim = snapshot.claim;
  const completed = snapshot.completedCandidate;
  if (!receiptShape(receipt) || !object(claim) || !idShape(claim.claimId))
    return false;
  const observed = utcMilliseconds(receipt.observedUtc);
  const expires = utcMilliseconds(receipt.expiresUtc);
  const contact = utcMilliseconds(snapshot.lastContactUtc);
  const claimed = utcMilliseconds(claim.claimedUtc);
  const claimExpiry = utcMilliseconds(claim.expiresUtc);
  if (
    observed === null ||
    expires === null ||
    contact !== observed ||
    claimed === null ||
    claimExpiry === null ||
    observed < claimed ||
    expires > claimExpiry ||
    (completed != null &&
      (!object(completed) || completed.sessionId !== receipt.sessionId))
  )
    return false;
  const progress = snapshot.progress;
  const state = snapshot.state;
  // Receipt telemetry never manufactures a 100% progress or terminal state.
  // It may be retained as history after the running claim stops.
  return (
    object(progress) &&
    progress.phase === "candidate-ready" &&
    progress.completedMilestones === 11 &&
    progress.totalMilestones === 11 &&
    positiveInt(progress.candidateBytes) &&
    object(state) &&
    typeof state.status === "string" &&
    [
      "running",
      "cancel-requested",
      "review-required",
      "candidate-completed",
    ].includes(state.status) &&
    (state.status !== "running" ||
      (snapshot.completedCandidate == null &&
        snapshot.quarantinedResult == null))
  );
}

// Fail closed for an incorrect or inconsistent response envelope. This checks
// presentation structure, not native proof validity or sender authority.
export function parseCandidateQueue(value: unknown): CandidateQueueView {
  if (
    !object(value) ||
    !validMode(value.mode) ||
    typeof value.label !== "string" ||
    !Array.isArray(value.jobs) ||
    value.jobs.length > 256 ||
    (value.mode !== "native-evidence"
      ? typeof value.controlToken !== "string" ||
        !/^[a-f0-9]{64}$/.test(value.controlToken)
      : value.controlToken !== null)
  )
    throw new Error("Candidate queue response unavailable or inconsistent.");
  const from = utcMilliseconds(value.approvedFromUtc);
  const until = utcMilliseconds(value.approvedUntilUtc);
  if (value.scope === fullTitleScope) {
    if (
      value.mode !== "managed-native" ||
      value.jobs.length !== 1 ||
      from === null ||
      until === null ||
      until <= from ||
      until - from > 24 * 60 * 60 * 1000 ||
      !digestShape(value.approvedPlanSha256)
    )
      throw new Error("Full-title approved scope unavailable or inconsistent.");
  } else if (
    value.scope != null ||
    value.approvedFromUtc != null ||
    value.approvedUntilUtc != null ||
    value.approvedPlanSha256 != null
  ) {
    throw new Error("Unexpected candidate approval scope.");
  }
  const ids = new Set<string>();
  for (const row of value.jobs) {
    if (
      !object(row) ||
      !idShape(row.jobId) ||
      ids.has(row.jobId) ||
      typeof row.sourceLabel !== "string" ||
      (row.launchAllowed !== undefined &&
        typeof row.launchAllowed !== "boolean") ||
      (row.launchPending !== undefined &&
        typeof row.launchPending !== "boolean") ||
      (value.mode !== "managed-native" &&
        (row.launchAllowed === true || row.launchPending === true)) ||
      !knownProfile(row.profile) ||
      !digestShape(row.sourceSha256) ||
      !digestShape(row.commandSha256) ||
      !digestShape(row.sourceProofSha256) ||
      !object(row.command) ||
      row.command.jobId !== row.jobId ||
      row.command.profile !== row.profile ||
      (value.scope === fullTitleScope &&
        (row.command.dtsDurationPolicy != null ||
          (object(row.command.sourceReview) &&
            row.command.sourceReview.editorialClockPolicy != null))) ||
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
      !receiptSnapshotShape(row.snapshot) ||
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
  launchPending = false,
): CandidateAction[] {
  if (
    (mode !== "invented-queue" && mode !== "managed-native") ||
    !nonnegativeInt(snapshot.state.revision)
  )
    return [];
  // While a launch is being claimed, do not race queued state controls.
  // Once a durable running claim exists the cancellation request remains
  // available even if the manager reports launch work still in flight.
  if (
    mode === "managed-native" &&
    launchPending &&
    snapshot.state.status !== "running"
  )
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

// Launch is a request against the exact immutable command/revision advertised
// by the managed controller. Missing capability flags fail closed.
export function canStartCandidate(
  mode: CandidateMode,
  job: CandidateJob,
  attempted = false,
): boolean {
  return (
    mode === "managed-native" &&
    !attempted &&
    job.launchAllowed === true &&
    job.launchPending === false &&
    job.snapshot.state.status === "queued" &&
    job.snapshot.state.jobId === job.jobId &&
    job.snapshot.state.commandSha256 === job.commandSha256 &&
    idShape(job.jobId) &&
    digestShape(job.commandSha256) &&
    nonnegativeInt(job.snapshot.state.revision)
  );
}
export function candidateStartKey(job: CandidateJob): string {
  return (
    job.jobId + ":" + job.snapshot.state.revision + ":" + job.commandSha256
  );
}
export function candidateStartRequest(job: CandidateJob) {
  return {
    expectedRevision: job.snapshot.state.revision,
    commandSha256: job.commandSha256,
  };
}
export function fullTitleApprovalActive(
  view: CandidateQueueView,
  now = Date.now(),
): boolean {
  if (view.scope !== fullTitleScope) return true;
  const from = utcMilliseconds(view.approvedFromUtc),
    until = utcMilliseconds(view.approvedUntilUtc);
  return from !== null && until !== null && from <= now && now < until;
}
export function candidateModePresentation(
  mode: CandidateMode | undefined,
  scope?: CandidateScope | null,
) {
  if (mode === "managed-native" && scope === fullTitleScope)
    return {
      badge: "Approved full-title · isolated",
      title: "Administrator-reviewed strict full-title candidate",
      notice:
        "One exact locally approved source, command and profile may run within its fixed UTC approval window. No renewal, automatic retry, source replacement, catalog import, promotion or archive authorization.",
      origin:
        "Administrator-reviewed immutable full-title plan · actual native evidence when reported",
      receiptTitle: "Accepted full-title staging evidence",
      receiptNote:
        "Candidate-only receipt records historical native staging verification. This page does not re-inspect current media bytes. Not archive eligible, not catalog media, and no source replacement or deletion authorized.",
      receiptCount: "Candidate receipts accepted",
    };
  if (mode === "managed-native")
    return {
      badge: "Managed native qualification",
      title: "Managed generated native qualification",
      notice:
        "Start only the exact preapproved generated candidate plan. Observed native worker progress and staging-only accepted receipts; no production encoding, source replacement, catalog import, or archive authorization.",
      origin:
        "Preapproved generated native plan · actual worker evidence when reported",
      receiptTitle: "Accepted native staging evidence",
      receiptNote:
        "Generated managed candidate-only receipt accepted. This page does not re-inspect media bytes. Not archive eligible, not catalog media, and no source replacement or deletion authorized.",
      receiptCount: "Candidate receipts accepted",
    };
  if (mode === "native-evidence")
    return {
      badge: "Native evidence · read-only",
      title: "Read-only native qualification evidence",
      notice:
        "Historical generated staging-only receipt evidence; this page does not inspect current media bytes. No real encode can be launched, and no source, catalog, or archive action is authorized.",
      origin:
        "Historical generated native evidence (not fresh media inspection)",
      receiptTitle: "Accepted native staging evidence",
      receiptNote:
        "Historical generated candidate-only receipt. This page does not inspect current media bytes. Not archive eligible, not catalog media, and no source replacement or deletion authorized.",
      receiptCount: "Candidate receipts accepted",
    };
  return {
    badge: mode ? "Invented queue" : "Loading",
    title: mode ? "Invented queue simulation" : "Isolated qualification only",
    notice:
      "Simulated progress and queue controls only. No real encode, source changes, catalog import, or archive authorization.",
    origin: "Invented structural fixture (not native proof)",
    receiptTitle: "Invented candidate receipt",
    receiptNote:
      "Invented test receipt. This does not establish an actual encode or media verification.",
    receiptCount: "Invented receipts",
  };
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
// A receipt observation conveys contact and phase, never a percent, ETA,
// verified receipt, or authority. Real verification is live only for the
// currently running managed claim with a recent, unexpired observation.
export function receiptVerificationView(
  snapshot: CandidateSnapshot,
  mode: CandidateMode,
  online: boolean,
  now = Date.now(),
) {
  const receipt = snapshot.receiptVerification;
  if (
    !receiptShape(receipt) ||
    !receiptSnapshotShape(snapshot as unknown as Record<string, unknown>)
  )
    return null;
  const phase = receiptPhases.find(([key]) => key === receipt.phase)!;
  const observed = utcMilliseconds(receipt.observedUtc)!;
  const expires = utcMilliseconds(receipt.expiresUtc)!;
  const running = snapshot.state.status === "running";
  const simulated = mode === "invented-queue";
  const expired = now >= expires;
  // Native receipt heartbeats are bounded 30-second observations. A missing
  // update is not failure and a previous heartbeat does not prove liveness.
  const recent =
    Number.isFinite(now) &&
    now >= observed &&
    now - observed <= 60_000 &&
    !expired;
  const live = mode === "managed-native" && online && running && recent;
  let title: string;
  let contact: string;
  if (simulated) {
    title = running
      ? "Invented receipt re-verification observation"
      : "Invented historical receipt re-verification observation";
    contact =
      "Simulated browser presentation only · no authenticated native receipt observation.";
  } else if (live) {
    title = "Re-verifying signed receipt";
    contact =
      "Recent authenticated phase observation · awaiting accepted receipt.";
  } else if (mode === "managed-native" && online && running) {
    title = "Receipt re-verification · last observation";
    contact = expired
      ? "Receipt deadline passed · awaiting controller disposition, not a completion or failure assertion."
      : now < observed
        ? "Observation timestamp is ahead of the local clock; liveness unavailable."
        : "Waiting for fresh authenticated queue contact; no current liveness claim.";
  } else {
    title = "Historical receipt re-verification observation";
    contact =
      snapshot.state.status === "cancel-requested"
        ? "Cancellation requested · last observation only; stop is not confirmed."
        : "Last observation only · no active receipt verification claim.";
  }
  return {
    title,
    contact,
    live,
    simulated,
    phaseLabel: phase[1],
    observedUtc: receipt.observedUtc,
    expiresUtc: receipt.expiresUtc,
    sequence: receipt.sequence,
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
