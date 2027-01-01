# Native candidate supervision foundation (inactive)

This milestone shares the existing immutable reviewed-PPS v2 source review and
candidate command types between the native companion and control plane. Their
serialized field names, order, default-null optional policy omission and
SHA-256 digest are unchanged. Historical local approved invocations and journals
retain their exact identities. Neither sample contracts nor existing native
verification algorithms change. The shared shape validator is not an execution
authorization; the companion still independently checks exact locally approved
digests, pinned source/tool handles, source proof, reserved output, complete
output verification and decoding before a candidate-only receipt.

`NativeCandidateSupervision` defines a separate version 1 **inert** contract.
It is not an RPC endpoint or an authenticated session, does not issue grants,
and does not run or publish media. It is intentionally not registered in the
API, companion CLI, UI, deployment manager or release capability flags.
Catalog-only and read-only modes remain unchanged.

## Admission and trust boundary

* Trusted native capability records bind a worker identity, exact installation
  commit, pinned FFmpeg/FFprobe hashes, offered qualified profile IDs and opaque
  root IDs with roles. Source roots are read-only; candidate staging roots are
  exclusively writable. Separate local configuration must verify actual
  distinct physical directories, path identity, no reparse paths or overlap;
  structural root IDs alone do not establish this.
* The only full-title profile identities in this foundation are native
  reviewed-PPS v2 RF20 slow and NVENC p7/HQ/VBR CQ24. CQ25 and CQ26 remain
  preview comparisons, not full-title qualified alternatives. No arbitrary
  encoder flags, executable paths, archive destination or media payload is
  transported.
* A supervised grant binds worker, exact capability digest and one source/stage
  root pair. Grant and per-file approval have canonical UTC timestamps, are time-bounded (maximum 24 hours),
  revocable, and the approval's validity lies entirely within the grant.
  A grant alone cannot authorize a job. Proof, source identity, reviewed tracks,
  profile, target, full-title confirmation, optional editorial clock omission
  and optional exact DTS normalization all belong to the immutable command.
  Optional policies default null; no silent fallback or inherited approval.
* Approval binds the complete grant digest and additionally requires the exact source proof digest and the
  affirmative trusted native whole-title absence-of-HDR result. Detected or
  unknown HDR, Dolby Vision, HDR10+ and imported/browser-only/synthetic claims
  cannot authorize this path. This is a correlation gate, not a parser; only a
  future authenticated native source proof endpoint may populate these values.
  The worker re-proves actual source bytes independently. The CPU preference
  for dynamic HDR is a preservation review recommendation, not an available
  qualified native HDR encoder.
* Digests identify immutable bytes, not identities or signatures. Grants,
  capabilities, approvals and queue states must be persisted and resolved
  server-side; browser bodies cannot supply their trusted provenance.
  Installation commit and device qualification must be checked against an
  authorized installation registry. Do not expose DTO constructors as an
  issuance API or infer authorization from a caller-provided digest.
* Admission must be a single durable transaction that consumes approval and
  job IDs, reserves source asset, physical copy and exact observed file
  identity, and creates queue state. The pure set predicate is **not** a
  concurrent lock. Persist unique constraints and revision compare-and-swap.
  Native physical reservations/locks remain independently required.

## Queue model

The pure model admits `queued` at revision zero. A claim requires a still-active
grant and exact approval/command/capability, the worker identity from separate
authenticated transport, and matching admitted state, complete grant/approval digests, and expected revision.
Only a successful persisted CAS may initiate execution. Pausing and resuming
affect queued jobs only; resume still requires fresh claim-time validity.
Cancelling queued/paused jobs marks them cancelled, while cancelling running
work requests cooperative cancellation (not immediate success). Lost worker,
uncertain result, or unconfirmed cancellation moves running/cancel-requested
to review-required. No generic retry, reset, release of reservation, active
FFmpeg suspension, or promotion transition exists in this model. Reuse of an
approval or job ID is refused; consuming/reserving IDs and handling concurrent
claims remains the future durable storage responsibility.

## Remaining integration gates (in this order)

1. Add a versioned, separately scoped localhost native candidate transport
   with explicitly provisioned local configuration, distinct authenticated
   credential from read-only review, pinned installed worker capability,
   expiry/revocation, and exact job/approval correlation. Transport only
   reviewed control/evidence, never source bytes or paths outside approved
   opaque roots. Validate serialized bounds and reject unknown fields.
2. Persist candidate-only admission, source reservations, CAS claims and
   bounded sequence-checked heartbeat/progress/receipt transport. Hold durable
   reservation for uncertain jobs or retained partials; no automatic rerun on
   disconnect, shutdown or worker restart. Enforce one active native full-title
   job initially, separate from Linux sample operations. Implement cancellation
   acknowledgement and exact native journal reconciliation before any release
   of state or new work. Never use the sample result shape for full-title
   outputs.
3. Integrate native client dispatch using only existing qualified profiles and
   exact worker command approval; independently prove source and validate full
   output receipt. A candidate receipt is staged/non-archive evidence, never a
   library verified copy. No promotion, source deletion or library overwrite.
4. Expose per-file method selection and proof status, explicit policy consents,
   immutable command preview and approval, candidate-only progress and queue
   controls. Show unknown proof as blocked; display active encode-only FPS/ETA,
   not estimates of validation completion. Batch pause applies between files.
5. Qualify authenticated transport with invented Windows native CPU/GPU
   fixtures, including stale/revoked claims, replay, collision, malformed/
   forged evidence, restart, cancel, disconnect and retained partial recovery.
   Then separately qualify exact approved real-source use and playback.
6. Add explicit deployment/version/schema migration and preview capability
   gate, quiesce new claims without blocking authenticated in-flight
   finalization, preserve state during backup/restore, and qualify exact
   install/upgrade/recovery/release checksums. No public release until
   separately approved. Physical Blu-ray qualification and candidate promotion
   remain independent downstream milestones.

This document describes planned gates, not current application capabilities.
