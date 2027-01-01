# Diagnostic-only DTS-HD MA Matroska duration normalization

This draft adds **no executable workflow, publication, archive approval, retry,
or production gate change**. The original raw copied-packet mismatch remains a
refusal. The only purpose of this code is to test a source/candidate-bound,
affirmatively reviewed diagnostic of one observed container representation change.

## Evidence and rationale

Matroska RFC 9559 defines Segment TimestampScale in ns per tick (default
1,000,000 ns), TrackEntry DefaultDuration as ns per Matroska frame, and
FlagLacing as permission for lacing rather than a statement that all blocks
use lacing. See [RFC 9559](https://www.rfc-editor.org/rfc/rfc9559.html).
512 samples at 48,000 Hz equal 10.666666... milliseconds. A 1ms Matroska
timestamp lattice necessarily quantizes packet positions. The actual candidate
diagnostic observed an A_DTS track with source DefaultDuration 10,666,667 ns,
output omission, source default/permitted lacing and output disabled lacing,
and matching audio payload/timestamp history despite a 10/11ms versus 10ms
reported packet-duration sequence. Neither changing DefaultDuration nor
changing a muxer is evidence of safety on its own.

The independent experiment found matching packet and decoded audio-frame
histories. The new comparator permits only that exact shape, not arbitrary
duration tolerance, codec changes, resampling, timestamp drift, or frame loss.

## Implemented separate read-only native driver (not a production operation)

1. Require a separate exact local approved review digest, binding source and
   candidate file identities, whole-file SHA256 values, source proof SHA256,
   independently recomputed diagnostic SHA256, stream indexes, actual
   Matroska TrackNumbers and exact installed FFmpeg/FFprobe tool hashes.
2. Acquire and continuously hold the same read-only verified handles used
   for original full source and candidate proofs. Hash both files before
   and after the entire diagnostic. Validate separately approved prior receipt digests and exact bound
   whole-file hashes, re-evaluate unchanged strict mismatch predicates, and
   freshly probe inventory from those handles (no redundant video decode), never accept externally asserted rows,
   digests, track metadata or source/candidate path strings as trusted data.
3. Reuse unchanged source and HEVC grammar, video-frame/presentation timing,
   container, chapter, selected track inventory and every other strict
   copied-track predicate. Explicitly prove exactly one DTS audio digest
   mismatch; all other raw copied stream proofs remain exact. The existing production Match is not modified here. Do not substitute
   the normalized evidence into any strict receipt.
4. Independently read raw Info and TrackEntry using the supplemental reader
   after the ordinary strict Matroska proof; derive both track observations
   from the independently verified FFprobe stream inventory. Validate exact
   A_DTS/codec dts/profile DTS-HD MA, 48 kHz, s32p six channels 5.1(side),
   1/1000 timebase, explicit 1,000,000 ns TimestampScale in both source and candidate (the
   source-omission assumption was disproven by direct raw Info inspection), source DefaultDuration 10,666,667 ns and
   permitted/default FlagLacing versus absent candidate DefaultDuration
   and explicit FlagLacing=0. Reject duplicate/ambiguous metadata.
5. Collect four complete ordered bounded compact histories from those handles:
   source/candidate DTS selected packet rows (flags, side data, raw digest,
   PTS/DTS/duration/size/payload SHA) and source/candidate decoded audio frame
   rows (PTS/DTS/best, nb_samples/sample_fmt/channels/channel_layout and
   AVMatrixEncoding side data). Strictly parse the pinned tool's exact
   row grammar, reject duplicate/unknown fields, missing/extraneous rows,
   non-success/timeout/truncated streams. AVMatrixEncoding is verified as the exact
   exposed side-data type; raw side-data payload values not exposed by the
   pinned compact probe are not claimed as independently compared. Identical
   compressed payloads and decoder tool/track settings provide a separate
   deterministic check. Do not use output summaries or
   sampled histories in place of the complete ordered rows.
6. Compare in lockstep (bounded streaming, one packet and decoded frame
   per file per step) using the pure comparator. Recompute the original
   source/candidate raw copied-packet proof hashes byte-for-byte (rather than
   trusting the previous reports) and verify both match their independently
   recomputed strict receipts. Only source 10ms or 11ms to candidate 10ms is
   permitted; require both source durations present and each source/candidate
   presentation/decode timestamp exact. Separately, the actual complete 1ms
   lattice histories have exactly 10, 11 and 12ms adjacent PTS steps,
   so allow only these identical source/candidate steps and record their
   histogram (not a 12ms tolerance). Require per-row payload SHA/size/flags/side
   data exact, 512 samples per each matched frame and exact first/end/sample
   totals. Normalized evidence and raw evidence have different meanings and
   both must be retained; neither can replace the other.
7. Return a distinct diagnostic receipt (non-executable, non-archive-eligible
   unconditionally), retain source/candidate raw observations and exact
   review digest, revalidate file identities and bytes, and never publish or
   automatically repeat an encode. Any future production acceptance requires
   a separate reviewed implementation, actual invented codec/container fixture
   and native qualification, followed by approval.

## Scope and tests

Current tests use invented typed packet/frame rows and small invented EBML
metadata structures; they are not actual compressed DTS-HD MA media. The pure
comparison has no file access or tool execution. The separate driver uses
only read-only scopes and pinned FFprobe; four bounded channels stream
ordered rows from independent read handles. All original file and tool
identities and SHA-256 are rechecked after the comparison. The supplemental raw
reader is isolated and read-only. Its result is not by itself sufficient to
prove codec/packet/timeline preservation. A native synthetic DTS-HD MA
fixture is still required before considering integration. FFmpeg's built-in
DCA encoder produces DTS core, not DTS-HD MA; do not widen this rule to DTS
core or use protected media to create a fixture. An authorized synthetic
DTS-HD MA encoder or specifically licensed test asset would be needed.
