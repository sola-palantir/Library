import type { Row } from "./types";
import type { TrackReview } from "./mediaPolicy.ts";
import { normalizeLanguage } from "./mediaPolicy.ts";

export const candidateCpuProfile =
  "protected-reviewed-pps-v2-1080-rf20-slow-v1";
export const candidateGpuProfile =
  "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1";
export type SelectionProfile =
  | typeof candidateCpuProfile
  | typeof candidateGpuProfile;
export type SelectionObservation = {
  bytes: number;
  ticks: string;
  identity: string;
};
export type NativeSelectionEvidence = {
  origin: "native-read-only-scan";
  copyId: number;
  assetId: number;
  scanId: string;
  observation: SelectionObservation;
  candidateSelectionAvailable: boolean;
  cached: true;
  contentVerified: false;
  executable: false;
};
export type SelectionTrack = { index: number; language: string; role: string };
export type SelectionRequest = {
  copyId: number;
  assetId: number;
  profile: SelectionProfile;
  originalLanguages: string[];
  tracks: SelectionTrack[];
  confirmSourceComplete: true;
  expectedScanId: string;
};
type CandidateSelection = {
  version: number;
  copyId: number;
  assetId: number;
  titleId: number;
  editionId: number;
  titleRevision: number;
  copyRootId: string;
  relativePath: string;
  copyRole: string;
  copyState: string;
  observation: SelectionObservation;
  copySha256: string | null;
  assetSha256: string | null;
  scanId: string | null;
  nativeRootMappingIdentity: string | null;
  profile: SelectionProfile;
  originalLanguages: string[];
  tracks: SelectionTrack[];
  confirmSourceComplete: boolean;
  eligibility: "whole-title-proof-required" | "blocked";
  blockers: string[];
  executable: false;
  archiveEligible: false;
};
export type SelectionResponse = {
  selection: CandidateSelection;
  selectionJson: string;
  selectionSha256: string;
};

const object = (v: unknown): v is Record<string, unknown> =>
  v !== null && typeof v === "object" && !Array.isArray(v);
const integer = (v: unknown): v is number =>
  typeof v === "number" && Number.isSafeInteger(v) && v > 0;
const hash = (v: unknown): v is string =>
  typeof v === "string" && /^[a-f0-9]{64}$/.test(v);
const id = (v: unknown): v is string =>
  typeof v === "string" && /^[a-f0-9]{32}$/.test(v) && /[^0]/.test(v);
const obsShape = (v: unknown): v is SelectionObservation =>
  object(v) &&
  integer(v.bytes) &&
  typeof v.ticks === "string" &&
  /^[0-9]{1,19}$/.test(v.ticks) &&
  BigInt(v.ticks) <= 9223372036854775807n &&
  typeof v.identity === "string" &&
  v.identity.length > 0 &&
  v.identity.length <= 512;

export function nativeSelectionEvidence(
  value: unknown,
  row: Row | undefined,
): NativeSelectionEvidence | null {
  if (
    !row ||
    row.copy.role !== "source" ||
    !object(value) ||
    value.origin !== "native-read-only-scan" ||
    value.copyId !== row.copy.id ||
    value.assetId !== row.asset.id ||
    row.copy.assetId !== row.asset.id ||
    !id(value.scanId) ||
    !obsShape(value.observation) ||
    value.observation.bytes !== row.copy.bytes ||
    value.cached !== true ||
    value.contentVerified !== false ||
    value.executable !== false ||
    typeof value.candidateSelectionAvailable !== "boolean"
  )
    return null;
  return value as unknown as NativeSelectionEvidence;
}
export function selectionRequest(
  row: Row,
  evidence: NativeSelectionEvidence,
  review: TrackReview | null,
  originals: string,
  profile: SelectionProfile,
  complete: boolean,
): SelectionRequest | null {
  if (
    !complete ||
    !evidence.candidateSelectionAvailable ||
    !nativeSelectionEvidence(evidence, row) ||
    review?.status !== "preview-ready" ||
    row.copy.role !== "source" ||
    ![candidateCpuProfile, candidateGpuProfile].includes(profile)
  )
    return null;
  const normalized = originals
    .split(",")
    .map((x) => x.trim())
    .filter(Boolean)
    .map(normalizeLanguage);
  if (!normalized.length || normalized.some((x) => !x)) return null;
  const tracks = review.decisions.filter(
    (t) => t.type === "audio" || t.type === "subtitle",
  );
  if (
    !tracks.length ||
    tracks.some((t) => !t.language || t.action === "review")
  )
    return null;
  return {
    copyId: row.copy.id,
    assetId: row.asset.id,
    profile,
    originalLanguages: [...new Set(normalized as string[])],
    tracks: tracks.map((t) => ({
      index: t.index,
      language: t.language!,
      role: t.type === "audio" ? t.role : "subtitle",
    })),
    confirmSourceComplete: true,
    expectedScanId: evidence.scanId,
  };
}
const sameSet = (a: unknown, b: string[]) =>
  Array.isArray(a) &&
  a.length === b.length &&
  a.every((x) => typeof x === "string" && b.includes(x)) &&
  new Set(a).size === a.length;
const sameTracks = (a: unknown, b: SelectionTrack[]) =>
  Array.isArray(a) &&
  a.length === b.length &&
  a.every(
    (x) =>
      object(x) &&
      b.some(
        (y) =>
          x.index === y.index && x.language === y.language && x.role === y.role,
      ),
  ) &&
  new Set(a.map((x) => x.index)).size === a.length;
const sameObservation = (a: SelectionObservation, b: SelectionObservation) =>
  a.bytes === b.bytes && a.ticks === b.ticks && a.identity === b.identity;

export async function parseSelectionResponse(
  value: unknown,
  request: SelectionRequest,
  row: Row,
  evidence: NativeSelectionEvidence,
): Promise<SelectionResponse> {
  const fail = () =>
    new Error(
      "Selection response is stale, malformed or inconsistent. Inspect the source again.",
    );
  if (
    !object(value) ||
    typeof value.selectionJson !== "string" ||
    !hash(value.selectionSha256) ||
    !object(value.selection)
  )
    throw fail();
  const raw = new TextEncoder().encode(value.selectionJson);
  if (raw.length < 1 || raw.length > 131072) throw fail();
  const digest = Array.from(
    new Uint8Array(await crypto.subtle.digest("SHA-256", raw)),
    (x) => x.toString(16).padStart(2, "0"),
  ).join("");
  if (digest !== value.selectionSha256) throw fail();
  const parsed: unknown = JSON.parse(value.selectionJson);
  if (
    !object(parsed) ||
    JSON.stringify(parsed) !== JSON.stringify(value.selection) ||
    parsed.version !== 1 ||
    parsed.copyId !== request.copyId ||
    parsed.assetId !== request.assetId ||
    parsed.titleId !== row.title.id ||
    parsed.editionId !== row.edition.id ||
    parsed.titleRevision !== row.title.revision ||
    parsed.copyRootId !== row.copy.rootId ||
    parsed.relativePath !== row.copy.relativePath ||
    parsed.copyRole !== row.copy.role ||
    parsed.copyState !== row.copy.state ||
    !obsShape(parsed.observation) ||
    !sameObservation(parsed.observation, evidence.observation) ||
    parsed.scanId !== request.expectedScanId ||
    parsed.profile !== request.profile ||
    !sameSet(parsed.originalLanguages, request.originalLanguages) ||
    !sameTracks(parsed.tracks, request.tracks) ||
    parsed.confirmSourceComplete !== true ||
    parsed.executable !== false ||
    parsed.archiveEligible !== false ||
    !(parsed.copySha256 === null || hash(parsed.copySha256)) ||
    !(parsed.assetSha256 === null || hash(parsed.assetSha256)) ||
    !(
      parsed.nativeRootMappingIdentity === null ||
      typeof parsed.nativeRootMappingIdentity === "string"
    ) ||
    !["whole-title-proof-required", "blocked"].includes(
      String(parsed.eligibility),
    ) ||
    !Array.isArray(parsed.blockers) ||
    parsed.blockers.length > 256 ||
    !parsed.blockers.every((x) => typeof x === "string") ||
    (parsed.eligibility === "whole-title-proof-required" &&
      (parsed.blockers.length !== 0 || !parsed.nativeRootMappingIdentity))
  )
    throw fail();
  return {
    selection: parsed as unknown as CandidateSelection,
    selectionJson: value.selectionJson,
    selectionSha256: digest,
  };
}
