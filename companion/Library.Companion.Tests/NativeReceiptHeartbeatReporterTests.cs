using Library.Companion;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;

public sealed class NativeReceiptHeartbeatReporterTests
{
    static string H(char c)=>new(c,64);
    static string I(char c)=>new(c,32);
    static readonly DateTimeOffset Now=new(2026,12,31,18,0,0,TimeSpan.Zero);
    static NativeReceiptChallenge Challenge()
    {
        var source=new WorkerSource("source","invented.mkv",new(4096,1,"invented-file"),H('a'));
        var review=new AvcUnspecifiedSourceReview(source,1,1,["eng"],[new(1,"eng","main")],true);
        var command=new ReviewedPpsCandidateCommand(new(review,ReviewedPpsCandidateContract.SourceAlgorithm),H('b'),
            I('c'),"stage",ReviewedPpsCandidateContract.Cpu,true);
        var cap=new NativeCandidateCapability(1,I('d'),new string('e',40),NativeCandidateSupervision.FfmpegSha256,
            NativeCandidateSupervision.FfprobeSha256,[command.Profile],
            [new("source",NativeCandidateSupervision.SourceRole),new("stage",NativeCandidateSupervision.StageRole)]);
        var grant=new NativeCandidateGrant(1,I('f'),cap.WorkerId,NativeCandidateSupervision.Digest(cap),"source","stage",
            Now.AddHours(-1),Now.AddHours(1));
        var approval=new NativeCandidateApproval(1,I('1'),grant.GrantId,ReviewedPpsCandidateContract.Digest(command),
            command.SourceProofSha256,NativeCandidateSupervision.HdrAbsent,NativeCandidateSupervision.NativeEvidence,
            Now.AddMinutes(-10),Now.AddMinutes(30),NativeCandidateSupervision.Digest(grant));
        var binding=new NativeCandidateResultBinding(I('2'),I('3'),1,Now.AddMinutes(-1),approval.ExpiresUtc,
            command,cap,grant,approval);
        return new(1,I('4'),H('5'),H('6'),H('7'),binding,Now,Now.AddMinutes(5),new string('8',40));
    }

    [Fact]
    public void RepeatBeforeRealPhaseIsSilentAndCompleteActualSequenceIsBound()
    {
        var challenge=Challenge();var sent=new List<DispatchHeartbeat>();
        var reporter=new NativeReceiptHeartbeatReporter(challenge,sent.Add,default);
        reporter.RepeatCurrent();Assert.Empty(sent);Assert.Null(reporter.Last);
        string[] phases=["receipt-hash-before","preflight-inventory","preflight-frames","preflight-packets",
            "verify-inventory","verify-frames","verify-packets","verify-decode","verify-hashes","receipt-hash-after"];
        foreach(var phase in phases)
        {
            reporter.ReportPhase(phase);
            reporter.RepeatCurrent(); // substitute for one deterministic 30s tick
        }
        Assert.Equal(TimeSpan.FromSeconds(30),NativeReceiptHeartbeatReporter.Interval);
        Assert.Equal(20,sent.Count);Assert.Equal(sent[^1],reporter.Last);
        for(int i=0;i<sent.Count;i++)
        {
            Assert.Equal(i+1,sent[i].Sequence);
            Assert.Equal(phases[i/2],sent[i].Phase);
            Assert.Equal(challenge.SessionId,sent[i].ReceiptSessionId);
            Assert.Equal(challenge.Binding.ClaimId,sent[i].ClaimId);
            Assert.Equal(ReviewedPpsCandidateContract.Digest(challenge.Binding.Command),sent[i].CommandSha256);
            NativeReceiptVerificationContract.Validate(sent[i],i==0?null:sent[i-1],challenge);
        }
        reporter.Stop();reporter.RepeatCurrent();Assert.Equal(20,sent.Count);
        Assert.Throws<IOException>(()=>reporter.ReportPhase("receipt-hash-after"));
    }

    [Fact]
    public void ConcurrentRepeatsSerializeActualContactAndCannotInventPhase()
    {
        var challenge=Challenge();var sent=new List<DispatchHeartbeat>();
        var reporter=new NativeReceiptHeartbeatReporter(challenge,sent.Add,default);
        reporter.ReportPhase("receipt-hash-before");
        Parallel.For(0,64,_=>reporter.RepeatCurrent());
        reporter.ReportPhase("preflight-inventory");
        Parallel.For(0,64,_=>reporter.RepeatCurrent());
        Assert.Equal(130,sent.Count);
        Assert.Equal(Enumerable.Range(1,sent.Count).Select(n=>(long?)n),sent.Select(h=>h.Sequence));
        Assert.All(sent.Take(65),h=>Assert.Equal("receipt-hash-before",h.Phase));
        Assert.All(sent.Skip(65),h=>Assert.Equal("preflight-inventory",h.Phase));
    }

    [Fact]
    public void InvalidPhaseFailedSendAndCancellationDoNotAdvanceContact()
    {
        var challenge=Challenge();var sent=new List<DispatchHeartbeat>();bool fail=false;
        using var ct=new CancellationTokenSource();
        var reporter=new NativeReceiptHeartbeatReporter(challenge,h=>
        {
            if(fail)throw new IOException("invented transport refusal");
            sent.Add(h);
        },ct.Token);
        Assert.Throws<InvalidDataException>(()=>reporter.ReportPhase("verify-inventory"));
        Assert.Null(reporter.Last);
        reporter.ReportPhase("receipt-hash-before");
        Assert.Throws<InvalidDataException>(()=>reporter.ReportPhase("preflight-frames"));
        fail=true;
        Assert.Throws<IOException>(()=>reporter.RepeatCurrent());
        Assert.Equal(1,reporter.Last!.Sequence);Assert.Single(sent);
        fail=false;
        reporter.ReportPhase("preflight-inventory");
        Assert.Equal(2,reporter.Last!.Sequence);
        ct.Cancel();
        Assert.Throws<OperationCanceledException>(()=>reporter.RepeatCurrent());
        Assert.Throws<OperationCanceledException>(()=>reporter.ReportPhase("preflight-frames"));
        Assert.Equal(2,sent.Count);
    }

    [Fact]
    public async Task CancelledPeriodicTimerReturnsWithoutEmittingOrWaitingThirtySeconds()
    {
        var sent=new List<DispatchHeartbeat>();var reporter=new NativeReceiptHeartbeatReporter(Challenge(),sent.Add,default);
        reporter.ReportPhase("receipt-hash-before");
        using var stop=new CancellationTokenSource();stop.Cancel();
        await reporter.RepeatUntilStoppedAsync(stop.Token);
        Assert.Single(sent);Assert.Equal(1,reporter.Last!.Sequence);
        reporter.Stop();
    }
}
