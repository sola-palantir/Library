using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Library.Companion;

// A container observation, not a determination of actual colourimetry. Matrix,
// transfer and primaries must remain unspecified. The AVC inspector separately
// proves SPS/PPS/VUI semantics and checks these exact configuration NAL hashes.
public sealed record MatroskaColourProof(
    long TrackNumber, ulong TrackUid, string CodecId, string CodecPrivateSha256,
    string SpsSha256, string PpsSha256, int NaluLengthBytes, int Width, int Height,
    string RangeEvidence, string ColourTripletEvidence, string MetadataSha256,
    long SegmentDataOffset, long SegmentEndOffset, long TracksDataOffset,
    long TracksEndOffset, int TrackCount, long VideoBlockCount,
    long VideoPayloadBytes, string VideoPayloadSha256, long NonConfigNals, string NonConfigNalSha256);

// HEVC is a separate observation contract. It cannot be substituted for a
// reviewed AVC source proof and contains no synthetic color assumptions.
public sealed record HevcMatroskaColourProof(
    long TrackNumber, ulong TrackUid, string CodecId, string CodecPrivateSha256,
    string VpsSha256, string SpsSha256, string PpsSha256, int NaluLengthBytes, int Width, int Height,
    string RangeEvidence, string ColourTripletEvidence, string MetadataSha256,
    long SegmentDataOffset, long SegmentEndOffset, long TracksDataOffset,
    long TracksEndOffset, int TrackCount, long VideoBlockCount,
    long VideoPayloadBytes, string VideoPayloadSha256, long NonConfigNals, string NonConfigNalSha256, string ChromaSitingEvidence,
    long SeiNals = 0, long PictureTimingSeiPayloads = 0);

// Narrow finalized Matroska subset, not a general demuxer. Element IDs and
// colour defaults: RFC 9559 (https://www.rfc-editor.org/rfc/rfc9559.html).
// Hash raw AVC frame payloads and NALs, seek over other payloads, and inspect every Cluster/BlockGroup header so
// metadata carried as BlockAdditions, CodecState or encrypted Blocks cannot
// be mistaken for an ordinary AVC track. Any unsupported structure refuses.
internal static class MatroskaUnspecifiedColourInspector
{
    private const long MaximumFile = 100L * 1024 * 1024 * 1024;
    private const long MaximumMetadata = 64L * 1024 * 1024;
    private const int MaximumCodecPrivate = 1024 * 1024;
    private const int MaximumElements = 8_000_000;
    private const int MaximumBlock = 64 * 1024 * 1024, MaximumNal = 16 * 1024 * 1024;
    private const uint Ebml = 0x1A45DFA3, Segment = 0x18538067, Tracks = 0x1654AE6B,
        Info = 0x1549A966, Cluster = 0x1F43B675, SeekHead = 0x114D9B74,
        Cues = 0x1C53BB6B, Chapters = 0x1043A770, Tags = 0x1254C367, Void = 0xEC, Crc = 0xBF;

    internal static MatroskaColourProof Inspect(Stream pinned, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(pinned);
        if (!pinned.CanRead || !pinned.CanSeek || pinned.Length <= 0 || pinned.Length > MaximumFile)
            throw new IOException("A bounded, seekable, finalized Matroska source is required.");
        var before = pinned.Position;
        try
        {
            pinned.Position = 0;
            using var parser = new Parser(pinned, cancellation, false);
            return parser.Inspect();
        }
        finally { pinned.Position = before; }
    }

    internal static HevcMatroskaColourProof InspectHevc(Stream pinned, CancellationToken cancellation = default) =>
        InspectHevcWithConfig(pinned, cancellation).Container;

    // For the independently parsed Annex-B proof only: expose exact hvcC
    // NALs in-process, never in the durable proof. The BSF can put prefix
    // picture-timing SEI before its injected parameter-set sequence.
    internal static (HevcMatroskaColourProof Container, byte[] BaselineVps, byte[] BaselineSps, byte[] BaselinePps)
        InspectHevcWithConfig(Stream pinned, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(pinned);
        if (!pinned.CanRead || !pinned.CanSeek || pinned.Length <= 0 || pinned.Length > MaximumFile)
            throw new IOException("A bounded, seekable, finalized HEVC Matroska candidate is required.");
        var before = pinned.Position;
        try
        {
            pinned.Position = 0;
            using var parser = new Parser(pinned, cancellation, true);
            var proof = parser.Inspect();
            var container = new HevcMatroskaColourProof(proof.TrackNumber, proof.TrackUid, proof.CodecId, proof.CodecPrivateSha256, parser.VpsHash,
                proof.SpsSha256, proof.PpsSha256, proof.NaluLengthBytes, proof.Width, proof.Height, proof.RangeEvidence,
                proof.ColourTripletEvidence, proof.MetadataSha256, proof.SegmentDataOffset, proof.SegmentEndOffset,
                proof.TracksDataOffset, proof.TracksEndOffset, proof.TrackCount, proof.VideoBlockCount,
                proof.VideoPayloadBytes, proof.VideoPayloadSha256, proof.NonConfigNals, proof.NonConfigNalSha256, parser.ChromaSitingEvidence,
                parser.SeiNals, parser.PictureTimingSeiPayloads);
            return (container, parser.BaselineVps(), parser.BaselineSps(), parser.BaselinePps());
        }
        finally { pinned.Position = before; }
    }

    // V2 is an explicitly selected, offline proof path, not a relaxation
    // of the established v1 inspector. Raw configuration is returned only
    // internally so the pinned Annex-B scanner can seed the identical state.
    internal static (MatroskaColourProof Container, AvcReviewedPpsEvidence PpsEvidence,
        byte[] BaselineSps, byte[] BaselinePps) InspectReviewedPps(Stream pinned, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(pinned);
        if (!pinned.CanRead || !pinned.CanSeek || pinned.Length <= 0 || pinned.Length > MaximumFile)
            throw new IOException("A bounded, seekable, finalized reviewed-PPS Matroska source is required.");
        var before = pinned.Position;
        try
        {
            pinned.Position = 0;
            using var parser = new Parser(pinned, cancellation, hevc: false, reviewedPps: true);
            var container = parser.Inspect();
            return (container, parser.ReviewedPpsEvidence(), parser.BaselineSps(), parser.BaselinePps());
        }
        finally { pinned.Position = before; }
    }

    internal static (MatroskaColourProof Container, AvcReviewedPpsEvidence PpsEvidence,
        byte[] BaselineSps, byte[] BaselinePps, AvcEditorialClockEvidence Clock)
        InspectReviewedPpsWithOptionalEditorialClock(Stream pinned, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(pinned);
        if (!pinned.CanRead || !pinned.CanSeek || pinned.Length <= 0 || pinned.Length > MaximumFile)
            throw new IOException("A bounded, seekable, finalized reviewed-PPS Matroska source is required.");
        var before = pinned.Position;
        try
        {
            pinned.Position = 0;
            using var parser = new Parser(pinned, cancellation, hevc: false, reviewedPps: true, optionalEditorialClock: true);
            var container = parser.Inspect();
            return (container, parser.ReviewedPpsEvidence(), parser.BaselineSps(), parser.BaselinePps(), parser.EditorialClockEvidence());
        }
        finally { pinned.Position = before; }
    }

    private readonly record struct Element(uint Id, long Start, long Data, long End)
    {
        public long Length => End - Data;
    }

    private sealed record Track(long Number, ulong Uid, ulong Type, string Codec,
        byte[]? Private, int Width, int Height, string Range, string Triplet);

    private sealed class Parser(Stream stream, CancellationToken cancellation, bool hevc, bool reviewedPps = false, bool optionalEditorialClock = false) : IDisposable
    {
        private readonly IncrementalHash metadata = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly IncrementalHash payloads = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly IncrementalHash nonConfig = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly IncrementalHash blockHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly IncrementalHash nalHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly byte[] payloadBuffer = new byte[65536];
        private (string Sps, string Pps, int NaluLength, byte[]? RawSps, byte[]? RawPps) avcConfig;
        private AvcReviewedPpsTracker? ppsTracker;
        private AvcEditorialClockTracker? editorialClocks;
        public AvcEditorialClockEvidence EditorialClockEvidence() =>
            (editorialClocks ?? throw Refuse("reviewed editorial clock unavailable.")).Complete(videoBlocks);
        public AvcReviewedPpsEvidence ReviewedPpsEvidence() =>
            (ppsTracker ?? throw Refuse("reviewed PPS baseline unavailable.")).Complete();
        public byte[] BaselineSps() => (avcConfig.RawSps ?? throw Refuse("reviewed SPS baseline unavailable.")).ToArray();
        public byte[] BaselinePps() => (avcConfig.RawPps ?? throw Refuse("reviewed PPS baseline unavailable.")).ToArray();
        private string vpsHash = "";
        private byte[]? rawVps;
        public string VpsHash => vpsHash;
        public byte[] BaselineVps() => (rawVps ?? throw Refuse("HEVC VPS baseline unavailable.")).ToArray();
        public string ChromaSitingEvidence { get; private set; } = "absent";
        public long SeiNals { get; private set; }
        public long PictureTimingSeiPayloads { get; private set; }
        // HEVC SEI RBSP is independently bounded, including the worst-case
        // emulation prevention expansion of a 64KiB payload.
        private const int MaximumSeiRbsp = 65536, MaximumSeiRaw = 98306;
        private byte[]? seiRbsp;
        private long videoPayloadBytes, nonConfigNals, allNals;
        private readonly Dictionary<long, uint> topLevels = new();
        private readonly List<(uint Id, ulong Position)> seekRefs = [];
        private readonly Dictionary<long, Track> tracks = new();
        private readonly HashSet<ulong> uids = new();
        private long metadataBytes, videoBlocks;
        private int elements, maxIdBytes = 4, maxSizeBytes = 8;
        private Track? videoTrack;
        private Element? onlyTracks;
        private bool infoSeen, clusterSeen;

        public void Dispose()
        {
            metadata.Dispose(); payloads.Dispose(); nonConfig.Dispose();
            blockHash.Dispose(); nalHash.Dispose(); ppsTracker?.Dispose(); editorialClocks?.Dispose();
        }

        private static IOException Refuse(string message) => new("Matroska colour proof refused: " + message);

        private int Byte(long end)
        {
            if (stream.Position >= end) throw Refuse("truncated element header.");
            var value = stream.ReadByte();
            if (value < 0) throw Refuse("truncated input.");
            return value;
        }

        // EBML element IDs retain the length marker. Sizes and block track
        // numbers remove it. All-ones sizes are unknown and deliberately refused.
        private ulong Vint(long end, int max, bool id)
        {
            var first = Byte(end);
            var marker = 0x80;
            var length = 1;
            while (length <= 8 && (first & marker) == 0) { marker >>= 1; length++; }
            if (length > max || length > 8) throw Refuse("invalid EBML variable integer width.");
            ulong value = (ulong)(id ? first : first & (marker - 1));
            for (var i = 1; i < length; i++) value = (value << 8) | (uint)Byte(end);
            var reserved = (1UL << (7 * length)) - 1;
            if ((!id && value == reserved) || (id && (value & reserved) == reserved))
                throw Refuse(id ? "reserved EBML element ID." : "unknown-size or reserved EBML value.");
            // IDs must use the shortest available width; 0x80, used by
            // ChapterDisplay, is valid under the Matroska schema.
            if (id && length > 1 && (value & reserved) < (1UL << (7 * (length - 1))) - 1)
                throw Refuse("non-canonical EBML element ID.");
            return value;
        }

        private Element Next(long end)
        {
            if (++elements > MaximumElements) throw Refuse("element count budget exhausted.");
            cancellation.ThrowIfCancellationRequested();
            var start = stream.Position;
            var id = (uint)Vint(end, maxIdBytes, true);
            var size = Vint(end, maxSizeBytes, false);
            var data = stream.Position;
            if (size > (ulong)(end - data)) throw Refuse("element extends outside parent.");
            return new(id, start, data, data + (long)size);
        }

        private void Skip(Element value) { stream.Position = value.End; }
        private void ExactEnd(Element value)
        {
            if (stream.Position != value.End) throw Refuse("element not completely consumed.");
        }

        private static void Once(HashSet<uint> seen, Element value)
        {
            if (!seen.Add(value.Id)) throw Refuse("duplicate element 0x" + value.Id.ToString("X") + ".");
        }

        private bool Global(Element value)
        {
            if (value.Id == Void) { Skip(value); return true; }
            if (value.Id != Crc) return false;
            if (value.Length != 4) throw Refuse("invalid CRC-32 payload size.");
            Skip(value);
            return true;
        }

        private ulong UInt(Element value)
        {
            if (value.Length is < 1 or > 8) throw Refuse("invalid unsigned-integer width.");
            ulong result = 0;
            while (stream.Position < value.End) result = (result << 8) | (uint)Byte(value.End);
            return result;
        }

        private byte[] Bytes(Element value, int limit)
        {
            if (value.Length < 0 || value.Length > limit) throw Refuse("metadata field exceeds byte budget.");
            var bytes = new byte[(int)value.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }

        private string Text(Element value, int limit = 4096)
        {
            try
            {
                var text = new UTF8Encoding(false, true).GetString(Bytes(value, limit)).TrimEnd('\0');
                if (text.Contains('\0')) throw Refuse("embedded NUL in metadata text.");
                return text;
            }
            catch (DecoderFallbackException) { throw Refuse("invalid UTF-8 metadata."); }
        }

        private void HashMetadata(Element value)
        {
            var length = value.End - value.Start;
            if (length > MaximumMetadata - metadataBytes) throw Refuse("cumulative metadata budget exhausted.");
            metadataBytes += length;
            stream.Position = value.Start;
            Span<byte> bytes = stackalloc byte[4096];
            while (stream.Position < value.End)
            {
                cancellation.ThrowIfCancellationRequested();
                var count = (int)Math.Min(bytes.Length, value.End - stream.Position);
                stream.ReadExactly(bytes[..count]);
                metadata.AppendData(bytes[..count]);
            }
            stream.Position = value.Data;
        }

        public MatroskaColourProof Inspect()
        {
            var length = stream.Length;
            var header = Next(length);
            if (header.Id != Ebml || header.Length > 4096) throw Refuse("invalid EBML header.");
            HashMetadata(header);
            Header(header);
            Element segment = Next(length);
            while (segment.Id == Void) { Skip(segment); segment = Next(length); }
            if (segment.Id != Segment || segment.End != length) throw Refuse("exactly one finite Segment covering the file is required.");
            while (stream.Position < segment.End)
            {
                var value = Next(segment.End);
                if (Global(value)) continue;
                if (topLevels.Count >= 1_000_000) throw Refuse("top-level element budget exhausted.");
                topLevels.Add(value.Start - segment.Data, value.Id);
                switch (value.Id)
                {
                    case SeekHead: HashMetadata(value); Seek(value); break;
                    case Info:
                        if (infoSeen || clusterSeen) throw Refuse("multiple or late Info elements.");
                        infoSeen = true; HashMetadata(value); InfoElement(value); break;
                    case Tracks:
                        if (onlyTracks is not null || clusterSeen) throw Refuse("multiple or late Tracks elements.");
                        onlyTracks = value; HashMetadata(value); TracksElement(value); break;
                    case Cluster:
                        if (onlyTracks is null || !infoSeen || videoTrack is null) throw Refuse("Cluster precedes reviewed Info/Tracks.");
                        clusterSeen = true; ClusterElement(value); break;
                    case Cues: HashMetadata(value); CueTree(value, 0); break;
                    case Chapters: HashMetadata(value); ChapterTree(value, 0); break;
                    case Tags: HashMetadata(value); TagTree(value, 0); break;
                    default: throw Refuse("unsupported top-level element 0x" + value.Id.ToString("X") + ".");
                }
                ExactEnd(value);
            }
            ExactEnd(segment);
            foreach (var reference in seekRefs)
            {
                if (reference.Position > long.MaxValue || !topLevels.TryGetValue((long)reference.Position, out var id) || id != reference.Id)
                    throw Refuse("SeekHead points outside verified top-level element boundaries.");
            }
            if (stream.Length != length || !infoSeen || !clusterSeen || videoTrack is null || onlyTracks is null || videoBlocks <= 0)
                throw Refuse("incomplete finalized single-video source.");
            var track = videoTrack;
            var config = track.Private ?? throw Refuse("missing AVC codec configuration.");
            var (sps, pps, naluLength, _, _) = avcConfig;
            if (videoPayloadBytes <= 0 || nonConfigNals <= 0) throw Refuse("missing AVC video payload evidence.");
            return new(track.Number, track.Uid, track.Codec, Hash(config), sps, pps, naluLength,
                track.Width, track.Height, track.Range, track.Triplet, Convert.ToHexStringLower(metadata.GetHashAndReset()),
                segment.Data, segment.End, onlyTracks.Value.Data, onlyTracks.Value.End, tracks.Count, videoBlocks,
                videoPayloadBytes, Convert.ToHexStringLower(payloads.GetHashAndReset()), nonConfigNals,
                Convert.ToHexStringLower(nonConfig.GetHashAndReset()));
        }

        private void Header(Element header)
        {
            var seen = new HashSet<uint>();
            var matroska = false;
            ulong idBytes = 4, sizeBytes = 8, docVersion = 1, docReadVersion = 1;
            while (stream.Position < header.End)
            {
                var value = Next(header.End);
                if (Global(value)) continue;
                Once(seen, value);
                switch (value.Id)
                {
                    case 0x4286: case 0x42F7:
                        if (UInt(value) != 1) throw Refuse("unsupported EBML version.");
                        break;
                    case 0x42F2: idBytes = UInt(value); break;
                    case 0x42F3: sizeBytes = UInt(value); break;
                    case 0x4282: matroska = Text(value, 32) == "matroska"; break;
                    case 0x4287: docVersion = UInt(value); break;
                    case 0x4285: docReadVersion = UInt(value); break;
                    default: throw Refuse("unsupported EBML header field.");
                }
            }
            if (!matroska || idBytes != 4 || sizeBytes is < 1 or > 8 || docVersion is < 1 or > 4 ||
                docReadVersion is < 1 or > 4 || docReadVersion > docVersion)
                throw Refuse("unsupported Matroska header profile.");
            maxIdBytes = (int)idBytes;
            maxSizeBytes = (int)sizeBytes;
        }

        private void Seek(Element master)
        {
            while (stream.Position < master.End)
            {
                var child = Next(master.End);
                if (Global(child)) continue;
                if (child.Id != 0x4DBB || seekRefs.Count >= 4096) throw Refuse("unsupported or excessive SeekHead entries.");
                uint? id = null; ulong? position = null;
                while (stream.Position < child.End)
                {
                    var field = Next(child.End);
                    if (Global(field)) continue;
                    if (field.Id == 0x53AB && id is null)
                    {
                        var bytes = Bytes(field, 4);
                        if (bytes.Length != 4) throw Refuse("invalid SeekID.");
                        id = BinaryPrimitives.ReadUInt32BigEndian(bytes);
                    }
                    else if (field.Id == 0x53AC && position is null) position = UInt(field);
                    else throw Refuse("duplicate or unsupported Seek field.");
                }
                if (id is null || position is null) throw Refuse("incomplete Seek entry.");
                seekRefs.Add((id.Value, position.Value));
            }
        }

        private void InfoElement(Element master)
        {
            var seen = new HashSet<uint>();
            while (stream.Position < master.End)
            {
                var value = Next(master.End);
                if (Global(value)) continue;
                Once(seen, value);
                // No linked Segments or chapter translation.
                switch (value.Id)
                {
                    case 0x73A4: if (Bytes(value, 16).Length != 16) throw Refuse("invalid Segment UID."); break;
                    case 0x2AD7B1: if (UInt(value) == 0) throw Refuse("invalid timecode scale."); break;
                    case 0x4489: if (value.Length is not (4 or 8)) throw Refuse("invalid duration."); Skip(value); break;
                    case 0x4461: if (value.Length != 8) throw Refuse("invalid date."); Skip(value); break;
                    case 0x7BA9: case 0x4D80: case 0x5741: _ = Text(value); break;
                    default: throw Refuse("unsupported or linked Segment Info.");
                }
            }
        }

        private void TracksElement(Element master)
        {
            while (stream.Position < master.End)
            {
                var entry = Next(master.End);
                if (Global(entry)) continue;
                if (entry.Id != 0xAE || tracks.Count >= 256) throw Refuse("unsupported Tracks element or count.");
                var track = TrackEntry(entry);
                if (!tracks.TryAdd(track.Number, track) || !uids.Add(track.Uid)) throw Refuse("duplicate track number or UID.");
                if (track.Type == 1)
                {
                    if (videoTrack is not null) throw Refuse("multiple video tracks.");
                    videoTrack = track;
                    var configuration = track.Private ?? throw Refuse(hevc ? "missing HEVC codec configuration." : "missing AVC codec configuration.");
                    if (hevc)
                    {
                        var hvcC = HevcConfiguration(configuration);
                        vpsHash = hvcC.Vps;
                        rawVps = hvcC.RawVps;
                        avcConfig = (hvcC.Sps, hvcC.Pps, hvcC.NaluLength, hvcC.RawSps, hvcC.RawPps);
                    }
                    else
                    {
                        avcConfig = AvcConfiguration(configuration, reviewedPps);
                        if (reviewedPps) ppsTracker = new AvcReviewedPpsTracker(avcConfig.RawPps ??
                            throw Refuse("missing reviewed PPS baseline."));
                        if (optionalEditorialClock)
                            editorialClocks = new AvcEditorialClockTracker(AvcUnspecifiedColourScanner.EditorialClockTiming(
                                avcConfig.RawSps ?? throw Refuse("missing reviewed clock SPS baseline.")));
                    }
                }
            }
            if (videoTrack is null) throw Refuse(hevc ? "no HEVC video track." : "no AVC video track.");
        }

        private Track TrackEntry(Element master)
        {
            var seen = new HashSet<uint>();
            ulong number = 0, uid = 0, type = 0;
            string? codec = null;
            byte[]? codecPrivate = null;
            (int Width, int Height, string Range, string Triplet)? video = null;
            var audio = false;
            while (stream.Position < master.End)
            {
                var value = Next(master.End);
                if (Global(value)) continue;
                Once(seen, value);
                switch (value.Id)
                {
                    case 0xD7: number = UInt(value); break;
                    case 0x73C5: uid = UInt(value); break;
                    case 0x83: type = UInt(value); break;
                    case 0x86: codec = Text(value, 128); break;
                    case 0x63A2: codecPrivate = Bytes(value, MaximumCodecPrivate); break;
                    case 0xE0: video = Video(value); break;
                    case 0xE1: Audio(value); audio = true; break;
                    case 0x55EE: if (UInt(value) != 0) throw Refuse("Block additions may affect colour or codec state."); break;
                    case 0xB9: case 0x88: case 0x55AA: case 0x55AB: case 0x55AC: case 0x55AD:
                    case 0x55AE: case 0x55AF: case 0x9C: case 0xAA:
                        if (UInt(value) > 1) throw Refuse("invalid track flag.");
                        break;
                    case 0x23E383: case 0x234E7A: case 0x56AA: case 0x56BB: case 0x6DE7: case 0x6DF8:
                        _ = UInt(value); break;
                    case 0x536E: case 0x22B59C: case 0x22B59D: case 0x258688:
                        _ = Text(value); break;
                    default: throw Refuse("unsupported track field or transformation 0x" + value.Id.ToString("X") + ".");
                }
            }
            // EBML track-number VINT reserves the all-ones value.
            if (number == 0 || number >= (1UL << 56) - 1 || uid == 0 || codec is null || codec.Length == 0)
                throw Refuse("incomplete track identity.");
            if (type == 1)
            {
                if (audio || codec != (hevc ? "V_MPEGH/ISO/HEVC" : "V_MPEG4/ISO/AVC") || codecPrivate is null || video is null)
                    throw Refuse(hevc ? "video must be ordinary HEVC with CodecPrivate and Video metadata." : "video must be ordinary AVC with CodecPrivate and Video metadata.");
                return new((long)number, uid, type, codec, codecPrivate, video.Value.Width, video.Value.Height, video.Value.Range, video.Value.Triplet);
            }
            if (video is not null || type is not (2 or 17) ||
                type == 2 && (!audio || !codec.StartsWith("A_", StringComparison.Ordinal)) ||
                type == 17 && (audio || !codec.StartsWith("S_", StringComparison.Ordinal)))
                throw Refuse("unsupported track kind or conflicting track metadata.");
            // Do not retain audio/subtitle private bytes in the container proof.
            return new((long)number, uid, type, codec, null, 0, 0, "", "");
        }

        private void Audio(Element master)
        {
            var seen = new HashSet<uint>();
            while (stream.Position < master.End)
            {
                var value = Next(master.End);
                if (Global(value)) continue;
                Once(seen, value);
                switch (value.Id)
                {
                    case 0xB5: case 0x78B5:
                        if (value.Length is not (4 or 8)) throw Refuse("invalid audio sample-rate field.");
                        Skip(value); break;
                    case 0x9F: case 0x6264:
                        if (UInt(value) == 0) throw Refuse("invalid audio parameter.");
                        break;
                    default: throw Refuse("unsupported audio metadata.");
                }
            }
        }

        private (int Width, int Height, string Range, string Triplet) Video(Element master)
        {
            var seen = new HashSet<uint>();
            ulong width = 0, height = 0;
            var range = "absent";
            var triplet = "matrix=absent;transfer=absent;primaries=absent";
            while (stream.Position < master.End)
            {
                var value = Next(master.End);
                if (Global(value)) continue;
                Once(seen, value);
                switch (value.Id)
                {
                    case 0xB0: width = UInt(value); break;
                    case 0xBA: height = UInt(value); break;
                    case 0x9A: if (UInt(value) is not (0 or 2)) throw Refuse("interlaced container video."); break;
                    case 0x9D: if (UInt(value) is not (0 or 2)) throw Refuse("unsupported field order."); break;
                    case 0x53B8: case 0x53C0: case 0x54AA: case 0x54BB: case 0x54CC: case 0x54DD:
                        if (UInt(value) != 0) throw Refuse("nonzero crop/stereo/alpha metadata.");
                        break;
                    case 0x54B0: case 0x54BA: if (UInt(value) == 0) throw Refuse("invalid display dimension."); break;
                    case 0x54B2: if (UInt(value) != 0) throw Refuse("unsupported display unit."); break;
                    case 0x54B3: if (UInt(value) > 2) throw Refuse("unsupported aspect-ratio metadata."); break;
                    case 0x55B0: (range, triplet) = Colour(value); break;
                    default: throw Refuse("unknown or unsupported Video metadata (including gamma/projection).");
                }
            }
            if (width is < 16 or > 1920 || height is < 16 or > 1080 || (width & 1) != 0 || (height & 1) != 0)
                throw Refuse("unsupported AVC dimensions.");
            return ((int)width, (int)height, range, triplet);
        }

        private (string Range, string Triplet) Colour(Element master)
        {
            var seen = new HashSet<uint>();
            var matrix = "absent"; var transfer = "absent"; var primaries = "absent"; var range = "absent";
            ulong? chromaHorz = null, chromaVert = null;
            while (stream.Position < master.End)
            {
                var value = Next(master.End);
                if (Global(value)) continue;
                Once(seen, value);
                // The three H.273 codepoint fields must stay unspecified.
                switch (value.Id)
                {
                    case 0x55B1:
                        if (UInt(value) != 2) throw Refuse("matrix is not unspecified (code 2).");
                        matrix = "code2"; break;
                    case 0x55BA:
                        if (UInt(value) != 2) throw Refuse("transfer is not unspecified (code 2).");
                        transfer = "code2"; break;
                    case 0x55BB:
                        if (UInt(value) != 2) throw Refuse("primaries are not unspecified (code 2).");
                        primaries = "code2"; break;
                    case 0x55B9:
                        range = UInt(value) switch { 0 => "unspecified", 1 => "broadcast-limited", _ => throw Refuse("full or conflicting colour range.") };
                        break;
                    case 0x55B2:
                        if (UInt(value) is not (0 or 8)) throw Refuse("unsupported bits per channel.");
                        break;
                    case 0x55B3: case 0x55B4:
                        if (UInt(value) != 1) throw Refuse("unsupported chroma subsampling.");
                        break;
                    case 0x55B5: case 0x55B6:
                        if (UInt(value) != 0) throw Refuse("unsupported separate Cb subsampling.");
                        break;
                    case 0x55B7: case 0x55B8:
                        var siting = UInt(value);
                        if (!hevc)
                        {
                            if (siting != 0) throw Refuse("explicit chroma siting needs independent proof.");
                        }
                        else if (value.Id == 0x55B7) chromaHorz = siting;
                        else chromaVert = siting;
                        break;
                    default: throw Refuse("unsupported colour metadata (including HDR/light level/mastering metadata).");
                }
            }
            // RFC 9559 Tables 13/14: Horz 1 = left collocated, Vert 2 =
            // half. This narrowly permits the exact left 4:2:0 pair for
            // HEVC candidates only; SPS and decoded observations must agree.
            if (hevc)
                ChromaSitingEvidence = (chromaHorz, chromaVert) switch
                {
                    (null, null) => "absent",
                    (0, 0) => "explicit-unspecified",
                    (1, 2) => "explicit-left",
                    _ => throw Refuse("incomplete or conflicting HEVC chroma siting pair.")
                };
            return (range, $"matrix={matrix};transfer={transfer};primaries={primaries}");
        }

        private void ClusterElement(Element master)
        {
            var seen = new HashSet<uint>();
            var timestamp = false;
            while (stream.Position < master.End)
            {
                var value = Next(master.End);
                if (Global(value)) continue;
                switch (value.Id)
                {
                    case 0xE7: Once(seen, value); _ = UInt(value); timestamp = true; break;
                    case 0xA7: case 0xAB: Once(seen, value); _ = UInt(value); break;
                    case 0xA3: Block(value, true); break;
                    case 0xA0: BlockGroup(value); break;
                    default: throw Refuse("unsupported Cluster child (codec/encryption/metadata state).");
                }
            }
            if (!timestamp) throw Refuse("Cluster timestamp missing.");
        }

        private void BlockGroup(Element master)
        {
            var seen = new HashSet<uint>();
            var block = false;
            while (stream.Position < master.End)
            {
                var value = Next(master.End);
                if (Global(value)) continue;
                if (value.Id != 0xFB) Once(seen, value); // multiple reference blocks permitted
                switch (value.Id)
                {
                    case 0xA1: Block(value, false); block = true; break;
                    case 0x9B: case 0xFA: _ = UInt(value); break;
                    case 0xFB: case 0x75A2: _ = UInt(value); break; // signed payload length check; value unused
                    default: throw Refuse("unsupported BlockGroup child (including BlockAdditions/CodecState).");
                }
            }
            if (!block) throw Refuse("BlockGroup has no Block.");
        }

        private void Block(Element value, bool simple)
        {
            var number = Vint(value.End, 8, false);
            if (number == 0 || number > long.MaxValue || !tracks.TryGetValue((long)number, out var track))
                throw Refuse("Block references unknown track.");
            _ = Byte(value.End); _ = Byte(value.End); // signed relative timestamp
            var flags = Byte(value.End);
            // Reserved flags, lacing on AVC (each frame is one access unit).
            if ((flags & (simple ? 0x70 : 0xF1)) != 0 || track.Type == 1 && (flags & 0x06) != 0)
                throw Refuse("unsupported Block flags or video lacing.");
            if (stream.Position >= value.End) throw Refuse("Block payload absent.");
            if (track.Type == 1)
            {
                editorialClocks?.CheckBoundary();
                var previousClocks = editorialClocks?.Clocks;
                VideoPayload(value.End);
                if (editorialClocks is not null)
                {
                    editorialClocks.CheckBoundary();
                    if (editorialClocks.Clocks != previousClocks + 1)
                        throw Refuse("one complete editorial clock and first slice per video block required.");
                }
                videoBlocks++;
            }
            else Skip(value);
        }

        private static void Aggregate(IncrementalHash destination, long size, string digest) =>
            destination.AppendData(Encoding.ASCII.GetBytes(size.ToString(CultureInfo.InvariantCulture) + "|" + digest + "\n"));

        private void VideoPayload(long end)
        {
            var size = end - stream.Position;
            if (size is <= 0 or > MaximumBlock || size > MaximumFile - videoPayloadBytes ||
                avcConfig.NaluLength is not (1 or 2 or 4))
                throw Refuse("AVC Block payload exceeds budget or lacks valid configuration.");
            var width = avcConfig.NaluLength;
            Span<byte> prefix = stackalloc byte[4];
            while (stream.Position < end)
            {
                cancellation.ThrowIfCancellationRequested();
                if (++allNals > MaximumElements || end - stream.Position < width)
                    throw Refuse("truncated AVC NAL length or NAL count budget exhausted.");
                stream.ReadExactly(prefix[..width]);
                blockHash.AppendData(prefix[..width]);
                uint length = 0;
                for (var i = 0; i < width; i++) length = (length << 8) | prefix[i];
                if (length < (hevc ? 3U : 1U) || length > MaximumNal || length > end - stream.Position)
                    throw Refuse(hevc ? "zero, truncated or oversized HEVC NAL." : "zero, truncated or oversized AVC NAL.");
                var remaining = (long)length;
                var first = true;
                var type = 0;
                byte[]? extendedSei = null;
                int seiOffset = 0;
                while (remaining > 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var count = (int)Math.Min(remaining, payloadBuffer.Length);
                    var bytes = payloadBuffer.AsSpan(0, count);
                    stream.ReadExactly(bytes);
                    if (first)
                    {
                        first = false;
                        if (hevc)
                        {
                            type = HevcNalType(bytes);
                            if (type is not (>= 0 and <= 9 or >= 16 and <= 21 or >= 32 and <= 40))
                                throw Refuse("unsupported HEVC NAL type.");
                            if (type is 39 or 40)
                            {
                                if (length > MaximumSeiRaw) throw Refuse("HEVC SEI NAL exceeds bounded raw payload.");
                                if (length <= payloadBuffer.Length) ReviewHevcSei(bytes, type == 40);
                                else extendedSei = new byte[(int)length];
                            }
                        }
                        else
                        {
                            type = bytes[0] & 0x1F;
                            if ((bytes[0] & 0x80) != 0 || type is not (1 or 5 or 6 or 7 or 8 or 9 or 10 or 11 or 12))
                                throw Refuse("unsupported AVC NAL header.");
                            if (ppsTracker is not null)
                            {
                                if (type == 8)
                                {
                                    // PPS records are independently bounded, and
                                    // never allocate a frame-sized buffer.
                                    if (length > payloadBuffer.Length)
                                        throw Refuse("reviewed PPS exceeds bounded raw NAL buffer.");
                                    ppsTracker.ObservePps(bytes);
                                }
                                else if (type is 1 or 5)
                                {
                                    var firstSlice = ppsTracker.ObserveVcl(bytes[..Math.Min(bytes.Length, 64)]);
                                    editorialClocks?.ObserveVcl(firstSlice);
                                }
                                else if (type == 6 && editorialClocks is not null)
                                {
                                    if (length > payloadBuffer.Length) throw Refuse("editorial clock SEI exceeds bounded parser buffer.");
                                    editorialClocks.ObserveSeiNal(bytes);
                                }
                            }
                        }
                    }
                    if (extendedSei is not null)
                    {
                        bytes.CopyTo(extendedSei.AsSpan(seiOffset));
                        seiOffset += count;
                    }
                    blockHash.AppendData(bytes);
                    nalHash.AppendData(bytes);
                    remaining -= count;
                }
                if (extendedSei is not null)
                    ReviewHevcSei(extendedSei, type == 40);
                var digest = Convert.ToHexStringLower(nalHash.GetHashAndReset());
                if (hevc ? type is 32 or 33 or 34 : type is 7 or 8)
                {
                    var expected = hevc
                        ? type switch { 32 => vpsHash, 33 => avcConfig.Sps, _ => avcConfig.Pps }
                        : type == 7 ? avcConfig.Sps : avcConfig.Pps;
                    if ((hevc || type == 7 || !reviewedPps) && digest != expected)
                        throw Refuse(hevc ? "in-band HEVC configuration NAL differs from hvcC." : "in-band AVC configuration NAL differs from avcC.");
                }
                else
                {
                    Aggregate(nonConfig, length, digest);
                    nonConfigNals++;
                }
            }
            Aggregate(payloads, size, Convert.ToHexStringLower(blockHash.GetHashAndReset()));
            videoPayloadBytes += size;
        }

        // Independently frame each raw HEVC SEI NAL. Annex-B proof parses
        // actual HRD delay widths, recovery-point bits, and picture alignment;
        // exact raw non-config NAL hashes and counters bind both interpretations.
        private void ReviewHevcSei(ReadOnlySpan<byte> nal, bool suffix)
        {
            if (nal.Length < 5 || nal.Length > MaximumSeiRaw) throw Refuse("truncated or oversized HEVC SEI NAL.");
            var ebsp = nal[2..];
            var rbsp = seiRbsp ??= new byte[MaximumSeiRbsp];
            int zeros = 0, used = 0;
            for (int i = 0; i < ebsp.Length; i++)
            {
                if ((i & 4095) == 0) cancellation.ThrowIfCancellationRequested();
                byte b = ebsp[i];
                if (zeros >= 2)
                {
                    if (b == 3)
                    {
                        if (i + 1 >= ebsp.Length || ebsp[i + 1] > 3)
                            throw Refuse("invalid HEVC SEI emulation-prevention byte.");
                        zeros = 0; continue;
                    }
                    if (b <= 2) throw Refuse("unescaped HEVC SEI start-code emulation.");
                }
                if (used == rbsp.Length) throw Refuse("HEVC SEI RBSP exceeds bounded payload.");
                rbsp[used++] = b;
                zeros = b == 0 ? zeros + 1 : 0;
            }
            if (used < 3 || rbsp[used - 1] != 0x80)
                throw Refuse("HEVC SEI RBSP trailing bits missing or malformed.");
            var data = rbsp.AsSpan(0, used - 1);
            int pos = 0;
            while (pos < data.Length)
            {
                cancellation.ThrowIfCancellationRequested();
                var type = SeiValue(data, ref pos);
                var size = SeiValue(data, ref pos);
                if (size > data.Length - pos) throw Refuse("truncated HEVC SEI payload.");
                var payload = data.Slice(pos, size);
                pos += size;
                switch (type)
                {
                    case 1:
                        // Only prefix picture timing. Declared syntax has no
                        // subpicture timing or frame-field structures and its
                        // exact bit widths/association are checked independently.
                        if (suffix || size is <= 0 or > 16)
                            throw Refuse("invalid HEVC picture timing SEI placement or size.");
                        PictureTimingSeiPayloads++;
                        break;
                    case 3:
                        foreach (var b in payload)
                            if (b != 255) throw Refuse("invalid HEVC SEI filler.");
                        break;
                    case 6:
                        if (suffix || size == 0) throw Refuse("invalid HEVC recovery-point SEI placement or size.");
                        break;
                    case 132:
                        if (!suffix || size == 0 || payload[0] > 2 ||
                            size != 1 + 3 * (payload[0] == 0 ? 16 : payload[0] == 1 ? 2 : 4))
                            throw Refuse("invalid HEVC decoded-picture-hash SEI.");
                        break;
                    default: throw Refuse("unsupported HEVC SEI type (including opaque or HDR metadata).");
                }
            }
            if (pos != data.Length) throw Refuse("HEVC SEI payload boundary mismatch.");
            SeiNals++;
        }

        private static int SeiValue(ReadOnlySpan<byte> data, ref int pos)
        {
            int value = 0;
            byte b;
            do
            {
                if (pos >= data.Length || value > MaximumSeiRbsp - 255)
                    throw Refuse("truncated or oversized HEVC SEI header.");
                b = data[pos++];
                value += b;
            } while (b == 255);
            return value;
        }

        // Inspect safe metadata hierarchies without treating arbitrary children
        // as valid container metadata. Unknown fields and nonzero CodecState are
        // refused, even if a seek/playback implementation would ignore them.
        private void CueTree(Element master, int depth)
        {
            if (depth > 8) throw Refuse("Cues nesting too deep.");
            while (stream.Position < master.End)
            {
                var value = Next(master.End);
                if (Global(value)) continue;
                switch (value.Id)
                {
                    case 0xBB when master.Id == Cues: case 0xB7 when master.Id == 0xBB: CueTree(value, depth + 1); break;
                    case 0xB3 when master.Id == 0xBB:
                    case 0xF7 or 0xF1 or 0xF0 or 0xB2 or 0x5378 when master.Id == 0xB7: _ = UInt(value); break;
                    case 0xEA when master.Id == 0xB7:
                        if (UInt(value) != 0) throw Refuse("Cues reference a new CodecState.");
                        break;
                    default: throw Refuse("unsupported cue metadata.");
                }
            }
        }

        private void ChapterTree(Element master, int depth)
        {
            if (depth > 16) throw Refuse("chapter nesting too deep.");
            while (stream.Position < master.End)
            {
                var value = Next(master.End);
                if (Global(value)) continue;
                switch (value.Id)
                {
                    case 0x45B9 when master.Id == Chapters:
                    case 0xB6 when master.Id is 0x45B9 or 0xB6:
                    case 0x80 when master.Id == 0xB6: ChapterTree(value, depth + 1); break;
                    case 0x45BC or 0x45BD or 0x45DB when master.Id == 0x45B9:
                    case 0x73C4 or 0x91 or 0x92 or 0x98 or 0x4598 or 0x63C3 when master.Id == 0xB6: _ = UInt(value); break;
                    case 0x45DD when master.Id == 0x45B9: if (UInt(value) != 0) throw Refuse("ordered chapters."); break;
                    case 0x5654 when master.Id == 0xB6:
                    case 0x85 or 0x437C or 0x437D or 0x437E when master.Id == 0x80: _ = Text(value); break;
                    default: throw Refuse("unsupported, linked or programmable chapter metadata.");
                }
            }
        }

        private void TagTree(Element master, int depth)
        {
            if (depth > 16) throw Refuse("tag nesting too deep.");
            while (stream.Position < master.End)
            {
                var value = Next(master.End);
                if (Global(value)) continue;
                switch (value.Id)
                {
                    case 0x7373 when master.Id == Tags:
                    case 0x63C0 when master.Id == 0x7373:
                    case 0x67C8 when master.Id is 0x7373 or 0x67C8: TagTree(value, depth + 1); break;
                    case 0x68CA or 0x63C5 or 0x63C9 or 0x63C4 or 0x63C6 when master.Id == 0x63C0:
                    case 0x4484 when master.Id == 0x67C8: _ = UInt(value); break;
                    case 0x63CA when master.Id == 0x63C0:
                    case 0x447A or 0x447B when master.Id == 0x67C8: _ = Text(value); break;
                    case 0x45A3 or 0x4487 when master.Id == 0x67C8:
                        var text = Text(value, 65536);
                        if (new[] { "HDR", "Dolby Vision", "DOVI", "BT.2020", "BT2020", "BT.709", "BT709", "SMPTE 2084", "SMPTE2084", "MASTERING_DISPLAY", "CONTENT_LIGHT", "ICC_PROFILE", "COLOR_PRIMARIES", "COLOUR_PRIMARIES", "COLOR_TRANSFER", "COLOUR_TRANSFER", "COLOR_SPACE", "COLOUR_SPACE" }
                            .Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase)))
                            throw Refuse("colour/HDR-related tag needs independent review.");
                        break;
                    default: throw Refuse("unsupported or opaque tag metadata.");
                }
            }
        }
    }

    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // Match the separately qualified HEVC scanner envelope: no multilayer or
    // temporal-sublayer output, and no reserved/forbidden NAL header values.
    private static int HevcNalType(ReadOnlySpan<byte> nal)
    {
        if (nal.Length < 3 || (nal[0] & 0x81) != 0 || nal[1] != 1)
            throw new IOException("Matroska colour proof refused: invalid HEVC NAL header or nonzero layer/sublayer.");
        return (nal[0] >> 1) & 0x3f;
    }

    // HEVCDecoderConfigurationRecord (ISO/IEC 14496-15). Reject opaque or
    // additional arrays, including any SEI array not independently examined.
    // One exact VPS/SPS/PPS each, ordinary Main profile, 8-bit 4:2:0, one
    // temporal layer. The independent whole-stream scanner verifies RBSP
    // syntax, VUI semantics and these exact NAL hashes, not this record alone.
    private static (string Vps, string Sps, string Pps, int NaluLength, byte[] RawVps, byte[] RawSps, byte[] RawPps)
        HevcConfiguration(byte[] bytes)
    {
        if (bytes.Length < 23 || bytes[0] != 1 || (bytes[1] & 0xdf) != 1 ||
            (bytes[13] & 0xf0) != 0xf0 || (bytes[15] & 0xfc) != 0xfc ||
            bytes[16] != 0xfd || bytes[17] != 0xf8 || bytes[18] != 0xf8 ||
            ((bytes[21] >> 3) & 7) != 1 || (bytes[21] & 4) == 0 || (bytes[21] >> 6) == 3 ||
            (bytes[21] & 3) == 2 || bytes[22] != 3)
            throw new IOException("Matroska colour proof refused: unsupported HEVCDecoderConfigurationRecord.");
        // A header explicitly claiming an interlaced source contradicts the
        // progressive qualification envelope even when independent SPS checks pass.
        if ((bytes[6] & 0x40) != 0)
            throw new IOException("Matroska colour proof refused: interlaced HEVC profile constraints.");
        var offset = 23;
        var hashes = new Dictionary<int, string>();
        var raw = new Dictionary<int, byte[]>();
        for (var i = 0; i < 3; i++)
        {
            if (bytes.Length - offset < 5)
                throw new IOException("Matroska colour proof refused: truncated HEVC configuration array.");
            var header = bytes[offset++];
            var type = header & 0x3f;
            if ((header & 0x40) != 0 || type is not (32 or 33 or 34) || hashes.ContainsKey(type) ||
                BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset, 2)) != 1)
                throw new IOException("Matroska colour proof refused: duplicate, reserved or unsupported HEVC configuration array.");
            offset += 2;
            var count = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset, 2));
            offset += 2;
            if (count < 3 || count > bytes.Length - offset)
                throw new IOException("Matroska colour proof refused: truncated HEVC configuration NAL.");
            var nal = bytes.AsSpan(offset, count);
            if (HevcNalType(nal) != type)
                throw new IOException("Matroska colour proof refused: HEVC configuration NAL type mismatch.");
            hashes.Add(type, Hash(nal));
            raw.Add(type, nal.ToArray());
            offset += count;
        }
        if (offset != bytes.Length || hashes.Count != 3)
            throw new IOException("Matroska colour proof refused: trailing or missing HEVC configuration.");
        return (hashes[32], hashes[33], hashes[34], (bytes[21] & 3) + 1, raw[32], raw[33], raw[34]);
    }

    // Strict, bounded AVCDecoderConfigurationRecord (avcC). This validates the
    // framing and captures full raw NAL hashes; the independent AVC scanner
    // parses SPS/PPS syntax and proves their exact in-band correspondence.
    private static (string Sps, string Pps, int NaluLength, byte[]? RawSps, byte[]? RawPps) AvcConfiguration(byte[] bytes, bool captureBaseline)
    {
        if (bytes.Length < 11 || bytes[0] != 1 || bytes[1] is not (66 or 77 or 88 or 100) ||
            (bytes[4] & 0xFC) != 0xFC || (bytes[4] & 3) == 2 || bytes[5] != 0xE1)
            throw new IOException("Matroska colour proof refused: unsupported AVCDecoderConfigurationRecord.");
        var offset = 6;
        ReadOnlySpan<byte> Nal(int type)
        {
            if (bytes.Length - offset < 2) throw new IOException("Matroska colour proof refused: truncated AVC configuration.");
            var count = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset, 2)); offset += 2;
            if (count == 0 || count > bytes.Length - offset || (bytes[offset] & 0x80) != 0 ||
                (bytes[offset] & 0x1F) != type || (bytes[offset] & 0x60) == 0)
                throw new IOException("Matroska colour proof refused: malformed codec configuration NAL.");
            var nal = bytes.AsSpan(offset, count); offset += count; return nal;
        }
        var sps = Nal(7);
        if (sps.Length < 4 || sps[1] != bytes[1] || sps[2] != bytes[2] || sps[3] != bytes[3] ||
            offset >= bytes.Length || bytes[offset++] != 1)
            throw new IOException("Matroska colour proof refused: AVC configuration profile conflict or multiple PPS.");
        var pps = Nal(8);
        if (pps.Length < 2) throw new IOException("Matroska colour proof refused: missing PPS payload.");
        // Older High-profile records may omit extension fields; if present,
        // they must explicitly describe ordinary 8-bit 4:2:0 and no SPSext.
        if (offset != bytes.Length)
        {
            if (bytes[1] != 100 || bytes.Length - offset != 4 || bytes[offset] != 0xFD ||
                bytes[offset + 1] != 0xF8 || bytes[offset + 2] != 0xF8 || bytes[offset + 3] != 0)
                throw new IOException("Matroska colour proof refused: unsupported AVC configuration extension.");
        }
        return (Hash(sps), Hash(pps), (bytes[4] & 3) + 1, captureBaseline ? sps.ToArray() : null, captureBaseline ? pps.ToArray() : null);
    }
}
