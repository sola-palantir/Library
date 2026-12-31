using System.Security.Cryptography;
using System.Text.Json;
using Library.Execution;

namespace Library.Companion.Tests;

// Explicit, local Windows qualification only. No path to real source media,
// no external tools downloaded, and all generated evidence is retained.
public static class NativeSeekableFdQualification
{
    public static string Run(string parent, string toolsRoot)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var tools = new Scope(toolsRoot);
        using var ffmpeg = tools.Read("bin/ffmpeg.exe");
        using var ffprobe = tools.Read("bin/ffprobe.exe");
        if (Convert.ToHexStringLower(SHA256.HashData(ffmpeg)) != NativeMediaProcessor.FfmpegSha256 ||
            Convert.ToHexStringLower(SHA256.HashData(ffprobe)) != NativeMediaProcessor.FfprobeSha256)
            throw new IOException("Native tool binary changed.");
        var home = Path.Combine(parent, "seekable-fd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        using var scope = new Scope(home);
        using var ct = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        // Generate an invented 1080p H.264 test pattern by the unchanged pipe
        // path. Neither inherited input/output argument contains a pathname.
        using (var source = WindowsPublication.Open(scope, "invented.mkv"))
        {
            var generated = NativeProcess.Run(tools.Resolve("bin/ffmpeg.exe"),
                ["-nostdin", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=24:duration=4",
                 "-c:v", "libx264", "-preset", "ultrafast", "-threads", "2", "-f", "matroska", "pipe:1"],
                null, source, NativeProcessLimits.Sample, 33554432, ct.Token).GetAwaiter().GetResult();
            if (generated.ExitCode != 0 || generated.Stderr.Length != 0)
                throw new IOException("Invented pipe generation failed: " + generated.Stderr);
            source.Flush(true);
        }
        using var input = scope.Read("invented.mkv");
        var sourceHash = Convert.ToHexStringLower(SHA256.HashData(input));
        using var output = WindowsPublication.Open(scope, "candidate.partial");
        var positiveTicks = 0;
        var encoded = NativeProcess.RunFullTitle(tools.Resolve("bin/ffmpeg.exe"),
            ["-nostdin", "-v", "error", "-xerror", "-protocol_whitelist", "fd", "-format_whitelist", "matroska,webm",
             "-i", "fd:", "-map", "0:v:0", "-c:v", "libx265", "-crf", "20", "-preset", "slow", "-threads", "4",
             "-x265-params", "pools=6:frame-threads=2:range=limited:log-level=error",
             "-flush_packets", "1", "-cluster_time_limit", "250", "-f", "matroska", "-y", "fd:"],
            input, Stream.Null, 33554432, ct.Token, output,
            bytes => { if (bytes > 0) Interlocked.Increment(ref positiveTicks); }).GetAwaiter().GetResult();
        if (encoded.ExitCode != 0 || encoded.Stderr.Length != 0 || encoded.OutputBytes <= 0)
            throw new IOException(WindowsRf20CandidateWorker.NativeFailure("descriptor regression", encoded));
        output.Flush(true);
        if (positiveTicks < 2) throw new IOException("Fixture did not exercise repeated live output monitoring.");
        output.Position = 0;
        Span<byte> header = stackalloc byte[4];
        output.ReadExactly(header);
        if (!header.SequenceEqual(new byte[] { 0x1a, 0x45, 0xdf, 0xa3 }))
            throw new IOException("Matroska EBML header missing or overwritten.");
        using var evidence = new MemoryStream();
        var probed = NativeProcess.RunFullTitle(tools.Resolve("bin/ffprobe.exe"),
            ["-v", "error", "-protocol_whitelist", "fd", "-show_streams", "-show_format", "-of", "json", "fd:"],
            output, evidence, 1048576, ct.Token).GetAwaiter().GetResult();
        if (probed.ExitCode != 0 || probed.Stderr.Length != 0)
            throw new IOException("Inherited fd: candidate probe failed: " + probed.Stderr);
        using var parsed = JsonDocument.Parse(evidence.ToArray());
        var root = parsed.RootElement;
        if (root.GetProperty("streams").GetArrayLength() != 1 ||
            DerivedMedia.Text(root.GetProperty("streams")[0], "codec_name") != "hevc" ||
            !DerivedMedia.Text(root.GetProperty("format"), "format_name").Split(',').Contains("matroska"))
            throw new IOException("Candidate inventory changed.");
        input.Position = 0;
        if (Convert.ToHexStringLower(SHA256.HashData(input)) != sourceHash)
            throw new IOException("Invented source changed.");
        return ExecutionContract.Serialize(new { synthetic = true, sourceHash, outputBytes = encoded.OutputBytes,
            sourceUnchanged = true, outputProtocol = "fd", readAttributesOnly = true, positiveTicks, ebmlHeader = true, root = home });
    }
}
