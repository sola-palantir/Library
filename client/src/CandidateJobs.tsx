import { useCallback, useEffect, useRef, useState } from "react";
import { Layers3, RefreshCw, ShieldCheck } from "lucide-react";
import { bytes } from "./types";
import {
  candidateActions,
  canStartCandidate,
  candidateModePresentation,
  fullTitleApprovalActive,
  fullTitleScope,
  candidateStartKey,
  candidateStartRequest,
  candidateProfile,
  candidateProgress,
  candidateStatus,
  completedCandidate,
  encodeDuration,
  parseCandidateQueue,
  stagingReview,
  stagingReviewJson,
  stagingReviewSha256,
  isInstalledCandidateView,
  receiptVerificationView,
  canRecoverCandidate,
  recoveryApprovalActive,
  recoveryRequest,
  recoveryStatus,
  recoveryPhase,
} from "./candidateQueue";
import type {
  CandidateRequestAction,
  CandidateJob,
  CandidateMode,
  CandidateQueueView,
  CandidateScope,
  CandidateRecovery,
} from "./candidateQueue";
import "./candidateJobs.css";

const integer = (value: number | null | undefined) =>
  typeof value === "number" && Number.isSafeInteger(value) && value >= 0
    ? value.toLocaleString()
    : "Unavailable";
const size = (value: number | null | undefined) =>
  typeof value === "number" && Number.isSafeInteger(value) && value >= 0
    ? bytes(value)
    : "Unavailable";
const utc = (value: string | null | undefined) => {
  if (!value) return "Unavailable";
  const date = new Date(value);
  return Number.isFinite(date.valueOf())
    ? date
        .toISOString()
        .replace("T", " ")
        .replace(/\.\d{3}Z$/, " UTC")
    : "Unavailable";
};
const reasons: Record<string, string> = {
  "retained-partial": "Retained partial · operator review required",
  "cancelled-unconfirmed": "Cancellation could not be confirmed",
  disconnected: "Worker disconnected · state requires review",
  "operator-uncertain": "Operator marked this job uncertain",
  "unverified-result-proposal": "Unverified result proposal · not completed",
};
const reasonLabel = (value: string | null | undefined) =>
  value && Object.hasOwn(reasons, value) ? reasons[value] : value;

type Fact = [string, string | number | null | undefined, boolean?];
function Facts({ items }: { items: Fact[] }) {
  return (
    <dl className="candidate-facts">
      {items.map(([label, value, hash]) => (
        <div key={label}>
          <dt>{label}</dt>
          <dd>
            {hash ? (
              <code>{value ?? "Unavailable"}</code>
            ) : (
              (value ?? "Unavailable")
            )}
          </dd>
        </div>
      ))}
    </dl>
  );
}
function Metric({
  label,
  value,
  testId,
}: {
  label: string;
  value: string;
  testId?: string;
}) {
  return (
    <div className="candidate-metric">
      <strong data-testid={testId}>{value}</strong>
      <small>{label}</small>
    </div>
  );
}
function CandidateEvidence({
  job,
  mode,
  scope,
}: {
  job: CandidateJob;
  mode: CandidateMode;
  scope?: CandidateScope | null;
}) {
  const snapshot = job.snapshot;
  const result = snapshot.completedCandidate;
  const proposal = snapshot.quarantinedResult;
  if (completedCandidate(snapshot) && result) {
    return (
      <section
        className="candidate-evidence accepted"
        data-testid="completed-evidence"
      >
        <h4>{candidateModePresentation(mode, scope).receiptTitle}</h4>
        <p>{candidateModePresentation(mode, scope).receiptNote}</p>
        <Facts
          items={[
            ["Candidate relative path", result.candidate.relativePath],
            ["Staging root", result.candidate.rootId],
            ["Candidate bytes", size(result.candidate.observation.bytes)],
            ["Candidate SHA-256", result.candidate.sha256, true],
            ["Signed receipt SHA-256", result.signedReceiptSha256, true],
            ["Native result SHA-256", result.nativeResultSha256, true],
            ["Proposal SHA-256", result.proposalSha256, true],
            ["Pairing SHA-256", result.pairingSha256, true],
            ["Authorization SHA-256", result.authorizationSha256, true],
            ["Accepted", utc(result.acceptedUtc)],
            ["Archive eligible", "False"],
            ["Executable", "False"],
          ]}
        />
      </section>
    );
  }
  if (proposal) {
    return (
      <section
        className="candidate-evidence warning"
        data-testid="quarantined-evidence"
      >
        <h4>Unverified proposal · review required</h4>
        <p>
          A correlated proposal is not accepted native candidate evidence. No
          source or archive authorization.
        </p>
        <Facts
          items={[
            ["Proposal SHA-256", proposal.proposalSha256, true],
            [
              "Claimed candidate SHA-256",
              proposal.proposal?.candidate?.sha256,
              true,
            ],
            ["Received", utc(proposal.receivedUtc)],
          ]}
        />
      </section>
    );
  }
  if (result || snapshot.state.status === "candidate-completed")
    return (
      <section className="candidate-evidence warning">
        <h4>Completion evidence inconsistent</h4>
        <p>
          Do not use this candidate. Accepted receipt evidence is unavailable.
        </p>
      </section>
    );
  if (snapshot.reviewReason)
    return (
      <section className="candidate-evidence warning">
        <h4>Review required</h4>
        <p>{reasonLabel(snapshot.reviewReason)}</p>
      </section>
    );
  return null;
}
function CandidateReview({
  job,
  mode,
  scope,
}: {
  job: CandidateJob;
  mode: CandidateMode;
  scope?: CandidateScope | null;
}) {
  const { command, snapshot } = job;
  const review = command.sourceReview.review;
  const source = review.source;
  const claim = snapshot.claim;
  return (
    <section className="candidate-review">
      <h4>Immutable review</h4>
      <Facts
        items={[
          ["Profile", candidateProfile(job.profile)],
          ["Evidence origin", candidateModePresentation(mode, scope).origin],
          ["Revision", integer(snapshot.state.revision)],
          ["Last contact", utc(snapshot.lastContactUtc)],
          ["Job ID", job.jobId, true],
        ]}
      />
      <details>
        <summary>Approved command &amp; source digests</summary>
        <Facts
          items={[
            ["Source SHA-256", job.sourceSha256, true],
            ["Command SHA-256", job.commandSha256, true],
            ["Source proof SHA-256", job.sourceProofSha256, true],
            ["Exact profile", job.profile, true],
            ["Approval ID", snapshot.state.approvalId, true],
            ["Grant ID", snapshot.state.grantId, true],
            ["Worker ID", snapshot.state.workerId, true],
            ["Source root", source.rootId],
            ["Source relative path", source.relativePath],
            ["Source bytes", size(source.observation?.bytes)],
            ["Source identity", source.observation?.identity, true],
            ["Staging root", command.targetRootId],
            [
              "Source asset / copy",
              integer(review.sourceAssetId) +
                " / " +
                integer(review.sourceCopyId),
            ],
            [
              "Original languages",
              Array.isArray(review.originalLanguages)
                ? review.originalLanguages.join(", ") || "None declared"
                : "Unavailable",
            ],
            [
              "Editorial clock policy",
              command.sourceReview.editorialClockPolicy ??
                "Strict · no editorial clock omission",
            ],
            [
              "DTS duration policy",
              command.dtsDurationPolicy ?? "Strict · no duration normalization",
            ],
          ]}
        />
        {claim && (
          <Facts
            items={[
              ["Claim ID", claim.claimId, true],
              ["Claimed", utc(claim.claimedUtc)],
              ["Expires", utc(claim.expiresUtc)],
            ]}
          />
        )}
        {Array.isArray(review.tracks) && review.tracks.length > 0 && (
          <>
            <p className="candidate-note">Reviewed tracks</p>
            <ul className="candidate-tracks">
              {review.tracks.map((track, index) => (
                <li key={index}>
                  Stream {integer(track?.index)} ·{" "}
                  {track?.language ?? "Unknown"} · {track?.role ?? "Unknown"}
                </li>
              ))}
            </ul>
          </>
        )}
      </details>
    </section>
  );
}
function CandidateCard({
  job,
  mode,
  scope,
  approvalActive,
  controlsEnabled,
  online,
  startAttempted,
  onControl,
}: {
  job: CandidateJob;
  mode: CandidateMode;
  scope?: CandidateScope | null;
  approvalActive: boolean;
  controlsEnabled: boolean;
  online: boolean;
  startAttempted: boolean;
  onControl: (job: CandidateJob, action: CandidateRequestAction) => void;
}) {
  const { snapshot } = job;
  const status = snapshot.state.status;
  const active = status === "running";
  const live = active && online;
  const progress = candidateProgress(snapshot);
  const receiptVerification = receiptVerificationView(snapshot, mode, online);
  const [statusText, statusStyle] = candidateStatus(snapshot);
  const labels: Record<string, string> = {
    queued:
      mode === "managed-native" && job.launchPending
        ? "Launch requested · awaiting worker claim"
        : "Waiting in queue · no active encoder",
    paused: "Paused in queue · no active encoder",
    cancelled: "Cancelled before claim · no active encoder",
    "cancel-requested": "Cancellation requested · stop not confirmed",
    "review-required":
      reasonLabel(snapshot.reviewReason) ?? "Operator review required",
    "candidate-completed": completedCandidate(snapshot)
      ? "Candidate-only receipt accepted"
      : "Completion evidence unavailable",
  };
  const phaseLabel = Object.hasOwn(labels, status)
    ? labels[status]
    : active
      ? (progress.label ?? "Claim active · measured progress unavailable")
      : "No measured progress available";
  const actions = candidateActions(mode, snapshot, job.launchPending);
  const startAvailable =
    approvalActive && canStartCandidate(mode, job, startAttempted);
  const pendingLaunch =
    mode === "managed-native" &&
    job.launchPending === true &&
    (status === "queued" || status === "paused");
  return (
    <article
      className="candidate-card"
      data-testid="qualification-job"
      data-job-id={job.jobId}
    >
      <header>
        <div>
          <h3>{job.sourceLabel}</h3>
          <p>{candidateProfile(job.profile)}</p>
        </div>
        <span
          className={"candidate-status " + statusStyle}
          data-testid="job-status"
        >
          {statusText}
        </span>
      </header>
      <div className="candidate-card-body">
        <section className="candidate-progress">
          <h4 data-testid="job-phase">{phaseLabel}</h4>
          {progress.label && progress.label !== phaseLabel && (
            <p className="candidate-note">
              Last reported phase: {progress.label}
            </p>
          )}
          {progress.milestones ? (
            <>
              <div className="candidate-progress-label">
                <span>Verification milestones</span>
                <strong data-testid="job-milestones">
                  {progress.milestones.value} / {progress.milestones.max}
                </strong>
              </div>
              <progress
                aria-label="Reported verification milestones"
                data-testid="job-milestone-bar"
                value={progress.milestones.value}
                max={progress.milestones.max}
              />
              <p className="candidate-note">
                {mode === "invented-queue" ? "Simulated progress · " : ""}
                Reported steps, not elapsed time or overall ETA.
              </p>
            </>
          ) : (
            <p className="candidate-note">
              No milestone measurements reported.
            </p>
          )}
          {progress.frames && (
            <>
              <div className="candidate-progress-label">
                <span>Encoded frames</span>
                <strong data-testid="job-frames">
                  {integer(progress.frames.value)} /{" "}
                  {integer(progress.frames.max)}
                </strong>
              </div>
              <progress
                aria-label="Reported encoded frames"
                data-testid="job-frame-bar"
                value={progress.frames.value}
                max={progress.frames.max}
              />
            </>
          )}
          {(progress.phase === "encoding" || progress.bytes) && (
            <div className="candidate-metrics">
              {progress.phase === "encoding" && (
                <>
                  <Metric
                    label={live ? "Measured FPS" : "Last reported FPS"}
                    value={
                      progress.fps === null
                        ? "Unavailable"
                        : progress.fps.toFixed(1)
                    }
                    testId="job-fps"
                  />
                  <Metric
                    label={live ? "Encode-only ETA" : "Last encode-only ETA"}
                    value={encodeDuration(progress.eta)}
                    testId="job-eta"
                  />
                </>
              )}
              {progress.bytes && (
                <>
                  <Metric
                    label="Candidate bytes"
                    value={size(progress.bytes.value)}
                    testId="job-candidate-bytes"
                  />
                  <Metric
                    label="Source byte limit"
                    value={size(progress.bytes.max)}
                    testId="job-source-limit"
                  />
                </>
              )}
            </div>
          )}
          {progress.phase === "encoding" && (
            <p className="candidate-note">
              Encode ETA excludes verification and publication. Candidate size
              is a limit, not progress.
            </p>
          )}
          {progress.milestones?.value === 11 &&
            !completedCandidate(snapshot) && (
              <p className="candidate-note">
                11 / 11 telemetry does not establish a completed receipt.
              </p>
            )}
          {receiptVerification && (
            <section
              className={
                "candidate-receipt-observation " +
                (receiptVerification.live ? "recent" : "")
              }
              data-testid="receipt-verification"
              aria-label="Receipt re-verification observation"
            >
              <h4 data-testid="receipt-verification-title">
                {receiptVerification.title}
              </h4>
              <p
                className="candidate-receipt-phase"
                data-testid="receipt-verification-phase"
              >
                {receiptVerification.phaseLabel}
              </p>
              <p
                className="candidate-note"
                data-testid="receipt-verification-contact"
              >
                {receiptVerification.contact}
              </p>
              <Facts
                items={[
                  [
                    "Observation sequence",
                    integer(receiptVerification.sequence),
                  ],
                  ["Observed UTC", utc(receiptVerification.observedUtc)],
                  ["Queue contact UTC", utc(snapshot.lastContactUtc)],
                  ["Receipt deadline UTC", utc(receiptVerification.expiresUtc)],
                ]}
              />
              <p className="candidate-note">
                Receipt verification has no percent or ETA. Only an accepted
                durable receipt establishes candidate-only completion.
              </p>
            </section>
          )}
          {!live && progress.phase && (
            <p className="candidate-note">
              Historical telemetry · no active progress claim.
            </p>
          )}
          {startAvailable || actions.length > 0 ? (
            <>
              <div className="candidate-controls">
                {startAvailable && (
                  <button
                    className="primary"
                    data-action="start"
                    disabled={!controlsEnabled}
                    onClick={() => onControl(job, "start")}
                  >
                    Start approved candidate
                  </button>
                )}
                {actions.map((action) => (
                  <button
                    key={action}
                    className={
                      action === "resume"
                        ? "primary"
                        : action === "cancel"
                          ? "candidate-cancel"
                          : undefined
                    }
                    data-action={action}
                    disabled={!controlsEnabled}
                    onClick={() => onControl(job, action)}
                  >
                    {action === "pause"
                      ? "Pause"
                      : action === "resume"
                        ? "Resume"
                        : active
                          ? "Request cancel"
                          : "Cancel"}
                  </button>
                ))}
              </div>
              <p className="candidate-note">
                {active
                  ? "Running work cannot pause or resume. Cancellation requests a stop; it does not confirm one."
                  : mode === "managed-native"
                    ? scope === fullTitleScope
                      ? "Launch is separate from queue-only controls. Only the exact approved full-title plan can start within its fixed UTC window."
                      : "Launch is separate from queue-only pause, resume and cancel; only the controller's exact approved generated plan can start."
                    : "Queue-only control · does not start an encoder or modify any source."}
              </p>
            </>
          ) : (
            <p className="candidate-note">
              {mode === "native-evidence"
                ? "Read-only native evidence. No controls available."
                : pendingLaunch
                  ? "Launch pending · no duplicate start or queue control until the worker claim is reported."
                  : status === "cancel-requested"
                    ? "Waiting for confirmed disposition · no retry or active pause"
                    : status === "review-required"
                      ? "Review required · no automatic retry"
                      : "No queue controls available for this state."}
            </p>
          )}
          {mode === "managed-native" &&
            startAttempted &&
            status === "queued" &&
            !pendingLaunch && (
              <p className="candidate-note">
                Start already requested for this exact command and revision.
                Review the durable worker state; no automatic retry.
              </p>
            )}
        </section>
        <CandidateReview job={job} mode={mode} scope={scope} />
      </div>
      <CandidateEvidence job={job} mode={mode} scope={scope} />
    </article>
  );
}

function RecoveryCard({
  recovery,
  online,
  controlsEnabled,
  attempted,
  onControl,
}: {
  recovery: CandidateRecovery;
  online: boolean;
  controlsEnabled: boolean;
  attempted: boolean;
  onControl: (action: "recover" | "cancel") => void;
}) {
  const active =
    recovery.status === "running" || recovery.status === "cancel-requested";
  const complete = recovery.status === "recovery-completed";
  const approvalActive = recoveryApprovalActive(recovery);
  const phase = recoveryPhase(recovery, online);
  const final = recovery.completedCandidate;
  return (
    <article
      className="candidate-card"
      data-testid="recovery-card"
      data-job-id={recovery.jobId}
    >
      <header>
        <div>
          <h3>
            {recovery.reconcile
              ? "Reconcile verified final candidate"
              : "Resume retained-partial verification"}
          </h3>
          <p>
            {candidateProfile(recovery.command.profile)} · historical encode
            profile only
          </p>
        </div>
        <span
          className={
            "candidate-status " +
            (complete ? "accepted" : active ? "active" : "review")
          }
          data-testid="recovery-status"
        >
          {recoveryStatus(recovery)}
        </span>
      </header>
      <div className="candidate-card-body">
        <section className="candidate-progress">
          <h4>Verification only · encoder will not run</h4>
          <div
            className={
              "candidate-receipt-observation " + (phase.recent ? "recent" : "")
            }
          >
            <h4 data-testid="recovery-phase">{phase.label}</h4>
            <p className="candidate-note" data-testid="recovery-contact">
              {phase.contact}
            </p>
            <Facts
              items={[
                ["Observed UTC", utc(recovery.lastContactUtc)],
                ["Observation sequence", integer(recovery.sequence)],
                ["Claim ID", recovery.claimId, true],
                ["Revision", recovery.revision],
              ]}
            />
            <p className="candidate-note">
              Verification phases may repeat for the retained partial and final
              path. No encode FPS, percent, ETA or estimated completion is
              reported.
            </p>
          </div>
          <section
            className="candidate-recovery-approval"
            data-testid="recovery-approval"
          >
            <h4>Fixed administrator approval window</h4>
            <Facts
              items={[
                [
                  "Mode",
                  recovery.reconcile
                    ? "Reconcile only · no new publication"
                    : "Verify retained partial · staging publication",
                ],
                ["Approved from UTC", utc(recovery.approvedFromUtc)],
                ["Approved until UTC", utc(recovery.approvedUntilUtc)],
                [
                  "Authority",
                  approvalActive
                    ? "Within approved window"
                    : "Not active · no automatic renewal",
                ],
              ]}
            />
          </section>
          <div className="candidate-controls">
            {canRecoverCandidate(recovery, attempted) && (
              <button
                className="primary"
                data-action="recover"
                disabled={!controlsEnabled}
                onClick={() => onControl("recover")}
              >
                {recovery.reconcile
                  ? "Reconcile final candidate"
                  : "Resume verification"}
              </button>
            )}
            {recovery.cancelAllowed && (
              <button
                className="candidate-cancel"
                data-action="cancel"
                disabled={!controlsEnabled}
                onClick={() => onControl("cancel")}
              >
                {active ? "Request cancel" : "Cancel recovery"}
              </button>
            )}
          </div>
          <p className="candidate-note" data-testid="recovery-control-note">
            {recovery.status === "cancel-requested"
              ? "Stop requested · cancellation not confirmed. No retry."
              : active
                ? "Recovery cannot pause or resume while active. Cancellation requests a stop; it does not confirm one."
                : attempted && recovery.status === "queued"
                  ? "Recovery request already sent. Refresh for disposition; no automatic retry."
                  : recovery.status === "review-required"
                    ? "Recovery is uncertain or refused. Requires separate operator review; no rerun encode or automatic retry."
                    : "This is a one-use request for the exact approved recovery plan, not a new encode."}
          </p>
          {recovery.failureCategory && (
            <p className="candidate-note">
              Controller disposition: {recovery.failureCategory}
            </p>
          )}
        </section>
        <section className="candidate-review">
          <h4>Immutable recovery review</h4>
          <Facts
            items={[
              ["Historical job ID", recovery.jobId, true],
              [
                "Source SHA-256",
                recovery.command.sourceReview.review.source.sha256,
                true,
              ],
              ["Command SHA-256", recovery.commandSha256, true],
              [
                "Source proof SHA-256",
                recovery.command.sourceProofSha256,
                true,
              ],
              [
                "Exact recovery plan SHA-256",
                recovery.recoveryPlanSha256,
                true,
              ],
              ["Recovery review SHA-256", recovery.reviewSha256, true],
              [
                "Approved recovery evidence SHA-256",
                recovery.approvedRecoveryEvidenceSha256,
                true,
              ],
              [
                "Historical retained partial",
                recovery.historicalCandidate.relativePath,
              ],
              ["Staging root", recovery.historicalCandidate.rootId],
              ["Candidate SHA-256", recovery.historicalCandidate.sha256, true],
              [
                "Candidate bytes",
                size(recovery.historicalCandidate.observation.bytes),
              ],
              [
                "Candidate identity",
                recovery.historicalCandidate.observation.identity,
                true,
              ],
            ]}
          />
        </section>
      </div>
      {complete && final && recovery.resultSha256 && (
        <section
          className="candidate-evidence accepted"
          data-testid="recovery-completed-evidence"
        >
          <h4>Recovered staging candidate · no ordinary terminal receipt</h4>
          <p>
            Controller accepted authenticated staging-only recovery evidence.
            This is not new encoding, archive approval, or source replacement
            authority. This page does not re-inspect current bytes.
          </p>
          <Facts
            items={[
              ["Final relative path", final.relativePath],
              ["Final staging root", final.rootId],
              ["Final candidate SHA-256", final.sha256, true],
              ["Final candidate bytes", size(final.observation.bytes)],
              ["Verified recovery result SHA-256", recovery.resultSha256, true],
              [
                "Historical job",
                "Review required · recovery evidence separate",
              ],
              ["Terminal receipt eligible", "False"],
              ["Archive eligible", "False"],
              ["Executable", "False"],
              ["Historical encoder metrics", "Unavailable"],
            ]}
          />
        </section>
      )}
    </article>
  );
}

function StagingReviewExport({
  json,
  qualificationOnly,
  enabled,
  onDownload,
}: {
  json: string;
  qualificationOnly: boolean;
  enabled: boolean;
  onDownload: (json: string, sha256: string) => void;
}) {
  const [sha, setSha] = useState("");
  useEffect(() => {
    let active = true;
    void stagingReviewSha256(json)
      .then((value) => {
        if (active) setSha(value);
      })
      .catch(() => {
        if (active) setSha("");
      });
    return () => {
      active = false;
    };
  }, [json]);
  return (
    <section className="candidate-evidence" data-testid="staging-review-export">
      <h4>
        {qualificationOnly
          ? "Qualification staging review · demonstration only"
          : "Staging review for independent promotion review"}
      </h4>
      <p>
        Download the exact historical queue, candidate plan, catalog selection
        and accepted signed receipt identifiers. This is not a receipt, a
        promotion plan, an approval, or permission to activate media. The
        settled local terminal ledger must be independently reviewed after this
        workspace closes.
      </p>
      {!qualificationOnly && (
        <p>
          Keep the exact downloaded filename and prior managed candidate plan,
          then close this workspace. Open the installed Manager locally with
          <code> promotion-wizard</code> to independently review the history,
          choose a separate destination, and approve the next step. The browser
          cannot start publication. See the{" "}
          <a href="https://github.com/sola-palantir/Library/blob/main/docs/installed-promotion-wizard.md">
            local promotion workflow
          </a>
          .
        </p>
      )}
      <Facts items={[["Staging review SHA-256", sha || "Unavailable", true]]} />
      <button disabled={!enabled || !sha} onClick={() => onDownload(json, sha)}>
        Download staging review JSON
      </button>
    </section>
  );
}

export function CandidateJobs({
  recoveryOnly = false,
  candidateOnly = false,
}: {
  recoveryOnly?: boolean;
  candidateOnly?: boolean;
}) {
  const [view, setView] = useState<CandidateQueueView | null>(null);
  const [online, setOnline] = useState(false);
  const [refreshing, setRefreshing] = useState(false);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{
    text: string;
    error: boolean;
  } | null>(null);
  const current = useRef<CandidateQueueView | null>(null);
  const connected = useRef(false);
  const alive = useRef(false);
  const generation = useRef(0);
  const controlPending = useRef(false);
  // A dispatched start is not repeated for the same exact displayed command
  // and revision, even when the response is lost. The durable one-use launch
  // disposition still governs after navigation/reload.
  const attemptedStarts = useRef(new Set<string>());
  const attemptedRecoveries = useRef(new Set<string>());
  const controlRequest = useRef<AbortController | null>(null);
  const inFlight = useRef<{
    controller: AbortController;
    promise: Promise<boolean>;
  } | null>(null);

  const refresh = useCallback(
    (manual = false): Promise<boolean> => {
      if (inFlight.current) return inFlight.current.promise;
      const controller = new AbortController();
      const epoch = generation.current;
      setRefreshing(true);
      const promise = (async () => {
        try {
          const response = await fetch("/api/native-candidates", {
            headers: { Accept: "application/json" },
            cache: "no-store",
            credentials: "same-origin",
            signal: AbortSignal.any([
              controller.signal,
              AbortSignal.timeout(15000),
            ]),
          });
          if (!response.ok) throw new Error("Candidate queue unavailable");
          const next = parseCandidateQueue(await response.json());
          if (recoveryOnly && next.mode !== "managed-recovery")
            throw new Error("Recovery workspace response refused");
          if (candidateOnly && !isInstalledCandidateView(next))
            throw new Error("Candidate workspace response refused");
          if (!alive.current || generation.current !== epoch) return false;
          current.current = next;
          connected.current = true;
          setView(next);
          setOnline(true);
          if (manual)
            setMessage({ text: "Queue state refreshed.", error: false });
          else
            setMessage((old) =>
              old?.text.startsWith("Candidate queue unavailable") ? null : old,
            );
          return true;
        } catch {
          if (!alive.current || generation.current !== epoch) return false;
          connected.current = false;
          setOnline(false);
          setMessage({
            text: "Candidate queue unavailable. Showing last received evidence only; controls disabled until refresh succeeds.",
            error: true,
          });
          return false;
        } finally {
          if (inFlight.current?.controller === controller) {
            inFlight.current = null;
            if (alive.current && generation.current === epoch)
              setRefreshing(false);
          }
        }
      })();
      inFlight.current = { controller, promise };
      return promise;
    },
    [recoveryOnly, candidateOnly],
  );

  useEffect(() => {
    alive.current = true;
    generation.current++;
    void refresh();
    const timer = setInterval(() => {
      if (
        document.visibilityState !== "hidden" &&
        current.current?.mode !== "native-evidence" &&
        !controlPending.current &&
        !inFlight.current
      )
        void refresh();
    }, 3000);
    return () => {
      alive.current = false;
      generation.current++;
      clearInterval(timer);
      inFlight.current?.controller.abort();
      inFlight.current = null;
      controlRequest.current?.abort();
      controlRequest.current = null;
      controlPending.current = false;
    };
  }, [refresh]);

  async function control(job: CandidateJob, action: CandidateRequestAction) {
    if (controlPending.current || !alive.current) return;
    const epoch = generation.current;
    controlPending.current = true;
    setBusy(true);
    let outcome: { text: string; error: boolean } | null = null;
    try {
      // If the action is selected during a poll, use the exact clicked
      // revision only if the reflected state has not changed. Never retry.
      if (inFlight.current) await inFlight.current.promise;
      if (!alive.current || generation.current !== epoch) return;
      const latest = current.current;
      const matching = latest?.jobs.find((row) => row.jobId === job.jobId);
      if (
        !connected.current ||
        !latest ||
        latest.mode === "native-evidence" ||
        !latest.controlToken ||
        !matching ||
        matching.snapshot.state.revision !== job.snapshot.state.revision ||
        matching.commandSha256 !== job.commandSha256 ||
        (candidateOnly &&
          (!isInstalledCandidateView(latest) ||
            latest.approvedPlanSha256 !== view?.approvedPlanSha256 ||
            latest.catalogSelectionSha256 !== view?.catalogSelectionSha256 ||
            latest.catalogAuthoritySha256 !== view?.catalogAuthoritySha256 ||
            latest.catalogAuthorityScope !== view?.catalogAuthorityScope)) ||
        (action === "start"
          ? !fullTitleApprovalActive(latest) ||
            !canStartCandidate(
              latest.mode,
              matching,
              attemptedStarts.current.has(candidateStartKey(matching)),
            )
          : !candidateActions(
              latest.mode,
              matching.snapshot,
              matching.launchPending,
            ).includes(action))
      ) {
        outcome = {
          text: "Queue changed or is unavailable. Review current status before requesting control.",
          error: true,
        };
        return;
      }
      const starting = action === "start";
      if (starting) attemptedStarts.current.add(candidateStartKey(job));
      const controller = new AbortController();
      controlRequest.current = controller;
      try {
        const response = await fetch(
          "/api/native-candidates/" +
            encodeURIComponent(job.jobId) +
            (starting ? "/start" : "/control"),
          {
            method: "POST",
            cache: "no-store",
            credentials: "same-origin",
            headers: {
              Accept: "application/json",
              "Content-Type": "application/json",
              "X-Qualification-Control": latest.controlToken,
            },
            body: JSON.stringify(
              starting
                ? candidateStartRequest(job)
                : { expectedRevision: job.snapshot.state.revision, action },
            ),
            signal: AbortSignal.any([
              controller.signal,
              AbortSignal.timeout(15000),
            ]),
          },
        );
        if (response.ok)
          outcome = {
            text: starting
              ? "Start request accepted. Waiting for observed worker state and receipt."
              : latest.mode === "managed-native"
                ? "Queue control request accepted by managed qualification."
                : "Queue control request accepted by fixture.",
            error: false,
          };
        else
          outcome = {
            text:
              response.status === 409
                ? "Queue state changed before the request was applied. Refreshed current revision; no automatic retry."
                : (starting
                    ? "Start request refused (HTTP "
                    : "Queue control refused (HTTP ") +
                  response.status +
                  "). Refreshed current state.",
            error: true,
          };
      } catch {
        outcome = {
          text:
            (starting ? "Start" : "Control") +
            " outcome unknown. Refreshed current state; no automatic retry.",
          error: true,
        };
      } finally {
        if (controlRequest.current === controller)
          controlRequest.current = null;
      }
      if (alive.current && generation.current === epoch) {
        const refreshed = await refresh();
        if (!refreshed)
          outcome = {
            text: "Control outcome has not been confirmed by a current queue snapshot. Refresh before further action.",
            error: true,
          };
      }
    } finally {
      if (alive.current && generation.current === epoch) {
        controlPending.current = false;
        setBusy(false);
        if (outcome) setMessage(outcome);
      }
    }
  }

  async function controlRecovery(
    clicked: CandidateRecovery,
    action: "recover" | "cancel",
  ) {
    if (controlPending.current || !alive.current) return;
    const epoch = generation.current;
    controlPending.current = true;
    setBusy(true);
    let outcome: { text: string; error: boolean } | null = null;
    try {
      if (inFlight.current) await inFlight.current.promise;
      if (!alive.current || generation.current !== epoch) return;
      const latest = current.current;
      const row = latest?.recovery;
      if (
        !connected.current ||
        latest?.mode !== "managed-recovery" ||
        !latest.controlToken ||
        !row ||
        row.jobId !== clicked.jobId ||
        row.revision !== clicked.revision ||
        row.commandSha256 !== clicked.commandSha256 ||
        row.recoveryPlanSha256 !== clicked.recoveryPlanSha256 ||
        (action === "recover"
          ? !canRecoverCandidate(
              row,
              attemptedRecoveries.current.has(row.recoveryPlanSha256),
            )
          : !row.cancelAllowed)
      ) {
        outcome = {
          text: "Recovery state changed or is unavailable. Review current disposition before control.",
          error: true,
        };
        return;
      }
      if (action === "recover")
        attemptedRecoveries.current.add(row.recoveryPlanSha256);
      const controller = new AbortController();
      controlRequest.current = controller;
      try {
        const response = await fetch(
          "/api/native-candidates/" +
            encodeURIComponent(row.jobId) +
            (action === "recover" ? "/recover" : "/control"),
          {
            method: "POST",
            cache: "no-store",
            credentials: "same-origin",
            headers: {
              Accept: "application/json",
              "Content-Type": "application/json",
              "X-Qualification-Control": latest.controlToken,
            },
            body: JSON.stringify(
              action === "recover"
                ? recoveryRequest(row)
                : { expectedRevision: row.revision, action },
            ),
            signal: AbortSignal.any([
              controller.signal,
              AbortSignal.timeout(15000),
            ]),
          },
        );
        outcome = response.ok
          ? {
              text:
                action === "recover"
                  ? "Recovery request accepted. Waiting for authenticated verification observations and disposition."
                  : "Cancellation request accepted · stop not confirmed.",
              error: false,
            }
          : {
              text:
                "Recovery control refused (HTTP " +
                response.status +
                "). Refreshing disposition; no automatic retry.",
              error: true,
            };
      } catch {
        outcome = {
          text: "Recovery control outcome unknown. Refreshing disposition; no automatic retry.",
          error: true,
        };
      } finally {
        if (controlRequest.current === controller)
          controlRequest.current = null;
      }
      if (alive.current && generation.current === epoch && !(await refresh())) {
        outcome = {
          text: "Recovery outcome not confirmed by current controller state. Refresh before taking further action.",
          error: true,
        };
      }
    } finally {
      if (alive.current && generation.current === epoch) {
        controlPending.current = false;
        setBusy(false);
        if (outcome) setMessage(outcome);
      }
    }
  }

  async function downloadStagingReview(json: string, sha256: string) {
    if (
      !candidateOnly ||
      !connected.current ||
      !alive.current ||
      controlPending.current ||
      !view
    )
      return;
    const epoch = generation.current;
    const revision = view.jobs[0]?.snapshot.state.revision;
    const qualification = view.installedQualificationOnly;
    controlPending.current = true;
    setBusy(true);
    try {
      // Require a fresh server read after any earlier poll. Never download a
      // stale completed projection, and never mutate the native queue.
      if (inFlight.current) await inFlight.current.promise;
      if (!alive.current || generation.current !== epoch) return;
      if (!(await refresh()))
        throw new Error("Current exact staging review unavailable.");
      if (!alive.current || generation.current !== epoch) return;
      const latest = current.current;
      const record = latest ? stagingReview(latest) : null;
      const checked = record ? stagingReviewJson(record) : "";
      if (
        !latest ||
        !connected.current ||
        latest.installedQualificationOnly !== qualification ||
        latest.jobs[0]?.snapshot.state.revision !== revision ||
        checked !== json ||
        (await stagingReviewSha256(checked)) !== sha256
      )
        throw new Error(
          "Staging review changed; review the current accepted receipt before downloading.",
        );
      if (!alive.current || generation.current !== epoch) return;
      const url = URL.createObjectURL(
        new Blob([checked], { type: "application/json" }),
      );
      const anchor = document.createElement("a");
      anchor.href = url;
      anchor.download = "library-staging-review-" + sha256 + ".json";
      anchor.click();
      setTimeout(() => URL.revokeObjectURL(url), 0);
      setMessage({
        text: "Exact historical staging review downloaded. No promotion authority was granted.",
        error: false,
      });
    } catch {
      if (alive.current && generation.current === epoch)
        setMessage({
          text: "Staging review unavailable or changed. Download refused; review current evidence.",
          error: true,
        });
    } finally {
      if (alive.current && generation.current === epoch) {
        controlPending.current = false;
        setBusy(false);
      }
    }
  }

  const mode = view?.mode;
  const exportRecord = candidateOnly && view ? stagingReview(view) : null;
  const exportJson = exportRecord ? stagingReviewJson(exportRecord) : null;
  const native =
    mode === "native-evidence" ||
    mode === "managed-native" ||
    mode === "managed-recovery";
  const modeView = candidateModePresentation(mode, view?.scope);
  const approvalActive = view ? fullTitleApprovalActive(view) : false;
  const jobs = view?.jobs ?? [];
  const count = (statuses: string[]) =>
    jobs.filter((job) => statuses.includes(job.snapshot.state.status)).length;
  const controlsEnabled =
    online &&
    !busy &&
    (mode === "invented-queue" ||
      mode === "managed-native" ||
      mode === "managed-recovery") &&
    !!view?.controlToken;
  return (
    <section
      className="candidate-workspace"
      aria-label="Protected candidate jobs"
    >
      <div className="candidate-toolbar">
        <div>
          <span
            id="mode-badge"
            data-testid="candidate-mode"
            className={"candidate-mode " + (native ? "native" : "")}
          >
            {modeView.badge}
          </span>
          <span className="candidate-connection" role="status">
            {online
              ? refreshing
                ? "Refreshing…"
                : "Connected"
              : "Not connected · no current state"}
          </span>
        </div>
        <button
          onClick={() => void refresh(true)}
          disabled={busy || refreshing}
          aria-label="Refresh candidate queue"
        >
          <RefreshCw size={14} /> Refresh
        </button>
      </div>
      <div className={"candidate-notice " + (native ? "native" : "")}>
        <ShieldCheck size={20} aria-hidden="true" />
        <div>
          <strong>
            {view?.installedQualificationOnly
              ? "Generated installed candidate qualification only"
              : modeView.title}
          </strong>
          <p>
            {view?.label ? view.label + ". " : ""}
            {modeView.notice}
          </p>
        </div>
      </div>
      {view?.scope === fullTitleScope && (
        <section className="candidate-review" data-testid="full-title-approval">
          <h4>Fixed administrator approval window</h4>
          <Facts
            items={[
              ["Approved from UTC", utc(view.approvedFromUtc)],
              ["Approved until UTC", utc(view.approvedUntilUtc)],
              [
                "Exact approved plan SHA-256",
                view.approvedPlanSha256 ?? "Unavailable",
                true,
              ],
              ...(view.catalogSelectionSha256
                ? [
                    [
                      "Catalog selection SHA-256",
                      view.catalogSelectionSha256,
                      true,
                    ] as Fact,
                    [
                      "Catalog authority SHA-256",
                      view.catalogAuthoritySha256 ?? "Unavailable",
                      true,
                    ] as Fact,
                    [
                      "Catalog authority expires (UTC)",
                      utc(view.catalogAuthorityExpiresUtc),
                    ] as Fact,
                  ]
                : []),
              [
                "Launch authority",
                approvalActive
                  ? "Within approved window"
                  : "Not active · no automatic renewal",
              ],
            ]}
          />
          <p className="candidate-note">
            Approval expiry never makes historical evidence current or
            authorizes source deletion, replacement, catalog import, promotion
            or archive.
          </p>
        </section>
      )}
      {message && (
        <div
          className={"alert " + (message.error ? "error" : "")}
          role={message.error ? "alert" : "status"}
        >
          {message.text}
        </div>
      )}
      {view && mode !== "managed-recovery" && (
        <div className="candidate-summary" aria-label="Candidate queue summary">
          {[
            [count(["queued", "paused"]), "Pending / paused"],
            [
              count(["running", "cancel-requested"]),
              "Active / cancel requested",
            ],
            [count(["review-required"]), "Review required"],
            [
              jobs.filter((job) => completedCandidate(job.snapshot)).length,
              modeView.receiptCount,
            ],
          ].map(([n, label]) => (
            <div key={label}>
              <strong>{n}</strong>
              <small>{label}</small>
            </div>
          ))}
        </div>
      )}
      <div className="candidate-heading">
        <h2>
          <Layers3 size={18} />{" "}
          {mode === "managed-recovery"
            ? "Retained candidate recovery"
            : "Candidate queue"}
        </h2>
        <span className="muted">
          {mode === "managed-recovery"
            ? "1 approved recovery"
            : view
              ? jobs.length + (jobs.length === 1 ? " job" : " jobs")
              : ""}
        </span>
      </div>
      <div className="candidate-list">
        {mode === "managed-recovery" && view?.recovery && (
          <RecoveryCard
            recovery={view.recovery}
            online={online}
            controlsEnabled={controlsEnabled}
            attempted={attemptedRecoveries.current.has(
              view.recovery.recoveryPlanSha256,
            )}
            onControl={(action) => void controlRecovery(view.recovery!, action)}
          />
        )}
        {jobs.map((job) => (
          <CandidateCard
            job={job}
            key={job.jobId}
            mode={mode!}
            scope={view?.scope}
            approvalActive={approvalActive}
            controlsEnabled={controlsEnabled}
            online={online}
            startAttempted={attemptedStarts.current.has(candidateStartKey(job))}
            onControl={(row, action) => void control(row, action)}
          />
        ))}
        {!jobs.length && mode !== "managed-recovery" && (
          <div className="empty">
            <Layers3 size={30} />
            <h3>
              {view
                ? "No candidate jobs reported"
                : refreshing
                  ? "Loading qualification state…"
                  : "Qualification state unavailable"}
            </h3>
            <p>
              Candidate jobs remain separate from the catalog operation journal.
            </p>
          </div>
        )}
      </div>
      {exportJson && view && (
        <StagingReviewExport
          key={exportJson}
          json={exportJson}
          qualificationOnly={view.installedQualificationOnly === true}
          enabled={online && !busy}
          onDownload={(json, sha) => void downloadStagingReview(json, sha)}
        />
      )}
      <div className="workflow-note">
        <ShieldCheck size={16} />
        <span>
          Candidate evidence is not permission to replace, delete, import, or
          archive source media.
        </span>
      </div>
    </section>
  );
}
