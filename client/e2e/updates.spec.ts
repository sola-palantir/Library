import { expect, test } from "@playwright/test";

const version = "0.3.0-preview.10";
const digest = "a".repeat(64);

test("release discovery exposes exact reviewed handoff, never calls an install API", async ({
  page,
}) => {
  const updatesRequests: string[] = [];
  await page.route("**/api/updates?*", async (route) => {
    updatesRequests.push(route.request().method());
    const channel = new URL(route.request().url()).searchParams.get("channel");
    await route.fulfill({
      json: {
        currentVersion: "0.2.0-preview.1",
        channel,
        available: {
          version: channel === "preview" ? version : "0.3.0",
          tag: "v" + version,
          notes: "Release changes <script>alert('not executable')</script>",
          publishedAt: "2026-12-30T18:00:00Z",
          immutable: true,
          archive: { name: "library.zip", size: 8192, sha256: digest },
          checksum: { name: "library.zip.sha256", size: 100, sha256: digest },
          manifestChecksum: {
            name: "library.manifest.sha256",
            size: 100,
            sha256: digest,
          },
          canInstall: channel === "preview",
          blockReason:
            channel === "stable"
              ? "Only preview bundles are currently qualified for installation."
              : null,
          url:
            "https://github.com/sola-palantir/Library/releases/tag/v" + version,
        },
        message: null,
      },
    });
  });
  await page.goto("/");
  await page.getByRole("button", { name: "Settings", exact: true }).click();
  const panel = page.getByRole("region", { name: "Software updates" });
  await expect(panel.getByText(version + " available")).toBeVisible();
  await expect(
    panel.getByText("0.2.0-preview.1", { exact: true }),
  ).toBeVisible();
  await expect(panel.locator("script")).toHaveCount(0);
  await expect(
    panel.getByRole("button", { name: "Copy approved update command" }),
  ).toHaveCount(0);
  await panel
    .getByRole("checkbox", { name: /I have reviewed this release/ })
    .check();
  await expect(panel.locator(".update-command")).toHaveText(
    `& $manager update-from-github $install preview ${version} ${digest}`,
  );
  await panel
    .getByRole("combobox", { name: "Update channel" })
    .selectOption("stable");
  await expect(
    panel.getByText("0.3.0 available", { exact: true }),
  ).toBeVisible();
  await expect(panel.getByText(/Only preview bundles/)).toBeVisible();
  await expect(
    panel.getByRole("checkbox", { name: /I have reviewed/ }),
  ).toHaveCount(0);
  expect(updatesRequests.every((method) => method === "GET")).toBe(true);
});
