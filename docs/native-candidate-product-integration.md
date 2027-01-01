# Candidate jobs in the actual Library application (qualification gate)

The default app is still catalog-only. Candidate native execution is **not**
enabled by any existing deployment, manager configuration, browser, route or
migration. This slice factors the previously qualified private-pipe session
into product-side `Library.Execution.DispatchChannel`,
`Library.Companion.ManagedCandidateDispatchWorker`, and the internal API
`ManagedCandidateDispatchController` . The native synthetic qualification console uses the
same product implementations; its fixture generation, exact launcher,
additional invented 48-frame proof checks, and cancellation/disconnect
test trigger remain separate. No duplicated transport or worker state
machine is maintained in the harness.

## Actual queue and UI

The real application's `/api/execution` reports
`candidateQueueEnabled=false` unless the explicit isolated fixture
configuration is accepted. The new **Candidate jobs** navigation and React
review/control surface is hidden by default. Native-candidate state and
controls return an explicit 404 when disabled.

With the qualification flag, the existing app creates a separate durable,
bounded SQLite queue and reads exact immutable approved commands and snapshots
in one audited transaction. It displays profile, source identity/proof,
policy, phase, observational milestones, frame count/FPS/encode-only ETA,
revision and candidate-only receipt evidence when present. Controls are exact
revision-bound Pause/Resume/Cancel requests; active work can request
cancellation only and never pauses an encoder. A stale or uncertain response
refreshes state without retrying. No browser grant/approval/claim/progress
submission, source-path input, worker launch, success promotion, media or
production route is exposed. The app fixture intentionally contains only
invented structural metadata, actual durable state transitions, and one
invented progress observation; it never fabricates a completed native receipt.

To exercise the actual app with **new empty scratch only**:

```sh
parent="$(mktemp -d)/library-candidate-product-qualification-$(python3 -c 'import uuid;print(uuid.uuid4().hex)')"
mkdir "$parent"
ASPNETCORE_ENVIRONMENT=CandidateQualification \
Library__CandidateQueueFixture=true \
Library__ExecutionBackend=windows-worker \
Library__DataPath="$parent/catalog" \
dotnet run --project server/Library.Api --no-launch-profile --urls http://127.0.0.1:5080
```

Launch the normal Vite development UI on its default loopback port, or use
the regular built client assets served by the app. The dedicated browser
qualification script starts/stops isolated actual app processes on loopback,
tests default-off, wrong-environment refusal, explicit-on, immutable review,
controls, reload and state-preserving negative requests. It does not access
any user media or production state. The qualification gate requires environment
`CandidateQualification`, exact IPv4 loopback bind, no additional Kestrel
endpoints, Windows-worker/catalog mode, no storage roots, local media tools,
read-only/live worker connection, restore or managed-start configuration.
The scratch parent must have the exact generated UUID name, be empty and
not traverse symlinks/reparse points. The catalog and queue are separate
siblings. The fixture deliberately refuses reuse rather than overwriting an
old queue, and requires a fresh scratch for another qualification run.

## Reusable managed transport

Shared canonical signed frame/DTO rules are unchanged: private inherited
pipes, bounded exact schema, directional contiguous sequence, one session and
pinned P-256 peer keys, no public listener. The product Companion core receives
only a trusted locally provisioned immutable invocation/configuration,
approved digests and installation commit/tree; it independently pins and
rechecks local NTFS source/state/stage/tools and invocation bytes, verifies
exact command and received durable claim, and runs the existing protected
native worker. Strict reviewed-PPS RF20/CQ24 SDR only. No managed optional
editorial clock, DTS normalization or unknown/HDR metadata execution is
qualified. It preserves signed actual native progress, cooperative stop,
full independent receipt proof and signed finish.

The internal controller accepts only an already manager-launched private
child process and independently reviewed provenance/digests from trusted
local code. It issues no generic path or executable from a browser/protocol
message, validates the original durable claim before start, persists actual
observations against its claim, honors durable stop requests and retains
uncertain active reservations. Its typed native result observation is
bound to the later independently signed receipt digest and the clean child
exit. Final terminal acceptance remains the exact existing paired ledger
and external generation witness gate. There is no controller registration,
automatic dispatch or grant issuing in the actual app.

## Remaining activation gates

Manager-controlled installer/approved executable and OS-protected worker
identity, key/root provisioning and revocation; actual service/claim dispatch
supervision and authenticated long-job progress/heartbeat/lease renewal;
cooperative cancel responsiveness and recovery/reconciliation across
restart/disconnect; verified optional DTS final-path and HDR dynamic metadata
paths (GPU must not strip Dolby Vision/HDR10+); real per-file reviewed
approvals and fail-closed routing; protected state/witness ACL and
backup/lineage/quiesce/upgrade gates; exact synthetic Windows end-to-end
qualification and separate explicit user-approved real source qualification
before enabling production. Candidate completion remains staging-only,
never archive/promotion, catalog mutation or source replacement.
