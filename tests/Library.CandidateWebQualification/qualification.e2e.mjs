// Isolated end-to-end regression: actual local qualification server and real
// temporary queue. No production API, catalog, media paths, or native worker.
import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { request as httpRequest } from "node:http";
import { mkdtemp, mkdir, writeFile } from "node:fs/promises";
import { createRequire } from "node:module";
import { tmpdir } from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const args = process.argv.slice(2);
assert.ok(args.length === 0 || args.length === 1 && args[0] === "--api-only",
  "Only explicit --api-only diagnostic mode is supported.");
const apiOnly = args.length === 1;
const repo = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../..");
const requireClient = createRequire(path.join(repo, "client/package.json"));
const { chromium } = requireClient("@playwright/test");
const project = path.join(repo, "tests/Library.CandidateWebQualification");
const dotnet = process.env.DOTNET_PATH || "dotnet";
const scratch = await mkdtemp(path.join(tmpdir(), "library-candidate-web-qualification-"));
const evidence = process.env.QUALIFICATION_EVIDENCE_DIR
  ? path.resolve(process.env.QUALIFICATION_EVIDENCE_DIR)
  : path.join(scratch, "browser-evidence");
const queue = path.join(scratch, "queue");
await mkdir(evidence);
await mkdir(queue);

const checks = [];
const maximumLog = 256 * 1024;
let log = "";
let server;
let browser;
let base;
const activeSignals = new Set(["SIGINT", "SIGTERM"]);
const processes = new Set();

function appendLog(chunk) {
  const value = chunk.toString("utf8");
  if (log.length + value.length > maximumLog)
    throw new Error("Qualification server log exceeded bounded capture.");
  log += value;
}
function stopServer() {
  for (const child of processes) {
    if (child.exitCode !== null) continue;
    try {
      if (process.platform !== "win32") process.kill(-child.pid, "SIGTERM");
      else child.kill("SIGTERM");
    } catch (error) {
      if (error.code !== "ESRCH") throw error;
    }
  }
}
for (const signal of activeSignals) {
  process.once(signal, () => {
    stopServer();
    process.exit(130);
  });
}
function validLoopback(value) {
  const url = new URL(value);
  assert.equal(url.protocol, "http:");
  assert.equal(url.hostname, "127.0.0.1");
  assert.match(url.port, /^\d+$/);
  assert.ok(Number(url.port) > 0 && Number(url.port) <= 65535);
  assert.equal(url.pathname, "/");
  assert.equal(url.search, "");
  assert.equal(url.hash, "");
  assert.equal(url.username, "");
  assert.equal(url.password, "");
  return url.origin;
}
async function launch() {
  // The documented local project is built ahead of time. dotnet run's
  // child process remains in its own POSIX process group for exact cleanup.
  const args = [
    "run", "--project", project, "-c", "Release", "--no-build", "--",
    "--invented-queue", queue,
  ];
  server = spawn(dotnet, args, {
    cwd: repo,
    detached: process.platform !== "win32",
    stdio: ["ignore", "pipe", "pipe"],
    env: {
      ...process.env,
      DOTNET_CLI_TELEMETRY_OPTOUT: "1",
      DOTNET_GENERATE_ASPNET_CERTIFICATE: "false",
    },
  });
  processes.add(server);
  await new Promise((resolve, reject) => {
    const timeout = setTimeout(() => reject(new Error("Qualification URL not reported within 120 seconds.")), 120_000);
    let partial = "";
    let settled = false;
    function fail(error) {
      clearTimeout(timeout);
      if (!settled) {
        settled = true;
        reject(error);
      }
    }
    server.on("error", fail);
    server.on("exit", code => fail(new Error(`Qualification server exited before URL: ${code}`)));
    server.stderr.on("data", chunk => {
      try { appendLog(chunk); } catch (error) { fail(error); }
    });
    server.stdout.on("data", chunk => {
      try {
        appendLog(chunk);
        partial += chunk.toString("utf8");
        const lines = partial.split(/\r?\n/);
        partial = lines.pop();
        for (const line of lines) {
          if (!line.startsWith("QUALIFICATION_URL=")) continue;
          assert.equal(settled, false, "Unexpected second qualification URL.");
          base = validLoopback(line.slice("QUALIFICATION_URL=".length).trim());
          settled = true;
          clearTimeout(timeout);
          resolve();
        }
      } catch (error) { fail(error); }
    });
  });
}
async function api(method, endpoint, { token, body, origin, rawBody, contentType, host } = {}) {
  assert.ok(endpoint.startsWith("/api/"));
  const headers = { accept: "application/json" };
  if (token !== undefined) headers["X-Qualification-Control"] = token;
  if (origin !== undefined) headers.origin = origin;
  if (host !== undefined) headers.host = host;
  if (body !== undefined || rawBody !== undefined) headers["content-type"] = contentType ?? "application/json";
  const wireBody = rawBody ?? (body === undefined ? undefined : JSON.stringify(body));
  // Explicitly use the low-level Node HTTP client for hostile Host testing;
  // fetch implementations may normalize Host before transmission.
  if (host !== undefined) {
    return new Promise((resolve, reject) => {
      const req = httpRequest(base + endpoint, { method, headers, timeout: 10_000 }, response => {
        let text = "";
        response.setEncoding("utf8");
        response.on("data", chunk => {
          text += chunk;
          if (text.length >= 2 * 1024 * 1024) req.destroy(new Error("Unbounded response."));
        });
        response.on("error", reject);
        response.on("end", () => resolve({ response: { status: response.statusCode }, text }));
      });
      req.on("error", reject);
      req.on("timeout", () => req.destroy(new Error("Qualification HTTP timeout.")));
      req.end(wireBody);
    });
  }
  const response = await fetch(base + endpoint, {
    method,
    headers,
    body: wireBody,
    redirect: "manual",
    signal: AbortSignal.timeout(10_000),
  });
  const text = await response.text();
  assert.ok(text.length < 2 * 1024 * 1024, "Unbounded response.");
  return { response, text };
}
async function state() {
  const { response, text } = await api("GET", "/api/state");
  assert.equal(response.status, 200, text);
  const result = JSON.parse(text);
  assert.equal(result.mode, "invented-queue");
  assert.equal(result.label, "Invented queue qualification (no real encoding)");
  assert.ok(typeof result.controlToken === "string" && result.controlToken.length >= 16);
  assert.ok(Array.isArray(result.jobs) && result.jobs.length >= 3 && result.jobs.length <= 16);
  assert.equal(new Set(result.jobs.map(job => job.jobId)).size, result.jobs.length);
  for (const job of result.jobs) {
    assert.match(job.jobId, /^[a-f0-9]{32}$/);
    assert.equal(typeof job.sourceLabel, "string");
    for (const digest of ["sourceSha256", "commandSha256", "sourceProofSha256"])
      assert.match(job[digest], /^[a-f0-9]{64}$/);
    assert.equal(job.snapshot.state.jobId, job.jobId);
    assert.equal(job.snapshot.state.commandSha256, job.commandSha256);
    assert.ok(Number.isSafeInteger(job.snapshot.state.revision) && job.snapshot.state.revision >= 0);
    // This fixture never manufactures a signed receipt/terminal candidate.
    assert.notEqual(job.snapshot.state.status, "candidate-completed");
    assert.equal(job.snapshot.completedCandidate ?? null, null);
    assert.equal(job.snapshot.quarantinedResult ?? null, null);
  }
  return result;
}
function byId(model, id) {
  const found = model.jobs.find(job => job.jobId === id);
  assert.ok(found, "Fixture job disappeared from durable queue.");
  return found;
}
async function control(job, body, token, options = {}) {
  return api("POST", `/api/jobs/${job.jobId}/control`, { token, body, origin: base, ...options });
}
async function refused(job, body, token, expectedStatus, reason, options = {}) {
  const before = byId(await state(), job.jobId).snapshot;
  const { response } = await control(job, body, token, options);
  assert.equal(response.status, expectedStatus, `${reason}: expected exact refusal`);
  assert.deepEqual(byId(await state(), job.jobId).snapshot, before, `${reason}: refused request changed queue snapshot`);
  checks.push(reason);
}
const displayStatus = {
  queued: "Queued", paused: "Paused", running: "Running",
  cancelled: "Cancelled", "cancel-requested": "Cancel requested",
};
function status(job) { return job.snapshot.state.status; }
function revision(job) { return job.snapshot.state.revision; }
function card(page, job) {
  return page.locator(`[data-testid="qualification-job"][data-job-id="${job.jobId}"]`);
}
async function waitForStatus(job, expected, timeoutMs = 12_000) {
  const deadline = Date.now() + timeoutMs;
  do {
    const next = byId(await state(), job.jobId);
    if (status(next) === expected) return next;
    await new Promise(resolve => setTimeout(resolve, 150));
  } while (Date.now() < deadline);
  throw new Error(`Durable job ${job.jobId} did not reach ${expected}.`);
}
async function waitForText(locator, expected, timeoutMs = 12_000) {
  await locator.waitFor({ state: "visible" });
  const deadline = Date.now() + timeoutMs;
  do {
    if ((await locator.textContent()).trim() === expected) return;
    await new Promise(resolve => setTimeout(resolve, 150));
  } while (Date.now() < deadline);
  throw new Error(`Expected exact visible label ${expected}, got ${await locator.textContent()}`);
}
async function applyApi(job, action, expected, token) {
  const before = byId(await state(), job.jobId);
  const { response } = await control(job, { expectedRevision: revision(before), action }, token);
  assert.equal(response.status, 200);
  const after = await waitForStatus(job, expected);
  assert.equal(revision(after), revision(before) + 1);
  assert.equal(after.commandSha256, before.commandSha256);
  assert.equal(after.sourceProofSha256, before.sourceProofSha256);
  checks.push(`actual API ${action} -> ${expected} with one durable revision`);
  return after;
}
async function clickAndObserve(page, job, action, expected) {
  const before = byId(await state(), job.jobId);
  const container = card(page, job);
  await container.waitFor({ state: "visible" });
  assert.equal(await container.count(), 1);
  assert.ok((await container.innerText()).includes(job.sourceLabel), "Job card does not show exact source label.");
  await container.getByRole("button", { name: action, exact: true }).click();
  const after = await waitForStatus(job, expected);
  await waitForText(container.getByTestId("job-status"), displayStatus[expected]);
  assert.equal(revision(after), revision(before) + 1, "UI action did not apply one durable CAS revision.");
  assert.equal(after.commandSha256, before.commandSha256);
  assert.equal(after.sourceProofSha256, before.sourceProofSha256);
  checks.push(`real browser ${action} -> ${expected} with one durable revision`);
  return after;
}

try {
  await launch();
  const baseline = await state();
  assert.equal(baseline.jobs.length, 3);
  const queuedGpu = baseline.jobs.find(job => job.sourceLabel === "Invented queued GPU" && status(job) === "queued" && /nvenc|gpu/i.test(job.profile));
  const queuedCpu = baseline.jobs.find(job => job.sourceLabel === "Invented queued CPU" && status(job) === "queued" && /rf20|cpu/i.test(job.profile));
  const running = baseline.jobs.find(job => job.sourceLabel === "Invented running CPU" && status(job) === "running");
  assert.ok(queuedGpu && queuedCpu && running, "Expected separate queued CPU/GPU cards and a running invented case.");
  assert.ok(running.snapshot.progress, "Running fixture requires truthful observed progress.");

  const pause = { expectedRevision: revision(queuedGpu), action: "pause" };
  await refused(queuedGpu, pause, undefined, 403, "missing local control token refused");
  await refused(queuedGpu, pause, "wrong-local-control-token", 403, "wrong local control token refused");
  await refused(queuedGpu, { expectedRevision: revision(queuedGpu) }, baseline.controlToken, 400, "missing control action refused");
  await refused(queuedGpu, { action: "pause" }, baseline.controlToken, 400, "missing expected revision refused");
  await refused(queuedGpu, { ...pause, action: "complete" }, baseline.controlToken, 409, "unsupported completion action refused");
  await refused(queuedGpu, { ...pause, expectedRevision: revision(queuedGpu) + 1 }, baseline.controlToken, 409, "stale CAS revision refused");
  await refused(queuedGpu, pause, baseline.controlToken, 403, "foreign origin control refused", { origin: "https://example.invalid" });
  await refused(queuedGpu, pause, baseline.controlToken, 403, "forged Host control refused", { host: "example.invalid" });
  await refused(queuedGpu, pause, baseline.controlToken, 415, "incorrect content type refused", { contentType: "text/plain" });
  await refused(queuedGpu, undefined, baseline.controlToken, 400, "malformed JSON refused", { rawBody: "{" });
  assert.equal((await api("GET", "/api/worker/dispatch")).response.status, 404, "Unexpected generic worker API.");
  assert.equal((await api("GET", "/api/catalog")).response.status, 404, "Unexpected catalog API.");
  checks.push("no generic dispatch or catalog endpoint on qualification host");

  if (apiOnly) {
    // Explicit diagnostic only, never reported as a browser qualification.
    const paused = await applyApi(queuedGpu, "pause", "paused", baseline.controlToken);
    assert.equal(paused.snapshot.claim ?? null, null);
    const resumed = await applyApi(queuedGpu, "resume", "queued", baseline.controlToken);
    assert.equal(resumed.snapshot.claim ?? null, null);
    const cancelledPending = await applyApi(queuedCpu, "cancel", "cancelled", baseline.controlToken);
    assert.equal(cancelledPending.snapshot.claim ?? null, null);
    const cancelled = await applyApi(running, "cancel", "cancel-requested", baseline.controlToken);
    assert.equal(cancelled.snapshot.claim.claimId, running.snapshot.claim.claimId);
    assert.deepEqual(cancelled.snapshot.progress, running.snapshot.progress);
    assert.equal(cancelled.snapshot.completedCandidate ?? null, null);
    checks.push("actual API-only state/identity/progress checks; browser execution explicitly not performed");
  } else {
    browser = await chromium.launch({ headless: true, executablePath: process.env.QUALIFICATION_CHROMIUM_EXECUTABLE || undefined });
    const context = await browser.newContext({ viewport: { width: 1440, height: 1000 } });
    const external = [];
    await context.route("**/*", route => {
      const url = route.request().url();
      if (new URL(url).origin === base) return route.continue();
      external.push(url);
      return route.abort();
    });
    const page = await context.newPage();
    const errors = [];
    page.on("pageerror", error => errors.push(error.message));
    const navigation = await page.goto(base, { waitUntil: "domcontentloaded" });
    assert.equal(navigation.status(), 200);
    assert.equal(new URL(page.url()).origin, base);
    assert.match(navigation.headers()["content-security-policy"], /default-src 'none'/);
    assert.equal(navigation.headers()["x-frame-options"], "DENY");
    for (const job of [queuedGpu, queuedCpu, running]) {
      const item = card(page, job);
      await item.waitFor({ state: "visible" });
      assert.ok((await item.innerText()).includes(job.sourceLabel));
    }

    assert.match(await page.locator("#mode-badge").innerText(), /invented/i);
    assert.equal(await page.getByTestId("completed-evidence").count(), 0);
    assert.equal(await page.getByTestId("quarantined-evidence").count(), 0);
    const runningCard = card(page, running);
    assert.match(await runningCard.getByTestId("job-phase").innerText(), /encoding/i);
    assert.match(await runningCard.getByTestId("job-milestones").innerText(), /4\s*\/\s*11/);
    assert.match(await runningCard.getByTestId("job-fps").innerText(), /24/);
    assert.match(await runningCard.getByTestId("job-eta").innerText(), /3/);
    checks.push("active invented progress shows exact encode phase, 4/11 milestones, 24 FPS, 3-second encode ETA");
    await page.screenshot({ path: path.join(evidence, "initial.png"), fullPage: true });
    const paused = await clickAndObserve(page, queuedGpu, "Pause", "paused");
    assert.equal(paused.snapshot.claim ?? null, null);
    const resumed = await clickAndObserve(page, queuedGpu, "Resume", "queued");
    assert.equal(resumed.snapshot.claim ?? null, null);
    const cancelledPending = await clickAndObserve(page, queuedCpu, "Cancel", "cancelled");
    assert.equal(cancelledPending.snapshot.claim ?? null, null);
    const cancelled = await clickAndObserve(page, running, "Request cancel", "cancel-requested");
    assert.equal(cancelled.snapshot.completedCandidate ?? null, null);
    assert.equal(cancelled.snapshot.quarantinedResult ?? null, null);
    assert.equal(cancelled.snapshot.claim.claimId, running.snapshot.claim.claimId);
    assert.deepEqual(cancelled.snapshot.progress, running.snapshot.progress, "Cancelling active job forged or rewrote progress.");

    // After a browser refresh the actual durable statuses, not optimistic
    // aliases or fabricated terminal success, are still authoritative.
    await page.reload({ waitUntil: "domcontentloaded" });
    const latest = await state();
    assert.equal(status(byId(latest, queuedGpu.jobId)), "queued");
    assert.equal(status(byId(latest, queuedCpu.jobId)), "cancelled");
    assert.equal(status(byId(latest, running.jobId)), "cancel-requested");
    for (const [job, expected] of [[queuedGpu, "Queued"], [queuedCpu, "Cancelled"], [running, "Cancel requested"]])
      await waitForText(card(page, job).getByTestId("job-status"), expected);
    await page.screenshot({ path: path.join(evidence, "after-controls-reload.png"), fullPage: true });
    assert.deepEqual(errors, [], "Uncaught browser script error.");
    assert.deepEqual(external, [], "Qualification UI attempted a network request outside loopback.");
    checks.push("browser reload preserves actual durable queued/cancelled/cancel-requested state; no external network or script errors");
  }
  await writeFile(path.join(evidence, "summary.json"), JSON.stringify({ passed: true, browserTested: !apiOnly, checks }, null, 2));
  console.log(`PASS isolated candidate ${apiOnly ? "API-only diagnostic (browser not tested)" : "web qualification"} (${checks.length} checks). Evidence: ${evidence}`);
} catch (error) {
  await writeFile(path.join(evidence, "summary.json"), JSON.stringify({ passed: false, browserTested: !apiOnly, checks, error: String(error) }, null, 2));
  console.error(`FAIL isolated qualification. Evidence: ${evidence}`);
  throw error;
} finally {
  if (browser) await browser.close();
  stopServer();
  // Retain only invented scratch and browser diagnostic evidence. The test
  // never writes source media or a production queue and never retries failures.
  await writeFile(path.join(evidence, "server.log"), log);
}
