using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Execution;

// Private inherited-stdin startup frame. The bytes are correlation only;
// Windows peer/process/lease authentication is mandatory before admission.
public sealed record CandidateSupervisorStartup(int Version,string Nonce,int ManagerPid,string InstallationHome,
    string InstallationId,string ReleaseDirectory,string ManifestSha256,string PlanPath,string PlanSha256,
    int CatalogPort,int WorkspacePort,long LeaseHandle,long ParentLeaseHandle,string LeaseIdentity,
    string CatalogAuthorityJson,string CatalogAuthoritySha256)
{
    public const int MaximumBytes=32768;
    public static CandidateSupervisorStartup Create(string home,string installationId,string releaseDirectory,string manifestSha,
        string planPath,string planSha,int catalogPort,int workspacePort,string leaseIdentity,string authorityJson,string authoritySha)
        =>new(1,Guid.NewGuid().ToString("N"),Environment.ProcessId,home,installationId,releaseDirectory,manifestSha,planPath,
            planSha,catalogPort,workspacePort,0,0,leaseIdentity,authorityJson,authoritySha);
    static bool Id(string s)=>Guid.TryParseExact(s,"N",out var id)&&id!=Guid.Empty&&s==id.ToString("N");
    static bool Sha(string s)=>s is {Length:64}&&s.Any(c=>c!='0')&&s.All(char.IsAsciiHexDigitLower);
    public void Validate()
    {
        if(Version!=1||!Id(Nonce)||!Id(InstallationId)||ManagerPid<=0||LeaseHandle<=0||ParentLeaseHandle<=0||
            !Sha(ManifestSha256)||!Sha(PlanSha256)||!Sha(CatalogAuthoritySha256)||
            ReleaseDirectory is not {Length:41}||!ReleaseDirectory.StartsWith("releases/",StringComparison.Ordinal)||
            !Id(ReleaseDirectory[9..])||CatalogPort is <1024 or >65535||WorkspacePort is <1024 or >65535||CatalogPort==WorkspacePort||
            LeaseIdentity is not {Length:>0 and <=64}||LeaseIdentity.Split(':').Length!=3||
            LeaseIdentity.Split(':').Any(c=>!uint.TryParse(c,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out _))||
            CatalogAuthorityJson is not {Length:>0 and <=16384})
            throw new InvalidDataException("Invalid private candidate startup frame.");
        _=ManagedCandidateAppPlanContract.Absolute(InstallationHome);_=ManagedCandidateAppPlanContract.Absolute(PlanPath);
    }
    public byte[] EncodeFrame()
    {
        Validate();
        var body=JsonSerializer.SerializeToUtf8Bytes(this,ExecutionContract.Json);
        if(body.Length is <1 or >MaximumBytes)throw new InvalidDataException("Candidate startup frame exceeds bound.");
        var frame=new byte[body.Length+4];BinaryPrimitives.WriteInt32LittleEndian(frame,body.Length);body.CopyTo(frame,4);return frame;
    }
    public static CandidateSupervisorStartup Decode(ReadOnlySpan<byte> body)
    {
        if(body.Length is <1 or >MaximumBytes)throw new InvalidDataException("Candidate startup frame exceeds bound.");
        var parsed=JsonSerializer.Deserialize<CandidateSupervisorStartup>(body,new JsonSerializerOptions(ExecutionContract.Json){
            PropertyNameCaseInsensitive=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=16
        })??throw new InvalidDataException("Missing private candidate startup frame.");
        parsed.Validate();
        if(!body.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(parsed,ExecutionContract.Json)))
            throw new InvalidDataException("Noncanonical private candidate startup frame.");
        return parsed;
    }
}
