import { test, expect } from "@playwright/test";
import { createHash } from "node:crypto";
import { readFile } from "node:fs/promises";

// Invented projection of exact catalog/native observation. No real media,
// controller, worker, proof or dispatch is supplied by this browser test.
test("native catalog selection handoff binds exact source, tracks, profile and canonical download without launch", async ({
  page,
}) => {
  const scanId = "1".repeat(32);
  const row = {
    title: {
      id: 1,
      name: "Invented source",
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
  const evidence = {
    origin: "native-read-only-scan",
    copyId: 4,
    assetId: 3,
    scanId,
    observation: {
      bytes: 2000,
      ticks: "639344448000000001",
      identity: "1:2:3",
    },
    candidateSelectionAvailable: true,
    cached: true,
    contentVerified: false,
    executable: false,
    observedUtc: "2027-01-01T00:00:00Z",
    toolVersion: "Invented probe",
  };
  const probe = {
    format: { format_name: "matroska", duration: "10", size: "2000" },
    chapters: [],
    streams: [
      {
        index: 0,
        codec_type: "video",
        codec_name: "h264",
        width: 1920,
        height: 1080,
        pix_fmt: "yuv420p",
      },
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
  };
  const requests: { path: string; body: any }[] = [];
  let blocked = false,
    stale = false,
    verifyStale = false,
    verifyChanged = false,
    canonical = "",
    digest = "";
  await page.route("**/api/**", async (route) => {
    const path = new URL(route.request().url()).pathname;
    if (route.request().method() !== "GET") {
      requests.push({ path, body: route.request().postDataJSON() });
      if (path === "/api/media/candidate-selection/verify") {
        const body = route.request().postDataJSON();
        if (verifyStale)
          return route.fulfill({
            status: 409,
            json: { error: "Catalog source selection changed" },
          });
        if (body.selectionJson !== canonical || body.selectionSha256 !== digest)
          return route.fulfill({
            status: 409,
            json: { error: "Exact selection mismatch" },
          });
        const selection = JSON.parse(canonical);
        if (verifyChanged) {
          selection.nativeRootMappingIdentity = "c".repeat(64);
          const changed = JSON.stringify(selection);
          return route.fulfill({
            json: {
              selection,
              selectionJson: changed,
              selectionSha256: createHash("sha256")
                .update(changed)
                .digest("hex"),
            },
          });
        }
        return route.fulfill({
          json: {
            selection,
            selectionJson: canonical,
            selectionSha256: digest,
          },
        });
      }
      if (path !== "/api/media/candidate-selection")
        return route.fulfill({
          status: 403,
          json: { error: "Only synthetic selection request allowed" },
        });
      const request = route.request().postDataJSON();
      const selection = {
        version: 1,
        copyId: request.copyId,
        assetId: request.assetId,
        titleId: 1,
        editionId: 2,
        titleRevision: stale ? 4 : 3,
        copyRootId: row.copy.rootId,
        relativePath: row.copy.relativePath,
        copyRole: "source",
        copyState: "observed",
        observation: evidence.observation,
        copySha256: null,
        assetSha256: null,
        scanId,
        nativeRootMappingIdentity: "b".repeat(64),
        profile: request.profile,
        originalLanguages: request.originalLanguages,
        tracks: request.tracks,
        confirmSourceComplete: request.confirmSourceComplete,
        eligibility: blocked ? "blocked" : "whole-title-proof-required",
        blockers: blocked ? ["HDR proof not qualified"] : [],
        executable: false,
        archiveEligible: false,
      };
      canonical = JSON.stringify(selection);
      digest = createHash("sha256").update(canonical).digest("hex");
      return route.fulfill({
        json: { selection, selectionJson: canonical, selectionSha256: digest },
      });
    }
    let result: unknown = {};
    if (path === "/api/execution")
      result = {
        workspaceMode: "catalog",
        backend: "windows-worker",
        candidateQueueEnabled: false,
      };
    else if (path === "/api/catalog")
      result = {
        items: [
          row,
          {
            ...row,
            copy: {
              ...row.copy,
              id: 5,
              role: "library",
              relativePath: "library-copy.mkv",
            },
          },
        ],
        total: 2,
      };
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
        enabled: true,
        connected: true,
        folder: null,
        expiresUtc: null,
        maxFiles: 8,
      };
    else if (path === "/api/review-scan/copies/4") result = { probe, evidence };
    else if (path === "/api/review-scan/copies/5")
      result = { probe, evidence: { ...evidence, copyId: 5 } };
    return route.fulfill({ json: result });
  });
  await page.goto("/");
  await page.getByRole("button", { name: "Media review", exact: true }).click();
  const card = page.getByTestId("candidate-selection-review");
  await page.getByRole("button", { name: "Load synthetic example" }).click();
  await expect(card).toHaveCount(0);
  await page.getByLabel("Catalog file (current page)").selectOption("4");
  await page
    .getByRole("button", { name: "Inspect read-only", exact: true })
    .click();
  await expect(card).toBeVisible();
  const prepare = card.getByRole("button", {
    name: "Prepare full-title selection",
  });
  const complete = card.getByRole("checkbox");
  const download = card.getByRole("button", {
    name: "Download exact selection JSON",
  });
  await expect(prepare).toBeDisabled();
  await page
    .getByLabel("Original language override", { exact: false })
    .fill("jpn");
  await complete.check();
  await expect(prepare).toBeEnabled();
  await prepare.click();
  const result = card.getByTestId("candidate-selection-result");
  await expect(result).toContainText("Whole-title proof required");
  await expect(result).toContainText(digest);
  await expect(result).toContainText("639344448000000001");
  expect(requests).toHaveLength(1);
  expect(requests[0]).toEqual({
    path: "/api/media/candidate-selection",
    body: {
      copyId: 4,
      assetId: 3,
      profile: "protected-reviewed-pps-v2-1080-nvenc-p7-hq-cq24-v1",
      originalLanguages: ["jpn"],
      tracks: [
        { index: 1, language: "jpn", role: "main" },
        { index: 2, language: "eng", role: "subtitle" },
      ],
      confirmSourceComplete: true,
      expectedScanId: scanId,
    },
  });
  let downloads = 0;
  page.on("download", () => downloads++);
  const fileEvent = page.waitForEvent("download");
  await download.click();
  const file = await fileEvent;
  expect(await readFile((await file.path())!, "utf8")).toBe(canonical);
  expect(file.suggestedFilename()).toContain(digest);
  expect(requests[1]).toEqual({
    path: "/api/media/candidate-selection/verify",
    body: { selectionJson: canonical, selectionSha256: digest },
  });
  verifyStale = true;
  await download.click();
  await expect(card.getByRole("alert")).toContainText(
    "Selection export refused",
  );
  await expect(result).toHaveCount(0);
  await expect(complete).not.toBeChecked();
  expect(downloads).toBe(1);
  verifyStale = false;
  await complete.check();
  await prepare.click();
  await expect(result).toContainText("Whole-title proof required");
  verifyChanged = true;
  await download.click();
  await expect(card.getByRole("alert")).toContainText(
    "Selection export refused",
  );
  await expect(result).toHaveCount(0);
  expect(downloads).toBe(1);
  verifyChanged = false;

  await card
    .getByLabel("Full-title profile")
    .selectOption("protected-reviewed-pps-v2-1080-rf20-slow-v1");
  await expect(result).toHaveCount(0);
  await expect(complete).not.toBeChecked();
  blocked = true;
  await complete.check();
  await prepare.click();
  await expect(result).toContainText("Selection blocked");
  await expect(result).toContainText("HDR proof not qualified");
  await expect(download).toHaveCount(0);
  blocked = false;
  stale = true;
  await prepare.click();
  await expect(card.getByRole("alert")).toContainText(
    "stale, malformed or inconsistent",
  );
  await expect(result).toHaveCount(0);
  stale = false;
  await prepare.click();
  await expect(result).toContainText("Whole-title proof required");
  await page.getByLabel("Language for stream 2", { exact: true }).fill("fra");
  await expect(result).toHaveCount(0);
  await expect(complete).not.toBeChecked();
  await page.getByLabel("Catalog file (current page)").selectOption("");
  await expect(card).toHaveCount(0);
  await page.getByLabel("Catalog file (current page)").selectOption("5");
  await page
    .getByRole("button", { name: "Inspect read-only", exact: true })
    .click();
  await expect(
    page.getByRole("heading", { name: "Technical inventory", exact: true }),
  ).toBeVisible();
  await expect(card).toHaveCount(0);
  expect(
    requests.every((r) =>
      [
        "/api/media/candidate-selection",
        "/api/media/candidate-selection/verify",
      ].includes(r.path),
    ),
  ).toBe(true);
});
