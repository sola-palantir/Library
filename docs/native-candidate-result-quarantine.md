# Native candidate result proposals and reconciliation boundary (inactive)

The ordinary quarantine flow intentionally **cannot admit a successful candidate result**. The later isolated, explicitly administered [terminal qualification](native-candidate-terminal-qualification.md) is separate and not registered in the application.
The existing local Windows candidate worker performs whole-file proof and full
decode before staged publication and persists exact intent, validated and
completed journal records. However, the application does not yet have an
authenticated, locally provisioned native candidate transport. A caller can
construct arbitrary JSON, SHA-256 values, a claimed decode flag or even a
matching claim ID. None proves that the native worker really performed those
operations. Do not treat this milestone as a verified output receipt, a
qualification of a new encoder, or an executable app workflow.

## Versioned structural envelope

`NativeCandidateResultProposal` is version 1 with one exact kind:
`reviewed-pps-native-completed-proposal-v1`. It is **untrusted**, even if it
passes every structural check. It is distinct from the existing local
`ReviewedPpsCandidateResult`, bounded sample receipt, HDR/source-only proof,
and retained-partial read-only requalification evidence. It never carries
archive eligibility or executable authority.

The proposed result must bind the original queue instance UUID, immutable job
and claim ID/revision, command digest, installed worker identity and commit,
capability/grant/approval digests, both pinned tool SHAs and exact selected
profile. The native source asset/copy/physical observation/relative path/hash
and full reviewed-PPS source proof digest must be exactly those already
approved. No new interpretation, track selection, HDR treatment, CQ or
optional policy can be substituted. Candidate root and relative filename must
be the command-owned staging root and deterministic *final* name; the observed
candidate size, ticks, distinct physical identity and SHA-256 are explicit.
An otherwise valid retained `.partial` or read-only diagnostic is not a
completed native journal result and must remain in its separately reviewed
state.

The proposal contains the exact expected reviewed-PPS output proof algorithm,
its digest, native result digest, claimed full decode plus digest of its
future exporter evidence, and journal record digests. The intent digest must
equal the command digest; validated and completed records must match the same
native result digest. The current worker journal uses the same canonical JSON
encoding as its immutable command/result digests. DTS normalization digest is
allowed only under the exact previously approved named DTS policy (strict
exact packet match under that policy need not use normalization). Editorial
clock omission stays within the approved native command. The native output
proof refers to the original exclusive `.partial` handle; its observation
and hash must match the final staged file after the native publication and
journal checks. All proof and decode digests here are **correlation claims**.
No API-side claim can independently establish full decode, HDR absence, output
integrity, journal consistency, physical file identity, trusted installation,
or actual native process termination.

## Durable quarantine, never completion

The original inactive separate SQLite queue schema advanced to **v2**: new immutable
`quarantined_results` table, globally unique proposal ID/digest and one row per
original job. Existing catalog and manager schema/protocol are unchanged.
There is no implicit migration or adoption of v1 state: earlier schema was
never activated; any isolated v1 state is refused and must not be discarded
or silently migrated. Every open still requires the externally recorded
instance UUID and exact compiled schema fingerprint. All historical source/
stage reservations and quarantined record rows/owners/digests must match
stored immutable snapshots inside every snapshot read and mutation transaction. Missing,
altered, extra, orphaned or swapped rows refuse mutation; never auto repair.

The trusted-controller-only inert `QuarantineResult` method accepts a
structurally matching proposal at the exact current running revision and
claim, with an unexpired/unrevoked grant and approval and matching worker
identity **from a future authenticated channel**. The prior recorded worker
contact must be less than five minutes old, with no earlier-than-contact
receipt time; if finalized progress exists its byte length must agree. Missing
telemetry is not proof of completion. Expired, cancelled/cancel-requested,
previously uncertain, stale, mismatched, duplicate or replayed proposals cannot
be admitted. The transaction persists the proposal and its receive time and
digest, moves the job only to **review-required**, and retains its active slot
and all source/stage/approval reservations. The same proposal cannot be
replaced, re-admitted, or promoted on restart. There is no result success
status, release-slot operation, archive/catalog write, source mutation, Plex
action, publication, automatic retry or cleanup in this code. A fabricated but
structurally consistent proposal can only be quarantined; it can never become
a trusted result or allow another claim. A native worker disconnect or cancel
remains uncertain, even if a late message claims success.

## Required future authority gate

Before adding result admission, expose a distinct authenticated locally
provisioned native worker transport, not read-only/synthetic credentials or
caller-supplied identities. Tie each response to the exact persisted claim,
installation and capability, scope and source/stage roots, exact command and
native local approval. Require an independently verified native result that
the worker completed via the existing whole-file pinned-source/output
verification and full decode, with bounded exact full proof artifacts and
durable exact intent/validated/completed journal records. Recheck the source
and final candidate using pinned handles and exact observed hashes, including
approved optional metadata policies. The verifier must be the authenticated
qualified installation; neither a controller's submitted boolean, a
digest-only envelope, nor a progress event is sufficient. Export an explicit
native full-decode/complete-journal receipt; current digest correlation cannot
substitute for that receipt. Authenticate/revalidate the exact evidence at
result admission, not merely when a proposal was recorded.

The future result authority must be one-time, exact-job/claim/instance-bound
and reject revoked, expired, stale, replayed, cancel-requested or mismatched
evidence; separately authorized reconciliation is needed for uncertain jobs.
Only after independently verified completion may the store atomically persist
the immutable accepted result and release the one active slot in a single
revision-checked transaction, keeping permanent prior reservations and
candidate-only lineage. No generic rerun or retry. No promotion to library,
archive or verified catalog evidence. Qualification must include real native
invented-source CPU and GPU result transport, tampered proof, receipt and
journal, expired/revoked/disconnected/cancelled workers, crash between
validation/publication/journal completion, replay, concurrent admission and
backup/restore generation checks. Same-instance stale snapshots require
externally trusted generation/restore lineage and native journal
reconciliation; the instance UUID alone cannot detect rollback.

This milestone adds synthetic contract and durable-state tests only. No
credentials, endpoints, service registration, media processing, deployment,
release, catalog archive or real source access is added.
