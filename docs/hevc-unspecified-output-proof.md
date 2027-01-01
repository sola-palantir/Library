# Independent HEVC unspecified-colour output proof (offline only)

This milestone is deliberately a verifier for a separately created test output, not
an encoder worker, publication receipt, archive approval or production activation.
Existing native SDR profiles and the immutable AVC source review remain unchanged.
No user media is included in the source, tests or package. Native Windows qualification
requires the exact committed harness artifact and pinned tool binaries.

## Proof envelope

* The reviewed original must freshly pass the existing whole-title AVC proof with
  exactly matching source observation, SHA-256 and proof digest. The separately
  approved output review binds source review, source-proof digest, and staged
  output SHA-256/observation; exact approval is required. Source and output handles
  remain read-only pinned; output one-link identity, distinct source/output IDs,
  separate local NTFS roots, and output size no greater than source are mandatory.
* Direct finalized Matroska scan independently validates hvcC VPS/SPS/PPS, raw
  video Block payload size/hash sequence, non-configuration HEVC NAL size/hash
  sequence, track count, 8-bit 4:2:0 format and bounded colour metadata. Unsupported
  container state, opaque track additions, unknown/HDR signalling and malformed
  structures fail closed. The exact hvcC hash must match FFprobe extradata.
* Fixed pinned FFmpeg stream-copy extraction via inherited read-only descriptor
  produces bounded Annex-B output into a syntax scanner, not a media file. Every
  parameter-set NAL matches the configuration; independently parsed NAL headers,
  VPS/SPS/PPS, VUI and SEI constrain single-layer progressive HEVC Main, one slice
  per picture, explicit limited range, absent or code-2 colour triplet, normative or explicit type-0 left chroma siting. Container chroma siting must be absent, both unspecified or exact left pair (horizontal 1, vertical 2); FFprobe source and output must both observe left. H.265 Annex E and RFC 9559 §§5.1.4.1.28.23–24 define these independent values. Only
  syntax explicitly allowed is accepted. No arbitrary user-data SEI, T.35,
  Dolby Vision NAL, static/dynamic HDR or unknown extension. x265 invented output
  uses `info=0` to avoid unqualified opaque encoder signatures; numeric
  `colorprim=2:transfer=2:colormatrix=2` avoids ambiguous text aliases.
* Container raw packet bytes/hash and non-config NAL count/hash independently
  reconcile against FFprobe packet evidence and Annex-B. Every decoded frame
  must report progressive yuv420p, exact dimensions/SAR, limited range, and
  unspecified primaries/transfer/matrix, with no arbitrary frame side data;
  frame count and semantic timeline hash must match original. Copied audio and
  subtitle payload/timing hashes, stream order, media type, codec config,
  language/title, dispositions, chapter timing/tags and duration are checked.
  A full clean video/audio decode and final source/output identity+hash check
  are required. Frame hashes represent metadata/timing, not visual fidelity.
* Output evidence reports exact review/source/output digests, pinned tool digests,
  complete structure/frame/packet/copied-stream/chapters evidence. It is not an
  authenticated publication receipt; both archiveEligible and executable are false.

## Limitations

This is a narrow synthetic-tested syntax subset, not a general HEVC conformance
decoder or proof of true colorimetry. Explicit limited range is allowed solely
because source proof establishes effective limited range. Unspecified color
primaries, transfer and matrix may not be manufactured as BT.709, BT.2020, PQ,
HLG or otherwise. Nonconforming syntax, uncommon parameter-set changes, opaque
SEI, multi-layer/temporal encodes and unqualified GPU output remain refused.
The exact future worker, resource controls/publication/recovery, encoder profile,
and actual source-specific qualification require separate gates. No real source
may be encoded using this verifier.

### Narrow generated HEVC HRD picture timing

The exact pinned NVENC synthetic output includes a prefix picture-timing SEI
(type 1) before each VCL picture, with VUI NAL HRD declared. The initial prefix
can arrive before `hevc_mp4toannexb` injects the hvcC parameter sets. The independent
direct Matroska scanner returns the exact bounded hvcC VPS/SPS/PPS bytes; the
Annex-B parser validates these before any prefix interpretation and still
requires actual byte-identical in-band VPS/SPS/PPS evidence. No arbitrary
unbound timing payload or omitted configuration is accepted.

Only the bounded, single-layer, NAL-only, no-sub-picture HRD syntax is admitted;
frame/field information, clock/timecode, DU complexity, VCL HRD and opaque or
HDR SEI remain refused. Every timing payload must use exactly its declared
removal/output-delay field widths and legal terminating alignment, be prefix
only, and associate exactly once with the next picture. Direct container
payload boundary parsing counts SEI NALs/type-1 payloads independently; exact
nonconfiguration NAL sequence hashes and both counts must match the full
Annex-B syntax proof. The existing bounded non-HRD SEI types remain unchanged.
This establishes syntax and association, not a general HRD buffer-model proof.

### Narrow generated HEVC short-term reference syntax

The invented pinned NVENC sample declares one explicit SPS short-term reference
set, five negative deltas of -1 each, use flags 11110, no positive references
and maximum decoded-picture buffering minus one of 5. Non-IDR slices explicitly
select their own non-interpredicted short-term set, never the SPS set. The
bounded parser verifies POC width, set cardinality (1–5 negative, 0–2 positive,
total ≤5), observed delta ranges and cumulative POC bounds, and positive
references marked used. Long-term, interpredicted and selected-SPS references,
other SPS patterns and unqualified temporal MVP are refused. The independent
raw-NAL digest and hvcC hashes still bind configuration and slice bytes before
and after Annex-B conversion. A complete independent decode remains mandatory;
this is structural evidence, not reference-decoder conformance. Zero-SPS-RPS
non-HRD behavior is unchanged.
