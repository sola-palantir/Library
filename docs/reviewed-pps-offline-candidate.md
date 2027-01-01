# Reviewed-PPS v2 protected offline candidate worker

This milestone adds a separate **candidate-only local worker**, not an API or
production media executor. Existing known-color RF20/NVENC profiles, v1 source
proof and v1 non-executable previews remain strict. The new worker contract,
profile identities and receipts are distinct; nothing consumes its result as
archive/media validation.

## Immutable source and output proof

Exact local approval binds complete v2 source review, original identity and
SHA-256, source-proof SHA-256, immutable RF20 or CQ24 profile, job, isolated
staging root and explicit full-title confirmation. Every new encode recomputes
v2 source proof through the original read-only pinned handle under the global
media-worker lease and pinned tools. Source proof must match the exact approval
before reservation; no generic color fallback, title-specific exceptions, or
HDR/opaque metadata acceptance.

CPU uses x265 RF20 slow. GPU uses NVENC P7 HQ VBR CQ24; no other CQ is implied
qualified. Numeric color values 2 preserve unspecified primaries, transfer,
and matrix; explicit limited range is allowed only by the source proof.
The fixed HEVC metadata bitstream filter writes those exact semantics, and the
independent output verifier must prove the actual explicit VUI and compatible
container/decoded frame metadata. x265 info=0 suppresses unqualified private
encoder signature; unqualified NVENC or any source/output syntax refuses.
No external commands, arbitrary paths or encoder arguments are accepted.

An exclusively created seekable candidate partial is fed by the existing native
job-object protected inherited descriptor (8 GiB, 40% CPU cap, two processes,
12-hour bound; exact source-size candidate cap and 50 GiB free-space reserve).
The same retained handle is verified; source and tool handle provenance are
checked, no output reopened by path for verification, no reservation released.
Full raw Matroska/HEVC SPS-PPS-VPS/NAL/packet reconciliation, exact independent
source frame semantics/timeline and SAR, left chroma, copied audio/subtitle
packet evidence, language/dispositions, chapters, duration, full decode, and
source/output SHA/identity are mandatory before checkpoint/publication. The
encode peak memory is recorded; proof subprocesses use the same enforced cap.

## Recovery and telemetry

The shared global worker lease and bidirectional full-title source asset/copy/
identity/job intent checks reject duplicate reservations. Durable immutable
intent, validated proof receipt and completed journal records are written
no-overwrite. Unvalidated/interrupted output is retained, never retried,
overwritten or deleted. Only an exact previously validated receipt, matching
source and candidate identity/hash and unambiguous path, may be reconciled.
Publication renames with no overwrite, then reopens the published candidate for
identity/hash verification. Source unchanged checks are repeated. A forged
receipt cannot replace command/profile/source or proof semantics. Recovery
does not re-encode. Candidate is never archive-eligible.

Existing progress milestones and live encoding-only fps/ETA are reused; 11/11
means candidate-ready only after verified publication and completion record.
Queued controls are not changed. Real user media execution and any production
enablement require separate approval and qualification of the exact worker,
source and encoder combination; Windows invented CPU and GPU gates are distinct.

### Generated NVENC timing metadata

Native invented NVENC output emits a regular prefix picture-timing SEI even
with extra and unregistered SEI disabled. The independent output verifier
requires the declared narrow HEVC NAL-only HRD syntax, exact hvcC parameter
sets, exact payload/field widths and one prefix timing payload per picture.
Direct container and full Annex-B SEI counts and byte digests must agree.
The immutable GPU profile additionally requires the observed 16-bit AU CPB and
6-bit DPB delays and exactly one timing payload/SEI NAL per picture; CPU
requires no such timing. No metadata is stripped as a workaround; HDR, timecode, unsupported SEI and
unqualified syntax still refuse. Exact native GPU qualification must pass the
same output checks as CPU.

The candidate's pinned GPU profile additionally requires the observed one SPS
short-term set (five negative references) and one qualified explicit reference
set per non-IDR coded picture, no slice selecting the SPS set, and at least one
IDR. The CPU profile retains its zero-SPS-set requirement. Exact counts and
hvcC/non-config digest evidence remain bound to the candidate receipt. Unknown
metadata, editorial timecode, HDR and unsupported syntax are not accepted.


### Selective DTS DefaultDuration proof

The default copied-stream digest check remains strict. A separately approved
immutable command may opt into the exact named DTS-HD MA DefaultDuration
representation proof; it applies only to one independently identified mapped
DTS digest difference with all other strict output predicates equal. Exact
raw packet proof hashes are never overwritten. The independently validated
normalization evidence is attached to the protected receipt, full output decode
and final original/output/tool checks remain required. See
[dts-default-duration-diagnostic.md](dts-default-duration-diagnostic.md).
