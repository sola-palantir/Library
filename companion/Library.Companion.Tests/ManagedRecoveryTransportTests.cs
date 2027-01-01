using Library.Companion;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;

public sealed class ManagedRecoveryTransportTests
{
    static string H(char c)=>new(c,64);
    static string I(char c)=>new(c,32);
    static ManagedRecoveryStart Start()=>new(H('a'),I('b'),H('c'),H('d'));

    [Fact]
    public void RealPhaseAndCheckpointContactNeverInventsProgressAndRetainsContiguousClaimSequence()
    {
        var start=Start();var sent=new List<ManagedRecoveryHeartbeat>();
        var reporter=new ManagedRecoveryHeartbeatReporter(start,sent.Add,default);
        reporter.Repeat();Assert.Empty(sent);
        string[] phases=["recovery-hash-before","preflight-inventory","preflight-frames","preflight-packets",
            "verify-inventory","verify-frames","verify-packets","verify-dts-packets","verify-dts-frames",
            "verify-dts-packets","verify-dts-frames","verify-decode","verify-hashes","recovery-hash-after",
            "recovery-intent","recovery-verified","recovery-publishing","recovery-published",
            "recovery-hash-before","preflight-inventory","preflight-frames","preflight-packets",
            "verify-inventory","verify-frames","verify-packets","verify-dts-packets","verify-dts-frames",
            "verify-decode","verify-hashes","recovery-hash-after","recovery-completed"];
        foreach(var phase in phases){reporter.Report(phase);reporter.Repeat();}
        Assert.Equal(phases.Length*2,sent.Count);
        Assert.Equal(TimeSpan.FromSeconds(30),ManagedRecoveryHeartbeatReporter.Interval);
        for(int i=0;i<sent.Count;i++)
        {
            Assert.Equal(start.ClaimId,sent[i].ClaimId);Assert.Equal((long)i+1,sent[i].Sequence);
            Assert.Equal(phases[i/2],sent[i].Phase);
        }
        reporter.Stop();reporter.Repeat();Assert.Equal(phases.Length*2,sent.Count);
        Assert.Throws<IOException>(()=>reporter.Report("recovery-hash-after"));
    }

    [Fact]
    public void FailedSendUnknownOrSkippedInitialPhaseCannotConsumeSequence()
    {
        var sent=new List<ManagedRecoveryHeartbeat>();bool fail=true;
        var reporter=new ManagedRecoveryHeartbeatReporter(Start(),h=>{if(fail)throw new IOException();sent.Add(h);},default);
        Assert.Throws<IOException>(()=>reporter.Report("recovery-completed"));
        Assert.Throws<IOException>(()=>reporter.Report("invented-percent"));
        Assert.Throws<IOException>(()=>reporter.Report("recovery-hash-before"));Assert.Null(reporter.Last);
        fail=false;reporter.Report("recovery-hash-before");
        Assert.Equal(1L,reporter.Last!.Sequence);
        Parallel.For(0,20,_=>reporter.Repeat());
        Assert.Equal(Enumerable.Range(1,21).Select(v=>(long)v),sent.Select(v=>v.Sequence));
    }

    [Fact]
    public async Task CancellationStopsPeriodicContactAndCannotEmitAfterDeadline()
    {
        using var cancel=new CancellationTokenSource();
        var sent=new List<ManagedRecoveryHeartbeat>();
        var reporter=new ManagedRecoveryHeartbeatReporter(Start(),sent.Add,cancel.Token);
        cancel.Cancel();
        await reporter.RepeatUntilStoppedAsync(cancel.Token);
        Assert.Throws<OperationCanceledException>(()=>reporter.Report("recovery-hash-before"));
        Assert.Empty(sent);
    }

    [Fact]
    public void OnlyExactClaimResultFinishIsAccepted()
    {
        var start=Start();
        ManagedRecoveryWorkerEntry.ValidateFinish(new(start.ClaimId,H('e')),start,H('e'));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryWorkerEntry.ValidateFinish(new(I('f'),H('e')),start,H('e')));
        Assert.Throws<InvalidDataException>(()=>ManagedRecoveryWorkerEntry.ValidateFinish(new(start.ClaimId,H('f')),start,H('e')));
    }
}
