# Manager-mediated actual app candidate qualification

This slice contains explicit disposable **Windows generated-fixture qualification** and a separately opt-in administrator-reviewed strict full-title candidate scope, not an enabled production installation. The normal Manager/Docker deployment,
catalog-only default, and the previous invented UI fixture remain unchanged.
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

## Still not production-approved

This isolated full-title path assumes trusted local administrator custody of
exact package, plan and dedicated directories, not an installed Windows
service, general Docker-to-Windows remote transport or arbitrary source
enrollment. General installed use still requires OS-protected identities,
package/config ACLs, durable pairing/witness lineage across restarts,
explicit recovery review, actual real-source and playback qualification,
and backup/deployment quiesce gates. HDR, Dolby Vision/HDR10+, optional
editorial clocks and normalized DTS final-path terminal receipts remain
separately unqualified for this scope and fail closed; never strip metadata.
Candidate completion does not grant archive eligibility, catalog import or
promotion; physical optical qualification remains separate.
