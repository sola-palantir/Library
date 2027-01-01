import test from "node:test";
import assert from "node:assert/strict";
import {
  candidateActions,
  canStartCandidate,
  candidateModePresentation,
  candidateStartKey,
  candidateStartRequest,
  candidateProgress,
  candidateStatus,
  completedCandidate,
  encodeDuration,
  parseCandidateQueue,
} from "./candidateQueue.ts";
import type {
  CandidateJob,
  CandidateQueueView,
  CandidateSnapshot,
} from "./candidateQueue.ts";

const hash = "a".repeat(64);
const id = "b".repeat(32);
const profile = "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1";
const source = {
  rootId: "source",
  relativePath: "invented.mkv",
  observation: { bytes: 1000, ticks: 1, identity: "1:2:3" },
  sha256: hash,
};
const state = (status: string): CandidateSnapshot => ({
  state: {
    jobId: id,
    status,
    revision: 1,
    commandSha256: hash,
    approvalId: id,
    grantId: id,
    workerId: id,
    approvalSha256: hash,
    grantSha256: hash,
  },
});
const fixture = (): CandidateQueueView => ({
  mode: "invented-queue",
  label: "Invented qualification",
  controlToken: hash,
  jobs: [
    {
      jobId: id,
      sourceLabel: "Invented source",
      sourceSha256: hash,
      commandSha256: hash,
      sourceProofSha256: hash,
      profile,
      command: {
        sourceReview: {
          review: {
            source,
            sourceAssetId: 1,
            sourceCopyId: 1,
            originalLanguages: ["eng"],
            tracks: [{ index: 1, language: "eng", role: "main" }],
            confirmSourceComplete: true,
          },
          algorithm: "avc-unspecified-colour-reviewed-pps-whole-title-v2",
        },
        sourceProofSha256: hash,
        jobId: id,
        targetRootId: "stage",
        profile,
        confirmFullTitle: true,
      },
      snapshot: state("queued"),
    },
  ],
});

test("only inventor fixture pending pause/resume and active cancellation controls", () => {
  assert.deepEqual(candidateActions("invented-queue", state("queued")), [
    "pause",
    "cancel",
  ]);
  assert.deepEqual(candidateActions("invented-queue", state("paused")), [
    "resume",
    "cancel",
  ]);
  assert.deepEqual(candidateActions("invented-queue", state("running")), [
    "cancel",
  ]);
  for (const status of [
    "candidate-completed",
    "cancel-requested",
    "review-required",
    "cancelled",
  ])
    assert.deepEqual(candidateActions("invented-queue", state(status)), []);
  for (const status of ["queued", "paused", "running"])
    assert.deepEqual(candidateActions("native-evidence", state(status)), []);
});

test("trust measured encode-only telemetry, not byte-size cap or a fabricated overall ETA", () => {
  const snapshot: CandidateSnapshot = {
    ...state("running"),
    progress: {
      sequence: 2,
      phase: "encoding",
      candidateBytes: 200,
      maximumBytes: 1000,
      completedMilestones: 4,
      totalMilestones: 11,
      framesEncoded: 30,
      totalFrames: 90,
      framesPerSecond: 15,
      encodeEtaSeconds: 4,
    },
  };
  const view = candidateProgress(snapshot);
  assert.deepEqual(view.frames, { value: 30, max: 90 });
  assert.deepEqual(view.milestones, { value: 4, max: 11 });
  assert.deepEqual(view.bytes, { value: 200, max: 1000 });
  assert.equal(view.fps, 15);
  assert.equal(view.eta, 4);
  const verification = candidateProgress({
    ...snapshot,
    progress: {
      ...snapshot.progress!,
      phase: "verify-frames",
      completedMilestones: 6,
    },
  });
  assert.equal(verification.frames, null);
  assert.equal(verification.fps, null);
  assert.equal(verification.eta, null);
  assert.equal(
    candidateProgress({
      ...snapshot,
      progress: { ...snapshot.progress!, framesPerSecond: 0 },
    }).eta,
    null,
  );
  assert.equal(
    candidateProgress({
      ...snapshot,
      progress: { ...snapshot.progress!, completedMilestones: 11 },
    }).milestones,
    null,
  );
  assert.equal(encodeDuration(0), "0s");
  assert.equal(encodeDuration(61), "1m 1s");
  assert.equal(encodeDuration(null), "Unavailable");
});

test("11/11 telemetry and quarantined proposal cannot become a candidate receipt", () => {
  const snapshot: CandidateSnapshot = {
    ...state("running"),
    progress: {
      sequence: 2,
      phase: "candidate-ready",
      candidateBytes: 800,
      maximumBytes: 1000,
      completedMilestones: 11,
      totalMilestones: 11,
    },
  };
  assert.deepEqual(candidateProgress(snapshot).milestones, {
    value: 11,
    max: 11,
  });
  assert.equal(completedCandidate(snapshot), false);
  assert.deepEqual(candidateStatus(snapshot), ["Running", "active"]);
  assert.deepEqual(candidateStatus(state("candidate-completed")), [
    "Completion unconfirmed",
    "review",
  ]);
  const accepted: CandidateSnapshot = {
    ...state("candidate-completed"),
    completedCandidate: {
      version: 1,
      pairingSha256: hash,
      authorizationSha256: hash,
      signedReceiptSha256: hash,
      proposalSha256: hash,
      nativeResultSha256: hash,
      candidate: {
        ...source,
        rootId: "stage",
        relativePath: "invented-candidate.mkv",
      },
      acceptedUtc: "2026-12-31T18:00:00Z",
      archiveEligible: false,
      executable: false,
    },
  };
  assert.equal(completedCandidate(accepted), true);
  assert.equal(
    completedCandidate({
      ...accepted,
      completedCandidate: {
        ...accepted.completedCandidate!,
        archiveEligible: true,
      },
    }),
    false,
  );
  assert.equal(
    completedCandidate({
      ...accepted,
      completedCandidate: {
        ...accepted.completedCandidate!,
        candidate: {
          ...accepted.completedCandidate!.candidate,
          relativePath: "invented-candidate.mkv.partial",
        },
      },
    }),
    false,
  );
});

test("candidate view rejects mismatched immutable command and unsafe response envelopes", () => {
  const good = fixture();
  assert.deepEqual(parseCandidateQueue(good), good);
  assert.deepEqual(
    parseCandidateQueue({
      ...good,
      mode: "native-evidence",
      controlToken: null,
    }).mode,
    "native-evidence",
  );
  assert.throws(() =>
    parseCandidateQueue({ ...good, mode: "native-evidence" }),
  );
  assert.throws(() => parseCandidateQueue({ ...good, controlToken: null }));
  assert.throws(() =>
    parseCandidateQueue({ ...good, jobs: [good.jobs[0], good.jobs[0]] }),
  );
  const edited = (change: Partial<CandidateJob>) => ({
    ...good,
    jobs: [{ ...good.jobs[0], ...change }],
  });
  assert.throws(() =>
    parseCandidateQueue(edited({ sourceSha256: "c".repeat(64) })),
  );
  assert.throws(() =>
    parseCandidateQueue(edited({ commandSha256: "c".repeat(64) })),
  );
  assert.throws(() =>
    parseCandidateQueue(
      edited({
        snapshot: {
          ...state("running"),
          state: { ...state("running").state, revision: -1 },
        },
      }),
    ),
  );
});

test("managed queue controls allow request-cancel only when active, and refuse pending launch races", () => {
  assert.deepEqual(candidateActions("managed-native", state("queued")), [
    "pause",
    "cancel",
  ]);
  assert.deepEqual(candidateActions("managed-native", state("paused")), [
    "resume",
    "cancel",
  ]);
  assert.deepEqual(candidateActions("managed-native", state("running")), [
    "cancel",
  ]);
  assert.deepEqual(
    candidateActions("managed-native", state("queued"), true),
    [],
  );
  assert.deepEqual(
    candidateActions("managed-native", state("paused"), true),
    [],
  );
  assert.deepEqual(candidateActions("managed-native", state("running"), true), [
    "cancel",
  ]);
  for (const status of [
    "candidate-completed",
    "cancel-requested",
    "review-required",
    "cancelled",
  ])
    assert.deepEqual(candidateActions("managed-native", state(status)), []);
});

test("only the exact preapproved managed queued command can start, once per observed revision", () => {
  const job = {
    ...fixture().jobs[0],
    launchAllowed: true,
    launchPending: false,
  };
  assert.equal(canStartCandidate("managed-native", job), true);
  assert.equal(canStartCandidate("invented-queue", job), false);
  assert.equal(canStartCandidate("native-evidence", job), false);
  for (const invalid of [
    { ...job, launchAllowed: false },
    { ...job, launchAllowed: undefined },
    { ...job, launchPending: true },
    { ...job, launchPending: undefined },
    { ...job, commandSha256: "c".repeat(64) },
    { ...job, snapshot: state("running") },
    { ...job, snapshot: state("paused") },
    { ...job, snapshot: state("candidate-completed") },
  ])
    assert.equal(canStartCandidate("managed-native", invalid), false);
  const attempted = new Set<string>();
  attempted.add(candidateStartKey(job));
  assert.equal(
    canStartCandidate(
      "managed-native",
      job,
      attempted.has(candidateStartKey(job)),
    ),
    false,
  );
  assert.deepEqual(candidateStartRequest(job), {
    expectedRevision: 1,
    commandSha256: hash,
  });
  assert.deepEqual(Object.keys(candidateStartRequest(job)).sort(), [
    "commandSha256",
    "expectedRevision",
  ]);
  const later = {
    ...job,
    snapshot: {
      ...job.snapshot,
      state: { ...job.snapshot.state, revision: 2 },
    },
  };
  assert.notEqual(candidateStartKey(later), candidateStartKey(job));
  assert.equal(
    canStartCandidate(
      "managed-native",
      later,
      attempted.has(candidateStartKey(later)),
    ),
    true,
  );
});

test("managed view requires valid control envelope and mode-specific honest labels", () => {
  const old = fixture();
  const job = { ...old.jobs[0], launchAllowed: true, launchPending: false };
  const managed = { ...old, mode: "managed-native", jobs: [job] };
  assert.deepEqual(parseCandidateQueue(managed), managed);
  assert.throws(() => parseCandidateQueue({ ...managed, controlToken: null }));
  assert.throws(() =>
    parseCandidateQueue({
      ...managed,
      jobs: [{ ...job, launchPending: "false" }],
    }),
  );
  assert.throws(() => parseCandidateQueue({ ...old, jobs: [job] }));
  assert.throws(() =>
    parseCandidateQueue({
      ...managed,
      mode: "native-evidence",
      controlToken: null,
    }),
  );
  const mode = candidateModePresentation("managed-native");
  assert.match(mode.badge, /managed native/i);
  assert.match(mode.notice, /exact preapproved generated candidate plan/i);
  assert.match(mode.notice, /no production encoding/i);
  assert.match(mode.receiptNote, /not archive eligible/i);
  assert.doesNotMatch(Object.values(mode).join(" "), /invented|simulated/i);
  assert.match(
    candidateModePresentation("invented-queue").notice,
    /simulated/i,
  );
  assert.match(
    candidateModePresentation("native-evidence").badge,
    /read-only/i,
  );
});
