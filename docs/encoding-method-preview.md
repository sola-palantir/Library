# Encoding method routing preview

This milestone extends protected candidate configuration and the Media Review UI.
It does **not** make production full-title jobs available through API, worker CLI,
or the browser. The existing RF22 sample path and archive qualification contract
remain unchanged. Originals are never overwritten.

| Method | Profile | Intended scope |
| --- | --- | --- |
| CPU Archive | libx265, RF20, slow | Protected, locally approved 1080p H.264 limited-range SDR candidate |
| GPU Fast (default) | hevc_nvenc, p7, HQ, VBR, CQ24, bitrate 0 | Candidate only, further Windows/GPU full-title and playback qualification required |
| GPU Fast alternatives | Same, CQ25 or CQ26 | Explicitly selected, separately approved candidate |

The RF20 CPU profile constant and serialized command identity are unchanged. NVENC
profiles carry CQ in separate immutable identifiers; approval of one command
does not approve another. No arbitrary quality, encoder flags, or fallback
encoders can be supplied. The existing protected worker independently enforces
source identity/hash, reviewed stream selection, format/color/range and resource
budgets, complete decoded frame timing and metadata evidence before encoding,
copied packet evidence, staged publication, collision handling, reconciliation,
and non-archive eligibility.

## HDR and mixed selections

Media Review offers an encoding-method preview for the current inspection and
batches of at most 20 catalog files or imported FFprobe JSON files. Each file
has a separate row and recommendation. Bounded stream inspection can detect
positive Dolby Vision / HDR10+ / static HDR signals, but cannot establish absence
of metadata from all frames. Imported observations are unverified. Unknown is
not absence; an SDR-looking source is provisional until a protected complete
preflight. Missing, malformed or unqualified sources remain blocked.

Detected HDR blocks GPU and recommends CPU preservation review. CPU execution
of HDR sources is not enabled: the offline Silo result is not native-worker
qualification. There is no automatic method switch, metadata stripping, or
executable batch. Track selection and full source identity approval remain
separate gates. GPU qualification must run on Windows on a suitable NVIDIA
device, including exact packet/frame preservation, quality, and playback review.
Only explicitly approved synthetic/qualification inputs may be used.

## Native seekable output regression

Windows pinned FFmpeg 9.0.2 synthetic tests reproduced the old inherited stdout
mask `0x120116` failure: exit -13, zero bytes, “Error opening output fd::
Permission denied”. The same exclusive output with `FILE_READ_ATTRIBUTES`
(`0x80`) added wrote 94,017 bytes and passed pinned FFprobe. Only the seekable
partial gets that additional access; pipe stdout/stderr, share-none owner,
no-delete/no-read-data child access, source identity and validation remain
unchanged. No pathname reopening is introduced. Native failures include a
sanitized bounded stderr summary and signed exit code.

A committed explicit Windows regression entry point,
`Library.Companion.Tests.NativeSeekableFdQualification.Run(parent, toolsRoot)`,
generates its own four-second 1080p source via the unchanged pipe, encodes fd→fd under
the protected job envelope, probes the output by the inherited descriptor and
checks the source digest. It requires local pinned binaries and an isolated
synthetic NTFS parent; the ordinary CI unit test also asserts the exact access
mask delta. The full candidate harness separately qualifies the worker.

A second native synthetic run revealed an independent seek-position defect:
the encoder wrote a nonempty candidate whose EBML header had been overwritten
by a Matroska Cluster; inventory validation correctly refused it. .NET's
`FileStream.SafeFileHandle` getter synchronizes the OS seek position
([runtime implementation](https://source.dot.net/System.Private.CoreLib/src/runtime/src/libraries/System.Private.CoreLib/src/System/IO/Strategies/OSFileStreamStrategy.cs.html)).
During encoding the child and parent share one file offset via the duplicate
handle, so the monitor now caches the raw handle before launch and uses only
offset-independent `RandomAccess.GetLength` while the child owns that offset.
The managed stream is not accessed until after the monitor and child exit.
The CI regression writes two delayed invented strings to force repeated live
monitor ticks and checks both survive in order. The pinned FFmpeg regression
uses a longer invented 1080p RF20 encode with positive monitor ticks and checks
the EBML header and FFprobe inventory. Bounds and all existing verification
gates are unchanged.

Controlled pinned-Windows A/B with the same invented source and thirteen
monitor ticks in each case reproduced this exactly: repeated getter access
produced a 5,227,935-byte malformed candidate (Cluster at offset zero,
FFprobe exit 1); cached handle produced 5,231,397 bytes with an EBML header,
FFprobe exit 0, three expected streams and two chapters. Source hash was
unchanged. This proves the cursor mechanism, not an HDR or GPU qualification.

### Hosted Windows fixture timing correction

The existing offset-monitor regression used PowerShell's `Start-Sleep` after writing/flushing its first four-byte marker. Hosted Windows occasionally stalled in that cmdlet-dependent fixture. A controlled A/B on identical worker/handle/deadline conditions in [run 53054154795, job 164284634471](https://github.com/sola-palantir/Library/actions/runs/53054154795/job/164284634471) showed the original variant wrote four bytes by 507ms but never wrote the tail despite 117 successful monitor ticks; the direct CLR `Thread.Sleep(1500)` variant passed the exact same headtail, positive-tick and 30-second assertions. The fixture now uses the direct CLR delay and retains bounded timed failure evidence. Protected worker production source and policy are unchanged.
