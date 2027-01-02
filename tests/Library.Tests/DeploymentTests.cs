using System.Text.Json;
using Library.Api;
using Library.Execution;
using Library.Manager;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Library.Tests;

public sealed class DeploymentTests
{
    static string NewDirectory() { var p = Path.Combine(Path.GetTempPath(), "library-deploy-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(p); return p; }
    static (string Path, string Hash) BundleFixture(string version = "0.2.0-preview.1",int schema=6)
    {
        var path = NewDirectory(); var files = new List<Artifact>();
        foreach (var name in new[] { "image.tar", "companion/Library.Companion.exe", "manager/Library.Manager.exe" })
        { var file = Path.Combine(path, name); Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, "synthetic-" + version + name); files.Add(new(name, new FileInfo(file).Length, Bundle.HashFile(file))); }
        File.WriteAllText(Path.Combine(path, "release.json"), JsonSerializer.Serialize(new Manifest(1, version, 1, 1, schema, "catalog-only", "sha256:" + new string('a', 64), "image.tar", false, files.ToArray()), Bundle.Json));
        return (path, Bundle.HashFile(Path.Combine(path, "release.json")));
    }
    static StateStore Store() => new(Path.Combine(NewDirectory(), "install"), true, 5190);
    sealed class Runtime : IRuntime
    {
        public bool Paused = true, BadHealth, BackupFails, ResumeFails, PauseRefused;
        public int Active, Snapshots, ResumeCount, Starts, Loads, Stops, Pauses;
        public int? Promotions=0;
        public Release? Current;
        public HashSet<string> Volumes = [];
        public void Load(string path, Manifest m) { Loads++; }
        public void CreateVolume(string name) { if (!Volumes.Add(name)) throw new IOException("collision"); }
        public void Start(Release release) { Current = release; Paused = true; Starts++; }
        public void Stop(Release release) { Stops++; }
        public SnapshotReceipt Snapshot(Release source, Release target, string? expectedHash = null, string? sourceOwner = null)
        { if (BackupFails) throw new IOException("backup failed"); Snapshots++; return new(source.Schema, new string('b', 64), 100); }
        public Ready Status() => new(!BadHealth, Current!.Version, 1, 1, Current.Schema, "catalog-only", Paused, Active, false, false, "windows-worker",
            Current.Schema<7?null:Promotions);
        public void Pause() {if(PauseRefused)throw new IOException("promotion won quiesce race");Pauses++;Paused=true;}
        public void Resume() { ResumeCount++; if (ResumeFails) throw new IOException("response lost"); Paused = false; }
    }
    [Fact] public void InstallAndUpdateKeepPreviousAndVerifiedSnapshot()
    {
        using var s = Store(); var r = new Runtime(); var c = new Coordinator(s, r, TimeSpan.Zero);
        var a = BundleFixture(); c.Apply(a.Path, a.Hash); var original = s.Read()!.Candidate;
        File.WriteAllText(Path.Combine(s.Home, "worker-state", "journal.json"), "retained history");
        var b = BundleFixture("0.2.0-preview.2"); c.Apply(b.Path, b.Hash);
        Assert.Equal("Ready", s.Read()!.Phase); Assert.Equal(original, s.Read()!.Previous); Assert.Equal(2, r.Snapshots);
        Assert.Equal(3, r.Volumes.Count); Assert.False(r.Paused);
        Assert.Equal("retained history", File.ReadAllText(Path.Combine(s.Home, "backups", s.Read()!.Backup!, "worker-state", "journal.json")));
        Assert.Throws<IOException>(() => c.Rollback());
    }
    [Theory] [InlineData("Protocol")] [InlineData("Schema")] [InlineData("Mode")]
    public void IncompatibleReleaseRejectedBeforeExecution(string field)
    {
        var a = BundleFixture(); var m = Bundle.Read(a.Path, a.Hash);
        m = field switch { "Protocol" => m with { Protocol = 2 }, "Schema" => m with { CatalogSchema = 8 }, _ => m with { Mode = "production" } };
        Assert.Throws<InvalidDataException>(() => Bundle.Validate(m));
    }
    [Fact] public void PartialArtifactAndUntrustedManifestCannotBeStaged()
    {
        var a = BundleFixture(); Assert.Throws<InvalidDataException>(() => Bundle.Read(a.Path, new string('0', 64)));
        File.WriteAllText(Path.Combine(a.Path, "image.tar"), "truncated");
        Assert.Throws<InvalidDataException>(() => Bundle.Stage(a.Path, a.Hash, Path.Combine(NewDirectory(), "candidate")));
    }
    [Fact] public void BundleTraversalAndCaseCollisionAreRejected()
    {
        var a = BundleFixture(); var m = Bundle.Read(a.Path, a.Hash);
        Assert.Throws<InvalidDataException>(() => Bundle.Validate(m with { Files = [.. m.Files, m.Files[0] with { Path = "../outside" }] }));
        Assert.Throws<InvalidDataException>(() => Bundle.Validate(m with { Files = [.. m.Files, m.Files[0] with { Path = "IMAGE.TAR" }] }));
    }
    [Fact] public void ActiveWorkPreventsStopBackupOrResume()
    {
        using var s = Store(); var r = new Runtime(); var c = new Coordinator(s, r, TimeSpan.Zero); var a = BundleFixture(); c.Apply(a.Path, a.Hash);
        r.Active = 1; var b = BundleFixture("0.2.0-preview.2"); Assert.Throws<IOException>(() => c.Apply(b.Path, b.Hash));
        Assert.True(r.Paused); Assert.Equal(0, r.Snapshots); Assert.Equal(1, r.ResumeCount);
    }
    [Theory]
    [InlineData("apply",1)]
    [InlineData("backup",1)]
    [InlineData("stop",1)]
    [InlineData("start",1)]
    [InlineData("apply",null)]
    [InlineData("backup",null)]
    [InlineData("stop",null)]
    [InlineData("start",null)]
    public void SchemaSevenUnresolvedOrMissingPromotionReadinessRefusesBeforeAnyMutation(string operation,int? count)
    {
        using var store=Store();var runtime=new Runtime();var coordinator=new Coordinator(store,runtime,TimeSpan.Zero);
        var initial=BundleFixture(schema:7);coordinator.Apply(initial.Path,initial.Hash);
        var state=store.Read();var before=Directory.GetFileSystemEntries(store.Home,"*",SearchOption.AllDirectories).Order().ToArray();
        int loads=runtime.Loads,volumes=runtime.Volumes.Count,pauses=runtime.Pauses,stops=runtime.Stops,starts=runtime.Starts,resumes=runtime.ResumeCount;
        runtime.Promotions=count;
        var next=BundleFixture("0.2.0-preview.2",schema:7);
        Action task=operation switch{"apply"=>()=>coordinator.Apply(next.Path,next.Hash),"backup"=>coordinator.Backup,
            "stop"=>coordinator.Stop,"start"=>()=>coordinator.Start(),_=>throw new InvalidOperationException()};
        Assert.Throws<InvalidDataException>(task);
        Assert.Equal(state,store.Read());Assert.Equal(before,Directory.GetFileSystemEntries(store.Home,"*",SearchOption.AllDirectories).Order().ToArray());
        Assert.Equal((loads,volumes,pauses,stops,starts,resumes),(runtime.Loads,runtime.Volumes.Count,runtime.Pauses,runtime.Stops,runtime.Starts,runtime.ResumeCount));
        Assert.False(runtime.Paused);
    }
    [Theory]
    [InlineData("apply")]
    [InlineData("backup")]
    public void PromotionWinningQuiesceRaceRefusesBeforePreparedOrResourceCreation(string operation)
    {
        using var store=Store();var runtime=new Runtime();var coordinator=new Coordinator(store,runtime,TimeSpan.Zero);
        var initial=BundleFixture(schema:7);coordinator.Apply(initial.Path,initial.Hash);
        var state=store.Read();var before=Directory.GetFileSystemEntries(store.Home,"*",SearchOption.AllDirectories).Order().ToArray();
        runtime.PauseRefused=true;var next=BundleFixture("0.2.0-preview.2",schema:7);
        Assert.Throws<IOException>(()=>{if(operation=="apply")coordinator.Apply(next.Path,next.Hash);else coordinator.Backup();});
        Assert.Equal(state,store.Read());Assert.Equal(before,Directory.GetFileSystemEntries(store.Home,"*",SearchOption.AllDirectories).Order().ToArray());
        Assert.Equal(1,runtime.Loads);Assert.Single(runtime.Volumes);Assert.Equal(0,runtime.Stops);Assert.False(runtime.Paused);
    }
    [Theory]
    [InlineData("{}",6,null)]
    [InlineData("{\"unresolvedPromotions\":0}",7,0)]
    [InlineData("{\"unresolvedPromotions\":3}",7,3)]
    public void ExactPromotionReadinessLegacyFallbackAndCurrentCount(string json,int schema,int? count)
    {using var document=JsonDocument.Parse(json);Assert.Equal(count,DockerRuntime.ReadPromotionCount(document.RootElement,schema));}
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"unresolvedPromotions\":-1}")]
    [InlineData("{\"unresolvedPromotions\":null}")]
    [InlineData("{\"unresolvedPromotions\":\"0\"}")]
    [InlineData("{\"unresolvedPromotions\":0,\"unresolvedPromotions\":1}")]
    public void CurrentPromotionReadinessMustBeExactNonnegativeInteger(string json)
    {using var document=JsonDocument.Parse(json);Assert.Throws<InvalidDataException>(()=>DockerRuntime.ReadPromotionCount(document.RootElement,7));}
    [Fact] public async Task OrdinaryRunningJobRemainsDrainableButDamagedHistoricalPromotionRefusesBeforePause()
    {
        var root=NewDirectory();var options=new LibraryOptions{DataPath=root};
        var dbOptions=new DbContextOptionsBuilder<Catalog>().UseSqlite(new SqliteConnectionStringBuilder{
            DataSource=Path.Combine(root,"catalog.db"),Pooling=false}.ToString()).Options;
        using(var db=new Catalog(dbOptions))
        {
            CatalogSchema.Initialize(db);
            db.Jobs.Add(new Operation{Status="running"});db.SaveChanges();
            Assert.Equal(0,await Deployment.UnresolvedPromotions(db));
            await Deployment.Quiesce(db,options);Assert.True(Deployment.Paused(options)); // ordinary job drains normally
            File.Delete(Deployment.Marker(options));db.Jobs.Single().Status="completed";db.SaveChanges();
            var title=new Title{Name="invented damaged historical row"};db.Titles.Add(title);db.SaveChanges();
            var edition=new Edition{TitleId=title.Id};db.Editions.Add(edition);db.SaveChanges();
            var asset=new Asset{EditionId=edition.Id,FileName="invented.mkv"};db.Assets.Add(asset);db.SaveChanges();
            var copy=new PhysicalCopy{AssetId=asset.Id,RootId="invented",RelativePath=asset.FileName};db.Copies.Add(copy);db.SaveChanges();
            // Matching identifiers alone must never synthesize a terminal
            // promotion: these deliberately lack canonical signed history.
            var row=new CatalogPromotionRecord{PromotionId="invented",SourceAssetId=asset.Id,SourceCopyId=copy.Id,
                HistorySha256="invented",PlanSha256="invented",CandidateReceiptSha256="invented",LibraryRootId="target",
                Destination="invented.mkv",ProvisionAuthoritySha256="invented",ReviewAccessRequestSha256="invented",LocalEvidenceSha256="invented"};
            db.CatalogPromotions.Add(row);db.SaveChanges();
            db.CatalogPromotionNativeAdmissions.Add(new(){PromotionId=row.PromotionId,Status="cancelled-before-start",
                PlanSha256=row.PlanSha256,AuthoritySha256=row.ProvisionAuthoritySha256!,RequestSha256="invented",RequestJson="{}",ReceiptJson="{}"});
            db.SaveChanges();
            Assert.Throws<InvalidDataException>(()=>PromotionMaintenanceIntegrity.Validate(db));
            await Assert.ThrowsAsync<InvalidDataException>(()=>Deployment.Quiesce(db,options));
            Assert.False(Deployment.Paused(options));
        }
        SqliteConnection.ClearAllPools();
        Assert.Throws<InvalidDataException>(()=>Deployment.OfflinePromotionReadiness(root));
        Deployment.Pause(options);var target=NewDirectory();
        Assert.Throws<InvalidDataException>(()=>Deployment.Snapshot(root,target));Assert.Empty(Directory.GetFileSystemEntries(target));
    }
    [Fact] public void BackupFailureRetainsOriginalAndRecoverNeverUsesPartialCopy()
    {
        using var s = Store(); var r = new Runtime(); var c = new Coordinator(s, r, TimeSpan.Zero); var a = BundleFixture(); c.Apply(a.Path, a.Hash); var original = s.Read()!.Candidate;
        r.BackupFails = true; var b = BundleFixture("0.2.0-preview.2"); Assert.Throws<IOException>(() => c.Apply(b.Path, b.Hash));
        Assert.Equal("LocalBackup", s.Read()!.Phase); c.Recover(); Assert.Equal(original, s.Read()!.Candidate); Assert.Equal("Ready", s.Read()!.Phase);
    }
    [Fact] public void FailedHealthNeverResumesCandidate()
    {
        using var s = Store(); var r = new Runtime(); var c = new Coordinator(s, r, TimeSpan.Zero); var a = BundleFixture(); c.Apply(a.Path, a.Hash);
        var b = BundleFixture("0.2.0-preview.2");
        var update = new Coordinator(s, r, TimeSpan.Zero, state => { if (state.Phase == "BackedUp") r.BadHealth = true; });
        Assert.Throws<IOException>(() => update.Apply(b.Path, b.Hash)); Assert.Equal(1, r.ResumeCount); Assert.True(r.Paused);
        r.BadHealth = false; c.Recover(); Assert.Equal("0.2.0-preview.1", s.Read()!.Candidate.Version);
    }
    [Theory] [InlineData("Prepared")] [InlineData("Quiesced")] [InlineData("LocalBackup")] [InlineData("BackedUp")] [InlineData("Verified")]
    public void CrashBeforeResumeCanRecoverOldCatalog(string stage)
    {
        using var s = Store(); var r = new Runtime(); var a = BundleFixture(); new Coordinator(s, r, TimeSpan.Zero).Apply(a.Path, a.Hash);
        var old = s.Read()!.Candidate; var b = BundleFixture("0.2.0-preview.2");
        Assert.Throws<IOException>(() => new Coordinator(s, r, TimeSpan.Zero, state => { if (state.Phase == stage) throw new IOException("simulated process exit"); }).Apply(b.Path, b.Hash));
        new Coordinator(s, r, TimeSpan.Zero).Recover(); Assert.Equal(old, s.Read()!.Candidate);
    }
    [Fact] public void LostResumeResponseForcesForwardRecovery()
    {
        using var s = Store(); var r = new Runtime(); var c = new Coordinator(s, r, TimeSpan.Zero); var a = BundleFixture(); c.Apply(a.Path, a.Hash);
        r.ResumeFails = true; var b = BundleFixture("0.2.0-preview.2"); Assert.Throws<IOException>(() => c.Apply(b.Path, b.Hash));
        Assert.Equal("ResumeIntent", s.Read()!.Phase); Assert.Throws<IOException>(() => c.Rollback());
        r.ResumeFails = false; c.Recover(); Assert.Equal("0.2.0-preview.2", s.Read()!.Candidate.Version);
    }
    [Fact] public void TornJournalFailsClosedAndExistingInstallIsNeverAdopted()
    {
        using var s = Store(); Assert.Throws<IOException>(() => new StateStore(s.Home, true));
        File.WriteAllText(Path.Combine(s.Home, "events", "00000001.json"), "{\"partial\":");
        Assert.Throws<JsonException>(() => s.Read());
    }
    [Fact] public void ManualBackupKeepsCurrentReleaseAndCreatesRestorePoint()
    {
        using var s = Store(); var r = new Runtime(); var c = new Coordinator(s, r, TimeSpan.Zero); var a = BundleFixture(); c.Apply(a.Path, a.Hash); var current = s.Read()!.Candidate;
        c.Backup(); Assert.Equal(current, s.Read()!.Candidate); Assert.Equal("Ready", s.Read()!.Phase); Assert.Equal(1, r.Snapshots);
        Assert.True(File.Exists(Path.Combine(s.Home, "backups", s.Read()!.Backup!, "restore-point.json")));
    }
    [Fact] public void ModifiedInstalledArtifactBlocksStart()
    {
        using var s = Store(); var r = new Runtime(); var c = new Coordinator(s, r, TimeSpan.Zero); var a = BundleFixture(); c.Apply(a.Path, a.Hash);
        File.AppendAllText(Path.Combine(s.Home, s.Read()!.Candidate.Directory, "companion", "Library.Companion.exe"), "tampered");
        Assert.Throws<InvalidDataException>(() => c.Start()); Assert.Equal(1, r.Starts);
    }
    [Fact] public void DamagedLocalBackupCannotBeRestored()
    {
        using var source = Store(); var r = new Runtime(); var c = new Coordinator(source, r, TimeSpan.Zero); var a = BundleFixture(); c.Apply(a.Path, a.Hash); c.Backup();
        var backup = source.Read()!.Backup!; File.AppendAllText(Path.Combine(source.Home, "backups", backup, "configuration", "settings.json"), "damage");
        using var target = Store(); var targetRuntime = new Runtime();
        Assert.Throws<IOException>(() => new Coordinator(target, targetRuntime, TimeSpan.Zero).Restore(source, backup)); Assert.Equal(0, targetRuntime.Starts);
    }
    [Fact] public void CompetingManagerCannotTakeInstallationLease()
    {
        using var s = Store(); Assert.Throws<IOException>(() => new StateStore(s.Home));
    }
    [Fact] public void ChainedJournalDetectsEarlierRecordMutation()
    {
        using var s = Store(); var a = BundleFixture(); new Coordinator(s, new Runtime(), TimeSpan.Zero).Apply(a.Path, a.Hash);
        var file = Path.Combine(s.Home, "events", "00000001.json"); File.AppendAllText(file, " ");
        Assert.Throws<IOException>(() => s.Read());
    }
    [Fact] public void ExistingPartialRecordCannotBeOverwrittenOrIgnored()
    {
        using var s = Store(); File.WriteAllText(Path.Combine(s.Home, "events", "00000001.json.partial"), "partial");
        Assert.Throws<IOException>(() => s.Read());
    }
    [Fact] public void JournalCannotSelectAnImageOutsideItsVerifiedRelease()
    {
        using var s = Store(); var a = BundleFixture(); new Coordinator(s, new Runtime(), TimeSpan.Zero).Apply(a.Path, a.Hash);
        Assert.Throws<IOException>(() => s.ValidateRelease(s.Read()!.Candidate with { ImageId = "sha256:" + new string('c', 64) }));
    }
    [Fact] public void OfflineRestoreRequiresExactReviewAndKeepsWorkerStateQuarantined()
    {
        using var source = Store(); var r = new Runtime(); var c = new Coordinator(source, r, TimeSpan.Zero);
        var a = BundleFixture(); c.Apply(a.Path, a.Hash); File.WriteAllText(Path.Combine(source.Home, "worker-state", "history"), "do not rewind");
        var b = BundleFixture("0.2.0-preview.2"); c.Apply(b.Path, b.Hash);
        using var target = Store(); var restoredRuntime = new Runtime(); var restored = new Coordinator(target, restoredRuntime, TimeSpan.Zero);
        restored.Restore(source, source.Read()!.Backup!);
        Assert.Equal(0, restoredRuntime.Starts); Assert.Equal("RestoredPendingReview", target.Read()!.Phase);
        Assert.Throws<IOException>(() => restored.Start()); Assert.Throws<IOException>(() => restored.ApproveRestore(new string('0', 64)));
        Assert.Empty(Directory.GetFiles(Path.Combine(target.Home, "worker-state")));
        Assert.Equal("do not rewind", File.ReadAllText(Path.Combine(target.Home, "restored-state", "worker-state", "history")));
        restored.ApproveRestore(target.Read()!.Review!); Assert.Equal("Ready", target.Read()!.Phase);
    }
    [Fact] public async Task SqliteSnapshotVerifiesIntegrityHashAndNeverDowngrades()
    {
        var root = NewDirectory(); var source = Path.Combine(root, "source"); var target = Path.Combine(root, "target"); Directory.CreateDirectory(source); Directory.CreateDirectory(target);
        var options = new DbContextOptionsBuilder<Catalog>().UseSqlite($"Data Source={Path.Combine(source, "catalog.db")}").Options;
        using (var db = new Catalog(options)) { CatalogSchema.Initialize(db); db.Titles.Add(new Title { Name = "synthetic preserved" }); await db.SaveChangesAsync(); }
        SqliteConnection.ClearAllPools(); Deployment.Pause(new LibraryOptions { DataPath = source });
        File.WriteAllText(Path.Combine(source, "catalog.db-wal"), "unreconciled");
        Assert.Throws<IOException>(() => Deployment.Snapshot(source, target));
        File.Delete(Path.Combine(source, "catalog.db-wal")); // Only this test's invented marker.
        Assert.Throws<IOException>(() => Deployment.Snapshot(source, target, new string('0', 64)));
        Deployment.Snapshot(source, target);
        Assert.True(File.Exists(Path.Combine(target, "snapshot.json"))); Assert.True(File.Exists(Path.Combine(target, "deployment-paused")));
        using (var db = new Catalog(new DbContextOptionsBuilder<Catalog>().UseSqlite($"Data Source={Path.Combine(target, "catalog.db")}").Options)) Assert.Equal("synthetic preserved", db.Titles.Single().Name);
        Assert.Throws<IOException>(() => Deployment.Snapshot(source, target));
        using var connection = new SqliteConnection($"Data Source={Path.Combine(source, "catalog.db")}"); connection.Open(); using var command = connection.CreateCommand(); command.CommandText = "PRAGMA user_version=999"; command.ExecuteNonQuery(); connection.Close(); SqliteConnection.ClearAllPools();
        Assert.Throws<InvalidDataException>(() => Deployment.Snapshot(source, NewDirectory()));
    }
    [Fact] public void SnapshotRetainsConnectionRevocationButNeverCopiesLiveAuthorityFiles()
    {
        var source=NewDirectory();var target=NewDirectory();
        string database=Path.Combine(source,"catalog.db");
        const string state="{\"accessId\":\"invented-revoked-access\",\"lease\":null,\"revoked\":true}";
        using(var db=new Catalog(new DbContextOptionsBuilder<Catalog>().UseSqlite($"Data Source={database}").Options))
        {
            CatalogSchema.Initialize(db);
            db.Integrations.Add(new(){Id="read-only-worker-connection",Payload=state,Revision=3});db.SaveChanges();
        }
        SqliteConnection.ClearAllPools();Deployment.Pause(new LibraryOptions{DataPath=source});
        string review=Directory.CreateDirectory(Path.Combine(source,OrdinaryReviewAccessStorage.RootName)).FullName;
        string authority=Directory.CreateDirectory(Path.Combine(source,OrdinaryCatalogAuthorityStorage.RootName)).FullName;
        string profile=Path.Combine(review,"profile.json"),privateMarker=Path.Combine(authority,"invented-private-authority");
        File.WriteAllText(profile,"invented protected profile bytes");
        File.WriteAllText(privateMarker,"invented authority bytes, never real keys");
        Deployment.Snapshot(source,target);
        Assert.False(Directory.Exists(Path.Combine(target,OrdinaryReviewAccessStorage.RootName)));
        Assert.False(Directory.Exists(Path.Combine(target,OrdinaryCatalogAuthorityStorage.RootName)));
        Assert.Equal("invented protected profile bytes",File.ReadAllText(profile));
        Assert.Equal("invented authority bytes, never real keys",File.ReadAllText(privateMarker));
        using var restored=new Catalog(new DbContextOptionsBuilder<Catalog>().UseSqlite($"Data Source={Path.Combine(target,"catalog.db")}").Options);
        var row=restored.Integrations.Single(x=>x.Id=="read-only-worker-connection");
        Assert.Equal(state,row.Payload);Assert.Equal(3,row.Revision);
    }

    [Fact] public void SnapshotRefusesForeignKeyDamage()
    {
        var source = NewDirectory(); var database = Path.Combine(source, "catalog.db");
        using (var db = new Catalog(new DbContextOptionsBuilder<Catalog>().UseSqlite($"Data Source={database}").Options)) CatalogSchema.Initialize(db);
        SqliteConnection.ClearAllPools();
        using (var db = new SqliteConnection($"Data Source={database};Pooling=False"))
        {
            db.Open(); using var command = db.CreateCommand(); command.CommandText = "PRAGMA foreign_keys=OFF; INSERT INTO ProcessingLeases (SourceAssetId, JobId) VALUES (987654, 'orphan');"; command.ExecuteNonQuery();
        }
        Deployment.Pause(new LibraryOptions { DataPath = source });
        Assert.Throws<InvalidDataException>(() => Deployment.Snapshot(source, NewDirectory()));
    }

    static Manifest RecoveryManifest(Manifest legacy)
    {
        string prefix=Bundle.RecoveryWorkspacePrefix;
        string[] apphosts=["api/Library.Api.exe","manager/Library.Manager.exe","companion/Library.Companion.exe"];
        string[] fixedFiles=[..apphosts,"api/appsettings.json","api/wwwroot/index.html","api/wwwroot/assets/index-abcdef.js",
            "api/ASPNET-LICENSE.TXT","api/ASPNET-THIRD-PARTY-NOTICES.TXT","api/LICENSE.TXT","api/THIRD-PARTY-NOTICES.TXT",
            "manager/LICENSE.TXT","manager/THIRD-PARTY-NOTICES.TXT","companion/LICENSE.TXT","companion/THIRD-PARTY-NOTICES.TXT"];
        return legacy with{SourceCommit=new string('a',40),SourceTree=new string('b',40),
            RecoveryWorkspace=Bundle.RecoveryWorkspaceCapability,
            Files=[..legacy.Files,..fixedFiles.Select(name=>new Artifact(prefix+name,apphosts.Contains(name)?10000000:1,new string('c',64)))]};
    }
    [Fact] public void ExactRecoveryCapabilityDoesNotChangeCatalogOnlyModeOrLegacyManifestCompatibility()
    {
        var a=BundleFixture();var legacy=Bundle.Read(a.Path,a.Hash);
        Assert.False(Bundle.HasRecoveryWorkspace(legacy));
        Bundle.Validate(legacy with{SourceCommit=new string('a',40)});
        var recovery=RecoveryManifest(legacy);
        Bundle.Validate(recovery);Assert.True(Bundle.HasRecoveryWorkspace(recovery));
        var serialized=JsonSerializer.Deserialize<Manifest>(JsonSerializer.Serialize(recovery,Bundle.Json),Bundle.Json)!;
        Assert.Equal(recovery.SourceCommit,serialized.SourceCommit);Assert.Equal(recovery.SourceTree,serialized.SourceTree);
        Assert.Equal(Bundle.RecoveryWorkspaceCapability,serialized.RecoveryWorkspace);
        Assert.Equal("catalog-only",serialized.Mode);
    }
    [Fact] public void RecoveryManifestRefusesUnsupportedIncompleteOrUnboundComponents()
    {
        var a=BundleFixture();var legacy=Bundle.Read(a.Path,a.Hash);var recovery=RecoveryManifest(legacy);
        Assert.Throws<InvalidDataException>(()=>Bundle.Validate(recovery with{RecoveryWorkspace=null}));
        Assert.Throws<InvalidDataException>(()=>Bundle.Validate(recovery with{RecoveryWorkspace="unsupported"}));
        Assert.Throws<InvalidDataException>(()=>Bundle.Validate(recovery with{SourceCommit=new string('0',40)}));
        Assert.Throws<InvalidDataException>(()=>Bundle.Validate(recovery with{SourceTree=null}));
        foreach(string name in new[]{"api/Library.Api.exe","api/wwwroot/index.html","api/wwwroot/assets/index-abcdef.js",
            "api/ASPNET-LICENSE.TXT","manager/THIRD-PARTY-NOTICES.TXT"})
            Assert.Throws<InvalidDataException>(()=>Bundle.Validate(recovery with{Files=recovery.Files
                .Where(f=>f.Path!=Bundle.RecoveryWorkspacePrefix+name).ToArray()}));
        foreach(string name in new[]{"api/Library.Api.dll","manager/hostfxr.dll","companion/another.exe","api/wwwroot/assets/extra.exe"})
            Assert.Throws<InvalidDataException>(()=>Bundle.Validate(recovery with{Files=[..recovery.Files,
                new Artifact(Bundle.RecoveryWorkspacePrefix+name,1,new string('c',64))]}));
        Assert.Throws<InvalidDataException>(()=>Bundle.Validate(recovery with{Files=recovery.Files.Select(f=>
            f.Path==Bundle.RecoveryWorkspacePrefix+"api/Library.Api.exe"?f with{Bytes=1}:f).ToArray()}));
        Assert.Throws<InvalidDataException>(()=>Bundle.Validate(recovery with{Files=[..recovery.Files,
            new Artifact("Recovery-Workspace/unexpected",1,new string('c',64))]}));
    }
}
