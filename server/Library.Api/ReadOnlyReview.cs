using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Execution;
using Microsoft.EntityFrameworkCore;

namespace Library.Api;

// Offline provisioned, expiring read-only access. Never creates credentials or pairing.
public record ReviewSessionOptions(string SessionId, string Folder, string ApiOrigin, string TokenSha256, DateTimeOffset IssuedUtc, DateTimeOffset ExpiresUtc)
{
    public string RootId => "review-" + DerivedMedia.Digest(Folder.TrimEnd('\\').ToUpperInvariant())[..24];
    public void Validate()
    {
        if (!Guid.TryParseExact(SessionId, "N", out _) || Folder is null || Folder.Length is < 4 or > 240 || !char.IsAsciiLetter(Folder[0]) || !Folder.StartsWith(Folder[..1] + ":\\") || Folder.EndsWith('\\') || Folder[3..].Split('\\').Any(p => p is "" or "." or ".." || p.Any(c => c < 32 || "/:<>\"|?*".Contains(c)))) throw new ArgumentException("Explicit bounded Windows sample folder required.");
        if (!Uri.TryCreate(ApiOrigin, UriKind.Absolute, out var uri) || uri.Scheme != "http" || uri.Host != "127.0.0.1" || uri.AbsolutePath != "/" || uri.Query != "" || uri.Fragment != "" || uri.UserInfo != "" || ApiOrigin != uri.GetLeftPart(UriPartial.Authority)) throw new ArgumentException("Review sessions require an exact localhost API origin.");
        ExecutionContract.Hash(TokenSha256);
        if (ExpiresUtc <= IssuedUtc || ExpiresUtc - IssuedUtc > TimeSpan.FromMinutes(10)) throw new ArgumentException("Review session must expire within ten minutes.");
    }
    public bool Active(DateTimeOffset now) => now >= IssuedUtc && now < ExpiresUtc;
    public bool Authorize(string origin, string header, DateTimeOffset now)
    {
        if (origin != ApiOrigin || !Active(now) || !header.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
        var token = header[7..];
        return token.Length == 64 && token.All(char.IsAsciiHexDigit) && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.ASCII.GetBytes(token)), Convert.FromHexString(TokenSha256));
    }
}

public sealed class ReadOnlyReview(LibraryOptions options, IDbContextFactory<Catalog> factory, ReadOnlyConnection? connection = null, TimeProvider? timeProvider = null) : BackgroundService
{
    public const string JobType = "read-only-sample-scan";
    readonly SemaphoreSlim gate = new(1, 1);
    readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    sealed record WorkerContact(string SessionId,long Timestamp);
    sealed record ScanRun(ReviewScanCommand Command,DateTimeOffset StartedUtc,long StartedTimestamp);
    WorkerContact? lastWorker;
    // Accessed only under the existing scan gate; a process restart cannot
    // reconstruct elapsed authority and therefore fails all old active jobs.
    readonly Dictionary<string,ScanRun> activeRuns = new(StringComparer.Ordinal);
    readonly ReadOnlyConnection connections = connection ?? new(options, factory);
    public ReviewSessionOptions? CurrentGrant => options.ReviewSession ?? connections.Grant;
    internal string? ActiveInstalledRequestSha256=>connections.ActiveInstalledRequestSha256;
    internal Task<T> WithActiveInstalledRequestSha256<T>(string expected,Func<T> sign,CancellationToken ct)
        =>connections.WithActiveInstalledRequestSha256(expected,sign,ct);
    ReviewSessionOptions Grant => CurrentGrant ?? throw new InvalidOperationException("Connect an explicitly approved read-only worker before adding a sample folder. Connect cannot authorize new access.");
    public bool Connected
    {
        get
        {
            var contact=Volatile.Read(ref lastWorker);
            if(CurrentGrant is not { } grant||!grant.Active(clock.GetUtcNow())||contact is null||contact.SessionId!=grant.SessionId)return false;
            var elapsed=clock.GetElapsedTime(contact.Timestamp,clock.GetTimestamp());
            return elapsed>=TimeSpan.Zero&&elapsed<TimeSpan.FromSeconds(5);
        }
    }
    void Contact(ReviewSessionOptions grant)=>Volatile.Write(ref lastWorker,new WorkerContact(grant.SessionId,clock.GetTimestamp()));
    static void Stamp(Operation job,DateTimeOffset observed)
    {
        // Preserve durable event order on a clock rollback. This is the
        // previous persisted timestamp, not a fabricated future observation.
        if(observed.UtcDateTime>=job.UpdatedUtc&&observed.UtcDateTime>=job.CreatedUtc)job.UpdatedUtc=observed.UtcDateTime;
    }
    string? RunFault(Operation job,ReviewScanCommand command,ReviewSessionOptions? grant,DateTimeOffset now)
    {
        if(!activeRuns.TryGetValue(job.Id,out var run)||run.Command!=command)return "Exact in-process scan timing or command unavailable. Start a new worker scan; no partial inventory was registered.";
        var elapsed=clock.GetElapsedTime(run.StartedTimestamp,clock.GetTimestamp());
        var wall=now-run.StartedUtc;
        if(elapsed<TimeSpan.Zero||now.UtcDateTime<job.CreatedUtc||now.UtcDateTime<job.UpdatedUtc||
            (wall-elapsed).Duration()>TimeSpan.FromSeconds(1))
        {
            // A read-only scan whose local clock jumped is not trusted to
            // register even partial evidence. A fresh worker poll and
            // explicitly queued scan are needed after clock stability.
            Volatile.Write(ref lastWorker,null);
            return "Catalog clock discontinuity during scan. Timestamp order retained; no partial inventory was registered. Reconnect and explicitly retry after clock stability.";
        }
        if(grant is null||grant.SessionId!=command.SessionId||!grant.Active(now))
            return "Worker session ended or absolute authorization is no longer active. No partial inventory was registered.";
        if(now>=command.DeadlineUtc||elapsed>=command.DeadlineUtc-run.StartedUtc)
            return "Scan deadline expired (absolute or elapsed limit). No partial inventory was registered.";
        return null;
    }
    public object Capabilities() => new { enabled = CurrentGrant?.Active(clock.GetUtcNow()) == true, connected = Connected, folder = CurrentGrant?.Folder ?? connections.Profile?.Folder, expiresUtc = CurrentGrant?.ExpiresUtc, maxFiles = ReviewScan.MaxFiles, recursive = false, encoding = false, mediaTransfer = false, persistentPairing = false, connection = connections.Status(Connected) };
    async Task<T> Locked<T>(Func<Catalog, Task<T>> action, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { await using var db = await factory.CreateDbContextAsync(ct); return await action(db); }
        finally { gate.Release(); }
    }
    public Task<Operation> Queue(string folder, CancellationToken ct) => Locked(async db => {
        if (!Grant.Active(clock.GetUtcNow()) || !Connected) throw new InvalidOperationException("The temporary worker is disconnected or expired. Start a fresh session, then retry.");
        if (!string.Equals(folder.TrimEnd('\\'), Grant.Folder, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("This session can inspect only its locally approved sample folder.");
        await Sweep(db, false, ct);
        if (await db.Jobs.AnyAsync(j => j.Type == JobType && (j.Status == "queued" || j.Status == "running"), ct)) throw new IOException("A sample scan is already active. Cancel it or wait for completion.");
        var grant=Grant;var now=clock.GetUtcNow();long started=clock.GetTimestamp();
        if(!grant.Active(now)||!Connected)throw new InvalidOperationException("The temporary worker is disconnected or expired. Start a fresh session, then retry.");
        var job = new Operation { Type = JobType,CreatedUtc=now.UtcDateTime,UpdatedUtc=now.UtcDateTime };
        var deadline = now.AddMinutes(3); if (deadline > grant.ExpiresUtc) deadline = grant.ExpiresUtc;
        var command=new ReviewScanCommand(job.Id,grant.SessionId,grant.RootId,deadline);
        job.Payload = ExecutionContract.Serialize(command);
        db.Add(job); db.Audit("read-only-scan-queued", job.Id); await db.SaveChangesAsync(ct);
        activeRuns.Add(job.Id,new(command,now,started));return job;
    }, ct);
    public Task<ReviewScanCommand?> Poll(CancellationToken ct, string? expectedSession = null) => Locked(async db => {
        if (expectedSession != null && expectedSession != Grant.SessionId) throw new IOException("Worker session changed; reconnect explicitly.");
        Contact(Grant); await Sweep(db, false, ct);
        var job = await db.Jobs.Where(j => j.Type == JobType && (j.Status == "queued" || j.Status == "running")).OrderBy(j => j.CreatedUtc).FirstOrDefaultAsync(ct);
        if (job is null) return null;
        // A second worker never acquires a running command. A lost worker times out;
        // retry creates a new job ID, so delayed receipts cannot commit over it.
        if (job.Status == "running") return null;
        var command=JobRunner.Decode<ReviewScanCommand>(job.Payload);var grant=CurrentGrant;var now=clock.GetUtcNow();
        if(RunFault(job,command,grant,now) is { } fault)
        { job.Status="failed";job.Error=fault;Stamp(job,now);activeRuns.Remove(job.Id);await db.SaveChangesAsync(ct);return null; }
        job.Status = "running"; Stamp(job,now); await db.SaveChangesAsync(ct);
        return command;
    }, ct);
    public Task<object> State(string? id, CancellationToken ct) => Locked<object>(async db => {
        await Sweep(db, false, ct);
        return await db.Jobs.Where(j => j.Type == JobType && (id == null || j.Id == id)).OrderByDescending(j => j.CreatedUtc).Take(20).Select(j => new { j.Id, j.Status, j.Error, j.CreatedUtc, j.UpdatedUtc }).ToListAsync(ct);
    }, ct);
    public Task<bool> KeepRunning(string id, CancellationToken ct, string? expectedSession = null) => Locked(async db => {
        if (expectedSession != null && expectedSession != Grant.SessionId) return false;
        Contact(Grant); await Sweep(db, false, ct);
        return await db.Jobs.AnyAsync(j => j.Id == id && j.Type == JobType && j.Status == "running" && !j.CancelRequested, ct);
    }, ct);
    public Task<bool> Cancel(string id, CancellationToken ct) => Locked(async db => {
        var job = await db.Jobs.SingleOrDefaultAsync(j => j.Id == id && j.Type == JobType, ct) ?? throw new ArgumentException("Unknown review scan.");
        if (job.Status is "queued" or "running") { job.Status = "cancelled"; job.CancelRequested = true; Stamp(job,clock.GetUtcNow()); activeRuns.Remove(job.Id); db.Audit("read-only-scan-cancelled", id); await db.SaveChangesAsync(ct); }
        return true;
    }, ct);
    public Task<bool> CancelConnection(CancellationToken ct) => Locked(async db => {
        foreach (var job in await db.Jobs.Where(j => j.Type == JobType && (j.Status == "queued" || j.Status == "running")).ToListAsync(ct))
        { job.Status = "cancelled"; job.CancelRequested = true; job.Error = "Windows worker disconnected; no partial inventory was registered."; Stamp(job,clock.GetUtcNow()); activeRuns.Remove(job.Id); }
        await db.SaveChangesAsync(ct); return true;
    }, ct);
    public async Task<Operation> Retry(string id, CancellationToken ct)
    {
        await Locked(async db => {
            var job = await db.Jobs.SingleOrDefaultAsync(j => j.Id == id && j.Type == JobType, ct) ?? throw new ArgumentException("Unknown review scan.");
            if (job.Status is not ("cancelled" or "failed") || JobRunner.Decode<ReviewScanCommand>(job.Payload).RootId != Grant.RootId) throw new ArgumentException("Retry requires a failed or cancelled scan of this session's approved folder.");
            return true;
        }, ct);
        return await Queue(Grant.Folder, ct);
    }
    public Task<bool> Fail(string id, string error, CancellationToken ct) => Locked(async db => {
        var job = await db.Jobs.SingleOrDefaultAsync(j => j.Id == id && j.Type == JobType, ct) ?? throw new ArgumentException("Unknown review scan.");
        if (job.Status == "running") { job.Status = "failed"; job.Error = new string(error.Where(c => !char.IsControl(c)).Take(512).ToArray()); Stamp(job,clock.GetUtcNow()); activeRuns.Remove(job.Id); await db.SaveChangesAsync(ct); }
        return true;
    }, ct);
    public Task<object> Accept(ReviewScanResult result, CancellationToken ct) => Locked<object>(async db => {
        ReviewScan.Validate(result); await Sweep(db, false, ct);
        if (result.SessionId != Grant.SessionId || result.RootId != Grant.RootId) throw new IOException("Scan result belongs to a different session or folder.");
        var job = await db.Jobs.SingleOrDefaultAsync(j => j.Id == result.Id && j.Type == JobType, ct) ?? throw new ArgumentException("Unknown review scan.");
        var encoded = ExecutionContract.Serialize(result);
        if (job.Status == "completed" && job.ProgressJson == encoded) return new { duplicate = true, count = result.Files.Length };
        if (job.Status != "running" || job.CancelRequested || JobRunner.Decode<ReviewScanCommand>(job.Payload).SessionId != result.SessionId) throw new IOException("Scan is no longer accepting results. No catalog files were changed.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var file in result.Files)
        {
            Storage.Components(file.RelativePath);
            var copy = await db.Copies.SingleOrDefaultAsync(c => c.RootId == result.RootId && c.RelativePath.ToUpper() == file.RelativePath.ToUpper(), ct);
            if (copy == null)
            {
                var inferred = Naming.Infer(Path.GetFileNameWithoutExtension(file.RelativePath));
                db.Titles.Add(inferred.Title); await db.SaveChangesAsync(ct);
                inferred.Edition.TitleId = inferred.Title.Id; db.Editions.Add(inferred.Edition); await db.SaveChangesAsync(ct);
                var asset = new Asset { EditionId = inferred.Edition.Id, FileName = file.RelativePath, Bytes = file.Observation.Bytes }; db.Assets.Add(asset); await db.SaveChangesAsync(ct);
                copy = new() { AssetId = asset.Id, RootId = result.RootId, RelativePath = file.RelativePath, Role = "source" }; db.Copies.Add(copy);
            }
            if (copy.Bytes != file.Observation.Bytes || copy.ModifiedTicks != file.Observation.Ticks || copy.FileIdentity != file.Observation.Identity)
            {
                copy.Sha256 = null;
                var asset = await db.Assets.SingleAsync(a => a.Id == copy.AssetId, ct); asset.Sha256 = null; asset.Bytes = file.Observation.Bytes;
            }
            copy.RelativePath = file.RelativePath;
            copy.Bytes = file.Observation.Bytes; copy.ModifiedTicks = file.Observation.Ticks; copy.FileIdentity = file.Observation.Identity;
            copy.State = "observed"; copy.ScanId = job.Id;
        }
        // Recheck the same elapsed and absolute authority just before the
        // transactional inventory commit. A clock/session change rolls back
        // every observation, including intermediate SaveChanges.
        var completedGrant=CurrentGrant;var completedAt=clock.GetUtcNow();
        if(RunFault(job,JobRunner.Decode<ReviewScanCommand>(job.Payload),completedGrant,completedAt) is { } fault)throw new IOException(fault);
        // A failed/cancelled/partial scan never marks missing files or writes a partial inventory.
        job.Status = "completed"; job.ProgressJson = encoded; Stamp(job,completedAt);
        db.Audit("read-only-scan-completed", $"{job.Id}: {result.Files.Length} observations; no content hashes, media writes or processing eligibility");
        await db.SaveChangesAsync(ct);
        var finalGrant=CurrentGrant;
        if(RunFault(job,JobRunner.Decode<ReviewScanCommand>(job.Payload),finalGrant,clock.GetUtcNow()) is { } finalFault)throw new IOException(finalFault);
        await transaction.CommitAsync(ct); activeRuns.Remove(job.Id);
        return new { duplicate = false, count = result.Files.Length };
    }, ct);
    public Task<object> Inspect(long copyId, CancellationToken ct) => Locked<object>(async db => {
        var copy = await db.Copies.SingleOrDefaultAsync(c => c.Id == copyId, ct) ?? throw new ArgumentException("Unknown catalog file.");
        var job = await db.Jobs.SingleOrDefaultAsync(j => j.Id == copy.ScanId && j.Type == JobType && j.Status == "completed", ct) ?? throw new ArgumentException("No completed native sample observation. Scan the folder first.");
        var result = JobRunner.Decode<ReviewScanResult>(job.ProgressJson);
        var file = result.Files.Single(f => f.RelativePath == copy.RelativePath);
        if (file.Observation != new FileObservation(copy.Bytes, copy.ModifiedTicks, copy.FileIdentity ?? "")) throw new IOException("Catalog observation changed; scan again.");
        var mapping=CurrentCandidateRoot(copy);
        return new { probe = file.Probe, evidence = new { origin = "native-read-only-scan", copyId = copy.Id, assetId=copy.AssetId,
            scanId=job.Id, observation=CatalogCandidateObservation.From(file.Observation),
            candidateSelectionAvailable=mapping is not null&&result.RootId==copy.RootId&&job.Id==result.Id&&!job.CancelRequested,
            observedUtc = job.UpdatedUtc, toolVersion = result.ToolVersion, contentVerified = false, executable = false, cached = true } };
    }, ct);

    // Only the already configured, explicitly authorized native read-only
    // folder can supply an opaque catalog-to-native mapping. A cached probe
    // remains visible after disconnect, but cannot create a new handoff.
    string? CurrentCandidateRoot(PhysicalCopy copy)
    {
        var grant=CurrentGrant;
        if(options.ExecutionBackend!=ExecutionMode.Windows||options.CandidateQueueFixture||
            copy.Role!="source"||copy.State!="observed"||grant is null||!grant.Active(clock.GetUtcNow())||
            grant.RootId!=copy.RootId)return null;
        try{return CatalogCandidateSelectionContract.RootMappingIdentity(copy.RootId,copy.Role,grant.Folder);}
        catch(InvalidDataException){return null;}
    }

    async Task<CatalogCandidateSelectionPreview> BuildCandidateSelection(Catalog db,CatalogCandidateSelectionRequest request,CancellationToken ct,bool ownsTransaction=true)
    {
        CatalogCandidateSelectionContract.ValidateRequest(request);
        // Catalog-only read transaction. No worker command, queue state,
        // catalog SHA, processing lease, file access or audit mutation.
        await using var transaction=ownsTransaction?await db.Database.BeginTransactionAsync(ct):null;
        if(!ownsTransaction&&db.Database.CurrentTransaction is null)throw new InvalidOperationException("Catalog selection CAS requires live caller transaction.");
        var copy=await db.Copies.AsNoTracking().SingleOrDefaultAsync(c=>c.Id==request.CopyId,ct)
            ??throw new ArgumentException("Unknown catalog copy.");
        if(copy.AssetId!=request.AssetId||copy.ScanId!=request.ExpectedScanId||copy.Role!="source"||copy.State!="observed"||copy.DiscId is not null)
            throw new IOException("Catalog copy or native scan changed; review the current source again.");
        string mapping=CurrentCandidateRoot(copy)??throw new IOException("Current identical approved native review folder required.");
        var linked=await (from asset in db.Assets.AsNoTracking()
            join edition in db.Editions.AsNoTracking() on asset.EditionId equals edition.Id
            join title in db.Titles.AsNoTracking() on edition.TitleId equals title.Id
            where asset.Id==copy.AssetId
            select new {asset,edition,title}).SingleOrDefaultAsync(ct)
            ??throw new IOException("Catalog asset/title binding missing.");
        if(linked.asset.Bytes!=copy.Bytes||await db.DerivedAssets.AsNoTracking().AnyAsync(x=>x.OutputAssetId==copy.AssetId,ct))
            throw new IOException("Catalog asset observation differs or source is derived; review required.");
        var job=await db.Jobs.AsNoTracking().SingleOrDefaultAsync(j=>j.Id==copy.ScanId&&j.Type==JobType&&j.Status=="completed"&&!j.CancelRequested,ct)
            ??throw new IOException("Current complete native scan required.");
        var command=JobRunner.Decode<ReviewScanCommand>(job.Payload);
        var scan=JobRunner.Decode<ReviewScanResult>(job.ProgressJson);
        ReviewScan.Validate(scan);
        if(command.Id!=job.Id||scan.Id!=job.Id||command.RootId!=copy.RootId||scan.RootId!=copy.RootId||
            command.SessionId!=scan.SessionId)
            throw new IOException("Completed native scan identity does not match its historical authenticated command.");
        var file=scan.Files.SingleOrDefault(f=>f.RelativePath==copy.RelativePath)
            ??throw new IOException("Exact catalog source absent from its completed native observation.");
        if(file.Observation!=new FileObservation(copy.Bytes,copy.ModifiedTicks,copy.FileIdentity??""))
            throw new IOException("Catalog observation changed; rescan and review.");
        var blockers=CatalogCandidateSelectionPolicy.ProbeBlockers(file.Probe,request).ToList();
        if(copy.Sha256 is not null&&linked.asset.Sha256 is not null&&copy.Sha256!=linked.asset.Sha256)
            blockers.Add("Recorded catalog copy and asset hashes conflict.");
        var selection=new CatalogCandidateSelection(CatalogCandidateSelectionContract.Version,copy.Id,copy.AssetId,
            linked.title.Id,linked.edition.Id,linked.title.Revision,copy.RootId,copy.RelativePath,copy.Role,copy.State,
            CatalogCandidateObservation.From(file.Observation),copy.Sha256,linked.asset.Sha256,job.Id,mapping,request.Profile,
            request.OriginalLanguages,request.Tracks,request.ConfirmSourceComplete,
            blockers.Count==0?CatalogCandidateSelectionContract.ProofRequired:CatalogCandidateSelectionContract.Blocked,blockers.ToArray());
        var result=CatalogCandidateSelectionContract.Preview(selection);
        // A grant can be revoked or switched concurrently with catalog read.
        // Recheck the exact mapping before handing off informational bytes.
        if(CurrentCandidateRoot(copy)!=mapping)throw new IOException("Native review folder approval is no longer current.");
        if(transaction is not null)await transaction.CommitAsync(ct);
        return result;
    }
    public Task<CatalogCandidateSelectionPreview> SelectCandidate(CatalogCandidateSelectionRequest request,CancellationToken ct)=>
        Locked(db=>BuildCandidateSelection(db,request,ct),ct);
    public async Task<CatalogCandidateSelectionPreview> VerifyCandidateSelection(CatalogCandidateSelectionVerifyRequest request,CancellationToken ct)
    {
        if(request is null||request.SelectionJson is null||Encoding.UTF8.GetByteCount(request.SelectionJson)>CatalogCandidateSelectionContract.MaximumBytes)
            throw new ArgumentException("Bounded canonical catalog selection JSON required.");
        var approved=CatalogCandidateSelectionContract.ReadApproved(Encoding.UTF8.GetBytes(request.SelectionJson),request.SelectionSha256);
        return await Locked(async db=>{
            var current=await BuildCandidateSelection(db,new(approved.CopyId,approved.AssetId,approved.Profile,
                approved.OriginalLanguages,approved.Tracks,approved.ConfirmSourceComplete,approved.ScanId!),ct);
            if(current.SelectionJson!=request.SelectionJson||current.SelectionSha256!=request.SelectionSha256)
                throw new IOException("Catalog source selection changed; review and approve new exact selection.");
            return current;
        },ct);
    }
    // The promotion importer already owns the catalog transaction and global
    // mutation coordination. Do not take a second SQLite transaction or the
    // service's asynchronous gate within it. Re-derive the exact same row,
    // scan, active mapping and title revision in the final atomic CAS.
    internal async Task VerifyCandidateSelectionInTransaction(Catalog db,CatalogCandidateSelectionVerifyRequest request,CancellationToken ct)
    {
        var approved=CatalogCandidateSelectionContract.ReadApproved(Encoding.UTF8.GetBytes(request.SelectionJson),request.SelectionSha256);
        var current=await BuildCandidateSelection(db,new(approved.CopyId,approved.AssetId,approved.Profile,
            approved.OriginalLanguages,approved.Tracks,approved.ConfirmSourceComplete,approved.ScanId!),ct,false);
        if(current.SelectionJson!=request.SelectionJson||current.SelectionSha256!=request.SelectionSha256)
            throw new IOException("Current catalog selection changed inside promotion transaction.");
    }
    async Task Sweep(Catalog db, bool restart, CancellationToken ct)
    {
        foreach (var job in await db.Jobs.Where(j => j.Type == JobType && (j.Status == "queued" || j.Status == "running")).ToListAsync(ct))
        {
            var command = JobRunner.Decode<ReviewScanCommand>(job.Payload);
            var grant=CurrentGrant;var now=clock.GetUtcNow();
            string? fault=restart?"API restarted. Start a worker session and retry; no partial inventory was registered.":
                RunFault(job,command,grant,now);
            if (fault is not null || job.CancelRequested)
            { job.Status = job.CancelRequested ? "cancelled" : "failed"; job.Error = fault??"Scan cancelled; no partial inventory was registered."; Stamp(job,now); activeRuns.Remove(job.Id); }
        }
        if(restart){activeRuns.Clear();Volatile.Write(ref lastWorker,null);}
        await db.SaveChangesAsync(ct);
    }
    public override async Task StartAsync(CancellationToken ct)
    {
        await connections.Initialize(ct);
        await Locked(async db => { await Sweep(db, true, ct); return true; }, ct);
        await base.StartAsync(ct);
    }
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested) { await Task.Delay(1000, ct); await Locked(async db => { await Sweep(db, false, ct); return true; }, ct); }
    }
}

public static class ReadOnlyReviewEndpoints
{
    static readonly JsonSerializerOptions SelectionJson=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false,
        UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,MaxDepth=32
    };
    static async Task<T> ReadSelectionRequest<T>(HttpContext context,int maximum,CancellationToken ct) where T:class
    {
        if(!context.Request.HasJsonContentType()||context.Request.ContentLength>maximum)
            throw new ArgumentException("Exact bounded JSON catalog selection required.");
        var bytes=new byte[maximum+1];int used=0;
        while(used<bytes.Length)
        {
            int read=await context.Request.Body.ReadAsync(bytes.AsMemory(used),ct);
            if(read==0)break;used+=read;
        }
        if(used<1||used>maximum)throw new ArgumentException("Bounded catalog selection request required.");
        return JsonSerializer.Deserialize<T>(bytes.AsSpan(0,used),SelectionJson)??throw new ArgumentException("Missing catalog selection.");
    }
    public static void MapReadOnlyReview(this WebApplication app)
    {
        // Exact bounded JSON; an arbitrary browser path, output destination,
        // native proof or execution flag is never accepted by these routes.
        app.MapPost("/api/media/candidate-selection", async (HttpContext context,ReadOnlyReview service,CancellationToken ct) =>
        {
            var request=await ReadSelectionRequest<CatalogCandidateSelectionRequest>(context,CatalogCandidateSelectionContract.MaximumBytes,ct);
            return Results.Ok(await service.SelectCandidate(request,ct));
        });
        app.MapPost("/api/media/candidate-selection/verify", async (HttpContext context,ReadOnlyReview service,CancellationToken ct) =>
        {
            var request=await ReadSelectionRequest<CatalogCandidateSelectionVerifyRequest>(context,2*CatalogCandidateSelectionContract.MaximumBytes+4096,ct);
            return Results.Ok(await service.VerifyCandidateSelection(request,ct));
        });
        app.MapGet("/api/review-scan", (ReadOnlyReview service) => service.Capabilities());
        app.MapPost("/api/review-scan", (ReviewFolderRequest request, ReadOnlyReview service, CancellationToken ct) => service.Queue(request.Folder, ct));
        app.MapGet("/api/review-scan/jobs", (ReadOnlyReview service, CancellationToken ct) => service.State(null, ct));
        app.MapPost("/api/review-scan/jobs/{id}/cancel", (string id, ReadOnlyReview service, CancellationToken ct) => service.Cancel(id, ct));
        app.MapPost("/api/review-scan/jobs/{id}/retry", (string id, ReadOnlyReview service, CancellationToken ct) => service.Retry(id, ct));
        app.MapGet("/api/review-scan/copies/{id:long}", (long id, ReadOnlyReview service, CancellationToken ct) => service.Inspect(id, ct));
        app.MapPost("/api/review-connection/connect", async (ReviewFolderRequest request, ReadOnlyConnection connection, ReadOnlyReview review, CancellationToken ct) => { await connection.Connect(request.Folder, ct); return connection.Status(review.Connected); });
        app.MapPost("/api/review-connection/disconnect", async (ReadOnlyConnection connection, ReadOnlyReview review, CancellationToken ct) => { await connection.Disconnect(false, ct); await review.CancelConnection(ct); return connection.Status(false); });
        app.MapPost("/api/review-connection/revoke", async (ReadOnlyConnection connection, ReadOnlyReview review, CancellationToken ct) => { await connection.Disconnect(true, ct); await review.CancelConnection(ct); return connection.Status(false); });
        app.MapGet("/api/review-connection/worker", async (HttpContext http, ReadOnlyConnection connection,CancellationToken ct) => {
            http.Response.Headers.CacheControl = "no-store";
            if (!connection.Configured) return Results.NotFound();
            if (!await connection.AuthorizeWorkerAsync($"{http.Request.Scheme}://{http.Request.Host}", http.Request.Headers.Authorization.ToString(),ct)) return Results.Unauthorized();
            return Results.Ok(connection.Lease);
        });
        var group = app.MapGroup("/api/review-worker");
        group.AddEndpointFilter(async (context, next) => {
            var http = context.HttpContext; var options = http.RequestServices.GetRequiredService<LibraryOptions>();
            var connection=http.RequestServices.GetRequiredService<ReadOnlyConnection>();
            var grant = http.RequestServices.GetRequiredService<ReadOnlyReview>().CurrentGrant;
            bool remembered=connection.Configured;
            if (options.ExecutionBackend != ExecutionMode.Windows || (options.ReviewSession == null && !remembered)) return Results.NotFound();
            if (grant == null || !grant.Authorize($"{http.Request.Scheme}://{http.Request.Host}", http.Request.Headers.Authorization.ToString(), DateTimeOffset.UtcNow) || (remembered && http.Request.Headers["X-Library-Review-Session"] != grant.SessionId)) return Results.Unauthorized();
            http.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        group.MapGet("/command", (HttpContext http, ReadOnlyReview service, CancellationToken ct) => service.Poll(ct, http.Request.Headers["X-Library-Review-Session"].FirstOrDefault()));
        group.MapGet("/jobs/{id}/running", (string id, HttpContext http, ReadOnlyReview service, CancellationToken ct) => service.KeepRunning(id, ct, http.Request.Headers["X-Library-Review-Session"].FirstOrDefault()));
        group.MapPost("/jobs/{id}/failure", (string id, ReviewFailure request, ReadOnlyReview service, CancellationToken ct) => service.Fail(id, request.Error, ct));
        group.MapPost("/result", async (HttpContext context, ReadOnlyReview service, CancellationToken ct) => {
            using var body = new MemoryStream(); var buffer = new byte[8192]; int count;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(15));
            while ((count = await context.Request.Body.ReadAsync(buffer, deadline.Token)) > 0) { if (body.Length + count > ReviewScan.MaxResultBytes) return Results.StatusCode(413); body.Write(buffer, 0, count); }
            var result = JsonSerializer.Deserialize<ReviewScanResult>(body.ToArray(), ExecutionContract.Json) ?? throw new ArgumentException("Missing scan result.");
            return Results.Ok(await service.Accept(result, deadline.Token));
        });
    }
}
public record ReviewFolderRequest(string Folder);
public record ReviewFailure(string Error);
