// Pure view selectors for the isolated fixture. No execution decisions,
// optimistic state mutation, or success inference from observational progress.
export const phaseLabels = Object.freeze({
  "hashing-source": "Hashing pinned source",
  "preflight-inventory": "Reviewing source inventory",
  "preflight-frames": "Verifying source frames",
  "preflight-packets": "Verifying copied source packets",
  encoding: "Encoding protected candidate",
  "verify-inventory": "Checking candidate inventory",
  "verify-frames": "Checking candidate frames",
  "verify-packets": "Checking copied packet evidence",
  "verify-dts-packets": "Checking DTS packet representation",
  "verify-dts-frames": "Checking decoded DTS frame evidence",
  "verify-decode": "Decoding candidate for verification",
  "verify-hashes": "Verifying source and candidate digests",
  publishing: "Publishing verified staging candidate",
  reconciling: "Reconciling retained checkpoint",
  "candidate-ready": "Candidate-ready telemetry · receipt approval separate"
});
const statusLabels = {
  queued: ["Queued", ""],
  paused: ["Paused", "warn"],
  running: ["Running", "active"],
  "cancel-requested": ["Cancel requested", "warn"],
  cancelled: ["Cancelled", ""],
  "review-required": ["Review required", "failed"],
  "candidate-completed": ["Candidate completed", "good"]
};
const phaseRank = {
  "hashing-source": 0, "preflight-inventory": 1, "preflight-frames": 2,
  "preflight-packets": 3, encoding: 4, "verify-inventory": 5,
  "verify-frames": 6, "verify-packets": 7, "verify-dts-packets": 7,
  "verify-dts-frames": 7, "verify-decode": 8, "verify-hashes": 9,
  publishing: 10, reconciling: 10, "candidate-ready": 11
};
export const validMode = mode => mode === "invented-queue" || mode === "native-evidence";
const nonnegativeInt = n => Number.isSafeInteger(n) && n >= 0;
const positiveInt = n => Number.isSafeInteger(n) && n > 0;
const finitePositive = n => typeof n === "number" && Number.isFinite(n) && n > 0;
const finiteNonnegative = n => typeof n === "number" && Number.isFinite(n) && n >= 0;
const digestShape = value => typeof value === "string" && /^[a-f0-9]{64}$/.test(value) && /[^0]/.test(value);
export const completedEvidence = snapshot => {
  // Presentation guard only. The controller's durable receipt state, not
  // browser validation or progress, is the source of candidate acceptance.
  const receipt = snapshot?.completedCandidate;
  const candidate = receipt?.candidate;
  return snapshot?.state?.status === "candidate-completed" && receipt?.version === 1 &&
    receipt.archiveEligible === false && receipt.executable === false &&
    [receipt.signedReceiptSha256,receipt.nativeResultSha256,receipt.proposalSha256,
     receipt.pairingSha256,receipt.authorizationSha256,candidate?.sha256].every(digestShape) &&
    typeof candidate?.rootId === "string" && candidate.rootId.length > 0 &&
    typeof candidate?.relativePath === "string" && candidate.relativePath.endsWith(".mkv") &&
    positiveInt(candidate?.observation?.bytes) &&
    typeof receipt.acceptedUtc === "string" && Number.isFinite(Date.parse(receipt.acceptedUtc));
};
export function statusView(snapshot) {
  const status = snapshot?.state?.status;
  if (status === "candidate-completed" && !completedEvidence(snapshot))
    return ["Completion unconfirmed", "failed"];
  return Object.hasOwn(statusLabels, status) ? statusLabels[status] : ["Unknown state", "failed"];
}
export function allowedActions(mode, snapshot, online = true) {
  if (mode !== "invented-queue" || !online || !nonnegativeInt(snapshot?.state?.revision)) return [];
  switch (snapshot.state.status) {
    case "queued": return ["pause", "cancel"];
    case "paused": return ["resume", "cancel"];
    case "running": return ["cancel"];
    default: return [];
  }
}
export function progressView(snapshot) {
  const progress = snapshot?.progress;
  const phase = progress?.phase;
  const rank = Object.hasOwn(phaseRank, phase) ? phaseRank[phase] : null;
  const milestones = rank !== null && progress?.totalMilestones === 11 &&
    progress?.completedMilestones === rank ? { value: rank, max: 11 } : null;
  const bytes = nonnegativeInt(progress?.candidateBytes) && positiveInt(progress?.maximumBytes) &&
    progress.candidateBytes <= progress.maximumBytes ?
    { value: progress.candidateBytes, max: progress.maximumBytes } : null;
  const frames = phase === "encoding" && nonnegativeInt(progress?.framesEncoded) &&
    positiveInt(progress?.totalFrames) && progress.framesEncoded <= progress.totalFrames ?
    { value: progress.framesEncoded, max: progress.totalFrames } : null;
  const fps = frames !== null && finitePositive(progress?.framesPerSecond) ? progress.framesPerSecond : null;
  const eta = fps !== null && finiteNonnegative(progress?.encodeEtaSeconds) ? progress.encodeEtaSeconds : null;
  return {
    phase, label: Object.hasOwn(phaseLabels, phase) ? phaseLabels[phase] : null,
    milestones, bytes, frames, fps, eta
  };
}
export function profileLabel(profile) {
  if (profile === "protected-reviewed-pps-v2-1080-rf20-slow-v1") return "CPU Archive · x265 RF20";
  if (profile === "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1") return "GPU Fast · NVENC P7/HQ · CQ24";
  return "Unrecognized profile";
}
export function formatBytes(value) {
  if (!nonnegativeInt(value)) return "Unavailable";
  const units = ["B", "KiB", "MiB", "GiB", "TiB"];
  let unit = 0, n = value;
  while (n >= 1024 && unit < units.length - 1) { n /= 1024; unit++; }
  return (unit === 0 ? n.toLocaleString() : n.toLocaleString(undefined,{maximumFractionDigits:2})) + " " + units[unit];
}
export function formatDuration(value) {
  if (!finiteNonnegative(value)) return "Unavailable";
  const seconds = Math.ceil(value);
  const hours = Math.floor(seconds / 3600);
  const mins = Math.floor(seconds % 3600 / 60);
  const secs = seconds % 60;
  return (hours ? hours + "h " : "") + (mins || hours ? mins + "m " : "") + secs + "s";
}
