using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Execution;

// Fixed trusted local Docker-admin envelope. No secret token, local tool
// path, arbitrary command, or browser-provisioned credential. The Windows
// DPAPI credential remains on its authorizing account.
public sealed record InstalledReviewAccessProvisionRequest(int Version,string Scope,string InstallationId,
    string ManifestSha256,string ContainerId,string VolumeName,string ImageId,int CatalogPort,
    ReviewConnectionProfile Profile,string ProfileSha256);

public sealed record InstalledReviewAccessProvisionReceipt(int Version,string Scope,string InstallationId,
    string ContainerId,string ProfileSha256,string RequestSha256,string AccessId,DateTimeOffset ExpiresUtc);

public sealed record InstalledReviewAccessRenewalRequest(int Version,string Scope,InstalledReviewAccessProvisionRequest Request,
    string PreviousAccessId,string PreviousRequestSha256,int Generation);
public sealed record InstalledReviewAccessRenewalReceipt(int Version,string Scope,string PreviousAccessId,string PreviousRequestSha256,
    int Generation,string RenewalSha256,InstalledReviewAccessProvisionReceipt ProfileReceipt);

public static class InstalledReviewAccess
{
    public const string Scope="installed-read-only-review-access-v1";
    public const string RenewalScope="installed-read-only-review-renewal-v1";
    public const int MaximumGeneration=64;
    public const int MaximumRenewalBytes=10240;
    public const int MaximumRequestBytes=8192;
    public const int MaximumReceiptBytes=4096;
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json){
        PropertyNameCaseInsensitive=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,MaxDepth=16};
    static void Require([DoesNotReturnIf(false)]bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Installed review access refused: "+reason+".");}
    static bool Id(string? value)=>Guid.TryParseExact(value,"N",out var id)&&id!=Guid.Empty&&value==id.ToString("N");
    static bool Sha(string? value)=>value is {Length:64}&&value.Any(c=>c!='0')&&value.All(char.IsAsciiHexDigitLower);
    static bool Volume(string? value,string install)
    {
        string prefix="library-"+install+"-";
        return value is not null&&value.Length==prefix.Length+32+5&&value.StartsWith(prefix,StringComparison.Ordinal)&&
            value.EndsWith("-data",StringComparison.Ordinal)&&Id(value[prefix.Length..^5]);
    }
    public static string Digest<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    public static void ValidateRequest(InstalledReviewAccessProvisionRequest request,string installationId,string manifestSha,
        string containerId,string volumeName,string imageId,int catalogPort,string approvedRequestSha256,DateTimeOffset now,bool requireActive=true)
    {
        Require(request is not null&&request.Version==1&&request.Scope==Scope&&Id(installationId)&&
            Sha(manifestSha)&&Sha(containerId)&&Volume(volumeName,installationId)&&imageId is {Length:71}&&
            imageId.StartsWith("sha256:",StringComparison.Ordinal)&&Sha(imageId[7..])&&catalogPort is >=1024 and <=65535&&
            request.InstallationId==installationId&&request.ManifestSha256==manifestSha&&request.ContainerId==containerId&&
            request.VolumeName==volumeName&&request.ImageId==imageId&&request.CatalogPort==catalogPort&&request.Profile is not null&&
            Sha(request.ProfileSha256)&&Sha(approvedRequestSha256)&&Digest(request)==approvedRequestSha256&&
            Utf8.GetByteCount(ExecutionContract.Serialize(request))<=MaximumRequestBytes&&now.Offset==TimeSpan.Zero,
            "exact independently approved current installation and bounded profile required");
        var profile=request.Profile;
        profile.Validate();
        Require(Id(profile.AccessId)&&Sha(profile.TokenSha256)&&profile.IssuedUtc.Offset==TimeSpan.Zero&&
            profile.ExpiresUtc.Offset==TimeSpan.Zero&&profile.ApiOrigin==$"http://127.0.0.1:{catalogPort}"&&
            Digest(profile)==request.ProfileSha256&&(!requireActive||profile.Active(now)),
            "exact canonical unexpired hash-only profile for installed loopback origin required");
    }
    public static InstalledReviewAccessProvisionRequest ReadRequest(byte[] bytes)
    {
        Require(bytes is {Length:>0 and <=MaximumRequestBytes},"bounded exact private provisioning request required");
        var value=JsonSerializer.Deserialize<InstalledReviewAccessProvisionRequest>(bytes,Strict)
            ??throw new InvalidDataException("Missing installed review access request.");
        Require(bytes.AsSpan().SequenceEqual(Utf8.GetBytes(ExecutionContract.Serialize(value))),"canonical private request required");
        return value;
    }
    public static InstalledReviewAccessProvisionReceipt Receipt(InstalledReviewAccessProvisionRequest request,string approvedRequestSha256)
        =>new(1,Scope,request.InstallationId,request.ContainerId,request.ProfileSha256,approvedRequestSha256,
            request.Profile.AccessId,request.Profile.ExpiresUtc);
    public static InstalledReviewAccessProvisionReceipt ReadReceipt(byte[] bytes,InstalledReviewAccessProvisionRequest request,
        string approvedRequestSha256)
    {
        Require(bytes is {Length:>0 and <=MaximumReceiptBytes},"bounded exact provision receipt required");
        var value=JsonSerializer.Deserialize<InstalledReviewAccessProvisionReceipt>(bytes,Strict)
            ??throw new InvalidDataException("Missing installed review access receipt.");
        Require(bytes.AsSpan().SequenceEqual(Utf8.GetBytes(ExecutionContract.Serialize(value)))&&value==Receipt(request,approvedRequestSha256),
            "exact independently approved profile receipt differs");
        return value;
    }

    // The prior profile is independently read from the protected local
    // receipt or durable installation lineage, never inferred from the new
    // request. RootId is derived, case-folded; it is not enough by itself.
    public static void ValidateRenewalSource(ReviewConnectionProfile previous,ReviewConnectionProfile next)
    {
        Require(previous is not null&&next is not null,"exact prior and renewed profiles required");
        previous.Validate();next.Validate();
        Require(string.Equals(previous.Folder,next.Folder,StringComparison.Ordinal)&&previous.RootId==next.RootId,
            "renewal is restricted to the exact prior canonical folder and RootId");
    }
    public static void ValidateRenewal(InstalledReviewAccessRenewalRequest renewal,string installationId,string manifestSha,
        string containerId,string volumeName,string imageId,int catalogPort,string approvedRenewalSha256,DateTimeOffset now,bool requireActive=true)
    {
        Require(renewal is not null&&renewal.Version==1&&renewal.Scope==RenewalScope&&renewal.Request is not null&&
            Id(renewal.PreviousAccessId)&&Sha(renewal.PreviousRequestSha256)&&renewal.Generation is >=1 and <=MaximumGeneration&&
            Sha(approvedRenewalSha256)&&Digest(renewal)==approvedRenewalSha256&&
            Utf8.GetByteCount(ExecutionContract.Serialize(renewal))<=MaximumRenewalBytes&&renewal.PreviousAccessId!=renewal.Request.Profile?.AccessId,
            "exact independently approved bounded renewal required");
        ValidateRequest(renewal.Request,installationId,manifestSha,containerId,volumeName,imageId,catalogPort,
            Digest(renewal.Request),now,requireActive);
    }
    public static InstalledReviewAccessRenewalRequest ReadRenewalRequest(byte[] bytes)
    {
        Require(bytes is {Length:>0 and <=MaximumRenewalBytes},"bounded exact private renewal request required");
        var value=JsonSerializer.Deserialize<InstalledReviewAccessRenewalRequest>(bytes,Strict)
            ??throw new InvalidDataException("Missing installed renewal request.");
        Require(bytes.AsSpan().SequenceEqual(Utf8.GetBytes(ExecutionContract.Serialize(value))),"canonical private renewal request required");
        return value;
    }
    public static InstalledReviewAccessRenewalReceipt RenewalReceipt(InstalledReviewAccessRenewalRequest request,string approvedRenewalSha256)
        =>new(1,RenewalScope,request.PreviousAccessId,request.PreviousRequestSha256,request.Generation,approvedRenewalSha256,
            Receipt(request.Request,Digest(request.Request)));
    public static InstalledReviewAccessRenewalReceipt ReadRenewalReceipt(byte[] bytes,InstalledReviewAccessRenewalRequest request,string approvedRenewalSha256)
    {
        Require(bytes is {Length:>0 and <=MaximumReceiptBytes},"bounded exact renewal receipt required");
        var value=JsonSerializer.Deserialize<InstalledReviewAccessRenewalReceipt>(bytes,Strict)
            ??throw new InvalidDataException("Missing installed renewal receipt.");
        Require(bytes.AsSpan().SequenceEqual(Utf8.GetBytes(ExecutionContract.Serialize(value)))&&value==RenewalReceipt(request,approvedRenewalSha256),
            "exact independently approved renewal receipt differs");
        return value;
    }
}
