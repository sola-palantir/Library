# Encoding progress and safe queue controls

This is a stacked development milestone. It neither activates full-title
native processing nor permits unqualified GPU/HDR encoding.

## Progress

The protected CPU/GPU candidate worker reports eleven explicit completed
milestones (source hash, preflight inventory, frames, copied packets, encoding,
candidate inventory, frames, copied packets, decode, and hashes, followed by
publication/reconciliation). Milestones are ordinal evidence, not a prediction
of how much wall time remains. The worker's complete source-frame count is the
encoding denominator. FFmpeg's machine-readable progress reports encoded frames
and measured fps; remaining frames divided by positive measured fps is an
**encoding-only estimate**. It excludes preflight, verification and publication.
Unknown or zero rates have no ETA; a 100% encoding phase still requires every
preservation check. Staged byte count is a resource guard, not percentage
progress. Managed native qualification now forwards actual authenticated progress into a witnessed durable candidate queue and browser, but only for the separately approved generated 48-frame fixture. Normal app remains catalog-only.

The native progress reader accepts complete bounded recognized progress blocks
from the inherited error stream, but preserves unexpected, malformed, incomplete
or regressing records and all tool diagnostics as stderr evidence. Existing
nonempty diagnostic failure policy remains. The total telemetry byte cap is
64 MiB with a 64 KiB diagnostic cap and a 4 KiB line cap; all original process,
candidate size, free-space, cancellation, and publication constraints remain.

For managed dispatch, every phase transition and at most one ordinary encoding
measurement per two seconds is sent (plus the first exact completed-frame
measurement). Observations keep contiguous transport report sequences; worker
and controller preserve the first report and most recent 1,023 in memory,
while the witnessed store persists the latest accepted snapshot. A result
still requires the first source hash and last candidate-ready observation,
not merely elapsed time or a truncated history. Twelve native worker hours at
two-second cadence are 21,600 ordinary samples, within the separate 32,768
bounded report limit; malicious unbounded traffic, sequence gaps, regressions,
or malformed metrics fail closed. Evicted in-memory observations never cause
sequence reuse. The returned history for short qualification runs remains
complete; after capacity, gaps are presentation retention only, not missing
transport data. The existing 64 MiB native parser cap is unchanged.

The existing local bounded sample UI reports four measured milestones and the
current phase; it does not claim a frame-based ETA without full encoder evidence.
The Jobs view and sample review share a progress component, and the browser
test exercises both current-phase frame data and distinct overall milestones.
Stale status suppresses rate/ETA and motion. Processing is never reported
completed merely because encoder output reached its frame count.

## Queue controls

Only the existing **local** sample jobs support pause/resume as a durable queue
hold before execution. The database update and audit are atomic. The worker
claims a queued sample with a compare-and-set, so whichever transition wins
prevents the other; an already claimed/running sample refuses pause. A paused
sample holds the existing source reservation, occupies one of the 100 queue
slots, and survives server restarts. Resume returns the same approved payload
to the queue; no approval is bypassed. Cancel while paused marks the held job
cancelled without starting an encoder or touching its source. Withdrawal still
requires a terminal/non-active state.

A running full-title encode cannot safely suspend/resume: FFmpeg and the
seekable container have no proven resumable checkpoint. The UI explicitly says
running sample pause is unsupported and offers existing cancellation. Native
cancellation terminates its job tree and retains any staged candidate; output
cannot become archive-eligible. A future batch scheduler can pause between
validated files and retain remaining queued work; no batch scheduler or process
suspension is added here.

## Verification gates

New unit tests cover queue claim versus pause, cancellation of paused work,
unsupported job refusal, malformed telemetry and error preservation.
The Windows native path must be independently requalified with pinned FFmpeg
including progress records and full preservation checks; no real-media test,
production job, Plex change or public release is performed by this milestone.

### Windows synthetic offset-regression fixture

The hosted Windows A/B test used the same inherited output, exclusive lock,
process budget, 1.5-second delay, monitor and 30-second caller deadline. In
[run 53054154795, job 164284634471](https://github.com/sola-palantir/Library/actions/runs/53054154795/job/164284634471), the original PowerShell `Start-Sleep` variant wrote the initial four bytes by 507ms, then 117 successful monitor observations remained at four bytes until caller timeout. The direct CLR `Thread.Sleep(1500)` variant passed all head/tail and live-tick assertions on the same runner. This isolates the flaky cmdlet-dependent fixture rather than the protected file monitor or encoder telemetry. The regression uses the direct CLR delay, unchanged 30-second deadline, exact eight-byte output assertion, multiple positive ticks, and bounded timed diagnostics on failure. No worker process, handle, resource, or validation policy is changed by this fixture correction.


## Longer real-source readiness (not activated)

Actual generated managed sessions retain the 48-frame fixture gate, 25-minute
process deadline, one-hour grant, five-minute signed receipt challenge, and
current contact freshness limits. The longer simulated telemetry stream is a
buffer/cadence regression, not an extension of those authority windows. A
future individually approved real full-title job needs explicit source/proof
and immutable policy approval; scoped, authenticated worker identity,
revocation and bounded active execution supervision. Separate receipt
re-verification authority is described below. Long verification must not
be hidden by an invented overall ETA or treated as a successful completion.
The UI reports encoding FPS/ETA only while encoding and clear discrete proof
milestones afterward; the browser polls every three seconds and can miss short
phases. Queue-only pause/resume keeps the existing approved payload; running
encode cancellation remains revision-bound and cooperatively stops the native
job tree/retains uncertain evidence. Do not suspend FFmpeg, auto-retry, release
a slot, or widen approvals to make a long job finish.


## Authenticated receipt re-verification and explicit lifetime

After native candidate-ready, the managed controller sends its independently
approved persisted terminal challenge. The native exporter reopens only the
already completed candidate and exact source, invocation, journal, and tools
under pinned read-only handles, independently re-proves source and output,
fully decodes and verifies hashes before signing. Every actual strict reproof
phase change (receipt source hash, source inventory/frames/packets, output
inventory/frames/packets/decode/hashes, final receipt hash) is sent on the
authenticated private transport. During longer phases, a 30-second heartbeat
repeats only the current actual phase, with exact contiguous receipt sequence,
challenge session, immutable command and claim. No synthetic percentage or
encoder ETA is implied. The controller persists only the latest valid phase
and contact in the witnessed state; the 2,048-report bound covers twelve hours
of 30-second liveness and ten transitions. Replay, skipped/regressing phase,
wrong session/claim, cancellation, stale contact, expired authority, restart
and torn state refuse the update. An untrusted browser cannot report it.
The UI distinguishes receipt re-verification from native candidate-ready
11/11, and completion requires the exact independently verified signed receipt.

The legacy/default challenge remains limited to five minutes. A distinct
administrator-approved immutable terminal authorization may select
`bounded-full-title-reproof-v1` to explicitly permit up to twelve hours of
receipt reproof within the exact already-provisioned pairing, approved
command, claim and grant/approval expiration (existing maximum 24 hours).
The policy is included in the persisted authorization, challenge and signed
payload; an unpaired/legacy challenge cannot select it. No automatic renewal
or extended deadline starts from a heartbeat, phase or result. The long
challenge requires the complete final reproof phase and current authenticated
contact (less than five minutes old), as well as the original full signed
receipt proof, before candidate-only terminal acceptance. A stopped,
revoked, expired or restarted session remains review-required; no auto retry
or slot release.

The generated-only app still uses the five-minute default challenge, one-hour
grant, 25-minute session timeout and exact 48-frame fixture. The new long
lifetime path has deterministic virtual-clock tests, not live authorization
or real long-title execution. Before enabling any actual reviewed plan, an
administrator must separately authorize the exact pinned source and profile
proof, immutable configuration/paths and program provenance, a sufficient
but bounded grant for both native processing and independent final reproof,
and this explicit lifetime policy if needed. The current generated admin
plan and Companion entry intentionally refuse real source media. The worker
does not yet support general lease renewal or execution-phase liveness during
long non-encoding phases; separate lifecycle supervision, protected installed
identity/witness, restart reconciliation and review of retained outputs remain
gates. DTS normalized terminal and HDR dynamic preservation remain disabled.
