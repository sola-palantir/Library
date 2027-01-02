# Library

**Your media collection, reviewed before anything changes.**

Library is a local-first media catalog and preservation workspace for movies and TV. A React web interface and .NET API keep catalog metadata, jobs, backup plans and history in SQLite. A separately controlled native Windows companion handles qualified local media operations.

> **Current status: controlled preview.** A standard installation is catalog-only by default. The reviewed P0 ordinary installed workflow supports explicitly authorized read-only Windows inspection, strict single-title SDR candidate creation in a separate foreground workspace, and independently approved promotion of a completed signed candidate to a distinct library copy. None of these grants automatic production execution. Retained-candidate recovery is a separate staging-only route. Disc burning, release signing, real-media qualification and automatic Plex promotion remain gated.

**Qualification status (January 2, 2027):** generated installed CPU/GPU candidate creation, same-folder credential renewal, verified promotion/registration, no-start cancellation and separate paused catalog restore have passed their native qualification gates ([PR 37](https://github.com/sola-palantir/Library/pull/37), [PR 38](https://github.com/sola-palantir/Library/pull/38), [PR 39](https://github.com/sola-palantir/Library/pull/39)). The additional actual rendered browser gate ([PR 40](https://github.com/sola-palantir/Library/pull/40), exact merged qualification tree `0a9806018aa8`) passed both fresh generated SDR workflows: GPU CQ24 with a separately approved and registered copy, and CPU RF20 with separately declined publication and verified no-start cancellation. Each completed real browser selection/download, one Start, staging review export, one browser promotion approval and a read-only terminal view. Ten screenshot hashes and both populated backup/offline restore results were verified; originals, staging and prior evidence remained unchanged. These results concern invented media and isolated installations, not an upgrade of an existing personal catalog, visual/audio quality approval of a real title, or a public release.

[User guide](docs/user-guide.md) · [Workflow](#workflow) · [Deployment guide](docs/deployment.md) · [Development](docs/development.md) · [Release process](docs/release-process.md)

## What you can do

| Workspace | Purpose |
| --- | --- |
| **Library / Inbox** | Browse catalog copies, distinguish source from library, inspect metadata and review retention. |
| **Organize** | Preview metadata edits, naming and copy plans; review destinations before changes. Actual file operations require a qualified execution mode. |
| **Media review** | Connect an explicitly approved local read-only worker, review saved native observations, tracks and profiles, and download an exact catalog-bound selection. Imported FFprobe or HandBrake references and synthetic examples remain advisory. |
| **Recovery workspace** | Learn how to launch the exact separately approved retained-candidate recovery session from the retained package; no recovery runs inside the normal catalog. |
| **Candidate jobs** | In a separate locally approved session, explicitly start one eligible 1080p SDR CPU RF20 or GPU CQ24 candidate. Monitor measured progress and request cooperative cancellation; no running pause/resume. Recovery uses a separate dedicated workspace. |
| **Promotion review** | Review an exact stopped signed ordinary candidate and separately approve one distinct copy through the local Manager and browser. Registration requires independent readback and another explicit local approval. |
| **Discs** | Plan capacity and season coverage, review manifests and backup history; physical writing/read-back require separate approval and qualification. |
| **Jobs / Settings** | Inspect operation state; manage catalog preferences, export backups, and review eligible software updates. |

## Screenshots

Captured from the actual Windows API and production-built React UI of the qualified PR33 preview (`0.3.0-preview.100`, source `b856baa`) using isolated, newly created documentation fixtures only. The workspace sidebar is excluded at capture; no personal catalog, media, receipt, device or path is shown.

### Review and planning

![Fresh catalog, file-changing operations explicitly disabled](docs/screenshots/library-empty-catalog.png)

*Fresh normal catalog: no source was mounted, and no file-changing operation is enabled.*

![Synthetic media review showing unknown HDR metadata and the track preview policy](docs/screenshots/media-tracks.png)

*Built-in synthetic media example. Unknown HDR/DV metadata blocks the GPU route and recommends CPU preservation review; the track selection remains a preview, not processing approval.*

### Candidate and recovery controls

![Actual candidate job UI with explicitly invented progress and CPU and GPU queue entries](docs/screenshots/candidate-jobs.png)

*The real UI's explicitly invented queue fixture, not measured native performance. CPU RF20 and GPU CQ24 choices, phase-local progress and encode-only ETA, and active cancellation are shown; this fixture performs no real encoding.*

![Normal catalog Recovery workspace informational panel](docs/screenshots/recovery-workspace-info.png)

*Normal Recovery workspace entry. It explains the exact local foreground launch; it cannot start a worker or grant recovery authority.*

[More screenshot provenance and capture instructions](docs/screenshots.md).

## Workflow

```mermaid
flowchart TD
  A["Local review-access wizard<br/>explicit Connect and read-only scan"] --> B["Inspect saved source, review tracks<br/>choose profile and download exact selection"]
  B --> C{"Eligible strict 1080p AVC/MKV SDR<br/>with current authorized source?"}
  C -->|No / HDR / unknown| D["Keep review; resolve unknowns<br/>no automatic retry"]
  C -->|Yes| E["Local candidate wizard<br/>separate source proof and plan approvals"]
  E --> F["Foreground Candidate workspace<br/>explicit Start approved candidate"]
  F --> G["CPU RF20 or GPU CQ24 to owned staging<br/>independently verify and sign"]
  G --> H{"Exact signed result accepted?"}
  H -->|Yes| I["Ordinary staged candidate<br/>not registered or archive-ready"]
  H -->|No / interrupted| J["Retain source, staging and evidence<br/>review required; no generic retry"]
  I --> M{"Independent playback and quality review<br/>separate promotion approved?"}
  M -->|No| S["Retain staged candidate"]
  M -->|Yes| N["Download staging review and close workspace<br/>local promotion wizard"]
  N --> Q["Review destination and exact plan<br/>browser approval plus separate local one-copy consent"]
  Q --> R{"Native start admitted<br/>and verified distinct copy?"}
  R -->|Never started| T["Only exact untouched approved reservation<br/>may be separately cancelled"]
  R -->|Started but uncertain| J
  R -->|Verified signed publication| U["Separate local registration consent<br/>fresh independent source/stage/final readback"]
  U -->|Accepted| V["Distinct library copy registered<br/>original and staging retained"]
  U -->|Declined or refused| J
  O["Distinct historical, explicitly reviewed<br/>retained DTS candidate lineage"] --> K{"Exact recovery plan separately approved?"}
  K -->|Yes| L["Dedicated Recovery workspace<br/>re-verify or reconcile; no re-encode"]
  K -->|No| D
  L -->|Verified| W["Recovered staging only<br/>not eligible for ordinary promotion"]
  L -->|Refused| J
  V -.-> X["Archive, physical read-back and live Plex<br/>remain separate qualification gates"]
```

**Source files remain intact.** The ordinary promotion route requires a stopped, signed, strictly qualified ordinary candidate and the current source-review generation; it is not enabled merely by candidate completion or successful recovery. Registration does not confer archive eligibility or publish to Plex. Visual/audio review and any live use remain separate decisions.

## Encoding profiles

| Profile | Video setting | When to consider |
| --- | --- | --- |
| CPU Archive | HEVC / x265, RF 20 | Compression and quality priority; slower. |
| GPU Fast | HEVC / NVIDIA NVENC, CQ 24, P7/HQ VBR | Throughput priority on compatible hardware; savings and quality vary. |

A profile is not permission to encode. HDR10+ or Dolby Vision needs a separately qualified CPU preservation route; unknown metadata blocks the ordinary strict candidate workflow. RF and CQ values are not equivalent. The strict workflow does not automatically approve HDR, Dolby Vision, optional clock or DTS-normalization policies. Recovery of an eligible historical DTS candidate uses its own exact review and does not rerun encoding.

## Install and open

Windows x64, private local NTFS storage and Docker Desktop already running Linux containers are required for the standard package. The currently qualified image store is classic `overlay2`. No Git, Node, Python, SDK or separate .NET runtime is needed for the prebuilt package. **No public release has been published.** Use an approved unsigned preview bundle and its independently trusted archive and manifest SHA-256.

1. Verify the archive SHA-256, then extract to a fresh directory.
2. Choose a new installation directory beneath an existing private NTFS directory.
3. In PowerShell:

   ```powershell
   $bundle = 'C:\LibraryDownloads\library-preview'
   $install = 'C:\LibraryData\Library'
   $manager = Join-Path $bundle 'manager\Library.Manager.exe'
   $manifestHash = '<trusted lowercase SHA-256 of release.json>'
   & $manager install $install $bundle $manifestHash
   if ($LASTEXITCODE -ne 0) { throw 'Installation failed; retain evidence.' }
   ```

4. Open **http://127.0.0.1:5080** after successful installation.

The manager verifies artifact identities, creates an isolated catalog volume and checks compatibility/readiness before allowing catalog changes. It does not adopt old catalogs, mount media, install a background service, or grant native access.

## Maintain your installation

```powershell
& $manager status $install
& $manager start $install
& $manager backup $install
& $manager stop $install
```

Use the [deployment guide](docs/deployment.md) for offline updates, interruption recovery and separately reviewed restore. The manager backs up and clones the catalog, migrates only the candidate copy and resumes after health checks. Rollback is allowed only before the durable resume boundary. Same-host snapshots are not off-machine backups. [Online updates](docs/online-updates.md) support local Windows Manager handoff for eligible immutable preview releases; there is no browser-triggered installation.

## Engineering and verification

- [Development](docs/development.md) and [contributing](CONTRIBUTING.md)
- [Deployment qualification](docs/deployment-qualification.md)
- [Installed local read-only review and renewal](docs/installed-review-access-wizard.md), [media policy](docs/media-inspection.md)
- [Ordinary approved candidate workflow](docs/user-guide.md#5-create-a-candidate-explicit-isolated-workflow-only) and [isolated candidate/recovery qualification](docs/native-candidate-managed-app.md)
- [Local promotion, independent registration and no-start cancellation](docs/installed-promotion-wizard.md)
- [Preservation audit and offline restore](docs/audits-restore.md)
- [Changelog](CHANGELOG.md)

The GitHub release pipeline builds catalog-only previews, runs synthetic qualification and stages eligible draft artifacts without public publication. Native media, playback, optical hardware and production deployment require separate validation. Automated technical checks do not guarantee perceptual quality or all-client compatibility.

## License

Library-owned software is source-available under the [PolyForm Strict License
1.0.0](LICENSE), to the extent of the rights held by Micah Swarb. It permits
noncommercial use as defined in the license; it does not grant rights to
modify or redistribute Library, or to use it commercially outside the
license's permitted-use terms. Separate permission is required for uses not
granted. The licensor retains the option to offer separate commercial terms.

Third-party code, dependencies, bundled runtimes and tools remain subject to
their own licenses. This notice does not claim rights in those works or grant
rights in personal media. GitHub's applicable platform terms remain in effect.
Public binary publication and third-party license compliance are separate
release gates; no public release is authorized.
