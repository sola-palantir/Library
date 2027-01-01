using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Library.Execution;

namespace Library.Companion;

public record AvcFrameProof(long Count, string RawSha256, string SemanticSha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? EditorialClockFrames = null);
public record AvcVideoPacketProof(long Count, long Bytes, string Sha256, string PayloadSha256);

// Whole-title compact FFprobe output. Compare raw metadata separately from
// effective semantics; ONLY source range can normalize after container/AVC
// proof has independently established limited range. The colour triplet must
// remain unspecified. This is not a generic relaxation of RF20 validation.
internal sealed class AvcUnspecifiedFramePacketProof : Stream
{
    readonly bool frames, requireExplicitLimited, optionalEditorialClock;
    readonly int index, width, height;
    readonly string sar;
    readonly byte[] line = new byte[8192];
    readonly IncrementalHash raw = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    readonly IncrementalHash semantic = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    int length;
    long totalBytes, count, packetBytes, editorialClockFrames;
    bool optionalClockSeparator;
    decimal? prior;
    bool complete;
    static readonly string[] FrameFields = ["best_effort_timestamp_time", "width", "height", "pix_fmt",
        "sample_aspect_ratio", "interlaced_frame"];
    static readonly string[] ColourFields = ["color_range", "color_space", "color_primaries", "color_transfer"];
    static readonly string[] PacketFields = ["stream_index", "pts_time", "dts_time", "duration_time", "size", "data_hash"];

    internal AvcUnspecifiedFramePacketProof(bool frames, int index, int width, int height, string sar, bool requireExplicitLimited = false, bool optionalEditorialClock = false)
    {
        this.frames = frames; this.requireExplicitLimited = requireExplicitLimited; this.optionalEditorialClock = optionalEditorialClock;
        if (optionalEditorialClock && (!frames || requireExplicitLimited)) throw new ArgumentException("Editorial clock opt-in applies only to reviewed source frames.");
        this.index = index; this.width = width; this.height = height; this.sar = sar;
        if (index < 0 || width is < 16 or > 1920 || height is < 16 or > 1080 || !AvcUnspecifiedProofPolicy.ValidSar(sar))
            throw new ArgumentException("Known bounded AVC frame format required.");
    }
    internal static string[] Arguments(bool frames, bool optionalEditorialClock = false) => optionalEditorialClock && frames
        ? ["-select_streams", "v:0", "-show_frames", "-show_entries",
            "frame=" + string.Join(',', FrameFields.Concat(ColourFields)) + ":frame_tags=timecode:frame_side_data=side_data_type:timecode=value",
            "-of", "compact=p=1:nk=0", "fd:"]
        : frames ? Rf20EvidenceSink.Arguments(true) :
        ["-select_streams", "v:0", "-show_packets", "-show_data_hash", "sha256", "-show_entries",
            "packet=" + string.Join(',', PacketFields) + ":packet_side_data=side_data_type", "-of", "compact=p=1:nk=0", "fd:"];
    static bool Timestamp(string value) => decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    static bool OptionalTimestamp(string value) => value == "N/A" || Timestamp(value);

    void Row()
    {
        // The pinned FFprobe compact writer emits one blank separator after
        // its nested SMPTE 12-1 timecode section. Only an already validated
        // opt-in clock row permits that exact separator; strict v1 is unchanged.
        if ((length == 0 || length == 1 && line[0] == (byte)'\r') && optionalEditorialClock && optionalClockSeparator)
        { length = 0; optionalClockSeparator = false; raw.AppendData("\n"u8); return; }
        if (optionalClockSeparator) throw new IOException("Missing pinned compact editorial clock record separator.");
        if (++count > 20_000_000) throw new IOException("AVC proof record budget exhausted.");
        var text = new UTF8Encoding(false, true).GetString(line, 0, length).TrimEnd('\r');
        length = 0;
        var cells = text.Split('|');
        if (cells[0] != (frames ? "frame" : "packet")) throw new IOException("Unexpected AVC proof record.");
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        string? clockTag = null, clockValue = null;
        bool clockType = false;
        for (int i = 1; i < cells.Length; i++)
        {
            var cell = cells[i];
            if (optionalEditorialClock && cell == "timecode" && clockType && clockValue is null &&
                i + 1 < cells.Length && cells[i + 1].StartsWith("value=", StringComparison.Ordinal))
            {
                clockValue = cells[++i][6..];
                if (!ValidClock(clockValue)) throw new IOException("Invalid decoded editorial clock value.");
                continue;
            }
            var sep = cell.IndexOf('=');
            if (sep <= 0) throw new IOException("Malformed AVC proof field.");
            var key = cell[..sep]; var value = cell[(sep + 1)..];
            // The independent whole-Annex-B parser validates actual SEI bytes.
            // FFprobe can describe its already validated x264 signature as this
            // generic side-data field; every other side-data type is refused.
            if (frames && !requireExplicitLimited && (key == "side_data_type" || key.EndsWith(":side_data_type", StringComparison.Ordinal)) &&
                value is "H.26[45] User Data Unregistered SEI message" or "H.264 User Data Unregistered SEI message")
                continue;
            if (optionalEditorialClock && key == "tag:timecode" && clockTag is null)
            {
                if (!ValidClock(value)) throw new IOException("Invalid decoded editorial clock tag.");
                clockTag = value; continue;
            }
            if (optionalEditorialClock && key == "side_datum/smpte_12_1_timecode:side_data_type" &&
                value == "SMPTE 12-1 timecode" && !clockType)
            { clockType = true; continue; }
            if (!fields.TryAdd(key, value)) throw new IOException("Duplicate AVC proof field.");
        }
        if (frames)
        {
            if (optionalEditorialClock)
            {
                if (!clockType || clockTag is null || clockValue != clockTag)
                    throw new IOException("Each approved decoded picture must carry one matching editorial clock tag and SMPTE value.");
                editorialClockFrames++;
                optionalClockSeparator = true;
            }
            if (FrameFields.Any(f => !fields.ContainsKey(f)) ||
                fields.Keys.Any(k => !FrameFields.Contains(k) && !ColourFields.Contains(k)) ||
                !decimal.TryParse(fields["best_effort_timestamp_time"], NumberStyles.Float, CultureInfo.InvariantCulture, out var time) ||
                prior != null && time <= prior ||
                fields["width"] != width.ToString(CultureInfo.InvariantCulture) ||
                fields["height"] != height.ToString(CultureInfo.InvariantCulture) ||
                fields["pix_fmt"] != "yuv420p" || fields["sample_aspect_ratio"] != sar || fields["interlaced_frame"] != "0")
                throw new IOException("Unqualified decoded AVC frame or timeline.");
            string Colour(string key) => fields.TryGetValue(key, out var value) ? value : "";
            if (!(requireExplicitLimited ? Colour("color_range") == "tv" : AvcUnspecifiedProofPolicy.LimitedOrUnspecified(Colour("color_range"))) ||
                ColourFields.Skip(1).Any(f => !AvcUnspecifiedProofPolicy.Unspecified(Colour(f))))
                throw new IOException("Decoded frame conflicts with proven AVC unspecified colour.");
            prior = time;
            // Keep both the actual observation and effective semantic digest.
            semantic.AppendData(Encoding.UTF8.GetBytes(string.Join('|', FrameFields.Select(f => fields[f])) +
                "|limited|unspecified|unspecified|unspecified\n"));
        }
        else
        {
            if (fields.Count != PacketFields.Length || PacketFields.Any(f => !fields.ContainsKey(f)) ||
                !int.TryParse(fields["stream_index"], NumberStyles.None, CultureInfo.InvariantCulture, out var stream) || stream != index ||
                !Timestamp(fields["pts_time"]) || !OptionalTimestamp(fields["dts_time"]) || !OptionalTimestamp(fields["duration_time"]) ||
                !long.TryParse(fields["size"], NumberStyles.None, CultureInfo.InvariantCulture, out var size) || size <= 0 ||
                fields["data_hash"].Length != 71 || !fields["data_hash"].StartsWith("SHA256:", StringComparison.Ordinal))
                throw new IOException("Missing AVC video packet proof.");
            ExecutionContract.Hash(fields["data_hash"][7..].ToLowerInvariant());
            packetBytes = checked(packetBytes + size);
            semantic.AppendData(Encoding.UTF8.GetBytes(size.ToString(CultureInfo.InvariantCulture) + "|" +
                fields["data_hash"][7..].ToLowerInvariant() + "\n"));
        }
        raw.AppendData(Encoding.UTF8.GetBytes(text + "\n"));
    }

    private static bool ValidClock(string value) => value.Length == 11 &&
        value[2] == ':' && value[5] == ':' && value[8] == ':' &&
        new[] { 0,1,3,4,6,7,9,10 }.All(i => char.IsAsciiDigit(value[i])) &&
        int.Parse(value.AsSpan(0, 2), CultureInfo.InvariantCulture) < 24 &&
        int.Parse(value.AsSpan(3, 2), CultureInfo.InvariantCulture) < 60 &&
        int.Parse(value.AsSpan(6, 2), CultureInfo.InvariantCulture) < 60 &&
        int.Parse(value.AsSpan(9, 2), CultureInfo.InvariantCulture) < 24;

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (complete || buffer.Length > Rf20CandidatePolicy.EvidenceBytes - totalBytes)
            throw new IOException("AVC compact proof exceeded byte budget.");
        totalBytes += buffer.Length;
        foreach (var value in buffer)
        {
            if (value == (byte)'\n') Row();
            else
            {
                if (length >= line.Length) throw new IOException("AVC compact proof line exceeded limit.");
                line[length++] = value;
            }
        }
    }
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
    { ct.ThrowIfCancellationRequested(); Write(buffer.Span); return ValueTask.CompletedTask; }
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
    { ct.ThrowIfCancellationRequested(); Write(buffer, offset, count); return Task.CompletedTask; }
    void Finish()
    {
        if (complete || length != 0 || count <= 0 || optionalClockSeparator) throw new IOException("Incomplete AVC compact proof.");
        complete = true;
    }
    internal AvcFrameProof CompleteFrames()
    {
        if (!frames) throw new InvalidOperationException();
        Finish(); return new(count, Convert.ToHexStringLower(raw.GetHashAndReset()), Convert.ToHexStringLower(semantic.GetHashAndReset()),
            optionalEditorialClock ? editorialClockFrames : null);
    }
    internal AvcVideoPacketProof CompletePackets()
    {
        if (frames) throw new InvalidOperationException();
        Finish(); return new(count, packetBytes, Convert.ToHexStringLower(raw.GetHashAndReset()), Convert.ToHexStringLower(semantic.GetHashAndReset()));
    }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => totalBytes;
    public override long Position { get => totalBytes; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) { raw.Dispose(); semantic.Dispose(); } base.Dispose(disposing); }
}
