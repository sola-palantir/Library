# Invented 1080p optional editorial clock GPU qualification fixture

No user media: generated 48 progressive 1920x1080 testsrc2 pictures at 24000/1001 fps,
18 Mbit/s AVC source, with two 24-frame GOPs, reordered B pictures, 440 Hz
48 kHz PCM, two invented SRT cues and two invented chapter labels. The
source is large enough to make a meaningful CQ24 compression trial; this
does not itself prove hardware support or output savings.

Generating the initial source in a disposable scratch directory (FFmpeg 7.1.6):

    printf '1\n00:00:00,100 --> 00:00:00,800\nInvented cue A\n\n2\n00:00:01,100 --> 00:00:01,800\nInvented cue B\n' > invented.srt
    printf ';FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=1001\ntitle=Invented chapter A\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=1001\nEND=2002\ntitle=Invented chapter B\n' > invented.ffmeta
    ffmpeg -hide_banner -loglevel error -f lavfi -i testsrc2=size=1920x1080:rate=24000/1001 -f lavfi -i sine=frequency=440:sample_rate=48000 -i invented.srt -i invented.ffmeta -map 0:v -map 1:a -map 2:s -map_chapters 3 -t 2.002 -c:v libx264 -pix_fmt yuv420p -threads:v 1 -b:v 18M -minrate 18M -maxrate 18M -bufsize 36M -x264-params 'nal-hrd=cbr:pic-struct=1:b-adapt=0:keyint=24:min-keyint=24:scenecut=0' -c:a pcm_s16le -c:s srt -metadata:s:a language=eng -metadata:s:s language=eng -f matroska raw.mkv
    python3 generate-clock-fixture.py
    gzip -n -9 -c invented.mkv > invented.mkv.gz

The fixture-only Python writer updates the generated fixed SPS/VUI bit positions
and both repeated SPS and avcC, preserves CPB/DPB delays, adds a single
full progressive non-drop editorial clock to each picture-timing SEI,
and retains nonvideo payloads and timestamps. The clock values start at
23:59:59:20, cross midnight, jump editorially at the second GOP and
include odd signed offsets and both signed 24-bit extrema. Obsolete
index/CRC fields are omitted when rebuilding the finite Matroska.

The writer is exclusively for this exact generated source syntax, never
run by the product. The fixed bytes are authoritative: a fresh generation
can differ due to Matroska UIDs or encoder versions.

Exact uncompressed MKV: 4,545,857 bytes,
SHA-256 4cfa11087e4137182c3c1c2742d4ae4e98599ccdb87feaca7eadcc1200fa4736.

Exact compressed fixture: 4,465,774 bytes,
SHA-256 220e78ca25b193f57b6a1619ffa44f88a4b4b45c0a157e6087cb08c1694f3530.

Independent coded-picture clock canonical digest:
441b985fada7e3135020cee8c0b69262e7d151b8b5995cef28747fc1eaf8b7a5.

Validated in the isolated cloud with unchanged application parser classes:
direct Matroska and independent FFmpeg Annex B traversal agree on 48
pictures, 48 exact clock records, PPS history and nonconfiguration NAL
digest c4461ca464e5cc690cd6bc770485591aaa43816a18902b11296b0f1deb179ff9.
Independent FFprobe compact exact frame proof parses 48 clock-bearing
decoded pictures. FFprobe verifies 1920x1080, yuv420p, progressive frame
rows, left chroma location, limited range (tv) and unspecified triplet,
24000/1001, source duration 2.002s, one PCM, one SRT and two chapters at
0–1.001s / 1.001–2.002s. Native Windows hardware qualification pending.

The repository stores only the twelve numbered gzip chunks (part00–part11).
The native qualification packager reassembles those exact bytes, verifies
total compressed length and SHA-256, and packages the single gzip. This
avoids duplicating the same generated fixture in Git.
