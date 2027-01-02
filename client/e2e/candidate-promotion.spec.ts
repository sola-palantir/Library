import { test, expect } from "@playwright/test";

// Invented server-provisioned promotion states. All mutations intercepted;
// no signed receipt, filesystem operations, catalog import, or native dispatch.
test("promotion review accepts only exact provisioned plan and explicit approval; registered output is separate", async ({
  page,
}) => {
  const id = "1".repeat(32),
    hash = "a".repeat(64);
  const row = {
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
  const now = Date.now();
  let absent = true,
    wrongSource = false,
    status = "review",
    revision = 0,
    sha = hash,
    changeBeforeApprove = false,
    unexpectedOutput = false;
  const projection = () => ({
    promotionId: id,
    sourceCopyId: wrongSource ? 99 : 4,
    sourceAssetId: 3,
    planSha256: sha,
    selectionSha256: hash,
    candidateReceiptSha256: hash,
    revision,
    status,
    sourceName: "invented.mkv",
    staged: {
      relativePath: "reviewed-pps-rf20-" + id + ".mkv",
      bytes: 1000,
      sha256: hash,
    },
    destination: {
      rootId: "approved-library",
      relativePath: "library-candidate-" + id + ".mkv",
      role: "library",
    },
    issuedUtc: new Date(now - 60000).toISOString(),
    expiresUtc: new Date(now + 3600000).toISOString(),
    preserveOriginal: true,
    preserveStaged: true,
    archiveEligible: false,
    executable: false,
    approvalAllowed: status === "review",
    outputAssetId: status === "completed" || unexpectedOutput ? 8 : null,
    outputCopyId: status === "completed" || unexpectedOutput ? 9 : null,
  });
  const mutations: { path: string; body: unknown }[] = [];
  await page.route("**/api/**", async (route) => {
    const path = new URL(route.request().url()).pathname;
    if (route.request().method() !== "GET") {
      mutations.push({ path, body: route.request().postDataJSON() });
      if (path !== "/api/media/candidate-promotion/4/approve")
        return route.fulfill({
          status: 403,
          json: { error: "No mutation allowed" },
        });
      status = "approved";
      revision = 1;
      // Lost response; UI must observe durable disposition, never retry.
      return route.abort();
    }
    let result: unknown = {};
    if (path === "/api/execution")
      result = {
        workspaceMode: "catalog",
        backend: "windows-worker",
        candidateQueueEnabled: false,
      };
    else if (path === "/api/catalog") result = { items: [row], total: 1 };
    else if (path === "/api/settings") result = { roots: [], preferences: {} };
    else if (
      ["/api/jobs", "/api/discs", "/api/review-scan/jobs"].includes(path)
    )
      result = [];
    else if (path === "/api/summary")
      result = {
        titles: 1,
        copies: 1,
        sourceCopies: 1,
        discs: 0,
        libraryBytes: 0,
        activeJobs: 0,
      };
    else if (path === "/api/review-scan")
      result = {
        enabled: false,
        connected: false,
        folder: null,
        expiresUtc: null,
        maxFiles: 8,
      };
    else if (path === "/api/media/candidate-promotion/4") {
      if (absent) return route.fulfill({ status: 404, json: {} });
      if (changeBeforeApprove) {
        changeBeforeApprove = false;
        sha = "b".repeat(64);
      }
      result = projection();
    }
    return route.fulfill({ json: result });
  });
  await page.goto("/");
  await page.getByRole("button", { name: "Media review", exact: true }).click();
  const select = page.getByLabel("Catalog file (current page)");
  const card = page.getByTestId("candidate-promotion-review");
  const choose = async () => {
    const read = page.waitForResponse(
      (r) => new URL(r.url()).pathname === "/api/media/candidate-promotion/4",
    );
    await select.selectOption("4");
    await read;
  };
  await choose();
  await expect(card).toHaveCount(0);
  await select.selectOption("");
  absent = false;
  wrongSource = true;
  await choose();
  await expect(card).toHaveCount(0);
  await select.selectOption("");
  wrongSource = false;
  await choose();
  await expect(card).toBeVisible();
  await expect(card).toContainText(
    "approved-library / library-candidate-" + id + ".mkv",
  );
  await expect(card).toContainText(hash);
  const approve = card.getByRole("button", {
    name: "Approve this exact promotion plan",
  });
  await expect(approve).toBeVisible();
  expect(mutations).toHaveLength(0);
  changeBeforeApprove = true;
  await approve.click();
  await expect(card.getByRole("alert")).toContainText("no approval was sent");
  expect(mutations).toHaveLength(0);
  await expect(card).toContainText(sha);
  await approve.click();
  await expect(card.getByTestId("promotion-status")).toContainText("Approved");
  await expect(card.getByTestId("promotion-pending")).toContainText(
    "catalog registration is not confirmed",
  );
  await expect(card.getByTestId("promotion-pending")).toContainText(
    "foreground local Manager promotion wizard",
  );
  await expect(card.getByTestId("promotion-completed")).toHaveCount(0);
  expect(mutations).toEqual([
    {
      path: "/api/media/candidate-promotion/4/approve",
      body: { planSha256: sha, expectedRevision: 0 },
    },
  ]);
  await expect(approve).toHaveCount(0);
  unexpectedOutput = true;
  await card.getByRole("button", { name: "Refresh promotion status" }).click();
  await expect(card.getByRole("alert")).toContainText("unavailable");
  await expect(card.getByTestId("promotion-completed")).toHaveCount(0);
  unexpectedOutput = false;
  status = "completed";
  revision = 2;
  await card.getByRole("button", { name: "Refresh promotion status" }).click();
  const completed = card.getByTestId("promotion-completed");
  await expect(completed).toContainText("New library copy registered");
  await expect(completed).toContainText("Output asset ID");
  await expect(completed).toContainText("Output copy ID");
  await expect(completed).toContainText("8");
  await expect(completed).toContainText("9");
  expect(mutations).toHaveLength(1);
});
