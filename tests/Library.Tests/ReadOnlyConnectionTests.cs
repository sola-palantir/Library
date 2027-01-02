using System.Text.Json;
using Library.Api;
using Library.Execution;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
namespace Library.Tests;

public class ReadOnlyConnectionTests
{
    sealed class Database : IDbContextFactory<Catalog>, IDisposable
    {
        readonly SqliteConnection connection = new("Data Source=:memory:");
        readonly SaveChangesInterceptor? interceptor;
        public Database(SaveChangesInterceptor? interceptor=null) { this.interceptor=interceptor;connection.Open(); using var db = CreateDbContext(); db.Database.EnsureCreated(); }
        public Catalog CreateDbContext()
        {
            var options=new DbContextOptionsBuilder<Catalog>().UseSqlite(connection);
            if(interceptor is not null)options.AddInterceptors(interceptor);
            return new(options.Options);
        }
        public Task<Catalog> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(CreateDbContext());
        public void Dispose() => connection.Dispose();
    }
    static ReviewConnectionProfile Profile() => new(Guid.NewGuid().ToString("N"), @"C:\synthetic\samples", "http://127.0.0.1:5095", DerivedMedia.Digest(new string('a',64)), DateTimeOffset.UtcNow.AddSeconds(-1), DateTimeOffset.UtcNow.AddDays(6));
    [Fact] public async Task MissingExpiredAndRevokedAuthorizationCannotBeCreatedOrRenewedByConnect()
    {
        using var db = new Database(); var profile = Profile();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ReadOnlyConnection(new(),db).Connect(profile.Folder,default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ReadOnlyConnection(new() { ReadOnlyConnection = profile with { ExpiresUtc=DateTimeOffset.UtcNow.AddSeconds(-1) } },db).Connect(profile.Folder,default));
        var options = new LibraryOptions { ReadOnlyConnection=profile }; var connection = new ReadOnlyConnection(options,db); await connection.Initialize(default);
        await connection.Disconnect(true,default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.Connect(profile.Folder,default));
        var restarted = new ReadOnlyConnection(options,db); await restarted.Initialize(default);
        Assert.True(restarted.Revoked); Assert.False(restarted.Authorize(profile.ApiOrigin,"Bearer "+new string('a',64)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.Connect(profile.Folder,default));
    }
    [Fact] public async Task DisconnectCancelsWorkRejectsLateReceiptAndReconnectUsesFreshIdentity()
    {
        using var db = new Database(); var profile = Profile(); var options = new LibraryOptions { ReadOnlyConnection=profile };
        var connection = new ReadOnlyConnection(options,db); using var review = new ReadOnlyReview(options,db,connection);
        await connection.Initialize(default); await connection.Connect(profile.Folder,default);
        var first = connection.Lease!; Assert.True(first.ExpiresUtc-first.IssuedUtc<=TimeSpan.FromHours(1));
        await review.Poll(default,first.SessionId); await review.Queue(profile.Folder,default); var command=(await review.Poll(default,first.SessionId))!;
        await connection.Disconnect(false,default); await review.CancelConnection(default);
        Assert.Null(connection.Lease); Assert.False(review.Connected);
        await connection.Connect(profile.Folder,default); Assert.NotEqual(first.SessionId,connection.Lease!.SessionId); Assert.False(review.Connected);
        await Assert.ThrowsAsync<IOException>(()=>review.Poll(default,first.SessionId));
        var result=new ReviewScanResult(command.Id,command.SessionId,command.RootId,[],"ffprobe version synthetic");
        await Assert.ThrowsAsync<IOException>(()=>review.Accept(result,default));
        using var check=db.CreateDbContext(); Assert.Equal("cancelled",check.Jobs.Single().Status); Assert.Empty(check.Copies);
        Assert.Equal(profile.ExpiresUtc,connection.Profile!.ExpiresUtc);
    }
    [Fact] public async Task RestartDisconnectsButPreservesCompletedReviewsAndProfileExpiry()
    {
        using var db = new Database(); var profile=Profile(); var options=new LibraryOptions { ReadOnlyConnection=profile }; var connection=new ReadOnlyConnection(options,db);
        await connection.Initialize(default); await connection.Connect(profile.Folder,default);
        using var review=new ReadOnlyReview(options,db,connection); await review.Poll(default); await review.Queue(profile.Folder,default); var command=(await review.Poll(default))!;
        await review.Accept(new(command.Id,command.SessionId,command.RootId,[new("invented.mkv",new(123,456,"synthetic-id"),JsonSerializer.SerializeToElement(new { streams=new[] { new { index=0,codec_type="video",codec_name="ffv1" } } }))],"ffprobe version synthetic"),default);
        var restarted=new ReadOnlyConnection(options,db); await restarted.Initialize(default); Assert.Null(restarted.Lease); Assert.False(restarted.Revoked);
        await restarted.Connect(profile.Folder,default); Assert.Equal(profile.ExpiresUtc,restarted.Profile!.ExpiresUtc);
        using var check=db.CreateDbContext(); Assert.Single(check.Integrations); Assert.DoesNotContain(new string('a',64),check.Integrations.Single().Payload);
        using var saved=new ReadOnlyReview(options,db,restarted); await saved.Inspect(check.Copies.Single().Id,default);
    }
    [Fact] public async Task ActiveAuthorizationExpiryStopsLeaseAndRefusesReconnectWithoutRenewal()
    {
        using var db=new Database(); var profile=Profile() with { ExpiresUtc=DateTimeOffset.UtcNow.AddSeconds(1) }; var connection=new ReadOnlyConnection(new() { ReadOnlyConnection=profile },db);
        await connection.Initialize(default); await connection.Connect(profile.Folder,default); Assert.NotNull(connection.Lease);
        await Task.Delay(TimeSpan.FromSeconds(1.1));
        Assert.Null(connection.Lease); Assert.False(connection.Authorize(profile.ApiOrigin,"Bearer "+new string('a',64)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>connection.Connect(profile.Folder,default));
        Assert.Equal("authorization-expired",JsonSerializer.SerializeToElement(connection.Status(false)).GetProperty("state").GetString());
    }
    [Fact] public async Task ScopeCredentialsAndSessionDurationAreBoundedAndHiddenFromStatus()
    {
        using var db = new Database(); var profile=Profile() with { ExpiresUtc=DateTimeOffset.UtcNow.AddMinutes(3) }; var connection=new ReadOnlyConnection(new() { ReadOnlyConnection=profile },db);
        profile.Validate(); await connection.Initialize(default);
        Assert.Throws<ArgumentException>(()=>(profile with { ExpiresUtc=profile.IssuedUtc.AddDays(8) }).Validate());
        Assert.Throws<ArgumentException>(()=>(profile with { Folder=@"C:\synthetic\..\private" }).Validate());
        Assert.Throws<ArgumentException>(()=>(profile with { ApiOrigin="http://0.0.0.0:5095" }).Validate());
        await Assert.ThrowsAsync<ArgumentException>(()=>connection.Connect(@"C:\other",default));
        await connection.Connect(profile.Folder,default); Assert.Equal(profile.ExpiresUtc,connection.Lease!.ExpiresUtc);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>connection.Connect(profile.Folder,default));
        Assert.True(connection.Authorize(profile.ApiOrigin,"Bearer "+new string('a',64)));
        Assert.False(connection.Authorize(profile.ApiOrigin,"Bearer "+new string('b',64)));
        Assert.False(connection.Authorize("http://evil.example","Bearer "+new string('a',64)));
        Assert.DoesNotContain(profile.TokenSha256,JsonSerializer.Serialize(connection.Status(false)));
    }

    // No real sleeping or dependence on the host UTC clock. The fake
    // supplies elapsed monotonic and wall time independently.
    sealed class ManualClock : TimeProvider
    {
        DateTimeOffset utc=new(2027,1,1,12,0,0,TimeSpan.Zero);
        long timestamp;
        public override DateTimeOffset GetUtcNow()=>utc;
        public override long GetTimestamp()=>timestamp;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public void Move(TimeSpan elapsed,TimeSpan wall){timestamp+=elapsed.Ticks;utc+=wall;}
        public void Advance(TimeSpan interval)=>Move(interval,interval);
        public void Jump(TimeSpan interval)=>Move(TimeSpan.Zero,interval);
    }
    sealed class BeforeSave : SaveChangesInterceptor
    {
        internal Action? Once;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result,CancellationToken cancellationToken=default)
        {
            var action=Once;Once=null;action?.Invoke();return base.SavingChangesAsync(eventData,result,cancellationToken);
        }
    }
    static ReviewConnectionProfile TimedProfile(ManualClock clock,TimeSpan? remaining=null,TimeSpan? issueOffset=null)=>
        new(Guid.NewGuid().ToString("N"),@"C:\synthetic\samples","http://127.0.0.1:5095",DerivedMedia.Digest(new string('a',64)),
            clock.GetUtcNow()+(issueOffset??TimeSpan.FromMinutes(-1)),clock.GetUtcNow()+(remaining??TimeSpan.FromDays(1)));
    static JsonElement Status(ReadOnlyConnection connection)=>JsonSerializer.SerializeToElement(connection.Status(false));
    static string Durable(Database db)
    {using var current=db.CreateDbContext();return current.Integrations.Single(x=>x.Id=="read-only-worker-connection").Payload;}

    [Theory]
    [InlineData(-1500)]
    [InlineData(1500)]
    public async Task SubstantialUtcDiscontinuityInvalidatesExactLeasePermanentlyUntilExplicitFreshConnect(int deviation)
    {
        using var db=new Database();var clock=new ManualClock();var profile=TimedProfile(clock);
        var connection=new ReadOnlyConnection(new(){ReadOnlyConnection=profile},db,null,clock);
        await connection.Initialize(default);await connection.Connect(profile.Folder,default);
        var first=connection.Lease!;string persisted=Durable(db);
        Assert.NotNull(connection.Grant);
        clock.Move(TimeSpan.FromSeconds(10),TimeSpan.FromSeconds(10)+TimeSpan.FromMilliseconds(deviation));
        Assert.Null(connection.Grant);Assert.Null(connection.Lease);
        var status=Status(connection);Assert.Equal("session-expired",status.GetProperty("state").GetString());Assert.True(status.GetProperty("canConnect").GetBoolean());
        Assert.Equal(persisted,Durable(db)); // observed invalidation never writes or extends historical lease
        clock.Jump(TimeSpan.FromMilliseconds(-deviation)); // wall time recovers
        Assert.Null(connection.Grant);Assert.Null(connection.Lease);
        Assert.True(connection.Authorize(profile.ApiOrigin,"Bearer "+new string('a',64))); // profile only, no lease
        await connection.Connect(profile.Folder,default);
        Assert.NotEqual(first.SessionId,connection.Lease!.SessionId);
        Assert.Equal(clock.GetUtcNow(),connection.Lease.IssuedUtc);
        Assert.Equal(profile.ExpiresUtc,connection.Profile!.ExpiresUtc);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>connection.Connect(profile.Folder,default));
    }

    [Fact]
    public async Task SmallClockDeviationCannotExtendElapsedLeaseAndBeforeIssueIsStrict()
    {
        using var db=new Database();var clock=new ManualClock();var profile=TimedProfile(clock);
        var connection=new ReadOnlyConnection(new(){ReadOnlyConnection=profile},db,null,clock);
        await connection.Initialize(default);await connection.Connect(profile.Folder,default);
        var first=connection.Lease!;
        clock.Move(TimeSpan.FromMinutes(59),TimeSpan.FromMinutes(59)-TimeSpan.FromMilliseconds(500));
        Assert.Equal(first,connection.Lease);Assert.Equal(first.ExpiresUtc,connection.Grant!.ExpiresUtc);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(clock.GetUtcNow()<first.ExpiresUtc); // wall still has 0.5 seconds
        Assert.Null(connection.Lease);Assert.Null(connection.Grant); // elapsed cap dominates
        clock.Jump(TimeSpan.FromMilliseconds(500));Assert.Null(connection.Lease);
        await connection.Connect(profile.Folder,default);
        var second=connection.Lease!;
        clock.Jump(TimeSpan.FromMilliseconds(-100));
        Assert.True(clock.GetUtcNow()<second.IssuedUtc);
        Assert.Null(connection.Lease);
        clock.Jump(TimeSpan.FromMilliseconds(100));Assert.Null(connection.Grant);
    }

    [Fact]
    public async Task ExactThresholdAndNegativeElapsedCannotRebaseLease()
    {
        using var db=new Database();var clock=new ManualClock();var profile=TimedProfile(clock);
        var connection=new ReadOnlyConnection(new(){ReadOnlyConnection=profile},db,null,clock);
        await connection.Initialize(default);await connection.Connect(profile.Folder,default);
        var first=connection.Lease!;
        clock.Move(TimeSpan.FromSeconds(5),TimeSpan.FromSeconds(6));
        Assert.Equal(first,connection.Lease); // exactly one second is tolerated
        clock.Jump(TimeSpan.FromTicks(1));
        Assert.Null(connection.Lease);
        clock.Jump(TimeSpan.FromSeconds(-1)-TimeSpan.FromTicks(1));
        Assert.Null(connection.Lease);
        await connection.Connect(profile.Folder,default);
        // A broken elapsed provider moving backwards also cannot grant.
        clock.Move(TimeSpan.FromTicks(-1),TimeSpan.Zero);
        Assert.Null(connection.Grant);
        clock.Move(TimeSpan.FromTicks(1),TimeSpan.Zero);Assert.Null(connection.Lease);
    }

    [Fact]
    public async Task ObservedAbsoluteProfileExpiryCannotBeReauthorizedByBackwardUtcButFutureIssueIsTemporary()
    {
        using var db=new Database();var clock=new ManualClock();var profile=TimedProfile(clock,TimeSpan.FromSeconds(20));
        var options=new LibraryOptions{ReadOnlyConnection=profile};var connection=new ReadOnlyConnection(options,db,null,clock);
        await connection.Initialize(default);await connection.Connect(profile.Folder,default);
        Assert.Equal(profile.ExpiresUtc,connection.Lease!.ExpiresUtc);
        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Null(connection.Lease);Assert.False(connection.Authorize(profile.ApiOrigin,"Bearer "+new string('a',64)));
        clock.Jump(TimeSpan.FromSeconds(-5));
        Assert.True(profile.Active(clock.GetUtcNow())); // absolute wall now appears active again
        Assert.Null(connection.Grant);Assert.False(connection.Authorize(profile.ApiOrigin,"Bearer "+new string('a',64)));
        Assert.Equal("authorization-expired",Status(connection).GetProperty("state").GetString());
        await Assert.ThrowsAsync<InvalidOperationException>(()=>connection.Connect(profile.Folder,default));
        // A distinct, explicitly configured static identity is not the
        // expired profile. Temporal before-issue refusal must not latch it.
        var future=TimedProfile(clock,TimeSpan.FromMinutes(3),TimeSpan.FromSeconds(2));
        options.ReadOnlyConnection=future;await connection.Initialize(default);
        Assert.False(connection.Authorize(future.ApiOrigin,"Bearer "+new string('a',64)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>connection.Connect(future.Folder,default));
        clock.Advance(TimeSpan.FromSeconds(2));
        await connection.Connect(future.Folder,default);
        Assert.Equal(future.ExpiresUtc,connection.Lease!.ExpiresUtc);
    }

    [Fact]
    public async Task PersistedLeaseCanNeverGrantAfterClockJumpDuringSaveOrRestart()
    {
        var before=new BeforeSave();using var db=new Database(before);var clock=new ManualClock();var profile=TimedProfile(clock);
        var options=new LibraryOptions{ReadOnlyConnection=profile};var connection=new ReadOnlyConnection(options,db,null,clock);
        await connection.Initialize(default);before.Once=()=>clock.Jump(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>connection.Connect(profile.Folder,default));
        Assert.Null(connection.Lease);Assert.Null(connection.Grant);
        using var saved=JsonDocument.Parse(Durable(db));
        string refused=saved.RootElement.GetProperty("lease").GetProperty("sessionId").GetString()!;
        clock.Jump(TimeSpan.FromSeconds(-2));Assert.Null(connection.Lease);
        await connection.Connect(profile.Folder,default);Assert.NotEqual(refused,connection.Lease!.SessionId);
        string live=connection.Lease.SessionId;
        var restarted=new ReadOnlyConnection(options,db,null,clock);
        Assert.Null(restarted.Lease);Assert.Null(restarted.Grant); // durable lease not an anchor
        await restarted.Initialize(default);Assert.Null(restarted.Lease);
        await restarted.Connect(profile.Folder,default);Assert.NotEqual(live,restarted.Lease!.SessionId);
    }

    [Fact]
    public async Task FailedPersistenceCannotGrantAndDisconnectedCredentialClockObservationIsSticky()
    {
        var before=new BeforeSave();using var db=new Database(before);var clock=new ManualClock();var profile=TimedProfile(clock);
        var connection=new ReadOnlyConnection(new(){ReadOnlyConnection=profile},db,null,clock);
        await connection.Initialize(default);string disconnected=Durable(db);
        before.Once=()=>throw new IOException("Invented persistence failure.");
        await Assert.ThrowsAsync<IOException>(()=>connection.Connect(profile.Folder,default));
        Assert.Null(connection.Lease);Assert.Null(connection.Grant);Assert.Equal(disconnected,Durable(db));
        await connection.Connect(profile.Folder,default);var live=connection.Lease!;
        clock.Move(TimeSpan.FromSeconds(10),TimeSpan.FromSeconds(8));
        // Exact matching profile credentials may still authenticate to poll,
        // but that observation invalidates the exact previously live lease.
        Assert.True(connection.Authorize(profile.ApiOrigin,"Bearer "+new string('a',64)));
        clock.Jump(TimeSpan.FromSeconds(2));Assert.Null(connection.Grant);
        await connection.Connect(profile.Folder,default);Assert.NotEqual(live.SessionId,connection.Lease!.SessionId);
    }

}
