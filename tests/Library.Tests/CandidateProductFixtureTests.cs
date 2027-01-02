using Library.Api;
using Library.Execution;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Library.Tests;

public sealed class CandidateProductFixtureTests
{
    sealed class Scratch:IDisposable
    {
        public string Parent {get;}=Path.Combine(Path.GetTempPath(),"library-candidate-product-qualification-"+Guid.NewGuid().ToString("N"));
        public Scratch(){Directory.CreateDirectory(Parent);}
        public LibraryOptions Options()=>new(){CandidateQueueFixture=true,ExecutionBackend=ExecutionMode.Windows,
            DataPath=Path.Combine(Parent,"catalog")};
        public void Dispose(){SqliteConnection.ClearAllPools();Directory.Delete(Parent,true);}
    }
    static IConfiguration Configuration(string url,bool endpoints=false)
    {
        var items=new Dictionary<string,string?>{["urls"]=url};
        if(endpoints)items["Kestrel:Endpoints:Other:Url"]="http://0.0.0.0:5001";
        return new ConfigurationBuilder().AddInMemoryCollection(items).Build();
    }
    [Fact]
    public void DefaultDisabledDoesNotCreateStateOrRequireFixtureBind()
    {
        using var scratch=new Scratch();
        var options=scratch.Options();options.CandidateQueueFixture=false;
        Assert.Null(CandidateQueueFixture.ExplicitLoopbackPort(options,Configuration("http://0.0.0.0:5001")));
        Assert.Null(CandidateQueueFixture.CreateIfRequested(options,"Production"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Parent));
    }
    [Fact]
    public void HistoricalQueueReviewIdentifierRequiresBothInstalledAndCatalogBoundContext()
    {
        using var scratch=new Scratch();
        var store=NativeCandidateQueueStore.Create(Path.Combine(scratch.Parent,"review-queue.sqlite"));
        var exact=ManagedCandidateAppSession.QueueInstanceIdForView(store,true,true);
        Assert.Equal(store.InstanceId,exact);
        Assert.True(Guid.TryParseExact(exact,"N",out var value)&&value!=Guid.Empty&&exact==value.ToString("N"));
        foreach(var context in new[]{(false,false),(true,false),(false,true)})
        {
            var absent=ManagedCandidateAppSession.QueueInstanceIdForView(store,context.Item1,context.Item2);
            Assert.Null(absent);
            Assert.Equal("{\"queueInstanceId\":null}",ExecutionContract.Serialize(new{queueInstanceId=absent}));
        }
        Assert.Equal("{\"queueInstanceId\":\""+store.InstanceId+"\"}",
            ExecutionContract.Serialize(new{queueInstanceId=exact}));
    }
    [Theory]
    [InlineData("http://0.0.0.0:5080")]
    [InlineData("http://localhost:5080")]
    [InlineData("http://127.0.0.1:5080;http://0.0.0.0:5081")]
    [InlineData("https://127.0.0.1:5080")]
    public void ExplicitFixtureCannotBindNonExactLoopback(string url)
    {
        using var scratch=new Scratch();
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.ExplicitLoopbackPort(scratch.Options(),Configuration(url)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Parent));
    }
    [Fact]
    public void WrongEnvironmentLiveOptionsAndAlternateKestrelNeverCreateQueue()
    {
        using var scratch=new Scratch();
        var options=scratch.Options();
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"Production"));
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.ExplicitLoopbackPort(options,Configuration("http://127.0.0.1:5080",true)));
        options.ExecutionBackend=ExecutionMode.Linux;
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateQualification"));
        options=scratch.Options();options.FfmpegPath="/invented/not-qualified";
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateQualification"));
        options=scratch.Options();options.DataPath=Path.Combine(scratch.Parent,"wrong-catalog");
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateQualification"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Parent));
    }
    [Fact]
    public void StateReadRefusalClassificationNeverReturnsExceptionText()
    {
        Assert.Equal("terminal-witness-integrity-refused",CandidateQueueFixture.StateRefusalCategory(new InvalidDataException("sensitive path")));
        Assert.Equal("terminal-witness-io-refused",CandidateQueueFixture.StateRefusalCategory(new IOException("private filename")));
        Assert.Equal("terminal-operation-timeout",CandidateQueueFixture.StateRefusalCategory(new IOException("Terminal store operation wait exceeded its bounded deadline.")));
        Assert.Equal("terminal-state-database-refused",CandidateQueueFixture.StateRefusalCategory(new SqliteException("private database",5)));
        Assert.Equal("candidate-state-refused",CandidateQueueFixture.StateRefusalCategory(new InvalidOperationException("private data")));
    }

    [Fact]
    public void InventedFixtureUsesDurableAuditedQueueAndNeverReusesState()
    {
        using var scratch=new Scratch();
        var options=scratch.Options();
        Assert.Equal(5080,CandidateQueueFixture.ExplicitLoopbackPort(options,Configuration("http://127.0.0.1:5080")));
        Assert.NotNull(CandidateQueueFixture.CreateIfRequested(options,"CandidateQualification"));
        var path=Path.Combine(scratch.Parent,"candidate-queue.sqlite");
        Assert.True(File.Exists(path));
        Assert.False(Directory.Exists(options.DataPath));
        string instance;
        var cs=new SqliteConnectionStringBuilder {DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false};
        using(var conn=new SqliteConnection(cs.ConnectionString))
        {conn.Open();using var cmd=conn.CreateCommand();cmd.CommandText="SELECT instance_id FROM queue_identity";instance=(string)cmd.ExecuteScalar()!;}
        var store=NativeCandidateQueueStore.Open(path,instance);
        var first=store.ListReviews();
        Assert.Equal(3,first.Length);
        Assert.All(first,row=>{
            Assert.Equal(ReviewedPpsCandidateContract.Digest(row.Command),row.Snapshot.State.CommandSha256);
            Assert.Null(row.Snapshot.CompletedCandidate);
        });
        var gpu=Assert.Single(first,x=>x.Command.Profile==ReviewedPpsCandidateContract.Gpu);
        Assert.Equal("queued",gpu.Snapshot.State.Status);
        store.Control(gpu.Command.JobId,gpu.Snapshot.State.Revision,"pause",DateTimeOffset.UtcNow);
        var reopened=NativeCandidateQueueStore.Open(path,instance).ListReviews();
        var paused=Assert.Single(reopened,x=>x.Command.JobId==gpu.Command.JobId);
        Assert.Equal("paused",paused.Snapshot.State.Status);
        Assert.Equal(1,paused.Snapshot.State.Revision);
        Assert.Equal(ExecutionContract.Serialize(gpu.Command),ExecutionContract.Serialize(paused.Command));
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateQualification"));
        Assert.Equal("paused",NativeCandidateQueueStore.Open(path,instance).Get(gpu.Command.JobId).State.Status);
    }
    [Fact]
    public void FullTitleScopeRequiresSeparateExplicitGateEnvironmentAndExactPlanWithoutCreatingState()
    {
        using var scratch=new Scratch();var options=scratch.Options();
        options.CandidateQueueFixture=false;options.CandidateFullTitleScope=true;
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"Production"));
        options.CandidateFullTitleScope=false;
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateFullTitle"));
        options.CandidateQueueFixture=true;
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateFullTitle"));
        options.CandidateFullTitleScope=true;
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateQualification"));
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"Production"));
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.ExplicitLoopbackPort(options,Configuration("http://0.0.0.0:5080")));
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateFullTitle"));
        options.CandidateManagedPlanSha256=new string('a',64);
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateFullTitle"));
        options.CandidateManagedPlanSha256=null;
        options.CandidateManagedPlanPath=Path.Combine(scratch.Parent,"managed-candidate-plan.json");
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateFullTitle"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Parent));
    }
    [Fact]
    public void RecoveryScopeCannotReuseNormalEnvironmentOrState()
    {
        using var scratch=new Scratch();var options=scratch.Options();
        options.CandidateQueueFixture=false;options.CandidateRecoveryScope=true;
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"Production"));
        options.CandidateRecoveryScope=false;
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateRecovery"));
        options.CandidateQueueFixture=true;
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateRecovery"));
        options.CandidateRecoveryScope=true;
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"Production"));
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateQualification"));
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateFullTitle"));
        options.CandidateFullTitleScope=true;
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateRecovery"));
        options.CandidateFullTitleScope=false;
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateRecovery"));
        options.CandidateManagedPlanPath=Path.Combine(scratch.Parent,"managed-recovery-plan.json");
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateRecovery"));
        options.CandidateManagedPlanSha256=new string('a',64);
        options.Roots.Add(new("live","Live media","/media",@"C:\media","source"));
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.CreateIfRequested(options,"CandidateRecovery"));
        Assert.Throws<InvalidOperationException>(()=>CandidateQueueFixture.ExplicitLoopbackPort(options,Configuration("http://0.0.0.0:5080")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Parent));
    }

    [Fact]
    public void ExpiredFullTitleActiveFailureUsesConservativeSweepAndRetainsActiveSlot()
    {
        using var scratch=new Scratch();var options=scratch.Options();
        Assert.NotNull(CandidateQueueFixture.CreateIfRequested(options,"CandidateQualification"));
        var path=Path.Combine(scratch.Parent,"candidate-queue.sqlite");
        var cs=new SqliteConnectionStringBuilder {DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false};
        string instance;
        using(var conn=new SqliteConnection(cs.ConnectionString))
        {conn.Open();using var cmd=conn.CreateCommand();cmd.CommandText="SELECT instance_id FROM queue_identity";instance=(string)cmd.ExecuteScalar()!;}
        var store=NativeCandidateQueueStore.Open(path,instance);
        var active=Assert.Single(store.ListReviews(),row=>row.Snapshot.State.Status=="running");
        var claim=Assert.IsType<NativeCandidateClaimReceipt>(active.Snapshot.Claim);
        // The invented fixture exercises only the existing durable failure
        // disposition with a virtual clock; no actual full-title work occurs.
        ManagedCandidateAppSession.RetainFailedActiveClaim(store,claim,true,claim.ExpiresUtc);
        var after=NativeCandidateQueueStore.Open(path,instance).Get(claim.JobId);
        Assert.Equal("review-required",after.State.Status);Assert.Equal("authority-expired-or-revoked",after.ReviewReason);
        Assert.Equal(claim.ClaimId,after.Claim!.ClaimId);Assert.Null(after.CompletedCandidate);Assert.Null(after.QuarantinedResult);
        using var verify=new SqliteConnection(cs.ConnectionString);verify.Open();using var query=verify.CreateCommand();
        query.CommandText="SELECT job_id FROM active_slot WHERE slot=1";
        Assert.Equal(claim.JobId,query.ExecuteScalar());
    }
}
