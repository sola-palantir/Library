using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Execution;

// Explicit, locally reviewed qualification launch plan; no network or
// browser-created plan. The manager, app and Companion separately verify it.
public sealed record ManagedCandidateAppPlan(int Version,string InstallationCommit,string InstallationTree,
    string InvocationPath,string InvocationBytesSha256,string InvocationSha256,string CommandSha256,
    ReviewedPpsCandidateCommand Command,string ManagerExecutable,string ManagerSha256,
    string CompanionExecutable,string CompanionSha256,string GeneratedEvidenceSha256);

public static class ManagedCandidateAppPlanContract
{
    public const string ParentPrefix="library-candidate-managed-qualification-";
    public const string FixturePrefix="avc-reviewed-pps-synthetic-";
    public const string PlanName="managed-candidate-plan.json";
    const string InvocationAlgorithm="reviewed-pps-local-full-title-invocation-v1";
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,MaxDepth=64
    };
    static void Require(bool ok,string detail)
    {if(!ok)throw new InvalidDataException("Managed candidate plan: "+detail);}
    public static string Digest<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    static bool Hex(string? value,int length)=>value?.Length==length&&
        value.All(c=>"0123456789abcdef".Contains(c))&&value.Any(c=>c!='0');
    static bool Named(string name,string prefix)=>name.StartsWith(prefix,StringComparison.Ordinal)&&
        Guid.TryParseExact(name[prefix.Length..],"N",out var id)&&id!=Guid.Empty&&name[prefix.Length..]==id.ToString("N");
    public static string Absolute(string path)
    {
        Require(!string.IsNullOrWhiteSpace(path)&&Path.IsPathFullyQualified(path),"canonical local absolute path required");
        string full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        Require(full==path&&full!=Path.GetPathRoot(full),"canonical non-root path required");
        if(OperatingSystem.IsWindows())
            Require(full.Length>=4&&char.IsAsciiLetter(full[0])&&full[1]==':'&&full[2]=='\\'&&
                !full[3..].Contains(':')&&!full.Contains('/'),"local Windows drive path required");
        return full;
    }
    public static bool SameOrUnder(string path,string root)=>path.Equals(root,StringComparison.OrdinalIgnoreCase)||
        path.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    static void CheckParents(string path)
    {
        for(var dir=new DirectoryInfo(path);dir is not null;dir=dir.Parent)
            Require(dir.Exists&&(dir.Attributes&FileAttributes.ReparsePoint)==0,"missing or reparse parent");
    }
    public static FileStream OpenVerifiedFile(string path,string sha)
    {
        path=Absolute(path);Require(Hex(sha,64),"exact nonzero SHA required");
        CheckParents(Path.GetDirectoryName(path)!);
        var info=new FileInfo(path);
        Require(info.Exists&&(info.Attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))==0,"bounded regular file required");
        var read=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            Require(read.Length>0&&read.Length<=512L<<20,"approved file exceeds qualification byte budget");
            Require(Convert.ToHexStringLower(SHA256.HashData(read))==sha,"approved file bytes differ");
            read.Position=0;return read;
        }
        catch{read.Dispose();throw;}
    }
    static byte[] ReadBounded(FileStream read,int maximum)
    {
        Require(read.Length is >0&&read.Length<=maximum,"bounded JSON required");
        var bytes=new byte[checked((int)read.Length)];read.ReadExactly(bytes);
        Require(read.ReadByte()==-1,"JSON length changed");read.Position=0;return bytes;
    }
    public static ManagedCandidateAppPlan ReadApproved(string planPath,string approvedSha)
    {
        planPath=Absolute(planPath);
        var parent=Path.GetDirectoryName(planPath)!;
        Require(Path.GetFileName(planPath)==PlanName&&Named(Path.GetFileName(parent),ParentPrefix),"explicit generated qualification root required");
        using var planFile=OpenVerifiedFile(planPath,approvedSha);
        var bytes=ReadBounded(planFile,131072);
        var plan=JsonSerializer.Deserialize<ManagedCandidateAppPlan>(bytes,Strict)??throw new InvalidDataException("Missing approved plan.");
        Require(bytes.AsSpan().SequenceEqual(System.Text.Encoding.UTF8.GetBytes(ExecutionContract.Serialize(plan))),
            "exact canonical reviewed plan JSON required");
        Require(plan.Version==1&&Hex(plan.InstallationCommit,40)&&Hex(plan.InstallationTree,40)&&
            Hex(plan.InvocationBytesSha256,64)&&Hex(plan.InvocationSha256,64)&&Hex(plan.CommandSha256,64)&&
            Hex(plan.ManagerSha256,64)&&Hex(plan.CompanionSha256,64)&&Hex(plan.GeneratedEvidenceSha256,64),"invalid plan version/provenance/digests");
        ReviewedPpsCandidateContract.Validate(plan.Command);
        var command=plan.Command;var review=command.SourceReview.Review;
        Require(Digest(command)==plan.CommandSha256&&review.Source.RootId=="source"&&
            review.Source.RelativePath=="invented.mkv"&&review.SourceAssetId==1&&review.SourceCopyId==1&&
            review.Source.Observation.Bytes<=64L<<20&&command.TargetRootId=="stage"&&
            command.SourceReview.EditorialClockPolicy is null&&command.DtsDurationPolicy is null&&
            review.OriginalLanguages.SequenceEqual(new[]{"eng"})&&
            review.Tracks.SequenceEqual(new[]{new ReviewedTrack(1,"eng","main"),new ReviewedTrack(2,"eng","subtitle")}),
            "only exact generated strict reviewed candidate allowed");
        string invocation=Absolute(plan.InvocationPath),fixture=Path.GetDirectoryName(invocation)!;
        Require(Path.GetDirectoryName(fixture)==parent&&Named(Path.GetFileName(fixture),FixturePrefix)&&
            Path.GetFileName(invocation)=="receipt-invocation.json","invocation must stay in exact generated fixture");
        using var invocationFile=OpenVerifiedFile(invocation,plan.InvocationBytesSha256);
        var invocationBytes=ReadBounded(invocationFile,131072);
        using var doc=JsonDocument.Parse(invocationBytes,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=64});
        var body=doc.RootElement;
        Require(body.EnumerateObject().Select(x=>x.Name).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{"configuration","command","toolsRoot"}),
            "exact local invocation shape required");
        var parsed=body.GetProperty("command").Deserialize<ReviewedPpsCandidateCommand>(Strict);
        Require(parsed is not null&&ExecutionContract.Serialize(parsed)==ExecutionContract.Serialize(command),"invocation command differs from approved plan");
        var config=body.GetProperty("configuration");
        Require(config.EnumerateObject().Select(x=>x.Name).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{"stateRoot","roots"})&&
            config.GetProperty("stateRoot").GetString()==Path.Combine(fixture,"receipt-worker-state"),"fixed generated worker state required");
        var roots=config.GetProperty("roots").EnumerateArray().ToArray();
        Require(roots.Length==2&&Root(roots[0],"source",Path.Combine(fixture,"source"),"source")&&
            Root(roots[1],"stage",Path.Combine(fixture,"receipt-worker-stage"),"staging"),"fixed generated source/stage mapping required");
        string tools=Absolute(body.GetProperty("toolsRoot").GetString()??"");
        CheckParents(tools);Require(!SameOrUnder(tools,parent)&&!SameOrUnder(parent,tools),"tools must stay outside fixture");
        Require(Digest(new {algorithm=InvocationAlgorithm,sourceCommit=plan.InstallationCommit,tree=plan.InstallationTree,
            invocationPath=invocation,invocationBytesSha256=plan.InvocationBytesSha256,commandSha256=plan.CommandSha256})==plan.InvocationSha256,
            "exact approved invocation digest differs");
        // This generated evidence is separately byte-bound to the local admin
        // plan. JSON structural checks are only an early admission gate; the
        // native worker independently uses its typed proof and recomputes it.
        using var evidenceFile=OpenVerifiedFile(Path.Combine(fixture,"evidence.json"),plan.GeneratedEvidenceSha256);
        ValidateGeneratedEvidence(ReadBounded(evidenceFile,131072),plan);
        // Recheck source bytes before giving a manager/app launch authority.
        // Native worker independently pins identity, whole source proof and tools.
        using var source=OpenVerifiedFile(Path.Combine(fixture,"source","invented.mkv"),review.Source.Sha256);
        Require(source.Length==review.Source.Observation.Bytes,"generated source observation differs");
        string manager=Absolute(plan.ManagerExecutable),companion=Absolute(plan.CompanionExecutable);
        string managerDir=Path.GetDirectoryName(manager)!,companionDir=Path.GetDirectoryName(companion)!;
        Require(Path.GetFileName(manager)=="Library.Manager.exe"&&Path.GetFileName(companion)=="Library.Companion.exe"&&
            Path.GetFileName(managerDir)=="manager"&&Path.GetFileName(companionDir)=="companion"&&
            Path.GetDirectoryName(managerDir)==Path.GetDirectoryName(companionDir)&&
            !SameOrUnder(manager,parent)&&!SameOrUnder(companion,parent)&&manager!=companion,
            "exact approved manager/companion package executable identities outside scratch required");
        using var m=OpenVerifiedFile(manager,plan.ManagerSha256);using var c=OpenVerifiedFile(companion,plan.CompanionSha256);
        return plan;
    }
    public static void ValidateGeneratedEvidence(byte[] bytes,ManagedCandidateAppPlan plan)
    {
        Require(bytes.Length is >0 and <=131072&&Convert.ToHexStringLower(SHA256.HashData(bytes))==plan.GeneratedEvidenceSha256,
            "generated evidence bytes differ");
        try
        {
            using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=64});
            var e=doc.RootElement;var proof=e.GetProperty("proof");var core=proof.GetProperty("core");
            var pps=proof.GetProperty("containerPps");
            Require(e.GetProperty("passed").GetBoolean()&&e.GetProperty("syntheticOnly").GetBoolean()&&
                !e.GetProperty("candidateExecution").GetBoolean()&&!e.GetProperty("archiveEligible").GetBoolean()&&
                e.GetProperty("sourceCommit").GetString()==plan.InstallationCommit&&e.GetProperty("tree").GetString()==plan.InstallationTree&&
                Digest(proof)==plan.Command.SourceProofSha256&&proof.GetProperty("reviewSha256").GetString()==Digest(plan.Command.SourceReview)&&
                proof.GetProperty("algorithm").GetString()==ReviewedPpsCandidateContract.SourceAlgorithm&&
                core.GetProperty("source").Deserialize<WorkerSource>(Strict)==plan.Command.SourceReview.Review.Source&&
                !proof.GetProperty("archiveEligible").GetBoolean()&&!proof.GetProperty("executable").GetBoolean()&&
                core.GetProperty("frames").GetProperty("count").GetInt64()==48&&
                core.GetProperty("videoPackets").GetProperty("count").GetInt64()==48&&
                pps.GetProperty("variantCount").GetInt32()==2&&Digest(pps)==Digest(proof.GetProperty("annexBPps"))&&
                core.GetProperty("selectedStreams").EnumerateArray().Select(x=>x.GetProperty("codec").GetString())
                    .SequenceEqual(new[]{"h264","pcm_s16le","subrip"}), "exact generated fixture proof differs");
        }
        catch(Exception e) when(e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {throw new InvalidDataException("Managed candidate plan: malformed generated evidence.",e);}
    }
    static bool Root(JsonElement root,string id,string path,string role)=>
        root.EnumerateObject().Select(x=>x.Name).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{"id","path","role"})&&
        root.GetProperty("id").GetString()==id&&root.GetProperty("path").GetString()==path&&root.GetProperty("role").GetString()==role;
}
