using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Execution;

namespace Library.Companion;

// Deliberately distinct from WorkerCommand/WorkerResult. No API, CLI or sample
// endpoint can request this candidate or register it as verified catalog media.
public record Rf20CandidateCommand(WorkerCommand ReviewedSource, bool ConfirmFullTitle, string Profile);
public record Rf20Progress(string Phase, long CandidateBytes, long MaximumBytes,
    int CompletedMilestones = 0, int TotalMilestones = 11, long? FramesEncoded = null, long? TotalFrames = null,
    double? FramesPerSecond = null, double? EncodeEtaSeconds = null);
public record Rf20StreamProof(int Index, long Count, string Sha256);
public record Rf20CandidateResult(string CommandSha256, WorkerSource Source, string TargetRootId,
    string RelativePath, FileObservation Output, string Sha256, Rf20StreamProof Frames,
    Rf20StreamProof[] CopiedStreams, string FfmpegSha256, string FfprobeSha256, long PeakCommittedBytes,
    bool ArchiveEligible = false);

// The exact source and track plan must already have been approved offline.
// A digest is an integrity binding, not authentication; the allowlist must be
// supplied by trusted local configuration, never by a remote worker command.
internal static class Rf20CandidatePolicy
{
    internal const string Profile = "protected-full-title-1080-rf20-slow-v1";
    // User-selected CQ is encoded in the immutable profile identity. No free-form
    // encoder/arguments may enter this protected, offline candidate-only path.
    internal const string GpuCq24 = "protected-full-title-1080-nvenc-p7-hq-cq24-v1";
    internal const string GpuCq25 = "protected-full-title-1080-nvenc-p7-hq-cq25-v1";
    internal const string GpuCq26 = "protected-full-title-1080-nvenc-p7-hq-cq26-v1";
    internal static string? GpuQuality(string profile) => profile switch
    {
        Profile => null, GpuCq24 => "24", GpuCq25 => "25", GpuCq26 => "26",
        _ => throw new IOException("Unknown protected full-title encoding profile.")
    };
    internal const long MaximumSourceBytes = ReviewedPpsCandidateContract.MaximumSourceBytes;
    internal const long ReserveBytes = 50L << 30;
    internal const long EvidenceBytes = 1L << 30;
    internal static string Digest(Rf20CandidateCommand command) => DerivedMedia.Digest(ExecutionContract.Serialize(command));
    internal static string Destination(Rf20CandidateCommand command) => $"{(GpuQuality(command.Profile) is { } cq ? $"nvenc-cq{cq}" : "rf20")}-{command.ReviewedSource.JobId}.mkv";

    internal static void Validate(Rf20CandidateCommand command, IReadOnlySet<string> approvals)
    {
        if (command is null || command.ReviewedSource is null) throw new ArgumentException("Missing candidate review.");
        ExecutionContract.Validate(command.ReviewedSource);
        var review = command.ReviewedSource;
        _ = GpuQuality(command.Profile);
        if (!command.ConfirmFullTitle || review.Plan.Encoding != DerivedMedia.SdrEncoding ||
            review.Source.Observation.Bytes is <= 0 or > MaximumSourceBytes || !approvals.Contains(Digest(command)))
            throw new IOException("Exact locally approved full-title encoding candidate required.");
        if (review.Plan.Streams.Any(s => s.Type is not ("video" or "audio" or "subtitle")))
            throw new IOException("Attachments and other stream types are outside this candidate envelope.");
    }

    internal static void CheckSource(Rf20CandidateCommand command, JsonElement probe)
    {
        var plan = command.ReviewedSource.Plan;
        // Reuse the existing SDR/color/track policy; never infer unknown range.
        if (ExecutionContract.Serialize(DerivedMedia.Select(probe, plan.Request)) != ExecutionContract.Serialize(plan.Streams) ||
            DerivedMedia.ProbeSignature(probe) != plan.ProbeSignature)
            throw new IOException("Source differs from the immutable review.");
        var video = probe.GetProperty("streams").EnumerateArray().Single(s => DerivedMedia.Text(s, "codec_type") == "video");
        if (DerivedMedia.Text(video, "color_range") != "tv" ||
            !new[] { "bt709", "smpte170m", "bt470bg" }.Contains(DerivedMedia.Text(video, "color_space")) ||
            !new[] { "bt709", "smpte170m", "bt470bg" }.Contains(DerivedMedia.Text(video, "color_primaries")) ||
            !new[] { "bt709", "smpte170m", "bt470bg" }.Contains(DerivedMedia.Text(video, "color_transfer")))
            throw new IOException("Explicit limited-range SDR color metadata required; unknown/full range are not promoted by this path.");
        var duration = Duration(probe);
        if (duration <= 0 || duration > 21600) throw new IOException("Source duration exceeds candidate envelope.");
    }

    internal static double Duration(JsonElement probe) =>
        double.TryParse(DerivedMedia.Text(probe.GetProperty("format"), "duration"), CultureInfo.InvariantCulture, out var duration) && double.IsFinite(duration) && duration > 0
            ? duration : throw new IOException("Finite positive container duration required.");

    internal static string[] Arguments(Rf20CandidateCommand command)
    {
        var plan = command.ReviewedSource.Plan;
        var args = new List<string> { "-nostdin", "-hide_banner", "-v", "error", "-xerror", "-max_alloc", "67108864",
            "-protocol_whitelist", "fd", "-format_whitelist", "matroska,webm", "-noautorotate", "-threads", "4",
            "-copyts", "-i", "fd:" };
        foreach (var stream in plan.Streams) args.AddRange(["-map", $"0:{stream.Index}"]);
        args.AddRange(["-map_metadata", "0", "-map_chapters", "0", "-c", "copy"]);
        if (GpuQuality(command.Profile) is { } cq)
            args.AddRange(["-c:v:0", "hevc_nvenc", "-preset:v:0", "p7", "-tune:v:0", "hq",
                "-rc:v:0", "vbr", "-cq:v:0", cq, "-b:v:0", "0"]);
        else
            args.AddRange(["-c:v:0", "libx265", "-crf:v:0", "20", "-preset:v:0", "slow",
                "-x265-params", "pools=6:frame-threads=2:range=limited:log-level=warning"]);
        args.AddRange(["-pix_fmt:v:0", "yuv420p", "-fps_mode:v:0", "passthrough", "-enc_time_base:v:0", "demux", "-color_range", "tv",
            "-max_muxing_queue_size", "512", "-muxing_queue_data_threshold", "16777216", "-avoid_negative_ts", "disabled"]);
        for (var i = 0; i < plan.Streams.Length; i++)
        {
            var stream = plan.Streams[i];
            args.AddRange([$"-disposition:{i}", stream.Dispositions.Length == 0 ? "0" : string.Join('+', stream.Dispositions)]);
            if (stream.Language.Length > 0) args.AddRange([$"-metadata:s:{i}", $"language={stream.Language}"]);
        }
        // -fs also stops a runaway encoder; the finished file is checked against
        // the same bound and all frame/packet evidence before any publication.
        args.AddRange(["-fs", command.ReviewedSource.Source.Observation.Bytes.ToString(CultureInfo.InvariantCulture),
            "-f", "matroska", "-y", "fd:"]);
        return args.ToArray();
    }

    internal static void CheckOutput(Rf20CandidateCommand command, JsonElement source, JsonElement output)
    {
        SampleValidation.ValidateStreamInventory(command.ReviewedSource.Plan, source, output);
        if (!DerivedMedia.Text(output.GetProperty("format"), "format_name").Split(',').Contains("matroska")) throw new IOException("Output is not Matroska.");
        if (Math.Abs(Duration(source) - Duration(output)) > 0.050)
            throw new IOException("Full-title container duration changed.");
        static string Chapters(JsonElement root)
        {
            if (!root.TryGetProperty("chapters", out var chapters)) throw new IOException("Chapter inventory missing.");
            return ExecutionContract.Serialize(chapters.EnumerateArray().Select(c => new {
                start = DerivedMedia.Text(c, "start_time"), end = DerivedMedia.Text(c, "end_time"),
                tags = c.TryGetProperty("tags", out var tags) ? tags.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => new { p.Name, value = p.Value.ToString() }).ToArray() : []
            }));
        }
        if (Chapters(source) != Chapters(output)) throw new IOException("Chapter timing or tags changed.");
    }

    internal static void Match(Rf20CandidateCommand command, Rf20CandidateResult result)
    {
        if (result is null || result.Output is null || result.Frames is null || result.CopiedStreams is null)
            throw new IOException("Incomplete candidate evidence.");
        ExecutionContract.Hash(result.Sha256);
        if (result.ArchiveEligible || result.CommandSha256 != Digest(command) ||
            result.Source != command.ReviewedSource.Source || result.TargetRootId != command.ReviewedSource.TargetRootId ||
            result.RelativePath != Destination(command) || result.Output.Bytes <= 0 ||
            result.Output.Bytes > result.Source.Observation.Bytes || string.IsNullOrEmpty(result.Output.Identity) ||
            result.FfmpegSha256 != NativeMediaProcessor.FfmpegSha256 || result.FfprobeSha256 != NativeMediaProcessor.FfprobeSha256 ||
            result.PeakCommittedBytes is <= 0 or > (8L << 30) || result.Frames.Count <= 0 ||
            result.Frames.Index != command.ReviewedSource.Plan.Streams.Single(s => s.Type == "video").Index ||
            !result.CopiedStreams.Select(s => s.Index).SequenceEqual(command.ReviewedSource.Plan.Streams.Where(s => s.Type != "video").Select(s => s.Index)) ||
            result.CopiedStreams.Any(s => s.Count < 0))
            throw new IOException("Candidate receipt does not match the reviewed command.");
        ExecutionContract.Hash(result.Frames.Sha256);
        foreach (var proof in result.CopiedStreams) ExecutionContract.Hash(proof.Sha256);
        foreach (var audio in command.ReviewedSource.Plan.Streams.Where(s => s.Type == "audio"))
            if (result.CopiedStreams.Single(s => s.Index == audio.Index).Count == 0) throw new IOException("Missing copied audio proof.");
    }
}

// Compact FFprobe rows are consumed incrementally, never a whole-title JSON
// document. Matched fields are digested per stream, excluding stream index
// (mapped by the approved track plan). Missing/extraneous evidence stops safely.
internal sealed class Rf20EvidenceSink : Stream
{
    readonly Dictionary<int, (IncrementalHash Hash, long Count)> evidence;
    readonly Dictionary<int, SelectedStream> streams;
    readonly Dictionary<int, int> map;
    readonly HashSet<int> knownIndices;
    readonly bool frames, output;
    readonly string colorRange, colorSpace, colorPrimaries, colorTransfer, width, height, sar;
    readonly byte[] line = new byte[4096];
    int length; long bytes, rows; decimal? prior;
    bool finished;
    static readonly string[] FrameFields = ["best_effort_timestamp_time", "width", "height", "pix_fmt", "sample_aspect_ratio",
        "interlaced_frame", "color_range", "color_space", "color_primaries", "color_transfer"];
    static readonly string[] PacketFields = ["pts_time", "dts_time", "duration_time", "size", "data_hash"];
    internal Rf20EvidenceSink(SelectedStream[] selection, bool output, bool frames, JsonElement video, IEnumerable<int> knownSourceIndices)
    {
        this.frames = frames; this.output = output;
        streams = selection.ToDictionary(s => s.Index);
        map = selection.Select((s, i) => (key: output ? i : s.Index, s.Index)).ToDictionary(x => x.key, x => x.Index);
        knownIndices = output ? map.Keys.ToHashSet() : knownSourceIndices.ToHashSet();
        if (!map.Keys.All(knownIndices.Contains)) throw new IOException("Selected stream absent from complete inventory.");
        evidence = selection.Where(s => frames ? s.Type == "video" : s.Type != "video").ToDictionary(s => s.Index, _ => (IncrementalHash.CreateHash(HashAlgorithmName.SHA256), 0L));
        colorRange = DerivedMedia.Text(video, "color_range"); colorSpace = DerivedMedia.Text(video, "color_space");
        colorPrimaries = DerivedMedia.Text(video, "color_primaries"); colorTransfer = DerivedMedia.Text(video, "color_transfer");
        width = DerivedMedia.Text(video, "width"); height = DerivedMedia.Text(video, "height"); sar = DerivedMedia.Text(video, "sample_aspect_ratio");
    }
    internal static string[] Arguments(bool frames) => frames
        ? ["-select_streams", "v:0", "-show_frames", "-show_entries", "frame=" + string.Join(',', FrameFields) + ":frame_side_data=side_data_type", "-of", "compact=p=1:nk=0", "fd:"]
        : ["-show_packets", "-show_data_hash", "sha256", "-show_entries", "packet=stream_index," + string.Join(',', PacketFields) + ":packet_side_data=side_data_type", "-of", "compact=p=1:nk=0", "fd:"];
    static bool Timing(string value) => value == "N/A" || decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    void Row()
    {
        if (++rows > 20_000_000) throw new IOException("Full-title evidence row budget exhausted.");
        var text = new UTF8Encoding(false, true).GetString(line, 0, length).TrimEnd('\r');
        var cells = text.Split('|');
        if (cells[0] != (frames ? "frame" : "packet")) throw new IOException("Unexpected native evidence row.");
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var cell in cells.Skip(1))
        {
            var at = cell.IndexOf('=');
            if (at <= 0) throw new IOException("Incomplete native evidence field.");
            var key = cell[..at]; var value = cell[(at + 1)..];
            // Encoders carry ordinary unregistered encoder-signature SEI. Do
            // not ignore unknown or HDR side data, nor packet side data.
            if (frames && (key == "side_data_type" || key.EndsWith(":side_data_type", StringComparison.Ordinal)) &&
                value is "H.26[45] User Data Unregistered SEI message" or "H.264 User Data Unregistered SEI message" or "H.265 User Data Unregistered SEI message")
                continue;
            if (!fields.TryAdd(key, value)) throw new IOException("Duplicate native evidence field.");
        }
        int index;
        if (frames)
        {
            index = evidence.Keys.Single();
            if (fields.Count != FrameFields.Length || FrameFields.Any(f => !fields.ContainsKey(f))) throw new IOException("Incomplete frame proof.");
            if (!decimal.TryParse(fields["best_effort_timestamp_time"], NumberStyles.Float, CultureInfo.InvariantCulture, out var time) ||
                prior != null && time <= prior || fields["interlaced_frame"] != "0" || fields["pix_fmt"] != "yuv420p" ||
                fields["color_range"] != colorRange || fields["color_space"] != colorSpace ||
                fields["color_primaries"] != colorPrimaries || fields["color_transfer"] != colorTransfer ||
                fields["sample_aspect_ratio"] is "" or "N/A" || fields["sample_aspect_ratio"] != sar ||
                fields["width"] != width || fields["height"] != height ||
                !int.TryParse(fields["width"], out var w) || !int.TryParse(fields["height"], out var h) ||
                w is < 16 or > 1920 || h is < 16 or > 1080)
                throw new IOException("Frame timing/format/color is unqualified.");
            prior = time;
        }
        else
        {
            if (!fields.Remove("stream_index", out var raw) || !int.TryParse(raw, out var actual))
                throw new IOException("Missing packet stream index.");
            if (!map.TryGetValue(actual, out index))
            {
                // Source packets from intentionally excluded reviewed streams are
                // irrelevant; output packets may not belong to an unmapped stream.
                if (output || !knownIndices.Contains(actual)) throw new IOException("Unexpected packet stream outside inventory.");
                return;
            }
            if (streams[index].Type == "video") return;
            if (fields.Count != PacketFields.Length || PacketFields.Any(f => !fields.ContainsKey(f)) ||
                !long.TryParse(fields["size"], out var size) || size <= 0 ||
                !decimal.TryParse(fields["pts_time"], NumberStyles.Float, CultureInfo.InvariantCulture, out _) ||
                !Timing(fields["dts_time"]) || !Timing(fields["duration_time"]) ||
                fields["data_hash"].Length != 71 || !fields["data_hash"].StartsWith("SHA256:", StringComparison.Ordinal))
                throw new IOException("Missing copied packet proof.");
            ExecutionContract.Hash(fields["data_hash"][7..].ToLowerInvariant());
        }
        var state = evidence[index];
        var payload = string.Join('|', (frames ? FrameFields : PacketFields).Select(f => fields[f])) + "\n";
        state.Hash.AppendData(Encoding.UTF8.GetBytes(payload));
        evidence[index] = (state.Hash, state.Count + 1);
    }
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (finished || buffer.Length > Rf20CandidatePolicy.EvidenceBytes - bytes) throw new IOException("Evidence exceeds byte budget.");
        bytes += buffer.Length;
        foreach (var b in buffer)
        {
            if (b == 10) { if (length == 0) throw new IOException("Empty evidence row."); Row(); length = 0; }
            else { if (length == line.Length) throw new IOException("Evidence row exceeds byte budget."); line[length++] = b; }
        }
    }
    internal Rf20StreamProof[] Complete()
    {
        if (finished || length != 0) throw new IOException("Incomplete or already consumed evidence stream.");
        finished = true;
        if (evidence.Any(p => p.Value.Count == 0 && (frames || streams[p.Key].Type == "audio"))) throw new IOException("Required full-title evidence missing.");
        return evidence.Select(p => new Rf20StreamProof(p.Key, p.Value.Count, Convert.ToHexStringLower(p.Value.Hash.GetHashAndReset()))).ToArray();
    }
    protected override void Dispose(bool disposing)
    { if (disposing) foreach (var item in evidence.Values) item.Hash.Dispose(); base.Dispose(disposing); }
    public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
    public override long Length => bytes; public override long Position { get => bytes; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
