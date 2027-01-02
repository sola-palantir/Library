using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Library.Manager;
using Microsoft.Data.Sqlite;

// Deliberately independent of the Windows operator Program.Main. Hosted Linux
// Docker runs the actual package API image and actual coordinator/storage code,
// while the Windows hosted gate executes the real packaged executables.
if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Hosted Docker lifecycle qualification requires Linux.");
if (args.Length != 5) throw new ArgumentException("Usage: <baseline directory> <baseline manifest sha256> <candidate directory> <candidate manifest sha256> <fresh evidence directory>");
var baseline = Path.GetFullPath(args[0]); var candidate = Path.GetFullPath(args[2]);
var baselineHash = args[1]; var candidateHash = args[3];
var a = Bundle.Verify(baseline, baselineHash); var b = Bundle.Verify(candidate, candidateHash);
if (a.Version == b.Version || a.ImageId == b.ImageId || a.CatalogSchema > b.CatalogSchema)
    throw new InvalidDataException("Qualification requires distinct compatible baseline and candidate release images.");
var evidence = Path.GetFullPath(args[4]);
if (Directory.Exists(evidence) || File.Exists(evidence)) throw new IOException("Use a fresh evidence directory.");
Directory.CreateDirectory(evidence);
var checks = new List<string>();
var owned = new List<Installation>();
var primaryPort = FreePort();
int restoredPort;
do { restoredPort = FreePort(); } while (restoredPort == primaryPort);
using var primary = new StateStore(Path.Combine(evidence, "installation"), true, primaryPort);
owned.Add(primary.Installation);
using var restored = new StateStore(Path.Combine(evidence, "restored"), true, restoredPort);
owned.Add(restored.Installation);
var runtime = new QualificationRuntime(primary.Installation);
var restoreRuntime = new QualificationRuntime(restored.Installation);
using var http = Client(primaryPort);
using var restoreHttp = Client(restoredPort);
var manager = new Coordinator(primary, runtime, TimeSpan.FromSeconds(60), s => Console.WriteLine($"{s.Phase}: {s.Candidate.Version}"));
var restorer = new Coordinator(restored, restoreRuntime);
try
{
    MustThrow<InvalidDataException>(() => manager.Apply(baseline, new string('0', 64)), "Wrong manifest hash rejected before resource creation");
    Check(primary.Read() == null && OwnedContainers(primary.Installation).Length == 0, "No container starts from an untrusted manifest");
    // Actual package A installation, not a stub API.
    manager.Apply(baseline, baselineHash);
    var original = primary.Read()!.Candidate;
    ReadyCheck(runtime, a.Version, a.CatalogSchema);
    Check(http.GetStringAsync("/").GetAwaiter().GetResult().Contains("<html", StringComparison.OrdinalIgnoreCase), "Installed packaged frontend is served");
    var sentinel = "synthetic qualification title";
    using (var response = http.PutAsJsonAsync("/api/settings", Settings(23)).GetAwaiter().GetResult()) response.EnsureSuccessStatusCode();
    // Seed a title into a generated backup from this exact baseline, not a
    // fixture from the candidate schema. Only our fresh, paused test volume is
    // ever mounted writable by the isolated seed container.
    var seedDb = Path.Combine(evidence, "generated-baseline-fixture.db");
    File.WriteAllBytes(seedDb, http.GetByteArrayAsync("/api/backup").GetAwaiter().GetResult());
    using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = seedDb, Pooling = false }.ToString()))
    {
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO Titles (Name, Kind, Year, Plot, Genre, LockedFields, Revision) VALUES ($name, 'movie', 2027, 'invented', 'fixture', '[]', 0)";
        command.Parameters.AddWithValue("$name", sentinel);
        if (command.ExecuteNonQuery() != 1) throw new IOException("Expected one synthetic title.");
        command.CommandText = "PRAGMA journal_mode=DELETE";
        _ = command.ExecuteScalar();
    }
    manager.Stop();
    Check(DockerRuntime.Run("volume", "inspect", "--format", "{{index .Labels \"com.library.install\"}}", original.Volume) == primary.Installation.Id, "Synthetic seed volume ownership verified");
    Check(DockerRuntime.Run("container", "ls", "--filter", $"volume={original.Volume}", "--format", "{{.ID}}").Length == 0, "Synthetic seed volume is offline");
    DockerRuntime.Run("run", "--rm", "--network", "none", "--read-only", "--cap-drop", "ALL", "--security-opt", "no-new-privileges:true",
        "--mount", $"type=volume,src={original.Volume},dst=/data",
        "--mount", $"type=bind,src={seedDb},dst=/fixture.db,readonly",
        "--entrypoint", "/bin/sh", a.ImageId, "-c", "test -f /data/deployment-paused && test ! -e /data/catalog.db-wal && test ! -e /data/catalog.db-shm && test ! -e /data/catalog.db-journal && cat /fixture.db > /data/catalog.db");
    manager.Start();
    DataCheck(http, sentinel, 23);
    var journal = Path.Combine(primary.Home, "worker-state", "qualification-journal.json");
    const string journalContents = "{\"synthetic\":true,\"state\":\"never burned\",\"sequence\":1}";
    File.WriteAllText(journal, journalContents);
    runtime.Pause();
    using (var blocked = http.PutAsJsonAsync("/api/settings", Settings(99)).GetAwaiter().GetResult())
        Check(blocked.StatusCode == HttpStatusCode.ServiceUnavailable, "Paused API refuses catalog mutation");
    manager.Start();
    manager.Backup();
    var firstBackup = primary.Read()!.Backup!;
    Check(File.Exists(Path.Combine(primary.Home, "backups", firstBackup, "restore-point.json")), "Verified independent snapshot exists");
    manager.Stop();
    manager.Start();
    DataCheck(http, sentinel, 23);

    // Crash boundaries across all journal phases are already exercised by
    // DeploymentTests. Use one real pre-resume failure here to avoid staging
    // a redundant multi-hundred-MB release copy on hosted runners.
    // Inject an unhealthy observation at the actual image startup boundary.
    // Docker and API are real; only the coordinator's readiness observation is
    // replaced, allowing deterministic validation without corrupting an image.
    var unhealthy = new Coordinator(primary, runtime, TimeSpan.FromSeconds(60), s =>
    {
        if (s.Phase == "BackedUp") runtime.BadHealthVersion = b.Version;
    });
    MustThrow<InvalidDataException>(() => unhealthy.Apply(candidate, candidateHash), "Candidate health identity fault rejects activation");
    Check(primary.Read()!.Phase == "BackedUp", "Failed health leaves pre-resume recovery boundary");
    var rejected = runtime.ActualStatus();
    Check(rejected.Version == b.Version && rejected.Paused, "Failed candidate remains physically paused");
    runtime.BadHealthVersion = null;
    manager.Recover();
    Check(primary.Read()!.Candidate == original, "Failed health recovers exact previous release");
    DataCheck(http, sentinel, 23);

    manager.Apply(candidate, candidateHash);
    var ready = primary.Read()!;
    Check(ready.Phase == "Ready" && ready.Previous == original && ready.Candidate.Volume != original.Volume, "Version upgrade switches to a separate candidate volume");
    ReadyCheck(runtime, b.Version, b.CatalogSchema);
    DataCheck(http, sentinel, 23);
    Check(File.ReadAllText(journal) == journalContents, "Native journal remains byte-for-byte intact");
    MustThrow<IOException>(() => manager.Rollback(), "Rollback after ResumeIntent is refused");
    manager.Backup();
    ready = primary.Read()!;
    Check(File.Exists(Path.Combine(primary.Home, "backups", ready.Backup!, "restore-point.json")), "Current release creates its own verified snapshot");
    // Prove restore from this snapshot does not copy later mutations.
    using (var response = http.PutAsJsonAsync("/api/settings", Settings(31)).GetAwaiter().GetResult()) response.EnsureSuccessStatusCode();
    restorer.Restore(primary, ready.Backup!);
    var restoreState = restored.Read()!;
    Check(restoreState.Phase == "RestoredPendingReview" && OwnedContainers(restored.Installation).Length == 0, "Offline restore creates a new catalog but starts no service");
    Check(File.ReadAllText(Path.Combine(restored.Home, "restored-state", "worker-state", "qualification-journal.json")) == journalContents, "Restored native journal is quarantined byte-for-byte");
    Check(!File.Exists(Path.Combine(restored.Home, "worker-state", "qualification-journal.json")), "Restored native journal never activates");
    MustThrow<IOException>(() => restorer.Start(), "Unreviewed restored catalog cannot start");
    MustThrow<IOException>(() => restorer.ApproveRestore(new string('0', 64)), "Incorrect restore-review hash rejected");
    restorer.ApproveRestore(Bundle.HashFile(Path.Combine(restored.Home, "restore-review.json")));
    ReadyCheck(restoreRuntime, b.Version, b.CatalogSchema);
    DataCheck(restoreHttp, sentinel, 23);
    DataCheck(http, sentinel, 31);
    Check(restored.Read()!.Candidate.Volume != primary.Read()!.Candidate.Volume, "Restored catalog remains independent of running installation");
}
catch (Exception e)
{
    File.WriteAllText(Path.Combine(evidence, "failure.txt"), e.ToString());
    throw;
}
finally
{
    // Only randomly named installations created above; never stop unrelated
    // resources, delete volumes, or touch media. Hosted runners are ephemeral.
    runtime.BadHealthVersion = null;
    var cleanupErrors = new List<string>();
    foreach (var install in owned)
    {
        string[] containers;
        try { containers = OwnedContainers(install); }
        catch (Exception error) { cleanupErrors.Add(error.ToString()); continue; }
        foreach (var container in containers)
        {
            try
            {
                var log = DockerRuntime.Run("logs", "--tail", "100", container);
                File.WriteAllText(Path.Combine(evidence, container + ".log"), log);
            }
            catch (Exception error) { cleanupErrors.Add(error.ToString()); }
            try { DockerRuntime.Run("stop", "--time", "30", container); }
            catch (Exception error) { cleanupErrors.Add(error.ToString()); }
        }
    }
    if (cleanupErrors.Count > 0) File.WriteAllLines(Path.Combine(evidence, "cleanup-errors.txt"), cleanupErrors);
    if (!File.Exists(Path.Combine(evidence, "failure.txt")) && cleanupErrors.Count > 0)
        throw new IOException("Failed to stop one or more owned qualification containers; inspect evidence.");
}
File.WriteAllText(Path.Combine(evidence, "result.json"), JsonSerializer.Serialize(new
{
    baseline = a.Version, candidate = b.Version, baselineManifestSha256 = baselineHash, candidateManifestSha256 = candidateHash,
    baselineSchema = a.CatalogSchema, candidateSchema = b.CatalogSchema, migration = a.CatalogSchema < b.CatalogSchema,
    passed = checks, hostedLinuxActualDocker = true, windowsOperatorRuntime = false, production = false, mediaTouched = false
}, Bundle.Json));
Console.WriteLine($"Packaged lifecycle passed {checks.Count} checks.");

void Check(bool condition, string name)
{
    if (!condition) throw new IOException(name);
    checks.Add(name); Console.WriteLine("PASS " + name);
}
void MustThrow<T>(Action action, string name) where T : Exception
{
    try { action(); } catch (T) { Check(true, name); return; }
    throw new IOException("Expected failure: " + name);
}
void ReadyCheck(QualificationRuntime r, string version, int schema)
{
    var result = r.Status();
    Check(result.ReadyState && result.Version == version && result.CatalogSchema == schema && !result.Paused && !result.Production && !result.Pairing && result.Backend == "windows-worker" && result.ActiveJobs == 0,
        $"Packaged API readiness, identity, catalog schema and disabled production verified ({version})");
}
void DataCheck(HttpClient client, string title, int days)
{
    using var export = JsonDocument.Parse(client.GetStringAsync("/api/export").GetAwaiter().GetResult());
    var root = export.RootElement;
    Check(root.GetProperty("titles").EnumerateArray().Count(t => t.GetProperty("name").GetString() == title) == 1, "Synthetic title survives unchanged");
    Check(root.GetProperty("settings")[0].GetProperty("seedRetentionDays").GetInt32() == days, $"Synthetic settings retained ({days} days)");
    Check(root.GetProperty("history").EnumerateArray().Any(h => h.GetProperty("action").GetString() == "settings"), "Existing audit history retained");
}
static HttpClient Client(int port) => new() { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(30) };
static object Settings(int days) => new { id = "preferences", seedRetentionDays = days, discCapacityBytes = 50000000000L, discReserveBytes = 1000000000L };
static string[] OwnedContainers(Installation install) => DockerRuntime.Run("container", "ls", "--all", "--filter", $"label=com.library.install={install.Id}", "--format", "{{.Names}}").Split('\n', StringSplitOptions.RemoveEmptyEntries);
static int FreePort()
{
    var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    try { return ((IPEndPoint)listener.LocalEndpoint).Port; } finally { listener.Stop(); }
}

sealed class QualificationRuntime(Installation installation) : IRuntime
{
    readonly DockerRuntime actual = new(installation);
    public string? BadHealthVersion { get; set; }
    public void Load(string bundle, Manifest manifest)
    {
        // Linux-only test adapter: Windows executable version checks are done by
        // the separate Windows hosted gate, not silently skipped in production.
        DockerRuntime.Run("load", "--input", Path.Combine(bundle, manifest.ImageFile));
        if (DockerRuntime.Run("image", "inspect", "--format", "{{.Id}}", manifest.ImageId) != manifest.ImageId)
            throw new IOException("Loaded packaged image identity mismatch.");
        using var document = JsonDocument.Parse(DockerRuntime.Run("run", "--rm", "--network", "none", "--read-only", "--cap-drop", "ALL",
            "--security-opt", "no-new-privileges:true", manifest.ImageId, "--deployment", "version"));
        var v = document.RootElement;
        if (v.GetProperty("version").GetString() != manifest.Version || v.GetProperty("catalogSchema").GetInt32() != manifest.CatalogSchema ||
            v.GetProperty("protocol").GetInt32() != manifest.Protocol || v.GetProperty("mode").GetString() != manifest.Mode)
            throw new InvalidDataException("Packaged API version/manifest mismatch.");
    }
    public void CreateVolume(string name) => actual.CreateVolume(name);
    public void Start(Release release) => actual.Start(release);
    public void Stop(Release release) => actual.Stop(release);
    public SnapshotReceipt Snapshot(Release source, Release target, string? expectedHash = null, string? sourceOwner = null) => actual.Snapshot(source, target, expectedHash, sourceOwner);
    // Forward the real owned-volume preflight. The default IRuntime
    // implementation calls live Status(), which cannot observe the
    // intentionally stopped baseline before a legitimate managed Start.
    public void VerifyMaintenancePreflight(Release release, bool allowStopped = false)
    {
        actual.VerifyMaintenancePreflight(release, allowStopped);
        if (release.Version == BadHealthVersion)
            throw new InvalidDataException("Injected invalid readiness identity.");
    }
    public Ready ActualStatus() => actual.Status();
    public Ready Status()
    {
        var status = ActualStatus();
        return status.Version == BadHealthVersion ? status with { Version = "injected-invalid-readiness" } : status;
    }
    public void Pause() => actual.Pause();
    public void Resume() => actual.Resume();
}
