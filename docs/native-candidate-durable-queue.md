# Durable candidate queue foundation (inactive)

The new `NativeCandidateQueueStore` is an explicitly created/opened, separate
SQLite state file. It uses the existing SQLite provider and does not change
catalog schema, migrations, deployment protocol, sample queue, API routes,
companion service, or catalog-only release flags. No instance is created by
the application, no grants or credentials are issued, and no media or archive
operations exist in this foundation.

## Persistence and trust

The state file requires an existing canonical local directory, a new
`.sqlite` filename for creation, exact application ID, schema version and canonical schema fingerprint for
opening. Every table, index and constraint must match compiled DDL; a matching
version marker alone is insufficient. Each opened store pins its durable
instance UUID and checks it on subsequent connections and inside mutations. Existing files are never overwritten or adopted, and absent files
are never recreated on open. A future deployment configuration must provision
a distinct ACL-protected state directory, physically separate it from catalog,
media, stage, and tools roots, and integrate state backup/restore and upgrade
before activation. This version deliberately has no migration path and no
implicit startup recovery. Deployment must persist the expected instance UUID
independently and supply it to the required expected-ID Open at restart.
Opening a path without an expected UUID is not supported.
An older snapshot of the *same* instance has the same UUID: externally trusted
state-generation/backup lineage and native journal reconciliation are required
to detect rollback before activation. Never accept restored history silently. Current catalog backup/upgrade behavior is
untouched: existing backup workflows do not cover this separate inactive
database. Do not activate a controller until deployment explicitly supports it.

The store assumes an authenticated trusted controller supplies native capability,
grant, reviewed immutable command and per-file application approval; it is not
a native proof parser, grant issuer or transport authenticator. The controller
must resolve actual source asset and physical copy against catalog and native
proof, verify actual physical roots/installation identity, and bound input
before calling the store. Request bodies cannot populate trusted evidence
records. There is no registered endpoint or browser access.

Admission freezes the DTOs, checks exact profile, proof, source, approval and
scope with the existing supervision contract, and stores exact immutable JSON
and digests. An immediate SQLite transaction reserves consumed approval ID,
job ID, source asset/copy/file identity, deterministic stage destination (same
stem covers the partial), and inserts state atomically. Unique constraints, not
application precheck sets, protect races. Every mutation transaction also
audit-checks the bounded complete job history (including cancelled jobs) against
exact source keys/owners and deterministic stage keys; a lost, extra, or altered
reservation refuses all mutations without repair. Reused grants must match exact original
bytes and not be revoked. State capacity is bounded to 256 admissions; this
preview foundation never silently purges reservations, even for a cancelled job.
The separate state schema advances to v3 for [isolated terminal qualification](native-candidate-terminal-qualification.md); old v1/v2 state is refused without automatic migration. Ordinary mode remains [quarantine-only](native-candidate-result-quarantine.md).
The database is not a new catalog: no verified library copy or archive evidence
is inserted.

## Claim, progress, and recovery

* A single global active slot is acquired transactionally with exact queued
  revision and active grant/approval, then an immutable claim receipt (random
  correlation ID, job/worker/command/revision/times) is persisted before return.
  Claim ID is not a bearer credential. The native transport must independently
  authenticate the worker; it must not replay or dispatch the claim twice.
  The state can be read after restart, but never auto-dispatched. The
  controller must not issue work until authenticated dispatch is qualified.
* The slot is deliberately **not released** in this milestone, including after
  uncertainty, cancellation, or candidate-ready telemetry. Releasing it
  requires a separately qualified native receipt and reconciliation protocol.
  This is a safety-first state foundation, not a complete usable encode queue.
* Progress is bounded structured metadata, sequence strictly increasing and
  phase/milestone monotonic; source byte bound is exact, finalized length stable.
  Native live bytes can move during seeks. FPS/ETA are measured encode-only.
  Fresh claims begin with hashing; reconciling is not allowed. Sequence gaps
  and sampled phase jumps are acceptable; even candidate-ready 11/11 never
  changes execution state or constitutes independently validated output.
  Progress and claim correlation require authenticated worker ID, exact claim
  ID and nonexpired/unrevoked persisted authority. The caller must order
  callbacks; the store rejects replay rather than fabricating missing samples.
* Pending pause/resume only, cooperative active cancel request, no running
  process suspend. The future native transport must observe cancel-requested
  and deliver cancellation, with a verified stop/retained-partial receipt.
  Until that protocol exists, cancellation is not acknowledged as complete.
* Explicit sweep marks stale/expired active claims review-required and
  cancels expired pending jobs. Revocation is durable and atomically marks
  affected active jobs uncertain and pending jobs cancelled. Revocation or
  disconnect is not evidence the process stopped. Exact authenticated
  retained-partial/disconnected/cancelled-unconfirmed reports can mark an
  active claim review-required; no generic retry, automatic reconciliation,
  status reset, lease expiry takeover, delete, promotion, or reservation release
  exists. Restart retains the slot and state; no time-based proof of safety.
* UTC timestamps and revision compare-and-swap protect state changes. A
  future transport must ensure authenticated heartbeat/cancellation/review
  channels, durable exact native dispatch and result receipt, and avoid
  exposing internal persisted command/claim records to an untrusted UI.

## Qualification and next steps

Synthetic tests exercise a new temporary database, reuse/expiry/revocation,
atomic admission, concurrent claims from independent connections, stale CAS,
restart, progress and fail-closed recovery. Existing API/catalog tests remain
the compatibility gate. No original media, Plex, archive, actual worker,
credential or deployment is involved.

Next implement authenticated candidate transport and safe native dispatch,
cooperative cancellation and exact result/reconciliation receipts; qualify
Windows invented CPU/GPU transport, crash/disconnect/revoke/race cases,
and output validation before any candidate-ready state or reservation release.
Then add explicit deployment version/backup/upgrade quiescence and per-file UI
approval/queue controls; only after qualification can candidate staging be
enabled. Physical-disc/archive, verified-library promotion, and public release
remain separate approvals.
