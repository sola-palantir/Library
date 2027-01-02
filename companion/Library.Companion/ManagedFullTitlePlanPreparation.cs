using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;

namespace Library.Companion;

// Administrator-local preparation only. Never executes a candidate or
// provisions queue authority. All input artifacts must already exist,
// be canonical, digest-reviewed, and remain pinned through exclusive plan creation.
internal static class ManagedFullTitlePlanPreparation
{
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false, AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=64
    };
    static void Require(bool ok)
    {if(!ok)throw new InvalidDataException("Exact locally reviewed full-title preparation required.");}
    static byte[] Read(FileStream stream,string expected)
    {
        Require(stream.Length is >0 and <=131072);
        byte[] bytes=new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);Require(stream.ReadByte()==-1&&
            Convert.ToHexStringLower(SHA256.HashData(bytes))==expected);
        return bytes;
    }
    static DateTimeOffset Utc(string value)
    {
        Require(DateTimeOffset.TryParseExact(value,"O",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time)&&
            time.Offset==TimeSpan.Zero&&time.ToString("O",CultureInfo.InvariantCulture)==value);
        return time;
    }
    internal static int Run(string[] args)
    {
        bool catalog=args.Length>0&&args[0]=="candidate-prepare-catalog";
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess||args.Length!=(catalog?14:13))
        {Console.Error.WriteLine("candidate-prepare-full-title refused");return 2;}
        try
        {
            // Explicit input digests: invocation bytes, reviewed invocation,
            // command, proof; installation commit/tree and both apphost hashes.
            string path=ManagedCandidateAppPlanContract.Absolute(args[1]);
            string parent=Path.GetDirectoryName(path)!;
            string invocationPath=Path.Combine(parent,"invocation","receipt-invocation.json");
            using var parentScope=new Scope(parent);
            using var invocationScope=new Scope(Path.GetDirectoryName(invocationPath)!);
            using var invocationFile=invocationScope.Read("receipt-invocation.json");
            using var proofFile=invocationScope.Read(ManagedCandidateAppPlanContract.FullTitleProofName);
            string selectionPath=Path.Combine(invocationScope.Root,ManagedCandidateAppPlanContract.CatalogSelectionName);
            Require(File.Exists(selectionPath)==catalog);
            using var selectionFile=catalog?invocationScope.Read(ManagedCandidateAppPlanContract.CatalogSelectionName):null;
            byte[]? selectionBytes=catalog?Read(selectionFile!,args[13]):null;
            byte[] invocationBytes=Read(invocationFile,args[2]);
            byte[] proofBytes=Read(proofFile,args[5]);
            var invocation=JsonSerializer.Deserialize<NativeReceiptLocalInvocation>(invocationBytes,Strict)
                ??throw new InvalidDataException("Missing reviewed invocation.");
            Require(invocationBytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(invocation))));
            string companion=Environment.ProcessPath??throw new IOException("Companion installation unavailable.");
            var plan=new ManagedCandidateAppPlan(1,args[6],args[7],invocationPath,args[2],args[3],args[4],invocation.Command,
                args[8],args[9],companion,args[10],args[5],Scope:"admin-reviewed-strict-full-title-v1",
                ApprovedUntilUtc:Utc(args[12]),ApprovedFromUtc:Utc(args[11]),CatalogSelectionSha256:catalog?args[13]:null);
            ManagedCandidateAppPlanContract.ValidateApprovedPlan(path,plan);
            _=ManagedFullTitleEvidencePolicy.Read(proofBytes,plan);
            var source=plan.Command.SourceReview.Review.Source;
            var sourceRoot=invocation.Configuration.Roots.Single(r=>r.Id==source.RootId&&r.Role=="source");
            var stageRoot=invocation.Configuration.Roots.Single(r=>r.Id==plan.Command.TargetRootId&&r.Role=="staging");
            if(catalog)_=ManagedCandidateAppPlanContract.ValidateCatalogSelection(selectionBytes!,args[13],plan.Command,sourceRoot.Path);
            WindowsMediaWorker.ValidateRoots(invocation.Configuration);
            using var sourceScope=new Scope(sourceRoot.Path);
            using var stageScope=new Scope(stageRoot.Path);
            using var stateScope=new Scope(invocation.Configuration.StateRoot);
            using var toolsScope=new Scope(invocation.ToolsRoot);
            var scopes=new[]{sourceScope,stageScope,stateScope,toolsScope};
            string[] physical=scopes.Select(ManagedCandidateDispatchWorker.Physical).ToArray();
            string invPhysical=ManagedCandidateDispatchWorker.Physical(invocationScope);
            string parentPhysical=ManagedCandidateDispatchWorker.Physical(parentScope);
            for(int i=0;i<physical.Length;i++)
            {
                Require(!ManagedCandidateAppPlanContract.SameOrUnder(invPhysical,physical[i]));
                if(i is 0 or 3)Require(!ManagedCandidateAppPlanContract.SameOrUnder(parentPhysical,physical[i])&&
                    !ManagedCandidateAppPlanContract.SameOrUnder(physical[i],parentPhysical));
                for(int j=i+1;j<physical.Length;j++)
                    Require(!ManagedCandidateAppPlanContract.SameOrUnder(physical[i],physical[j])&&
                        !ManagedCandidateAppPlanContract.SameOrUnder(physical[j],physical[i]));
            }
            using var sourceFile=sourceScope.Read(source.RelativePath);
            Require(WindowsPublication.Observe(sourceFile,true)==source.Observation&&
                !Directory.EnumerateFileSystemEntries(stageScope.Root).Any()&&!Directory.EnumerateFileSystemEntries(stateScope.Root).Any());
            using var managerScope=new Scope(Path.GetDirectoryName(plan.ManagerExecutable)!);
            using var selfScope=new Scope(Path.GetDirectoryName(plan.CompanionExecutable)!);
            using var manager=managerScope.Read(Path.GetFileName(plan.ManagerExecutable));
            using var self=selfScope.Read(Path.GetFileName(plan.CompanionExecutable));
            string Hash(FileStream f)=>Convert.ToHexStringLower(SHA256.HashData(f));
            Require(Hash(manager)==plan.ManagerSha256&&Hash(self)==plan.CompanionSha256);
            _=ManagedCandidateAppPlanContract.Remaining(plan,DateTimeOffset.UtcNow);
            byte[] bytes=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(plan));
            // No overwrite, no alternate output, no auto-run. Any interruption
            // leaves the incomplete plan unapproved; never retry over it.
            using(var created=WindowsPublication.Open(parentScope,ManagedCandidateAppPlanContract.PlanName))
            {created.Write(bytes);created.Flush(true);}
            Console.WriteLine(Convert.ToHexStringLower(SHA256.HashData(bytes)));
            return 0;
        }
        catch(Exception){Console.Error.WriteLine("candidate-prepare-full-title refused");return 2;}
    }
}
