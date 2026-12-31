import type { Job } from "./types";
import { bytes } from "./types";
import "./motion.css";

const phases: Record<string, string> = {
  "sample-preflight": "Checking reviewed source",
  "remuxing-sample": "Remuxing bounded sample",
  "encoding-sdr-sample": "Encoding bounded SDR sample",
  "validating-sample": "Verifying sample streams and decoded evidence",
  "publishing-sample": "Publishing validated candidate",
  "sample-ready": "Sample verified · journal registration complete",
  "hashing-source": "Hashing pinned source",
  "preflight-inventory": "Reviewing source inventory",
  "preflight-frames": "Verifying source frames",
  "preflight-packets": "Verifying copied source packets",
  encoding: "Encoding protected candidate",
  "verify-inventory": "Checking candidate inventory",
  "verify-frames": "Checking candidate frames",
  "verify-packets": "Checking copied packet evidence",
  "verify-decode": "Decoding candidate for verification",
  "verify-hashes": "Verifying source and candidate digests",
  publishing: "Publishing verified staging candidate",
  reconciling: "Reconciling retained checkpoint",
  "candidate-ready": "Candidate staged · not archive eligible",
  starting: "Working · no measured total available",
  scanning: "Scanning · total file count unknown",
  copying: "Copying independent destination",
  "checking-recovery": "Checking recovered destination",
  "verifying-staged-copy": "Verifying temporary copy · SHA-256",
  "verifying-published-copy": "Verifying published copy · SHA-256",
  "staging-file": "Copying current staging file",
  "verifying-staged-file": "Verifying current staging file · SHA-256",
  "verifying-batch-file": "Final batch check · current file",
  "auditing-file": "Auditing file · SHA-256",
};
export function JobProgress({ job, stale }: { job: Job; stale: boolean }) {
  let progress: {
    phase?: string;
    bytes?: number;
    totalBytes?: number | null;
    files?: number | null;
    atUtc?: string;
    completedMilestones?: number | null;
    totalMilestones?: number | null;
    framesEncoded?: number | null;
    totalFrames?: number | null;
    framesPerSecond?: number | null;
    encodeEtaSeconds?: number | null;
  } = {};
  try {
    const parsed = JSON.parse(job.progressJson || "{}");
    if (parsed && typeof parsed === "object") progress = parsed;
  } catch {
    /* Older jobs have no phase evidence. */
  }
  const active = ["running", "auditing"].includes(job.status);
  const queued = job.status === "queued";
  const paused = job.status === "paused";
  const terminal = !active && !queued && !paused;
  const phase =
    phases[progress.phase ?? ""] ?? "Working · no measured total available";
  const measured =
    Number.isFinite(progress.bytes) &&
    Number.isFinite(progress.totalBytes) &&
    (progress.totalBytes ?? 0) > 0;
  const frameMeasured =
    progress.phase === "encoding" &&
    Number.isFinite(progress.framesEncoded) &&
    Number.isFinite(progress.totalFrames) &&
    (progress.totalFrames ?? 0) > 0 &&
    (progress.framesEncoded ?? -1) >= 0 &&
    progress.framesEncoded! <= progress.totalFrames!;
  const milestones =
    Number.isInteger(progress.completedMilestones) &&
    Number.isInteger(progress.totalMilestones) &&
    progress.completedMilestones! >= 0 &&
    progress.totalMilestones! > 0 &&
    progress.completedMilestones! <= progress.totalMilestones!;
  const percent = frameMeasured
    ? (progress.framesEncoded! / progress.totalFrames!) * 100
    : measured
      ? Math.min(
          100,
          Math.max(0, (progress.bytes! / progress.totalBytes!) * 100),
        )
      : undefined;
  const label = paused
    ? "Paused in queue · no active encoder"
    : queued
      ? "Waiting for worker · progress resets when work resumes"
      : job.status === "draft"
        ? "Awaiting approval"
        : terminal
          ? `${job.status.replaceAll("-", " ")} · ${progress.phase && progress.phase !== "starting" ? phase : "Journal result"}`
          : phase;
  return (
    <div
      className={`job-progress ${active && !stale && !job.cancelRequested ? "is-active" : ""} ${job.status === "completed" ? "is-complete" : ""}`}
    >
      <div
        className="progress-heading"
        role="status"
        aria-live="polite"
        aria-atomic="true"
      >
        {job.cancelRequested && active
          ? "Cancellation requested · waiting for a safe checkpoint"
          : label}
      </div>
      {milestones && !queued && !paused && (
        <p className="progress-detail">
          Overall milestones: {progress.completedMilestones} /{" "}
          {progress.totalMilestones} complete
          {active &&
            progress.completedMilestones === progress.totalMilestones &&
            " · awaiting final journal result"}
        </p>
      )}
      {active && (
        <div
          className={`progress-track ${measured || frameMeasured ? "determinate" : "indeterminate"}`}
          role="progressbar"
          aria-label={phase}
          aria-valuemin={measured || frameMeasured ? 0 : undefined}
          aria-valuemax={measured || frameMeasured ? 100 : undefined}
          aria-valuenow={
            percent === undefined ? undefined : Math.floor(percent)
          }
          aria-valuetext={
            frameMeasured
              ? `${progress.framesEncoded} / ${progress.totalFrames} encoded frames${stale ? "; updates unavailable" : ""}`
              : measured
                ? `${bytes(progress.bytes!)} of ${bytes(progress.totalBytes!)} in this phase${stale ? "; updates unavailable" : ""}`
                : "Total unknown"
          }
        >
          <span
            style={
              measured || frameMeasured ? { width: `${percent}%` } : undefined
            }
          />
        </div>
      )}
      {!queued &&
        !paused &&
        progress.phase &&
        progress.phase !== "starting" && (
          <div className="progress-detail">
            <span>
              {frameMeasured
                ? `${progress.framesEncoded} / ${progress.totalFrames} frames · encoding only`
                : measured
                  ? `${bytes(progress.bytes!)} / ${bytes(progress.totalBytes!)} · this phase`
                  : "No percentage estimate"}
              {progress.files != null &&
                ` · ${progress.files.toLocaleString()} ${progress.phase === "scanning" ? "files examined" : "files checked"}`}
            </span>
            {active && !stale && !job.cancelRequested && frameMeasured && (
              <span>
                {Number.isFinite(progress.framesPerSecond) &&
                progress.framesPerSecond! > 0
                  ? `${progress.framesPerSecond!.toFixed(1)} fps`
                  : "Encoding rate unavailable"}
                {Number.isFinite(progress.encodeEtaSeconds) &&
                  progress.encodeEtaSeconds! >= 0 &&
                  ` · encode ETA ${Math.ceil(progress.encodeEtaSeconds! / 60)} min (verification additional)`}
              </span>
            )}
            {progress.atUtc && (
              <time dateTime={progress.atUtc}>
                Last measured {new Date(progress.atUtc).toLocaleTimeString()}
              </time>
            )}
          </div>
        )}
      {active && (measured || frameMeasured) && percent === 100 && (
        <small>
          {frameMeasured
            ? "Frames encoded; verification and publication still required."
            : "Phase bytes processed; waiting for the journal result."}
        </small>
      )}
    </div>
  );
}
