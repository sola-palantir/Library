import test from "node:test";
import assert from "node:assert/strict";
import {
  candidateActions,
  canStartCandidate,
  candidateModePresentation,
  fullTitleApprovalActive,
  fullTitleScope,
  candidateStartKey,
  candidateStartRequest,
  candidateProgress,
  candidateStatus,
  completedCandidate,
  encodeDuration,
  parseCandidateQueue,
  isInstalledCandidateView,
  stagingReview,
  stagingReviewJson,
  stagingReviewSha256,
  receiptVerificationView,
  canRecoverCandidate,
  recoveryRequest,
  recoveryPhase,
} from "./candidateQueue.ts";
import type {
  CandidateJob,
  CandidateQueueView,
  CandidateSnapshot,
  CandidateRecovery,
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

// Deterministic two-hour, 24 fps title telemetry, not a real media encode.
// Native-reported rates are independent of candidate byte-size constraints.
const longTitleFrames = 172_800;
const longTitleSourceBytes = 12_000_000_000;
function longTitleEncoding(
  sequence: number,
  framesEncoded: number,
  measuredFps: number,
  candidateBytes: number,
): CandidateSnapshot {
  return {
    ...state("running"),
    progress: {
      sequence,
      phase: "encoding",
      candidateBytes,
      maximumBytes: longTitleSourceBytes,
      completedMilestones: 4,
      totalMilestones: 11,
      framesEncoded,
      totalFrames: longTitleFrames,
      framesPerSecond: measuredFps,
      encodeEtaSeconds: (longTitleFrames - framesEncoded) / measuredFps,
    },
  };
}

test("long-title native frame telemetry preserves measured FPS and exact remaining encode ETA", () => {
  const cpu = candidateProgress(
    longTitleEncoding(7, 43_200, 24, 7_300_000_000),
  );
  assert.deepEqual(cpu.frames, { value: 43_200, max: 172_800 });
  assert.deepEqual(cpu.bytes, {
    value: 7_300_000_000,
    max: longTitleSourceBytes,
  });
  assert.deepEqual(cpu.milestones, { value: 4, max: 11 });
  assert.equal(cpu.fps, 24);
  assert.equal(cpu.eta, (cpu.frames!.max - cpu.frames!.value) / cpu.fps!);
  assert.equal(cpu.eta, 5_400);
  assert.equal(encodeDuration(cpu.eta), "1h 30m 0s");
  // The candidate's byte cap is not its frame fraction or overall ETA.
  assert.equal(cpu.frames!.value / cpu.frames!.max, 0.25);
  assert.ok(cpu.bytes!.value / cpu.bytes!.max > 0.6);

  const later = candidateProgress(
    longTitleEncoding(8, 102_000, 110.25, 9_400_000_000),
  );
  assert.deepEqual(later.frames, { value: 102_000, max: 172_800 });
  assert.equal(later.fps, 110.25);
  assert.equal(later.eta, (172_800 - 102_000) / 110.25);
  assert.equal(encodeDuration(later.eta), "10m 43s");

  const finalEncode = longTitleEncoding(
    9,
    longTitleFrames,
    110.25,
    9_500_000_000,
  );
  const finalView = candidateProgress(finalEncode);
  assert.equal(finalView.frames!.value, longTitleFrames);
  assert.equal(finalView.eta, 0);
  assert.equal(encodeDuration(finalView.eta), "0s");
  assert.deepEqual(finalView.milestones, { value: 4, max: 11 });
  assert.equal(completedCandidate(finalEncode), false);
  assert.deepEqual(candidateStatus(finalEncode), ["Running", "active"]);
});

test("long-title phase transitions clear encode-only metrics and 11/11 remains receipt-pending", () => {
  const encoded = longTitleEncoding(9, longTitleFrames, 110.25, 9_500_000_000);
  // Defensive presentation check: even if an older encode metric were still
  // present in a received snapshot, it must not display during verification.
  const steps = [
    ["verify-inventory", 5],
    ["verify-frames", 6],
    ["verify-packets", 7],
    ["verify-dts-packets", 7],
    ["verify-dts-frames", 7],
    ["verify-decode", 8],
    ["verify-hashes", 9],
    ["publishing", 10],
    ["candidate-ready", 11],
  ] as const;
  for (const [index, [phase, milestone]] of steps.entries()) {
    const snapshot: CandidateSnapshot = {
      ...encoded,
      progress: {
        ...encoded.progress!,
        sequence: 10 + index,
        phase,
        completedMilestones: milestone,
      },
    };
    const view = candidateProgress(snapshot);
    assert.deepEqual(view.milestones, { value: milestone, max: 11 });
    assert.equal(view.frames, null);
    assert.equal(view.fps, null);
    assert.equal(view.eta, null);
    assert.equal(view.bytes!.value, 9_500_000_000);
    assert.equal(completedCandidate(snapshot), false);
    assert.deepEqual(candidateStatus(snapshot), ["Running", "active"]);
    if (milestone === 11) {
      assert.match(view.label!, /receipt separate/i);
      assert.deepEqual(
        candidateStatus({
          ...snapshot,
          state: state("candidate-completed").state,
        }),
        ["Completion unconfirmed", "review"],
      );
    }
  }
});

test("managed long-title queue pause and running cancellation remain separate", () => {
  const queued = {
    ...fixture().jobs[0],
    launchAllowed: true,
    launchPending: false,
    snapshot: state("queued"),
  };
  assert.deepEqual(candidateActions("managed-native", queued.snapshot), [
    "pause",
    "cancel",
  ]);
  assert.equal(canStartCandidate("managed-native", queued), true);
  assert.equal(candidateProgress(queued.snapshot).eta, null);

  const paused = { ...queued, snapshot: state("paused") };
  assert.deepEqual(candidateActions("managed-native", paused.snapshot), [
    "resume",
    "cancel",
  ]);
  assert.equal(canStartCandidate("managed-native", paused), false);

  const active = {
    ...queued,
    launchAllowed: false,
    snapshot: longTitleEncoding(7, 43_200, 24, 7_300_000_000),
  };
  assert.deepEqual(candidateActions("managed-native", active.snapshot), [
    "cancel",
  ]);
  assert.equal(canStartCandidate("managed-native", active), false);
  const stopping = {
    ...active.snapshot,
    state: { ...active.snapshot.state, status: "cancel-requested" },
  };
  assert.deepEqual(candidateActions("managed-native", stopping), []);
  assert.deepEqual(candidateStatus(stopping), ["Cancel requested", "warning"]);
  assert.equal(completedCandidate(stopping), false);
});

// Invented read-model observations for the browser selector only. No actual
// native proof or signature is created, and no terminal result is asserted.
const observationTime = Date.parse("2026-12-31T18:00:00Z");
const receiptPending: CandidateSnapshot = {
  ...state("running"),
  claim: {
    claimId: "c".repeat(32),
    claimedUtc: "2026-12-31T17:55:00Z",
    expiresUtc: "2026-12-31T19:00:00Z",
    command: fixture().jobs[0].command,
  },
  lastContactUtc: "2026-12-31T18:00:00Z",
  progress: {
    sequence: 100,
    phase: "candidate-ready",
    completedMilestones: 11,
    totalMilestones: 11,
    candidateBytes: 9_500_000_000,
    maximumBytes: longTitleSourceBytes,
  },
  receiptVerification: {
    sessionId: id,
    sequence: 8,
    phase: "verify-packets",
    observedUtc: "2026-12-31T18:00:00.0000000+00:00",
    expiresUtc: "2026-12-31T18:05:00+00:00",
  },
};
test("managed receipt observations show distinct authenticated contact without completion, percent or ETA", () => {
  const view = receiptVerificationView(
    receiptPending,
    "managed-native",
    true,
    observationTime + 1000,
  );
  assert.equal(view?.title, "Re-verifying signed receipt");
  assert.equal(view?.live, true);
  assert.equal(view?.phaseLabel, "Rechecking copied candidate packets");
  assert.equal(view?.sequence, 8);
  assert.match(view!.contact, /awaiting accepted receipt/i);
  assert.equal(Object.hasOwn(view!, "eta"), false);
  assert.equal(Object.hasOwn(view!, "percent"), false);
  assert.deepEqual(candidateStatus(receiptPending), ["Running", "active"]);
  assert.deepEqual(candidateActions("managed-native", receiptPending), [
    "cancel",
  ]);
  assert.equal(candidateProgress(receiptPending).eta, null);
  assert.equal(candidateProgress(receiptPending).fps, null);
  assert.equal(completedCandidate(receiptPending), false);
  const lastHash = {
    ...receiptPending,
    receiptVerification: {
      ...receiptPending.receiptVerification!,
      sequence: 10,
      phase: "receipt-hash-after",
    },
  };
  assert.equal(
    receiptVerificationView(
      lastHash,
      "managed-native",
      true,
      observationTime + 1000,
    )?.title,
    "Re-verifying signed receipt",
  );
  assert.equal(completedCandidate(lastHash), false);
});

test("cancel, review, offline, expiry and historical evidence cannot imply live reproof", () => {
  for (const status of [
    "cancel-requested",
    "review-required",
    "candidate-completed",
  ]) {
    const snapshot = {
      ...receiptPending,
      state: { ...receiptPending.state, status },
    };
    const view = receiptVerificationView(
      snapshot,
      "managed-native",
      true,
      observationTime + 1000,
    );
    assert.equal(view?.live, false);
    assert.match(view!.title, /historical/i);
    assert.deepEqual(candidateActions("managed-native", snapshot), []);
  }
  assert.equal(
    receiptVerificationView(
      receiptPending,
      "native-evidence",
      true,
      observationTime + 1000,
    )?.live,
    false,
  );
  assert.equal(
    receiptVerificationView(
      receiptPending,
      "managed-native",
      false,
      observationTime + 1000,
    )?.live,
    false,
  );
  const stale = receiptVerificationView(
    receiptPending,
    "managed-native",
    true,
    observationTime + 90_000,
  );
  assert.equal(stale?.live, false);
  assert.match(stale!.contact, /no current liveness claim/i);
  const expired = receiptVerificationView(
    receiptPending,
    "managed-native",
    true,
    observationTime + 300_000,
  );
  assert.equal(expired?.live, false);
  assert.match(expired!.contact, /deadline passed/i);
  assert.equal(candidateStatus(receiptPending)[0], "Running");
  const simulated = receiptVerificationView(
    receiptPending,
    "invented-queue",
    true,
    observationTime + 1000,
  );
  assert.equal(simulated?.live, false);
  assert.match(simulated!.title, /invented/i);
  assert.match(simulated!.contact, /no authenticated native/i);
});

test("receipt verification read model rejects malformed, unqualified or inconsistent observations", () => {
  const base = fixture();
  const withSnapshot = (snapshot: CandidateSnapshot) => ({
    ...base,
    mode: "managed-native",
    jobs: [{ ...base.jobs[0], snapshot }],
  });
  assert.deepEqual(
    parseCandidateQueue(withSnapshot(receiptPending)).jobs[0].snapshot
      .receiptVerification,
    receiptPending.receiptVerification,
  );
  for (const bad of [
    { phase: "verify-dts-packets" },
    { phase: "arbitrary" },
    { sequence: 0 },
    { sequence: 2049 },
    { sequence: 2 },
    { sessionId: "0".repeat(32) },
    { observedUtc: "2026-12-31T12:00:00-06:00" },
    { observedUtc: "2026-02-30T18:00:00Z" },
    { expiresUtc: "2026-12-31T18:00:00Z" },
    { expiresUtc: "2027-01-01T18:00:00Z" },
  ]) {
    const snapshot = {
      ...receiptPending,
      receiptVerification: { ...receiptPending.receiptVerification!, ...bad },
    };
    assert.throws(() => parseCandidateQueue(withSnapshot(snapshot)));
    assert.equal(
      receiptVerificationView(
        snapshot,
        "managed-native",
        true,
        observationTime + 1000,
      ),
      null,
    );
  }
  for (const inconsistent of [
    { ...receiptPending, claim: null },
    { ...receiptPending, claim: { ...receiptPending.claim!, claimId: "bad" } },
    {
      ...receiptPending,
      claim: { ...receiptPending.claim!, expiresUtc: "2026-12-31T18:01:00Z" },
    },
    { ...receiptPending, lastContactUtc: null },
    { ...receiptPending, lastContactUtc: "2026-12-31T18:00:01Z" },
    { ...receiptPending, lastContactUtc: "2026-12-31T12:00:00-06:00" },
    {
      ...receiptPending,
      state: state("candidate-completed").state,
      completedCandidate: {
        version: 1,
        pairingSha256: hash,
        authorizationSha256: hash,
        signedReceiptSha256: hash,
        proposalSha256: hash,
        nativeResultSha256: hash,
        sessionId: "d".repeat(32),
        candidate: {
          ...source,
          rootId: "stage",
          relativePath: "invented-candidate.mkv",
        },
        acceptedUtc: "2026-12-31T18:01:00Z",
        archiveEligible: false,
        executable: false,
      },
    },
  ])
    assert.throws(() => parseCandidateQueue(withSnapshot(inconsistent)));
  const wrongPhase = {
    ...receiptPending,
    progress: {
      ...receiptPending.progress!,
      phase: "encoding",
      completedMilestones: 4,
    },
  };
  assert.throws(() => parseCandidateQueue(withSnapshot(wrongPhase)));
  assert.equal(
    receiptVerificationView(
      wrongPhase,
      "managed-native",
      true,
      observationTime + 1000,
    ),
    null,
  );
  assert.throws(() =>
    parseCandidateQueue(
      withSnapshot({ ...receiptPending, state: state("queued").state }),
    ),
  );
  assert.equal(
    receiptVerificationView(
      { ...receiptPending, receiptVerification: undefined },
      "managed-native",
      true,
      observationTime + 1000,
    ),
    null,
  );
});

test("full-title scope is separately validated and never renews the exact UTC approval", () => {
  const old = fixture();
  const job = { ...old.jobs[0], launchAllowed: true, launchPending: false };
  const managed = {
    ...old,
    mode: "managed-native",
    jobs: [job],
    scope: fullTitleScope,
    approvedFromUtc: "2027-01-01T00:00:00+00:00",
    approvedUntilUtc: "2027-01-02T00:00:00+00:00",
    approvedPlanSha256: hash,
  };
  const valid = parseCandidateQueue(managed);
  assert.deepEqual(valid, managed);
  assert.equal(
    fullTitleApprovalActive(valid, Date.parse("2027-01-01T00:00:00Z")),
    true,
  );
  assert.equal(
    fullTitleApprovalActive(valid, Date.parse("2027-01-02T00:00:00Z")),
    false,
  );
  assert.equal(
    fullTitleApprovalActive(valid, Date.parse("2026-12-31T23:59:59Z")),
    false,
  );
  assert.equal(fullTitleApprovalActive(old, Date.now()), true);
  const mode = candidateModePresentation("managed-native", fullTitleScope);
  assert.match(mode.badge, /full-title/i);
  assert.match(mode.notice, /no renewal/i);
  assert.match(mode.notice, /archive authorization/i);
  assert.match(mode.receiptNote, /historical/i);
  assert.doesNotMatch(mode.notice, /generated|invented/i);
  for (const bad of [
    { ...managed, mode: "invented-queue" },
    { ...managed, scope: "unqualified" },
    { ...managed, scope: null },
    { ...managed, approvedPlanSha256: null },
    { ...managed, approvedFromUtc: "2027-01-01T00:00:00-06:00" },
    { ...managed, approvedUntilUtc: "2027-01-02T00:00:01Z" },
    { ...managed, approvedUntilUtc: managed.approvedFromUtc },
    { ...managed, jobs: [job, job] },
    {
      ...managed,
      jobs: [
        {
          ...job,
          command: {
            ...job.command,
            dtsDurationPolicy:
              "diagnostic-dts-hdma-matroska-default-duration-v1",
          },
        },
      ],
    },
    {
      ...managed,
      jobs: [
        {
          ...job,
          command: {
            ...job.command,
            sourceReview: {
              ...job.command.sourceReview,
              editorialClockPolicy:
                "discard-validated-progressive-avc-editorial-clock-v1",
            },
          },
        },
      ],
    },
  ])
    assert.throws(() => parseCandidateQueue(bad));
});

test("installed candidate workspace requires the exact catalog selection digest; standalone scope remains valid only outside it", () => {
  const old = fixture(),
    job = { ...old.jobs[0], launchAllowed: true, launchPending: false };
  const standalone = {
    ...old,
    mode: "managed-native",
    jobs: [job],
    scope: fullTitleScope,
    approvedFromUtc: "2027-01-01T00:00:00Z",
    approvedUntilUtc: "2027-01-01T01:00:00Z",
    approvedPlanSha256: hash,
  };
  assert.equal(
    isInstalledCandidateView(parseCandidateQueue(standalone)),
    false,
  );
  const installed = {
    ...standalone,
    catalogSelectionSha256: "c".repeat(64),
    installedQualificationOnly: true,
    catalogAuthorityScope: "generated-installed-catalog-currency-v1",
    catalogAuthoritySha256: "d".repeat(64),
    catalogAuthorityExpiresUtc: "2027-01-01T00:10:00Z",
  };
  assert.throws(() =>
    parseCandidateQueue({ ...standalone, catalogSelectionSha256: hash }),
  );
  assert.throws(() =>
    parseCandidateQueue({
      ...installed,
      catalogAuthoritySha256: hash.slice(1),
    }),
  );
  assert.equal(
    fullTitleApprovalActive(
      parseCandidateQueue(installed),
      Date.parse("2027-01-01T00:11:00Z"),
    ),
    false,
  );
  assert.equal(isInstalledCandidateView(parseCandidateQueue(installed)), true);
  assert.equal(
    isInstalledCandidateView(
      parseCandidateQueue({
        ...installed,
        installedQualificationOnly: false,
        catalogAuthorityScope: "installed-catalog-currency-v1",
      }),
    ),
    true,
  );
  assert.throws(() =>
    parseCandidateQueue({ ...installed, installedQualificationOnly: false }),
  );
  assert.throws(() =>
    parseCandidateQueue({ ...installed, catalogAuthorityScope: "unknown" }),
  );
  for (const selection of ["", "invalid", "0".repeat(64), 12])
    assert.throws(() =>
      parseCandidateQueue({ ...installed, catalogSelectionSha256: selection }),
    );
  assert.equal(
    isInstalledCandidateView(
      parseCandidateQueue({
        ...installed,
        catalogSelectionSha256: null,
        installedQualificationOnly: null,
        catalogAuthoritySha256: null,
        catalogAuthorityScope: null,
        catalogAuthorityExpiresUtc: null,
      }),
    ),
    false,
  );
  assert.throws(() =>
    parseCandidateQueue({ ...old, catalogSelectionSha256: hash }),
  );
});

// Deliberately invented structural projections. No native execution or receipt.
const recoveryFixture = (): CandidateQueueView => {
  const base = fixture();
  const command = {
    ...base.jobs[0].command,
    dtsDurationPolicy: "diagnostic-dts-hdma-matroska-default-duration-v1",
  };
  return {
    mode: "managed-recovery",
    label: "Invented recovery projection only",
    controlToken: hash,
    jobs: [],
    recovery: {
      jobId: id,
      command,
      commandSha256: hash,
      recoveryPlanSha256: "c".repeat(64),
      reviewSha256: hash,
      approvedRecoveryEvidenceSha256: hash,
      historicalCandidate: {
        rootId: "stage",
        relativePath: "reviewed-pps-nvenc-cq24-" + id + ".mkv.partial",
        observation: {
          bytes: 500,
          ticks: 639344448000000000,
          identity: "4:5:6",
        },
        sha256: "d".repeat(64),
      },
      reconcile: false,
      approvedFromUtc: "2027-01-01T01:00:00Z",
      approvedUntilUtc: "2027-01-01T03:00:00Z",
      status: "queued",
      revision: 1,
      claimId: null,
      phase: null,
      sequence: null,
      lastContactUtc: null,
      completedCandidate: null,
      resultSha256: null,
      failureCategory: null,
      launchAllowed: true,
      cancelAllowed: true,
      terminalReceiptEligible: false,
      archiveEligible: false,
      executable: false,
    },
  };
};
test("managed recovery exact projection enables only a one-use verification request", () => {
  const view = parseCandidateQueue(recoveryFixture());
  const row = view.recovery!;
  const now = Date.parse("2027-01-01T02:00:00Z");
  assert.equal(canRecoverCandidate(row, false, now), true);
  assert.equal(canRecoverCandidate(row, true, now), false);
  assert.equal(
    canRecoverCandidate(row, false, Date.parse(row.approvedUntilUtc)),
    false,
  );
  assert.deepEqual(recoveryRequest(row), {
    expectedRevision: 1,
    commandSha256: hash,
    recoveryPlanSha256: "c".repeat(64),
  });
  assert.equal(
    candidateModePresentation(view.mode).badge,
    "Approved recovery · isolated",
  );
  assert.deepEqual(candidateActions(view.mode, state("running")), []);
  assert.equal(canStartCandidate(view.mode, fixture().jobs[0]), false);
});
test("invented recovery observations never imply a percent, completion or fresh contact", () => {
  const view = recoveryFixture(),
    row = view.recovery!;
  Object.assign(row, {
    status: "running",
    launchAllowed: false,
    claimId: id,
    phase: "verify-dts-frames",
    sequence: 9,
    lastContactUtc: "2027-01-01T02:00:00Z",
  });
  assert.equal(parseCandidateQueue(view).recovery?.status, "running");
  const observation = recoveryPhase(
    row,
    true,
    Date.parse("2027-01-01T02:00:30Z"),
  );
  assert.equal(observation.recent, true);
  assert.match(observation.label, /DTS frame/);
  assert.equal(
    recoveryPhase(row, true, Date.parse("2027-01-01T02:01:01Z")).recent,
    false,
  );
  assert.equal(
    recoveryPhase(row, false, Date.parse("2027-01-01T02:00:30Z")).recent,
    false,
  );
  assert.equal(
    recoveryPhase(
      { ...row, status: "review-required" },
      true,
      Date.parse("2027-01-01T02:00:30Z"),
    ).recent,
    false,
  );
  assert.equal(row.completedCandidate, null);
});
test("recovery completion requires exact final physical identity and nonauthority flags", () => {
  const view = recoveryFixture(),
    row = view.recovery!;
  const final = {
    ...row.historicalCandidate,
    relativePath: row.historicalCandidate.relativePath.replace(
      /\.partial$/,
      "",
    ),
  };
  Object.assign(row, {
    status: "recovery-completed",
    claimId: id,
    phase: "recovery-completed",
    sequence: 12,
    lastContactUtc: "2027-01-01T02:00:00Z",
    completedCandidate: final,
    resultSha256: hash,
    launchAllowed: false,
    cancelAllowed: false,
  });
  assert.equal(
    parseCandidateQueue(view).recovery?.completedCandidate?.sha256,
    row.historicalCandidate.sha256,
  );
  for (const mutation of [
    { status: "running" },
    { archiveEligible: true },
    { terminalReceiptEligible: true },
    { executable: true },
    { completedCandidate: null },
    { resultSha256: null },
    { completedCandidate: { ...final, sha256: hash } },
    { completedCandidate: { ...final, relativePath: "wrong.mkv" } },
    {
      completedCandidate: {
        ...final,
        observation: { ...final.observation, ticks: 3 },
      },
    },
    { phase: "encoding" },
    { launchAllowed: true },
    { cancelAllowed: true },
  ])
    assert.throws(() =>
      parseCandidateQueue({ ...view, recovery: { ...row, ...mutation } }),
    );
  assert.throws(() => parseCandidateQueue({ ...view, jobs: fixture().jobs }));
  assert.throws(() => parseCandidateQueue({ ...view, mode: "managed-native" }));
  assert.throws(() =>
    parseCandidateQueue({ ...view, recovery: { ...row, phase: "unknown" } }),
  );
});

// Recovery approval and authenticated observation bounds mirror the native
// recovery contract, not the longer ordinary full-title policy.
test("recovery rejects approval windows beyond twelve hours and observations beyond 32768", () => {
  const view = recoveryFixture();
  const row = view.recovery!;
  const exactUntil = "2027-01-01T13:00:00Z";
  assert.equal(
    parseCandidateQueue({
      ...view,
      recovery: { ...row, approvedUntilUtc: exactUntil },
    }).recovery?.approvedUntilUtc,
    exactUntil,
  );
  const over = { ...row, approvedUntilUtc: "2027-01-01T13:00:00.001Z" };
  assert.throws(() => parseCandidateQueue({ ...view, recovery: over }));
  assert.equal(
    canRecoverCandidate(over, false, Date.parse(row.approvedFromUtc)),
    false,
  );
  const active: CandidateRecovery = {
    ...row,
    status: "running",
    launchAllowed: false,
    claimId: id,
    phase: "verify-decode",
    sequence: 32768,
    lastContactUtc: "2027-01-01T02:00:00Z",
  };
  assert.equal(
    parseCandidateQueue({ ...view, recovery: active }).recovery?.sequence,
    32768,
  );
  for (const sequence of [-1, 0, 1.5, 32769, Number.MAX_SAFE_INTEGER])
    assert.throws(() =>
      parseCandidateQueue({ ...view, recovery: { ...active, sequence } }),
    );
});

// Invented historical installed candidate projection, never native receipt authority.
test("staging review exports only exact accepted installed catalog-bound receipt identifiers", async () => {
  const old = fixture(),
    job = old.jobs[0];
  const receipt = {
    version: 1,
    pairingSha256: hash,
    authorizationSha256: hash,
    sessionId: id,
    signedReceiptSha256: "e".repeat(64),
    proposalSha256: hash,
    nativeResultSha256: hash,
    candidate: {
      rootId: "stage",
      relativePath: "reviewed-pps-nvenc-cq24-" + id + ".mkv",
      observation: { bytes: 500, ticks: 2, identity: "4:5:6" },
      sha256: "f".repeat(64),
    },
    acceptedUtc: "2027-01-01T00:08:00Z",
    archiveEligible: false,
    executable: false,
  };
  const snapshot: CandidateSnapshot = {
    ...state("candidate-completed"),
    claim: {
      jobId: id,
      commandSha256: hash,
      claimId: id,
      claimedUtc: "2027-01-01T00:00:00Z",
      expiresUtc: "2027-01-01T00:30:00Z",
      command: job.command,
    },
    completedCandidate: receipt,
  };
  const installed: CandidateQueueView = {
    ...old,
    mode: "managed-native",
    scope: fullTitleScope,
    approvedFromUtc: "2027-01-01T00:00:00Z",
    approvedUntilUtc: "2027-01-01T01:00:00Z",
    approvedPlanSha256: hash,
    catalogSelectionSha256: "c".repeat(64),
    queueInstanceId: "9".repeat(32),
    installedQualificationOnly: false,
    catalogAuthorityScope: "installed-catalog-currency-v1",
    catalogAuthoritySha256: "d".repeat(64),
    catalogAuthorityExpiresUtc: "2027-01-01T00:10:00Z",
    jobs: [{ ...job, snapshot, launchAllowed: false, launchPending: false }],
  };
  const record = stagingReview(parseCandidateQueue(installed))!;
  const expected = {
    version: 1,
    queueInstanceId: "9".repeat(32),
    jobId: id,
    commandSha256: hash,
    signedReceiptSha256: "e".repeat(64),
    approvedCandidatePlanSha256: hash,
    catalogSelectionSha256: "c".repeat(64),
  };
  assert.deepEqual(record, expected);
  const json = stagingReviewJson(record);
  assert.equal(json, JSON.stringify(expected));
  assert.match(await stagingReviewSha256(json), /^[a-f0-9]{64}$/);
  assert.doesNotMatch(json, /relativePath|secret|key|token|receiptJson/i);
  assert.equal(
    stagingReview(parseCandidateQueue({ ...installed, queueInstanceId: null })),
    null,
  );
  assert.throws(() =>
    parseCandidateQueue({ ...installed, queueInstanceId: "invalid" }),
  );
  assert.throws(() => parseCandidateQueue({ ...old, queueInstanceId: id }));
  assert.ok(
    stagingReview(
      parseCandidateQueue({
        ...installed,
        installedQualificationOnly: true,
        catalogAuthorityScope: "generated-installed-catalog-currency-v1",
      }),
    ),
  );
  for (const bad of [
    { ...snapshot, state: { ...snapshot.state, status: "running" } },
    { ...snapshot, completedCandidate: null },
    { ...snapshot, claim: null },
    {
      ...snapshot,
      claim: { ...snapshot.claim!, commandSha256: "f".repeat(64) },
    },
    { ...snapshot, reviewReason: "operator-uncertain" },
    { ...snapshot, completedCandidate: { ...receipt, executable: true } },
    { ...snapshot, completedCandidate: { ...receipt, archiveEligible: true } },
    { ...snapshot, completedCandidate: { ...receipt, sessionId: "invalid" } },
    {
      ...snapshot,
      completedCandidate: {
        ...receipt,
        candidate: { ...receipt.candidate, relativePath: "wrong.mkv" },
      },
    },
    {
      ...snapshot,
      completedCandidate: {
        ...receipt,
        candidate: { ...receipt.candidate, sha256: hash },
      },
    },
  ])
    assert.equal(
      stagingReview({
        ...installed,
        jobs: [{ ...installed.jobs[0], snapshot: bad }],
      }),
      null,
    );
});
