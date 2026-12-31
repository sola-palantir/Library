# Protected SDR RF20 native candidate integration

This change introduces a **local-only candidate execution boundary**, not a
production release or a catalog/archive approval. The existing RF22 sample
contract, synthetic adapter, sample limits, API, transport, UI and catalog are
unchanged. The prior full-title SDR RF20 qualification motivated this feature;
it did not qualify all content or provide a general override for unknown color
metadata. No private title paths, asset hashes or full-title evidence records
are embedded in code.

## Boundary

- The distinct `Rf20CandidateCommand` carries the existing immutable reviewed
  source/stream plan and explicit full-title confirmation. Construction of
  `WindowsRf20CandidateWorker` requires trusted **local** configuration of up to
  32 exact command SHA-256 values. A digest binds data, not authentication.
  There is intentionally no CLI/API route, pairing, worker activation, scheduler
  or catalog-import path. Production must not be enabled during qualification.
- Before reserving a candidate, the worker pins verified binaries (existing
  FFmpeg/FFprobe 9.0.2 hashes), origin, state and staging directories on local
  NTFS and checks original observation/SHA-256. Source handles deny writes and
  deletion. The source may have a seeding hardlink; neither original name nor
  contents are changed. Staging and state must be separate from source/library.
- The existing explicit track review and H.264 8-bit progressive SDR policy
  are reused. This candidate is narrower: explicit TV limited range and known
  supported SDR color primaries/transfer/matrix, up to 1920x1080, even
  dimensions, known rate <=60 fps, duration <=6 hours, no attachments. Full
  range, unknown/unspecified range or color, HDR, HEVC input, Dolby Vision and
  unknown stream roles are refused. The earlier exceptional limited-range
  evidence was source-bound; it does not auto-admit that title or others.
- Full decoder frame preflight verifies source frame timing, format/color
  and geometry, and rejects unqualified side data before creating output.
  Source copied-stream packet counts and ordered SHA-256 payload, PTS/DTS,
  duration and size evidence are streamed incrementally. No whole-title packet
  or frame JSON arrays are retained; maximum 1 GiB evidence bytes, 4 KiB per
  row, 20 million rows per scan. Known encoder-signature unregistered SEI is
  tolerated, not arbitrary metadata.
- Arguments bind the exact reviewed map, copy audio/subtitles, preserve chapter
  and track metadata/dispositions, pass through original timing, and use
  libx265 CRF 20, slow, yuv420p, explicit limited range, 4 decode threads,
  x265 pools=6/frame-threads=2/range=limited, no filter/crop/rotation or FPS
  conversion. Only inherited pinned input/output descriptors are exposed.
  The output is seekable (Matroska footer/header finalization), unlike the
  unchanged streaming sample path.
- Native Windows Job Object controls are separate: aggregate 8 GiB,
  per-process 4 GiB, 40% hard CPU cap, at most two processes, below-normal
  priority, kill on close and cancellation, 12 hours overall and per-tool.
  A source-size output ceiling (up to 100 GiB), FFmpeg `-fs`, periodic observed
  length/reserve monitoring, and final size/evidence checks stop an oversized
  or truncated candidate from publication. This is not an atomic NTFS disk
  quota; source-size capacity plus 50 GiB free reserve is required before
  work, and the reserve is monitored during encoding. Progress reports named
  phases and observed candidate bytes, not an invented percent or ETA.
- A distinct candidate journal reserves one candidate per source in its
  dedicated state root; an exclusive lock serializes worker operations.
  The output begins as create-new, single-link partial. No stale partial is
  automatically deleted or re-encoded. A crash before validation blocks retry;
  validated/published checkpoints reconcile only the exact retained hash and
  observation. The existing WindowsPublication primitive flushes and renames
  with ReplaceIfExists=false; the worker reopens and rehashes before the
  completed receipt. It never overwrites an occupant, changes an original,
  or publishes to a library root. Physical power-loss durability not claimed.
- The candidate is not published until the output stream inventory, duration,
  chapters, full frame timing/count/format/color, exact copied packet payload
  and ordering, full A/V decode, original identity/hash and final candidate
  SHA-256 all succeed. A result contains evidence hashes/counts, tool identities,
  peak job memory and `ArchiveEligible=false`. It is not a `WorkerResult`.
  Candidate-ready means machine-validated staging only, not perceptual quality,
  device playback, production catalog registration, physical disc qualification
  or original deletion approval.

## Qualification status

Cloud tests target policy, malformed/missing evidence, source/plan binding,
selection, exact encode arguments, changed frame/packet timing and payload,
stream evidence omissions, resource envelope and ineligible candidate receipts.
Windows CI includes synthetic checkpoint/reconciliation, collision, source mutation, cancellation, and inherited direct-output/overflow checks. They do not use FFmpeg or supplied media. The existing Windows lifecycle harness and sample tests remain intact.
The new seekable descriptor path still requires actual Windows NTFS synthetic
qualification against the pinned native binaries (including interruption,
collision, cancellation and storage exhaustion) before any real-title use.
No real media, production catalog, existing staging, Plex or worker pairing
is needed for these code/build tests. User-provided HDR/Dolby Vision footage is
a separate preservation-only track and is not supported by this feature.
