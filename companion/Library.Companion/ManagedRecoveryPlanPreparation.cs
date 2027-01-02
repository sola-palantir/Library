using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;

namespace Library.Companion;

// Administrator-local preparation-only entry. The input is an already
// independently reviewed exact invocation and recovery evidence. Never opens
// media files, performs native recovery, or creates controller/worker state.
internal static class ManagedRecoveryPlanPreparation
{
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false,AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=64
    };
    static void Require(bool ok)
    {if(!ok)throw new InvalidDataException("Exact local recovery plan preparation required.");}
    static DateTimeOffset Utc(string value)
    {
        Require(DateTimeOffset.TryParseExact(value,"O",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time)&&
            time.Offset==TimeSpan.Zero&&time.ToString("O",CultureInfo.InvariantCulture)==value);
        return time;
    }
    static string Hash(FileStream file)
    {
        Require(file.Length is >0 and <=(512L<<20));
        file.Position=0;string hash=Convert.ToHexStringLower(SHA256.HashData(file));file.Position=0;return hash;
    }
    internal static int Run(string[] args)
    {
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess||args.Length!=13||args[0]!="candidate-prepare-recovery")
        {Console.Error.WriteLine("candidate-prepare-recovery refused");return 2;}
        try
        {
            string path=ManagedCandidateAppPlanContract.Absolute(args[1]);
            string parent=Path.GetDirectoryName(path)!;
            Require(Path.GetFileName(path)==ManagedRecoveryPlanContract.PlanName);
            using var parentScope=new Scope(parent);
            string invocationPath=Path.Combine(parent,ManagedRecoveryPlanContract.InvocationName);
            using var invocationFile=parentScope.Read(ManagedRecoveryPlanContract.InvocationName);
            var invocationObservation=WindowsPublication.Observe(invocationFile,true);
            Require(invocationFile.Length is >0 and <=ManagedRecoveryPlanContract.MaxInvocationBytes);
            byte[] raw=new byte[checked((int)invocationFile.Length)];invocationFile.ReadExactly(raw);
            Require(invocationFile.ReadByte()==-1&&Convert.ToHexStringLower(SHA256.HashData(raw))==args[2]);
            var invocation=JsonSerializer.Deserialize<ManagedRecoveryWorkerEntry.Invocation>(raw,Strict)
                ??throw new InvalidDataException("Missing reviewed recovery invocation.");
            Require(raw.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(invocation))));
            var historical=invocation.Review.RecoveryReview;
            string companion=Environment.ProcessPath??throw new IOException("Companion installation unavailable.");
            Require(args[12] is "fresh" or "reconcile");
            var plan=new ManagedRecoveryPlan(1,args[5],args[6],invocationPath,args[2],args[3],args[4],
                historical.HistoricalCommand,ReviewedPpsCandidateContract.Digest(historical.HistoricalCommand),historical.Candidate,
                args[7],args[8],companion,args[9],Utc(args[10]),Utc(args[11]),args[12]=="reconcile");
            // Structural and native typed contract checks are mandatory; no
            // path or proof is invented by preparation. Physical validation
            // checks directory roots and exact application package files.
            ManagedRecoveryPlanContract.ValidateApprovedPlan(path,plan,DateTimeOffset.UtcNow);
            _=ManagedRecoveryWorkerEntry.ReadInvocation(raw,plan);
            using var managerScope=new Scope(Path.GetDirectoryName(plan.ManagerExecutable)!);
            using var selfScope=new Scope(Path.GetDirectoryName(plan.CompanionExecutable)!);
            using var manager=managerScope.Read(Path.GetFileName(plan.ManagerExecutable));
            using var self=selfScope.Read(Path.GetFileName(plan.CompanionExecutable));
            Require(Hash(manager)==plan.ManagerSha256&&Hash(self)==plan.CompanionSha256&&
                WindowsPublication.Observe(invocationFile,true)==invocationObservation&&Hash(invocationFile)==plan.InvocationBytesSha256);
            _=ManagedRecoveryPlanContract.Remaining(plan,DateTimeOffset.UtcNow);
            byte[] bytes=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(plan));
            // The sole mutation is creation of the new, exact standalone
            // plan; never replace an old plan or activate the recovery.
            using(var output=WindowsPublication.Open(parentScope,ManagedRecoveryPlanContract.PlanName))
            {output.Write(bytes);output.Flush(true);}
            Console.WriteLine(Convert.ToHexStringLower(SHA256.HashData(bytes)));return 0;
        }
        catch(Exception){Console.Error.WriteLine("candidate-prepare-recovery refused");return 2;}
    }
}
