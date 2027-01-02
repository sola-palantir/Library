# Manager-mediated actual app candidate qualification

This guide retains the explicit disposable **Windows generated-fixture qualification** and separately opt-in administrator-reviewed strict full-title candidate procedures. A standard Manager/Docker installation remains catalog-only by default. The separately approved ordinary installed catalog-bound workflow is now implemented; use the [ordinary installed workflow](#ordinary-installed-catalog-bound-candidate-workflow) and [user guide](user-guide.md) for the local operator path. The older generated-only and unbound qualification procedures below are not a production installation or a substitute for live-source review.
The qualification package contains the actual API, production-built React client,
Manager, Companion, and native fixture preparation executable with exact
commit/tree and per-file hash manifest.

## End-to-end authority

A trusted local administrator first verifies the exact package and prepares the
existing generated two-PPS AVC/PCM/SRT fixture with the pinned native tools.
Preparation produces a new isolated named parent, strictly reviewed source
proof, exact local invocation and canonical managed plan with reviewed command,
installation provenance, exact invocation/source digest, and SHA-pinned
Manager/Companion package executables. The administrator supplies the exact
plan SHA to the actual local API process. No browser supplies any path,
executable, codec recipe, grant, source proof or generic command. The plan
contract rechecks canonical bytes, fixed generated source, separate state and
stage roots, pinned executable package layout and content; the actual native
worker independently verifies physical paths, observations, full source proof,
tools and exact immutable command again.

The existing actual app operates only on IPv4 loopback, dedicated
CandidateQualification environment, Windows-worker catalog mode, no live media
roots or installed review/session credentials, with a new separate terminal
queue and external witness. The approved job is admitted queued. Browser
**Start approved candidate** sends only its exact revision, job ID and command
digest under the loopback qualification token. A durable CAS claim is reserved
before creating a process. Only one start is allowed. A failed launch or native
operation never returns the source to queued, repairs a partial, releases an
unresolved active slot or retries automatically. The app refuses reuse of
an existing managed qualification scratch.

The app launches the exact administrator-pinned **Library.Manager.exe** with a
private redirected stdio channel and ephemeral controller public key/session.
Manager verifies its own and exact Companion package bytes, launches only the
reviewed Companion, and relays private signed raw frames without interpreting
or accepting a generic request. Companion verifies its own bytes and plan,
uses ephemeral separate transport/receipt keys and the same protected product
worker/session, emits actual bounded native phase/frame/FPS/ETA observations,
and performs full independent completed-journal/source/candidate receipt proof.
The controller pins the key from the trusted private launch, exact claim and
invocation, observes actual native result digest and requires matching signed
receipt and clean Manager/Companion completion before terminal acceptance.

An active cancel is a revision-bound durable request, not an encoder pause.
The controller checks the same durable claim while awaiting signed pipe frames,
sends exact signed cancellation and requires an authenticated review disposition
and nonzero worker exit. Disconnect/unknown cancellation and interrupted work
retain all source/stage/active reservations for review. If a result or receipt
races cancellation it cannot complete the job after the durable cancel request.
The browser shows actual reported observations; milestones are not elapsed time
and ETA covers encode alone. A candidate-completed receipt confirms **staging
only**, never archive eligibility, catalog import, promotion or source deletion.

## Run only on a disposable approved package

Use the generated qualification package's own README and runner. After exact
manifest and SHA verification, prepare a fresh
`library-candidate-managed-qualification-<uuid>` parent with the native prep
console, pinned tools, package Manager and Companion, and chosen CPU/GPU
profile. The prep performs only synthetic input generation and read-only
source proof. Use the resulting exact plan bytes SHA for the actual API:

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'CandidateQualification'
$env:Library__CandidateQueueFixture = 'true'
$env:Library__ExecutionBackend = 'windows-worker'
$env:Library__DataPath = '<fresh approved parent>\catalog'
$env:Library__CandidateManagedPlanPath = '<fresh approved parent>\managed-candidate-plan.json'
$env:Library__CandidateManagedPlanSha256 = '<exact reviewed plan SHA-256>'
.\api\Library.Api.exe --urls http://127.0.0.1:5080
```

Use the actual Candidate jobs tab to start the reviewed plan, inspect progress,
or request cancellation. The generated runner verifies real API launch,
proof-backed accepted status, exact source/candidate SHA, candidate-only flags,
and refusal of invalid/replayed starts. It does not deploy, touch real media,
or alter a normal installation.

## Explicit administrator-reviewed strict full-title scope

The new plan scope `admin-reviewed-strict-full-title-v1` is distinct from generated
qualification. It accepts one individually reviewed eligible 1080p AVC/MKV,
SDR with independently proven limited-range unspecified color and no dynamic
HDR, through the same strict reviewed-PPS CPU RF20 or GPU CQ24 candidate
worker. Normal catalog mode remains disabled; no archive, replace, Plex,
delete, source write, promotion or auto-retry.

### Prepare and review an exact local plan

Use an exact manifest-verified package and pinned native tools, in a trusted
local administrator session:

1. Select a single read-only source and its existing native source identity
   (opaque root ID `source`, canonical root-relative path, file identity, UTC
   write timestamp, byte count, SHA-256), asset/copy IDs and explicit
   original language/track selections. Obtain strict whole-title reviewed-PPS
   v2 source proof using the existing read-only inspector
   (`run-avc-reviewed-pps-readonly-proof.ps1 -ShowDigest`, then explicitly
   approve the exact digest). Both optional editorial-clock and normalized
   DTS policies must be absent. Source proof alone is not a candidate approval.
2. Create a fresh local NTFS `library-candidate-full-title-<lowercase 32-hex UUID>`
   parent, physically distinct from the source, tools and package. Prepare
   only the following files and empty directories:

       managed parent/
         invocation/
           source-proof.json
           receipt-invocation.json
           receipt-worker-state/ (empty)
           receipt-worker-stage/ (empty)

   The source proof file is the **raw canonical typed proof** (the returned
   approved read-only inspector wrapper's exact proof JSON element, not the
   wrapper or reformatted JSON). The invocation is a canonical
   NativeReceiptLocalInvocation with a fixed source root of role source
   pointing to the external read-only root, fixed stage root of role staging
   at invocation/receipt-worker-stage, state at invocation/receipt-worker-state,
   pinned tools root, and exact ReviewedPpsCandidateCommand. Bind the reviewed
   source, proof SHA, new canonical job UUID, stage root, exact CPU RF20 or
   GPU CQ24 profile, and confirmFullTitle=true. Serialize with
   ExecutionContract.Serialize, not arbitrary JSON reformatting.
For local preparation from an already selected file, the following PowerShell
7/.NET 10+ outline uses the exact manifest-verified source-qualification
assemblies (same commit/tree as the managed app package). Replace the
source root, relative path, proof-state root, tools root, asset/copy IDs and
tracks with the individually reviewed values; the example track indexes
are placeholders, not automatic detection. The proof-state root is a separate
empty NTFS directory, not the managed worker state/stage or source.

```powershell
$q = '<verified source-qualification package directory>'
foreach ($file in @('Library.Execution.dll','Library.Companion.dll','Rf20Harness.dll')) {
    [Reflection.Assembly]::LoadFrom((Join-Path $q $file)) | Out-Null
}
$sourceRoot = '<individually approved existing source directory>'
$relative = '<individually approved root-relative file>.mkv'
$tools = '<pinned tools directory>'
$proofState = '<fresh separate proof-only state directory>'
$root = [Library.Companion.WorkerRoot]::new('source',$sourceRoot,'source')
$config = [Library.Companion.WindowsWorkerConfiguration]::new(
    $proofState,[Library.Companion.WorkerRoot[]]@($root))
# Read-only identity/hash of the exact selected original; only proof-state lock
# is created, not an output or a source modification.
$inspector = [Library.Companion.WindowsMediaWorker]::new($config,$null,$null)
$source = $inspector.InspectAsync('source',$relative,[Threading.CancellationToken]::None).GetAwaiter().GetResult()
$source | ConvertTo-Json -Depth 8
# Explicitly review IDs, languages and actual stream indexes before constructing:
$review = [Library.Execution.AvcUnspecifiedSourceReview]::new(
    $source,1,1,[string[]]@('eng'),[Library.Execution.ReviewedTrack[]]@(
        [Library.Execution.ReviewedTrack]::new(1,'eng','main'),
        [Library.Execution.ReviewedTrack]::new(2,'eng','subtitle')
    ),$true)
$reviewInput = [AvcSourceReadOnlyHarness+Invocation]::new($config,$review,$tools,$null)
function Canonical($value) {
    [Text.Json.JsonSerializer]::Serialize($value,$value.GetType(),[Library.Execution.ExecutionContract]::Json)
}
function WriteNew([string]$path,[string]$json) {
    $stream = [IO.FileStream]::new($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $bytes = [Text.Encoding]::UTF8.GetBytes($json); $stream.Write($bytes); $stream.Flush($true) }
    finally { $stream.Dispose() }
}
$reviewPath = '<fresh proof-review JSON outside worker, source and tool roots>'
WriteNew $reviewPath (Canonical $reviewInput)
$reviewDigest = & (Join-Path $q 'run-avc-reviewed-pps-readonly-proof.ps1') -InvocationJson $reviewPath -ShowDigest
$reviewDigest
```

Only after reviewing the exact digest, run the read-only proof and retain the
returned proof JSON. Do not execute either candidate profile yet.

```powershell
$wrapper = & (Join-Path $q 'run-avc-reviewed-pps-readonly-proof.ps1') `
    -InvocationJson $reviewPath -ApprovedInvocationSha256 '<exact reviewed digest>'
$doc = [Text.Json.JsonDocument]::Parse([string]$wrapper)
try {
    $parent = '<fresh library-candidate-full-title-... NTFS parent>'
    $invDir = Join-Path $parent 'invocation'
    $stateDir = Join-Path $invDir 'receipt-worker-state'
    $stageDir = Join-Path $invDir 'receipt-worker-stage'
    # Parent must be new/empty. Create only these dedicated directories.
    foreach ($dir in @($invDir,$stateDir,$stageDir)) {
        if ([IO.Directory]::Exists($dir) -or [IO.File]::Exists($dir)) { throw "Preparation path already exists." }
        [IO.Directory]::CreateDirectory($dir) | Out-Null
    }
    $proofPath = Join-Path $invDir 'source-proof.json'
    WriteNew $proofPath ($doc.RootElement.GetProperty('proof').GetRawText())
    $proofSha = $doc.RootElement.GetProperty('proofSha256').GetString()
    if ((Get-FileHash -LiteralPath $proofPath -Algorithm SHA256).Hash.ToLowerInvariant() -cne $proofSha) {
        throw 'Exact source proof SHA differs.'
    }
} finally { $doc.Dispose() }
$approvedReview = [Library.Execution.AvcReviewedPpsSourceReview]::new(
    $review,[Library.Execution.ReviewedPpsCandidateContract]::SourceAlgorithm,$null)
# Use ::Cpu instead for the separate reviewed RF20 choice; never guess profile.
$command = [Library.Execution.ReviewedPpsCandidateCommand]::new(
    $approvedReview,$proofSha,[Guid]::NewGuid().ToString('N'),'stage',
    [Library.Execution.ReviewedPpsCandidateContract]::Gpu,$true,$null)
$candidateConfig = [Library.Companion.WindowsWorkerConfiguration]::new(
    $stateDir,[Library.Companion.WorkerRoot[]]@(
        $root,[Library.Companion.WorkerRoot]::new('stage',$stageDir,'staging')))
$invocation = [Library.Companion.NativeReceiptLocalInvocation]::new($candidateConfig,$command,$tools)
$invocationPath = Join-Path $invDir 'receipt-invocation.json'
WriteNew $invocationPath (Canonical $invocation)
& (Join-Path $q 'run-reviewed-pps-local-invocation.ps1') -InvocationJson $invocationPath -ShowDigest
```

This preview reports the invocation-byte SHA, reviewed invocation digest,
command digest, package commit/tree and the complete command. Review them
before the actual Companion preparation command below. Source or proof
mismatch, unknown/HDR metadata, wrong track review, invalid root, expired
approval, or canonical digest mismatch may refuse. The local prep command
returns exit 2 and the sanitized candidate-prepare-full-title refused message
on refusal, with no execution or replacement. A mismatched plan/explicit
scope prevents app startup; wrong token or malformed/stale start is 403/409
without candidate launch. A later native refusal or uncertain interruption
remains review-required rather than silently re-encoding.


3. Review the digest-only preview via
   `run-reviewed-pps-local-invocation.ps1 -InvocationJson <path> -ShowDigest`
   from the exact source-qualified package (do **not** use its execution
   mode). Independently review the immutable invocation/command/source proof,
   package commit/tree and pinned executables. Choose an absolute UTC
   approval window no greater than 24 hours. The actual local Companion
   preparation command creates only the reviewed plan, never overwriting:

```powershell
.\companion\Library.Companion.exe candidate-prepare-full-title `
    '<parent>\managed-candidate-plan.json' `
    '<invocation bytes SHA-256>' '<invocation digest>' '<command digest>' `
    '<source-proof.json SHA-256>' '<package commit>' '<package tree>' `
    '<package>\manager\Library.Manager.exe' '<Manager SHA-256>' `
    '<Companion SHA-256>' '<approved-from UTC O>' '<approved-until UTC O>'
```

UTC arguments are exact invariant round-trip format, e.g.
2027-01-01T00:00:00.0000000+00:00. A successful command prints the exact
canonical plan SHA-256 only. Independently review the resulting plan and file
hash. Historical property generatedEvidenceSha256 carries the raw source
proof file SHA only in this separate explicitly named scope; original
generated qualification still binds the generated evidence wrapper.

### Start only an explicitly approved local plan

After separate approval, supply its exact plan SHA to the actual app with
exclusive IPv4 loopback and no live media/storage, credential, sample-worker,
deployment, restore or review-connection configuration.

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'CandidateFullTitle'
$env:Library__CandidateQueueFixture = 'true'
$env:Library__CandidateFullTitleScope = 'true'
$env:Library__ExecutionBackend = 'windows-worker'
$env:Library__DataPath = '<fresh approved parent>\catalog'
$env:Library__CandidateManagedPlanPath = '<fresh approved parent>\managed-candidate-plan.json'
$env:Library__CandidateManagedPlanSha256 = '<independently reviewed exact plan SHA-256>'
.\api\Library.Api.exe --urls http://127.0.0.1:5080
```

The actual Candidate jobs tab displays the scoped review, source/command/proof
and plan digests, profile, and approval expiry. Start sends only the reviewed
job ID, command digest and CAS revision; the UI cannot supply a path or encoder
switch. Claim is reserved durably before spawn. Manager/Companion verify
immutable plan and root isolation independently, then the native worker pins
the original, hashes it and recomputes exact whole-title source proof before
candidate reservation. Initial local plan checks are metadata-only for large
source files; these do not substitute for fresh native proof. The independent
signed receipt re-verifies source and output; no original mutation.

The absolute approval expiry cannot renew. The native worker is limited to
12 hours or remaining approved authority, and reproof independently to 12
hours or remaining approved authority, all within the plan's 24-hour maximum.
Choose enough time for both. Source is bounded at 100 GiB; candidate at most
source size, retaining existing 50 GiB free-space reserve. Long pending
non-encoding native work repeats only its last actual phase as 30-second
contact, never inferred completion or stale FPS/ETA. Encoding telemetry is
measured, ETA covers encoding only; independent receipt reproof has its own
phase/contact and no fabricated percent. Cancel, expiry, disconnection or
refusal retains unresolved work and permanent reservations for review. No
active encoder pause/resume or automatic rerun.

The disposable qualification package exercises this separate scope with
generated input in a fresh external synthetic source parent and the actual
local Companion preparation entry. See its README. No actual real media
qualification has been completed for this scope.

## Standalone legacy scope: still not production-approved

This older unbound isolated full-title path assumes trusted local administrator custody of
exact package, plan and dedicated directories, not an installed Windows
service, general Docker-to-Windows remote transport or arbitrary source
enrollment. This standalone path does not establish the authorization, current source
generation or installed maintenance/restore behavior of the separate ordinary
workflow. Independent real-source and playback qualification, live deployment
approval, and the applicable backup/deployment quiesce gates remain required. HDR, Dolby Vision/HDR10+, optional
editorial clocks and normalized DTS final-path terminal receipts remain
separately unqualified for this scope and fail closed; never strip metadata.
Candidate completion does not grant archive eligibility, catalog import or
promotion; physical optical qualification remains separate.

## Explicit staged verification recovery in Candidate jobs

Recovery is an independently approved **staging-only** operation, distinct from
ordinary candidate dispatch. It adopts the exact genuine, abandoned, historical
opted-in DTS duration command and read-only proof produced by the PR30 verifier
and PR31 completion procedure. It does not synthesize a historical managed job,
change a historical command, create an encoding claim, release an unrelated
managed queue slot, or make a normal signed terminal worker receipt. Ordinary
strict managed dispatch still refuses both optional policies; its historical
jobs cannot be converted by this recovery mode. A strict job without the exact
previously opted-in DTS historical provenance is not eligible for this path.

Use the exact manifest-verified managed qualification package, not a normal
installed instance. Source, prior state, stage, tools, package and the new
controller must be physically separate local NTFS roots. Preserve the genuine
historical invocation, prior evidence, `.partial` observation and journals
unchanged. For already recovered staging candidates use `reconcile` **only**
with a separately approved exact plan; the native verifier fresh-proves the
final file and compares the actual existing recovered-completion marker. It
will refuse mismatched, torn, colliding, missing or unqualified evidence.

### Prepare, review and run

1. Begin with the **canonical typed completion invocation** from the genuine
   existing PR31 review, including the exact historical review, approved PR30
   recovery evidence, original `configuration`, and pinned `toolsRoot`. The
   completion review must have `confirmStagingOnly:true`. Read-only digest
   preview via `run-reviewed-pps-abandoned-completion.ps1 -ShowDigest` from
   the prior approved package can establish its exact review and prior-evidence
   digests. No new source scan or encode is implied by plan preparation.
2. Create a fresh new local NTFS `library-candidate-recovery-<lowercase 32-hex
   UUID>` parent, physically separate from all media/state/tools/package
   roots. Put only a byte-exact copy of the existing canonical typed completion
   invocation here as `recovery-invocation.json`; do not reformat or edit its
   contents. Use a fresh path and no overwrite. Independently review the
   existing historical command, source/candidate proof, raw invocation SHA,
   review SHA, prior recovery evidence SHA, current exact package provenance,
   apphost hashes, and **fresh** or **reconcile** choice. Approve an absolute
   UTC window of at most 12 hours (must be active at launch, no auto renewal).
3. In that approved local session, create the exact plan only:

```powershell
.\companion\Library.Companion.exe candidate-prepare-recovery `
    '<new parent>\managed-recovery-plan.json' `
    '<exact recovery-invocation.json SHA-256>' '<approved review SHA-256>' `
    '<approved recovery evidence SHA-256>' '<current package commit>' '<current package tree>' `
    '<package>\manager\Library.Manager.exe' '<Manager SHA-256>' '<Companion SHA-256>' `
    '<approved-from UTC O incl +00:00>' '<approved-until UTC O incl +00:00>' `
    reconcile
```

Use `fresh` for a previously uncompleted abandoned partial with no recovery
markers; `reconcile` for the exact previously approved interrupted or completed
recovery lineage, never automatic retry. This command validates the exact
structural proof and physical root mapping, creates the fixed new plan with
`CreateNew`, and prints its SHA-256. It opens no source or candidate media,
creates no controller state and launches no worker. A refusal is exit 2.
Independently review the new plan bytes and approve its exact SHA before startup:

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'CandidateRecovery'
$env:Library__CandidateQueueFixture = 'true'
$env:Library__CandidateRecoveryScope = 'true'
$env:Library__ExecutionBackend = 'windows-worker'
$env:Library__DataPath = '<new parent>\catalog'
$env:Library__CandidateManagedPlanPath = '<new parent>\managed-recovery-plan.json'
$env:Library__CandidateManagedPlanSha256 = '<independently approved exact plan SHA-256>'
.\api\Library.Api.exe --urls http://127.0.0.1:5080
```

No live roots, installed credentials, generic file selection, or network bind
are permitted. The actual Candidate jobs tab shows the recovery card, exact
review and source/candidate digest, expiration and separately authorized mode.
Click **Resume verification** (or **Reconcile final candidate**) to consume the
one exact approval; the API checks revision, job, command and plan digest and
local token before creating a durable one-attempt claim. No rerun encoding.
The pinned Manager and Companion launch on private signed pipes; preflight,
source/output/DTS/decode and staging checkpoints are genuine phase events,
not elapsed percentage or FPS/ETA. A repeated current phase reports liveness
only. **Cancel** requests cooperative stop; it is never active pause, nor a
promise that a native publication already performed can be undone.

The independent ephemeral receipt key is learned only on the exact pinned
private process launch. The native worker runs the real staging recovery core,
rechecks the actual final candidate and the exact recovery/historical journal
under the existing exclusive lock, then signs the separate recovery result.
The API accepts only that claim-bound signed staging result after clean process
exit, current authority and unchanged controller journal. A recovered staging
card is not normal candidate terminal receipt, archival eligibility, or
production authorization. No source/catalog/Plex writes or promotion.

### Interruption and durability

`recovery-controller-state` is a distinct write-once, hash-chained one-attempt
journal. The controller holds local NTFS volume/ancestor/parent and state
directory handles against write/delete sharing for its lifetime, creates the
state atomically in the exact resolved physical namespace, and opens only
fixed direct-child journal names without following reparse points. Journal
files are checked as singly linked regular files at the scoped volume GUID
path, with identity and bytes matched before receipt admission; the exact
approved plan and invocation handles are also held. Competing namespace
changes, replacement files and unexpected entries fail closed. Native state, reservation and previous evidence are unchanged except
for the separately approved native staging transition and its own genuine
recovery journals. Failure, expiry, cancel, unconfirmed disconnect, interrupted
publication or process loss leave a review-required/tombstoned attempt. A
restarted server refuses reuse of that controller directory (even if completed)
rather than trusting a persisted self-declared key or issuing a fresh claim.
The exact durable result and native journals remain for offline inspection.
To continue after an interrupted attempt or show a completed lineage again,
obtain a separate exact admin-reviewed `reconcile` plan in a **new** isolated
controller directory. This is not an automatic recovery scheduler and does not
release normal managed reservations. Durable read-only reopening with a pinned
admin witness and integration of the normal strict interrupted-job type are
still separate work; no production deployment or live catalog activation.

The managed package's `qualify-managed-recovery-refusal.ps1` exercise creates
only deliberately malformed, invented structural proof and nonmedia sentinel
files. It checks real API admission/token/digest refusal, actual pinned
Manager/Companion process refusal, durable one-attempt failure, replay rejection
and unchanged source/partial. A successful native result would fail this test.
Browser tests separately exercise explicitly invented projection and user
controls. Real native positive qualification requires separately approved actual
DTS-HD MA recovery lineage and exact manifest, not fabricated PCM-as-DTS media.

## Installed Recovery Workspace (foreground, staging-only)

A newer preview bundle that explicitly advertises
`installed-staging-recovery-v1` in its trusted `release.json` includes a
separately inventoried **local Windows Recovery Workspace**. The ordinary
Docker catalog, schema, pairing and media execution restrictions stay unchanged.
The normal Catalog UI's Recovery workspace entry is informational only; it
cannot start a process, accept paths, send commands or issue grants. This is
not routine managed queue recovery: only the exact previously opted-in and
independently verified abandoned DTS recovery lineage described above is
eligible. No fresh encode, generic retry, archive, replacement, Plex, or
production native worker capability is added.

### Open the installed workspace

1. Use the ordinary installed Manager's `status <home>` command to verify
   the installation is **Ready** and identify its current retained
   `releases/<uuid>` directory, version and trusted manifest SHA-256. Verify
   the exact manifest contains `recoveryWorkspace:
   installed-staging-recovery-v1`, `sourceCommit`, `sourceTree`, and the fixed
   recovery workspace apphost hashes. A legacy bundle without this optional
   capability remains catalog-only. Do not use an old release or a downloaded
   Manager from a different version for the recovery launch.
2. Prepare a **new external** `library-candidate-recovery-<uuid>` directory
   as in the exact recovery plan steps above. Use the current installed
   single-file recovery Companion, not the ordinary multi-file Companion or
   any test preparer. Reuse only genuine previously reviewed canonical
   completion invocation bytes and existing historical proof/digests. The
   explicit `fresh` versus separately authorized `reconcile` choice, approved
   UTC interval (maximum 12 hours), and exact current release provenance are
   part of the immutable plan. Example placeholders below must be supplied
   from independently reviewed evidence:

```powershell
$pilotHome = '<Ready installation home>'
$release = Join-Path $pilotHome '<exact current releases/uuid directory from status>'
$recovery = Join-Path $release 'recovery-workspace'
$companion = Join-Path $recovery 'companion/Library.Companion.exe'
$recoveryManager = Join-Path $recovery 'manager/Library.Manager.exe'
$plan = '<new external approved recovery parent>/managed-recovery-plan.json'
& $companion candidate-prepare-recovery $plan `
    '<exact recovery-invocation.json SHA-256>' '<approved review SHA-256>' `
    '<approved prior recovery evidence SHA-256>' '<installed sourceCommit>' `
    '<installed sourceTree>' $recoveryManager '<manifest recovery Manager SHA-256>' `
    '<manifest recovery Companion SHA-256>' '<approved-from UTC O incl +00:00>' `
    '<approved-until UTC O incl +00:00>' reconcile
```

The preparation action creates only the canonical new plan and prints its
SHA-256; it never starts a worker. Independently approve those exact bytes.
The `reconcile` example is for an already verified historical recovery
lineage; use `fresh` only for the separately approved new staging transition
with no existing recovery markers.

3. Foreground-launch the **current retained recovery Manager** from this
   same installation, supplying its exact approved plan and a free local port
   distinct from the catalog port:

```powershell
& $recoveryManager recovery-open $pilotHome $plan '<approved plan SHA-256>' 5110
```

Use the localhost address reported ready by the Manager, then select
**Resume verification** or **Reconcile final candidate** as appropriate.
The dedicated Recovery page provides genuine verification phases, cancellation
request, and a distinct signed staging-only completion result. It does not
show ordinary catalog, Jobs, integration, update, settings or archive controls.
No browser path picker or local-launch bridge is available. No ordinary catalog
or settings is created/copied into the recovery controller scope.

Keep this foreground Manager running until review is complete. Ctrl+C asks
for a bounded graceful stop. The Manager holds the normal installation's
exclusive maintenance lease and uses a private Windows kill-on-close Job Object
with the API assigned before execution; an interrupted owner stops its own
process tree, retaining uncertain recovery state for review. Normal catalog
reading remains available, but ordinary Manager backup/update/start/stop
commands cannot run while the foreground maintenance lease is held. No service,
autostart, configuration persistence or recovery retry is created. A new
approved reconcile plan in a fresh external directory is required for any
interrupted controller attempt. If startup or shutdown refuses, preserve all
evidence; do not bypass the lease or reuse the old controller.

Ordinary updates and backups still use the regular Manager and retain the
previous catalog volume/snapshot, with rollback only before `ResumeIntent`;
after resume, restore is separate and explicitly reviewed. The foreground
Recovery Workspace never calls Docker or alters the installation's normal
configuration/worker-state/update journal. Its external staging and evidence
remain distinct from ordinary deployment backups. The Windows/Docker Desktop
qualification script `scripts/qualify-installed-recovery.ps1` exercises an
isolated generated baseline→candidate install/backup/upgrade/restore and an
actual installed foreground recovery refusal using nonmedia sentinels; it must
not be aimed at an operator's normal installation. A genuine DTS staged
completion remains independently reviewed per exact historical lineage.

## Catalog selection handoff (P0, strict candidate preparation)

The normal Media review page can export a **catalog-bound selection** after the
operator selects an exact observed catalog copy, reviews original languages
and track roles, marks the source complete, and selects CPU RF20 or GPU CQ24.
It preserves the exact native scan observation (UTC write ticks as decimal text),
copy/asset/title/edition IDs and title revision, scan ID, opaque root mapping
identity, and any previously recorded SHA. The exported canonical JSON and its
visible SHA-256 are **selection intent only**. Cached metadata is not native
proof, synthetic/import-only probes are not a source selection, and a blocked
selection cannot proceed. A missing prior content SHA remains missing until the
native read-only proof freshly hashes the exact selected original.

The selection remains deliberately separate from ordinary catalog authority.
Supported preparation accepts only an explicitly reviewed current
selection with an active matching read-only scan root, strict 1080p AVC/MKV
whole-title source proof, and immutable full-title plans. HDR10+, Dolby Vision,
unknown/unsupported metadata or unsupported stream/profile combinations do not
fall back to lossy execution. There is no automatic selection approval, source
write, replacement, archive, Plex operation, or promotion.

### Ordinary installed catalog-bound candidate workflow

For the trusted ordinary installed path, use the exact current Ready
retained single-file `recovery-workspace/manager/Library.Manager.exe`.
Provision and explicitly Connect a current approved read-only worker
through the [installed access/renewal wizard](installed-review-access-wizard.md),
then Inspect the observed file and download the exact catalog selection
from Media review. Launch locally:

```powershell
& $nativeManager candidate-wizard
```

Choose the exact downloaded selection, same authorized source folder,
pinned tools, and a separate existing local NTFS staging parent not longer
than 78 UTF-16 characters. The wizard refuses unsupported projected paths
before proof or plan approval. Explicitly approve the fresh read-only
whole-title proof, then separately review and approve the immutable
plan and exact current signed catalog authority. The local Manager
provisions only the bounded per-job signer through the fixed trusted
current Docker-admin operation. No private signing material or filesystem
path is issued by the browser. It authenticates the actual retained peer
and exclusive installation lease, rechecks currency at admission and just
before durable claim, and opens the distinct foreground Candidate workspace.
Only an explicit **Start approved candidate** can consume that one approval.

Eligible input remains independently proven strict 1080p AVC/MKV SDR; the
ordinary scope refuses HDR10+, Dolby Vision, unknown metadata, optional
editorial-clock and DTS normalization policies. CPU RF20 and GPU CQ24
are the two controlled profiles. No general queue or active encode
pause/resume is introduced. Upon signed acceptance, retain the original and
staging file. For a separately reviewed ordinary completed candidate only,
see [local promotion and independent registration](installed-promotion-wizard.md).
A supported recovered DTS staging result is never ordinary signed promotion
evidence. Generated installed qualification and actual rendered checks are
documented in the [qualification package guide](../tests/Library.ManagedCandidateQualification/README.md);
these are not evidence of general real-source/real-device readiness.

### Lower-level local read-only proof and independent plan review (qualification/operator reference)

Use the exact manifest-verified Windows Companion (in the installed/package
`recovery-workspace/companion/Library.Companion.exe` or matching disposable
qualification package) and approved local native source root and pinned tools.
Create a fresh, physically separate named local NTFS parent containing only
`invocation/receipt-worker-stage/` and `invocation/receipt-worker-state/` (both
empty). The selection export is outside this new parent. Review its canonical
bytes and SHA, then explicitly approve the read-only proof operation:

```powershell
& $companion candidate-prove-catalog $selectionJson $reviewedSelectionSha `
    $locallyReviewedSourceRoot $pinnedTools $newFullTitleParent `
    $exactPackageCommit $exactPackageTree
```

`$newFullTitleParent` must be named `library-candidate-full-title-<lowercase
32-hex UUID>`. The local root must map to the selection's opaque approved root
identity; the native proof pins the actual original and tools, matches exact
observation and any previously known SHA, and verifies the complete strict
source proof. Only after successful proof it writes three new bounded files in
`invocation`: `catalog-selection.json` (exact unchanged selection bytes),
`source-proof.json`, and `receipt-invocation.json`. The console returns exact
source, proof, invocation, command, job, and selection digests, with
`planApproved=false`, `executable=false`, and `archiveEligible=false`. Failure
leaves no executable authority; never repair or retry over an incomplete parent.

Independently review the new source SHA, proof, exact command/profile and
retained selection. Before plan approval, revalidate the **same** canonical
selection against the ordinary installed catalog's current read-only API.
Use the known local installation URL (here port 5088 is an example), not a
URL supplied by a selection file:

```powershell
$canonical = [IO.File]::ReadAllText($selectionJson)
$review = @{ selectionJson = $canonical; selectionSha256 = $reviewedSelectionSha } |
    ConvertTo-Json -Compress
$current = Invoke-RestMethod -Method Post `
    -Uri 'http://127.0.0.1:5088/api/media/candidate-selection/verify' `
    -ContentType 'application/json' -Body $review -MaximumRedirection 0
if ($current.selectionJson -cne $canonical -or
    $current.selectionSha256 -cne $reviewedSelectionSha) {
    throw 'Catalog selection changed; prepare a fresh selection and proof.'
}
```

A non-success response, changed canonical bytes or digest, or unavailable
catalog must stop the catalog-connected approval workflow. The browser also
revalidates before downloading, but an exported file is only a snapshot:
offline native proof and plan preparation prove exact source/command identity,
not ongoing catalog currency. A subsequent catalog edit can invalidate the
handoff again. Neither offline preparation nor this operator-side check is
sufficient permission to start an integrated job; the separately qualified
installed launcher must revalidate at actual admission and immediately before
claim. The preparation step itself does not activate an integrated job.

After successful current-catalog verification, use the existing explicit preparation arguments with
`candidate-prepare-catalog` instead of `candidate-prepare-full-title`, adding
one final argument: `$reviewedSelectionSha`. The plan now contains
`catalogSelectionSha256`; Manager/API/Companion reread the canonical bound
selection and independently match the approved command/source mapping. Legacy
strict standalone qualification plans omit this new optional field and are not
silently treated as catalog-bound. The lower-level generated responder
procedure below remains generated qualification-only. The separate trusted
ordinary installed wizard uses the fixed ordinary per-job signed authority,
exact retained package and actual local supervisor peer/lease authentication
described above; do not substitute a generated responder or a manual launch
for that operator workflow.

The catalog's read-only `/api/media/candidate-selection/verify` checks canonical
selection bytes against the current exact row, edition/title revision, observed
scan and active matching root. This is a stale-selection check, not approval or
native execution evidence. Neither the browser nor a cached probe acquires
Windows filesystem permission or supplies a native path/command.


### Generated qualification only: open an installed catalog-bound Candidate workspace

**Do not aim this procedure at a normal installation or real media.** Only a named disposable Ready installation and independently generated fixture/proof/authority are accepted. After the exact retained release contains the reviewed `candidate-open`
Manager entry and has passed installed qualification, use its single-file local
Manager, not an older release or an independently downloaded executable.
The generated catalog fixture must be Ready, reachable on its exact retained loopback port, and observing the invented source root. Keep its independently approved signed responder authority alive.

```powershell
$pilotHome = '<disposable generated Ready installed home>'
$release = Join-Path $pilotHome '<exact current retained release directory>'
$manager = Join-Path $release 'recovery-workspace/manager/Library.Manager.exe'
$plan = '<fresh approved external full-title parent>/managed-candidate-plan.json'
& $manager candidate-open $pilotHome $plan '<independently approved plan SHA-256>' 5111 `
    '<independently approved generated catalog authority SHA-256>'
```

The distinct workspace port is explicit; it cannot be the normal catalog's
port. The Manager pins the exact current release/manifest, approval,
invocation, proof, selection and physical namespaces, holds the installation
maintenance lease, and calls only the fixed current generated catalog signed verification route. The actual private Manager peer and inherited exclusive installation lease are authenticated before admission/claim. Open the private loopback URL reported ready by the
Manager. The dedicated Candidate workspace shows the exact catalog selection,
plan/command/source proof digests, profile and queued job. Click **Start
approved candidate** to consume the one explicit approved launch. The server
revalidates the same catalog selection immediately before claiming it. No
browser path picker, arbitrary command, autonomous launch, or generic retry
is available. Keep the foreground Manager running until completion; Ctrl+C
requests bounded stop and retains uncertain state for review.

This qualification admits only the independently generated strict reviewed SDR AVC/PCM/SRT fixture;
unsupported metadata remains refused. The UI displays actual encoding frame
count, FPS, encode-only ETA, verification phase/contact, and authenticated
staging completion. Active encoding cannot be paused or resumed as a
checkpoint; cancellation is cooperative and uncertain jobs remain for
review. A completed candidate is an isolated verified staging copy, not
registered library/archival/Plex media. Source remains unchanged. Normal
catalog options, update/backup and archive controls are not exposed in this
dedicated host. See [installed catalog currency qualification](installed-candidate-currency.md).
