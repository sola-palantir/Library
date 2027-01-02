using System.Text.Json;
using System.Xml;
using Library.Api;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

if(args.FirstOrDefault()==CatalogStagingHistoryExport.Option)
{
    Console.OutputEncoding=new System.Text.UTF8Encoding(false);
    Environment.ExitCode=CatalogStagingHistoryExport.Command(args,Console.Out,Console.Error);return;
}
if(args.FirstOrDefault()=="--admin-candidate-promotion-complete") { Environment.ExitCode=await CatalogPromotionCompletionAdmin.Command(args); return; }
if(args.FirstOrDefault()=="--admin-candidate-promotion-admission") { Environment.ExitCode=await CatalogPromotionNativeAdmission.Command(args); return; }
if(args.FirstOrDefault()=="--admin-candidate-promotion") { Environment.ExitCode=await OrdinaryCatalogPromotionAdmin.Command(args); return; }
if (args.SequenceEqual(new[]{"--version"}))
{
    Console.WriteLine(JsonSerializer.Serialize(Library.Execution.ReleaseInfo.Describe())); return;
}
if(args.FirstOrDefault() is "--admin-review-access" or "--admin-review-access-renew") { Environment.ExitCode=await OrdinaryReviewAccessAdmin.Command(args);return; }
if(args.FirstOrDefault()=="--admin-candidate-authority") { Environment.ExitCode=await OrdinaryCatalogAuthorityAdmin.Command(args);return; }
bool supervisedRecovery=args.Contains("--supervised-recovery",StringComparer.Ordinal);
bool supervisedCandidate=args.Contains("--supervised-candidate",StringComparer.Ordinal);
bool supervisedWorkspace=supervisedRecovery||supervisedCandidate;
if(supervisedWorkspace)
{
    if(supervisedRecovery&&supervisedCandidate||args.Length!=3||
        args[0]!=(supervisedCandidate?"--supervised-candidate":"--supervised-recovery")||
        args[1]!="--urls"||!Console.IsInputRedirected)
        throw new InvalidOperationException("Supervised workspace requires exact loopback arguments and a private redirected input pipe.");
    args=args[1..];
}
if (args.FirstOrDefault() == "--deployment") { Environment.ExitCode = await Deployment.Command(args); return; }
var builder = supervisedWorkspace
    ? RecoveryWorkspaceHost.CreateSupervisedBuilder(args[1],Environment.GetEnvironmentVariable,supervisedCandidate)
    : WebApplication.CreateBuilder(args);
if (!supervisedWorkspace && Environment.GetEnvironmentVariable("LIBRARY_CONFIG") is { } configPath)
    builder.Configuration.AddJsonFile(configPath, optional: false);
var options = builder.Configuration.GetSection("Library").Get<LibraryOptions>() ?? new();
ExecutionMode.Validate(options);
var candidateFixturePort=CandidateQueueFixture.ExplicitLoopbackPort(options,builder.Configuration);
if(candidateFixturePort is { } port)builder.WebHost.ConfigureKestrel(k=>k.Listen(System.Net.IPAddress.Loopback,port));
if(supervisedRecovery&&(!options.CandidateRecoveryScope||!options.CandidateQueueFixture||builder.Environment.EnvironmentName!="CandidateRecovery"))
    throw new InvalidOperationException("Supervised mode requires explicit isolated recovery scope.");
if(supervisedCandidate&&(!options.CandidateFullTitleScope||options.CandidateRecoveryScope||!options.CandidateQueueFixture||
    builder.Environment.EnvironmentName!="CandidateFullTitle"))
    throw new InvalidOperationException("Supervised candidate mode requires exact isolated strict full-title scope.");
int? supervisedCatalogPort=supervisedCandidate?Library.Execution.CatalogCandidateCurrency.ParsePort(
    builder.Configuration[Library.Execution.CatalogCandidateCurrency.PortConfiguration],candidateFixturePort!.Value):null;
using var candidateSupervisor=supervisedCandidate?InstalledCandidateSupervisor.Authenticate(
    options.CandidateManagedPlanPath!,options.CandidateManagedPlanSha256!,supervisedCatalogPort!.Value,candidateFixturePort!.Value):null;
var candidateQueue=CandidateQueueFixture.CreateIfRequested(options,builder.Environment.EnvironmentName,supervisedCatalogPort,candidateSupervisor);
if(candidateQueue?.IsRecovery==true)
{
    await RecoveryWorkspaceHost.RunAsync(builder,candidateQueue,supervisedRecovery);
    return;
}
if(supervisedCandidate&&candidateQueue?.IsManagedFullTitle==true)
{
    await RecoveryWorkspaceHost.RunAsync(builder,candidateQueue,supervised:true,fullTitle:true,candidateStopWatch:candidateSupervisor!.WaitForStopAsync);
    return;
}
if(supervisedWorkspace)throw new InvalidOperationException("Supervised workspace admission refused.");
RestoreReview.Validate(options.DataPath, Environment.GetEnvironmentVariable("LIBRARY_RESTORE_REVIEWED_SHA256"));
Directory.CreateDirectory(options.DataPath);
if (Environment.GetEnvironmentVariable("LIBRARY_MANAGED_START_PAUSED") == "1")
{
    if (ExecutionMode.IsLocal(options)) throw new InvalidOperationException("Managed deployment requires Windows worker mode.");
    Deployment.Pause(options);
}
var databasePath = Path.Combine(options.DataPath, "catalog.db");
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<Storage>();
builder.Services.AddSingleton<UpdateDiscovery>();
builder.Services.AddSingleton<MediaInspectionService>();
builder.Services.AddSingleton<ReadOnlyReview>();
builder.Services.AddSingleton<OrdinaryCatalogAuthorityService>();
builder.Services.AddSingleton<ReadOnlyConnection>();
builder.Services.AddSingleton<CatalogPromotionService>();
builder.Services.AddHostedService(services => services.GetRequiredService<ReadOnlyReview>());
builder.Services.AddSingleton<SampleRemuxService>();
builder.Services.AddDbContextFactory<Catalog>(b => b.UseSqlite($"Data Source={databasePath};Default Timeout=30"));
builder.Services.AddSingleton<QBitIntegration>();
builder.Services.AddSingleton<IQBitCopyGuard>(services => services.GetRequiredService<QBitIntegration>());
builder.Services.AddSingleton<IMetadataProvider, SyntheticMetadataProvider>();
builder.Services.AddSingleton<IMetadataProvider, UnconfiguredMetadataProvider>();
builder.Services.AddSingleton<MetadataProviders>();
if (ExecutionMode.IsLocal(options)) builder.Services.AddHostedService<JobRunner>();
builder.Services.AddSingleton<PreservationService>();
if (ExecutionMode.IsLocal(options)) builder.Services.AddHostedService<PreservationScheduler>();
var mutations = new SemaphoreSlim(1);
if(OrdinaryCatalogPromotion.ExactOrdinaryScope(options,Environment.MachineName,OperatingSystem.IsLinux(),Library.Execution.OrdinaryInstalledEnvironment.IsExactCurrent()))
    builder.Services.AddHostedService(sp=>new CatalogPromotionCompletionAdmin(sp.GetRequiredService<OrdinaryCatalogAuthorityService>(),sp.GetRequiredService<CatalogPromotionService>(),mutations));
var app = builder.Build();
if(candidateQueue is not null)app.Lifetime.ApplicationStopping.Register(candidateQueue.Stop);
var storage = app.Services.GetRequiredService<Storage>(); storage.ValidateConfiguration();
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<Catalog>();
    CatalogSchema.Initialize(db); db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;"); db.Database.ExecuteSqlRaw("PRAGMA synchronous=FULL;");
    if (!db.Settings.Any()) { db.Settings.Add(new Setting()); db.SaveChanges(); }
}
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'";
    if (context.Request.Path.StartsWithSegments("/api") && context.Request.Method is not ("GET" or "HEAD"))
    {
        var origin = context.Request.Headers.Origin.ToString();
        if (context.Request.Headers["Sec-Fetch-Site"] == "cross-site" || (origin.Length > 0 && origin != $"{context.Request.Scheme}://{context.Request.Host}"))
        { context.Response.StatusCode = 403; await context.Response.WriteAsJsonAsync(new { error = "Cross-origin mutation refused." }); return; }
        if (!context.Request.HasJsonContentType()) { context.Response.StatusCode = 415; await context.Response.WriteAsJsonAsync(new { error = "JSON required." }); return; }
    }
    var isMutation = context.Request.Path.StartsWithSegments("/api") && context.Request.Method is not ("GET" or "HEAD");
    if (isMutation) await mutations.WaitAsync(context.RequestAborted);
    try
    {
        if (isMutation && Deployment.Paused(options) && !context.Request.Path.StartsWithSegments("/api/deployment"))
        { context.Response.StatusCode = 503; await context.Response.WriteAsJsonAsync(new { error = "Library is paused for maintenance; no new changes are accepted." }); return; }
        await next();
    }
    catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or InvalidOperationException or XmlException or JsonException or DbUpdateException)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = ex is DbUpdateException ? "Catalog conflict; refresh and retry." : ex.Message });
    }
    finally { if (isMutation) mutations.Release(); }
});
app.UseDefaultFiles(); app.UseStaticFiles();
app.MapGet("/api/health", () => new { status = "ok", version = Library.Execution.ReleaseInfo.Version });
app.MapDeployment();
app.MapGet("/api/updates", (string? channel, UpdateDiscovery discovery) => discovery.Check(channel ?? "preview"));
app.MapReadOnlyReview();
app.MapOrdinaryCatalogAuthority();
app.MapCatalogCandidatePromotion();
app.MapCandidateQueueFixture(candidateQueue);
app.MapGet("/api/execution", (ReadOnlyReview review) => new { backend = options.ExecutionBackend, workspaceMode = "catalog", candidateQueueEnabled = candidateQueue is not null, workerConnected = review.Connected, localExecution = ExecutionMode.IsLocal(options), mediaTransfer = ExecutionMode.IsLocal(options) && options.EnableSampleHandoff, message = ExecutionMode.IsLocal(options) ? "Local Linux executor; requires qualified Linux storage." : review.Connected ? "Temporary read-only sample worker connected. Encoding and file-changing jobs remain disabled." : "Windows worker connection is not configured. Catalog and imported reviews remain available; media jobs are paused." });
app.MapGet("/api/settings", async (Catalog db) => new { preferences = await db.Settings.SingleAsync(), roots = storage.Roots.Select(r => new { r.Id, r.Label, r.ContainerPath, r.WindowsPath, r.Role, online = ExecutionMode.IsLocal(options) && Directory.Exists(r.ContainerPath) }) });
app.MapPut("/api/settings", async (Setting value, Catalog db) =>
{
    if (value.SeedRetentionDays is < 0 or > 3650) throw new ArgumentException("Retention must be 0–3650 days.");
    Packing.Pack([], value.DiscCapacityBytes, value.DiscReserveBytes);
    var setting = await db.Settings.SingleAsync(); setting.SeedRetentionDays = value.SeedRetentionDays; setting.DiscCapacityBytes = value.DiscCapacityBytes; setting.DiscReserveBytes = value.DiscReserveBytes;
    db.Audit("settings", JobRunner.Encode(value)); await db.SaveChangesAsync(); return Results.Ok(setting);
});
app.MapGet("/api/catalog", async (Catalog db, string? q, string? kind, string? role, int? page, int? pageSize) =>
{
    var query = from copy in db.Copies join asset in db.Assets on copy.AssetId equals asset.Id join edition in db.Editions on asset.EditionId equals edition.Id join title in db.Titles on edition.TitleId equals title.Id select new { copy, asset, edition, title };
    if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.title.Name.Contains(q) || x.copy.RelativePath.Contains(q));
    if (kind is "movie" or "tv") query = query.Where(x => x.title.Kind == kind);
    if (role is "source" or "library" or "disc") query = query.Where(x => x.copy.Role == role);
    var total = await query.CountAsync();
    var items = await query.OrderBy(x => x.title.Name).ThenBy(x => x.copy.Id).Skip(Math.Max(0, page ?? 0) * Math.Clamp(pageSize ?? 50, 1, 100)).Take(Math.Clamp(pageSize ?? 50, 1, 100)).ToListAsync();
    var days = (await db.Settings.SingleAsync()).SeedRetentionDays;
    return Results.Ok(new { items = items.Select(x => new { x.copy, x.asset, x.edition, x.title, reviewEligible = x.copy.Role == "source" && x.copy.FirstSeenUtc.AddDays(days) <= DateTime.UtcNow }), total });
});
app.MapGet("/api/summary", async (Catalog db) => new { titles = await db.Titles.CountAsync(), copies = await db.Copies.CountAsync(), libraryBytes = await db.Copies.Where(x => x.Role == "library").SumAsync(x => x.Bytes), sourceCopies = await db.Copies.CountAsync(x => x.Role == "source"), discs = await db.Discs.CountAsync(), activeJobs = await db.Jobs.CountAsync(x => x.Status == "running" || x.Status == "queued" || x.Status == "paused") });
app.MapPost("/api/scan", async (RootRequest request, Catalog db) =>
{
    if (storage.Root(request.RootId).Role is not ("source" or "library")) throw new ArgumentException("Scan a source or library root.");
    await LimitQueue(db);
    var job = new Operation { Type = "scan", Payload = JobRunner.Encode(request.RootId) }; db.Jobs.Add(job); db.Audit("scan-queued", job.Id); await db.SaveChangesAsync(); return Results.Ok(job);
});
app.MapGet("/api/jobs", async (Catalog db) => await db.Jobs.OrderByDescending(x => x.CreatedUtc).Take(100).ToListAsync());
app.MapPost("/api/jobs/{id}/cancel", async (string id, Catalog db, ReadOnlyReview review, CancellationToken ct) =>
{
    if (await db.Jobs.AnyAsync(j => j.Id == id && j.Type == ReadOnlyReview.JobType, ct)) return Results.Ok(await review.Cancel(id, ct));
    if (await SampleQueueControl.CancelPaused(db, id, ct)) return Results.Ok();
    var changed = await db.Jobs.Where(x => x.Id == id && (x.Status == "queued" || x.Status == "running")).ExecuteUpdateAsync(x => x.SetProperty(j => j.CancelRequested, true));
    if (changed == 0) throw new ArgumentException("Job is no longer cancellable.");
    db.Audit("cancel-requested", id); await db.SaveChangesAsync(); return Results.Ok();
});
app.MapPost("/api/jobs/{id}/pause", async (string id, Catalog db, CancellationToken ct) =>
{
    ExecutionMode.RequireLocal(options);
    await SampleQueueControl.Set(db, id, true, ct);
    return Results.Ok();
});
app.MapPost("/api/jobs/{id}/resume", async (string id, Catalog db, CancellationToken ct) =>
{
    ExecutionMode.RequireLocal(options);
    await SampleQueueControl.Set(db, id, false, ct);
    return Results.Ok();
});
app.MapPost("/api/jobs/{id}/retry", async (string id, Catalog db, ReadOnlyReview review, CancellationToken ct) =>
{
    if (await db.Jobs.AnyAsync(j => j.Id == id && j.Type == ReadOnlyReview.JobType, ct)) return Results.Ok(await review.Retry(id, ct));
    ExecutionMode.RequireLocal(options);
    await LimitQueue(db);
    var changed = await db.Jobs.Where(x => x.Id == id && (x.Status == "failed" || x.Status == "cancelled")).ExecuteUpdateAsync(x => x.SetProperty(j => j.Status, "queued").SetProperty(j => j.CancelRequested, false));
    if (changed == 0) throw new ArgumentException("Job is not retryable.");
    db.Audit("retry-requested", id); await db.SaveChangesAsync(); return Results.Ok();
});
app.MapPost("/api/copy/preview", async (CopyRequest request, Catalog db, IQBitCopyGuard guard, CancellationToken ct) =>
{
    if (storage.Root(request.TargetRootId).Role != "library") throw new ArgumentException("Choose a library destination.");
    var copy = await db.Copies.SingleAsync(x => x.Id == request.SourceCopyId);
    await CatalogPromotionLedger.RefuseArchiveOrCopy(db,copy.AssetId,ct);
    if (await db.DerivedAssets.AnyAsync(x => x.OutputAssetId == copy.AssetId && (x.Kind == "stream-copy-sample" || x.Kind == "video-encode-sample"), ct)) throw new ArgumentException("Samples cannot be promoted to library or archive copies.");
    if (copy.Role is not ("source" or "library")) throw new ArgumentException("An online source or library copy is required.");
    var asset = await db.Assets.SingleAsync(x => x.Id == copy.AssetId);
    var edition = await db.Editions.SingleAsync(x => x.Id == asset.EditionId);
    var title = await db.Titles.SingleAsync(x => x.Id == edition.TitleId);
    var path = string.IsNullOrWhiteSpace(request.TargetPath) ? Naming.Plex(title, edition, asset) : request.TargetPath;
    Storage.Components(path);
    if (await db.Copies.AnyAsync(x => x.RootId == request.TargetRootId && x.RelativePath.ToUpper() == path.ToUpper())) throw new IOException("The catalog already records a copy at this destination, possibly offline. Choose a new path.");
    if (storage.Exists(request.TargetRootId, path)) throw new IOException("Destination collision. Choose a different path.");
    var completion = await guard.CheckAsync(copy, null, ct);
    var fingerprint = storage.Observe(copy.RootId, copy.RelativePath);
    var plan = new CopyPlan(copy.Id, request.TargetRootId, path, fingerprint.Bytes, fingerprint.Ticks, SourceIdentity: fingerprint.Identity, QBitRevision: completion.ConfigurationRevision);
    var job = new Operation { Type = "copy", Status = "draft", Payload = JobRunner.Encode(plan) };
    db.Jobs.Add(job); db.Audit("copy-preview", job.Id); await db.SaveChangesAsync();
    return Results.Ok(new { job, plan, sourcePath = copy.RelativePath, completion, freeBytes = storage.FreeBytes(request.TargetRootId) });
});
app.MapPost("/api/copy/{id}/commit", async (string id, Catalog db) =>
{
    ExecutionMode.RequireLocal(options);
    await LimitQueue(db);
    var updated = await db.Jobs.Where(x => x.Id == id && x.Type == "copy" && x.Status == "draft").ExecuteUpdateAsync(x => x.SetProperty(j => j.Status, "queued"));
    if (updated != 1) throw new ArgumentException("Preview has already been committed or is unavailable.");
    db.Audit("copy-approved", id); await db.SaveChangesAsync(); return Results.Ok();
});
app.MapPost("/api/metadata/preview", async (MetadataPlan plan, Catalog db) => Results.Ok(await MetadataPreviews.Create(plan with { Provenance = null }, db)));
app.MapGet("/api/metadata/providers", (MetadataProviders providers) => providers.Statuses);
app.MapPost("/api/metadata/search", async (MetadataSearchRequest request, Catalog db, MetadataProviders providers, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Query) || request.Query.Length > 200) throw new ArgumentException("Enter a search query of 1–200 characters.");
    var title = await db.Titles.SingleAsync(x => x.Id == request.TitleId, ct);
    var provider = providers.Get(request.ProviderId);
    return Results.Ok(new { provider = provider.Status, candidates = await provider.SearchAsync(request.Query, title.Kind, ct) });
});
app.MapPost("/api/metadata/match/preview", async (MatchRequest request, Catalog db, MetadataProviders providers, CancellationToken ct) =>
{
    var title = await db.Titles.SingleAsync(x => x.Id == request.TitleId, ct);
    return Results.Ok(await MetadataPreviews.Create(await providers.Match(title, request, ct), db));
});
app.MapGet("/api/integrations/qbit", (QBitIntegration qbit, CancellationToken ct) => qbit.Status(ct));
app.MapPut("/api/integrations/qbit", async (QBitConfiguration configuration, QBitIntegration qbit, CancellationToken ct) => { await qbit.Save(configuration, ct); return Results.Ok(await qbit.Status(ct)); });
app.MapPost("/api/integrations/qbit/refresh", async (QBitIntegration qbit, CancellationToken ct) => Results.Ok(await qbit.Refresh(ct)));
app.MapPost("/api/metadata/{id}/commit", async (string id, Catalog db) =>
{
    await using var transaction = await db.Database.BeginTransactionAsync();
    var job = await db.Jobs.SingleAsync(x => x.Id == id && x.Type == "metadata");
    if (job.Status != "draft") throw new ArgumentException("Preview already committed.");
    foreach (var change in JobRunner.Decode<MetadataPlan>(job.Payload).Changes)
    {
        var title = await db.Titles.SingleAsync(x => x.Id == change.TitleId); var updated = Metadata.Apply(title, change);
        db.Entry(title).CurrentValues.SetValues(updated);
    }
    job.Status = "completed"; db.Audit("metadata-approved", job.Payload); await db.SaveChangesAsync(); await transaction.CommitAsync(); return Results.Ok();
});
app.MapPost("/api/nfo/import-preview", async (NfoRequest request, Catalog db) =>
{
    var title = await db.Titles.SingleAsync(x => x.Id == request.TitleId);
    var xml = Metadata.ReadNfo(request.Xml ?? throw new ArgumentException("NFO XML is required."));
    var fields = new Dictionary<string, FieldEdit>();
    foreach (var field in Metadata.Fields)
    {
        var element = xml.Root!.Element(field == "name" ? "title" : field);
        fields[field] = element == null ? new("leave", null) : new(string.IsNullOrWhiteSpace(element.Value) ? "clear" : "set", element.Value);
    }
    return Results.Ok(new MetadataChange(title.Id, title.Revision, fields, JobRunner.Decode<string[]>(title.LockedFields)));
});
app.MapPost("/api/nfo/export", async (NfoRequest request, Catalog db) =>
{
    var title = await db.Titles.SingleAsync(x => x.Id == request.TitleId);
    var edition = request.EditionId is { } editionId ? await db.Editions.SingleAsync(x => x.Id == editionId && x.TitleId == title.Id) : await db.Editions.FirstAsync(x => x.TitleId == title.Id);
    return Results.Text(Metadata.ExportNfo(title, edition, request.Xml), "application/xml");
});
app.MapPost("/api/discs/preview", async (DiscRequest request, Catalog db) =>
{
    if (request.CopyIds.Length is < 1 or > 1000) throw new ArgumentException("Choose 1–1000 copies.");
    var entries = new List<ManifestEntry>();
    foreach (var id in request.CopyIds.Distinct())
    {
        var copy = await db.Copies.SingleAsync(x => x.Id == id);
        await CatalogPromotionLedger.RefuseArchiveOrCopy(db,copy.AssetId);
        if (copy.Role != "library" || copy.Sha256 == null || copy.State == "offline") throw new ArgumentException("Disc plans require verified library copies.");
        if (storage.Observe(copy.RootId, copy.RelativePath) != new FileObservation(copy.Bytes, copy.ModifiedTicks, copy.FileIdentity ?? "")) throw new IOException("Library file changed; verify a fresh copy first.");
        entries.Add(new(copy.AssetId, copy.Id, copy.RelativePath, copy.Bytes, copy.Sha256));
    }
    if (entries.Select(x => x.AssetId).Distinct().Count() != entries.Count || entries.Select(x => x.Path.ToUpperInvariant()).Distinct().Count() != entries.Count) throw new ArgumentException("Select one distinct copy and path per asset.");
    var bins = Packing.Pack(entries, request.CapacityBytes, request.ReserveBytes);
    var plan = new DiscPlan(request.CapacityBytes, request.ReserveBytes, bins);
    var job = new Operation { Type = "disc-plan", Status = "draft", Payload = JobRunner.Encode(plan) }; db.Jobs.Add(job); await db.SaveChangesAsync();
    return Results.Ok(new { job, plan });
});
app.MapPost("/api/discs/{id}/commit", async (string id, Catalog db) =>
{
    await using var tx = await db.Database.BeginTransactionAsync();
    var job = await db.Jobs.SingleAsync(x => x.Id == id && x.Type == "disc-plan");
    if (job.Status != "draft") throw new ArgumentException("Plan already committed.");
    var plan = JobRunner.Decode<DiscPlan>(job.Payload);
    foreach (var entry in plan.Bins.SelectMany(x => x))
    {
        var copy = await db.Copies.SingleAsync(x => x.Id == entry.CopyId);
        await CatalogPromotionLedger.RefuseArchiveOrCopy(db,copy.AssetId);
        if (copy.Sha256 != entry.Sha256 || storage.Observe(copy.RootId, copy.RelativePath) != new FileObservation(copy.Bytes, copy.ModifiedTicks, copy.FileIdentity ?? "")) throw new IOException("Disc preview is stale; create a new preview.");
    }
    var number = await db.Discs.CountAsync();
    foreach (var bin in plan.Bins) db.Discs.Add(new() { Label = $"LIB-{++number:0000}", CapacityBytes = plan.CapacityBytes, ReserveBytes = plan.ReserveBytes, Manifest = JobRunner.Encode(bin) });
    job.Status = "completed"; db.Audit("disc-plan-approved", job.Id); await db.SaveChangesAsync(); await tx.CommitAsync(); return Results.Ok();
});
app.MapGet("/api/discs", async (Catalog db) => await db.Discs.OrderByDescending(x => x.CreatedUtc).ToListAsync());
app.MapGet("/api/discs/{id}/manifest", async (string id, Catalog db) =>
{
    var disc = await db.Discs.SingleAsync(x => x.Id == id);
    return Results.File(System.Text.Encoding.UTF8.GetBytes(JobRunner.Encode(new { version = 1, disc.Id, disc.Label, disc.CapacityBytes, disc.ReserveBytes, files = JobRunner.Decode<ManifestEntry[]>(disc.Manifest) })), "application/json", disc.Label + ".json");
});
app.MapPost("/api/discs/{id}/stage", async (string id, RootRequest request, Catalog db) =>
{
    if (storage.Root(request.RootId).Role != "staging") throw new ArgumentException("Choose a staging root.");
    if (!await db.Discs.AnyAsync(x => x.Id == id)) throw new ArgumentException("Unknown disc.");
    await LimitQueue(db); var job = new Operation { Type = "disc-stage", Payload = JobRunner.Encode(new DiscJob(id, request.RootId, BackupDomain.Digest((await db.Discs.SingleAsync(x => x.Id == id)).Manifest))) }; db.Jobs.Add(job); await db.SaveChangesAsync(); return Results.Ok(job);
});
app.MapPost("/api/discs/{id}/written", async (string id, Catalog db) =>
{
    await using var tx = await db.Database.BeginTransactionAsync();
    var disc = await db.Discs.SingleAsync(x => x.Id == id);
    if (disc.Status != "planned") throw new ArgumentException("Only planned discs can be reported written.");
    disc.Status = "reported-written";
    foreach (var entry in JobRunner.Decode<ManifestEntry[]>(disc.Manifest)) db.Copies.Add(new() { AssetId = entry.AssetId, RootId = "disc:" + disc.Id, RelativePath = entry.Path, Role = "disc", State = "reported-written", Bytes = entry.Bytes, Sha256 = entry.Sha256, DiscId = disc.Id });
    db.Audit("disc-reported-written", id); await db.SaveChangesAsync(); await tx.CommitAsync(); return Results.Ok();
});
app.MapPost("/api/discs/{id}/verify", async (string id, RootRequest request, Catalog db) =>
{
    if (storage.Root(request.RootId).Role != "disc") throw new ArgumentException("Choose a read-only disc mount.");
    await LimitQueue(db); var job = new Operation { Type = "disc-verify", Payload = JobRunner.Encode(new DiscJob(id, request.RootId, BackupDomain.Digest((await db.Discs.SingleAsync(x => x.Id == id)).Manifest))) }; db.Jobs.Add(job); await db.SaveChangesAsync(); return Results.Ok(job);
});
app.MapGet("/api/export", async (Catalog db) =>
{
    await using var transaction = await db.Database.BeginTransactionAsync();
    var bytes = System.Text.Encoding.UTF8.GetBytes(JobRunner.Encode(new { schemaVersion = CatalogSchema.Version, exportedUtc = DateTime.UtcNow, titles = await db.Titles.ToListAsync(), editions = await db.Editions.ToListAsync(), assets = await db.Assets.ToListAsync(), copies = await db.Copies.ToListAsync(), jobs = await db.Jobs.ToListAsync(), discs = await db.Discs.ToListAsync(), history = await db.History.ToListAsync(), settings = await db.Settings.ToListAsync(), integrations = await db.Integrations.ToListAsync(), derivedAssets = await db.DerivedAssets.ToListAsync(), processingLeases = await db.ProcessingLeases.ToListAsync(), backupSets = await db.Set<BackupSetRecord>().ToListAsync(), physicalDiscs = await db.Set<BackupPhysicalDisc>().ToListAsync(), backupEvidence = await db.Set<BackupEvidence>().ToListAsync() }));
    await transaction.CommitAsync();
    return Results.File(bytes, "application/json", "library-export.json");
});
app.MapGet("/api/backup", async (HttpContext context) =>
{
    var path = Path.Combine(options.DataPath, $"backup-{Guid.NewGuid():N}.db");
    try
    {
        using (var source = new SqliteConnection($"Data Source={databasePath}"))
        using (var target = new SqliteConnection($"Data Source={path}")) { source.Open(); target.Open(); source.BackupDatabase(target); }
        context.Response.ContentType = "application/vnd.sqlite3";
        context.Response.Headers.ContentDisposition = "attachment; filename=library-backup.db";
        await context.Response.SendFileAsync(path);
    }
    finally { File.Delete(path); } // only the generated catalog backup, never a media file
});
app.MapBackups();
app.MapMediaInspection();
app.MapSampleRemux();
app.MapSampleHandoff();
app.MapWorkerQualification();
app.MapPreservation();
app.MapFallbackToFile("index.html");
app.Run();
static async Task LimitQueue(Catalog db)
{
    if (await db.Jobs.CountAsync(x => x.Status == "queued" || x.Status == "running" || x.Status == "paused") >= 100) throw new ArgumentException("Job queue is full (100). Wait for work to finish.");
}
public record RootRequest(string RootId);
public record CopyRequest(long SourceCopyId, string TargetRootId, string? TargetPath);
public record NfoRequest(long TitleId, long? EditionId, string? Xml);
public record DiscRequest(long[] CopyIds, long CapacityBytes, long ReserveBytes);
public record DiscPlan(long CapacityBytes, long ReserveBytes, List<List<ManifestEntry>> Bins);
public partial class Program;
