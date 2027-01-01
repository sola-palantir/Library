# Synthetic protected native candidate qualification

This is a **test-only** qualification harness. It creates one invented 4-second (default) or 20-second (optional live-telemetry mode) 1080p/24fps BT.709 limited-range source including silent PCM, a commentary track, English forced SRT and two invented chapters. It does not accept media paths; no user media, native binaries, credentials, production catalog or Plex data are included. Passing is evidence for this fixture and exact native worker only, not authorization to encode or archive real media, preserve HDR/Dolby Vision on GPU, or activate production.

## Build package from exact Git revision

Run with Python 3.12 or newer and the exact SDK in `global.json`:

```sh
python3 tests/Library.NativeCandidateQualification/package.py \
  --expected-commit "$(git rev-parse HEAD)" \
  --expected-tree "$(git rev-parse 'HEAD^{tree}')" \
  --output /path/to/new/test-packages
```

The packager builds from `git archive` of that commit, not local edits. SDK roll-forward is disabled only in the disposable archive so a preinstalled newer patch cannot silently supersede the pinned SDK; the repository configuration is not changed. It pins the exact commit/tree into a generated managed source file, builds the worker and paired harness, then validates every ZIP manifest entry. The GitHub Actions **Package synthetic native qualification** workflow uses this same script, checks out the actual PR head rather than GitHub's test merge commit and uploads only the ZIP and its whole-package SHA-256 file. This is a disposable CI artifact, never a GitHub Release. Building the package is not a native pass.

## Native Windows test (separate local approval)

On Windows x64, verify the ZIP SHA-256 against its companion `.sha256` file and each extracted file against `manifest.json`. Use PowerShell 7 on .NET 10 or newer, the existing project-local pinned FFmpeg and FFprobe 9.0.2 `bin` tools, an available compatible NVIDIA GPU/driver and an existing isolated local NTFS test parent with >=51 GiB spare. Never use a catalog, Plex, production or media folder. Run only while there is no other qualification encoding job.

```powershell
pwsh -NoProfile -File ./run.ps1 -TestParent C:/isolated/qualifications -ToolsRoot C:/path/to/9.0.2-essentials
```

For the longer fixture that must exhibit positive measured FPS and ETA on both profiles, add `-DurationSeconds 20`. Only 4 or 20 is accepted (96 or 480 expected frames). The original four-second mode retains its existing 64 MiB invented-source cap; the twenty-second fixture has a separate 128 MiB cap. The generator still has a 90-second deadline and the full isolated run a 10-minute deadline.

Tool SHA-256 values, checked by the harness and worker before use:

- `ffmpeg.exe`: `3256173f3f8bffd7df12227c68adf68025edb1832273a9530688a7bb1ed8edec`
- `ffprobe.exe`: `f0d36ecbbdd3bcfac3efa078c96c7271c2e68b3810595552ac3b7f17e9a65c52`

The harness tests wrong approvals/source digest, no-overwrite collision, cancellation and no automatic retry. It performs exactly one CPU RF20 and one GPU NVENC P7/HQ CQ24 candidate encode, sequentially, under the protected worker's existing native resource limits, exclusive reservation, validation and publication gates. Each uses a distinct immutable command, separately approved digest and state/staging root. They must match the same invented source and CPU/GPU frame/copied-stream proofs; both receipts must remain archive-ineligible. No silent fallback. Timings include worker preflight/validation and do not establish real-media throughput or quality.

It creates a fresh uniquely named test directory under the approved test parent. Review `evidence.json` for a pass or `failure.json` for a failed closed gate; both bind the actual source commit/tree and record source hash, phase checks, receipts or failure detail. No originals or production are touched. Retain evidence/manifests and clean up only the generated invented media after reviewing results. A failed or interrupted test must not trigger automatic retries or overwrite retained candidates.

This source is part of Library and distributed under its project license. An extracted package can rebuild its harness with `dotnet build source/Rf20Harness.csproj -c Release` using the packaged worker assemblies; to reproduce those assemblies from source use the Git checkout packager above.

The telemetry qualification verifies the exact preflight frame denominator, monotonically increasing measured frame counts within an invocation, phase/milestone sequence, no FPS/ETA outside encoding, ETA equal to remaining frames divided by measured positive FPS, and 11/11 only for the journal-ready candidate. The CPU's deliberate interrupted validation/publication and recovery calls are separately measured (no false continuous progress, no second encode). The optional twenty-second mode must exhibit a positive mid-encode FPS and ETA for **both** CPU and GPU; the four-second mode may report null rates for a sub-second encoder. Missing rate is not a fabricated ETA. Both modes retain all ten original safety checks. Evidence JSON contains `telemetryChecks`, exact duration, expectedFrames and per-profile snapshots. A telemetry assertion failure retains all candidates and is not success.

## Offline unspecified-color AVC source proof

The separate **invented-source proof** entry point generates conservative AVC
fixtures with omitted/explicit code2 color metadata; it does not encode a
candidate from these sources. It verifies the exact source proof and the
non-executable preview contract. Run only on an isolated NTFS test parent
with the pinned tools and after checking the exact package manifest:

```powershell
pwsh -NoProfile -File ./run-avc-proof.ps1 -TestParent C:/isolated/qualifications -ToolsRoot C:/path/to/9.0.2-essentials
```

A separate **read-only source-specific proof** entry point may be used only
after the invented-source qualification and exact source-specific authorization.
It never selects media automatically, creates a staging file, changes metadata,
or runs an encoder. The invocation JSON must be supplied by the local operator
and contain the already approved exact source SHA-256, current NTFS
observation (bytes, ticks, identity), reviewed stream roles, and explicit
non-overlapping source/state/tool roots. Only one source/library root is
accepted, no staging root. Its filename and media paths are never packaged or
committed. The following is an illustrative **invented** invocation shape;
replace all placeholders with separately verified local values:

```json
{
  "configuration": {
    "stateRoot": "C:\\isolated\\proof-state",
    "roots": [{"id":"source","path":"C:\\invented-source","role":"source"}]
  },
  "review": {
    "source":{"rootId":"source","relativePath":"invented.mkv","observation":{"bytes":123456,"ticks":123456789,"identity":"verified-NTFS-identity"},"sha256":"<64 lowercase hex>"},
    "sourceAssetId":1,"sourceCopyId":1,
    "originalLanguages":["eng"],
    "tracks":[{"index":1,"language":"eng","role":"main"},{"index":2,"language":"eng","role":"subtitle"}],
    "confirmSourceComplete":true
  },
  "toolsRoot":"C:\\isolated\\pinned-tools"
}
```

```powershell
pwsh -NoProfile -File ./run-avc-readonly-proof.ps1 -InvocationJson C:/isolated/review.json -ShowDigest
# After explicit approval of the exact invocation digest and source:
pwsh -NoProfile -File ./run-avc-readonly-proof.ps1 -InvocationJson C:/isolated/review.json -ApprovedInvocationSha256 <approved_digest>
```

`-ShowDigest` reads only the invocation JSON, not media. The approved mode
outputs a JSON proof to stdout; choose an isolated evidence destination if
saving it. The proof includes source SHA/observation, exact package revision,
pinned tool digests, container, whole Annex-B, video packet, decoded frame and
copied-track evidence. It establishes only an admissible limited-range
**signaling** interpretation where the codec's normative default applies;
it never claims known primaries/transfer/matrix or absence of actual HDR
colorimetry. The candidate remains non-executable and non-archive-eligible
until a separate HEVC output proof/worker qualification.

### Independent HEVC output proof (invented-only qualification)

Use the exact artifact provenance and validate the ZIP/file manifest before running:

```powershell
pwsh -NoProfile -File .\run-hevc-proof.ps1 -TestParent 'C:\isolated-existing-NTFS-scratch' -ToolsRoot 'C:\pinned-separate-media-tools'
```

The harness creates one invented 1080p AVC source with silent PCM, an invented forced SRT cue and two chapters, then bounded HEVC output fixtures using pinned FFmpeg/x265. It validates the valid output and rejects fabricated BT.709, full range, missing chapters, absent approval, altered source-proof SHA and altered output SHA. Direct parser tests cover unknown/malformed SEI, HDR10+ registered payloads, Dolby Vision/unknown NALs and malformed container metadata. Generated media remains in the unique isolated test directory for controlled cleanup, not production storage. No existing source is used, and no candidate-worker execution, archive eligibility, publication, catalog, Plex or UI/API activation is implemented.

### Explicit reviewed-PPS v2 source proof

```powershell
pwsh -NoProfile -File .\run-avc-reviewed-pps-proof.ps1 -TestParent 'C:\isolated-existing-NTFS-scratch' -ToolsRoot 'C:\pinned-separate-media-tools'
```

Invented-only dynamic-PPS test. Two generated AVC segments have identical SPS,
different legal weighted prediction PPS values, then are remuxed with silent PCM
and SRT. If the invented CRC-free remux has the exact unique left-siting Colour
pair, a separate same-size fixture copy sets its two fields to unspecified;
original remux and encoded bytes remain untouched. V1 must refuse; explicit v2
must prove both variants, one ordered change and 48 identical active VCL states.
No source path input, encode worker or stage publication is enabled.

Use the separate opt-in `-InitialVariant` switch to run the richer invented
first-in-band PPS qualification. The existing default fixture and evidence
shape are unchanged. The opt-in fixture generates 48 pictures with four
slices each, VBR HRD buffering periods, picture timing and intra-refresh
recovery points. A bounded synthetic-only copy changes *only* the exact avcC
header PPS to the second legal variant (same byte length), while preserving
the first actual in-band PPS and all packet bytes. V1 must refuse; v2 must
bind the changed exact baseline, two ordered transitions and 192 independently
matching active PPS states, with unchanged raw packet, frame timeline and
copied-stream evidence:

```powershell
pwsh -NoProfile -File .\run-avc-reviewed-pps-proof.ps1 -TestParent 'C:\isolated-existing-NTFS-scratch' -ToolsRoot 'C:\pinned-separate-media-tools' -InitialVariant
```

For a separately authorized local read-only source review, use the same bounded
invocation JSON shape as v1 but a **different v2 invocation approval**:

```powershell
pwsh -NoProfile -File .\run-avc-reviewed-pps-readonly-proof.ps1 -InvocationJson 'C:\isolated\review.json' -ShowDigest
pwsh -NoProfile -File .\run-avc-reviewed-pps-readonly-proof.ps1 -InvocationJson 'C:\isolated\review.json' -ApprovedInvocationSha256 '<exact-v2-digest>'
```

The digest includes the explicit v2 algorithm; a v1 approval cannot authorize
this path. It opens the exact approved source read-only only; no output or
candidate approval. Verify exact artifact and generated qualification first.

For the source-v2 **optional editorial clock** policy only, the exact
invocation JSON may include the top-level string field editorialClockPolicy
with value discard-validated-progressive-avc-editorial-clock-v1.
This deliberately authorizes omission of only separately validated editorial
clock metadata; it never permits unsupported clock syntax or unknown
side-data. Use a new ShowDigest invocation and obtain the corresponding
source-specific approval. Existing v1 and default v2 calls remain strict.
The returned v2 proof includes the two independently matching clock semantic
digests/counts and decoded clock count, without creating an output file.

A packaged, separately runnable invented-only fixture is available through
run-avc-reviewed-pps-proof.ps1 -OptionalEditorialClock (same TestParent
and ToolsRoot arguments; mutually exclusive with InitialVariant). The
package contains a fixed compressed generated AVC clip, not any user source.
The harness verifies its exact committed compressed and expanded SHA-256
before creating a fresh isolated copy, checks strict v1 and default v2
refusals plus wrong approval/source identity, then requires the affirmative
read-only proof's exact 48-picture independent clock digest, decoder count
and unchanged source bytes. No candidate encode is performed.


### Protected offline reviewed-PPS candidate worker (invented only)

Run CPU and GPU **separately** with the exact verified artifact, locally pinned
FFmpeg/FFprobe, and isolated existing NTFS scratch (51 GiB minimum free; native
worker preserves 50 GiB plus source capacity). The GPU case requires qualified
hardware; no CPU fallback or silent unqualified NVENC metadata acceptance.

```powershell
pwsh -NoProfile -File .\run-reviewed-pps-candidate.ps1 -TestParent 'C:\isolated-existing-NTFS-scratch' -ToolsRoot 'C:\pinned-separate-media-tools' -Profile CPU
pwsh -NoProfile -File .\run-reviewed-pps-candidate.ps1 -TestParent 'C:\isolated-existing-NTFS-scratch' -ToolsRoot 'C:\pinned-separate-media-tools' -Profile GPU
```

The harness creates its own dynamic-PPS source using the existing invented source
proof harness. It tests an immutable RF20 or NVENC CQ24 command (never user
media), wrong-profile approval, forged source/proof SHA, collision, cancellation,
cross-worker reservations, shared lease, validated-interruption reconciliation,
idempotent completion, and changed retained output refusal. A successful test
deliberately corrupts the generated candidate only *after* validating/reconciling
it to prove no recovery overwrite. Source bytes remain unchanged; a corrupt
candidate is retained for controlled test cleanup. Evidence and all source/output
fixture files live in a unique isolated directory. No catalog/API/UI activation or archive publication is present. The separate local runner below is not used by this invented-only test.

### Local qualification invocation (explicit dual digest approval)

A separate **test-only local runner** invokes the public protected reviewed-PPS
worker, never a service/API, arbitrary FFmpeg command, catalog, archive or
Plex action. First qualify the exact native package with the invented test:

```powershell
pwsh -NoProfile -File .\run-reviewed-pps-local-invocation-test.ps1 -TestParent 'C:\isolated-existing-NTFS-scratch' -ToolsRoot 'C:\pinned-separate-media-tools' -Profile GPU
```

For a separately authorized full-title candidate, prepare a bounded JSON file
outside all source, stage, state and tool directories. The caller must supply
the exact immutable `ReviewedPpsCandidateCommand`, matching previously
qualified source proof and its hash; do not substitute a guessed review,
source observation, algorithm flag, source/proof hash, command or profile.
The JSON has these fields (placeholders, not an executable example):

```text
{
  "configuration": {
    "stateRoot": "<fresh dedicated absolute NTFS state directory>",
    "roots": [
      { "id": "<exact source root ID>", "path": "<existing absolute local source directory>", "role": "source" },
      { "id": "<exact target root ID>", "path": "<fresh empty absolute NTFS staging directory>", "role": "staging" }
    ]
  },
  "command": <exact locally reviewed ReviewedPpsCandidateCommand>,
  "toolsRoot": "<existing separate absolute pinned FFmpeg/FFprobe directory>"
}
```

A library source root may have role `library`; it remains read-only. The
state/stage roots must be existing and empty, no archive or live catalog.
Source, stage, state and tools may not overlap, including physical Windows
path aliases. Verify package SHA-256 and manifest first. Digest preview reads
only the invocation JSON and returns the exact review, command digest and
invocation digest (raw JSON bytes, canonical invocation file path, package
commit/tree and command digest). Unknown/duplicate JSON fields and unsafe
paths are refused.

```powershell
pwsh -NoProfile -File .\run-reviewed-pps-local-invocation.ps1 -InvocationJson 'C:\isolated\candidate.json' -ShowDigest
pwsh -NoProfile -File .\run-reviewed-pps-local-invocation.ps1 -InvocationJson 'C:\isolated\candidate.json' -ApprovedInvocationSha256 '<reviewed invocation SHA-256>' -ApprovedCommandSha256 '<reviewed command SHA-256>'
```

Keep the immutable invocation and **both independently reviewed** SHA-256
values. Never pipe freshly computed digest output automatically into Run.
Revised JSON (even formatting), path, package provenance, workflow flags,
source identity/review, proof, profile or configuration requires a new
preview and approval. Digests are integrity binding, not authentication:
this is a trusted local operator only. Approval mismatch refuses before any
media, state, staging or tool access. The protected worker then revalidates
the source, proof, pinned tools, resource limits, locks, output preservation
and no-overwrite publication; there is no fallback or metadata stripping
workaround. Rate-limited JSON progress is written to stderr and a complete
candidate-only receipt to stdout (only final candidate-ready means 11/11).
The caller may redirect to an isolated log and retain the native journal.
Cancellation is best effort through console interrupt and a twelve-hour
deadline. Failed or interrupted work is retained for review; this one-off
runner refuses any nonempty state/stage and does not auto retry or reconcile.
No live catalog, archive, originals, Plex or production changes.


For the optional editorial-clock GPU case, independently qualify the distinct fixed
invented 1920×1080, 48-frame, two-GOP clock fixture through the actual local invocation before
authorizing user media:

```powershell
pwsh -NoProfile -File .\run-reviewed-pps-local-invocation-test.ps1 -TestParent 'C:\isolated-existing-NTFS-scratch' -ToolsRoot 'C:\pinned-separate-media-tools' -Profile GPU -OptionalEditorialClock
```

Only the separately reviewed `command.sourceReview.editorialClockPolicy`
of exactly `discard-validated-progressive-avc-editorial-clock-v1` with the
GPU profile authorizes this narrow optional-clock disposition. Default
CPU/GPU invocations keep strict clock rejection; adding or removing this
policy changes the command and invocation approvals. The final runner
receipt identifies the approved disposition and contains the independently
matching source clock proofs, source decoded count and output proof (no
editorial clock frames). Original media preservation, exact timestamps,
copied track evidence, HDR/unknown metadata and all other candidate gates
remain unchanged. No CPU optional-clock candidate is qualified by this
runner.


The 128×72 optional-clock source-only proof fixture remains intentionally
small and is never used for NVENC. The separate 1080p fixture is fully
generated, bundled as exact deterministic gzip parts in the repository and
reassembled only after chunk-count, size and full SHA-256 verification.
The native source proof then checks the committed expanded SHA-256,
dimensions and exact independent editorial-clock semantic digest; the
candidate still has the original source-size ceiling and all output gates.

### Retained reviewed-PPS HEVC mismatch diagnosis (read-only)

This separate local diagnostic explains the exact verifier's compound mismatch
without rerunning an encoder, creating a candidate/receipt, reconciling a
reservation, altering state, or deciding archive eligibility. It is not a full
verification (does not run the final decode gate). Even an empty mismatch list
does not approve any candidate. A malformed stream or an unqualified parser/
inventory condition still fails closed before the compound comparison.

Prepare bounded JSON outside the reviewed roots:

```text
{
  "configuration": {
    "stateRoot": "<existing separate local state directory; never written>",
    "roots": [
      { "id": "<exact source rootId>", "path": "<source directory>", "role": "source" },
      { "id": "<exact partial rootId>", "path": "<retained staging directory>", "role": "staging" }
    ]
  },
  "review": {
    "algorithm": "hevc-reviewed-pps-readonly-mismatch-diagnostic-v1",
    "sourceReview": <the exact original AvcReviewedPpsSourceReview>,
    "sourceProofSha256": "<previously approved source proof SHA-256>",
    "candidate": <exact WorkerSource observation and SHA-256 of retained .mkv.partial>
  },
  "sourceProof": <the previously approved full AvcReviewedPpsSourceProof>,
  "toolsRoot": "<separate pinned FFmpeg/FFprobe directory>"
}
```

Retain approved source proof and candidate hashes independently. The preview
reads only the invocation JSON, binds its raw bytes/path, package provenance and
review digest, and returns the exact review and roots to inspect. No media
access until exact approvals match:

```powershell
pwsh -NoProfile -File .\run-hevc-mismatch-diagnostic.ps1 -InvocationJson 'C:\isolated\diagnostic.json' -ShowDigest
pwsh -NoProfile -File .\run-hevc-mismatch-diagnostic.ps1 -InvocationJson 'C:\isolated\diagnostic.json' -ApprovedInvocationSha256 '<reviewed invocation>' -ApprovedReviewSha256 '<reviewed digest>' -ApprovedSourceProofSha256 '<prior approved source proof>'
```

The inspector pins both files read-only, checks exact identities and complete
SHA-256 before and after inspection, and requires pinned tools. It collects the
same direct container, independent Annex-B, inventory, FFprobe decoded-frame,
video packet, and copied-stream evidence as the ordinary output verifier, then
reports each failed compound predicate and the complete evidence records for
local comparison. Phase messages go to stderr; JSON diagnostic goes to stdout.
No original or partial is modified, deleted, published, or marked verified.


Before approving a retained real-media diagnostic with a new exact package,
qualify the separate invented fixture:

```powershell
pwsh -NoProfile -File .\run-hevc-mismatch-diagnostic-test.ps1 -TestParent 'C:\isolated-existing-NTFS-scratch' -ToolsRoot 'C:\pinned-separate-media-tools' -Profile CPU
```

It creates a verified invented candidate using the existing local qualification
entry point, copies only that invented output into an independently observed
isolated retained partial, then diagnoses exact matching evidence, three stale
approval refusals and an explicitly synthetic changed expected copied-packet
hash. Both diagnostic invocations must return no executable/archive receipt
and leave the complete invented fixture trees, stage and state unchanged.

### DTS duration-only retained-output diagnosis (separate read-only proof)

Only after the exact approved source proof and strict HEVC mismatch diagnostic
exist, create a canonical bounded invocation JSON with `configuration`,
`review` (policy `diagnostic-dts-hdma-matroska-default-duration-v1`, original
and candidate WorkerSource, sourceProofSha256, diagnosticSha256, pinned tool
hashes, source/candidate stream indexes and raw TrackNumbers), `strictReview`,
`sourceProof`, `diagnostic`, and `toolsRoot`. The candidate must remain an
explicit retained .mkv.partial; all roots and invocation path must be distinct.

    ./run-dts-duration-diagnostic.ps1 -InvocationJson <absolute-json> -ShowDigest
    ./run-dts-duration-diagnostic.ps1 -InvocationJson <absolute-json> -ApprovedInvocationSha256 <sha> -ApprovedReviewSha256 <sha> -ApprovedSourceProofSha256 <sha> -ApprovedDiagnosticSha256 <strict-diagnostic-sha>

Preview reads JSON only. Run pins and rehashes source/candidate and tools,
validates exact earlier approved receipts and strict mismatch predicates,
re-probes inventory and raw metadata, decodes and compares all selected DTS
audio packet/frame evidence in bounded streaming channels. It never encodes,
renames, writes media, publishes, returns executable status or marks archive
eligible. Source/candidate byte hashes and original raw packet digests remain
distinct. No native qualification claimed by package compilation.


### Retained reviewed-PPS full requalification (read-only, no promotion)

For a new individually approved candidate job the command may supply
`dtsDurationPolicy` only as the exact value
`diagnostic-dts-hdma-matroska-default-duration-v1`. Null/default stays strict
and opt-in requires a new exact command digest; a strict successful output
does not need or acquire normalization evidence. The native local invocation
invented tests verify invalid/changed policy approvals, preserve the existing
strict CPU/GPU checks, and require no normalization proof for the PCM fixture.
The normalization comparator's invented row tests must be byte-identical to
the independently qualified pairwise proof, including strict raw digests. No
generated DTS-HD MA native positive is claimed (pinned FFmpeg only creates DTS
core), and no generic duration tolerance is authorized.

A separate retained-output review can requalify the exact **historical**
strict command's unvalidated partial read-only: the prior command remains
unchanged, the existing isolated historical state directory must hold the
original intent and existing worker lock, and validated/completed/final
output must be absent. Pin both these state files read-only, blocking a
concurrent worker without creating or writing a lease. Fresh independently
pinned source and output proofs, exact sequential normalization evidence
equal to the prior approved diagnostic, and full output decode plus final
source/candidate/tool/journal checks are mandatory. This returns evidence
only: never WorkerResult, candidate-ready, encode, retry, rename, publication,
archive, live catalog or Plex action.

Prepare bounded strict JSON outside media/state/tool roots:

```text
{
  "configuration": {
    "stateRoot": "<original historical isolated state directory>",
    "roots": [
      { "id": "<exact source rootId>", "path": "<existing source directory>", "role": "source" },
      { "id": "<exact retained stage rootId>", "path": "<historical stage directory>", "role": "staging" }
    ]
  },
  "review": {
    "algorithm": "reviewed-pps-retained-readonly-dts-requalification-v1",
    "historicalCommand": <exact original strict ReviewedPpsCandidateCommand, unchanged>,
    "historicalCommandSha256": "<exact original approved command digest>",
    "candidate": <exact observed retained WorkerSource with .mkv.partial path, observation and SHA>,
    "sourceProofSha256": "<exact previously approved source proof digest>",
    "strictDiagnosticSha256": "<exact approved retained HEVC strict diagnostic digest>",
    "dtsNormalizationSha256": "<exact approved prior DTS diagnostic digest>",
    "dtsDurationPolicy": "diagnostic-dts-hdma-matroska-default-duration-v1"
  },
  "sourceProof": <exact prior non-executable AvcReviewedPpsSourceProof>,
  "strictDiagnostic": <exact prior non-executable HevcReviewedPpsDiagnosticEvidence>,
  "dtsNormalization": <exact prior non-executable DtsDurationDiagnostic>,
  "toolsRoot": "<existing separate pinned tools root>"
}
```

Verify exact package checksum and manifest, independently preserve the
previous command/source/diagnostic/DTS digests, then inspect the digest-only
preview and approve all six exact values. The entry point never accepts an
arbitrarily refreshed approval without the existing exact historical intent
and independently matching prior evidence.

```powershell
pwsh -NoProfile -File .\run-reviewed-pps-retained-requalification.ps1 -InvocationJson 'C:\isolated\retained-review.json' -ShowDigest
pwsh -NoProfile -File .\run-reviewed-pps-retained-requalification.ps1 -InvocationJson 'C:\isolated\retained-review.json' -ApprovedInvocationSha256 '<new invocation>' -ApprovedReviewSha256 '<new review>' -ApprovedHistoricalCommandSha256 '<prior command>' -ApprovedSourceProofSha256 '<prior source proof>' -ApprovedStrictDiagnosticSha256 '<prior HEVC diagnostic>' -ApprovedDtsNormalizationSha256 '<prior DTS proof>'
```

The result has FullDecodePerformed true only after all gates; both
Executable and ArchiveEligible remain false. Keep the result and existing
partial/state for a separately authorized, separately qualified promotion
decision. This runner cannot publish even a fully requalified candidate.

## Isolated native signed receipt roundtrip (invented media only)

The exact tracked package also includes `receipt-roundtrip/NativeReceiptQualification.exe`
and its self-contained win-x64 .NET 10, ASP.NET Core 10 and SQLite runtime files
(no system .NET installation or API host required). The entire private runtime
is included in the qualification package and every file is manifest-hashed.
Verify the ZIP SHA-256 and every manifest member before use. Run only with an explicitly isolated existing
local NTFS test parent (at least 51 GiB free) and the exact pinned native tools
root, separate from any actual library, production state or media folder:

```powershell
.\receipt-roundtrip\NativeReceiptQualification.exe 'C:\Qualified-Synthetic-Receipt-Scratch' 'C:\Pinned-Native-Media-Tools' CPU
```

Choose `GPU` explicitly for the generated NVENC fixture; default is CPU. The
console generates its own 48-frame reviewed-PPS AVC/PCM/SRT input, verifies the
source, claims a freshly admitted local SQLite queue entry, executes exactly one
protected local full-title candidate, and observes real native initial/final
progress. It creates an ephemeral P-256 signing key in memory and native
read-only re-verification exports a bounded signed receipt. Assertions require
bad-signature refusal, actual torn-journal-marker refusal, single-use replay
refusal, exact durable review-required quarantine after reopening SQLite, active
slot retention, and unchanged source/candidate/journal file hashes. The receipt
does not grant archive eligibility, successful job completion, slot release,
external authentication or production activation.

Keep `receipt-roundtrip-evidence.json`, `signed-receipt.json` and any failure
JSON in the generated fixture folder. All media is invented and isolated;
failure retains all evidence and does not automatically retry. Never supply
a real title path, application data directory, Plex directory or production
state root. The package optionally includes source under
`receipt-roundtrip-source/`; it is not a separate production installer.

### Explicit isolated terminal qualification mode

```powershell
.\receipt-roundtrip\NativeReceiptQualification.exe 'C:\Qualified-Synthetic-Receipt-Scratch' 'C:\Pinned-Native-Media-Tools' CPU TERMINAL
```

Use `GPU TERMINAL` for the same isolated generated NVENC case. The fourth
argument is mandatory to opt into candidate-only terminal qualification; the
legacy invocation above still uses quarantine and retains the active slot.
This explicit mode creates separate sibling controller SQLite and admin
witness directories in the invented fixture folder, provisions exact fixture
pairing and authorization digests, and uses an ephemeral native signer whose
private key is never exported. It accepts the full read-only reverified signed
receipt only after all exact binding checks, records `candidate-completed`
with both archive/execute flags false, and releases only the singleton active
slot. Source, copy, physical file, job, approval and staging reservations stay
permanent. The harness verifies persisted exact signed receipt bytes/digest and
external witness across reopen, refuses a replay and duplicate source admission,
and claims a second independently observed invented source with fresh exact
reviewed PPS proof, without starting a second encode. The first source,
candidate and journals must remain byte-for-byte unchanged.

This is an isolated qualification fixture, not production authentication,
installed-worker key custody, an archive result, a scheduler, an HTTP/API route,
or permission to use actual library media. The external witness deliberately
fails closed on interrupted/rollback state and is not a backup or recovery
mechanism. Keep all generated evidence, controller state and separate witness;
never retry by resetting a real queue or replacing witness state.

### Completed normalized DTS final-path inspection (not terminal qualification)

The read-only inspector accepts only an independently approved canonical
reviewed-PPS invocation whose immutable command opts into
`diagnostic-dts-hdma-matroska-default-duration-v1`. A genuine already-completed
journal must exist: exact intent, identical validated/completed records and
the deterministic final staging file, with no retained partial or torn journal.
The existing pinned source, tool, lock, invocation, journal and final handles
remain read-only throughout. A fresh native whole-title source/output proof,
the exact sole DTS copied-digest discrepancy with independently established
raw Matroska metadata and packet/sample/timestamp evidence, complete decoding,
and final hash/identity rechecks are required. The narrow comparison recomputes
both path-specific strict diagnostic and review hashes, then allows only those
path-dependent fields to differ. Neither raw packet digest is replaced.

From an exact verified package first run:

```powershell
.\run-reviewed-pps-completed-dts-inspection.ps1 -InvocationJson $invocation -ShowDigest
```

After explicit independent review of this exact invocation/command and
provenance, pass the two lowercase SHA-256 digests as
`-ApprovedInvocationSha256` and `-ApprovedCommandSha256`. This emits only
non-executable, non-archive-eligible read-only evidence, never a signed worker
receipt, result admission, retry, rename, promotion, or slot release.

A previously retained `.mkv.partial` from an unsuccessful strict command
is **not** an already-completed normalized final. Do not supply an invented
completed journal, rewrite the historical command, move the retained file,
or infer actual final-path readiness from structural equivalence tests.
Existing retained forensic read-only requalification stays separate.
The installed FFmpeg DCA encoder produces DTS core, not DTS-HD MA; generated
packet/frame structural tests therefore do not establish native DTS-HD MA
output qualification. Normalized signed receipt export and terminal admission
remain explicitly refused pending an actual independently approved completed
normalized final-path native qualification.


The existing self-contained receipt-roundtrip console also supports the
generated-only `DISPATCH-CANCEL-REPROOF` mode. It uses the same actual private
worker and controller; the callback following the **first independently
authenticated and durably witnessed actual receipt phase** requests
cancellation at that exact current revision, without timers, fake native
progress or slowing the encoder. The signed stop disposition must preserve
the original source, completed staging candidate and all native journals,
retain the active slot and refuse any terminal receipt. This is distinct
from cancellation before native result and does not exercise actual media.


### Abandoned opted-in DTS verification recovery (read-only)

This distinct offline recovery path handles an **actual already-approved**
reviewed-PPS candidate whose native worker disappeared after reserving and
writing the deterministic .mkv.partial, before its validated/completed journal
exists. Do not emulate a historical strict command, reconstruct missing
journals, rerun FFmpeg encoding, rename the partial, or invoke the completed
final-path inspector. Only the actual historical command with the explicitly
approved diagnostic-dts-hdma-matroska-default-duration-v1 policy is eligible,
and the actual sole normalized DTS discrepancy must be proven independently.
Unknown or conflicting metadata fails closed. The previous strict historical
retained diagnostic entry remains unchanged.

Use the new exact manifest-verified native qualification artifact and pinned
Windows-local tools. Retain the old invocation (exact bytes), genuine
candidate-intent.json, existing media-worker.lock, original source, partial,
and any earlier retained candidates. Confirm no active worker; recovery also
holds the original lock exclusively, existing read-only, throughout proof.
It refuses missing, active, torn, validated/completed or ambiguous final state.
Do not use a live catalog or Plex. An original worker interruption is not a
completed result, even if all candidate bytes seem present.

Construct a canonical AbandonedReviewedPpsRecoveryHarness.Invocation with:

- exact original WindowsWorkerConfiguration and toolsRoot (same physical source,
  stage and state roots and opaque roles, not a new historical journal);
- review algorithm reviewed-pps-abandoned-readonly-dts-recovery-v1, original
  historicalInvocationPath, historicalInstallationCommit and historicalInstallationTree
  from the **actual prior package**, historicalInvocationBytesSha256,
  historicalInvocationSha256, historicalCommandSha256 and genuine intentSha256;
  intent must be canonical and byte-identical to the reviewed command;
- historicalCommand from the exact original invocation including all actual
  previously opted-in optional editorial-clock and DTS duration policies,
  source identity/hash, tracks, profile and job ID;
- candidate as the actual deterministic historical partial WorkerSource
  (existing opaque staging root, exact relative path, fresh single-link
  native observation and complete SHA-256 of the retained file under read-only
  Scope). Do not substitute a prior candidate's file identity, regardless
  of matched content hashes;
- original approved sourceProofSha256 and exact typed complete SourceProof
  from the historical reviewed source evidence. The verifier independently
  recomputes it on the held source handle.

Write the new recovery JSON with canonical ExecutionContract.Serialize UTF-8,
no BOM or trailing newline, using CreateNew in a fresh separate request
directory outside all historical source/stage/state/tools/installation roots.

For an explicit read-only preflight, obtain the exact retained partial identity
only from the actual approved file:

```powershell
# Load the three DLLs from the new exact verified native package.
foreach($file in @('Library.Execution.dll','Library.Companion.dll','Rf20Harness.dll')){
  [Reflection.Assembly]::LoadFrom((Join-Path $package $file)) | Out-Null
}
# $config, $command and $historicalInvocationPath are the exact original data,
# independently reviewed; do not change original JSON or any worker files.
$stageRoot = $config.Roots | Where-Object Id -CEQ $command.TargetRootId
$name = [Library.Execution.ReviewedPpsCandidateContract]::Destination($command) + '.partial'
$scope = [Library.Companion.Scope]::new($stageRoot.Path)
try {
    $read = $scope.Read($name)
    try {
        $observed = [Library.Companion.WindowsPublication]::Observe($read,$true)
        $sha = [Convert]::ToHexStringLower([Security.Cryptography.SHA256]::HashData($read))
        if(-not $observed.Equals([Library.Companion.WindowsPublication]::Observe($read,$true))){throw 'Partial changed'}
        $candidate = [Library.Execution.WorkerSource]::new($stageRoot.Id,$name,$observed,$sha)
    } finally { $read.Dispose() }
} finally { $scope.Dispose() }
```

Use the exact old historical installation/command/invocation values already
recorded during original approval, not the new recovery artifact values.
The new review binds the independently observed genuine intent hash and
the exact partial SHA. The new wrapper uses the new package provenance.
The old intent hash, actual historical command digest and recorded command
approval must all match. Do not infer, fabricate or alter any missing value.

Digest-only inspection (opens only new recovery invocation JSON, never
historical/source/stage/state/tool roots):

```powershell
pwsh -NoProfile -File .\run-reviewed-pps-abandoned-verification.ps1 `
  -InvocationJson '<absolute fresh recovery request JSON>' -ShowDigest
```

Review the returned new invocation/review SHA, historical invocation/command
SHA, source proof SHA, candidate SHA and exact review/configuration.
The raw new JSON and exact new package commit/tree are bound by this digest.
Only after separate explicit approval supply all six SHA-256 values.

For durable local execution use the **supervised** entry below rather than
depending on transient remote terminal lifetime. It is a fixed local child
runner, not an installer/background service. First verify the entire ZIP
and manifest, independently record SHA-256 of manifest.json, and prepare a
fresh empty existing NTFS evidence directory physically disjoint from both
invocation directories, media, stage/state, tools and package. Execute in an
operator-owned persistent local process. If a remotely controlled shell is
known to kill its entire child process tree when the session closes, use a
locally launched persistent Windows process or explicitly administrator-approved
one-time scheduled task; the repository does not register a task, install
software, persist credentials or guarantee OS survival.

```powershell
pwsh -NoProfile -File .\run-reviewed-pps-abandoned-supervised.ps1 `
  -InvocationJson '<absolute recovery request JSON>' `
  -EvidenceDirectory '<fresh existing isolated evidence directory>' `
  -ApprovedManifestSha256 '<independently verified manifest SHA>' `
  -ApprovedInvocationSha256 '<approved new invocation SHA>' `
  -ApprovedReviewSha256 '<approved new review SHA>' `
  -ApprovedHistoricalInvocationSha256 '<actual historical approval SHA>' `
  -ApprovedHistoricalCommandSha256 '<actual historical command SHA>' `
  -ApprovedSourceProofSha256 '<approved source proof SHA>' `
  -ApprovedCandidateSha256 '<fresh retained partial SHA>'
```

The wrapper uses one exact fixed child CLI; it pins the approved manifest,
fixed package files and invocation, writes new launch.json before spawn and
child.json with actual child PID after spawn. It captures at most 2 MiB raw
stdout.json and 256 KiB stderr.log in the isolated evidence folder. Inspect
the phase log while running; phase is truthful, not a fabricated percentage
or ETA. It retains the 12-hour native limit (wrapper adds at most two minutes
for process startup/drain), cooperatively cancels/terminates only that child
tree on timeout/refusal, and never retries. A missing exit.json, nonzero
exit code or completed=false is **not** verified output regardless of log or
partial contents. No exit marker is manufactured if the process disappears.

Successful exit.json requires observed zero exit + both drained streams +
the complete actual digest-bound read-only evidence and full decode;
it records child exit, stdout/stderr lengths+SHA and exact recovery evidence
SHA. Independently inspect stdout evidence (algorithm as above, source/candidate
identities, original intent digests, fresh source and output proofs, actual
non-null DTS normalization SHA). Every terminalReceiptEligible, executable
and archiveEligible flag must remain false, with fullDecodePerformed=true
only for actual proof success. Verify the original invocation, old intent,
lock, retained partial, source and earlier retained candidate hashes/observations
remain unchanged. This cannot create a validated/completed journal or prove
the final .mkv path. It is evidence only; any future promotion/repair of
an abandoned candidate requires a separate explicitly tested and approved
recovery protocol, not a rename or fabricated journal.

Generated native refusal qualification deliberately interrupts the real native
worker immediately after finalized encoded partial and before independent
verification, using invented PCM/SRT source. It exercises exact historical
intent, active lock, malformed and ambiguous marker refusals, and no mutation;
it must refuse the full evidence result because the invented PCM has no
genuine DTS-HD MA mismatch. That is not a positive DTS qualification. Do
not fabricate DTS samples or treat invented refusal as successful recovery.


### Complete an independently verified abandoned candidate (staging only)

This separate operator-approved transition consumes the **actual completed
read-only recovery evidence** from the previous section. It is not a replay
of the original encode. The input must include the exact approved prior
AbandonedReviewedPpsRecoveryEvidence, not a diagnostic claim, a hand-written
worker result, or a different copy with similar media content.

The native transition is intentionally restricted to the original explicit
DTS normalization reviewed-PPS command. It holds the original existing
worker lease exclusively and pins the original source, real historical
invocation and original immutable intent. It opens the exact existing
partial as a native exclusive reservation (no candidate creation, no writes
to media bytes), recomputes the full source, output, precisely permitted
DTS discrepancy and full native decode proofs, and requires its resulting
read-only recovery evidence digest to equal the independently approved
prior evidence exactly. Only then may it record distinct recovery lineage
and publish the existing reservation to its deterministic final stage
name using the native atomic **no-overwrite** rename.

The old worker intent remains byte-for-byte unchanged; the original missing
worker validated/completed journals must stay missing. Instead the operation
writes only these new, typed, deterministic recovery markers in the old
isolated state root:

- reviewed-pps-<job ID>.recovery-intent.json
- reviewed-pps-<job ID>.recovery-verified.json
- reviewed-pps-<job ID>.recovery-completed.json

The second marker binds the actual fresh partial proof; it must be durable
before publication. After rename the native verifier independently opens
the exact final path read-only, checks the same source/candidate bytes and
identities, repeats full proof including DTS normalization and full decode,
and uses the exact final-path equivalence comparator to compare against
the verified partial (only dependent path-specific identifiers may differ).
Only then may it write the recovery completion evidence. It contains
recovered origin and exact prior/fresh/source/candidate/final proof digests;
the original encoder's peak-memory or throughput data is **unknown** and
not invented. This is genuine offline staged completion, **not** an ordinary
native encoder result, signed managed terminal receipt, catalog import,
production eligibility, archive approval or a source replacement.

#### Prepare a distinct exact completion approval

Use the exact new manifest-verified qualification artifact. Preserve the
historical invocation, the source, the approved PR30 supervised recovery
launch/child/exit/stdout records, and the old intent. Verify the prior
actual recovery returned a real zero exit, completed=true, its recorded
stdout/stderr hashes match, and fullDecodePerformed=true with all authority
flags false. Recompute the exact typed evidence SHA against the approved
PR30 digest. The prior evidence must be genuine and individually approved,
not fabricated from similar checks.

Create a canonical AbandonedReviewedPpsCompletionHarness.Invocation in
a fresh separate request directory, outside the old source, stage, state,
tools and historical invocation folders. Use actual prior approved values
and typed .NET JSON serialization; no user media is copied.

```powershell
# Load the exact new manifest-verified package DLLs first (same as above).
# $priorRecovery contains the actual typed recovery record from approved PR30
# stdout evidence; $approvedRecoveryEvidenceSha256 is its independently
# approved exact canonical digest, not a computed "approval" after editing.
# $oldInvocation contains the actual historical typed original invocation.
$review = [Library.Companion.AbandonedReviewedPpsCompletionReview]::new(
    [Library.Companion.AbandonedReviewedPpsCompletionPolicy]::Algorithm,
    $priorRecovery.Review,$approvedRecoveryEvidenceSha256,$true)
# Validate the exact review/proof shape; this does not authorize execution.
$inv = [AbandonedReviewedPpsCompletionHarness+Invocation]::new(
    $oldInvocation.Configuration,$review,$priorRecovery,$oldInvocation.ToolsRoot)
$json = [Text.Json.JsonSerializer]::Serialize($inv,$inv.GetType(),
    [Library.Execution.ExecutionContract]::Json)
# $request is a fresh canonical absolute request JSON path; never overwrite.
$stream = [IO.FileStream]::new($request,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
try { $stream.Write([Text.Encoding]::UTF8.GetBytes($json)); $stream.Flush($true) }
finally { $stream.Dispose() }
```

Digest-only preview reads only this new request, without opening historical
roots, source, partial or the prior historical invocation file:

```powershell
pwsh -NoProfile -File .\run-reviewed-pps-abandoned-completion.ps1 `
  -InvocationJson $request -ShowDigest
```

Review the entire immutable request, exact historical identities, prior
evidence SHA, new package provenance, new invocation and new review digest.
Then explicitly approve each exact SHA. Choose an existing fresh empty local
NTFS evidence directory physically disjoint from both invocation directories,
source, worker state/stage, tools and package. Use the fixed supervised runner
in a durable local Windows process; the same pinned-log/atomic observed
exit approach as PR30 applies, with a distinct completion disposition.
No automatic Task Scheduler registration, no general command execution,
no retry.

```powershell
pwsh -NoProfile -File .\run-reviewed-pps-abandoned-completion-supervised.ps1 `
  -InvocationJson $request -EvidenceDirectory '<fresh isolated evidence directory>' `
  -ApprovedManifestSha256 '<exact new package manifest SHA>' `
  -ApprovedInvocationSha256 '<exact new completion invocation SHA>' `
  -ApprovedReviewSha256 '<exact new completion review SHA>' `
  -ApprovedHistoricalInvocationSha256 '<exact old historical invocation SHA>' `
  -ApprovedHistoricalCommandSha256 '<exact old command SHA>' `
  -ApprovedSourceProofSha256 '<exact source proof SHA>' `
  -ApprovedCandidateSha256 '<exact retained candidate SHA>' `
  -ApprovedRecoveryEvidenceSha256 '<exact individually approved prior recovery evidence SHA>'
```

The 12-hour native hard limit covers both prepublication and final-path
reproof; supervisor adds two minutes for its bounded process/stream drain.
Observe actual phases and checkpoint names recovery-intent, recovery-verified,
recovery-published and recovery-completed, not fabricated encode progress.
There is no encoding in this operation. Full source/output/DTS/decode proof
may take substantially longer than the original GPU encode.

Confirm observed zero exit, matching pinned stdout/stderr hashes and exact
result SHA, fresh final candidate actual path/identity/hash, and comparison
proof, plus the durable exact recovery-completed marker, no partial and no
legacy fabricated validated/completed worker marker. Independently verify
the source, historical invocation/intent, earlier retained copies, and
staging candidate bytes/identity remain exact. The UI/managed signed terminal
gate intentionally remains closed for recovered DTS-normalized jobs; use
the recovered staging evidence and native final file for isolated review,
not as a source/archival promotion.

#### Explicit reconcile only

If an approved completion is interrupted, stop and preserve every artifact.
Inspect actual stage/state read-only; do not restart encoding or run the
fresh completion command again. Reconciliation is separately approved:
run the same digest-only preview with -Reconcile, producing a **different
immutable invocation digest**; then use the supervised runner with -Reconcile,
exact new approved SHA and a new empty external evidence directory. The
original approval review and prior recovery evidence must still match the
existing genuine recovery markers. Supported exact states are:

- existing recovery intent + retained partial (repeat full proof, no encode);
- verified recovery checkpoint + retained partial (repeat full proof, then
  no-overwrite publish only if unchanged and explicitly reconciled);
- verified recovery checkpoint + exact final path (repeat full final proof
  and compare; publish no media);
- already completed recovery + exact final path (fresh proof and validate
  exact existing marker; no rewrite).

No genuine matching lineage, both/neither partial and final, pre-existing
final without verified checkpoint, any old historical validated or completed
marker, stale/forged record, torn journal, active worker or mismatched
observation/files must refuse. No auto repair/deletion; no historical journal
fabrication. A missing supervised exit never implies safe publication,
and a final file without an actual completed recovery marker is still
review-required. The normal native encode/reconcile path remains strict.

Structural tests exercise fabricated *non-authority* data to check the state
machine and proof binding. Actual generated Windows PCM/SRT qualification
deliberately refuses a false DTS completion before any mutation; no genuine
DTS-HD MA native generated positive is claimed. Actual approved real
recovery-to-completion qualification is separate; do not enable production
or archive workflows on the basis of the generated case.
