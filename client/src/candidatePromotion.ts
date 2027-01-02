import type { Row } from "./types";

export type PromotionStatus =
  | "review"
  | "approved"
  | "completed"
  | "expired"
  | "review-required"
  | "cancelled-before-start";
export type CandidatePromotion = {
  promotionId: string;
  sourceCopyId: number;
  sourceAssetId: number;
  planSha256: string;
  selectionSha256: string;
  candidateReceiptSha256: string;
  revision: number;
  status: PromotionStatus;
  sourceName: string;
  staged: { relativePath: string; bytes: number; sha256: string };
  destination: { rootId: string; relativePath: string; role: "library" };
  issuedUtc: string;
  expiresUtc: string;
  preserveOriginal: true;
  preserveStaged: true;
  archiveEligible: false;
  executable: false;
  approvalAllowed: boolean;
  outputAssetId?: number | null;
  outputCopyId?: number | null;
  reviewAccessRequestSha256?: string | null;
  nativeAdmissionState?: "started" | "cancelled-before-start" | null;
  nativeAdmissionReceiptSha256?: string | null;
};
const object = (value: unknown): value is Record<string, unknown> =>
  value !== null && typeof value === "object" && !Array.isArray(value);
const positive = (value: unknown): value is number =>
  typeof value === "number" && Number.isSafeInteger(value) && value > 0;
const digest = (value: unknown): value is string =>
  typeof value === "string" &&
  /^[a-f0-9]{64}$/.test(value) &&
  /[^0]/.test(value);
const id = (value: unknown): value is string =>
  typeof value === "string" &&
  /^[a-f0-9]{32}$/.test(value) &&
  /[^0]/.test(value);
const utc = (value: unknown): number | null => {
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
const component = (value: unknown): value is string =>
  typeof value === "string" &&
  value.length > 0 &&
  value.length <= 240 &&
  !/[\\/:<>"|?*\x00-\x1f]/.test(value) &&
  !value.endsWith(".") &&
  !value.endsWith(" ") &&
  !/^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])(?:\.|$)/i.test(
    value,
  );
const rootId = (value: unknown): value is string =>
  typeof value === "string" && /^[A-Za-z0-9_-]{1,64}$/.test(value);
const statuses: Record<PromotionStatus, string> = {
  review: "Review and approve exact plan",
  approved:
    "Approved · awaiting signed native publication and catalog registration",
  completed: "Registered distinct library copy",
  expired: "Approval expired · no automatic renewal",
  "review-required": "Review required · outcome unconfirmed",
  "cancelled-before-start":
    "Cancelled before native start · source lease released",
};

// Presentation guard only; the trusted catalog controller, not the browser,
// validates the signed terminal evidence and independent publication receipt.
export function parseCandidatePromotion(
  value: unknown,
  row: Row,
): CandidatePromotion {
  const fail = () =>
    new Error(
      "Promotion state is unavailable or inconsistent. No action is authorized.",
    );
  if (
    !object(value) ||
    row.copy.role !== "source" ||
    !id(value.promotionId) ||
    value.sourceCopyId !== row.copy.id ||
    value.sourceAssetId !== row.asset.id ||
    row.copy.assetId !== row.asset.id ||
    ![
      value.planSha256,
      value.selectionSha256,
      value.candidateReceiptSha256,
    ].every(digest) ||
    !Number.isSafeInteger(value.revision) ||
    typeof value.revision !== "number" ||
    value.revision < 0 ||
    typeof value.status !== "string" ||
    !Object.hasOwn(statuses, value.status) ||
    value.sourceName !== row.copy.relativePath ||
    !component(value.sourceName) ||
    !object(value.staged) ||
    !component(value.staged.relativePath) ||
    !value.staged.relativePath.endsWith(".mkv") ||
    !positive(value.staged.bytes) ||
    value.staged.bytes > 100 * 1024 ** 3 ||
    !digest(value.staged.sha256) ||
    !object(value.destination) ||
    !rootId(value.destination.rootId) ||
    [row.copy.rootId.toLowerCase(), "source", "stage"].includes(
      value.destination.rootId.toLowerCase(),
    ) ||
    value.destination.relativePath !==
      "library-candidate-" + value.promotionId + ".mkv" ||
    value.destination.role !== "library" ||
    value.staged.relativePath === value.destination.relativePath ||
    value.preserveOriginal !== true ||
    value.preserveStaged !== true ||
    value.archiveEligible !== false ||
    value.executable !== false ||
    typeof value.approvalAllowed !== "boolean" ||
    (value.approvalAllowed && value.status !== "review")
  )
    throw fail();
  const issued = utc(value.issuedUtc),
    expires = utc(value.expiresUtc);
  if (
    issued === null ||
    expires === null ||
    expires <= issued ||
    expires - issued > 12 * 60 * 60 * 1000
  )
    throw fail();
  if (
    (value.status === "review" && value.revision !== 0) ||
    (value.status === "approved" && value.revision !== 1) ||
    (value.status === "completed" && value.revision !== 2) ||
    (value.status === "cancelled-before-start" && value.revision !== 1)
  )
    throw fail();
  const complete = value.status === "completed";
  const generation = value.reviewAccessRequestSha256;
  const marker = value.nativeAdmissionState;
  const markerSha = value.nativeAdmissionReceiptSha256;
  if (
    (generation != null && !digest(generation)) ||
    (marker == null && markerSha != null) ||
    (marker != null && (!digest(generation) || !digest(markerSha))) ||
    (marker != null &&
      marker !== "started" &&
      marker !== "cancelled-before-start") ||
    (value.status === "review" && marker != null) ||
    (value.status === "cancelled-before-start" &&
      marker !== "cancelled-before-start") ||
    (marker === "cancelled-before-start" &&
      value.status !== "cancelled-before-start") ||
    (complete && digest(generation) && marker !== "started") ||
    (marker === "started" && value.revision < 1)
  )
    throw fail();
  if (
    complete
      ? !positive(value.outputAssetId) ||
        !positive(value.outputCopyId) ||
        value.outputAssetId === row.asset.id ||
        value.outputCopyId === row.copy.id
      : value.outputAssetId != null || value.outputCopyId != null
  )
    throw fail();
  return value as unknown as CandidatePromotion;
}
export function promotionStatus(view: CandidatePromotion) {
  return statuses[view.status];
}
export function promotionApprovalActive(
  view: CandidatePromotion,
  now = Date.now(),
) {
  const issued = utc(view.issuedUtc),
    expires = utc(view.expiresUtc);
  return issued !== null && expires !== null && issued <= now && now < expires;
}
export function canApprovePromotion(
  view: CandidatePromotion,
  attempted: boolean,
  now = Date.now(),
) {
  return (
    view.status === "review" &&
    view.revision === 0 &&
    view.approvalAllowed &&
    view.nativeAdmissionState == null &&
    !attempted &&
    promotionApprovalActive(view, now)
  );
}
export function promotionApprovalRequest(view: CandidatePromotion) {
  return { planSha256: view.planSha256, expectedRevision: view.revision };
}
export function samePromotionPlan(
  a: CandidatePromotion,
  b: CandidatePromotion,
) {
  return (
    a.promotionId === b.promotionId &&
    a.planSha256 === b.planSha256 &&
    a.selectionSha256 === b.selectionSha256 &&
    a.candidateReceiptSha256 === b.candidateReceiptSha256 &&
    (a.reviewAccessRequestSha256 ?? null) ===
      (b.reviewAccessRequestSha256 ?? null) &&
    a.sourceCopyId === b.sourceCopyId &&
    a.sourceAssetId === b.sourceAssetId &&
    a.sourceName === b.sourceName &&
    a.staged.relativePath === b.staged.relativePath &&
    a.staged.bytes === b.staged.bytes &&
    a.staged.sha256 === b.staged.sha256 &&
    a.destination.rootId === b.destination.rootId &&
    a.destination.relativePath === b.destination.relativePath &&
    a.destination.role === b.destination.role &&
    a.issuedUtc === b.issuedUtc &&
    a.expiresUtc === b.expiresUtc
  );
}
