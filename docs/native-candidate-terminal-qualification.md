# Isolated terminal candidate receipt qualification

This milestone adds a **test-administered, candidate-only terminal path** to
the invented Windows receipt roundtrip. The ordinary queue and session remain
quarantine-only. No application route, service, browser, live credential
provisioner, deployment, production queue, archive or library promotion is
registered. Successful `candidate-completed` means only that the isolated
trusted native qualification worker verified its staged candidate. It is
not an archive-eligible, executable, published-library or catalog receipt.

## Explicit qualification trust boundary

The isolated controller creates a fresh terminal-mode database and separately
administered witness directory. It provisions the exact reviewed pairing
digest through an internal qualification-only entry point: queue UUID,
unique worker/capability digest, installed commit/tree, permitted opaque
source/stage roots, pinned tool hashes, exact P-256 SPKI public key and bounded
UTC validity. Pairing is immutable; repeating/overwriting a worker pairing
is refused. The existing grant and per-file approval still govern every
claim and are rechecked at acceptance. No key can be supplied by a receipt
or session body to establish its own trust. The internal fixture entry
points and friend test assemblies are a compile-time isolation boundary,
not an OS security boundary against a local administrator or arbitrary code
running as the trusted controller. Actual production identity, registry
revocation, credential ACLs and installation attestations remain future gates.

The new native qualification signer retains a private ephemeral P-256 key
in its own process object. It exports only the public key and can sign only
via the actual completed-journal, pinned-file full re-verification method;
there is no generic signing or private key export method. Synthetic unit
tests may emulate an explicitly administered signer with invented proof JSON
to exercise the ledger: such tests are not native evidence. Actual generated
Windows qualification must use the native signer/exporter path. The
previously qualified DTS normalization still requires separate final-path
re-verification, so normalized DTS receipts are refused. No HDR or unknown
metadata qualification changes.

## Claim and one-time result

After the actual protected candidate worker returns its completed local
journal, the test administrator approves the exact immutable claim pairing
and invocation digest as a separate bounded authorization. The store checks
the current persisted source/profile/capability/grant/approval, fresh
worker contact, active slot and original claim, and persists exactly one
challenge/authorization per job. Challenge binds queue identity, nonce,
session UUID, exact claim, source, reviewed invocation, paired installation
tree and pinned public key. The native exporter refuses a mismatched tree
before reading or proving media, and signed fresh evidence must repeat the
exact paired tree. Nonterminal quarantine challenges and evidence omit the
optional tree field, preserving their original serialization. There is no reissue or automatic retry.

The trusted qualification controller accepts the serialized signed receipt
only against the **persisted** challenge and paired public key, after
checking exact canonical native result and fresh re-verification evidence
and signature. It rechecks current revision, raw revocation/expiry, slot
ownership, candidate byte count, exact scope and claim, and freshness.
A signed result delivered on a new/reopened controller before completion
is refused; in-memory issuance authority is not restarted. Invalid
signature leaves the running claim and reservations untouched. A valid
signature attempt consumes its live controller session before final
admission checks, so it cannot be retried with a corrected stale revision.
Uncertain/disconnected/cancelled/retained partials remain unresolved and
retain the slot. The test-only challenge/authorization is limited to five
minutes, not a general long-title heartbeat or credential model.

Only successful authenticated acceptance runs one immediate SQLite
transaction: persist complete signed receipt and candidate-only immutable
evidence, consume nonce, CAS running→candidate-completed, delete the one
exact active slot owner row. Source asset/copy/physical identity, approval,
job and deterministic stage reservations are permanent. Another distinct
approved job can claim the now-free slot; a prior source/job cannot rerun.
On reopen completed evidence is checked against durable challenge,
authorization, pairing, signed receipt, source/candidate observations and
original history. Never promote, rename, erase, archive or update Plex.

## Rollback witness and failure mode

The separate inactive queue schema is v3. No v2 migration or adoption:
previous schemas were qualification-only and must not be deleted or
silently reused. Normal stores are explicitly terminal-disabled, have no
witness or terminal rows, and cannot use terminal provisioning/admission
methods. A terminal-enabled database cannot be opened by the ordinary
queue API. The terminal controller must reopen using the exact externally
recorded instance UUID and separately protected witness path.

The independent witness contains exact queue instance UUID, generation,
and deterministic hash of all bounded queue content (including revoked
flags, reservations, active slot, authorization/challenge/receipt rows).
Stable exclusive sidecar file locks serialize terminal operations. Every
mutation checks the database and witness, increments generation, commits
the state and atomically replaces the witness with a flushed new record
while holding the lock. A crash between database commit and witness
replacement, leftover pending witness, missing witness/lock, old database
copy, altered content, or foreign instance fails closed. Do not auto
repair, re-adopt, roll back transactions or waive mismatch. A legitimate
backup/restore/reconciliation protocol requires independent trusted
administrator review. The witness cannot detect **joint rollback of both
database and witness by a trusted administrator**; a physically separate,
ACL-protected and independently retained witness lineage is a deployment
prerequisite, not satisfied merely by this test harness. On Windows,
physical Volume GUID path comparisons reject overlapping/aliased folders;
on Linux synthetic unit tests require ordinary separate directories.

## Qualification

The self-contained invented receipt console retains default quarantine mode;
explicit fourth argument `TERMINAL` enables only the new isolated fixture.
It creates actual generated reviewed-PPS AVC input, protected native
candidate, immutable completed journal, paired signer, read-only completed
receipt re-verification, exact administrator authorization, signed
candidate-completed evidence and witness. The tests must show forgery/torn
journal/replay refusal, unchanged generated source/stage/journal hashes,
durable restart, permanent reservations, and a second genuinely distinct
invented source claim from inside the original paired source directory
without encoding it or remapping its opaque root. Both invented source files
are included in the initial and final unchanged-byte baseline. All runtime/package bytes are
manifest hashed. No real title, user PC configuration, production state,
credential, media or release is needed.

Remaining app gates: independently provisioned version-pinned installed
worker identity and credential lifecycle, authenticated localhost worker
transport and durable dispatch/heartbeat/cancel/reconciliation, long-title
receipt finalization and fresh proof export, backup/restore and quiesce
generation, explicit deployment/manager capability and schema migration,
UI per-file approval/profile/queue controls, actual approved real-source
qualification (including normalized DTS). Physical archive, verified library
promotion and public release remain independent approvals.
