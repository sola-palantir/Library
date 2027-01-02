# Disposable managed native candidate qualification (invented-only)

This artifact is **not** a production release or installer. It contains the actual
React app and API plus private self-contained Manager, Companion and inventoried
native preparation console. No FFmpeg binaries, customer media or catalog are
included. Package build never launches Windows or processes media.

## Verify and prepare

Use an explicitly approved disposable package and check its ZIP SHA-256 against
the independently delivered `.sha256`. Extract to a new local NTFS directory.
Inspect the `manifest.json` commit/tree, then verify **every** listed file's
SHA-256 and byte count before launching any executable. Refuse missing, extra,
modified, or reparse-point files; do not install or use a current Library folder.

From Windows PowerShell, after verification, set `$package` to the canonical
extracted directory and `$tools` to the separately approved pinned native tools
root. Use a dedicated new scratch sibling with at least 51 GiB free; neither it
nor the tools root may overlap the package. Generate only the invented test
fixture:

```powershell
$parent = Join-Path $env:USERPROFILE ('library-candidate-managed-qualification-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $parent -ErrorAction Stop | Out-Null
& "$package\prep\NativeReceiptQualification.exe" --prepare-managed-app $parent $tools "$package\manager\Library.Manager.exe" "$package\companion\Library.Companion.exe" CPU
if ($LASTEXITCODE -ne 0) { throw 'Invented-only preparation refused' }
```

Use `GPU` only for the separately approved CQ24 qualification. The preparer
creates a 48-frame invented dynamic-PPS AVC source with silent PCM/SRT, verifies
its whole-title source proof, writes a canonical `managed-candidate-plan.json`
with exact pinned invocation/command/executable and generated evidence.json digests, and prints its raw
SHA-256. It does **not** approve a plan, create any candidate queue, launch a
worker, encode or publish. Review and independently approve that exact plan
hash before launching the application. Do not substitute paths or an existing
fixture if preparation fails. The app and Manager independently check the bound generated proof, and Companion checks the typed whole-title proof and recomputes the generated source evidence before starting native work. The generated result must match the fixed fixture shape before any signed completion receipt. A locally fabricated or mismatched evidence report is not sufficient for native execution.

## Run the independently approved exact plan

`qualify-managed-app.ps1` requires the exact approved plan SHA-256 as a mandatory
argument; it does not implicitly approve its own preparation output. It verifies
package files and plan identity, starts only the disposable API, sends actual
strict-refusal and revision-bound start requests, waits for native candidate-only
terminal evidence and checks original source and staged output bytes. It refuses
duplicate launches and checks that the exact packaged Manager and Companion
children were actually observed by exact package path/PID and exited with the expected reported Manager exit code before stopping the disposable API host. Any unresolved
worker/process state is retained for review, never retried automatically.
Evidence directory must be new and outside both package and fixture:

```powershell
$approved = '<independently approved exact SHA256>'
$evidence = Join-Path $env:USERPROFILE ('library-managed-qualification-evidence-' + [Guid]::NewGuid().ToString('N'))
& "$package\qualify-managed-app.ps1" -Package $package -Parent $parent -ApprovedPlanSha256 $approved -EvidenceDirectory $evidence -Port 5097
```

For an independent cancellation qualification, first generate and review a
**different, fresh** prepared parent. Use the exact new approved digest and
another new evidence directory, add `-Disposition cancel` to the same runner
command, and preferably choose CPU for time to observe actual progress. The
runner waits for first real native progress, submits revision-bound cancellation,
requires `review-required` with `cancelled-unconfirmed`, checks no terminal
receipt and every original source file, then separately queries the read-only
durable queue to confirm the active slot and permanent source reservations are
retained. If the encode finishes first it fails the cancellation test rather
than pretending cancellation happened. The successful complete mode similarly
checks exactly one terminal receipt and released active slot in read-only SQLite. Both modes independently cross-check the external witness marker, generation, state digest and lock instance against the durable SQLite marker. A passing JSON is written only after those read-only checks and host exit; this marker cross-check is not a replacement for the product’s full receipt/witness ledger validation.

For receipt-phase cancellation qualification, use another fresh generated and
independently reviewed CPU fixture and `-Disposition cancel-reproof`. It waits
for actual authenticated durable receipt reproof after native candidate-ready,
then requests exact revision-bound cancellation. It fails if completion races
the intent, retains the last reproof phase and unresolved slot, refuses any
terminal receipt, and verifies source hashes/clean cooperative nonzero exit.
Complete runs require the final observed receipt hash phase bound to the signed
session and durable last contact before passing. No fixture deadline or grant
extension is selected by either mode.

If the actual app fails, the runner writes `managed-qualification-failure.json`
with the first failed phase, last observed durable revision/native phase, bounded
128-entry HTTP tail (route class, method, numeric status, fixed classification),
and disposable-host startup/exit classification. The first failure remains
recorded even if best-effort cleanup later sees another state. Raw API bodies,
tokens, headers, URLs, private paths, arbitrary error strings and console output
are not written into diagnostic evidence. An unexpected state read or mutation
failure still fails qualification; diagnostic recording does not retry or
reinterpret failed execution as success.

For separate actual-browser qualification, do **not** run that API-driven start
script first: the one exact launch cannot be reused. Use a newly generated and
independently approved plan. From the verified package API directory, launch
only the actual loopback app with explicitly scoped environment variables (use
an isolated child PowerShell, no ambient `LIBRARY_CONFIG` or live settings):

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'CandidateQualification'
$env:Library__CandidateQueueFixture = 'true'
$env:Library__ExecutionBackend = 'windows-worker'
$env:Library__DataPath = Join-Path $parent 'catalog'
$env:Library__CandidateManagedPlanPath = Join-Path $parent 'managed-candidate-plan.json'
$env:Library__CandidateManagedPlanSha256 = $approved
$env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path $evidence 'private-bundle-cache'
Set-Location -LiteralPath "$package\api"
& .\Library.Api.exe --urls http://127.0.0.1:5097
```

Open `http://127.0.0.1:5097` and select **Candidate jobs**, confirm the exact
approved generated job, then **Start approved candidate**. The API owns the
Manager relay; never launch Manager or Companion directly. Observe actual native
progress and candidate-only completion, with archive/executable flags false.
Stop the isolated host from its own console after its children have exited.
The app package contains `api/wwwroot` with the actual production-built React
assets. No Docker, Plex, production mounts, installation, auto-update or system
runtime changes are part of this qualification. Manager/Companion are separately
pinned single-file self-contained bundles; their private native extraction stays
in the explicitly assigned generated evidence directory.

## Reproducible packaging (Linux cloud/CI)

The package workflow is packaging-only. Run from a committed source checkout
with pinned .NET SDK 10.0.401 and Node 24:

```bash
python3 tests/Library.ManagedCandidateQualification/package.py \
  --expected-commit "$(git rev-parse HEAD)" \
  --expected-tree "$(git rev-parse 'HEAD^{tree}')" \
  --output /tmp/managed-candidate-qualification-package
```

The script builds from a disposable `git archive` of exactly that commit; no
untracked sources or local binaries enter the package. It checks self-contained
private runtime dependencies, verifies every ZIP payload byte against the
manifest, and refuses to overwrite a prior artifact. No native run is implied.


## Qualify the separate full-title scope using generated input only

With the same verified exact package and pinned native tool root, create two
fresh, empty physically disjoint NTFS parents:
library-candidate-full-title-<32 lowercase hex UUID> and
library-candidate-full-title-synthetic-source-<32 lowercase hex UUID>.

```powershell
.\prep\NativeReceiptQualification.exe --prepare-managed-full-title `
  '<fresh full-title parent>' '<fresh synthetic source parent>' '<pinned tools>' `
  '<verified package>\manager\Library.Manager.exe' `
  '<verified package>\companion\Library.Companion.exe' GPU
```

The prep console generates only invented input, establishes the exact
48-frame native strict proof, invokes the actual Companion local preparation
entry, and prints the exact reviewed plan SHA. No queue or encode until
separately starting the approved plan. Use the existing runner with that SHA,
new explicit -FullTitleSynthetic switch, fresh evidence directory and unused
port. It refuses inputs outside the separately generated scratch and strict
invented proof shape. CPU and GPU require distinct fresh preparations.
Cancellation dispositions are unchanged; no actual user media, install,
production deployment, overwrite or archive is involved.

## Managed recovery scope and genuine native refusal qualification

The package now also contains the separate staging-only Candidate Jobs recovery
mode. See `docs/native-candidate-managed-app.md` (same exact repository commit)
for the local administrator `candidate-prepare-recovery` command and explicit
fresh/reconcile authority. No automatic admission or production installation.
Existing strict/generated dispatch is unchanged.

For a bounded actual native refusal check, independently verify this exact
package's outer ZIP checksum and manifest as above, then create a fresh empty
local NTFS scratch directory named `library-managed-recovery-refusal-<UUID>`:

```powershell
$test = Join-Path $env:USERPROFILE ('library-managed-recovery-refusal-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $test -ErrorAction Stop | Out-Null
& "$package\qualify-managed-recovery-refusal.ps1" -Package $package `
  -TestParent $test -ApprovedManifestSha256 '<independently verified exact manifest SHA-256>' -Port 5097
```

The runner creates deliberately invalid typed recovery evidence from invented
nonmedia sentinels only, starts the real isolated API, tests missing token and
wrong plan SHA, starts the exact approved invented refusal, checks actual native
worker refusal/exit and exact durable review-required state, refuses replay,
and verifies source/partial hashes plus unchanged empty native state. It must
never show a completed candidate. No genuine DTS-HD MA fixture is synthesized;
this cannot qualify a successful recovery. The native success path requires a
separately approved genuine historical DTS proof and candidate, and actual
native fresh/reconcile proof. The existing browser tests are separate invented
projection tests, not native positive qualification.

### Ordinary installed read-only access and candidate workflow (generated only)

Run `qualify-installed-review-access.ps1` only with the
`ordinary-installed-managed-qualification-win-x64` artifact from the
**same successful preview bundle workflow run** as the installed candidate.
Its exact compiled product version and release manifest SHA are bound into
the disposable harness and manifest. The standalone managed artifact uses
the default project version and is not eligible for this installed runner.
Provide an independently approved qualification package manifest/commit/tree,
pinned Gyan tool archive, exact
disposable generated Ready installation and release manifest SHA, a fresh
named evidence root, and explicit `-Profile CPU` or `-Profile GPU`.
The ordinary wizard requires a local NTFS staging parent of at most 78 UTF-16
characters, keeping the longest temporary candidate/recovery journal and both
CPU/GPU staging paths within the current native Windows limit of 259
characters. Choose an existing shorter staging folder with sufficient free
space, such as a folder directly under your user profile. Do not move or
rename retained evidence, or change Windows long-path policy. Each generated
ordinary test first selects an over-budget staging folder and proves refusal
before source proof/plan/claim, then uses the same wizard to choose a separate
fresh supported folder and verifies the entire ordinary flow.

The generated installation must have an empty ordinary catalog and no
prior read-only profile. Use a separate generated installation per profile:
the run **consumes and revokes** the one create-only authorization.

The runner generates its own bounded AVC/PCM/SRT source (no user source
path argument), refuses wrong admin approval/container/expired requests,
executes the real installed wizard preparation code through an internal
generated-test consent seam (the product GUI is unchanged), checks DPAPI
and exact hash-only Docker provisioning artifacts, and starts the actual
retained Companion read-only worker. It uses actual ordinary browser API
Connect/scan routes, current native file observation and canonical source
selection. It then executes the real installed candidate wizard preparation,
provisions the actual ordinary catalog signed responder, and launches the
exact retained Manager apphost using `candidate-open ... ordinary`. It
checks authenticated isolated admission, exact Start, progress and signed
terminal staging-only receipt, external witness and clean contained stop.
The normal catalog is unchanged by candidate staging. Finally it exercises
Disconnect/reconnect and revocation, rejects stale selection and reconnect,
and stops the retained worker. Existing source and ordinary settings remain
unchanged. Native staging output and bounded evidence are retained for
review, never imported, archived, or deleted.

The test-only prep assembly is not a product CLI or browser approval path.
No live installation, media folder, credential, synthetic echo responder
or arbitrary Docker command is an eligible input.


## Optional generated installed renewal qualification

Use the exact paired installed preview/qualification artifacts and the same
fresh disposable installed review-access rehearsal prerequisites described
above. Add the optional **`-Renew`** switch to
`qualify-installed-review-access.ps1`. The no-switch mode and all exact
release/manifest/commit/tree checks remain unchanged. Do not run either mode
on an existing or production catalog; the ordinary catalog must be initially
empty and unconfigured.

The runner performs the original actual generated DPAPI profile setup,
explicit Connect, read-only scan, exact ordinary candidate workflow,
contained candidate completion, and durable access revocation first. Only
then, with the optional switch, it makes a separate independently approved
renewal for the **same** invented source folder using a fresh DPAPI
credential workspace. It exercises the actual local renewal wizard with a
test-only generated dialog interaction, exact fixed Docker-admin command
and actual linked generation receipt. No real token or private key is
exported.

After renewal, the old retained Companion must receive actual HTTP 401
with its old DPAPI credential. The renewed worker must explicitly Connect;
before any new scan, the previously selected unsigned catalog row must still
verify byte-for-byte in the same folder. Its previously positively verified,
still-unexpired per-job signed authority must nevertheless receive actual
ordinary HTTP 409 in the **same catalog process**. This distinguishes
generation isolation from stale scan, process restart or mere expiry.
The runner then performs a fresh actual native scan, re-derives the exact
new selection, invokes the real candidate wizard's read-only source proof
and authority provisioning, and verifies a new actual signed challenge.
It does **not** start a second encode or candidate queue. Both original
source and original staged candidate/witness remain unchanged. The renewed
access is durably revoked at the end; both generated credential directories
remain retained and byte-identical after creation.

The optional evidence contains old/new access IDs, linked request and
renewal digests, old/new selection and authority digests, verified new
signed challenge/proof digests and their canonical generated-only public
JSON retained in scratch, explicit generation-isolation checks, and revoked final
state. A stale/expired old authority is a qualification failure, not a
passing refusal. A failing or interrupted run is retained, never retried
or repaired automatically. Actual generated installed Windows execution is
separately required; building this package and Linux tests do not imply it.
#### Optional actual ordinary installed promotion (explicit generated disposition)

On a **new empty disposable generated installation of this exact release**,
add `-Promote` to the same `qualify-installed-review-access.ps1` CPU or GPU
command. Do not reuse an earlier revoked profile or restored catalog. The
existing qualification performs the real native candidate, verifies the signed
staging-only receipt and stops its isolated Manager cleanly. With the same
current ordinary native review grant still connected, it then invokes the
actual local installed promotion wizard implementation through its test-only
consent seam. All destination/source/scratch folders are generated locally;
there is no user media path. It exports the exact staging review from the
actual terminal job/witness and actually runs the pinned read-only installed
API through the wizard's contained stdout path. The five local consent
boundaries are checked, including the exact destination/public plan and
separate import. The ordinary browser approval is an actual HTTP request to
the installed catalog (no fake response, direct DB mutation, or GUI modal
claim). Wrong digest and duplicate approvals refuse. Native publication is
not reported as registered before the separate signed receipt import.

After actual import, the normal ordinary API must show exactly one new
distinct library asset/copy with the independently read back identity/hash.
The actual catalog export is inspected in memory for exact immutable derived
lineage, completed audit and released processing lease. Source, staging,
historical worker journal, controller DB and witness remain byte-identical;
there is no archive eligibility. Only then does the original disconnect,
reconnect and revoke sequence run. Exact qualification evidence is retained;
no generated copy is deleted. Without `-Promote`, the original staging-only
qualification and no-registration assertion remain unchanged. The independent
stopped-catalog clone runner below remains a separate qualification.

### Generated installed candidate → library-copy qualification

`qualify-catalog-promotion.ps1` consumes a **completed and cleanly stopped**
generated installed candidate from the separately qualified installed-candidate
rehearsal. It does not create a new native candidate, start a Manager session,
renew an old dispatch grant, create a catalog scan, or use a normal installation.
Keep the original generated responder/scan fixture directory, exact plan,
source, native journals, staged candidate, controller database/witness, and
installed release artifacts intact. Stop the generated responder process
before taking the catalog digest.

Independently record these immutable evidence values from the successful
rehearsal:

- The full-title workspace parent and exact managed plan SHA-256.
- The queue instance ID from `admin-witness/witness.json`, independently
  checked by the read-only terminal evidence exporter against the settled
  controller database and external witness.
- The accepted terminal receipt SHA-256 recorded by the installed result.
- The settled `catalog-currency-fixture/catalog.sqlite` SHA-256 from the
  generated source parent, **after** the responder cleanly stops; no
  `-wal`, `-shm`, rollback journal or other entries may remain.
- The exact approved installed-candidate-result JSON and its SHA-256, plus
  the exact sibling candidate-manager-exit JSON SHA-256 (terminal true and
  exit code 0).

Use the verified promotion qualification package's script with
`-CompletedWorkspace`, `-ApprovedPlanSha256`, `-ExpectedQueueInstance`,
`-ExpectedReceiptSha256`, `-ExpectedFixtureCatalogSha256`,
`-InstalledCandidateResult`, `-ApprovedInstalledResultSha256`,
`-ApprovedManagerExitSha256`, and the ordinary exact package commit/tree
and fresh named `-EvidenceRoot` arguments. The runner refuses wrong evidence
before any scratch state and never accepts arbitrary source or catalog paths.

The harness independently exports the exact previously accepted native
receipt, revalidates the original generated plan/proof/authority and clean
stop evidence, then copies the settled prior generated catalog byte-for-byte
into a new scratch catalog. Only this clone is upgraded and opened by SQLite.
The same original row, title revision, scan, native file observation and exported
selection must match; only the explicit read-only source grant is renewed.
After exact catalog approval, the trusted native publisher independently
copies the already validated staged bytes to a separate library root with
no overwrite and returns its actual signed publication. The real HTTP service
atomically imports that verified copy and immutable lineage into the clone.
The original generated catalog, source, stage, historic worker journals and
controller witness remain byte-identical. A repeat exact publication is
idempotent; an altered receipt, duplicate approval, or occupied target refuses.
No archive, source replacement, live catalog import, user media, or production
activation is authorized by this test. A successful clone is qualification
evidence only, not an installation deployment.


#### Explicit generated no-start promotion cancellation

On a fresh **invented-only** installed rehearsal using the exact paired release and
qualification artifacts, use `-CancelPromotion` with
`qualify-installed-review-access.ps1`. It is mutually exclusive with `-Promote`
and `-Renew`. The actual installed review and candidate workflow runs first.
The local promotion wizard provisions a reviewed plan; an exact real HTTP
browser approval reserves the generated source. The local publication
confirmation is then explicitly declined, and the ephemeral publisher is
discarded before a separate actual cancellation wizard is invoked. It verifies
the unchanged source/staging bytes and absent destination, partial, journal
and publication receipt, then releases exactly the reserved source through
the trusted no-start admission. It retains the immutable cancellation receipt
and checks the real catalog audit and maintenance preflight. A second wizard
attempt, repeat approval and new native start refuse; exact historical
cancellation readback is identical and makes no mutation. No derived copy is
registered. The original and staged candidate remain byte-identical. A passed
Linux build alone is not evidence this Windows/Docker sequence executed.


Both explicit generated promotion dispositions now require actual managed
`Backup` after the exact terminal state and an actual `Restore` into a brand-new
generated sibling installation. The exact retained-image immutable
schema-seven verifier checks the frozen/restored database; the new installation
must remain `RestoredPendingReview` and its container must never be created or
started. This tests the real Docker snapshot/restore boundary for completed and
cancelled histories, not a mock or activation of a restored catalog. The
promotion-success disposition also submits the real signed publication to
ordinary HTTP before separately authorizing the Manager import: HTTP must
refuse without mutation, then the actual private administrative registration
must produce one exact readback audit. The standalone Python export-restore
CLI's exact retained-image verification also requires actual Docker
qualification when separately used.

### Actual rendered ordinary catalog qualification (optional additional gate)

Use the same fresh generated paired Windows/Docker rehearsal as above with
either `-Promote -RenderedBrowser` or `-CancelPromotion -RenderedBrowser`.
Requires Node 24 and installed Google Chrome. The exact manifest contains a
test-only browser actor and its locked Playwright Core dependency, but no
browser executable, user browser profile, credentials, product endpoints or
new application authority. A fresh headless Chrome context connects only to
the exact generated loopback catalog or candidate-workspace port. No request
interception or synthetic server responses are used.

The actor uses the rendered Media review source picker, saved native scan
inspection, explicit language/role/completeness review, profile choice and
actual exact selection download. The existing independent native source proof
and local consent seam consume those downloaded bytes. The actual rendered
Start action replaces (does not duplicate) the successful direct test HTTP
request. The actual rendered terminal staging-review download is independently
matched against the signed receipt and stopped witness. The normal React
promotion approval similarly replaces the positive direct HTTP request;
the foreground local native publication/import or no-start cancellation
consents and independent verification remain mandatory. Actual completed or
cancelled browser display is read-only. Negative direct API checks remain
separate, and there is no retry of a successful browser action.

The wrapper requires five independently hashed PNGs (selection, Start
approval, candidate terminal, promotion approved, terminal registered/cancelled),
both exact downloaded JSON digests, and mutation counts of 2, 1, 0, 1, 0.
All content is invented. The browser closes; restored catalog remains paused
and is not started. This mode never qualifies user media or production.