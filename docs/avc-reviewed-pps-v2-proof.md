# Explicit read-only reviewed AVC PPS variation proof (v2)

This is a distinct locally approved source-proof algorithm, not a candidate
execution profile. V1 still refuses any byte-different in-band PPS and its
proof shape/approval and preview rules remain unchanged. V2 cannot produce a
v1 candidate plan or an executable/archivable result.

## Narrow variation envelope

The avcC baseline SPS/PPS are exact canonical encoded bytes. Every SPS remains
byte-identical to the baseline. V2 admits only changes in two complete PPS
RBSP syntax elements: `weighted_pred_flag` and `pic_init_qp_minus26` within
legal H.264 eight-bit bounds. Each PPS is independently parsed with bounds
and strict trailing bits, same IDs and same referenced SPS, and all other
syntax and scaling-list semantics must equal baseline. No changes to slice
groups, entropy coding, reference defaults, interlace flags, switching,
deblocking, chroma offsets, scaling-list syntax or custom extensions are
allowed. No SEI whitelist changes: existing buffering period, picture timing,
recovery point, filler and narrowly parsed x264 signature support remains.

The direct Matroska length-prefixed block scanner and independent complete
Annex-B scanner both seed their state with the exact avcC baseline. They
record the bounded set of distinct PPS hashes (including baseline), a
canonical ordered transition digest seeded with baseline hash that ignores
only identical immediately active repeats, and the canonical active PPS
hash at each VCL NAL. Each VCL prefix references the reviewed PPS ID and
a continued picture cannot change its active PPS. The native bitstream filter
may inject redundant identical config NALs, but any injection that changes
the effective transition history or per-VCL state causes mismatch and refusal.
The variant-set digest, transition count/hash, active VCL count/hash and
baseline hash must agree exactly between the two paths, plus all existing
independent raw packet, NAL, frame, selected-copy stream, inventory, source
SHA/observation and pinned-tool evidence. Bounds are part of proof validity.

The result explicitly names `avc-unspecified-colour-reviewed-pps-whole-title-v2`,
contains the same complete source evidence under the v2 algorithm identity and
both independent variant histories, and sets executable and archiveEligible
false. A distinct explicit review digest is necessary, including the algorithm,
not a prior approved v1 digest.

## Synthetic qualification

The invented harness independently generates two 1080p 24-frame x264 segments
with identical SPS and different legal weighted prediction PPS flags, combines
their raw streams, and remuxes with invented silent PCM and subtitle. The
CRC-free synthetic remux is retained unchanged. If the muxer adds the exact
unique bounded left chroma pair, a separate invented fixture copy sets only
those two container fields to code 0 (unspecified), preserving encoded payloads
and offsets. This deliberately creates the existing source envelope rather
than relaxing the parser. V1 must refuse the changed PPS; v2 must show exactly
two variants, one transition and 48 matching VCL states plus 48 pictures,
frames, packets and Blocks. Malformed PPS, prohibited fields/scaling, wrong
references, middle-picture changes, ordering/hash tampering, unsupported SEI,
and fabricated approvals are refusal tests.

Native qualification is exact-artifact Windows only. Actual source proof
requires separately approved read-only invocation; no source path or source
bytes are checked into repository. If any actual unsupported syntax remains,
refuse rather than generalize a private title's bytes.
