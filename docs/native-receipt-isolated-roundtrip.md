# Isolated signed native completed-journal roundtrip

This slice adds a practical, **invented-fixture-only qualification path** from
the real reviewed-PPS Windows candidate worker to the durable API quarantine.
No application service, listener, route, UI, worker dispatch, credential
provisioning, catalog/deployment change, archive or library promotion is
registered. The queue still cannot admit a verified successful result or
release its singleton active slot.

## Native read-only exporter

`WindowsHevcUnspecifiedOutputInspector.ExportCompletedReceiptAsync` checks the
exact locally approved historical invocation JSON bytes, path, package
commit/tree and command digest against the controller's claim-bound challenge.
Only the explicitly configured source/staging/state/tool roots are opened,
pinned and checked for physical nonoverlap; no absolute path is sent in the
receipt. The existing worker lock is held read-only to prevent concurrent
exclusive worker journaling, and the existing intent, validated and completed
journal records must be exact canonical JSON bytes. Their hashes must match
the approved immutable command and exact single completed result. A missing,
torn, diverging or retained-partial state fails closed, never repairs, retries,
renames, deletes or writes any native files.

The exporter independently rehashes the original and final stage file using
pinned read-only handles and checks exact file observations and single-link
candidate identity. It pins the qualified FFmpeg and FFprobe binaries and
repeats the full reviewed-PPS source proof and the independent HEVC output
proof and full decode on the final stage file, rechecking all source/candidate/
tool/journal/invocation hashes. The historical output proof refers to the
pre-publication partial path; only path-dependent comparison fields may be
normalized for exact comparison with fresh final-path proof. Actual fresh
proof is never relabeled. The completed native result JSON is returned with
the digest-bound fresh re-verification evidence.

**Limit:** the previously qualified DTS normalization evidence binds the
original partial path. This slice explicitly refuses a completed result with
non-null DTS normalization (rather than weakening path/semantic checks).
Strict packet-preserving CPU RF20/GPU CQ24 output is the initial invented
qualification. A separate final-path DTS re-verification qualification is
required. HDR/unknown metadata and all earlier source/profile restrictions
remain unchanged. No user media is processed.

## Local pairing and one-use ingress

The isolated controller generates an ephemeral P-256 signing key only in
memory and pins the exact SPKI public key for a single receipt session. A
random session UUID and 256-bit nonce bind the exact queue instance, claim,
worker installation commit, capability/grant/approval, reviewed invocation
digest and public key hash. Challenge expires within five minutes and within
grant/approval validity. This is deliberately bounded for invented fixtures;
long whole-title re-verification requires a separately qualified authenticated
lease/heartbeat and one-time final-result challenge protocol, not an expiry
bypass or an unbounded session. The exporter signs only after the complete native
re-verification; the signature covers canonical bounded JSON, original native
result bytes, fresh evidence and exact challenge. Shared receiver validates
strict JSON fields/digests, historical partial/final identity, P1363 P-256
signature and independently pinned key/challenge, not values supplied as
trusted by the sender.

`NativeReceiptLocalSession` is an in-process serialized ingress seam, not a
network listener or production worker registration service. It independently
resolves the current exact persisted claim, active-slot owner and raw revocation
flags in a single read-only transaction before issuing a challenge. Wrong key/signature/nonce,
altered evidence, expiry or replay is refused. A valid signed payload consumes
the session before its revision-checked durable quarantine transaction.
Failed persistence/expired/revoked/cancelled state cannot be retried under
that nonce. No key, credential or challenge is saved in user configuration.
Process restart loses session authority; the durable state and reservations
are not auto-dispatched or reset. The accepted result remains **unverified
review-required** (ephemeral key does not prove the identity of an installed
worker), with permanent source/stage reservations and active slot retained.
No caller assertion or signed digest becomes terminal evidence.

## Qualification and next gate

The new console harness is compiled and packaged exclusively from the exact
committed checkout, with the existing invented AVC dynamic-PPS fixture
generator. Its private self-contained Windows x64 .NET 10 / ASP.NET Core 10
and SQLite runtime files are manifest-hashed in the qualification package;
no system runtime installation, API host or production deployment is needed. It creates its own queue, state, stage and local invocation in
isolated scratch, runs the real native reviewed-PPS worker once, reads the
actual completed journal/result through the exporter and sends the serialized
signed result through the API ingress. The harness must prove original
source, final candidate and journal bytes are unchanged by export; verify bad
signature, replay, durable restart and no reservation release. See the native
qualification package README for invocation. Cloud packaging/build and
synthetic contract tests are distinct from native Windows runtime
qualification; do not report native pass until actual artifact execution.

The remaining production gate is independently provisioned, version-pinned
installed worker identity and credential store, authenticated local transport
and durable one-time state across restart, native process/dispatch authority
and exact verified result/reconciliation protocol. An isolated ephemeral key
and controlled fixture do not establish installed-worker authority. Qualify
negative native journal/retained output corruption and expiry/cancel/
disconnect/crash, full authenticated native proof artifacts (including exact
fresh output proof and durable completed-journal evidence), trusted restore
generation and source/stage identities. Only then can an independently
verified candidate-only receipt and singleton slot release be atomically
committed. No generic retry, original deletion, promotion or archive
eligibility. Deployment and UI remain separately gated.
