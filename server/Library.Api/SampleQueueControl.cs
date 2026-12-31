using Microsoft.EntityFrameworkCore;

namespace Library.Api;

// A pause is a durable queue hold, never suspension of an active encoder.
// Only the already supported local sample job is eligible. The runner claims
// that job by compare-and-set; pause cannot win after the claim.
public static class SampleQueueControl
{
    public static async Task Set(Catalog db, string id, bool pause, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var from = pause ? "queued" : "paused";
        var to = pause ? "paused" : "queued";
        var now = DateTime.UtcNow;
        var changed = await db.Jobs.Where(x => x.Id == id && x.Type == "sample-remux" && x.Status == from && !x.CancelRequested)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, to).SetProperty(x => x.UpdatedUtc, now), ct);
        if (changed != 1) throw new ArgumentException(pause
            ? "Only a queued sample can be paused. A running encode cannot be safely suspended."
            : "Only a paused sample can be resumed.");
        db.Audit(pause ? "sample-queue-paused" : "sample-queue-resumed", id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public static async Task<bool> CancelPaused(Catalog db, string id, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = DateTime.UtcNow;
        var changed = await db.Jobs.Where(x => x.Id == id && x.Type == "sample-remux" && x.Status == "paused")
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "cancelled").SetProperty(x => x.CancelRequested, true)
                .SetProperty(x => x.Error, "Cancelled while held in queue. Source retained.")
                .SetProperty(x => x.UpdatedUtc, now), ct);
        if (changed == 0) return false;
        db.Audit("sample-queue-cancelled", id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public static async Task<bool> Claim(Catalog db, string id, CancellationToken ct)
    {
        // A cancellation may race with claim; a successful claim is followed
        // by normal cooperative cancellation checks. A paused job never starts.
        var now = DateTime.UtcNow;
        return await db.Jobs.Where(x => x.Id == id && x.Type == "sample-remux" && x.Status == "queued" && !x.CancelRequested)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "running").SetProperty(x => x.Error, (string?)null).SetProperty(x => x.UpdatedUtc, now), ct) == 1;
    }
}
