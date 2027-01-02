# Library user guide

[Back to README](../README.md) · [Deployment and recovery](deployment.md) · [Technical media policy](media-inspection.md)

Library is designed around a simple rule: **review before execution, verify before trusting a copy, and retain the original**. Treat the catalog, a staged candidate and an independently verified backup as different objects.

## 1. Choose the right mode

| Mode | What is available | What is not available |
| --- | --- | --- |
| Standard Windows package | Catalog, imported metadata/preset review, preferences, catalog exports, software update discovery | Native production pairing, media processing, file-changing jobs and optical execution |
| Separately approved read-only worker session | Limited scan of the authorized sample folder and saved native metadata inspection | Media writes, recursive scans, processing or arbitrary folder access |
| Isolated strict full-title candidate session | One exact approved eligible SDR source, explicit CPU RF20 or GPU CQ24, monitored native candidate creation and staging-only proof | General media queue, HDR/DV authorization, automatic archive/import/deletion |
| Normal Recovery workspace entry | Informational launch guidance for the separate foreground recovery workspace | No recovery execution in the normal catalog; no ordinary catalog services in the dedicated recovery shell |
| Isolated retained-candidate recovery session | One explicitly approved eligible historical DTS duration-normalization lineage: fresh verification or reconcile, no new encode | General retry, ordinary terminal receipt, original replacement, promotion or archive |
| Linux synthetic development fixture | Catalog/copy/disc-planning and UI tests with invented data; invented queue controls | Real media/physical devices or proof of a native encode |

**Preview availability is not authorization.** Candidate jobs is hidden in a standard installation. The integrated Recovery Workspace entry is informational. Its dedicated foreground runner requires the current retained release with the recovery capability, not a normal catalog executor. Native source-specific sessions require the matching verified package and local administrator-prepared exact plan. They run separately from the normal catalog and must not be pointed at real catalog data or an existing production deployment. Use the [managed app instructions](native-candidate-managed-app.md) rather than enabling development flags in an installed copy.

## 2. Install and maintain the standard package

### What you need

- Windows x64 and private local NTFS storage.
- Docker Desktop running Linux containers; the qualified packaged image store is classic `overlay2`. Do not change an existing Docker setting simply to work around a refusal.
- Enough disk space for extracted bundles, retained releases, snapshots and catalog copies.
- An independently trusted ZIP SHA-256 and manifest SHA-256 for the exact unsigned approved preview. No public distribution or Windows signature is claimed.

The installer does not elevate, install dependencies, add background services or modify firewall rules. The standard package does not require an end-user SDK, Git, Node, Python or .NET runtime installation.

### Install once

In PowerShell, compare the downloaded ZIP SHA-256 against the separately obtained trusted value before extracting to a new directory. Use your own paths in these examples; they are not existing user-specific paths.

```powershell
Get-FileHash -LiteralPath 'C:\LibraryDownloads\library-preview.zip' -Algorithm SHA256
# After comparing with the trusted archive hash, extract to a fresh directory.
$bundle = 'C:\LibraryDownloads\library-preview'
$install = 'C:\LibraryData\Library'
$manager = Join-Path $bundle 'manager\Library.Manager.exe'
$manifestHash = '<trusted lowercase SHA-256 of release.json>'
& $manager install $install $bundle $manifestHash
if ($LASTEXITCODE -ne 0) { throw 'Installation failed; retain evidence.' }
```

The parent of the install directory must already exist; the destination itself must not exist. Do not choose an existing media folder, source checkout, unrelated data directory or previous catalog. When ready, open **http://127.0.0.1:5080**. A separate installation can use an explicitly chosen unused localhost port.

### Start, stop, backup and status

```powershell
& $manager status $install
& $manager start $install
& $manager backup $install
& $manager stop $install
```

Keep the approved bundle. Start verifies retained artifacts and readiness; backup temporarily pauses changes and drains work, then stops the API, makes a verified snapshot and restarts the same release. Stop also pauses/drains. After reboot, use `start` explicitly; the preview has no automatic restart policy. Do not bypass the manager by manipulating its containers or volume references.

### Update

Settings → **Software updates** shows the installed version, selected channel and eligible release metadata. Discovery runs at startup and periodically while visible. Preview is the default. Stable is informational until distribution is qualified; development artifacts are excluded. Unverified or unavailable metadata is not proof the installation is current.

The approved offline path works for older managers:

```powershell
$nextBundle = 'C:\LibraryDownloads\library-next-preview'
$nextManager = Join-Path $nextBundle 'manager\Library.Manager.exe'
$nextManifestHash = '<trusted lowercase SHA-256 of next release.json>'
& $nextManager update $install $nextBundle $nextManifestHash
if ($LASTEXITCODE -ne 0) { throw 'Update paused; inspect status.' }
```

Verify the next archive and manifest just as for installation. If an eligible immutable GitHub preview exists, a newer trusted manager can use the Settings handoff: review the exact release and checksum, then run the displayed host command. It requires explicit local approval; browsing does not download/install software.

```powershell
& $manager check-updates $install preview
# Example shape only; copy real version and approved SHA from the UI:
& $manager update-from-github $install preview '<approved preview version>' '<approved ZIP SHA-256>'
```

During an update the coordinator freezes mutations, drains active work, snapshots the cold catalog, clones it to a new candidate volume, migrates the copy and checks compatibility and readiness before resuming. It retains the old release/catalog and recorded backups. No existing media or presets are modified.

### If update is interrupted

```powershell
& $nextManager status $install
& $nextManager recover $install
```

Before the durable `ResumeIntent` boundary the manager can restore the previous release against its untouched catalog. At or after that boundary recovery is forward-only; rollback refuses to rewind newer history. Do not edit journal records, clear pause markers or delete Docker volumes. Preserve failure logs. An incomplete first install has no old catalog: after diagnosing the cause, use a new directory.

### Restore a backup

Backups contain catalog/configuration/journal snapshots, not backed-up media. Preserve both the installation directory and referenced Docker volumes. Same-host snapshots are not disaster recovery. Settings offers standalone SQLite/JSON exports; copy them to an independently protected location.

Create a separate paused restore:

```powershell
$restored = 'C:\LibraryData\LibraryRestored'
$backupId = '<completed backup directory name>'
& $manager restore $install $restored $backupId 5081
Get-Content (Join-Path $restored 'restore-review.json')
```

Review root mappings, unfinished jobs, scheduling, newer actions and physical media/disc history. After that review, acknowledge the exact report:

```powershell
$reviewHash = (Get-FileHash (Join-Path $restored 'restore-review.json') -Algorithm SHA256).Hash.ToLowerInvariant()
& $manager approve-restore $restored $reviewHash
```

Only the separate restored catalog UI starts. Native state remains quarantined; nothing restores original files, repeats a burn, reconnects an old worker or rolls back actual physical activity. See [deployment](deployment.md), [online updates](online-updates.md) and [offline restore](audits-restore.md) for the full recovery contract.

## 3. Catalog and organize

![Fresh normal catalog with no source mounts](screenshots/library-empty-catalog.png)

Open **Library** to browse movies/TV, filter and search; `/` focuses search and Escape closes the selected inspector. Separate records track the title, edition or episode, asset, and physical copy. Multiple identical-looking rows may represent different copies, not duplicates to delete. **Inbox** identifies retained sources. Offline records stay cataloged.

- Select a row to see metadata, location and SHA-256 observations.
- **Edit metadata** supports leave/set/clear, locked fields and revision-bound previews. **Preview changes**, review old/new values, then **Apply catalog changes**. These metadata edits do not rename/move media.
- **Export NFO**, or import NFO into a preview when needed. An imported match or preset is a reference, not trustworthy file evidence.
- **Organize copy** and **Preview copy** show the source, new destination, available space and verification. Only an explicitly qualified file executor can carry out a copy; the standard Windows package disables file-changing jobs. A copy is an independent file, never a source move or replacement. A stale, unready or occupied destination must be reviewed, not overwritten.

If qBittorrent is separately configured, its read-only status/guard helps check completion and mapped paths. Synthetic status is labeled; unconfigured status is not proof a torrent is complete. Seed retention is a review threshold, not a timer that deletes sources. Do not change or delete torrent payloads or hardlinks through a catalog operation. Plex naming previews do not mount a library, publish a candidate to Plex or change a Plex server.

## 4. Review the media and choose tracks

Open **Media review**. Start with **Load synthetic example** to learn the interface without accessing any media. Or import FFprobe JSON or an exported HandBrake JSON preset. Importing does not upload the original file or run an encoder. Imported observations are unverified and corrections remain in page state.

Review:

| Decision | Preservation policy |
| --- | --- |
| Original language | Confirm explicitly; do not guess original from stream order or metadata alone. |
| Audio | Retain English and confirmed original-language main audio; preserve accessibility audio; exclude confirmed commentary only. Retained audio is copy-only, never a fallback transcode. |
| Subtitles | Preserve English normal, forced and SDH separately, including disposition flags and required fonts where applicable. Unknown languages require review. |
| Video | Confirm the primary video and technical metadata. Do not treat unknown color/HDR signaling as absent. |
| Preset | Compare actual settings with policy. RF and CQ are separate controls; arbitrary imported strings are not executed. |

![Built-in synthetic track review and copy-only policy](screenshots/media-tracks.png)

[Detailed synthetic track selection screenshot](screenshots/media-review.png).

**Selection preview ready** means that the track review is usable, not that processing is approved or that playback is proven.

### Optional read-only Windows inspection

A separate local authorization is required. Follow [Connect / Disconnect](read-only-connection.md) for approval and credential setup. After the approved companion is manually started:

1. Open **Add sample folder** or **Media review** and **Connect Windows worker**.
2. Review the exact folder and expiry; confirm **Connect within this approved folder and expiry**, then **Connect read-only**.
3. When connected select **Add folder and scan read-only**. Only the top-level eight supported MKV/MP4/M4V/WebM files in the approved folder are eligible for this preview. Another folder requires new authorization.
4. Choose a catalog file and **Inspect read-only** to review the saved observation.
5. **Cancel scan** stops one scan; **Disconnect and cancel scans** ends the session. **Forget access** revokes the remembered authorization after confirmation.

Connections last at most one hour, bounded by the at-most-seven-day remembered authorization. Reconnect/restart does not extend access. API restart invalidates active connections; no automatic scan resume. If contact is lost or a request times out, refresh status before acting again. Saved reviews are available offline. The browser does not launch the read-only companion; no media hash, full decode or playback claim follows from a metadata scan.

## 5. Create a candidate (explicit isolated workflow only)

The strict candidate route processes one administrator-reviewed eligible 1080p AVC/MKV SDR source with proven limited-range/unspecified color semantics, not an arbitrary title or HDR input. It uses exact source identity, whole-file SHA-256, source proof, stream-map review, command and profile; root separation, tool binaries, package provenance and approval expiry are rechecked at native execution.

### Choose a supported staging folder

For the installed ordinary candidate wizard, choose an existing local NTFS
staging parent no more than **78 UTF-16 characters** long, for example a
`LibraryStage` folder directly under your user profile. The wizard projects
the longest temporary journal and candidate file paths for both CPU and GPU
profiles before source-proof or plan approval. They must fit the current
259-character native Windows path limit; a longer selection is refused with
instructions to select a shorter parent. The candidate's source and pinned
FFmpeg tool paths must also fit this limit. No existing files are moved,
renamed, or shortened automatically, and no Windows settings are changed.
Retain any previous incomplete evidence unchanged. Recovery completion also
checks the exact retained staging/state journal path budget before writing any
new recovery lineage.

### Choose CPU or GPU

| | CPU Archive RF20 | GPU Fast CQ24 |
| --- | --- | --- |
| Codec/encoder | HEVC / x265 | HEVC / NVIDIA NVENC |
| Profile | RF 20 | CQ 24, P7 / HQ / VBR |
| Tradeoff | Usually slower; favor compression/archival quality | Usually faster; output size and quality vary |
| Platform | Qualified Windows package and native tools | Same, plus compatible NVIDIA hardware/driver/encoder |

Neither number is a direct comparison of quality. Compare actual file size, motion, grain, detail, audio, subtitles and seeking. There are no promised savings or FPS. HDR10+ or Dolby Vision calls for a separately reviewed and qualified CPU preservation route; do not use the ordinary strict candidate workflow for HDR/DV or unknown metadata. A detected dynamic-HDR track is not permission to strip it. Editorial-clock metadata may be optional only in its separately reviewed source-bound policy; the ordinary strict managed scope refuses optional clock and DTS normalization policies.

### Prepare and start

Have a trusted administrator use the exact package and approved source-proof procedure in the [managed app guide](native-candidate-managed-app.md#explicit-administrator-reviewed-strict-full-title-scope). The plan is prepared outside the browser, independently reviewed and loaded into a fresh isolated localhost API session. No arbitrary paths or encoder commands can be supplied from the UI. Review the displayed profile, source, command/proof digest and expiry before starting.

When the **Candidate jobs** tab is available, select **Start approved candidate** for that exact plan. A durable claim is recorded before the Manager starts the pinned Companion through a private authenticated channel. No general worker is paired. The worker creates a new owned staging file, independently verifies frames, timing, copied tracks, metadata, decode and file identity, and accepts only an authenticated result with clean process completion.

### Monitor and control

![Actual UI with explicitly invented candidate queue progress](screenshots/candidate-jobs.png)

*The screenshot shows the invented qualification queue; its example FPS, ETA and frame counts are simulated, not native benchmarks.*

- **Queued / paused:** Pause holds a queued candidate before native execution; Resume returns it to queued. Start is a distinct action. Cancel before claim does not start an encoder.
- **Running:** the card reports genuine observed phase/frame count/FPS/encode ETA when available. A progress bar refers to measured encode progress, not the remaining duration of hashing, decoding or validation. Observations may be stale or missing; verification is not a fake percentage.
- **Request cancel:** active work cannot safely pause/resume. Cancellation is cooperative and pending until disposition is confirmed. A disconnect, late result or unconfirmed stop requires review; it never releases uncertain reservations or automatically retries.
- **Candidate completed:** only an accepted, verified staging candidate. This is not a normal imported library copy, an archive-ready copy, a physical disc, a replacement or deletion request.

The standard Jobs workspace is separate: it shows actual operation phases or files, supports queued pause/resume where permitted, and may allow explicit retries of eligible ordinary jobs. Candidate jobs and retained recovery instead deliberately prohibit generic retries after uncertain start.

### Quality review before any further proposal

Inspect the staged output independently against the source without altering either:
- Check length, start/end, seeking, multiple light/dark/motion/grain scenes, and picture framing.
- Listen to main/original and retained English/accessibility audio where applicable; check synchronization and channel routing.
- Test English normal, forced and SDH subtitles. Confirm chapters and intended client behavior.
- For independently qualified HDR/DV work, confirm actual dynamic metadata and HDR display behavior; ordinary SDR success does not establish this.
- Record output size, software/device versions and Direct Play/Direct Stream/Transcode when using a separately authorized Plex test library. Do not auto-publish to live Plex.

Full decode and packet checks establish technical preservation, not perceptual equivalence or universal device compatibility.

## 6. Resume verification without re-encoding (isolated retained-candidate recovery)

This is **not** a general Retry button. It is a separately approved, one-attempt route for a specific historical DTS-HD MA duration-normalization recovery case. It requires genuine immutable historical intent, prior reviewed recovery evidence, and the exact retained candidate/source identity; an ordinary strict failed job does not automatically become eligible.

Choose one mode only after administrator review:

| Mode | Intended use |
| --- | --- |
| Fresh | An exact eligible abandoned partial with no previous recovery markers. Re-perform verification and publish a verified staging candidate only, without overwriting. |
| Reconcile | An exact already interrupted/recovered/final staging lineage. Freshly prove the retained final candidate and genuine existing recovery markers. Never infer that old completion can be trusted from its filename. |

Follow [managed recovery preparation and launch](native-candidate-managed-app.md) with the exact verified package and no more than 12 hours of active UTC approval. Source, historical worker state, staging, tools, package and the new controller storage must be physically separate. Do not reuse a controller directory or edit previous journals.

### Open the installed Recovery workspace

![Normal catalog Recovery workspace entry](screenshots/recovery-workspace-info.png)

The normal catalog's **Recovery workspace** entry explains the approved process; it does not itself execute recovery or expose a generic path picker. Run the ordinary Manager `status` command first and confirm the installation is Ready. The exact current retained release's manifest must advertise `installed-staging-recovery-v1` and its source commit/tree and apphost hashes. Legacy bundles without that capability remain catalog-only. Prepare the new external controller and exact recovery plan with the **current retained release's recovery Companion** as described in the [installed recovery operator guide](native-candidate-managed-app.md#installed-recovery-workspace-foreground-staging-only). Use the **recovery-workspace Manager** from the same retained package, not a loose, downloaded, older or standard root Manager. In a foreground local PowerShell session:

```powershell
$recoveryManager = '<exact retained version directory>\recovery-workspace\manager\Library.Manager.exe'
$pilotHome = '<managed Pilot installation home>'
$approvedPlan = '<exact separately approved managed-recovery-plan.json>'
$approvedSha = '<independently approved exact lowercase plan SHA-256>'
$port = 5110 # example only: choose an unused local port 1024–65535, distinct from the catalog port
& $recoveryManager recovery-open $pilotHome $approvedPlan $approvedSha $port
```

Use only the plan and digest explicitly reviewed for this attempt. The manager holds the maintenance lock during the foreground session. The dedicated loopback recovery-only UI has no ordinary catalog services or mutation routes. Open its displayed local address, inspect the approval and mode, then use the exact recovery command below. To stop the foreground workspace, use Ctrl+C; do not treat stopping as a successful native cancellation or completion. The normal catalog remains readable while the exclusive maintenance lease is held; ordinary Manager backup/update/start/stop cannot run concurrently. Close the dedicated session before maintenance. Manager deployment and backup behavior are otherwise unchanged. Do not reuse the controller state or issue a generic retry.

The dedicated Recovery workspace card displays the exact review and approved mode. Select **Resume verification** or **Reconcile final candidate**. This launches the pinned Manager and Companion; it does not re-encode. The displayed phases indicate actual source/output/DTS/decode or staging verification and recent contact; they are not an encode percentage or ETA. **Cancel** requests cooperative stop, not active pause or a guaranteed undo after a native staging publication.

Only a separately signed, claim-bound recovery result accepted after clean process exit can display **Recovered staging candidate**. Recovery proves staging, not ordinary signed terminal completion, archive eligibility, catalog promotion, Plex import or deletion. On interruption, expiry, cancellation or mismatch, stop and retain all evidence. A new independently approved reconcile plan in a new isolated controller directory is required if appropriate. Never manually rename a partial to a final file to bypass proof.

## 7. Plan preservation and discs

Discs includes a preservation workspace and legacy disc batches. A planned manifest is not a burned or verified disc. File-changing execution and physical read-back remain separately gated in the standard package.

In a qualified mode:

1. Select independently verified, eligible library copies, not source rows, samples or unpromoted candidate files.
2. Declare a backup name, planning capacity/reserve, packing objective (fill one disc or minimize disc count), and explicitly selected sidecars.
3. For TV, declare season scope, expected episodes and exclusions. Review missing episodes; multiple discs can hold one season, but individual episode files remain whole.
4. **Preview whole-file packing**. Check disc assignments, unused payload budget, whether optimality is proved, and all coverage gaps.
5. **Record this backup plan** freezes the manifest and records permanent labels. It does not write a disc. In the separately qualified hardware workflow only, stage verified files, use the reviewed companion command/image or manual BurnAware fallback as appropriate, and explicitly approve a physical write.
6. Full independent physical read-back and exact manifest hashes are required for verified disc evidence. Reporting written, image generation, staging, a successful burn message or complete season selection alone is not verification. Preserve failed attempts and use a distinct replacement label; do not overwrite an existing attempt.

BD50 nominal capacity is 50 decimal GB (about 46.57 GiB). Actual measured blank-media sectors, reserved overhead and final UDF image determine whether a disc fits; leave adequate margin instead of assuming the nominal capacity is usable. Hardware qualification is pending; no claim that the standard preview burns discs unattended.

Settings' preservation audits are off by default. An explicitly configured qualified audit hashes full content against independently recorded expectations; mismatch creates review-required history rather than repairing or deleting media. A repair preview requires fresh read-back evidence and a new unused target. Original or damaged copies remain intact. [Audit/restore detail](audits-restore.md).

## 8. Troubleshooting and safe stop rules

| Symptom | What to do |
| --- | --- |
| App unavailable | Verify Docker Desktop/Linux-container mode and Manager status; use manager start for an owned healthy installation. Do not manually start old volumes. |
| Candidate jobs is absent | Expected in catalog-only mode. Do not toggle qualification flags in an installed catalog. |
| Update unavailable or bad checksum | Obtain a new independently trusted exact artifact; verify repository/release eligibility, never bypass checks. |
| Work/maintenance blocks | Inspect current status and leases, do not force a retry or cancel another job. |
| Read-only worker disconnected | Review authorization, exact folder and expiry; end the old session and reconnect only as allowed. |
| Unknown track/HDR/metadata | Resolve it with a fresh explicit source review. Do not silently treat it as absent. |
| Encoding progress stops or ETA vanishes | Check observation freshness and phase. Hash/decode/reproof are not encoding; no estimate is better than an invented one. |
| Native candidate/refusal/disconnect/collision | Preserve state, source, partial/final and evidence. No overwrite, manual rename or generic retry. Escalate for exact review. |
| Backup/restore fails | Retain logs and old resources. Restore separately; approve only a verified exact restore report. |

## 9. Where to learn more

- [README and user workflow](../README.md#workflow)
- [Screenshots and capture provenance](screenshots.md)
- [Operator deployment](deployment.md), [software updates](online-updates.md)
- [Read-only connection](read-only-connection.md), [media inspection/selection](media-inspection.md)
- [Exact isolated candidate and recovery operator procedures](native-candidate-managed-app.md)
- [Audits and offline restore](audits-restore.md), [qualification](deployment-qualification.md)
- [Development and qualification](development.md)

Never remove an original, replace a library item or retire a source based only on a preview, candidate, planned archive, or unconfirmed device action.
