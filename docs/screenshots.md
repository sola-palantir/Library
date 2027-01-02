# Screenshot provenance and refresh checklist

Only screenshots of the actual running Library UI belong in this documentation. Never capture an installed user's real media, desktop profile, production catalog, paths, credentials, source digests or device information. Do not use AI-generated UI or paint over controls to manufacture a screenshot. Use an isolated generated fixture and label its scope clearly.

## Capture targets

| File | UI state | Evidence scope |
| --- | --- | --- |
| `library-catalog.png` | Library table and selected inspector, invented titles | Actual fixture API/React |
| `media-review.png` | Media review, synthetic technical inventory/track review | Actual React built-in synthetic example |
| `candidate-jobs.png` | Candidate jobs with invented queue and controls | Explicit invented queue, no native encoder |
| `candidate-recovery.png` | Recovery card, exact synthetic approval/refusal or labeled invented browser projection | UI presentation only; not a native success claim |
| `disc-planning.png` | Discs preservation workspace with invented whole-file plan and hardware-pending label | Actual fixture packing; no physical burn |

## Reproduce safely

1. Use a clean isolated checkout at the selected reviewed commit on Linux and the [development prerequisites](development.md#linux-fixture-workspace-and-automated-tests). Build the API and production React client. Keep this checkout and all generated catalogs/output separate from installed Library.
2. Generate invented payloads with `scripts/synthetic-fixtures.py`. Start only the test-owned API on localhost using its fresh configuration. Use the built UI or the documented Vite fixture route and verify localhost health. The payloads contain tiny synthetic text, not playable media. Never point these operations at a live catalog.
3. Capture Library after scan and selected inspector; Media review after **Load synthetic example**; Discs from the test's independently verified invented copies and explicit preview. Existing `client/e2e/workflows.spec.ts`, `media.spec.ts` and `preservation.spec.ts` exercise these exact controls.
4. Stop the test-owned fixture. For Candidate jobs use the dedicated `scripts/qualify-candidate-product.sh` fixture and `client/e2e/candidate-product.spec.ts`. These intentionally enable only an invented queue with no native encoding. The recovery browser test intercepts every recovery action and projects explicitly invented approval/status; it is acceptable to illustrate UI presentation only with that caveat. Real native positive/reconcile screenshots require a separately approved manifest and exact lineage; never fabricate or publish such evidence.
5. Use Chromium/Playwright at approximately 1440×1100. Capture the actual main content, excluding the sidebar's workspace name; use locator screenshot or viewport clipping, not an edited re-creation. Keep the fixture's status/disclaimer/qualification label visible. Inspect every exported PNG visually at full resolution, including its edges, title, evidence labels and paths. Avoid real IDs and private paths even in collapsed/expanded sections. Synthetic keys/IDs are not operational credentials; prefer cropped UI that omits unnecessary identifiers.
6. Note the commit and evidence scope in the README caption. Commit only reviewed PNGs and documentation. Do not publish generated logs, databases, fixture media, network tokens or raw native evidence. Stop only the test-owned processes; retain any failure evidence locally.

Older screenshots already tracked in this directory are historical UI reference. Do not present them as a current release or native qualification. Inspect for personal labels before reusing them.
