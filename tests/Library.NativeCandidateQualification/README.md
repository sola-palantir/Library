# Synthetic protected native candidate qualification

This is a **test-only** qualification harness. It creates one invented 4-second 1080p/24fps BT.709 limited-range source including silent PCM, a commentary track, English forced SRT and two invented chapters. It does not accept media paths; no user media, native binaries, credentials, production catalog or Plex data are included. Passing is evidence for this fixture and exact native worker only, not authorization to encode or archive real media, preserve HDR/Dolby Vision on GPU, or activate production.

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

Tool SHA-256 values, checked by the harness and worker before use:

- `ffmpeg.exe`: `3256173f3f8bffd7df12227c68adf68025edb1832273a9530688a7bb1ed8edec`
- `ffprobe.exe`: `f0d36ecbbdd3bcfac3efa078c96c7271c2e68b3810595552ac3b7f17e9a65c52`

The harness tests wrong approvals/source digest, no-overwrite collision, cancellation and no automatic retry. It performs exactly one CPU RF20 and one GPU NVENC P7/HQ CQ24 candidate encode, sequentially, under the protected worker's existing native resource limits, exclusive reservation, validation and publication gates. Each uses a distinct immutable command, separately approved digest and state/staging root. They must match the same invented source and CPU/GPU frame/copied-stream proofs; both receipts must remain archive-ineligible. No silent fallback. Timings include worker preflight/validation and do not establish real-media throughput or quality.

It creates a fresh uniquely named test directory under the approved test parent. Review `evidence.json` for a pass or `failure.json` for a failed closed gate; both bind the actual source commit/tree and record source hash, phase checks, receipts or failure detail. No originals or production are touched. Retain evidence/manifests and clean up only the generated invented media after reviewing results. A failed or interrupted test must not trigger automatic retries or overwrite retained candidates.

This source is part of Library and distributed under its project license. An extracted package can rebuild its harness with `dotnet build source/Rf20Harness.csproj -c Release` using the packaged worker assemblies; to reproduce those assemblies from source use the Git checkout packager above.
