// Candidate-only presentation contract. The durable controller is the authority;
// a browser cannot create a claim, approval, receipt or arbitrary media
// operation. Managed mode requests launch of an exact preapproved plan only.
export type CandidateMode =
  | "invented-queue"
  | "native-evidence"
  | "managed-native"
  | "managed-recovery";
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
    jobId?: string;
    commandSha256?: string;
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
export type RecoveryStatus =
  | "queued"
  | "running"
  | "cancel-requested"
  | "review-required"
  | "recovery-completed"
  | "cancelled";
export type CandidateRecovery = {
  jobId: string;
  command: CandidateCommand;
  commandSha256: string;
  recoveryPlanSha256: string;
  reviewSha256: string;
  approvedRecoveryEvidenceSha256: string;
  historicalCandidate: Source;
  reconcile: boolean;
  approvedFromUtc: string;
  approvedUntilUtc: string;
  status: RecoveryStatus;
  revision: number;
  claimId: string | null;
  phase: string | null;
  sequence: number | null;
  lastContactUtc: string | null;
  completedCandidate: Source | null;
  resultSha256: string | null;
  failureCategory: string | null;
  launchAllowed: boolean;
  cancelAllowed: boolean;
  terminalReceiptEligible: false;
  executable: false;
  archiveEligible: false;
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
  catalogSelectionSha256?: string | null;
  queueInstanceId?: string | null;
  installedQualificationOnly?: boolean | null;
  catalogAuthoritySha256?: string | null;
  catalogAuthorityScope?: string | null;
  catalogAuthorityExpiresUtc?: string | null;
  recovery?: CandidateRecovery;
};

export const validMode = (value: unknown): value is CandidateMode =>
  value === "invented-queue" ||
  value === "native-evidence" ||
  value === "managed-native" ||
  value === "managed-recovery";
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

// Recovery is a separate evidence-only state machine. It must never be
// projected into the ordinary queue, encode metrics or receipt authority.
const recoveryPhases: Record<string, string> = {
  "recovery-hash-before":
    "Checking pinned source, retained candidate and intent",
  "preflight-inventory": "Rechecking source inventory",
  "preflight-frames": "Rechecking source frames",
  "preflight-packets": "Rechecking source packet evidence",
  "verify-inventory": "Checking retained candidate inventory",
  "verify-frames": "Checking retained candidate frames",
  "verify-packets": "Checking copied packet evidence",
  "verify-dts-packets": "Checking DTS packet representation",
  "verify-dts-frames": "Checking decoded DTS frame evidence",
  "verify-decode": "Decoding candidate for verification",
  "verify-hashes": "Verifying source and candidate digests",
  "recovery-hash-after":
    "Final pinned source, candidate and journal hash checks",
  "recovery-publishing": "Publishing verified staging candidate",
  "recovery-intent": "Recovery intent checkpoint reported",
  "recovery-verified": "Verified partial checkpoint reported",
  "recovery-published": "Staging publication checkpoint reported",
  "recovery-completed":
    "Final recovery checkpoint reported · acceptance pending",
};
const recoveryStatuses: Record<RecoveryStatus, string> = {
  queued: "Review required · ready for approved recovery",
  running: "Verification active",
  "cancel-requested": "Cancellation requested",
  "review-required": "Review required",
  "recovery-completed": "Recovered staging candidate",
  cancelled: "Cancelled before verification",
};
function recoveryShape(value: unknown): value is CandidateRecovery {
  if (!object(value)) return false;
  const command = value.command;
  const historical = value.historicalCandidate;
  const final = value.completedCandidate;
  const from = utcMilliseconds(value.approvedFromUtc);
  const until = utcMilliseconds(value.approvedUntilUtc);
  const contact = utcMilliseconds(value.lastContactUtc);
  if (
    !idShape(value.jobId) ||
    ![
      value.commandSha256,
      value.recoveryPlanSha256,
      value.reviewSha256,
      value.approvedRecoveryEvidenceSha256,
    ].every(digestShape) ||
    !object(command) ||
    command.jobId !== value.jobId ||
    !knownProfile(command.profile) ||
    !digestShape(command.sourceProofSha256) ||
    command.confirmFullTitle !== true ||
    command.dtsDurationPolicy !==
      "diagnostic-dts-hdma-matroska-default-duration-v1" ||
    !object(command.sourceReview) ||
    !object(command.sourceReview.review) ||
    command.sourceReview.review.confirmSourceComplete !== true ||
    !sourceShape(command.sourceReview.review.source) ||
    !object(historical) ||
    !sourceShape(historical) ||
    historical.rootId !== command.targetRootId ||
    !object(historical.observation) ||
    // Native NTFS ticks can exceed JS safe integer range. The controller
    // validates the exact Int64 value; this display checks only represented values.
    !finiteNonnegative(historical.observation.ticks) ||
    !Number.isInteger(historical.observation.ticks) ||
    typeof value.reconcile !== "boolean" ||
    from === null ||
    until === null ||
    until <= from ||
    until - from > 12 * 60 * 60 * 1000 ||
    typeof value.status !== "string" ||
    !Object.hasOwn(recoveryStatuses, value.status) ||
    !nonnegativeInt(value.revision) ||
    (value.sequence !== null &&
      (!positiveInt(value.sequence) || value.sequence > 32768)) ||
    (value.claimId !== null && !idShape(value.claimId)) ||
    (value.phase !== null &&
      (typeof value.phase !== "string" ||
        !Object.hasOwn(recoveryPhases, value.phase))) ||
    (value.lastContactUtc !== null && (contact === null || contact < from)) ||
    !optionalString(value.failureCategory) ||
    typeof value.launchAllowed !== "boolean" ||
    typeof value.cancelAllowed !== "boolean" ||
    value.terminalReceiptEligible !== false ||
    value.executable !== false ||
    value.archiveEligible !== false ||
    (value.launchAllowed && value.status !== "queued") ||
    (value.cancelAllowed && !["queued", "running"].includes(value.status))
  )
    return false;
  if (
    (value.phase === null) !== (value.sequence === null) ||
    (value.phase === null) !== (value.lastContactUtc === null) ||
    (value.phase !== null && value.claimId === null) ||
    (["running", "cancel-requested", "recovery-completed"].includes(
      value.status,
    ) &&
      value.claimId === null) ||
    (["queued", "cancelled"].includes(value.status) && value.claimId !== null)
  )
    return false;
  const prefix =
    command.profile === "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1"
      ? "reviewed-pps-nvenc-cq24"
      : "reviewed-pps-rf20";
  const destination = prefix + "-" + value.jobId + ".mkv";
  if (historical.relativePath !== destination + ".partial") return false;
  if (value.status !== "recovery-completed")
    return final === null && value.resultSha256 === null;
  return (
    object(final) &&
    sourceShape(final) &&
    object(final.observation) &&
    final.relativePath === destination &&
    final.rootId === historical.rootId &&
    final.sha256 === historical.sha256 &&
    final.observation.identity === historical.observation.identity &&
    final.observation.bytes === historical.observation.bytes &&
    final.observation.ticks === historical.observation.ticks &&
    digestShape(value.resultSha256) &&
    !value.launchAllowed &&
    !value.cancelAllowed
  );
}

export function recoveryApprovalActive(
  recovery: CandidateRecovery,
  now = Date.now(),
) {
  const from = utcMilliseconds(recovery.approvedFromUtc);
  const until = utcMilliseconds(recovery.approvedUntilUtc);
  return (
    from !== null &&
    until !== null &&
    until - from <= 12 * 60 * 60 * 1000 &&
    from <= now &&
    now < until
  );
}
export function canRecoverCandidate(
  recovery: CandidateRecovery,
  attempted: boolean,
  now = Date.now(),
) {
  return (
    recovery.status === "queued" &&
    recovery.launchAllowed &&
    !attempted &&
    recoveryApprovalActive(recovery, now)
  );
}
export function recoveryRequest(recovery: CandidateRecovery) {
  return {
    expectedRevision: recovery.revision,
    commandSha256: recovery.commandSha256,
    recoveryPlanSha256: recovery.recoveryPlanSha256,
  };
}
export function recoveryStatus(recovery: CandidateRecovery) {
  return recoveryStatuses[recovery.status];
}
export function recoveryPhase(
  recovery: CandidateRecovery,
  online: boolean,
  now = Date.now(),
) {
  const contact = utcMilliseconds(recovery.lastContactUtc);
  const recent =
    online &&
    recovery.status === "running" &&
    contact !== null &&
    now >= contact &&
    now - contact <= 60_000 &&
    recoveryApprovalActive(recovery, now);
  return {
    label: recovery.phase
      ? recoveryPhases[recovery.phase]
      : "No verification phase observed",
    recent,
    contact: recent
      ? "Recent controller phase observation"
      : "Last observation only · current liveness unconfirmed",
  };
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
  if (value.mode === "managed-recovery") {
    if (
      value.jobs.length !== 0 ||
      value.scope != null ||
      value.approvedPlanSha256 != null ||
      value.catalogSelectionSha256 != null ||
      value.queueInstanceId != null ||
      value.installedQualificationOnly != null ||
      value.catalogAuthoritySha256 != null ||
      value.catalogAuthorityScope != null ||
      value.catalogAuthorityExpiresUtc != null ||
      value.approvedFromUtc != null ||
      value.approvedUntilUtc != null ||
      !recoveryShape(value.recovery)
    )
      throw new Error(
        "Recovery evidence or controller state unavailable or inconsistent.",
      );
    return value as unknown as CandidateQueueView;
  }
  if (value.recovery != null)
    throw new Error("Unexpected recovery disposition.");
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
      !digestShape(value.approvedPlanSha256) ||
      (value.catalogSelectionSha256 != null &&
        !digestShape(value.catalogSelectionSha256))
    )
      throw new Error("Full-title approved scope unavailable or inconsistent.");
  } else if (
    value.scope != null ||
    value.approvedFromUtc != null ||
    value.approvedUntilUtc != null ||
    value.approvedPlanSha256 != null ||
    value.catalogSelectionSha256 != null
  ) {
    throw new Error("Unexpected candidate approval scope.");
  }
  const authorityUntil = utcMilliseconds(value.catalogAuthorityExpiresUtc);
  if (value.catalogSelectionSha256 != null) {
    if (
      !(
        (value.installedQualificationOnly === true &&
          value.catalogAuthorityScope ===
            "generated-installed-catalog-currency-v1") ||
        (value.installedQualificationOnly === false &&
          value.catalogAuthorityScope === "installed-catalog-currency-v1")
      ) ||
      !digestShape(value.catalogAuthoritySha256) ||
      authorityUntil === null ||
      from === null ||
      until === null ||
      authorityUntil <= from ||
      authorityUntil > until
    )
      throw new Error(
        "Exact generated installed catalog authority unavailable.",
      );
  } else if (
    value.installedQualificationOnly != null ||
    value.catalogAuthoritySha256 != null ||
    value.catalogAuthorityScope != null ||
    value.catalogAuthorityExpiresUtc != null
  )
    throw new Error("Unexpected installed catalog authority.");
  if (
    value.queueInstanceId != null &&
    (!idShape(value.queueInstanceId) || value.catalogSelectionSha256 == null)
  )
    throw new Error("Unexpected installed queue identity.");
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

// Installed candidate workspace must be bound to the exact approved catalog
// selection. Standalone/generated historic qualification views remain valid
// only in their existing fixture workspace; no automatic mode substitution.
export function isInstalledCandidateView(view: CandidateQueueView): boolean {
  return (
    view.mode === "managed-native" &&
    view.scope === fullTitleScope &&
    view.jobs.length === 1 &&
    digestShape(view.approvedPlanSha256) &&
    digestShape(view.catalogSelectionSha256) &&
    ((view.installedQualificationOnly === true &&
      view.catalogAuthorityScope ===
        "generated-installed-catalog-currency-v1") ||
      (view.installedQualificationOnly === false &&
        view.catalogAuthorityScope === "installed-catalog-currency-v1")) &&
    digestShape(view.catalogAuthoritySha256) &&
    utcMilliseconds(view.catalogAuthorityExpiresUtc) !== null
  );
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
  const authorityUntil = utcMilliseconds(view.catalogAuthorityExpiresUtc);
  return (
    from !== null &&
    until !== null &&
    from <= now &&
    now < until &&
    (view.catalogSelectionSha256 == null ||
      ((view.catalogAuthorityScope ===
        "generated-installed-catalog-currency-v1" ||
        view.catalogAuthorityScope === "installed-catalog-currency-v1") &&
        authorityUntil !== null &&
        now < authorityUntil))
  );
}
export function candidateModePresentation(
  mode: CandidateMode | undefined,
  scope?: CandidateScope | null,
) {
  if (mode === "managed-recovery")
    return {
      badge: "Approved recovery · isolated",
      title: "Resume verification of retained candidate",
      notice:
        "Only the exact preapproved recovery plan may run. No re-encode, automatic retry, archive, source replacement or deletion.",
      origin:
        "Abandoned verified-partial recovery · distinct from normal native receipt",
      receiptTitle: "Recovered staging candidate",
      receiptNote:
        "Recovered staging evidence only. Not an ordinary terminal receipt, archive eligible, or executable.",
      receiptCount: "Recovered staging candidates",
    };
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

// Historical identifiers ONLY. Server-authenticated accepted staging receipt
// evidence is necessary; this JSON is not a receipt, approval or authority.
export type StagingReview = {
  version: 1;
  queueInstanceId: string;
  jobId: string;
  commandSha256: string;
  signedReceiptSha256: string;
  approvedCandidatePlanSha256: string;
  catalogSelectionSha256: string;
};
export function stagingReview(view: CandidateQueueView): StagingReview | null {
  if (
    !isInstalledCandidateView(view) ||
    !idShape(view.queueInstanceId) ||
    !digestShape(view.approvedPlanSha256) ||
    !digestShape(view.catalogSelectionSha256)
  )
    return null;
  const job = view.jobs[0],
    snapshot = job.snapshot,
    receipt = snapshot.completedCandidate;
  const candidate = receipt?.candidate;
  const claim = snapshot.claim;
  const source = job.command.sourceReview.review.source;
  const prefix =
    job.profile === "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1"
      ? "reviewed-pps-nvenc-cq24"
      : "reviewed-pps-rf20";
  if (
    !completedCandidate(snapshot) ||
    !receipt ||
    !candidate ||
    !idShape(job.jobId) ||
    !digestShape(job.commandSha256) ||
    snapshot.state.jobId !== job.jobId ||
    snapshot.state.commandSha256 !== job.commandSha256 ||
    job.command.jobId !== job.jobId ||
    job.command.profile !== job.profile ||
    candidate.rootId !== job.command.targetRootId ||
    candidate.relativePath !== prefix + "-" + job.jobId + ".mkv" ||
    candidate.sha256 === source.sha256 ||
    candidate.observation.bytes > source.observation.bytes ||
    !claim ||
    !idShape(claim.claimId) ||
    claim.jobId !== job.jobId ||
    claim.commandSha256 !== job.commandSha256 ||
    JSON.stringify(claim.command) !== JSON.stringify(job.command) ||
    typeof candidate.observation.identity !== "string" ||
    !candidate.observation.identity ||
    candidate.observation.identity.toLowerCase() ===
      source.observation.identity.toLowerCase() ||
    !finitePositive(candidate.observation.ticks) ||
    !Number.isInteger(candidate.observation.ticks) ||
    !idShape(receipt.sessionId) ||
    utcMilliseconds(receipt.acceptedUtc) === null ||
    snapshot.quarantinedResult != null ||
    snapshot.reviewReason != null ||
    job.launchAllowed === true ||
    job.launchPending === true
  )
    return null;
  return {
    version: 1,
    queueInstanceId: view.queueInstanceId,
    jobId: job.jobId,
    commandSha256: job.commandSha256,
    signedReceiptSha256: receipt.signedReceiptSha256,
    approvedCandidatePlanSha256: view.approvedPlanSha256,
    catalogSelectionSha256: view.catalogSelectionSha256,
  };
}
export function stagingReviewJson(review: StagingReview): string {
  // Exact known ordered camelCase schema; no original source/paths, key,
  // receipt JSON, authority token or other data can be included.
  return JSON.stringify({
    version: 1,
    queueInstanceId: review.queueInstanceId,
    jobId: review.jobId,
    commandSha256: review.commandSha256,
    signedReceiptSha256: review.signedReceiptSha256,
    approvedCandidatePlanSha256: review.approvedCandidatePlanSha256,
    catalogSelectionSha256: review.catalogSelectionSha256,
  });
}
export async function stagingReviewSha256(json: string): Promise<string> {
  return Array.from(
    new Uint8Array(
      await crypto.subtle.digest("SHA-256", new TextEncoder().encode(json)),
    ),
    (byte) => byte.toString(16).padStart(2, "0"),
  ).join("");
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
