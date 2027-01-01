import {
  test,
  expect,
  type APIRequestContext,
  type Page,
} from "@playwright/test";

// Actual product routes: no route.fulfill, synthetic client state, native
// dispatch, real media, or production catalog. The fixture is only started by
// the dedicated qualification launcher in a new per-run scratch catalog.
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
