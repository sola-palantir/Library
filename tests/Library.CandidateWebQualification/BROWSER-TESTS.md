# Isolated candidate web browser/API qualification

This test starts only the qualification project on an ephemeral IPv4 loopback
port. It creates its own empty generated scratch folder and real isolated SQLite
queue. No user files, live Library/API process, production state, worker
credentials, Plex or media execution are used. Chromium runs headless with an
empty browser context and rejects all requests outside the qualification origin.

From the repository root with the pinned .NET SDK and Node 24:

```sh
dotnet build tests/Library.CandidateWebQualification -c Release
npm --prefix client ci
(cd client && npx playwright install chromium)
node tests/Library.CandidateWebQualification/qualification.e2e.mjs
```

On a Linux CI runner, install Chromium system dependencies with
`npx playwright install --with-deps chromium` from `client/`. The test consumes
the existing locked Playwright dependency rather than touching the production
client bundle. With an alternative explicitly installed SDK,
`DOTNET_PATH=/absolute/path/to/dotnet` selects that executable. For a local
smoke test only, `QUALIFICATION_CHROMIUM_EXECUTABLE=/absolute/path/to/chromium`
can select a separately installed local Chromium; CI uses the locked
Playwright browser version. The optional
`QUALIFICATION_EVIDENCE_DIR` must name a new directory whose parent exists;
otherwise screenshots, server log and summary are retained under the generated
scratch directory.

Assertions cover exact loopback origin, local control-token enforcement,
unsupported/missing/malformed commands, wrong content type and stale revisions,
forged Host/Origin, absence of generic dispatch/catalog routes, exact invented
progress observations, durable Pause/Resume/Cancel and active Request cancel
controls, restart-free browser reload of persisted state, unmodified claim/proof
identities, and no fabricated terminal candidate or archive eligibility. Active
cancellation remains `cancel-requested` and never becomes completion. A failing
run retains only its generated SQLite/screenshot diagnostics and stops its own
server. The native-evidence view requires separate exact generated Windows
qualification evidence; this regression does not manufacture or import a signed
receipt or native result.


When no supported browser executable is available, an explicit API-only
diagnostic is available via `node tests/Library.CandidateWebQualification/qualification.e2e.mjs --api-only`.
It exercises actual server guards and durable controls but sets
`browserTested: false` and does **not** substitute for the full browser test
required in CI.
