# Library

**Your media collection, reviewed before anything changes.**

Library is a local-first media catalog and preservation workspace for movies and TV. A React web interface and .NET API keep catalog metadata, jobs, backup plans and history in SQLite. A separately controlled native Windows companion handles qualified local media operations.

> **Current status: controlled preview.** The normal catalog remains catalog-only. Read-only Windows inspection and source-bound candidate encoding/recovery require explicitly approved isolated sessions, not an automatic production media pipeline. The Recovery workspace entry is informational; opening an installed foreground session requires a current Ready installation with the exact retained recovery capability and separately approved plan. Disc burning, release signing, persistent production pairing and automatic Plex promotion remain gated.

[User guide](docs/user-guide.md) · [Workflow](#workflow) · [Deployment guide](docs/deployment.md) · [Development](docs/development.md) · [Release process](docs/release-process.md)

## What you can do

| Workspace | Purpose |
| --- | --- |
| **Library / Inbox** | Browse catalog copies, distinguish source from library, inspect metadata and review retention. |
| **Organize** | Preview metadata edits, naming and copy plans; review destinations before changes. Actual file operations require a qualified execution mode. |
| **Media review** | Import FFprobe observations and HandBrake preset references; review audio/subtitle selection; connect an explicitly approved read-only Windows worker when configured. |
| **Recovery workspace** | Learn how to launch the exact separately approved retained-candidate recovery session from the retained package; no recovery runs inside the normal catalog. |
| **Candidate jobs** | In a separate administrator-approved session, start a reviewed CPU RF20 or GPU CQ24 candidate and see measured progress. Recovery uses the separate dedicated workspace. |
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
  A["Catalog or inspect source<br/>read-only when configured"] --> B["Review metadata, tracks and preset"]
  B --> C{"Exact source and plan<br/>approved for isolated candidate?"}
  C -->|No| D["Keep review; resolve unknowns"]
  C -->|Yes| E{"Eligible strict SDR input?"}
  E -->|No / HDR / unknown| D
  E -->|Yes| F["CPU RF20 or GPU CQ24<br/>approved job"]
  F --> G["Encode to owned staging partial<br/>validate frames, tracks, timing and decode"]
  G --> H{"Verified exactly?"}
  H -->|Yes| I["Candidate staged<br/>not library or archive"]
  H -->|No / interrupted| J["Retain evidence; review required"]
  J --> D
  O["Distinct historical, explicitly opted-in<br/>retained DTS candidate lineage"] --> K{"Exact recovery plan separately approved?"}
  K -->|Yes| L["Open dedicated Recovery workspace<br/>re-verify or reconcile; no re-encode"]
  K -->|No| D
  L -->|Verified| I
  L -->|Refused| P["Retain evidence; review required<br/>no automatic retry"]
  I --> M["Human playback / quality review"]
  M -.-> N["Future separately qualified<br/>promotion / archive / read-back"]
```

**Source files remain intact.** The dashed step is not enabled by candidate completion. Metadata preview, candidate proof and physical-disc verification are different kinds of evidence.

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
- [Read-only worker connection](docs/read-only-connection.md) and [media policy](docs/media-inspection.md)
- [Manager-mediated isolated candidate and recovery qualification](docs/native-candidate-managed-app.md)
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
