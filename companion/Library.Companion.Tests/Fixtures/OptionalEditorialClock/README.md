# Invented optional editorial clock fixture

These small compressed regression fixtures contain **no user media**. FFmpeg
7.1.6 generated 48 progressive 128x72 testsrc2 pictures at 24000/1001 fps in a
streamed AVC Matroska with generated 440 Hz test tone, two invented SRT cues
and two invented chapter labels. x264 generated B frames, HRD and a conventional
encoder signature. A disposable in-memory fixture-only writer updated both
the generated avcC SPS and repeated SPS to signal 1001/48000 fixed-rate timing
and a 24-bit HRD time offset, and populated one progressive full non-drop
clock in every picture-timing SEI, retaining original CPB/DPB fields.
The fixture uses odd positive and negative offsets, signed 24-bit extrema,
day rollover from 23:59:59:20 and an editorial jump. Its clock order follows
presentation timestamps, not coded-picture order. A rebuilt finite Matroska
contains the same invented packet timestamps and nonvideo payloads and its
exact 2002ms duration; obsolete
streamed seek metadata is omitted.

The H264 file is an independent FFmpeg stream-copy extraction with the
h264_mp4toannexb bitstream filter. The frames TXT is FFprobe's independent
decoded-frame compact output with the exact fields used by the opt-in
inspector. The test requires identical direct/Annex-B clock histories, raw NAL
proof, and complete decoder count; it does not preserve or re-emit clocks.

Uncompressed SHA-256 (recorded when generated in isolated cloud scratch):

- invented.mkv: 8b2d06908f0c698727b5c7487d4a3a930af797cad8dab69573babd45d27db915
- invented.h264: 2ad8606174e7d3cd0118bdee086e2a92dc21d480c22e365e3c6bbb97409d8f2f
- invented-frames.txt: bb0626394b22b09dddaaf81e96f327dd9e0d9c0b80e7510df1f66e64c5994869

The underlying video/audio/subtitle material is entirely generated test content.

The independent coded-picture semantic digest from the FFmpeg bitstream trace is
0c5cfcaa9246a10fd25910bedf97df59ec951d2f147391a9a9d023772de45919.
