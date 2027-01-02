import test from "node:test";
import assert from "node:assert/strict";
import type { Row } from "./types.ts";
import { inspectProbe, reviewTracks } from "./mediaPolicy.ts";
import {
  candidateCpuProfile,
  candidateGpuProfile,
  nativeSelectionEvidence,
  selectionRequest,
  parseSelectionResponse,
  type NativeSelectionEvidence,
} from "./candidateSelection.ts";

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
    modifiedTicks: 639344448000000000,
    firstSeenUtc: "2027-01-01",
    sha256: null,
    discId: null,
  },
  reviewEligible: false,
};
const evidence: NativeSelectionEvidence = {
  origin: "native-read-only-scan",
  copyId: 4,
  assetId: 3,
  scanId: "1".repeat(32),
  observation: { bytes: 2000, ticks: "639344448000000001", identity: "1:2:3" },
  candidateSelectionAvailable: true,
  cached: true,
  contentVerified: false,
  executable: false,
};
const review = reviewTracks(
  inspectProbe({
    format: { format_name: "matroska", duration: "10", size: "2000" },
    streams: [
      { index: 0, codec_type: "video", codec_name: "h264" },
      {
        index: 1,
        codec_type: "audio",
        codec_name: "dts",
        tags: { language: "jpn", title: "Main soundtrack" },
      },
      {
        index: 2,
        codec_type: "subtitle",
        codec_name: "subrip",
        tags: { language: "eng" },
      },
    ],
    chapters: [],
  }),
  ["jpn"],
  { 1: { role: "main" } },
);
const request = selectionRequest(
  row,
  evidence,
  review,
  "jpn",
  candidateGpuProfile,
  true,
)!;
const selection = () => {
  return {
    ...request,
    version: 1,
    titleId: 1,
    editionId: 2,
    titleRevision: 3,
    copyRootId: row.copy.rootId,
    relativePath: row.copy.relativePath,
    copyRole: "source",
    copyState: "observed",
    observation: evidence.observation,
    copySha256: null,
    assetSha256: null,
    scanId: evidence.scanId,
    nativeRootMappingIdentity: "b".repeat(64),
    eligibility: "whole-title-proof-required",
    blockers: [],
    executable: false,
    archiveEligible: false,
  };
};
async function wrap(value: ReturnType<typeof selection>) {
  // Server-canonical bytes, including exact Int64 ticks as decimal text.
  const { expectedScanId: _, ...data } = value;
  const selectionJson = JSON.stringify(data);
  const digest = Array.from(
    new Uint8Array(
      await crypto.subtle.digest(
        "SHA-256",
        new TextEncoder().encode(selectionJson),
      ),
    ),
    (x) => x.toString(16).padStart(2, "0"),
  ).join("");
  return { selection: data, selectionJson, selectionSha256: digest };
}

test("only exact native cached source observation and current completed review creates a selection request", () => {
  assert.ok(nativeSelectionEvidence(evidence, row));
  const libraryRow = { ...row, copy: { ...row.copy, role: "library" } };
  assert.equal(nativeSelectionEvidence(evidence, libraryRow), null);
  assert.equal(
    selectionRequest(
      libraryRow,
      evidence,
      review,
      "jpn",
      candidateGpuProfile,
      true,
    ),
    null,
  );
  for (const changed of [
    { ...evidence, origin: "synthetic" },
    { ...evidence, cached: false },
    { ...evidence, copyId: 99 },
    { ...evidence, assetId: 99 },
    {
      ...evidence,
      observation: { ...evidence.observation, ticks: 639344448000000000 },
    },
  ])
    assert.equal(nativeSelectionEvidence(changed, row), null);
  assert.equal(
    selectionRequest(row, evidence, review, "jpn", candidateGpuProfile, false),
    null,
  );
  assert.equal(
    selectionRequest(row, evidence, review, "", candidateGpuProfile, true),
    null,
  );
  assert.equal(
    selectionRequest(
      row,
      { ...evidence, candidateSelectionAvailable: false },
      review,
      "jpn",
      candidateGpuProfile,
      true,
    ),
    null,
  );
  assert.equal(
    selectionRequest(
      row,
      evidence,
      { ...review, status: "review-required" },
      "jpn",
      candidateGpuProfile,
      true,
    ),
    null,
  );
  assert.equal(
    selectionRequest(row, evidence, review, "jpn", candidateCpuProfile, true)
      ?.profile,
    candidateCpuProfile,
  );
  assert.deepEqual(
    Object.keys(request).sort(),
    [
      "copyId",
      "assetId",
      "profile",
      "originalLanguages",
      "tracks",
      "confirmSourceComplete",
      "expectedScanId",
    ].sort(),
  );
});

test("canonical candidate response preserves decimal observation, exact bytes and nonauthority flags", async () => {
  const raw = await wrap(selection());
  const parsed = await parseSelectionResponse(raw, request, row, evidence);
  assert.equal(parsed.selectionJson, raw.selectionJson);
  assert.equal(parsed.selection.observation.ticks, "639344448000000001");
  assert.equal(parsed.selection.executable, false);
  const blocked = await wrap({
    ...selection(),
    eligibility: "blocked",
    blockers: ["HDR source cannot be selected"],
  });
  assert.equal(
    (await parseSelectionResponse(blocked, request, row, evidence)).selection
      .eligibility,
    "blocked",
  );
});

test("refuses stale catalog, altered bytes/digest, mismatched exact review or executable candidate", async () => {
  const raw = await wrap(selection());
  await assert.rejects(() =>
    parseSelectionResponse(
      { ...raw, selectionSha256: "a".repeat(64) },
      request,
      row,
      evidence,
    ),
  );
  await assert.rejects(() =>
    parseSelectionResponse(
      { ...raw, selectionJson: raw.selectionJson + "\n" },
      request,
      row,
      evidence,
    ),
  );
  for (const changed of [
    { ...selection(), copyId: 99 },
    { ...selection(), assetId: 99 },
    { ...selection(), scanId: "2".repeat(32) },
    { ...selection(), titleRevision: 4 },
    { ...selection(), profile: candidateCpuProfile },
    { ...selection(), relativePath: "wrong.mkv" },
    {
      ...selection(),
      observation: { ...evidence.observation, ticks: "639344448000000002" },
    },
    {
      ...selection(),
      eligibility: "whole-title-proof-required",
      blockers: ["unresolved"],
    },
    { ...selection(), executable: true },
    { ...selection(), archiveEligible: true },
  ]) {
    const altered = await wrap(changed);
    await assert.rejects(() =>
      parseSelectionResponse(altered, request, row, evidence),
    );
  }
});
