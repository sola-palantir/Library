import test from "node:test";
import assert from "node:assert/strict";
import type { Row } from "./types.ts";
import {
  parseCandidatePromotion,
  canApprovePromotion,
  promotionApprovalRequest,
  samePromotionPlan,
  promotionStatus,
  type CandidatePromotion,
} from "./candidatePromotion.ts";
const id = "1".repeat(32),
  hash = "a".repeat(64);
const row: Row = {
  title: {
    id: 1,
    name: "Invented",
    kind: "movie",
    year: 2027,
    plot: null,
    genre: null,
    lockedFields: "[]",
    revision: 3,
  },
  edition: { id: 2, name: "Original", season: null, episode: null },
  asset: { id: 3, fileName: "invented.mkv", bytes: 2000, sha256: null },
  copy: {
    id: 4,
    assetId: 3,
    rootId: "review-invented",
    relativePath: "invented.mkv",
    role: "source",
    state: "observed",
    bytes: 2000,
    modifiedTicks: 1,
    firstSeenUtc: "2027-01-01",
    sha256: null,
    discId: null,
  },
  reviewEligible: false,
};
const view: CandidatePromotion = {
  promotionId: id,
  sourceCopyId: 4,
  sourceAssetId: 3,
  planSha256: hash,
  selectionSha256: hash,
  candidateReceiptSha256: hash,
  revision: 0,
  status: "review",
  sourceName: "invented.mkv",
  staged: {
    relativePath: "reviewed-pps-rf20-" + id + ".mkv",
    bytes: 1000,
    sha256: hash,
  },
  destination: {
    rootId: "approved-library",
    role: "library",
    relativePath: "library-candidate-" + id + ".mkv",
  },
  issuedUtc: "2027-01-01T01:00:00Z",
  expiresUtc: "2027-01-01T13:00:00Z",
  preserveOriginal: true,
  preserveStaged: true,
  executable: false,
  archiveEligible: false,
  approvalAllowed: true,
};
const now = Date.parse("2027-01-01T02:00:00Z");
test("exact server promotion plan is explicit approval only; immutable destination and receipt lineage", () => {
  const parsed = parseCandidatePromotion(view, row);
  assert.equal(canApprovePromotion(parsed, false, now), true);
  assert.equal(canApprovePromotion(parsed, true, now), false);
  assert.equal(
    canApprovePromotion(parsed, false, Date.parse(view.expiresUtc)),
    false,
  );
  assert.deepEqual(promotionApprovalRequest(parsed), {
    planSha256: hash,
    expectedRevision: 0,
  });
  assert.equal(
    samePromotionPlan(parsed, {
      ...parsed,
      revision: 1,
      status: "approved",
      approvalAllowed: false,
    }),
    true,
  );
  assert.equal(
    samePromotionPlan(parsed, { ...parsed, planSha256: "b".repeat(64) }),
    false,
  );
  assert.equal(
    samePromotionPlan(parsed, {
      ...parsed,
      candidateReceiptSha256: "b".repeat(64),
    }),
    false,
  );
  assert.equal(
    samePromotionPlan(parsed, {
      ...parsed,
      destination: { ...parsed.destination, rootId: "other-library" },
    }),
    false,
  );
});
test("promotion projection refuses wrong source, unqualified root/path, malformed receipt and unsafe flags", () => {
  for (const changed of [
    { ...view, sourceCopyId: 5 },
    { ...view, sourceAssetId: 9 },
    { ...view, sourceName: "wrong.mkv" },
    { ...view, candidateReceiptSha256: null },
    { ...view, selectionSha256: "0".repeat(64) },
    {
      ...view,
      destination: { ...view.destination, relativePath: "../overwrite.mkv" },
    },
    {
      ...view,
      destination: { ...view.destination, rootId: "review-invented" },
    },
    { ...view, destination: { ...view.destination, role: "source" } },
    { ...view, staged: { ...view.staged, relativePath: "C:\\private.mkv" } },
    { ...view, preserveOriginal: false },
    { ...view, preserveStaged: false },
    { ...view, archiveEligible: true },
    { ...view, executable: true },
    { ...view, expiresUtc: "2027-01-01T13:00:00.001Z" },
  ])
    assert.throws(() => parseCandidatePromotion(changed, row));
  assert.throws(() =>
    parseCandidatePromotion(view, {
      ...row,
      copy: { ...row.copy, role: "library" },
    }),
  );
});
test("approved/unconfirmed state never claims registration; exact completed output IDs required", () => {
  const approved = parseCandidatePromotion(
    { ...view, status: "approved", approvalAllowed: false, revision: 1 },
    row,
  );
  assert.match(promotionStatus(approved), /awaiting signed native publication/);
  assert.equal(canApprovePromotion(approved, false, now), false);
  const complete = {
    ...approved,
    status: "completed",
    revision: 2,
    outputAssetId: 8,
    outputCopyId: 9,
  };
  assert.equal(parseCandidatePromotion(complete, row).outputCopyId, 9);
  for (const changed of [
    { ...complete, outputAssetId: 3 },
    { ...complete, outputCopyId: 4 },
    { ...complete, outputCopyId: null },
    { ...complete, revision: 1 },
    { ...approved, outputAssetId: 8, outputCopyId: 9 },
    { ...approved, approvalAllowed: true },
    { ...view, status: "review-required", outputCopyId: 9 },
  ])
    assert.throws(() => parseCandidatePromotion(changed, row));
  assert.equal(
    canApprovePromotion(
      parseCandidatePromotion(
        { ...view, status: "expired", approvalAllowed: false },
        row,
      ),
      false,
      now,
    ),
    false,
  );
});
test("ordinary generation and durable admission cannot be substituted or confused with cancellation", () => {
  const ordinary = { ...view, reviewAccessRequestSha256: "c".repeat(64) };
  const parsed = parseCandidatePromotion(ordinary, row);
  assert.equal(canApprovePromotion(parsed, false, now), true);
  assert.equal(
    samePromotionPlan(parsed, {
      ...parsed,
      reviewAccessRequestSha256: "d".repeat(64),
    }),
    false,
  );
  const started = {
    ...ordinary,
    status: "approved",
    approvalAllowed: false,
    revision: 1,
    nativeAdmissionState: "started",
    nativeAdmissionReceiptSha256: "e".repeat(64),
  };
  assert.equal(
    parseCandidatePromotion(started, row).nativeAdmissionState,
    "started",
  );
  const cancelled = {
    ...started,
    status: "cancelled-before-start",
    nativeAdmissionState: "cancelled-before-start",
  };
  const closed = parseCandidatePromotion(cancelled, row);
  assert.match(promotionStatus(closed), /source lease released/);
  assert.equal(canApprovePromotion(closed, false, now), false);
  const complete = {
    ...started,
    status: "completed",
    revision: 2,
    outputAssetId: 8,
    outputCopyId: 9,
  };
  assert.equal(parseCandidatePromotion(complete, row).outputCopyId, 9);
  for (const wrong of [
    { ...ordinary, reviewAccessRequestSha256: "0".repeat(64) },
    { ...started, nativeAdmissionReceiptSha256: null },
    { ...started, reviewAccessRequestSha256: null },
    { ...started, status: "review", revision: 0 },
    { ...cancelled, status: "approved" },
    { ...cancelled, nativeAdmissionState: "started" },
    { ...cancelled, outputCopyId: 9 },
    {
      ...complete,
      nativeAdmissionState: null,
      nativeAdmissionReceiptSha256: null,
    },
    { ...complete, nativeAdmissionState: "cancelled-before-start" },
  ])
    assert.throws(() => parseCandidatePromotion(wrong, row));
});
