using Library.Api;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Library.Tests;

public sealed class SampleQueueControlTests
{
    [Fact]
    public async Task QueueHoldWinsBeforeClaimAndCancellationDoesNotResume()
    {
        var path = Path.Combine(Path.GetTempPath(), "sample-hold-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var options = new DbContextOptionsBuilder<Catalog>().UseSqlite("Data Source=" + path).Options;
            using var db = new Catalog(options);
            db.Database.EnsureCreated();
            var job = new Operation { Type = "sample-remux", Status = "queued", Payload = "immutable" };
            db.Jobs.Add(job); db.SaveChanges(); db.ChangeTracker.Clear();
            await SampleQueueControl.Set(db, job.Id, true, default);
            Assert.Equal("paused", db.Jobs.AsNoTracking().Single().Status);
            Assert.False(await SampleQueueControl.Claim(db, job.Id, default));
            await SampleQueueControl.Set(db, job.Id, false, default);
            Assert.Equal("queued", db.Jobs.AsNoTracking().Single().Status);
            await SampleQueueControl.Set(db, job.Id, true, default);
            Assert.True(await SampleQueueControl.CancelPaused(db, job.Id, default));
            var cancelled = db.Jobs.AsNoTracking().Single();
            Assert.Equal("cancelled", cancelled.Status);
            Assert.True(cancelled.CancelRequested);
            Assert.Equal("immutable", cancelled.Payload);
            await Assert.ThrowsAsync<ArgumentException>(() => SampleQueueControl.Set(db, job.Id, false, default));
            Assert.False(await SampleQueueControl.Claim(db, job.Id, default));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(path); }
    }

    [Fact]
    public async Task ActiveClaimWinsAndUnsupportedJobsAreNotPaused()
    {
        var path = Path.Combine(Path.GetTempPath(), "sample-claim-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var options = new DbContextOptionsBuilder<Catalog>().UseSqlite("Data Source=" + path).Options;
            using var db = new Catalog(options);
            db.Database.EnsureCreated();
            var sample = new Operation { Type = "sample-remux", Status = "queued" };
            var copy = new Operation { Type = "copy", Status = "queued" };
            db.Jobs.AddRange(sample, copy); db.SaveChanges(); db.ChangeTracker.Clear();
            Assert.True(await SampleQueueControl.Claim(db, sample.Id, default));
            await Assert.ThrowsAsync<ArgumentException>(() => SampleQueueControl.Set(db, sample.Id, true, default));
            await Assert.ThrowsAsync<ArgumentException>(() => SampleQueueControl.Set(db, copy.Id, true, default));
            Assert.False(await SampleQueueControl.CancelPaused(db, sample.Id, default));
            Assert.Equal("running", db.Jobs.AsNoTracking().Single(x => x.Id == sample.Id).Status);
            Assert.Equal("queued", db.Jobs.AsNoTracking().Single(x => x.Id == copy.Id).Status);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(path); }
    }
}
