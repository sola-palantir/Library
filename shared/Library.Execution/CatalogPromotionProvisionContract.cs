using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Execution;

public sealed record CatalogPromotionDestinationBinding(string RootId,string Role,string WindowsPath,string MappingSha256,
    string PromotionId,string Destination,string PlanSha256,string DirectoryIdentitySha256);
public sealed record CatalogPromotionProvisionRequest(int Version,string Scope,string InstallationId,string ManifestSha256,
    string ContainerId,string VolumeName,string ImageId,CatalogPromotionHistory History,string HistorySha256,
    CatalogPromotionPlan Plan,string PlanSha256,string PublisherPublicKeySpki,CatalogPromotionDestinationBinding DestinationBinding,CatalogPromotionLocalEvidenceBinding LocalEvidence);
public sealed record CatalogPromotionProvisionAuthority(int Version,string Scope,string InstallationId,string ManifestSha256,
    string ContainerId,string VolumeName,string ImageId,long SourceCopyId,string HistorySha256,string PlanSha256,
    string PublisherKeySha256,DateTimeOffset ProvisionedUtc,string DestinationBindingSha256,string RequestSha256,string ReviewAccessRequestSha256);

// Public-only authority receipt from the trusted container-admin boundary.
// No provision or publication permission can be created by a browser.
public static class CatalogPromotionProvisionContract
{
    public const int Version=3;
    public const string Scope="installed-catalog-promotion-v3";
    public const int MaximumRequestBytes=CatalogCandidatePromotionContract.MaximumHistoryBytes+
        CatalogCandidatePromotionContract.MaximumPlanBytes+8192;
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json){PropertyNameCaseInsensitive=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=64};
    static void Require([DoesNotReturnIf(false)]bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Ordinary promotion provision refused: "+reason+".");}
    static bool Id(string? x)=>Guid.TryParseExact(x,"N",out var id)&&id!=Guid.Empty&&id.ToString("N")==x;
    static bool Hash(string? x)=>x is {Length:64}&&x.All(char.IsAsciiHexDigitLower)&&x.Any(c=>c!='0');
    static bool Volume(string? x,string install)
    {
        string prefix="library-"+install+"-";
        return x is not null&&x.Length==prefix.Length+37&&x.StartsWith(prefix,StringComparison.Ordinal)&&x.EndsWith("-data",StringComparison.Ordinal)&&Id(x[prefix.Length..^5]);
    }
    public static T Parse<T>(byte[] bytes,int maximum) where T:class
    {
        Require(bytes.Length>0&&bytes.Length<=maximum,"bounded canonical record required");
        var value=JsonSerializer.Deserialize<T>(bytes,Strict)??throw new InvalidDataException("Missing promotion provision.");
        Require(bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(value))),"canonical promotion provision required");
        return value;
    }
    // A stable ordinary-only root ID prevents independently approved
    // promotions from assigning multiple logical roots to the same exact
    // canonical Windows path. Actual physical aliases are checked by Manager.
    public static string LibraryRootId(string windowsPath)
    {
        _=CatalogCandidatePromotionContract.LibraryRootMapping("ordinary-library",windowsPath);
        return "library-"+Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(windowsPath.ToUpperInvariant())))[..24];
    }
    public static CatalogPromotionDestinationBinding Destination(CatalogPromotionPlan plan,string planSha,string windowsPath)
    {
        var binding=new CatalogPromotionDestinationBinding(LibraryRootId(windowsPath),"library",windowsPath,
            CatalogCandidatePromotionContract.LibraryRootMapping(LibraryRootId(windowsPath),windowsPath),plan.PromotionId,plan.Destination,planSha,
            plan.LibraryDirectoryIdentitySha256??throw new InvalidDataException("Ordinary promotion requires an independently approved physical destination directory identity."));
        ValidateDestination(binding,plan,planSha);return binding;
    }
    public static void ValidateDestination(CatalogPromotionDestinationBinding binding,CatalogPromotionPlan plan,string planSha)
    {
        Require(binding is not null&&plan is not null&&Hash(planSha)&&CatalogCandidatePromotionContract.Digest(plan)==planSha&&
            binding.Role=="library"&&binding.RootId==LibraryRootId(binding.WindowsPath)&&binding.RootId==plan.LibraryRootId&&
            binding.MappingSha256==CatalogCandidatePromotionContract.LibraryRootMapping(binding.RootId,binding.WindowsPath)&&
            binding.MappingSha256==plan.LibraryRootMappingSha256&&Hash(binding.DirectoryIdentitySha256)&&
            binding.DirectoryIdentitySha256==plan.LibraryDirectoryIdentitySha256&&binding.PromotionId==plan.PromotionId&&
            binding.Destination==plan.Destination&&binding.Destination==CatalogCandidatePromotionContract.Destination(binding.PromotionId)&&
            binding.PlanSha256==planSha,"exact independently reviewed per-promotion library destination required");
    }
    public static void ValidateRequest(CatalogPromotionProvisionRequest request,string installationId,string manifestSha256,
        string containerId,string volumeName,string imageId,DateTimeOffset now)
    {
        Require(request is not null&&request.Version==Version&&request.Scope==Scope&&Id(installationId)&&Hash(manifestSha256)&&Hash(containerId)&&
            Volume(volumeName,installationId)&&imageId is {Length:71}&&imageId.StartsWith("sha256:",StringComparison.Ordinal)&&Hash(imageId[7..])&&
            request.InstallationId==installationId&&request.ManifestSha256==manifestSha256&&request.ContainerId==containerId&&
            request.VolumeName==volumeName&&request.ImageId==imageId&&request.History is not null&&request.Plan is not null&&
            request.History.Selection is not null&&request.History.Selection.CopyId>0&&Hash(request.PlanSha256)&&
            CatalogCandidatePromotionContract.Digest(request.Plan)==request.PlanSha256&&
            Encoding.UTF8.GetByteCount(ExecutionContract.Serialize(request))<=MaximumRequestBytes,"exact bounded independently reviewed promotion and container context required");
        CatalogCandidatePromotionContract.ValidatePlan(request.Plan,request.History,request.HistorySha256,request.PublisherPublicKeySpki,now);
        ValidateDestination(request.DestinationBinding,request.Plan,request.PlanSha256);
        CatalogPromotionNativeAdmissionContract.ValidateLocalEvidence(request.LocalEvidence,request.Plan);
    }
    public static CatalogPromotionProvisionAuthority Create(CatalogPromotionProvisionRequest request,DateTimeOffset now,string reviewAccessRequestSha256)
    {
        ValidateRequest(request,request.InstallationId,request.ManifestSha256,request.ContainerId,request.VolumeName,request.ImageId,now);
        Require(Hash(reviewAccessRequestSha256),"exact active installed review generation digest required");
        return new(Version,Scope,request.InstallationId,request.ManifestSha256,request.ContainerId,request.VolumeName,request.ImageId,
            request.History.Selection.CopyId,request.HistorySha256,request.PlanSha256,request.Plan.PublisherKeySha256,now,CatalogCandidatePromotionContract.Digest(request.DestinationBinding),CatalogCandidatePromotionContract.Digest(request),reviewAccessRequestSha256);
    }
    public static void ValidateAuthority(CatalogPromotionProvisionRequest request,CatalogPromotionProvisionAuthority authority,
        string? expectedReviewAccessRequestSha256=null)
    {
        Require(authority is not null&&Hash(authority.ReviewAccessRequestSha256)&&
            (expectedReviewAccessRequestSha256 is null||authority.ReviewAccessRequestSha256==expectedReviewAccessRequestSha256)&&
            authority==Create(request,authority.ProvisionedUtc,authority.ReviewAccessRequestSha256),
            "public authority differs from exact reviewed provision or installed review generation");
    }
}
