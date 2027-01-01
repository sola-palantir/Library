using System.Security.Cryptography;
using System.Text.Json;
using Library.Companion;
using Library.Execution;
using Microsoft.Data.Sqlite;

internal static partial class NativeReceiptQualification
{
    // Generates a fresh invented-only plan, not a claim, pairing, grant,
    // dispatch, encode or queue. The operator must verify the exact package
    // manifest and independently approve the exact generated plan digest.
    private static int PrepareManagedApp(string[] args)
    {
        if (args.Length is < 5 or > 6 || args.Length == 6 && args[5] is not ("CPU" or "GPU"))
        {
            Console.Error.WriteLine("Usage: NativeReceiptQualification --prepare-managed-app <fresh named scratch parent> <pinned native tools root> <Manager exe> <Companion exe> [CPU|GPU]");
            return 2;
        }
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException("Windows x64 only.");
        string parent = Absolute(args[1]), tools = Absolute(args[2]), manager = Absolute(args[3]), companion = Absolute(args[4]);
        Require(parent == args[1] && tools == args[2] && manager == args[3] && companion == args[4], "Canonical absolute local paths required.");
        const string parentPrefix = "library-candidate-managed-qualification-";
        var name = Path.GetFileName(parent);
        Require(name.StartsWith(parentPrefix, StringComparison.Ordinal) && Guid.TryParseExact(name[parentPrefix.Length..], "N", out var parentId) && parentId != Guid.Empty && name == parentPrefix + parentId.ToString("N"), "Fresh named managed qualification parent required.");
        using var parentScope = new Scope(parent);
        using var toolScope = new Scope(tools);
        Require(!Directory.EnumerateFileSystemEntries(parent).Any(), "Fresh empty managed qualification parent required.");
        Require(!Overlaps(parent, tools) && !Overlaps(PhysicalDirectory(parentScope.Root), PhysicalDirectory(toolScope.Root)), "Isolated test parent and tool root must not overlap physically.");
        Require(new DriveInfo(Path.GetPathRoot(parent)!).AvailableFreeSpace >= 51L << 30, "Local NTFS scratch with at least 51 GiB free required.");
        Require(Path.GetFileName(manager) == "Library.Manager.exe" && Path.GetFileName(companion) == "Library.Companion.exe", "Exact packaged Manager/Companion apphosts required.");
        using var managerScope = new Scope(Path.GetDirectoryName(manager)!);
        using var companionScope = new Scope(Path.GetDirectoryName(companion)!);
        var parentPhysical = PhysicalDirectory(parentScope.Root);
        var managerPhysical = PhysicalDirectory(managerScope.Root);
        var companionPhysical = PhysicalDirectory(companionScope.Root);
        Require(!Overlaps(parentPhysical, managerPhysical) && !Overlaps(parentPhysical, companionPhysical) &&
            !Overlaps(managerPhysical, companionPhysical) && !Overlaps(PhysicalDirectory(toolScope.Root), managerPhysical) &&
            !Overlaps(PhysicalDirectory(toolScope.Root), companionPhysical), "Packed application, tool and generated scratch roots must remain physically distinct.");
        using var managerFile = managerScope.Read(Path.GetFileName(manager));
        using var companionFile = companionScope.Read(Path.GetFileName(companion));
        Require(managerFile.Length is > 0 and <= 512L << 20 && companionFile.Length is > 0 and <= 512L << 20, "Bounded packaged apphosts required.");
        string managerSha = Convert.ToHexStringLower(SHA256.HashData(managerFile));
        string companionSha = Convert.ToHexStringLower(SHA256.HashData(companionFile));
        string profile = args.Length == 6 && args[5] == "GPU" ? ReviewedPpsCandidateContract.Gpu : ReviewedPpsCandidateContract.Cpu;

        string evidence = AvcReviewedPpsProofHarness.Run(parent, tools);
        string home = Path.GetDirectoryName(evidence)!;
        using var homeScope = new Scope(home);
        Require(Path.GetDirectoryName(home) == parent && Path.GetFileName(home).StartsWith("avc-reviewed-pps-synthetic-", StringComparison.Ordinal), "Unexpected generated fixture location.");
        Require(new FileInfo(evidence).Length is > 0 and <= 131072, "Bounded generated source proof required.");
        using var document = JsonDocument.Parse(File.ReadAllBytes(evidence), new JsonDocumentOptions { MaxDepth = 64 });
        Require(document.RootElement.GetProperty("passed").GetBoolean(), "Invented source proof failed.");
        var proof = document.RootElement.GetProperty("proof").Deserialize<AvcReviewedPpsSourceProof>(ExecutionContract.Json)!;
        string source = Path.Combine(home, "source"), fixture = Path.Combine(source, "invented.mkv");
        Require(proof.Algorithm == ReviewedPpsCandidateContract.SourceAlgorithm && proof.Core.Source.RelativePath == "invented.mkv" &&
            proof.Core.Source.RootId == "source" && proof.Core.Source.Sha256 == Hash(fixture) && proof.Core.Frames.Count == 48 &&
            proof.ContainerPps.VariantCount == 2 && proof.ContainerPps == proof.AnnexBPps && !proof.ArchiveEligible && !proof.Executable,
            "Exact newly generated dynamic PPS proof required.");
        var review = new AvcUnspecifiedSourceReview(proof.Core.Source, 1, 1, ["eng"], [new(1,"eng","main"),new(2,"eng","subtitle")], true);
        var reviewV2 = new AvcReviewedPpsSourceReview(review, ReviewedPpsCandidateContract.SourceAlgorithm);
        Require(Digest(reviewV2) == proof.ReviewSha256, "Generated exact source review changed.");
        var sourceFiles = Files(source);
        string state = Path.Combine(home, "receipt-worker-state"), stage = Path.Combine(home, "receipt-worker-stage");
        Require(!Directory.Exists(state) && !Directory.Exists(stage), "Fresh isolated worker roots required.");
        Directory.CreateDirectory(state); Directory.CreateDirectory(stage);
        using var stateScope = new Scope(state); using var stageScope = new Scope(stage);
        var configuration = new WindowsWorkerConfiguration(state, [new("source", source, "source"), new("stage", stage, "staging")]);
        var command = new ReviewedPpsCandidateCommand(reviewV2, Digest(proof), Id(), "stage", profile, true);
        string commandSha = ReviewedPpsCandidateContract.Digest(command);
        string invocationPath = Path.Combine(home, "receipt-invocation.json");
        WriteNew(invocationPath, ExecutionContract.Serialize(new NativeReceiptLocalInvocation(configuration, command, tools)));
        string invocationBytesSha = Hash(invocationPath);
        string invocationSha = Digest(new { algorithm = InvocationAlgorithm, sourceCommit = QualificationProvenance.Commit,
            tree = QualificationProvenance.Tree, invocationPath, invocationBytesSha256 = invocationBytesSha, commandSha256 = commandSha });
        var plan = new ManagedCandidateAppPlan(1, QualificationProvenance.Commit, QualificationProvenance.Tree,
            invocationPath, invocationBytesSha, invocationSha, commandSha, command, manager, managerSha, companion, companionSha, Hash(evidence));
        string planPath = Path.Combine(parent, "managed-candidate-plan.json");
        WriteNew(planPath, ExecutionContract.Serialize(plan));
        string planHash = Hash(planPath);
        var checkedPlan = ManagedCandidateAppPlanContract.ReadApproved(planPath, planHash);
        Require(ExecutionContract.Serialize(checkedPlan) == ExecutionContract.Serialize(plan), "Generated plan failed its exact shared approval contract.");
        Require(planHash == Digest(plan) && Same(sourceFiles, Files(source)) && !Directory.EnumerateFileSystemEntries(stage).Any() &&
            !Directory.EnumerateFileSystemEntries(state).Any(), "Exact plan, intact original fixture and empty worker roots required.");
        Console.WriteLine("MANAGED_APP_PLAN=" + planPath);
        Console.WriteLine("MANAGED_APP_PLAN_SHA256=" + planHash);
        Console.WriteLine("MANAGED_APP_CATALOG=" + Path.Combine(parent, "catalog"));
        Console.WriteLine("MANAGED_APP_JOB=" + command.JobId);
        Console.WriteLine("MANAGED_APP_COMMAND_SHA256=" + commandSha);
        Console.WriteLine("Prepared invented-only reviewed source and plan. No queue, native candidate, or installation modified.");
        return 0;
    }
    // Independent read-only evidence of the actual durable active-slot state.
    // Not a queue opener, claim issuer, repair, retry, or receipt acceptance.
    private static int VerifyManagedSlot(string[] args)
    {
        if (args.Length != 4 || args[3] is not ("completed" or "retained")) return 2;
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException("Windows x64 only.");
        string parent = Absolute(args[1]);
        Require(parent == args[1], "Exact generated qualification parent required.");
        var plan = ManagedCandidateAppPlanContract.ReadApproved(Path.Combine(parent, ManagedCandidateAppPlanContract.PlanName), args[2]);
        string state = Path.Combine(parent,"controller-state");
        using var stateScope = new Scope(state);
        string database = stateScope.Resolve("queue.sqlite");
        Require(File.Exists(database) && (File.GetAttributes(database)&FileAttributes.ReparsePoint)==0, "Existing exact disposable queue required.");
        bool retained = args[3] == "retained";
        AssertSlot(database, retained ? plan.Command.JobId : null);
        var cs = new SqliteConnectionStringBuilder { DataSource=database, Mode=SqliteOpenMode.ReadOnly, Pooling=false };
        using var connection = new SqliteConnection(cs.ConnectionString); connection.Open();
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT status FROM jobs WHERE id=$job";
        query.Parameters.AddWithValue("$job", plan.Command.JobId);
        Require(query.ExecuteScalar() is string status && status == (retained ? "review-required" : "candidate-completed"), "Durable exact job disposition differs.");
        query.CommandText = "SELECT COUNT(*) FROM terminal_receipts WHERE job_id=$job";
        Require(query.ExecuteScalar() is long count && count == (retained ? 0 : 1), "Durable exact receipt count differs.");
        query.CommandText = "SELECT key FROM source_reservations WHERE job_id=$job";
        var keys = new HashSet<string>(StringComparer.Ordinal);
        using (var reader = query.ExecuteReader()) while (reader.Read()) keys.Add(reader.GetString(0));
        Require(keys.SetEquals(NativeCandidateSupervision.SourceReservationKeys(plan.Command)), "Permanent source reservations differ.");
        // Independent read-only witness cross-check: the externally administered
        // witness and SQLite terminal marker must name the same instance,
        // generation and state digest. Do not open a mutating queue session.
        query.Parameters.Clear();
        query.CommandText = "SELECT instance_id FROM queue_identity WHERE singleton=1";
        string instance = query.ExecuteScalar() as string ?? throw new IOException("Missing queue instance.");
        Require(Guid.TryParseExact(instance,"N",out var instanceId) && instanceId != Guid.Empty && instance == instanceId.ToString("N"), "Invalid queue instance.");
        query.CommandText = "SELECT enabled,generation,state_sha256 FROM terminal_state WHERE singleton=1";
        using var marker = query.ExecuteReader();
        Require(marker.Read() && marker.GetInt64(0)==1, "Terminal witness marker missing.");
        long generation = marker.GetInt64(1); string witnessSha = marker.GetString(2);
        Require(generation>0 && witnessSha.Length==64 && !marker.Read(), "Invalid durable terminal marker.");
        using var witnessScope = new Scope(Path.Combine(parent,"admin-witness"));
        using var witnessRead = witnessScope.Read("witness.json");
        using var witnessLock = witnessScope.Read("witness.json.lock");
        Require(witnessRead.Length is >0 and <=4096 && witnessLock.Length==32 && !File.Exists(Path.Combine(witnessScope.Root,"witness.json.next")), "Missing/broken external witness state.");
        using var witness = JsonDocument.Parse(witnessRead,new JsonDocumentOptions{MaxDepth=8,AllowDuplicateProperties=false});
        var data = witness.RootElement;
        var lockBytes = new byte[32];witnessLock.ReadExactly(lockBytes);
        Require(data.EnumerateObject().Select(x=>x.Name).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{"algorithm","instanceId","generation","stateSha256"}) &&
            data.GetProperty("algorithm").GetString()=="native-candidate-terminal-witness-v1" && data.GetProperty("instanceId").GetString()==instance &&
            data.GetProperty("generation").GetInt64()==generation && data.GetProperty("stateSha256").GetString()==witnessSha &&
            Utf8.GetString(lockBytes)==instance,"External terminal witness does not match durable SQLite marker and lock identity.");
        Console.WriteLine(retained ? "MANAGED_SLOT=retained;terminal_receipts=0;source_reservations=preserved" : "MANAGED_SLOT=released;terminal_receipts=1;source_reservations=preserved");
        return 0;
    }
}
