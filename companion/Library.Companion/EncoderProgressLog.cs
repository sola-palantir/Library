using System.Globalization;
using System.Text;

namespace Library.Companion;

public record EncoderTelemetry(long Frames, double? FramesPerSecond, bool EncoderFinished);

// FFmpeg emits -progress pipe:2 key/value blocks on stderr. Only complete,
// recognized blocks are telemetry. Other bytes remain error evidence and keep
// the worker's fail-closed non-empty-stderr rule. Both line and log are bounded.
internal sealed class EncoderProgressLog(Action<EncoderTelemetry> report) : Stream
{
    internal const long MaximumBytes = 64L << 20;
    readonly MemoryStream diagnostics = new();
    readonly List<byte> line = new(256);
    readonly Dictionary<string, string> block = new(StringComparer.Ordinal);
    readonly List<string> record = new();
    long lastFrame;
    bool finished;
    static readonly HashSet<string> Fields = ["frame", "fps", "bitrate", "total_size", "out_time_us",
        "out_time_ms", "out_time", "dup_frames", "drop_frames", "speed", "progress"];
    void Diagnostic(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value + "\n");
        if (diagnostics.Length + bytes.Length > 65536) throw new IOException("Native diagnostic limit exceeded.");
        diagnostics.Write(bytes);
    }
    void Reset()
    {
        block.Clear(); record.Clear();
    }
    void FlushRecord()
    {
        foreach (var entry in record) Diagnostic(entry);
        Reset();
    }
    void Line()
    {
        var value = Encoding.UTF8.GetString(line.ToArray()).TrimEnd('\r');
        line.Clear();
        if (value.Length == 0) return;
        var split = value.IndexOf('=');
        if (split <= 0) { Diagnostic(value); return; }
        var key = value[..split]; var field = value[(split + 1)..];
        var quality = key.Length >= 12 && key.StartsWith("stream_", StringComparison.Ordinal) && key.EndsWith("_q", StringComparison.Ordinal) &&
            key[7..^2].Split('_').Length == 2 && key[7..^2].Split('_').All(s => int.TryParse(s, out var n) && n >= 0);
        bool Finite(string number) => double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n);
        bool Integer(string number) => long.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        var validValue = key switch
        {
            "frame" or "dup_frames" or "drop_frames" => Integer(field) && !field.StartsWith('-'),
            "fps" => Finite(field),
            "total_size" or "out_time_ms" or "out_time_us" => field == "N/A" || Integer(field),
            "bitrate" => field == "N/A" || (field.EndsWith("kbits/s", StringComparison.Ordinal) && Finite(field[..^7])),
            "speed" => field == "N/A" || (field.EndsWith('x') && Finite(field[..^1])),
            "out_time" => field == "N/A" || (field.Contains(':') && field.All(c => char.IsAsciiDigit(c) || c is ':' or '.' or '-')),
            "progress" => field is "continue" or "end",
            _ => quality && Finite(field)
        };
        if ((!Fields.Contains(key) && !quality) || finished || !validValue)
        { Diagnostic(value); return; }
        if (block.Count >= 24 || !block.TryAdd(key, field))
        { FlushRecord(); Diagnostic(value); return; }
        record.Add(value);
        if (key != "progress") return;
        if (field is not ("continue" or "end") ||
            !block.TryGetValue("frame", out var frameText) ||
            !long.TryParse(frameText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var frame) ||
            frame < lastFrame ||
            !block.TryGetValue("fps", out var fpsText) ||
            !double.TryParse(fpsText, NumberStyles.Float, CultureInfo.InvariantCulture, out var fps) ||
            !double.IsFinite(fps) || fps < 0)
        { FlushRecord(); return; }
        lastFrame = frame;
        finished = field == "end";
        report(new(frame, fps > 0 ? fps : null, finished));
        Reset();
    }
    internal string Complete()
    {
        if (line.Count != 0) Line();
        if (record.Count != 0) FlushRecord();
        return Encoding.UTF8.GetString(diagnostics.ToArray());
    }
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        foreach (var value in buffer)
        {
            if (value == (byte)'\n') Line();
            else
            {
                if (line.Count >= 4096) throw new IOException("Native diagnostic/progress line exceeds limit.");
                line.Add(value);
            }
        }
    }
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
    { ct.ThrowIfCancellationRequested(); Write(buffer.Span); return ValueTask.CompletedTask; }
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
    { ct.ThrowIfCancellationRequested(); Write(buffer, offset, count); return Task.CompletedTask; }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) diagnostics.Dispose(); base.Dispose(disposing); }
}
