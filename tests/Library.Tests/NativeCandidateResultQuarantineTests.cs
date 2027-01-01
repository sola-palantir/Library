using Library.Api;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Library.Tests;

// Temporary invented queue and proposal data only. None of these tests create
// an encoder output, inspect media, or qualify any evidence for publication.
public sealed class NativeCandidateResultQuarantineTests
{
    static readonly DateTimeOffset Now = new(2026,12,31,18,0,0,TimeSpan.Zero);
    static string Id() => Guid.NewGuid().ToString("N");
    static string H(char c) => new(c,64);
    sealed record Approved(ReviewedPpsCandidateCommand Command, NativeCandidateCapability Capability,
        NativeCandidateGrant Grant, NativeCandidateApproval Approval);
    static Approved Create(long asset=11,long copy=22,string target="stage")
    {
        var cap=new NativeCandidateCapability(1,Id(),new string('a',40),
            NativeCandidateSupervision.FfmpegSha256,NativeCandidateSupervision.FfprobeSha256,
            [ReviewedPpsCandidateContract.Gpu],
            [new("source",NativeCandidateSupervision.SourceRole),new(target,NativeCandidateSupervision.StageRole)]);
        var source=new WorkerSource("source","invented/movie.mkv",new(123456,123,Id()),H('1'));
        var review=new AvcUnspecifiedSourceReview(source,asset,copy,["eng"],[new(1,"eng","main")],true);
        var command=new ReviewedPpsCandidateCommand(new(review,ReviewedPpsCandidateContract.SourceAlgorithm),
            H('2'),Id(),target,ReviewedPpsCandidateContract.Gpu,true);
        var grant=new NativeCandidateGrant(1,Id(),cap.WorkerId,NativeCandidateSupervision.Digest(cap),
            "source",target,Now.AddHours(-2),Now.AddHours(2));
        var approval=new NativeCandidateApproval(1,Id(),grant.GrantId,NativeCandidateSupervision.Digest(command),
            command.SourceProofSha256,NativeCandidateSupervision.HdrAbsent,NativeCandidateSupervision.NativeEvidence,
            Now.AddHours(-1),Now.AddHours(1),NativeCandidateSupervision.Digest(grant));
        return new(command,cap,grant,approval);
    }
    sealed class TempDb : IDisposable
    {
        readonly string home=Path.Combine(Path.GetTempPath(),"native-result-quarantine-"+Guid.NewGuid().ToString("N"));
        public TempDb()
        {
            Directory.CreateDirectory(home);
            Store=NativeCandidateQueueStore.Create(Pathname);
        }
        public string Pathname=>Path.Combine(home,"queue.sqlite");
        public NativeCandidateQueueStore Store {get;}
        public NativeCandidateQueueStore Open()=>NativeCandidateQueueStore.Open(Pathname,Store.InstanceId);
        public void MutateInventedDb(string sql,params (string Name,string Value)[] args)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder
                {DataSource=Pathname,Pooling=false,ForeignKeys=true}.ToString());
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText=sql;
            foreach(var (name,value) in args)cmd.Parameters.AddWithValue(name,value);
            cmd.ExecuteNonQuery();
        }
        public void Dispose()
        {
            SqliteConnection.ClearAllPools();Directory.Delete(home,true);
        }
    }
    static NativeCandidateQueueSnapshot Admit(NativeCandidateQueueStore store,Approved f)=>
        store.Admit(f.Command,f.Capability,f.Grant,f.Approval,Now);
    static NativeCandidateClaimReceipt Claim(NativeCandidateQueueStore store,Approved f)=>
        store.Claim(f.Command.JobId,0,f.Capability.WorkerId,Now);
    static void Refuses(Action action)
    {
        var error=Record.Exception(action);Assert.NotNull(error);
        Assert.True(error is IOException or InvalidDataException or ArgumentException or SqliteException
            or System.Text.Json.JsonException,"Unexpected refusal: "+error);
    }

    static NativeCandidateResultProposal Proposal(NativeCandidateQueueStore store,Approved f,NativeCandidateClaimReceipt claim)
    {
        var source=f.Command.SourceReview.Review.Source;
        var candidate=new WorkerSource(f.Command.TargetRootId,ReviewedPpsCandidateContract.Destination(f.Command),
            new(65432,456,Id()),H('3'));
        return new(NativeCandidateResultContract.Version,Id(),NativeCandidateResultContract.Kind,store.InstanceId,
            claim.JobId,claim.ClaimId,claim.Revision,claim.CommandSha256,claim.WorkerId,
            NativeCandidateSupervision.Digest(f.Capability),NativeCandidateSupervision.Digest(f.Grant),
            NativeCandidateSupervision.Digest(f.Approval),f.Capability.InstallationCommit,f.Capability.FfmpegSha256,
            f.Capability.FfprobeSha256,f.Command.Profile,f.Command.SourceReview.Review.SourceAssetId,
            f.Command.SourceReview.Review.SourceCopyId,source,f.Command.SourceProofSha256,candidate,
            NativeCandidateResultContract.OutputProofAlgorithm,H('4'),H('5'),claim.CommandSha256,H('5'),H('5'),true,H('6'));
    }
    static NativeCandidateQueueSnapshot Quarantine(NativeCandidateQueueStore store,NativeCandidateClaimReceipt claim,
        NativeCandidateResultProposal proposal,long? revision=null,string? worker=null,DateTimeOffset? now=null) =>
        store.QuarantineResult(claim.JobId,revision??claim.Revision,worker??claim.WorkerId,proposal,now??Now.AddSeconds(1));
    static void Pending(NativeCandidateQueueStore store,Approved f)
    {
        var snapshot=store.Get(f.Command.JobId);
        Assert.Equal("queued",snapshot.State.Status);Assert.Null(snapshot.QuarantinedResult);Assert.Null(snapshot.Claim);
    }

    [Fact]
    public void ExactProposalIsQuarantinedDurablyButNeverVerifiedSuccessfulOrReleasesAnyReservation()
    {
        using var db=new TempDb();var f=Create();Admit(db.Store,f);var claim=Claim(db.Store,f);
        var other=Create(33,44,"stage2");Admit(db.Store,other);
        var proposal=Proposal(db.Store,f,claim);
        var result=Quarantine(db.Store,claim,proposal);
        Assert.Equal("review-required",result.State.Status);
        Assert.Equal("unverified-result-proposal",result.ReviewReason);
        Assert.Equal(claim.Revision+1,result.State.Revision);
        Assert.Equal(claim.ClaimId,result.Claim!.ClaimId);
        var quarantine=Assert.IsType<NativeCandidateQuarantinedResult>(result.QuarantinedResult);
        Assert.Equal(proposal,quarantine.Proposal);
        Assert.Equal(NativeCandidateResultContract.Digest(proposal),quarantine.ProposalSha256);
        Assert.Equal(Now.AddSeconds(1),quarantine.ReceivedUtc);
        Assert.Equal(Now,result.LastContactUtc); // proposal timestamp does not renew claim contact
        Assert.False(quarantine.Proposal.ArchiveEligible);Assert.False(quarantine.Proposal.Executable);
        var reopened=db.Open();var saved=reopened.Get(claim.JobId);
        Assert.Equal(ExecutionContract.Serialize(result),ExecutionContract.Serialize(saved));
        Refuses(()=>Quarantine(reopened,claim,proposal,revision:saved.State.Revision,now:Now.AddSeconds(2)));
        Refuses(()=>Quarantine(reopened,claim,proposal with {ProposalId=Id()},revision:saved.State.Revision,now:Now.AddSeconds(2)));
        Pending(reopened,other);Refuses(()=>Claim(reopened,other));
        foreach(var action in new[]{"retry","resume","cancel","pause","mark-uncertain","success"})
            Refuses(()=>reopened.Control(claim.JobId,saved.State.Revision,action,Now.AddSeconds(2)));
        Refuses(()=>Admit(reopened,Create(11,55,"stage2")));
        // Quarantine remains a proposal irrespective of later time or worker
        // contact. This deliberately does not verify native evidence bytes.
        reopened.Sweep(Now.AddMinutes(10),TimeSpan.FromMinutes(1));
        reopened.RevokeGrant(f.Grant.GrantId,Now.AddMinutes(11));
        reopened.RevokeApproval(f.Approval.ApprovalId,Now.AddMinutes(11));
        Assert.Equal(ExecutionContract.Serialize(saved),ExecutionContract.Serialize(db.Open().Get(claim.JobId)));
        Refuses(()=>Claim(db.Open(),other));
    }

    [Fact]
    public void WrongWorkerRevisionAndAnyChangedBindingCannotWriteQuarantine()
    {
        using var db=new TempDb();var f=Create();Admit(db.Store,f);var claim=Claim(db.Store,f);
        var proposal=Proposal(db.Store,f,claim);
        var before=ExecutionContract.Serialize(db.Store.Get(claim.JobId));
        Refuses(()=>Quarantine(db.Store,claim,proposal,worker:Id()));
        Refuses(()=>Quarantine(db.Store,claim,proposal,revision:claim.Revision+1));
        foreach(var forged in new[]{
            proposal with {QueueInstanceId=Id()},proposal with {JobId=Id()},proposal with {ClaimId=Id()},
            proposal with {ClaimRevision=claim.Revision+1},proposal with {WorkerId=Id()},proposal with {CommandSha256=H('8')},
            proposal with {CapabilitySha256=H('8')},proposal with {GrantSha256=H('8')},proposal with {ApprovalSha256=H('8')},
            proposal with {InstallationCommit=new string('b',40)},proposal with {FfmpegSha256=H('8')},
            proposal with {FfprobeSha256=H('8')},proposal with {Profile=ReviewedPpsCandidateContract.Cpu},
            proposal with {SourceAssetId=12},proposal with {SourceCopyId=23},proposal with {SourceProofSha256=H('8')},
            proposal with {Source=proposal.Source with { Sha256=H('8') }},
            proposal with {Source=proposal.Source with { Observation=proposal.Source.Observation with { Identity=Id() } }},
            proposal with {Candidate=proposal.Candidate with { RelativePath=proposal.Candidate.RelativePath+".partial" }},
            proposal with {Candidate=proposal.Candidate with { RootId="source" }},
            proposal with {Candidate=proposal.Candidate with { Observation=proposal.Candidate.Observation with { Bytes=123457 } }},
            proposal with {Candidate=proposal.Candidate with { Observation=proposal.Source.Observation }},
            proposal with {Candidate=proposal.Candidate with { Sha256=proposal.Source.Sha256 }},
            proposal with {Candidate=proposal.Candidate with { Observation=proposal.Candidate.Observation with { Ticks=0 } }},
            proposal with {FullDecodePerformed=false},proposal with {FullDecodeEvidenceSha256="malformed"},
            proposal with {OutputProofAlgorithm="unqualified"},proposal with {OutputProofSha256="malformed"},
            proposal with {NativeResultSha256=H('8')},proposal with {IntentJournalSha256=H('8')},
            proposal with {ValidatedJournalSha256=H('8')},proposal with {CompletedJournalSha256=H('8')},
            proposal with {DtsNormalizationSha256=H('8')},proposal with {Executable=true},proposal with {ArchiveEligible=true},
            proposal with {Kind="candidate-ready"},proposal with {Version=2},proposal with {ProposalId=Guid.Empty.ToString("N")}
        })
        {
            Refuses(()=>Quarantine(db.Store,claim,forged));
            Assert.Equal(before,ExecutionContract.Serialize(db.Open().Get(claim.JobId)));
        }
        var other=Create(33,44,"stage2");Admit(db.Store,other);
        Refuses(()=>Claim(db.Open(),other));
        Assert.Equal("review-required",Quarantine(db.Store,claim,proposal).State.Status);
    }

    [Fact]
    public void ProgressRevisionMustMatchCurrentStateButClaimRevisionRemainsOriginal()
    {
        using var db=new TempDb();var f=Create();Admit(db.Store,f);var claim=Claim(db.Store,f);
        var proposal=Proposal(db.Store,f,claim);
        var start=new NativeCandidateProgress(1,"hashing-source",0,123456,0,11);
        var progressed=db.Store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,start,Now.AddSeconds(1));
        Refuses(()=>Quarantine(db.Store,claim,proposal,now:Now.AddSeconds(2)));
        Refuses(()=>Quarantine(db.Store,claim,proposal with {ClaimRevision=progressed.State.Revision},
            revision:progressed.State.Revision,now:Now.AddSeconds(2)));
        Refuses(()=>Quarantine(db.Store,claim,proposal,revision:progressed.State.Revision,now:Now));
        var accepted=Quarantine(db.Store,claim,proposal,revision:progressed.State.Revision,now:Now.AddSeconds(2));
        Assert.Equal(progressed.State.Revision+1,accepted.State.Revision);
        Assert.Equal(start,accepted.Progress);
        Assert.Equal(claim.Revision,accepted.QuarantinedResult!.Proposal.ClaimRevision);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("uncertain")]
    [InlineData("grant-revoked")]
    [InlineData("approval-revoked")]
    [InlineData("expired")]
    public void NonRunningOrExpiredAuthorityNeverAcceptsEvenStructurallyExactProposal(string mode)
    {
        using var db=new TempDb();var f=Create();Admit(db.Store,f);var claim=Claim(db.Store,f);
        var proposal=Proposal(db.Store,f,claim);var when=Now.AddSeconds(1);
        switch(mode)
        {
            case "cancel":db.Store.Control(claim.JobId,claim.Revision,"cancel",when);break;
            case "uncertain":db.Store.ReportReview(claim.JobId,claim.ClaimId,claim.WorkerId,"retained-partial",when);break;
            case "grant-revoked":db.Store.RevokeGrant(f.Grant.GrantId,when);break;
            case "approval-revoked":db.Store.RevokeApproval(f.Approval.ApprovalId,when);break;
            case "expired":when=f.Approval.ExpiresUtc;break;
        }
        var before=db.Open().Get(claim.JobId);
        Refuses(()=>Quarantine(db.Store,claim,proposal,revision:before.State.Revision,now:when));
        var actual=db.Open().Get(claim.JobId);
        Assert.Null(actual.QuarantinedResult);
        Assert.Equal(ExecutionContract.Serialize(before),ExecutionContract.Serialize(actual));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("digest")]
    [InlineData("json")]
    [InlineData("owner")]
    [InlineData("proposal-id")]
    [InlineData("missing-snapshot-proposal")]
    public void MissingCorruptOrWrongOwnerQuarantineHistoryRefusesEveryMutation(string mode)
    {
        using var db=new TempDb();var f=Create();Admit(db.Store,f);var claim=Claim(db.Store,f);
        var other=Create(33,44,"stage2");Admit(db.Store,other);
        var proposal=Proposal(db.Store,f,claim);
        var accepted=Quarantine(db.Store,claim,proposal);
        switch(mode)
        {
            case "missing":db.MutateInventedDb("DELETE FROM quarantined_results WHERE job_id=$id",("$id",claim.JobId));break;
            case "digest":db.MutateInventedDb("UPDATE quarantined_results SET proposal_sha256=$new WHERE job_id=$id",("$id",claim.JobId),("$new",H('8')));break;
            case "json":db.MutateInventedDb("UPDATE quarantined_results SET quarantine_json=$new WHERE job_id=$id",("$id",claim.JobId),("$new","{}"));break;
            case "owner":db.MutateInventedDb("UPDATE quarantined_results SET job_id=$new WHERE job_id=$id",("$id",claim.JobId),("$new",other.Command.JobId));break;
            case "proposal-id":db.MutateInventedDb("UPDATE quarantined_results SET proposal_id=$new WHERE job_id=$id",("$id",claim.JobId),("$new",Id()));break;
            case "missing-snapshot-proposal":db.MutateInventedDb("UPDATE jobs SET snapshot_json=json_set(snapshot_json,'$.quarantinedResult.proposal',NULL) WHERE id=$id",("$id",claim.JobId));break;
        }
        var corrupted=File.ReadAllBytes(db.Pathname);
        // The already-open path is reused intentionally: checking history only
        // at Open would not protect a mutation made after reopening.
        var store=db.Store;var fresh=Create(55,66,"stage2");
        Refuses(()=>store.Get(claim.JobId));
        Refuses(()=>Admit(store,fresh));
        Refuses(()=>store.Control(other.Command.JobId,0,"pause",Now.AddSeconds(2)));
        Refuses(()=>Claim(store,other));
        Refuses(()=>store.RevokeApproval(other.Approval.ApprovalId,Now.AddSeconds(2)));
        Refuses(()=>store.RevokeGrant(other.Grant.GrantId,Now.AddSeconds(2)));
        Refuses(()=>store.Sweep(Now.AddMinutes(5),TimeSpan.FromMinutes(1)));
        Refuses(()=>Quarantine(store,claim,proposal,revision:accepted.State.Revision,now:Now.AddSeconds(2)));
        Assert.Equal(corrupted,File.ReadAllBytes(db.Pathname));
    }

    [Fact]
    public void PreviousSchemaVersionIsRefusedWithoutMigrationOrDatabaseAdoption()
    {
        using var db=new TempDb();var f=Create();Admit(db.Store,f);
        db.MutateInventedDb("PRAGMA user_version=1");
        var prior=File.ReadAllBytes(db.Pathname);
        Refuses(()=>db.Open());Refuses(()=>db.Store.Control(f.Command.JobId,0,"pause",Now));
        Refuses(()=>Admit(db.Store,Create(33,44,"stage2")));
        Assert.Equal(prior,File.ReadAllBytes(db.Pathname));
    }

    [Fact]
    public async Task CompetingExactProposalsCannotOverwriteEachOther()
    {
        using var db=new TempDb();var f=Create();Admit(db.Store,f);var claim=Claim(db.Store,f);
        var a=Proposal(db.Store,f,claim);var b=Proposal(db.Store,f,claim);
        var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<(NativeCandidateQueueSnapshot? Snapshot,Exception? Error)> Attempt(NativeCandidateResultProposal proposal)
        {
            await gate.Task;
            try{return(Quarantine(db.Open(),claim,proposal),null);}
            catch(Exception ex){return(null,ex);}
        }
        var first=Task.Run(()=>Attempt(a));var second=Task.Run(()=>Attempt(b));gate.SetResult();
        var results=await Task.WhenAll(first,second);
        var winner=Assert.Single(results,r=>r.Snapshot is not null).Snapshot!;
        var error=Assert.Single(results,r=>r.Error is not null).Error!;
        Assert.True(error is IOException or InvalidDataException or ArgumentException or SqliteException,error.ToString());
        Assert.Equal(ExecutionContract.Serialize(winner),ExecutionContract.Serialize(db.Open().Get(claim.JobId)));
        Assert.Contains(winner.QuarantinedResult!.Proposal,new[]{a,b});
    }

    [Fact]
    public void StaleGapIsRefusedEvenWithoutSweepAndFinalizedTelemetryMustMatchProposedBytes()
    {
        using var db=new TempDb();var f=Create();Admit(db.Store,f);var claim=Claim(db.Store,f);
        var proposal=Proposal(db.Store,f,claim);
        var before=db.Open().Get(claim.JobId);
        Refuses(()=>Quarantine(db.Store,claim,proposal,now:Now.AddMinutes(5)));
        Assert.Equal(ExecutionContract.Serialize(before),ExecutionContract.Serialize(db.Open().Get(claim.JobId)));
        // A legitimate heartbeat before the stale cutoff remains possible.
        var start=new NativeCandidateProgress(1,"hashing-source",0,123456,0,11);
        db.Store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,start,Now.AddMinutes(4));
        var finalized=new NativeCandidateProgress(2,"verify-inventory",proposal.Candidate.Observation.Bytes,123456,5,11);
        var final=db.Store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,finalized,Now.AddMinutes(4).AddSeconds(1));
        var wrong=proposal with {Candidate=proposal.Candidate with
            {Observation=proposal.Candidate.Observation with {Bytes=proposal.Candidate.Observation.Bytes+1}}};
        Refuses(()=>Quarantine(db.Store,claim,wrong,revision:final.State.Revision,now:Now.AddMinutes(5)));
        Refuses(()=>Quarantine(db.Store,claim,proposal,revision:final.State.Revision,now:Now.AddMinutes(9).AddSeconds(1)));
        var accepted=Quarantine(db.Store,claim,proposal,revision:final.State.Revision,now:Now.AddMinutes(5));
        Assert.Equal(final.LastContactUtc,accepted.LastContactUtc);
        Assert.Equal(finalized,accepted.Progress);
        Assert.Equal("review-required",accepted.State.Status);
    }
}
