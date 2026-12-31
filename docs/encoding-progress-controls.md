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
progress. A full-title native progress object is local-only until the native
worker/API integration is qualified.

The native progress reader accepts complete bounded recognized progress blocks
from the inherited error stream, but preserves unexpected, malformed, incomplete
or regressing records and all tool diagnostics as stderr evidence. Existing
nonempty diagnostic failure policy remains. The total telemetry byte cap is
64 MiB with a 64 KiB diagnostic cap and a 4 KiB line cap; all original process,
candidate size, free-space, cancellation, and publication constraints remain.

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
