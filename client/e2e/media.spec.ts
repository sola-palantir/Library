import { test, expect } from "@playwright/test";
import { syntheticProbe } from "../src/mediaFixture";

test("malformed scan status leaves imported media review usable", async ({
  page,
}) => {
  await page.route("**/api/review-scan/jobs", (route) =>
    route.fulfill({ json: {} }),
  );
  await page.goto("/");
  await page.getByRole("button", { name: "Media review", exact: true }).click();
  await expect(
    page.getByRole("alert").filter({ hasText: "invalid status response" }),
  ).toBeVisible();
  await page.getByRole("button", { name: "Load synthetic example" }).click();
  await expect(
    page.getByRole("heading", { name: "Technical inventory", exact: true }),
  ).toBeVisible();
});

test("media review distinguishes synthetic evidence and resolves tracks without media mutations", async ({
  page,
}) => {
  const mutations: string[] = [];
  page.on("request", (request) => {
    if (request.url().includes("/api/") && request.method() !== "GET")
      mutations.push(request.url());
  });
  await page.goto("/");
  await page.getByRole("button", { name: "Media review", exact: true }).click();
  await expect(
    page.getByRole("heading", { name: "Know your media" }),
  ).toBeVisible();
  await page.getByRole("button", { name: "Load synthetic example" }).click();
  await expect(
    page.locator("p.media-evidence").filter({
      hasText: "Synthetic demonstration — invented metadata, not a real file.",
    }),
  ).toBeVisible();
  await page
    .getByLabel("Original language override", { exact: false })
    .fill("jpn");
  await expect(
    page.getByRole("row").filter({ hasText: "Director commentary" }),
  ).toContainText("exclude");
  await expect(
    page.getByRole("row").filter({ hasText: "Audio description" }),
  ).toContainText("keep");
  await expect(
    page.getByRole("status").filter({ hasText: "Review required" }),
  ).toBeVisible();
  await page.getByLabel("Language for stream 8", { exact: true }).fill("eng");
  await page
    .getByRole("combobox", { name: "Role for stream 8", exact: true })
    .selectOption("main");
  await expect(
    page.getByText("Selection preview ready — no processing approved"),
  ).toBeVisible();
  await page
    .getByLabel("Preview HandBrake preset", { exact: true })
    .setInputFiles({
      name: "synthetic-preset.json",
      mimeType: "application/json",
      buffer: Buffer.from(
        JSON.stringify({
          PresetList: [
            {
              PresetName: "Synthetic RF22",
              FileFormat: "av_mkv",
              VideoEncoder: "x265_10bit",
              VideoQualityType: 2,
              VideoQualitySlider: 22,
              VideoPreset: "slow",
              AudioList: [{ AudioEncoder: "av_aac" }],
              AudioEncoderFallback: "av_aac",
            },
          ],
        }),
      ),
    });
  await expect(
    page.getByRole("heading", { name: "Synthetic RF22" }),
  ).toBeVisible();
  await expect(
    page.getByText(
      "Preset creates encoded audio. Library policy requires copy-only retained audio.",
    ),
  ).toBeVisible();
  expect(mutations).toEqual([]);
});

test("local probe import preserves technical metadata and rejects invalid inventories", async ({
  page,
}) => {
  const mutations: string[] = [];
  page.on("request", (request) => {
    if (request.url().includes("/api/") && request.method() !== "GET")
      mutations.push(request.url());
  });
  await page.goto("/");
  await page.getByRole("button", { name: "Media review", exact: true }).click();
  const upload = page.getByLabel("Import FFprobe JSON", { exact: true });
  await upload.setInputFiles({
    name: "invented-probe.json",
    mimeType: "application/json",
    buffer: Buffer.from(JSON.stringify(syntheticProbe)),
  });
  await expect(
    page.locator("p.media-evidence").filter({
      hasText:
        "Imported metadata: invented-probe.json. Unverified; not attached to a catalog file.",
    }),
  ).toBeVisible();
  await page.locator("summary").filter({ hasText: "Video 0:" }).click();
  await expect(
    page.getByText("Average / nominal frame rate", { exact: true }),
  ).toBeVisible();
  await expect(
    page.getByText("24000/1001 / 24000/1001 (source ratios)", { exact: true }),
  ).toBeVisible();
  await expect(
    page.getByText("smpte2084 / bt2020 / bt2020nc", { exact: true }),
  ).toBeVisible();
  await upload.setInputFiles({
    name: "invalid-probe.json",
    mimeType: "application/json",
    buffer: Buffer.from('{"streams":[]}'),
  });
  await expect(
    page
      .getByRole("alert")
      .filter({ hasText: /Probe must contain 1.256 streams\./ }),
  ).toBeVisible();
  await expect(
    page.locator("p.media-evidence").filter({
      hasText:
        "Imported metadata: invented-probe.json. Unverified; not attached to a catalog file.",
    }),
  ).toBeVisible();
  await page.setViewportSize({ width: 430, height: 932 });
  await expect(
    page.getByRole("heading", { name: "Technical inventory" }),
  ).toBeVisible();
  expect(
    await page.evaluate(
      () => document.documentElement.scrollWidth <= window.innerWidth,
    ),
  ).toBe(true);
  expect(mutations).toEqual([]);
});

test("encoding method preview keeps mixed batch decisions separate and non-executable", async ({
  page,
}) => {
  await page.goto("/");
  await page.getByRole("button", { name: "Media review", exact: true }).click();
  await expect(page.getByLabel("GPU constant quality")).toHaveValue("24");
  const source = (name: string, sideData: unknown[]) => ({
    name: name + ".json",
    mimeType: "application/json",
    buffer: Buffer.from(
      JSON.stringify({
        format: {
          format_name: "matroska,webm",
          duration: "60",
          size: "100000",
        },
        streams: [
          {
            index: 0,
            codec_type: "video",
            codec_name: "h264",
            pix_fmt: "yuv420p",
            color_range: "tv",
            color_space: "bt709",
            color_primaries: "bt709",
            color_transfer: "bt709",
            width: 1920,
            height: 1080,
            field_order: "progressive",
            side_data_list: sideData,
          },
        ],
      }),
    ),
  });
  await page.getByLabel("Import batch probe JSON").setInputFiles([
    source("hdr", [
      { side_data_type: "DOVI configuration record" },
      { side_data_type: "HDR10+" },
    ]),
    source("sdr", []),
    {
      name: "bad.json",
      mimeType: "application/json",
      buffer: Buffer.from("{}"),
    },
  ]);
  const hdr = page.getByRole("row").filter({ hasText: "hdr.json" });
  const sdr = page.getByRole("row").filter({ hasText: "sdr.json" });
  await expect(hdr).toContainText("GPU blocked");
  await expect(hdr).toContainText("detected");
  await expect(sdr).toContainText("unknown");
  await expect(sdr).toContainText("preflight required");
  await expect(
    page.getByRole("row").filter({ hasText: "bad.json" }),
  ).toContainText("Blocked");
  await page.getByLabel("GPU constant quality").selectOption("26");
  await expect(sdr).toContainText("CQ26");
  await page.getByLabel("Proposed encoding method").selectOption("cpu-archive");
  await expect(hdr).toContainText("CPU blocked");
  await expect(hdr).toContainText("RF20");
  await expect(page.getByLabel("GPU constant quality")).toBeDisabled();
});
