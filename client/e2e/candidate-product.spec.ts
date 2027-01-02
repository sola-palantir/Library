import {
  test,
  expect,
  type APIRequestContext,
  type Page,
} from "@playwright/test";
import { readFile } from "node:fs/promises";
import { createHash } from "node:crypto";

// Actual product routes and durable controls; no native dispatch, real media,
// or production catalog. One explicitly invented browser-presentation test
// projects a read-only receipt observation onto a fetched fixture response.
// It never creates a signed native receipt or writes the fixture queue.
const enabled =
  process.env.LIBRARY_CANDIDATE_PRODUCT_QUALIFICATION === "enabled";
const root = "/api/native-candidates";
const apiOrigin = "http://127.0.0.1:5080";
const uiOrigin = process.env.LIBRARY_BASE_URL || "http://127.0.0.1:5173";

type CandidateJob = {
  jobId: string;
  sourceLabel: string;
  profile: string;
  sourceSha256: string;
  commandSha256: string;
  sourceProofSha256: string;
  snapshot: {
    state: {
      jobId: string;
      status: string;
      revision: number;
      commandSha256: string;
    };
    claim?: { claimId: string } | null;
    progress?: unknown;
    receiptVerification?: unknown;
    lastContactUtc?: string | null;
    completedCandidate?: unknown;
    quarantinedResult?: unknown;
  };
};
type CandidateState = {
  mode: string;
  label: string;
  controlToken: string;
  jobs: CandidateJob[];
};

async function state(request: APIRequestContext): Promise<CandidateState> {
  const response = await request.get(root);
  expect(response.status()).toBe(200);
  const result = (await response.json()) as CandidateState;
  expect(result.mode).toBe("invented-queue");
  expect(result.label).toContain("no real encoding");
  expect(result.controlToken.length).toBeGreaterThanOrEqual(16);
  expect(result.jobs).toHaveLength(3);
  expect(new Set(result.jobs.map((job) => job.jobId)).size).toBe(3);
  for (const job of result.jobs) {
    expect(job.jobId).toMatch(/^[a-f0-9]{32}$/);
    expect(job.sourceSha256).toMatch(/^[a-f0-9]{64}$/);
    expect(job.commandSha256).toMatch(/^[a-f0-9]{64}$/);
    expect(job.sourceProofSha256).toMatch(/^[a-f0-9]{64}$/);
    expect(job.snapshot.state.jobId).toBe(job.jobId);
    expect(job.snapshot.state.commandSha256).toBe(job.commandSha256);
    expect(job.snapshot.state.status).not.toBe("candidate-completed");
    expect(job.snapshot.completedCandidate ?? null).toBeNull();
    expect(job.snapshot.quarantinedResult ?? null).toBeNull();
  }
  return result;
}
function find(model: CandidateState, sourceLabel: string): CandidateJob {
  const job = model.jobs.find((item) => item.sourceLabel === sourceLabel);
  if (!job) throw new Error(`Missing expected invented job ${sourceLabel}`);
  return job;
}
function card(page: Page, job: CandidateJob) {
  return page.locator(
    `[data-testid="qualification-job"][data-job-id="${job.jobId}"]`,
  );
}
async function navigate(page: Page) {
  const execution = page.waitForResponse(
    (response) =>
      new URL(response.url()).pathname === "/api/execution" &&
      response.request().method() === "GET",
  );
  await page.goto("/");
  expect((await execution).ok()).toBe(true);
}

// Always exercised by normal catalog-only CI. Never set the fixture opt-in
// merely to run the existing app tests.
test("actual product API feature gate defaults off", async ({ request }) => {
  test.skip(enabled, "Explicit enabled fixture run only");
  expect(
    (await (await request.get("/api/execution")).json()).candidateQueueEnabled,
  ).toBe(false);
  expect((await request.get(root)).status()).toBe(404);
  expect(
    (
      await request.post(`${root}/${"1".repeat(32)}/start`, {
        data: { expectedRevision: 0, commandSha256: "a".repeat(64) },
      })
    ).status(),
  ).toBe(404);
  expect(
    (
      await request.post(`${root}/${"1".repeat(32)}/control`, {
        data: { expectedRevision: 1, action: "pause" },
      })
    ).status(),
  ).toBe(404);
});

test("actual product navigation hides disabled candidate queue", async ({
  page,
}) => {
  test.skip(enabled, "Explicit enabled fixture run only");
  await navigate(page);
  await expect(
    page.getByRole("navigation", { name: "Main navigation" }),
  ).toBeVisible();
  await expect(
    page.getByRole("button", { name: "Library", exact: true }),
  ).toBeVisible();
  await expect(
    page.getByRole("button", { name: "Candidate jobs", exact: true }),
  ).toHaveCount(0);
  await expect(page.getByTestId("qualification-job")).toHaveCount(0);
  await page
    .getByRole("button", { name: "Recovery workspace", exact: true })
    .click();
  const info = page.getByTestId("recovery-workspace-info");
  await expect(info).toContainText("Library.Manager.exe recovery-open");
  await expect(
    info.getByRole("link", { name: "Read the recovery operator guide" }),
  ).toHaveAttribute("href", /github\.com\/sola-palantir\/Library/);
  await expect(
    page.getByRole("button", { name: "Resume verification", exact: true }),
  ).toHaveCount(0);
});

test("actual product API qualification enforces exact revisions and refuses unauthorized controls", async ({
  request,
}) => {
  test.skip(!enabled, "Requires explicit isolated invented fixture");
  const execution = await (await request.get("/api/execution")).json();
  expect(execution.candidateQueueEnabled).toBe(true);
  expect(execution.backend).toBe("windows-worker");
  expect(execution.localExecution).toBe(false);
  expect(execution.workerConnected).toBe(false);
  expect(execution.mediaTransfer).toBe(false);
  const baseline = await state(request);
  const gpu = find(baseline, "Invented queued GPU");
  const rev = gpu.snapshot.state.revision;
  const target = `${apiOrigin}${root}/${gpu.jobId}/control`;
  const pause = { expectedRevision: rev, action: "pause" };
  const token = {
    "X-Qualification-Control": baseline.controlToken,
    Origin: apiOrigin,
  };
  expect(
    (
      await request.post(`${apiOrigin}${root}/${gpu.jobId}/start`, {
        data: { expectedRevision: rev, commandSha256: gpu.commandSha256 },
        headers: token,
      })
    ).status(),
  ).toBe(404);
  const refused = async (
    data: unknown,
    headers: Record<string, string>,
    status: number,
  ) => {
    const response = await request.post(target, {
      data: data as object,
      headers,
    });
    expect(response.status()).toBe(status);
    expect(find(await state(request), gpu.sourceLabel).snapshot).toEqual(
      gpu.snapshot,
    );
  };
  await refused(pause, { Origin: apiOrigin }, 403);
  await refused(
    pause,
    { ...token, "X-Qualification-Control": "wrong-local-token" },
    403,
  );
  await refused({ expectedRevision: rev }, token, 400);
  await refused({ action: "pause" }, token, 400);
  await refused({ ...pause, expectedRevision: rev + 1 }, token, 409);
  await refused({ ...pause, action: "complete" }, token, 409);
  await refused({ ...pause, arbitraryCommand: "invented" }, token, 400);
  await refused(pause, { ...token, Origin: "https://example.invalid" }, 403);
  await refused(pause, { ...token, "Content-Type": "text/plain" }, 415);
  const malformed = await request.post(target, {
    data: "{",
    headers: { ...token, "Content-Type": "application/json" },
  });
  expect(malformed.status()).toBe(400);
  expect(find(await state(request), gpu.sourceLabel).snapshot).toEqual(
    gpu.snapshot,
  );
  // ASP.NET host filtering can refuse before the candidate endpoint, so both
  // 400 (host middleware) and 403 (candidate boundary) are strict refusals.
  const hostileHost = await request.post(target, {
    data: pause,
    headers: { ...token, Host: "example.invalid" },
  });
  expect([400, 403]).toContain(hostileHost.status());
  expect(find(await state(request), gpu.sourceLabel).snapshot).toEqual(
    gpu.snapshot,
  );
  const dispatch = await request.get("/api/worker/dispatch");
  expect(
    dispatch.status() === 404 ||
      !dispatch.headers()["content-type"]?.includes("application/json"),
  ).toBe(true);
  // A real successful API transition preserves exact binding and increases CAS
  // by only one; restore queued state for the subsequent browser test.
  for (const [action, expected, revision] of [
    ["pause", "paused", rev],
    ["resume", "queued", rev + 1],
  ] as const) {
    expect(
      (
        await request.post(target, {
          data: { action, expectedRevision: revision },
          headers: token,
        })
      ).status(),
    ).toBe(200);
    const latest = find(await state(request), gpu.sourceLabel);
    expect(latest.snapshot.state.status).toBe(expected);
    expect(latest.snapshot.state.revision).toBe(revision + 1);
    expect(latest.snapshot.claim ?? null).toBeNull();
    expect(latest.commandSha256).toBe(gpu.commandSha256);
    expect(latest.sourceProofSha256).toBe(gpu.sourceProofSha256);
  }
});

test("actual React renders explicitly invented receipt re-verification without native success or mutation", async ({
  page,
  request,
}) => {
  test.skip(!enabled, "Requires explicit isolated invented fixture");
  const before = await state(request);
  const running = find(before, "Invented running CPU");
  expect(running.snapshot.state.status).toBe("running");
  let projectedStatus = "running";
  let mutations = 0;
  await page.route("**/*", (route) => {
    if (new URL(route.request().url()).origin !== uiOrigin)
      return route.abort();
    if (
      route.request().method() !== "GET" &&
      new URL(route.request().url()).pathname.startsWith(root)
    ) {
      mutations++;
      return route.abort();
    }
    return route.continue();
  });
  // This is a browser-only rendering projection of a real GET response, not
  // an actual native heartbeat or accepted receipt. Keep invented mode and
  // label the projection explicitly; no backend state/action is fabricated.
  await page.route("**/api/native-candidates", async (route) => {
    const response = await route.fetch();
    const view = (await response.json()) as CandidateState;
    expect(view.mode).toBe("invented-queue");
    view.label =
      "Invented browser receipt observation projection (no native proof or encoding)";
    const projected = find(view, running.sourceLabel);
    const observed = new Date().toISOString();
    projected.snapshot.state.status = projectedStatus;
    projected.snapshot.progress = {
      sequence: 3,
      phase: "candidate-ready",
      candidateBytes: 100000,
      maximumBytes: 2000000,
      completedMilestones: 11,
      totalMilestones: 11,
    };
    projected.snapshot.receiptVerification = {
      sessionId: "1".repeat(32),
      sequence: 7,
      phase: "verify-packets",
      observedUtc: observed,
      expiresUtc: new Date(Date.now() + 240000).toISOString(),
    };
    projected.snapshot.lastContactUtc = observed;
    // No accepted candidate or quarantined proposal is supplied by either
    // the actual fixture or this presentation-only projection.
    await route.fulfill({ response, json: view });
  });
  await navigate(page);
  await page
    .getByRole("button", { name: "Candidate jobs", exact: true })
    .click();
  await expect(page.getByTestId("candidate-mode")).toContainText(/invented/i);
  const active = card(page, running);
  await expect(active.getByTestId("job-status")).toHaveText("Running");
  await expect(active.getByTestId("job-milestones")).toContainText(
    /11\s*\/\s*11/,
  );
  const verification = active.getByTestId("receipt-verification");
  await expect(
    verification.getByTestId("receipt-verification-title"),
  ).toHaveText("Invented receipt re-verification observation");
  await expect(
    verification.getByTestId("receipt-verification-phase"),
  ).toHaveText("Rechecking copied candidate packets");
  await expect(
    verification.getByTestId("receipt-verification-contact"),
  ).toContainText(/no authenticated native/i);
  await expect(verification).toContainText(/no percent or ETA/i);
  await expect(active.getByTestId("job-fps")).toHaveCount(0);
  await expect(active.getByTestId("job-eta")).toHaveCount(0);
  await expect(
    active.getByRole("button", { name: "Pause", exact: true }),
  ).toHaveCount(0);
  await expect(
    active.getByRole("button", { name: "Request cancel", exact: true }),
  ).toBeVisible();
  await expect(page.getByTestId("completed-evidence")).toHaveCount(0);

  projectedStatus = "cancel-requested";
  await page
    .getByRole("button", { name: "Refresh candidate queue", exact: true })
    .click();
  await expect(active.getByTestId("job-status")).toHaveText("Cancel requested");
  await expect(
    verification.getByTestId("receipt-verification-title"),
  ).toHaveText("Invented historical receipt re-verification observation");
  await expect(
    active.getByRole("button", { name: "Request cancel", exact: true }),
  ).toHaveCount(0);
  await expect(page.getByTestId("completed-evidence")).toHaveCount(0);
  expect(mutations).toBe(0);
  expect(await state(request)).toEqual(before);
});

test("actual product browser renders durable controls and truthful candidate progress", async ({
  page,
  request,
}, testInfo) => {
  test.skip(!enabled, "Requires explicit isolated invented fixture");
  const baseline = await state(request);
  const gpu = find(baseline, "Invented queued GPU");
  const cpu = find(baseline, "Invented queued CPU");
  const running = find(baseline, "Invented running CPU");
  expect(gpu.snapshot.state.status).toBe("queued");
  expect(cpu.snapshot.state.status).toBe("queued");
  expect(running.snapshot.state.status).toBe("running");
  const pageErrors: string[] = [];
  page.on("pageerror", (error) => pageErrors.push(error.message));
  // Never allow this invented test app to contact external services.
  await page.route("**/*", (route) =>
    new URL(route.request().url()).origin === uiOrigin
      ? route.continue()
      : route.abort(),
  );
  await navigate(page);
  const nav = page.getByRole("button", { name: "Candidate jobs", exact: true });
  await expect(nav).toBeVisible();
  await nav.click();
  await expect(page.getByTestId("candidate-mode")).toContainText(/invented/i);
  for (const job of [gpu, cpu, running])
    await expect(card(page, job)).toContainText(job.sourceLabel);
  await expect(page.getByTestId("completed-evidence")).toHaveCount(0);
  await expect(page.getByTestId("quarantined-evidence")).toHaveCount(0);
  const active = card(page, running);
  await expect(active.getByTestId("job-phase")).toContainText(/encoding/i);
  await expect(active.getByTestId("job-milestones")).toContainText(
    /4\s*\/\s*11/,
  );
  await expect(active.getByTestId("job-fps")).toContainText("24");
  await expect(active.getByTestId("job-eta")).toContainText("3");
  await expect(
    active.getByRole("button", { name: "Pause", exact: true }),
  ).toHaveCount(0);
  await page.screenshot({
    path: testInfo.outputPath("candidate-actual-initial.png"),
    fullPage: true,
  });
  async function click(
    job: CandidateJob,
    action: string,
    status: string,
    label: string,
  ) {
    const before = find(await state(request), job.sourceLabel);
    await card(page, job)
      .getByRole("button", { name: action, exact: true })
      .click();
    await expect(card(page, job).getByTestId("job-status")).toHaveText(label);
    const after = find(await state(request), job.sourceLabel);
    expect(after.snapshot.state.status).toBe(status);
    expect(after.snapshot.state.revision).toBe(
      before.snapshot.state.revision + 1,
    );
    expect(after.commandSha256).toBe(before.commandSha256);
    expect(after.sourceProofSha256).toBe(before.sourceProofSha256);
    expect(after.sourceSha256).toBe(before.sourceSha256);
    return after;
  }
  expect(
    (await click(gpu, "Pause", "paused", "Paused")).snapshot.claim ?? null,
  ).toBeNull();
  expect(
    (await click(gpu, "Resume", "queued", "Queued")).snapshot.claim ?? null,
  ).toBeNull();
  expect(
    (await click(cpu, "Cancel", "cancelled", "Cancelled")).snapshot.claim ??
      null,
  ).toBeNull();
  const cancelled = await click(
    running,
    "Request cancel",
    "cancel-requested",
    "Cancel requested",
  );
  expect(cancelled.snapshot.claim?.claimId).toBe(
    running.snapshot.claim?.claimId,
  );
  expect(cancelled.snapshot.progress).toEqual(running.snapshot.progress);
  expect(cancelled.snapshot.completedCandidate ?? null).toBeNull();
  await page.reload();
  await nav.click();
  await expect(card(page, gpu).getByTestId("job-status")).toHaveText("Queued");
  await expect(card(page, cpu).getByTestId("job-status")).toHaveText(
    "Cancelled",
  );
  await expect(card(page, running).getByTestId("job-status")).toHaveText(
    "Cancel requested",
  );
  expect(pageErrors).toEqual([]);
  await page.screenshot({
    path: testInfo.outputPath("candidate-actual-after-controls.png"),
    fullPage: true,
  });
});

// Rendering-only projection of a full-title administrator scope. The actual
// React route is exercised, but no Windows plan, real media, or native dispatch
// exists in this browser test. All candidate mutations are explicitly blocked.
test("full-title scope presentation distinguishes fixed approval from generated qualification", async ({
  page,
}, testInfo) => {
  test.skip(enabled, "Separate catalog-only synthetic UI projection");
  const hash = "a".repeat(64),
    id = "b".repeat(32);
  const profile = "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1";
  const command = {
    sourceReview: {
      review: {
        source: {
          rootId: "source",
          relativePath: "invented-projection.mkv",
          observation: { bytes: 1000, ticks: 1, identity: "1:2:3" },
          sha256: hash,
        },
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
  };
  let expired = false;
  const now = Date.now();
  const projection = () => ({
    mode: "managed-native",
    label: "Invented presentation projection only",
    controlToken: hash,
    scope: "admin-reviewed-strict-full-title-v1",
    approvedFromUtc: new Date(now - 60 * 60 * 1000).toISOString(),
    approvedUntilUtc: new Date(
      now + (expired ? -1000 : 60 * 60 * 1000),
    ).toISOString(),
    approvedPlanSha256: hash,
    jobs: [
      {
        jobId: id,
        sourceLabel: "Invented full-title projection",
        sourceSha256: hash,
        commandSha256: hash,
        sourceProofSha256: hash,
        profile,
        command,
        snapshot: {
          state: {
            jobId: id,
            status: "queued",
            revision: 1,
            commandSha256: hash,
            approvalId: id,
            grantId: id,
            workerId: id,
            approvalSha256: hash,
            grantSha256: hash,
          },
        },
        launchAllowed: true,
        launchPending: false,
      },
    ],
  });
  let mutations = 0;
  await page.route("**/api/native-candidates**", async (route) => {
    if (route.request().method() !== "GET") {
      mutations++;
      return route.abort();
    }
    return route.fulfill({ status: 200, json: projection() });
  });
  await page.route("**/api/execution", async (route) => {
    const actual = await route.fetch();
    await route.fulfill({
      response: actual,
      json: { ...(await actual.json()), candidateQueueEnabled: true },
    });
  });
  await navigate(page);
  await page
    .getByRole("button", { name: "Candidate jobs", exact: true })
    .click();
  await expect(page.getByTestId("candidate-mode")).toContainText(
    "Approved full-title",
  );
  await expect(page.getByTestId("full-title-approval")).toContainText(
    "Within approved window",
  );
  await expect(page.getByTestId("full-title-approval")).toContainText(hash);
  const start = page.getByRole("button", {
    name: "Start approved candidate",
    exact: true,
  });
  await expect(start).toBeVisible();
  await page.screenshot({
    path: testInfo.outputPath("full-title-approval-projection.png"),
    fullPage: true,
  });
  expired = true;
  await page.getByRole("button", { name: "Refresh candidate queue" }).click();
  await expect(page.getByTestId("full-title-approval")).toContainText(
    "Not active",
  );
  await expect(start).toHaveCount(0);
  expect(mutations).toBe(0);
});

// Browser projection only. It intercepts every recovery operation locally,
// exercises exact UI request shapes and never contacts a native worker.
test("invented recovery projection separates verification, cancellation and recovered staging evidence", async ({
  page,
}, testInfo) => {
  test.skip(enabled, "Separate catalog-only invented recovery presentation");
  const hash = "a".repeat(64),
    id = "b".repeat(32);
  let planSha = "c".repeat(64);
  const profile = "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1";
  const source = {
    rootId: "source",
    relativePath: "invented-recovery.mkv",
    observation: { bytes: 1000, ticks: 1, identity: "1:2:3" },
    sha256: hash,
  };
  const command = {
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
    dtsDurationPolicy: "diagnostic-dts-hdma-matroska-default-duration-v1",
  };
  const candidate = {
    rootId: "stage",
    relativePath: "reviewed-pps-nvenc-cq24-" + id + ".mkv.partial",
    observation: { bytes: 500, ticks: 2, identity: "4:5:6" },
    sha256: "d".repeat(64),
  };
  const now = Date.now();
  let status = "queued",
    revision = 1,
    expired = true,
    reconcile = false,
    complete = false;
  const projection = () => ({
    mode: "managed-recovery",
    label: "Invented browser projection only · no native recovery",
    controlToken: hash,
    jobs: [],
    recovery: {
      jobId: id,
      command,
      commandSha256: hash,
      recoveryPlanSha256: planSha,
      reviewSha256: hash,
      approvedRecoveryEvidenceSha256: hash,
      historicalCandidate: candidate,
      reconcile,
      approvedFromUtc: new Date(now - 60000).toISOString(),
      approvedUntilUtc: new Date(
        now + (expired ? -1000 : 3600000),
      ).toISOString(),
      status,
      revision,
      claimId: status === "queued" ? null : id,
      phase: status === "queued" ? null : "recovery-completed",
      sequence: status === "queued" ? null : 12,
      lastContactUtc: status === "queued" ? null : new Date(now).toISOString(),
      completedCandidate: complete
        ? {
            ...candidate,
            relativePath: candidate.relativePath.replace(/\.partial$/, ""),
          }
        : null,
      resultSha256: complete ? hash : null,
      failureCategory: null,
      launchAllowed: status === "queued",
      cancelAllowed: status === "queued" || status === "running",
      terminalReceiptEligible: false,
      archiveEligible: false,
      executable: false,
    },
  });
  const requests: { url: string; body: unknown; token: string | undefined }[] =
    [];
  await page.route("**/api/native-candidates**", async (route) => {
    if (route.request().method() === "GET")
      return route.fulfill({ status: 200, json: projection() });
    requests.push({
      url: route.request().url(),
      body: route.request().postDataJSON(),
      token: route.request().headers()["x-qualification-control"],
    });
    // Explicitly simulate lost response: no network request, no retry.
    if (route.request().url().endsWith("/recover")) {
      status = "running";
      revision++;
      return route.abort();
    }
    if (route.request().url().endsWith("/control")) {
      status = "cancel-requested";
      revision++;
      return route.fulfill({ status: 200, json: projection() });
    }
    return route.abort();
  });
  const apiRequests: string[] = [];
  page.on("request", (request) => {
    const path = new URL(request.url()).pathname;
    if (path.startsWith("/api/")) apiRequests.push(path);
  });
  await page.route("**/api/execution", async (route) => {
    const actual = await route.fetch();
    await route.fulfill({
      response: actual,
      json: {
        ...(await actual.json()),
        workspaceMode: "recovery",
        candidateQueueEnabled: true,
        backend: "windows-worker",
        localExecution: false,
        mediaTransfer: false,
        workerConnected: false,
      },
    });
  });
  await navigate(page);
  await expect(page.getByTestId("recovery-workspace-shell")).toBeVisible();
  await expect(
    page.getByRole("navigation", { name: "Main navigation" }),
  ).toHaveCount(0);
  await expect(
    page.getByRole("button", { name: "Settings", exact: true }),
  ).toHaveCount(0);
  const card = page.getByTestId("recovery-card");
  const refresh = page.getByRole("button", { name: "Refresh candidate queue" });
  const resume = page.getByRole("button", {
    name: "Resume verification",
    exact: true,
  });
  await expect(page.getByTestId("candidate-mode")).toContainText(
    "Approved recovery",
  );
  await expect(card).toContainText("No encode FPS, percent, ETA");
  await expect(card.getByTestId("recovery-approval")).toContainText(
    "Not active",
  );
  await expect(resume).toHaveCount(0);
  expired = false;
  reconcile = true;
  await refresh.click();
  await expect(
    page.getByRole("button", {
      name: "Reconcile final candidate",
      exact: true,
    }),
  ).toBeVisible();
  reconcile = false;
  await refresh.click();
  await expect(resume).toBeVisible();
  await expect(card).toContainText(planSha);
  await expect(page.getByTestId("job-fps")).toHaveCount(0);
  await expect(
    page.getByRole("button", { name: "Start approved candidate", exact: true }),
  ).toHaveCount(0);
  await page.screenshot({
    path: testInfo.outputPath("invented-recovery-approved.png"),
    fullPage: true,
  });
  await resume.click();
  await expect(card.getByTestId("recovery-status")).toHaveText(
    "Verification active",
  );
  await expect(resume).toHaveCount(0);
  await expect(card.getByTestId("recovery-phase")).toContainText(
    "acceptance pending",
  );
  await expect(card.getByTestId("recovery-completed-evidence")).toHaveCount(0);
  await expect(
    page.getByRole("button", { name: "Pause", exact: true }),
  ).toHaveCount(0);
  expect(requests).toHaveLength(1);
  expect(requests[0].url).toContain("/" + id + "/recover");
  expect(requests[0].body).toEqual({
    expectedRevision: 1,
    commandSha256: hash,
    recoveryPlanSha256: planSha,
  });
  expect(requests[0].token).toBe(hash);
  await page
    .getByRole("button", { name: "Request cancel", exact: true })
    .click();
  await expect(card.getByTestId("recovery-status")).toHaveText(
    "Cancellation requested",
  );
  await expect(card.getByTestId("recovery-completed-evidence")).toHaveCount(0);
  expect(requests).toHaveLength(2);
  expect(requests[1].body).toEqual({ expectedRevision: 2, action: "cancel" });
  status = "review-required";
  revision++;
  await refresh.click();
  await expect(card.getByTestId("recovery-status")).toHaveText(
    "Review required",
  );
  await expect(resume).toHaveCount(0);
  // A separate invented plan and fresh page, never success from the cancelled session.
  planSha = "e".repeat(64);
  status = "recovery-completed";
  complete = true;
  revision = 20;
  await navigate(page);
  await expect(page.getByTestId("recovery-workspace-shell")).toBeVisible();
  await expect(
    page.getByRole("navigation", { name: "Main navigation" }),
  ).toHaveCount(0);
  await expect(
    page.getByRole("button", { name: "Settings", exact: true }),
  ).toHaveCount(0);
  const evidence = card.getByTestId("recovery-completed-evidence");
  await expect(evidence).toContainText("no ordinary terminal receipt");
  await expect(evidence).toContainText("Historical encoder metrics");
  await expect(evidence).toContainText(candidate.sha256);
  await expect(page.getByTestId("completed-evidence")).toHaveCount(0);
  await expect(resume).toHaveCount(0);
  await page.screenshot({
    path: testInfo.outputPath("invented-recovery-result.png"),
    fullPage: true,
  });
  expect(requests).toHaveLength(2);
  expect(
    apiRequests.every(
      (path) =>
        path === "/api/execution" ||
        path === "/api/native-candidates" ||
        path === "/api/native-candidates/" + id + "/recover" ||
        path === "/api/native-candidates/" + id + "/control",
    ),
  ).toBe(true);
});

// Pure invented browser projection of a separately approved strict catalog
// selection plan. No installed launcher, native claim, media or encode.
test("installed candidate workspace accepts only catalog-bound strict authority and exact explicit start", async ({
  page,
}) => {
  test.skip(
    enabled,
    "Separate catalog-only invented installed candidate projection",
  );
  const hash = "a".repeat(64),
    id = "b".repeat(32),
    planSha = "c".repeat(64),
    selectionSha = "d".repeat(64);
  const profile = "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1";
  const command = {
    sourceReview: {
      review: {
        source: {
          rootId: "source",
          relativePath: "invented-candidate.mkv",
          observation: { bytes: 1000, ticks: 1, identity: "1:2:3" },
          sha256: hash,
        },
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
  };
  const now = Date.now();
  let unsafeScope = true,
    missingSelection = true,
    launched = false;
  const queue = () => ({
    mode: "managed-native",
    label: "Invented strict catalog candidate projection only",
    controlToken: hash,
    scope: "admin-reviewed-strict-full-title-v1",
    approvedFromUtc: new Date(now - 60000).toISOString(),
    approvedUntilUtc: new Date(now + 3600000).toISOString(),
    approvedPlanSha256: planSha,
    catalogSelectionSha256: missingSelection ? null : selectionSha,
    installedQualificationOnly: missingSelection ? null : true,
    catalogAuthorityScope: missingSelection
      ? null
      : "generated-installed-catalog-currency-v1",
    catalogAuthoritySha256: missingSelection ? null : "e".repeat(64),
    catalogAuthorityExpiresUtc: missingSelection
      ? null
      : new Date(now + 600000).toISOString(),
    jobs: [
      {
        jobId: id,
        sourceLabel: "Invented catalog candidate",
        sourceSha256: hash,
        commandSha256: hash,
        sourceProofSha256: hash,
        profile,
        command,
        snapshot: {
          state: {
            jobId: id,
            status: launched ? "running" : "queued",
            revision: launched ? 2 : 1,
            commandSha256: hash,
            approvalId: id,
            grantId: id,
            workerId: id,
            approvalSha256: hash,
            grantSha256: hash,
          },
        },
        launchAllowed: !launched,
        launchPending: false,
      },
    ],
  });
  const requests: {
    path: string;
    method: string;
    body?: unknown;
    token?: string;
  }[] = [];
  await page.route("**/api/**", async (route) => {
    const req = route.request(),
      path = new URL(req.url()).pathname;
    requests.push({
      path,
      method: req.method(),
      ...(req.method() === "POST"
        ? {
            body: req.postDataJSON(),
            token: req.headers()["x-qualification-control"],
          }
        : {}),
    });
    if (path === "/api/execution")
      return route.fulfill({
        json: {
          workspaceMode: "candidate",
          backend: "windows-worker",
          candidateQueueEnabled: true,
          workerConnected: unsafeScope,
          localExecution: false,
          mediaTransfer: false,
        },
      });
    if (path === "/api/native-candidates" && req.method() === "GET")
      return route.fulfill({ json: queue() });
    if (
      path === "/api/native-candidates/" + id + "/start" &&
      req.method() === "POST"
    ) {
      launched = true;
      // Lost response: controller state is the only source of disposition.
      return route.abort();
    }
    return route.fulfill({
      status: 404,
      json: { error: "Invented projection refuses unrelated route" },
    });
  });
  await navigate(page);
  await expect(
    page.getByRole("heading", { name: "Workspace unavailable" }),
  ).toBeVisible();
  await expect(page.getByTestId("candidate-workspace-shell")).toHaveCount(0);
  expect(requests.every((r) => r.path === "/api/execution")).toBe(true);
  unsafeScope = false;
  await page.getByRole("button", { name: "Check again" }).click();
  const shell = page.getByTestId("candidate-workspace-shell");
  const start = page.getByRole("button", {
    name: "Start approved candidate",
    exact: true,
  });
  await expect(shell).toBeVisible();
  await expect(page.getByRole("alert")).toContainText(
    "Candidate queue unavailable",
  );
  await expect(start).toHaveCount(0);
  missingSelection = false;
  await page.getByRole("button", { name: "Refresh candidate queue" }).click();
  await expect(start).toBeVisible();
  await expect(page.getByTestId("full-title-approval")).toContainText(planSha);
  await expect(page.getByTestId("full-title-approval")).toContainText(
    selectionSha,
  );
  await expect(
    page.getByRole("navigation", { name: "Main navigation" }),
  ).toHaveCount(0);
  await expect(
    page.getByRole("button", { name: "Settings", exact: true }),
  ).toHaveCount(0);
  expect(requests.filter((r) => r.method === "POST")).toHaveLength(0);
  await start.click();
  await expect(page.getByTestId("job-status")).toHaveText("Running");
  await expect(start).toHaveCount(0);
  await expect(
    page.getByRole("button", { name: "Pause", exact: true }),
  ).toHaveCount(0);
  await expect(
    page.getByRole("button", { name: "Request cancel", exact: true }),
  ).toBeVisible();
  expect(requests.filter((r) => r.method === "POST")).toEqual([
    {
      path: "/api/native-candidates/" + id + "/start",
      method: "POST",
      body: { expectedRevision: 1, commandSha256: hash },
      token: hash,
    },
  ]);
  expect(
    requests.every((r) =>
      [
        "/api/execution",
        "/api/native-candidates",
        "/api/native-candidates/" + id + "/start",
      ].includes(r.path),
    ),
  ).toBe(true);
});

// Invented installed qualification projection of server-accepted staging
// evidence. Browser verifies export shape only; no native receipt is issued.
test("installed staging review export rechecks exact accepted historical identifiers and never mutates queue", async ({
  page,
}) => {
  test.skip(enabled, "Separate invented installed staging review projection");
  const hash = "a".repeat(64),
    id = "b".repeat(32),
    planSha = "c".repeat(64),
    selectionSha = "d".repeat(64),
    queueId = "1".repeat(32);
  const profile = "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1";
  const now = Date.now(),
    issued = new Date(now - 60000).toISOString(),
    until = new Date(now + 3600000).toISOString();
  const command = {
    sourceReview: {
      review: {
        source: {
          rootId: "source",
          relativePath: "invented-staging-review.mkv",
          observation: { bytes: 1000, ticks: 1, identity: "1:2:3" },
          sha256: hash,
        },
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
  };
  let complete = false,
    receiptSha = "e".repeat(64),
    changeOnRead = false,
    qualification = true;
  const receipt = () => ({
    version: 1,
    pairingSha256: hash,
    authorizationSha256: hash,
    sessionId: id,
    signedReceiptSha256: receiptSha,
    proposalSha256: hash,
    nativeResultSha256: hash,
    candidate: {
      rootId: "stage",
      relativePath: "reviewed-pps-nvenc-cq24-" + id + ".mkv",
      observation: { bytes: 500, ticks: 2, identity: "4:5:6" },
      sha256: "f".repeat(64),
    },
    acceptedUtc: new Date(now).toISOString(),
    archiveEligible: false,
    executable: false,
  });
  const view = () => ({
    mode: "managed-native",
    label: "Invented staging review browser projection only",
    controlToken: hash,
    scope: "admin-reviewed-strict-full-title-v1",
    approvedFromUtc: issued,
    approvedUntilUtc: until,
    approvedPlanSha256: planSha,
    catalogSelectionSha256: selectionSha,
    queueInstanceId: queueId,
    installedQualificationOnly: qualification,
    catalogAuthorityScope: qualification
      ? "generated-installed-catalog-currency-v1"
      : "installed-catalog-currency-v1",
    catalogAuthoritySha256: hash,
    catalogAuthorityExpiresUtc: until,
    jobs: [
      {
        jobId: id,
        sourceLabel: "Invented catalog candidate",
        sourceSha256: hash,
        commandSha256: hash,
        sourceProofSha256: hash,
        profile,
        command,
        snapshot: {
          state: {
            jobId: id,
            status: complete ? "candidate-completed" : "running",
            revision: complete ? 3 : 2,
            commandSha256: hash,
            approvalId: id,
            grantId: id,
            workerId: id,
            approvalSha256: hash,
            grantSha256: hash,
          },
          claim: {
            jobId: id,
            claimId: id,
            commandSha256: hash,
            claimedUtc: issued,
            expiresUtc: until,
            command,
          },
          completedCandidate: complete ? receipt() : null,
        },
        launchAllowed: false,
        launchPending: false,
      },
    ],
  });
  const calls: { path: string; method: string }[] = [];
  await page.route("**/api/**", async (route) => {
    const req = route.request(),
      path = new URL(req.url()).pathname;
    calls.push({ path, method: req.method() });
    if (req.method() !== "GET")
      return route.fulfill({
        status: 403,
        json: { error: "No mutation permitted" },
      });
    if (path === "/api/execution")
      return route.fulfill({
        json: {
          workspaceMode: "candidate",
          backend: "windows-worker",
          candidateQueueEnabled: true,
          workerConnected: false,
          localExecution: false,
          mediaTransfer: false,
        },
      });
    if (path === "/api/native-candidates") {
      if (changeOnRead) {
        changeOnRead = false;
        receiptSha = "7".repeat(64);
      }
      return route.fulfill({ json: view() });
    }
    return route.fulfill({ status: 404, json: {} });
  });
  await navigate(page);
  await expect(page.getByTestId("candidate-workspace-shell")).toBeVisible();
  const exportBox = page.getByTestId("staging-review-export");
  await expect(exportBox).toHaveCount(0);
  complete = true;
  await page.getByRole("button", { name: "Refresh candidate queue" }).click();
  await expect(exportBox).toContainText("demonstration only");
  await expect(exportBox).not.toContainText("promotion-wizard");
  const download = exportBox.getByRole("button", {
    name: "Download staging review JSON",
  });
  const expected = () =>
    JSON.stringify({
      version: 1,
      queueInstanceId: queueId,
      jobId: id,
      commandSha256: hash,
      signedReceiptSha256: receiptSha,
      approvedCandidatePlanSha256: planSha,
      catalogSelectionSha256: selectionSha,
    });
  const sha = () => createHash("sha256").update(expected()).digest("hex");
  await expect(exportBox).toContainText(sha());
  let downloads = 0;
  page.on("download", () => downloads++);
  changeOnRead = true;
  await download.click();
  await expect(page.getByRole("alert")).toContainText("Download refused");
  expect(downloads).toBe(0);
  await expect(exportBox).toContainText(sha());
  const event = page.waitForEvent("download");
  await download.click();
  const file = await event;
  expect(await readFile((await file.path())!, "utf8")).toBe(expected());
  expect(file.suggestedFilename()).toContain(sha());
  expect(downloads).toBe(1);
  // Separate ordinary authority projection, not a claimed native operation.
  qualification = false;
  await navigate(page);
  await expect(exportBox).toContainText("independent promotion review");
  await expect(exportBox).not.toContainText("demonstration only");
  await expect(exportBox).toContainText("promotion-wizard");
  await expect(
    exportBox.getByRole("link", { name: "local promotion workflow" }),
  ).toHaveAttribute(
    "href",
    "https://github.com/sola-palantir/Library/blob/main/docs/installed-promotion-wizard.md",
  );
  expect(
    calls.every(
      (c) =>
        c.method === "GET" &&
        ["/api/execution", "/api/native-candidates"].includes(c.path),
    ),
  ).toBe(true);
});
