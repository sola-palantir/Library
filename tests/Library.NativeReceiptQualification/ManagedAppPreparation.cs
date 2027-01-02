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
    // Exercise the ACTUAL full-title local preparation command with an
    // independently generated source outside the app parent. No user source
    // path can be provided to this test entry; both parents must be fresh.
    private static int PrepareManagedFullTitle(string[] args)
    {
        bool installedCatalog=args[0]=="--prepare-managed-installed-catalog";
        bool catalog=args[0]=="--prepare-managed-catalog"||installedCatalog;
        if(args.Length!=(installedCatalog?8:7)||args[6] is not ("CPU" or "GPU"))
        {
            Console.Error.WriteLine("Usage: NativeReceiptQualification --prepare-managed-full-title <fresh named full-title parent> <fresh named synthetic source parent> <tools root> <Manager exe> <Companion exe> CPU|GPU");
            return 2;
        }
        Require(OperatingSystem.IsWindows()&&Environment.Is64BitProcess,"Windows x64 only.");
        int catalogPort=installedCatalog?CatalogCandidateCurrency.ParsePort(args[7],0):0;
        if(installedCatalog)Require(Console.IsInputRedirected,"Generated installed catalog requires private stop input.");
        string parent=Absolute(args[1]),inputParent=Absolute(args[2]),tools=Absolute(args[3]),manager=Absolute(args[4]),companion=Absolute(args[5]);
        Require(parent==args[1]&&inputParent==args[2]&&tools==args[3]&&manager==args[4]&&companion==args[5],"Canonical local paths required.");
        static bool Named(string path,string prefix)
        {
            string name=Path.GetFileName(path);
            return name.StartsWith(prefix,StringComparison.Ordinal)&&Guid.TryParseExact(name[prefix.Length..],"N",out var id)&&
                id!=Guid.Empty&&name==prefix+id.ToString("N");
        }
        Require(Named(parent,ManagedCandidateAppPlanContract.FullTitleParentPrefix)&&
            Named(inputParent,"library-candidate-full-title-synthetic-source-"),"Fresh separate named generated test parents required.");
        using var parentScope=new Scope(parent);using var inputScope=new Scope(inputParent);using var toolScope=new Scope(tools);
        using var managerScope=new Scope(Path.GetDirectoryName(manager)!);using var companionScope=new Scope(Path.GetDirectoryName(companion)!);
        var scopes=new[]{parentScope,inputScope,toolScope,managerScope,companionScope};
        for(int i=0;i<scopes.Length;i++)
            for(int j=i+1;j<scopes.Length;j++)
                Require(!Overlaps(scopes[i].Root,scopes[j].Root)&&!Overlaps(PhysicalDirectory(scopes[i].Root),PhysicalDirectory(scopes[j].Root)),
                    "Generated source, app parent, tools and executable directories must be physically separate.");
        Require(Path.GetFileName(manager)=="Library.Manager.exe"&&Path.GetFileName(companion)=="Library.Companion.exe"&&
            !Directory.EnumerateFileSystemEntries(parent).Any()&&!Directory.EnumerateFileSystemEntries(inputParent).Any()&&
            new DriveInfo(Path.GetPathRoot(parent)!).AvailableFreeSpace>=(catalog?1L<<30:51L<<30),"Fresh bounded isolated NTFS qualification roots required.");
        using var managerFile=managerScope.Read(Path.GetFileName(manager));using var companionFile=companionScope.Read(Path.GetFileName(companion));
        Require(managerFile.Length is >0 and <=512L<<20&&companionFile.Length is >0 and <=512L<<20,"Bounded exact executable files required.");
        string managerSha=Convert.ToHexStringLower(SHA256.HashData(managerFile)),companionSha=Convert.ToHexStringLower(SHA256.HashData(companionFile));
        string generatedEvidence=installedCatalog?AvcReviewedPpsProofHarness.RunCatalogFixture(inputParent,tools):AvcReviewedPpsProofHarness.Run(inputParent,tools);
        using var document=JsonDocument.Parse(File.ReadAllBytes(generatedEvidence),new JsonDocumentOptions{MaxDepth=64});
        Require(document.RootElement.GetProperty("passed").GetBoolean()&&document.RootElement.GetProperty("syntheticOnly").GetBoolean(),"Invented-source proof failed.");
        var proof=document.RootElement.GetProperty("proof").Deserialize<AvcReviewedPpsSourceProof>(ExecutionContract.Json)!;
        string source=Path.Combine(Path.GetDirectoryName(generatedEvidence)!,"source");
        Require(proof.Core.Source.RootId=="source"&&proof.Core.Source.RelativePath=="invented.mkv"&&proof.Core.Frames.Count==48&&
            proof.Core.Source.Sha256==Hash(Path.Combine(source,"invented.mkv"))&&!proof.ArchiveEligible&&!proof.Executable,"Exact invented strict source proof required.");
        var sourceFiles=Files(source);
        var review=new AvcReviewedPpsSourceReview(new(proof.Core.Source,1,1,["eng"],[new(1,"eng","main"),new(2,"eng","subtitle")],true),
            ReviewedPpsCandidateContract.SourceAlgorithm);
        Require(Digest(review)==proof.ReviewSha256,"Exact generated source review changed.");
        string invocationDirectory=Directory.CreateDirectory(Path.Combine(parent,"invocation")).FullName;
        string stage=Directory.CreateDirectory(Path.Combine(invocationDirectory,"receipt-worker-stage")).FullName,
            state=Directory.CreateDirectory(Path.Combine(invocationDirectory,"receipt-worker-state")).FullName;
        var configuration=new WindowsWorkerConfiguration(state,[new("source",source,"source"),new("stage",stage,"staging")]);
        var command=new ReviewedPpsCandidateCommand(review,Digest(proof),Id(),"stage",args[6]=="CPU"?ReviewedPpsCandidateContract.Cpu:ReviewedPpsCandidateContract.Gpu,true);
        string proofPath=Path.Combine(invocationDirectory,ManagedCandidateAppPlanContract.FullTitleProofName);
        string invocationPath=Path.Combine(invocationDirectory,"receipt-invocation.json");string? selectionSha=null;
        using var currency=installedCatalog?GeneratedCatalogCurrencyFixture.OpenAsync(inputParent,source,tools,catalogPort,command).GetAwaiter().GetResult():null;
        if(catalog)
        {
            // Invented catalog handoff carries the real generated native
            // observation, but no prior content SHA or proof authority. Run
            // the actual local Companion command (not a fabricated proof).
            string rootId="review-"+DerivedMedia.Digest(source.ToUpperInvariant())[..24];
            var selection=new CatalogCandidateSelection(1,1,1,1,1,0,rootId,"invented.mkv","source","observed",
                CatalogCandidateObservation.From(proof.Core.Source.Observation),null,null,Id(),
                CatalogCandidateSelectionContract.RootMappingIdentity(rootId,"source",source),command.Profile,["eng"],
                [new(1,"eng","main"),new(2,"eng","subtitle")],true,CatalogCandidateSelectionContract.ProofRequired,[]);
            if(currency is not null)selection=currency.Preview.Selection;
            string selectionPath=Path.Combine(inputParent,"catalog-selection.json");
            WriteNew(selectionPath,ExecutionContract.Serialize(selection));selectionSha=Hash(selectionPath);
            string Prove(string sha,bool expectedSuccess)
            {
                var psi=new System.Diagnostics.ProcessStartInfo(companion){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(string arg in new[]{"candidate-prove-catalog",selectionPath,sha,source,tools,parent,QualificationProvenance.Commit,QualificationProvenance.Tree})psi.ArgumentList.Add(arg);
                using var process=System.Diagnostics.Process.Start(psi)??throw new IOException("Actual catalog source proof prep unavailable.");
                var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
                if(!process.WaitForExit(180000)){process.Kill(entireProcessTree:true);throw new IOException("Generated catalog proof prep timed out.");}
                Require((process.ExitCode==0)==expectedSuccess&&(!expectedSuccess||string.IsNullOrWhiteSpace(stderr.GetAwaiter().GetResult())),"Actual catalog source proof prep disposition differs.");
                return stdout.GetAwaiter().GetResult().Trim();
            }
            _=Prove(new string('f',64),false);
            Require(!File.Exists(proofPath)&&!File.Exists(invocationPath)&&!File.Exists(Path.Combine(invocationDirectory,ManagedCandidateAppPlanContract.CatalogSelectionName)),"Wrong catalog digest created proof artifacts.");
            using var actual=JsonDocument.Parse(Prove(selectionSha,true));
            Require(actual.RootElement.GetProperty("wholeTitleProofPerformed").GetBoolean()&&!actual.RootElement.GetProperty("planApproved").GetBoolean()&&
                !actual.RootElement.GetProperty("executable").GetBoolean()&&!actual.RootElement.GetProperty("archiveEligible").GetBoolean()&&
                actual.RootElement.GetProperty("selectionSha256").GetString()==selectionSha&&actual.RootElement.GetProperty("sourceSha256").GetString()==proof.Core.Source.Sha256,
                "Catalog proof preparation may not authorize work and must obtain exact native SHA.");
            var prepared=JsonSerializer.Deserialize<NativeReceiptLocalInvocation>(File.ReadAllBytes(invocationPath),ExecutionContract.Json)!;
            command=prepared.Command;
            Require(command.SourceProofSha256==Hash(proofPath)&&command.SourceProofSha256==Digest(proof)&&
                ExecutionContract.Serialize(command.SourceReview)==ExecutionContract.Serialize(review),"Catalog source proof differs from independently proved invented source.");
            _=ManagedCandidateAppPlanContract.ValidateCatalogSelection(File.ReadAllBytes(Path.Combine(invocationDirectory,ManagedCandidateAppPlanContract.CatalogSelectionName)),selectionSha,command,source);
            Require(actual.RootElement.GetProperty("commandSha256").GetString()==ReviewedPpsCandidateContract.Digest(command)&&Same(sourceFiles,Files(source)),"Exact prepared command/source differs.");
        }
        else
        {
            WriteNew(proofPath,ExecutionContract.Serialize(proof));
            WriteNew(invocationPath,ExecutionContract.Serialize(new NativeReceiptLocalInvocation(configuration,command,tools)));
        }
        string commandSha=ReviewedPpsCandidateContract.Digest(command),invocationBytesSha=Hash(invocationPath),proofSha=Hash(proofPath);
        string invocationSha=Digest(new{algorithm=InvocationAlgorithm,sourceCommit=QualificationProvenance.Commit,
            tree=QualificationProvenance.Tree,invocationPath,invocationBytesSha256=invocationBytesSha,commandSha256=commandSha});
        var from=DateTimeOffset.UtcNow;var until=from.AddHours(2);
        string planPath=Path.Combine(parent,ManagedCandidateAppPlanContract.PlanName);
        var start=new System.Diagnostics.ProcessStartInfo(companion){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in new[]{catalog?"candidate-prepare-catalog":"candidate-prepare-full-title",planPath,invocationBytesSha,invocationSha,commandSha,proofSha,
            QualificationProvenance.Commit,QualificationProvenance.Tree,manager,managerSha,companionSha,
            from.ToString("O",System.Globalization.CultureInfo.InvariantCulture),until.ToString("O",System.Globalization.CultureInfo.InvariantCulture)})
            start.ArgumentList.Add(arg);
        if(catalog)start.ArgumentList.Add(selectionSha!);
        using var child=System.Diagnostics.Process.Start(start)??throw new IOException("Actual local preparation command unavailable.");
        var output=child.StandardOutput.ReadToEndAsync();var error=child.StandardError.ReadToEndAsync();
        if(!child.WaitForExit(60000)){child.Kill(entireProcessTree:true);throw new IOException("Actual local preparation timeout.");}
        Require(child.ExitCode==0&&string.IsNullOrWhiteSpace(error.GetAwaiter().GetResult()),"Actual local preparation command refused.");
        string planSha=output.GetAwaiter().GetResult().Trim();ExecutionContract.Hash(planSha);
        var plan=ManagedCandidateAppPlanContract.ReadApproved(planPath,planSha);
        Require(ManagedCandidateAppPlanContract.IsFullTitle(plan)&&planSha==Hash(planPath)&&plan.CommandSha256==commandSha&&plan.CatalogSelectionSha256==selectionSha&&
            plan.ApprovedUntilUtc==until&&plan.ApprovedFromUtc==from&&Same(sourceFiles,Files(source))&&
            !Directory.EnumerateFileSystemEntries(stage).Any()&&!Directory.EnumerateFileSystemEntries(state).Any(),"Full-title local prep changed source or authorized output.");
        string? authoritySha=currency?.Provision(manager,planSha,plan,generatedEvidence,catalogPort);
        Console.WriteLine("MANAGED_APP_PLAN="+planPath);
        Console.WriteLine("MANAGED_APP_PLAN_SHA256="+planSha);
        Console.WriteLine("MANAGED_APP_CATALOG="+Path.Combine(parent,"catalog"));
        Console.WriteLine("MANAGED_APP_JOB="+command.JobId);
        Console.WriteLine("MANAGED_APP_COMMAND_SHA256="+commandSha);
        if(catalog)Console.WriteLine("MANAGED_APP_CATALOG_SELECTION_SHA256="+selectionSha);
        if(authoritySha is not null)Console.WriteLine("MANAGED_APP_CATALOG_AUTHORITY_SHA256="+authoritySha);
        Console.WriteLine("Prepared actual strict full-title plan from newly generated external source only. No queue, media output or production installation modified.");
        if(currency is not null)
        {
            Console.WriteLine("MANAGED_APP_CATALOG_CURRENCY_READY="+catalogPort);
            currency.WaitForStop();
        }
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
