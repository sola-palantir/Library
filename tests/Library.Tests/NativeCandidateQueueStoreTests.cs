using Library.Api;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Library.Tests;

// Synthetic, isolated SQLite databases only. No media handles, worker transport,
// external service, catalog or production store are created by these tests.
public sealed class NativeCandidateQueueStoreTests
{
    static readonly DateTimeOffset Now = new(2026,12,31,18,0,0,TimeSpan.Zero);
    static string Id() => Guid.NewGuid().ToString("N");
    static string H(char c) => new(c,64);
    sealed record Approved(ReviewedPpsCandidateCommand Command, NativeCandidateCapability Capability,
        NativeCandidateGrant Grant, NativeCandidateApproval Approval);
    static NativeCandidateCapability Capability(string? worker=null) => new(1,worker??Id(),new string('a',40),
        NativeCandidateSupervision.FfmpegSha256,NativeCandidateSupervision.FfprobeSha256,
        [ReviewedPpsCandidateContract.Cpu,ReviewedPpsCandidateContract.Gpu],
        [new("source",NativeCandidateSupervision.SourceRole),new("stage",NativeCandidateSupervision.StageRole),
         new("stage2",NativeCandidateSupervision.StageRole)]);
    static Approved Create(long asset=11,long copy=22,string? identity=null,string? job=null,
        string? approvalId=null,NativeCandidateCapability? capability=null,NativeCandidateGrant? grant=null,
        string target="stage")
    {
        var cap=capability??Capability();
        var source=new WorkerSource("source","invented/movie.mkv",new(123456,1,identity??Id()),H('1'));
        var review=new AvcUnspecifiedSourceReview(source,asset,copy,["eng"],[new(1,"eng","main")],true);
        var command=new ReviewedPpsCandidateCommand(new(review,ReviewedPpsCandidateContract.SourceAlgorithm),
            H('2'),job??Id(),target,ReviewedPpsCandidateContract.Gpu,true);
        var g=grant??new NativeCandidateGrant(1,Id(),cap.WorkerId,NativeCandidateSupervision.Digest(cap),
            "source",target,Now.AddHours(-2),Now.AddHours(2));
        var approval=new NativeCandidateApproval(1,approvalId??Id(),g.GrantId,NativeCandidateSupervision.Digest(command),
            command.SourceProofSha256,NativeCandidateSupervision.HdrAbsent,NativeCandidateSupervision.NativeEvidence,
            Now.AddHours(-1),Now.AddHours(1),NativeCandidateSupervision.Digest(g));
        return new(command,cap,g,approval);
    }
    static Approved WithGrant(Approved f,NativeCandidateGrant grant) => f with
    {
        Grant=grant,Approval=f.Approval with {GrantId=grant.GrantId,GrantSha256=NativeCandidateSupervision.Digest(grant)}
    };
    static Approved WithCommand(Approved f,ReviewedPpsCandidateCommand command) => f with
    {
        Command=command,Approval=f.Approval with
        {CommandSha256=NativeCandidateSupervision.Digest(command),SourceProofSha256=command.SourceProofSha256}
    };
    sealed class TempDb : IDisposable
    {
        readonly string home=Path.Combine(Path.GetTempPath(),"native-candidate-queue-"+Guid.NewGuid().ToString("N"));
        public TempDb() => Directory.CreateDirectory(home);
        public string Pathname => Path.Combine(home,"queue.sqlite");
        string? instanceId;
        public NativeCandidateQueueStore Create()
        {
            var created=NativeCandidateQueueStore.Create(Pathname);
            instanceId=created.InstanceId;
            return created;
        }
        public NativeCandidateQueueStore Open() => NativeCandidateQueueStore.Open(Pathname,instanceId??Id());
        public void Dispose()
        {
            // Every connection in this fixture is nonpooled. Global clearing
            // can dispose a different parallel catalog test's active handle.
            Directory.Delete(home,true);
        }
    }

    static NativeCandidateQueueSnapshot Admit(NativeCandidateQueueStore store,Approved f,DateTimeOffset? now=null) =>
        store.Admit(f.Command,f.Capability,f.Grant,f.Approval,now??Now);
    static void Refuses(Action action)
    {
        var error=Record.Exception(action);
        Assert.NotNull(error);
        Assert.True(error is IOException or InvalidDataException or ArgumentException or SqliteException,
            "Unexpected refusal: "+error);
    }
    static NativeCandidateClaimReceipt Claim(NativeCandidateQueueStore store,Approved f,long revision=0,
        string? worker=null,DateTimeOffset? now=null) =>
        store.Claim(f.Command.JobId,revision,worker??f.Capability.WorkerId,now??Now);
    static void AssertQueued(NativeCandidateQueueStore store,Approved approved,long revision=0)
    {
        var snap=store.Get(approved.Command.JobId);
        Assert.Equal("queued",snap.State.Status);
        Assert.Equal(revision,snap.State.Revision);
        Assert.Equal(NativeCandidateSupervision.Digest(approved.Command),snap.State.CommandSha256);
        Assert.Null(snap.Claim);
    }

    [Fact]
    public void ExactDurableAdmissionRefusesReplayAndEveryIndependentReservationCollision()
    {
        using var db=new TempDb();var store=db.Create();var f=Create(identity:"invented-volume:001");
        var initial=Admit(store,f);
        Assert.Equal("queued",initial.State.Status);
        Assert.Equal(0,initial.State.Revision);Assert.Null(initial.Claim);
        Assert.Equal(NativeCandidateSupervision.Digest(f.Approval),initial.State.ApprovalSha256);
        Assert.Equal(NativeCandidateSupervision.Digest(f.Grant),initial.State.GrantSha256);
        store=db.Open();AssertQueued(store,f);
        Refuses(()=>Admit(store,f));
        foreach(var conflict in new[]{
            Create(33,44,job:f.Command.JobId,target:"stage2"),
            Create(33,44,approvalId:f.Approval.ApprovalId,target:"stage2"),
            Create(11,44,target:"stage2"),
            Create(33,22,target:"stage2"),
            Create(33,44,identity:"invented-volume:001",target:"stage2")
        })
        {
            Refuses(()=>Admit(store,conflict));
            AssertQueued(db.Open(),f);
        }
        // Refused transactions cannot leave partial reservation keys.
        var unrelated=Create(33,44,target:"stage2");
        Assert.Equal("queued",Admit(store,unrelated).State.Status);
    }

    [Fact]
    public void SameImmutableGrantMayAdmitDistinctJobsButCannotBeReplaced()
    {
        using var db=new TempDb();var store=db.Create();var f=Create();
        Admit(store,f);
        var other=Create(33,44,capability:f.Capability,grant:f.Grant);
        Assert.Equal("queued",Admit(store,other).State.Status);
        var replaced=Create(55,66,capability:f.Capability,grant:f.Grant with {ExpiresUtc=Now.AddHours(3)});
        Refuses(()=>Admit(store,replaced));
        var renewed=Create(55,66,capability:f.Capability,grant:f.Grant);
        Assert.Equal("queued",Admit(store,renewed).State.Status);
        AssertQueued(db.Open(),f);AssertQueued(db.Open(),other);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentClaimsUseAtomicOneSlotAcrossIndependentConnections(bool sameJob)
    {
        using var db=new TempDb();var a=db.Create();var f=Create();Admit(a,f);
        var other=sameJob?f:Create(33,44,target:"stage2");
        if(!sameJob) Admit(a,other);
        var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<(NativeCandidateClaimReceipt? Receipt,Exception? Error)> Attempt(Approved x)
        {
            await gate.Task;
            try{return (Claim(db.Open(),x),null);}
            catch(Exception ex){return (null,ex);}
        }
        var first=Task.Run(()=>Attempt(f));var second=Task.Run(()=>Attempt(other));gate.SetResult();
        var outcomes=await Task.WhenAll(first,second);
        var won=Assert.Single(outcomes,x=>x.Receipt is not null).Receipt!;
        var lost=Assert.Single(outcomes,x=>x.Error is not null).Error!;
        Assert.True(lost is IOException or InvalidDataException or ArgumentException or SqliteException,lost.ToString());
        var reopened=db.Open();var live=reopened.Get(won.JobId);
        Assert.Equal("running",live.State.Status);Assert.Equal(1,live.State.Revision);
        Assert.Equal(won.ClaimId,live.Claim!.ClaimId);
        Assert.Equal(won.WorkerId,live.State.WorkerId);
        if(!sameJob)
        {
            var pending=won.JobId==f.Command.JobId?other:f;
            AssertQueued(reopened,pending);Refuses(()=>Claim(reopened,pending));
        }
        Refuses(()=>reopened.Claim(won.JobId,1,won.WorkerId,Now));
    }

    [Fact]
    public void PersistedRevisionAndAuthenticatedWorkerGovernClaimsAndControl()
    {
        using var db=new TempDb();var store=db.Create();var f=Create();Admit(store,f);
        Refuses(()=>Claim(store,f,worker:Id()));
        Refuses(()=>Claim(store,f,revision:1));
        var paused=store.Control(f.Command.JobId,0,"pause",Now);
        Assert.Equal("paused",paused.State.Status);Assert.Equal(1,paused.State.Revision);
        store=db.Open();Refuses(()=>Claim(store,f,revision:1));
        Refuses(()=>store.Control(f.Command.JobId,0,"resume",Now));
        var resumed=store.Control(f.Command.JobId,1,"resume",Now);
        Assert.Equal("queued",resumed.State.Status);Assert.Equal(2,resumed.State.Revision);
        var claim=Claim(store,f,revision:2);
        Assert.Equal(f.Command.JobId,claim.JobId);
        Assert.Equal(f.Capability.WorkerId,claim.WorkerId);
        Assert.Equal(NativeCandidateSupervision.Digest(f.Command),claim.CommandSha256);
        Assert.Equal(ExecutionContract.Serialize(f.Command),ExecutionContract.Serialize(claim.Command));
        Assert.Equal(3,claim.Revision);
        store=db.Open();
        Refuses(()=>store.Control(f.Command.JobId,3,"pause",Now));
        Refuses(()=>store.Control(f.Command.JobId,3,"resume",Now));
        Refuses(()=>store.Control(f.Command.JobId,3,"retry",Now));
        Refuses(()=>store.ReportReview(f.Command.JobId,Id(),claim.WorkerId,"retained-partial",Now));
        Refuses(()=>store.ReportReview(f.Command.JobId,claim.ClaimId,Id(),"retained-partial",Now));
        Assert.Equal("running",store.Get(f.Command.JobId).State.Status);
        var stopped=store.Control(f.Command.JobId,3,"cancel",Now);
        Assert.Equal("cancel-requested",stopped.State.Status);Assert.Equal(4,stopped.State.Revision);
        Refuses(()=>store.Control(f.Command.JobId,3,"mark-uncertain",Now));
        var uncertain=store.Control(f.Command.JobId,4,"mark-uncertain",Now);
        Assert.Equal("review-required",uncertain.State.Status);Assert.Equal(5,uncertain.State.Revision);
        store=db.Open();
        foreach(var action in new[]{"pause","resume","retry","cancel","mark-uncertain"})
            Refuses(()=>store.Control(f.Command.JobId,5,action,Now));
        Refuses(()=>Claim(store,f,revision:5));
        var next=Create(33,44,target:"stage2");Admit(store,next);
        Refuses(()=>Claim(store,next));
        Refuses(()=>Admit(store,Create(11,55,target:"stage2")));
    }

    [Fact]
    public void CancelledPendingJobsRemainReservedAndCannotBeRequeued()
    {
        using var db=new TempDb();var store=db.Create();var f=Create();Admit(store,f);
        var paused=store.Control(f.Command.JobId,0,"pause",Now);
        var cancelled=store.Control(f.Command.JobId,paused.State.Revision,"cancel",Now);
        Assert.Equal("cancelled",cancelled.State.Status);Assert.Null(cancelled.Claim);
        store=db.Open();
        Refuses(()=>Claim(store,f,revision:cancelled.State.Revision));
        foreach(var action in new[]{"resume","retry","pause","cancel"})
            Refuses(()=>store.Control(f.Command.JobId,cancelled.State.Revision,action,Now));
        Refuses(()=>Admit(store,Create(asset:11,copy:44,target:"stage2")));
        Refuses(()=>Admit(store,Create(asset:33,copy:22,target:"stage2")));
        Refuses(()=>Admit(store,Create(asset:33,copy:44,identity:f.Command.SourceReview.Review.Source.Observation.Identity,target:"stage2")));
        Refuses(()=>Admit(store,f));
        var unrelated=Create(33,44,target:"stage2");Admit(store,unrelated);Claim(store,unrelated);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RevocationIsDurableAndCannotBeEvadedBySupplyingOldTrustRecords(bool grant)
    {
        using var db=new TempDb();var store=db.Create();var f=Create();Admit(store,f);
        if(grant)store.RevokeGrant(f.Grant.GrantId,Now);else store.RevokeApproval(f.Approval.ApprovalId,Now);
        store=db.Open();var snap=store.Get(f.Command.JobId);
        Assert.Equal("cancelled",snap.State.Status);Assert.Equal("authority-revoked",snap.ReviewReason);
        Refuses(()=>Claim(store,f,revision:snap.State.Revision));
        Refuses(()=>Admit(store,f));
        var replacement=grant?Create(33,44,capability:f.Capability,grant:f.Grant):
            Create(33,44,approvalId:f.Approval.ApprovalId);
        Refuses(()=>Admit(store,replacement));
        Refuses(()=>Admit(store,Create(11,44,target:"stage2")));
    }

    [Fact]
    public void ExpiredApprovalCannotClaimOrBeResurrectedAndDoesNotReleaseReservation()
    {
        using var db=new TempDb();var store=db.Create();var f=Create();Admit(store,f);
        var expiry=f.Approval.ExpiresUtc;
        Refuses(()=>Claim(store,f,now:expiry));
        store.Sweep(expiry,TimeSpan.FromMinutes(5));
        store=db.Open();var snap=store.Get(f.Command.JobId);
        Assert.Equal("cancelled",snap.State.Status);Assert.Equal("authority-expired-or-revoked",snap.ReviewReason);
        Refuses(()=>Claim(store,f,revision:snap.State.Revision,now:expiry));
        var newGrant=Create(11,44,target:"stage2");
        var fresh=WithGrant(newGrant,newGrant.Grant with {IssuedUtc=expiry.AddMinutes(-10),ExpiresUtc=expiry.AddHours(2)});
        fresh=fresh with {Approval=fresh.Approval with {IssuedUtc=expiry.AddMinutes(-5),ExpiresUtc=expiry.AddHours(1)}};
        NativeCandidateSupervision.ValidateApproval(fresh.Command,fresh.Capability,fresh.Grant,fresh.Approval,expiry);
        Refuses(()=>Admit(store,fresh,expiry));
        var replaced=f with {Approval=f.Approval with {ExpiresUtc=expiry.AddMinutes(30)}};
        Refuses(()=>Admit(store,replaced,expiry));
    }

    [Fact]
    public void DisconnectedClaimSweepsIntoPermanentReviewAndBlocksTheGlobalSlot()
    {
        using var db=new TempDb();var store=db.Create();var f=Create();Admit(store,f);var claim=Claim(store,f);
        var pending=Create(33,44,target:"stage2");Admit(store,pending);
        Assert.Equal(0,store.Sweep(Now.AddMinutes(1),TimeSpan.FromMinutes(5)));
        Assert.Equal("running",store.Get(f.Command.JobId).State.Status);
        Assert.Equal(1,store.Sweep(Now.AddMinutes(6),TimeSpan.FromMinutes(5)));
        store=db.Open();var uncertain=store.Get(f.Command.JobId);
        Assert.Equal("review-required",uncertain.State.Status);
        Assert.Equal("worker-stale",uncertain.ReviewReason);
        Assert.Equal(claim.ClaimId,uncertain.Claim!.ClaimId);
        Assert.Equal(0,store.Sweep(Now.AddMinutes(7),TimeSpan.FromMinutes(5)));
        Refuses(()=>Claim(store,pending,now:Now.AddMinutes(7)));
        Refuses(()=>store.Control(f.Command.JobId,uncertain.State.Revision,"retry",Now.AddMinutes(7)));
        Refuses(()=>Admit(store,Create(11,55,target:"stage2")));
    }

    [Fact]
    public void MissingSlotRowDoesNotAuthorizeAnotherClaimOverUncertainHistory()
    {
        using var db=new TempDb();var store=db.Create();var f=Create();Admit(store,f);Claim(store,f);
        var pending=Create(33,44,target:"stage2");Admit(store,pending);
        store.Sweep(Now.AddMinutes(6),TimeSpan.FromMinutes(5));
        // Deliberately damage only this invented DB to prove the persisted
        // unresolved job is itself a second independent claim guard.
        using(var raw=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=db.Pathname,Pooling=false}.ToString()))
        {
            raw.Open();using var cmd=raw.CreateCommand();cmd.CommandText="DELETE FROM active_slot";cmd.ExecuteNonQuery();
        }
        store=db.Open();Refuses(()=>Claim(store,pending,now:Now.AddMinutes(7)));
        AssertQueued(store,pending);Assert.Equal("review-required",store.Get(f.Command.JobId).State.Status);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("orphan")]
    [InlineData("wrong-owner")]
    [InlineData("stage")]
    public void CorruptCancelledHistoryRefusesAllMutationsWithoutRepair(string corruption)
    {
        using var db=new TempDb();var store=db.Create();var f=Create();Admit(store,f);
        store.Control(f.Command.JobId,0,"cancel",Now);
        var other=Create(33,44);Admit(store,other);
        using(var raw=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=db.Pathname,Pooling=false,ForeignKeys=false}.ToString()))
        {
            raw.Open();using var cmd=raw.CreateCommand();
            cmd.CommandText=corruption switch
            {
                "missing"=>"DELETE FROM source_reservations WHERE key='asset:11'",
                "extra"=>"INSERT INTO source_reservations(key,job_id) VALUES('extra',$other)",
                "orphan"=>"INSERT INTO source_reservations(key,job_id) VALUES('orphan','missing-job')",
                "wrong-owner"=>"UPDATE source_reservations SET job_id=$other WHERE key='asset:11'",
                _=>"UPDATE jobs SET stage_key='unrecognized-stage' WHERE id=$job"
            };
            cmd.Parameters.AddWithValue("$other",other.Command.JobId);
            cmd.Parameters.AddWithValue("$job",f.Command.JobId);
            Assert.Equal(1,cmd.ExecuteNonQuery());
        }
        var bytes=File.ReadAllBytes(db.Pathname);
        var sameSource=Create(11,22,identity:f.Command.SourceReview.Review.Source.Observation.Identity);
        Refuses(()=>Admit(db.Open(),sameSource));
        Refuses(()=>Claim(db.Open(),other));
        Refuses(()=>store.Control(other.Command.JobId,0,"pause",Now));
        Refuses(()=>store.RevokeGrant(other.Grant.GrantId,Now));
        Refuses(()=>store.Sweep(Now,TimeSpan.FromMinutes(5)));
        Assert.Equal(bytes,File.ReadAllBytes(db.Pathname));
    }

    [Theory]
    [InlineData("DROP TABLE source_reservations")]
    [InlineData("DROP TABLE source_reservations; CREATE TABLE source_reservations(key TEXT NOT NULL,job_id TEXT NOT NULL REFERENCES jobs(id))")]
    [InlineData("CREATE INDEX extra_index ON jobs(stage_key)")]
    public void SameMarkerAlteredSchemaCannotBeOpenedOrUsed(string sql)
    {
        using var db=new TempDb();var store=db.Create();
        using(var raw=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=db.Pathname,Pooling=false}.ToString()))
        {
            raw.Open();using var cmd=raw.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
        }
        var bytes=File.ReadAllBytes(db.Pathname);
        Refuses(()=>db.Open());
        Refuses(()=>Admit(store,Create()));
        Assert.Equal(bytes,File.ReadAllBytes(db.Pathname));
    }

    [Fact]
    public void ExistingStoreAndExplicitRestartIdentityRefuseReplacementWithValidDatabase()
    {
        using var db=new TempDb();using var replacement=new TempDb();
        var original=db.Create();var other=replacement.Create();
        var originalId=original.InstanceId;
        Assert.NotEqual(originalId,other.InstanceId);
        Assert.Equal(originalId,NativeCandidateQueueStore.Open(db.Pathname,originalId).InstanceId);
        // Both are invented files with exactly the same schema but distinct
        // durable instance identities; no existing connection is pooled/live.
        File.Copy(replacement.Pathname,db.Pathname,true);
        var bytes=File.ReadAllBytes(db.Pathname);
        Refuses(()=>Admit(original,Create()));
        Refuses(()=>NativeCandidateQueueStore.Open(db.Pathname,originalId));
        Assert.Equal(other.InstanceId,NativeCandidateQueueStore.Open(db.Pathname,other.InstanceId).InstanceId);
        Assert.Equal(bytes,File.ReadAllBytes(db.Pathname));
    }

    [Fact]
    public void OpenNeverCreatesOrAdoptsUnknownFilesAndCreateNeverOverwrites()
    {
        using var db=new TempDb();
        Refuses(()=>db.Open());Assert.False(File.Exists(db.Pathname));
        var unrelated=new SqliteConnectionStringBuilder{DataSource=db.Pathname,Pooling=false}.ToString();
        using(var raw=new SqliteConnection(unrelated))
        {
            raw.Open();using var cmd=raw.CreateCommand();
            cmd.CommandText="PRAGMA user_version=77; CREATE TABLE unrelated (id INTEGER PRIMARY KEY); INSERT INTO unrelated VALUES(7)";
            cmd.ExecuteNonQuery();
        }
        var bytes=File.ReadAllBytes(db.Pathname);
        Refuses(()=>db.Open());Refuses(()=>db.Create());
        Assert.Equal(bytes,File.ReadAllBytes(db.Pathname));
        File.Delete(db.Pathname);
        var store=db.Create();var f=Create();Admit(store,f);
        bytes=File.ReadAllBytes(db.Pathname);
        Refuses(()=>db.Create());Assert.Equal(bytes,File.ReadAllBytes(db.Pathname));
        AssertQueued(db.Open(),f);
    }

    [Fact]
    public async Task ConcurrentAdmissionKeepsUniqueSourceReservationsAndRollsBackFailedTransaction()
    {
        using var db=new TempDb();var store=db.Create();
        var f=Create(11,22);var other=Create(11,44,target:"stage2");
        var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<(Approved,Exception?)> Attempt(Approved value)
        {
            await gate.Task;
            try{Admit(db.Open(),value);return(value,null);}
            catch(Exception ex){return(value,ex);}
        }
        var first=Task.Run(()=>Attempt(f));var second=Task.Run(()=>Attempt(other));gate.SetResult();
        var outcomes=await Task.WhenAll(first,second);
        var winner=Assert.Single(outcomes,x=>x.Item2 is null).Item1;
        var loser=Assert.Single(outcomes,x=>x.Item2 is not null);
        Assert.True(loser.Item2 is IOException or InvalidDataException or ArgumentException or SqliteException,loser.Item2!.ToString());
        AssertQueued(db.Open(),winner);
        Refuses(()=>db.Open().Get(loser.Item1.Command.JobId));
        var fresh=Create(33,loser.Item1.Command.SourceReview.Review.SourceCopyId,
            identity:loser.Item1.Command.SourceReview.Review.Source.Observation.Identity,
            job:loser.Item1.Command.JobId,approvalId:loser.Item1.Approval.ApprovalId,target:"stage2");
        Assert.Equal("queued",Admit(store,fresh).State.Status);
        // Read only this invented database to inspect exact durable stage keys,
        // independently of the public snapshot.
        using var raw=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=db.Pathname,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
        raw.Open();using var query=raw.CreateCommand();query.CommandText="SELECT id,stage_key FROM jobs ORDER BY id";
        using var rows=query.ExecuteReader();var actual=new Dictionary<string,string>();
        while(rows.Read())actual.Add(rows.GetString(0),rows.GetString(1));
        Assert.Equal(2,actual.Count);
        foreach(var item in new[]{winner,fresh})
            Assert.Equal(item.Command.TargetRootId.ToUpperInvariant()+"/"+
                ReviewedPpsCandidateContract.Destination(item.Command).ToUpperInvariant(),actual[item.Command.JobId]);
    }

    [Fact]
    public void ActualPersistedProgressSurvivesFormerTransportHistoryLimitAndCanStillCancel()
    {
        using var db=new TempDb();var store=db.Create();var f=Create();Admit(store,f);var claim=Claim(store,f);
        const int count=1030;
        var history=new NativeCandidateProgressHistory(123456);
        var first=new NativeCandidateProgress(1,"hashing-source",0,123456,0,11);
        history.ValidateNext(first);
        store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,first,Now.AddSeconds(1));history.Append(first);
        for(int i=2;i<=count;i++)
        {
            var p=new NativeCandidateProgress(i,"encoding",i,123456,4,11,i,2000,10,(2000-i)/10d);
            history.ValidateNext(p);
            var accepted=store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,p,Now.AddSeconds(i*2));
            Assert.Equal(p,accepted.Progress);
            history.Append(p);
        }
        Assert.Equal(count,history.Count);
        Assert.Equal(NativeCandidateProgressHistory.RetentionCapacity,history.Snapshot().Length);
        store=db.Open();var latest=store.Get(claim.JobId);
        Assert.Equal(history.Last,latest.Progress);
        Assert.Equal(count+1,latest.State.Revision);
        Assert.Null(latest.CompletedCandidate);
        var when=Now.AddSeconds(count*2+1);
        var stop=store.Control(claim.JobId,latest.State.Revision,"cancel",when);
        Assert.Equal("cancel-requested",stop.State.Status);
        Assert.Equal(history.Last,stop.Progress);
        var review=store.ReportReview(claim.JobId,claim.ClaimId,claim.WorkerId,"cancelled-unconfirmed",when);
        Assert.Equal("review-required",review.State.Status);
        Assert.Equal(history.Last,review.Progress);
        Assert.Equal(claim.ClaimId,review.Claim!.ClaimId);
        Assert.Null(review.CompletedCandidate);
        var other=Create(33,44,target:"stage2");Admit(store,other,when);
        Refuses(()=>Claim(store,other,now:when)); // unresolved first claim retains exact global slot
    }

    [Fact]
    public void ProgressMustBeAuthenticatedCorrelatedMonotonicAndNeverBecomesSuccess()
    {
        using var db=new TempDb();var store=db.Create();var f=Create();Admit(store,f);var claim=Claim(store,f);
        var start=new NativeCandidateProgress(1,"hashing-source",0,123456,0,11);
        var progress=new NativeCandidateProgress(2,"encoding",1000,123456,4,11,2,10,4,2);
        var when=Now.AddSeconds(2);
        Refuses(()=>store.ReportProgress(claim.JobId,Id(),claim.WorkerId,progress,when));
        Refuses(()=>store.ReportProgress(claim.JobId,claim.ClaimId,Id(),progress,when));
        Refuses(()=>store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,progress with {MaximumBytes=123457},when));
        Refuses(()=>store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,progress,when));
        Refuses(()=>store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,
            new NativeCandidateProgress(1,"reconciling",1000,123456,10,11),when));
        Assert.Null(store.Get(claim.JobId).Progress);
        var started=store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,start,Now.AddSeconds(1));
        Assert.Equal(2,started.State.Revision);
        var first=store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,progress,when);
        Assert.Equal("running",first.State.Status);Assert.Equal(3,first.State.Revision);
        Assert.Equal(progress,first.Progress);Assert.Equal(when,first.LastContactUtc);
        store=db.Open();Assert.Equal(progress,store.Get(claim.JobId).Progress);
        Refuses(()=>store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,progress,when.AddSeconds(1)));
        Refuses(()=>store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,progress with {Sequence=3},Now));
        Refuses(()=>store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,progress with
            {Sequence=3,FramesEncoded=1,EncodeEtaSeconds=2.25},when.AddSeconds(1)));
        Refuses(()=>store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,
            new NativeCandidateProgress(3,"reconciling",1000,123456,10,11),when.AddSeconds(1)));
        var ready=new NativeCandidateProgress(4,"candidate-ready",2000,123456,11,11);
        var next=store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,ready,when.AddSeconds(2));
        Assert.Equal("running",next.State.Status);Assert.Equal(4,next.State.Revision);
        Assert.Equal(ready,next.Progress);
        Refuses(()=>store.ReportReview(claim.JobId,claim.ClaimId,claim.WorkerId,"success",when.AddSeconds(3)));
        var cancelled=store.Control(claim.JobId,4,"cancel",when.AddSeconds(3));
        Assert.Equal("cancel-requested",cancelled.State.Status);Assert.Equal(ready,cancelled.Progress);
        var review=store.ReportReview(claim.JobId,claim.ClaimId,claim.WorkerId,"retained-partial",when.AddSeconds(3));
        Assert.Equal("review-required",review.State.Status);Assert.Equal("retained-partial",review.ReviewReason);
        Assert.Equal(ready,review.Progress);
        Refuses(()=>store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,ready with {Sequence=5},when.AddSeconds(4)));
        var other=Create(33,44,target:"stage2");Admit(store,other);Refuses(()=>Claim(store,other));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RunningAuthorityRevocationOrExpiryBecomesUncertainAndNeverFreesSlot(bool revoke)
    {
        using var db=new TempDb();var store=db.Create();var f=Create();Admit(store,f);var claim=Claim(store,f);
        var other=Create(33,44,target:"stage2");Admit(store,other);
        var when=revoke?Now.AddMinutes(1):f.Approval.ExpiresUtc;
        if(revoke)store.RevokeApproval(f.Approval.ApprovalId,when);
        else Assert.Equal(2,store.Sweep(when,TimeSpan.FromMinutes(5)));
        store=db.Open();
        var state=store.Get(claim.JobId);
        Assert.Equal("review-required",state.State.Status);
        Assert.Equal(revoke?"authority-revoked":"authority-expired-or-revoked",state.ReviewReason);
        Assert.Equal(claim.ClaimId,state.Claim!.ClaimId);
        var progress=new NativeCandidateProgress(1,"hashing-source",0,123456,0,11);
        Refuses(()=>store.ReportProgress(claim.JobId,claim.ClaimId,claim.WorkerId,progress,when));
        Refuses(()=>store.ReportReview(claim.JobId,claim.ClaimId,claim.WorkerId,"disconnected",when));
        var fresh=Create(55,66,target:"stage2");
        if(!revoke)
        {
            fresh=WithGrant(fresh,fresh.Grant with {IssuedUtc=when.AddMinutes(-10),ExpiresUtc=when.AddHours(2)});
            fresh=fresh with {Approval=fresh.Approval with {IssuedUtc=when.AddMinutes(-5),ExpiresUtc=when.AddHours(1)}};
        }
        Admit(store,fresh,when);
        Refuses(()=>Claim(store,fresh,now:when));
    }
    [Fact]
    public void CurrencyRefusalDoesNotConsumeClaimAndOldRevisionNeverRevalidates()
    {
        using var db=new TempDb();var store=db.Create();var f=Create();var snapshot=Admit(store,f);
        string job=f.Command.JobId;int called=0;
        NativeCandidateClaimReceipt Attempt(long revision,Action verify)=>ManagedCandidateAppSession.ClaimCurrent(store,job,revision,
            snapshot.State.CommandSha256,f.Capability.WorkerId,verify,()=>Now);
        Assert.Throws<InvalidOperationException>(()=>Attempt(1,()=>called++));Assert.Equal(0,called);
        Refuses(()=>Attempt(0,()=>{called++;throw new IOException("Invented stale catalog");}));
        Assert.Equal(1,called);AssertQueued(db.Open(),f);
        var claim=Attempt(0,()=>called++);Assert.Equal(2,called);Assert.Equal(job,claim.JobId);
        Assert.Equal("running",db.Open().Get(job).State.Status);
        Assert.Throws<InvalidOperationException>(()=>Attempt(0,()=>called++));Assert.Equal(2,called);
    }

}
