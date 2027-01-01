# Offline AVC unspecified-colour source proof

This milestone is **read-only**. It adds a narrowly scoped evidence pipeline,
separate from the existing strict protected RF20/CQ24/CQ25/CQ26 workers, and
two non-executable proof-bound candidate-preview identities. It does **not**
enable encoding, resume, archive eligibility, automatic routing, native
transport, API, browser execution, or release/deployment of a real source.

## Signaling, not assumed colorimetry

An AVC stream without declared primaries/transfer/matrix does not become
BT.709 because its dimensions are 1080p. ITU-T H.264 Annex E defines an
inferred limited-range value (video_full_range_flag=0 when not present) and
unspecified colour-descriptor semantics for absent fields. H.265 defines
corresponding syntax; the future candidate must preserve unspecified primaries,
transfer and matrix, not label them BT.709. The proof preserves the difference
between omitted vs explicit code2 and declared vs inferred limited range.

- [ITU-T H.264 recommendation, Annex E](https://www.itu.int/rec/dologin_pub.asp?id=T-REC-H.264-200305-S%21%21PDF-E&lang=s&type=items)
- [ITU-T H.265 recommendation, Annex E](https://www.itu.int/rec/dologin_pub.asp?id=T-REC-H.265-201304-S%21%21PDF-E&lang=e&type=items)

This is a proof of the admitted stream **signaling** interpretation, not an
assertion of the image's actual colorimetry. No tag is rewritten. Unknown,
reserved, conflicting or unsupported data is refused; there is no generic
"ignore missing colour" option in the strict worker.

## Immutable evidence schema

`AvcUnspecifiedSourceReview` binds worker-owned pinned root/path, exact source
SHA-256 and NTFS observation (length/ticks/file identity), positive reviewed
source copy/asset IDs, source-complete review and explicit language/role
choices. The complete review digest is part of
`AvcUnspecifiedSourceProof` (algorithm v1), alongside:

- Exact source, pinned FFmpeg/FFprobe SHA-256 and raw bounded probe/stream
  inventory digests, selected stream order and exact primary video index.
- Strict container metadata digest, video track identity, exact avcC, raw
  SPS/PPS hashes, block count, bounded container offsets, coded dimensions,
  raw triplet/range evidence, direct complete video Block payload bytes/hash,
  and ordered non-config AVCC NAL count/hash.
- Exact complete Annex-B SHA-256/length, NAL/parameter set/picture/SEI counts,
  raw SPS/PPS and parameter-set digests, ordered non-config NAL count/hash,
  and raw range/triplet flag interpretation.
- Whole video packet count/bytes/raw compact evidence digest and canonical
  ordered packet payload digest; whole decoded frame count/raw digest and
  separate effective semantic digest. The latter normalizes *only* proven
  effective limited-range signaling and unspecified triplet; raw observations
  are retained separately. Audio/subtitle copied-stream packet evidence and
  explicit reviewed stream mapping remain bound.
- Final repeat SHA-256/NTFS observation of the pinned source after all passes.

The direct Matroska video payload digest must match pinned FFprobe ordered
video packet payload digest. The independent AVCC non-SPS/PPS NAL sequence
must match the complete pinned FFmpeg Annex-B extraction sequence (canonical
size and raw NAL SHA-256 per unit). The only excluded sequence units are
parameter sets, which must individually match exact avcC hashes; this allows
the bitstream filter's parameter-set insertion without hiding an unexpected
SEI/NAL or a change to SPS/PPS. Decoded frame count, Matroska video block
count, FFprobe video packet count and AVC picture count must all agree.

## Narrow bounds and refusals

Only finalized seekable Matroska, one 8-bit progressive 4:2:0 AVC video,
even dimensions up to 1920×1080, known sample aspect ratio, maximum 60 fps,
source at most 100 GiB / six hours, and explicitly reviewed audio/subtitle
tracks. Unsupported packetization, attached media, duplicate/malformed
container elements, linked/encrypted/opaque metadata, laced video,
BlockAdditions/CodecState, mastering or conflicting color/HDR tags refuse.
Raw AVCC NAL/Block and EBML element/depth/metadata budgets are bounded;
the direct scanner reads only the necessary bounded metadata and video
payload portions. The complete extraction uses a fixed pinned FFmpeg
stream-copy/filter command from an inherited read-only seekable descriptor,
not a reopened media pathname, no disk output or arbitrary command flags.
Its streamed output is capped at exact source bytes (maximum 100 GiB); a
source with disproportionate parameter-set insertion may conservatively
refuse. The original job-object memory, process, CPU and wall limits remain.
Compact FFprobe inventory is capped 4 MiB, frame and packet evidence 1 GiB
per pass, strict row lengths/counts. Cancellation stops evidence generation;
no partial proof is returned.

The AVC parser admits only baseline/main/high progressive 8-bit 4:2:0
structural syntax in a narrow envelope and requires one identical raw
SPS/PPS configuration throughout. It independently parses SPS/PPS/VUI,
slice references/picture identities and conservative SEI syntax. Its SEI
allowlist validates buffering period, narrow progressive picture timing,
filler, recovery point and the canonical tightly checked textual x264
encoder signature (known UUID/options grammar); registered ITU-T T.35,
mastering/display/content-light/alternative transfer or every unknown SEI,
unknown proprietary/NAL extension, malformed RBSP, unexpected VUI,
non-identical parameter sets, invalid references, truncation, or budgets
refuse. It is not an entropy decoder; a full independent pinned FFprobe
decode is mandatory.

## Approval and output gate

An exact proof SHA is included in a separate
`AvcUnspecifiedCandidateRequest` along with source review, job ID, target
staging root, explicit confirmation and selected CPU or GPU **preview**
profile. The trusted local allowlist must contain its exact command digest.
`PrepareCandidateAsync` recomputes the complete pinned-source proof; proof
digest mismatch refuses. It returns a non-executable/non-archive
`AvcUnspecifiedCandidatePlan` and creates no files. The existing
`WindowsRf20CandidateWorker` explicitly rejects these identities.

A preliminary HEVC inventory filter rejects manufactured BT.709/known
triplet, HDR metadata, full or unknown output range, incompatible format
and changed SAR; it is **not** a HEVC bitstream proof or execution gateway.
A separate next milestone must parse raw HEVC output VUI/container signaling,
verify no unsafe dynamic metadata, compare exact effective frame timelines,
chapters and copied packets, preserve unknown triplet, validate decoded
output and exact source/output hashes, and reuse candidate-only publication
and recovery protections. Neither local candidate encoding nor production
activation is authorized by this proof.

## Qualification

Invented structural parser tests cover absent/code2 positives, exact byte
chunk invariance, full/known/reserved/HDR triplet, forged proof/approval,
changed SPS/PPS, malformed RBSP/EBML, unknown NAL/SEI, hidden registered HDR
payloads and container metadata, direct packet/NAL digest mismatches, frame
timeline/packet count mismatches, output triplet fabrication, cancellation
and budgets. The existing strict SDR policy tests remain.

The exact-head synthetic artifact workflow packages a separate
`run-avc-proof.ps1` qualification harness (invented AVC+PCM+forced SRT,
omitted-VUI and explicit code2 positives, BT.709 negative, false
proof/digest/approval, source hash unchanged, staging empty).
The explicitly approved `run-avc-readonly-proof.ps1` invocation is *only*
for separately authorized source-specific inspection after the invented
Windows qualification passes. It creates no media, can output a JSON proof
to an isolated evidence destination, and cannot encode. Instructions and
manifest/checksum requirements are in
[the native qualification README](../tests/Library.NativeCandidateQualification/README.md).

## Explicit optional progressive editorial clock policy (source-v2 only)

The reviewed-PPS v2 source review remains strictly rejecting embedded editorial
clocks unless the exact source-specific review and approval set include
the affirmative policy string
**discard-validated-progressive-avc-editorial-clock-v1**. The scope is omission
of optional editorial metadata during a separately approved candidate
conversion; it is **not** permission to encode, release, delete originals,
or mark a candidate archive-eligible. Source-v1 and existing default source-v2
approvals retain their original strict serialization and behavior.

This policy recognizes only the reviewed progressive, fixed-rate 24000/1001
AVC profile: VUI num_units_in_tick 1001 / time_scale 48000, pic_struct 0,
one clock slot and flag1, ct_type0, field-based flag1, counting_type1, full
timestamp, discontinuity flag1, non-drop, valid HH/MM/SS/frame ranges and
a signed 24-bit time offset. The existing validated HRD syntax supplies the
CPB/DPB delay widths; those transport timing bytes remain protected through
exact raw NAL proof. Complete payload alignment is checked. No clock may be
missing, duplicated, between slices, or left unconsumed.

The separate length-prefixed Matroska walk and Annex-B walk independently
parse every permitted clock, bind its fixed semantic fields including the
sign-extended offset in coded-picture order, and require identical SHA-256
histories. A complete FFprobe decode must also observe exactly one valid
SMPTE 12-1 clock and matching timecode tag per progressive picture. The raw
frame digest retains this observation; playback frame semantics and all
other source hash, frame/timestamp, selected-stream, metadata, colour, HDR,
interlacing, and opaque-SEI safeguards are unchanged. No sidecar or claim of
editorial clock preservation is made. A source with other clock syntax stays
refused.

Invented regression tests include real 48-picture encoded AVC with B-frame
reordering, editorial day rollover, positive and negative signed offsets
including extrema, and matching independent clock histories. This bitstream
grammar follows ITU-T H.264 Annex D.1.2/D.2.2. Native source-specific proof
still requires exact package provenance, pinned tool hashes and explicit
single-source approval.

For the read-only reviewed-PPS native harness, the invocation JSON may include
the top-level field editorialClockPolicy with the exact value above. Generate
and approve a **new v2 invocation digest** after adding this field. Omitting
the field retains the old strict path.

An already separately approved reviewed-PPS candidate worker recomputes the
same source proof on its pinned read handles before reservation/encoding.
The entire optional policy and matching independent histories are part of
that proof digest and candidate command approval. Only the affirmative GPU
command adds explicit s12m_tc=0; the CPU arguments are unchanged. The
independent HEVC output proof remains strict, including refusal of output
editorial clocks. The optional source-policy implementation has not encoded
any actual user media.
