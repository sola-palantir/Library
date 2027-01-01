using System.Text;
using Library.Companion;
using Xunit;

namespace Library.Companion.Tests;

public sealed class EncoderProgressTests
{
    [Fact]
    public void PartialWritesCaptureOnlyCompleteTelemetryAndRetainErrors()
    {
        var ticks = new List<EncoderTelemetry>();
        using var stream = new EncoderProgressLog(ticks.Add);
        var bytes = Encoding.UTF8.GetBytes("frame=12\nfps=24.50\nstream_0_0_q=23.0\nbitrate= 50.0kbits/s\ntotal_size=32\nout_time_us=100000\nout_time_ms=100000\nout_time=00:00:00.100000\ndup_frames=0\ndrop_frames=0\nspeed=1.0x\nprogress=continue\n[encoder] real error\nframe=24\nfps=0.00\nprogress=end\n");
        for (var offset = 0; offset < bytes.Length; offset += 3) stream.Write(bytes.AsSpan(offset, Math.Min(3, bytes.Length - offset)));
        Assert.Equal(new EncoderTelemetry(12, 24.5, false), ticks[0]);
        Assert.Equal(new EncoderTelemetry(24, null, true), ticks[1]);
        Assert.Contains("real error", stream.Complete());
    }
    [Fact]
    public void UnknownMalformedRegressingAndIncompleteRecordsFailClosed()
    {
        var ticks = new List<EncoderTelemetry>();
        using var stream = new EncoderProgressLog(ticks.Add);
        stream.Write(Encoding.UTF8.GetBytes("frame=12\nfps=1\nprogress=continue\nstream_q=bad\nframe=11\nfps=1\nprogress=continue\nframe=13\nfps=NaN\nprogress=end\nframe=14\n"));
        Assert.Single(ticks);
        var diagnostic = stream.Complete();
        Assert.Contains("stream_q=bad", diagnostic);
        Assert.Contains("frame=11", diagnostic);
        Assert.Contains("fps=NaN", diagnostic);
        Assert.Contains("frame=14", diagnostic);
    }
    [Fact]
    public void OversizedLineStopsProcessLog()
    {
        using var stream = new EncoderProgressLog(_ => { });
        Assert.Throws<IOException>(() => stream.Write(Encoding.UTF8.GetBytes(new string('x', 4097))));
    }
    [Fact]
    public void CleanProgressDoesNotBecomeDiagnosticError()
    {
        var ticks = new List<EncoderTelemetry>();
        using var stream = new EncoderProgressLog(ticks.Add);
        stream.Write(Encoding.UTF8.GetBytes("frame=0\nfps=0.00\nbitrate=N/A\ntotal_size=N/A\nout_time_us=N/A\nout_time_ms=N/A\nout_time=N/A\nspeed=N/A\nprogress=continue\nframe=96\nfps=19.2\nprogress=end\n"));
        Assert.Equal("", stream.Complete());
        Assert.Equal(2, ticks.Count);
    }

    [Fact]
    public void TwelveHourFragmentedProgressStreamRemainsBoundedAndExact()
    {
        long last=0;int reports=0;bool ended=false;long totalBytes=0;
        using var stream=new EncoderProgressLog(tick=>
        {
            Assert.False(ended);Assert.Equal(last+24,tick.Frames);
            Assert.Equal(24d,tick.FramesPerSecond);
            last=tick.Frames;reports++;ended=tick.EncoderFinished;
        });
        // Simulate one actual FFmpeg -stats_period 1 block per second for
        // twelve hours; no real encode or sleep and no retained row list.
        for(int seconds=1;seconds<=43200;seconds++)
        {
            var block=Encoding.UTF8.GetBytes($"frame={seconds*24}\r\nfps=24.00\r\ntotal_size=N/A\r\nprogress={(seconds==43200?"end":"continue")}\r\n");
            totalBytes+=block.Length;
            for(int offset=0;offset<block.Length;offset+=7)
                stream.Write(block.AsSpan(offset,Math.Min(7,block.Length-offset)));
        }
        Assert.True(totalBytes<EncoderProgressLog.MaximumBytes);
        Assert.Equal(43200,reports);Assert.Equal(1036800,last);Assert.True(ended);
        Assert.Equal("",stream.Complete());
    }

    [Fact]
    public void FragmentedMalformedOrDuplicateBlocksAndPostEndDataRemainDiagnostic()
    {
        var ticks=new List<EncoderTelemetry>();
        using var stream=new EncoderProgressLog(ticks.Add);
        var bytes=Encoding.UTF8.GetBytes("frame=3\r\nfps=1\r\nframe=4\r\nprogress=continue\r\nframe=5\r\nfps=1\r\nprogress=end\r\nframe=6\r\nfps=1\r\nprogress=continue\r\n");
        foreach(byte value in bytes)stream.Write(new[]{value});
        Assert.Single(ticks);Assert.Equal(new EncoderTelemetry(5,1,true),ticks[0]);
        var diagnostic=stream.Complete();
        Assert.Contains("frame=3",diagnostic);Assert.Contains("frame=4",diagnostic);
        Assert.Contains("frame=6",diagnostic);Assert.Contains("progress=continue",diagnostic);
    }
}
