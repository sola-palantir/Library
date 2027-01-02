using System.Diagnostics.CodeAnalysis;

namespace Library.Execution;

// Only a trusted local Manager may attest exact independently pinned
// no-publication observations. Nothing here itself grants media access.
public sealed record CatalogPromotionLocalEvidenceBinding(string ReviewSha256,string CopyPlanSha256,
    string JournalDirectoryIdentitySha256,string ReceiptDirectoryIdentitySha256);
public sealed record CatalogPromotionNativeAdmissionRequest(int Version,string Scope,string Action,string PromotionId,
    CatalogPromotionProvisionAuthority Authority,CatalogPromotionLocalEvidenceBinding LocalEvidence,
    string LibraryDirectoryIdentitySha256,WorkerSource Original,WorkerSource Staged,DateTimeOffset ObservedUtc,
    bool OriginalVerified,bool StagedVerified,bool DestinationAbsent,bool PartialAbsent,bool JournalEmpty,bool ReceiptEmpty);
public sealed record CatalogPromotionNativeAdmissionReceipt(int Version,string Scope,string Action,string PromotionId,
    string PlanSha256,string AuthoritySha256,string ReviewSha256,string ReviewAccessRequestSha256,string RequestSha256,DateTimeOffset AcceptedUtc);

public static class CatalogPromotionNativeAdmissionContract
{
    public const int Version=1;
    public const string Scope="installed-catalog-promotion-native-admission-v1";
    public const string Start="started",Cancel="cancelled-before-start";
    public const int MaximumRequestBytes=32768,MaximumReceiptBytes=8192;
    static void Require([DoesNotReturnIf(false)]bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Exact promotion native admission refused: "+reason+".");}
    static bool Hash(string? value)=>value is {Length:64}&&value.All(char.IsAsciiHexDigitLower)&&value.Any(c=>c!='0');
    static bool Id(string? value)=>Guid.TryParseExact(value,"N",out var id)&&id!=Guid.Empty&&id.ToString("N")==value;
    static string D<T>(T value)=>CatalogCandidatePromotionContract.Digest(value);
    public static void ValidateLocalEvidence(CatalogPromotionLocalEvidenceBinding binding,CatalogPromotionPlan plan)
    {
        Require(binding is not null&&plan is not null&&Hash(binding.ReviewSha256)&&Hash(binding.CopyPlanSha256)&&
            Hash(binding.JournalDirectoryIdentitySha256)&&Hash(binding.ReceiptDirectoryIdentitySha256)&&Hash(plan.LibraryDirectoryIdentitySha256)&&
            new[]{binding.JournalDirectoryIdentitySha256,binding.ReceiptDirectoryIdentitySha256,plan.LibraryDirectoryIdentitySha256}.Distinct(StringComparer.Ordinal).Count()==3,
            "independently approved exact local review and distinct physical roots required");
    }
    static void Shape(CatalogPromotionNativeAdmissionRequest request,DateTimeOffset accepted,bool ordinaryCrossClock)
    {
        Require(request is not null&&request.Version==Version&&request.Scope==Scope&&request.Action is Start or Cancel&&Id(request.PromotionId)&&
            request.Authority is not null&&request.LocalEvidence is not null&&Hash(request.Authority.PlanSha256)&&Hash(request.Authority.RequestSha256)&&
            Hash(request.Authority.ReviewAccessRequestSha256)&&Hash(request.LocalEvidence.ReviewSha256)&&Hash(request.LocalEvidence.CopyPlanSha256)&&
            Hash(request.LibraryDirectoryIdentitySha256)&&Hash(request.LocalEvidence.JournalDirectoryIdentitySha256)&&Hash(request.LocalEvidence.ReceiptDirectoryIdentitySha256)&&
            request.Original is not null&&request.Staged is not null&&request.OriginalVerified&&request.StagedVerified&&request.DestinationAbsent&&
            request.PartialAbsent&&request.JournalEmpty&&request.ReceiptEmpty&&request.ObservedUtc.Offset==TimeSpan.Zero&&accepted.Offset==TimeSpan.Zero&&
            (!ordinaryCrossClock||request.Authority.Version==CatalogPromotionProvisionContract.Version&&request.Authority.Scope==CatalogPromotionProvisionContract.Scope)&&
            (ordinaryCrossClock?CatalogPromotionCrossHostClock.Fresh(request.ObservedUtc,accepted,TimeSpan.FromMinutes(5)):
                request.ObservedUtc<=accepted&&accepted-request.ObservedUtc<=TimeSpan.FromMinutes(5)),"fresh exact no-publication observations required");
    }
    public static void ValidateRequest(CatalogPromotionNativeAdmissionRequest request,CatalogPromotionProvisionRequest provision,
        CatalogPromotionProvisionAuthority authority,DateTimeOffset now,bool ordinaryCrossClock=false)
    {
        Shape(request,now,ordinaryCrossClock);CatalogPromotionProvisionContract.ValidateAuthority(provision,authority);
        var p=provision.Plan;
        ValidateLocalEvidence(provision.LocalEvidence,p);
        Require(request.Authority==authority&&request.LocalEvidence==provision.LocalEvidence&&request.PromotionId==p.PromotionId&&
            request.LibraryDirectoryIdentitySha256==p.LibraryDirectoryIdentitySha256&&request.Original==p.Original&&request.Staged==p.Staged&&
            request.ObservedUtc>=p.IssuedUtc&&(ordinaryCrossClock?
                CatalogPromotionCrossHostClock.Ordered(authority.ProvisionedUtc,request.ObservedUtc):request.ObservedUtc>=authority.ProvisionedUtc),
            "exact protected provision, local review, and original/staging observations differ");
        if(request.Action==Start)Require(now>=p.IssuedUtc&&now<p.ExpiresUtc&&request.ObservedUtc<p.ExpiresUtc,"new native start requires unexpired approved plan");
    }
    public static CatalogPromotionNativeAdmissionReceipt CreateReceipt(CatalogPromotionNativeAdmissionRequest request,DateTimeOffset now,bool ordinaryCrossClock=false)
    {
        Shape(request,now,ordinaryCrossClock);
        return new(Version,Scope,request.Action,request.PromotionId,request.Authority.PlanSha256,D(request.Authority),
            request.LocalEvidence.ReviewSha256,request.Authority.ReviewAccessRequestSha256,D(request),now);
    }
    public static void ValidateReceipt(CatalogPromotionNativeAdmissionRequest request,CatalogPromotionNativeAdmissionReceipt receipt,bool ordinaryCrossClock=false)
    {
        Require(receipt is not null&&receipt==CreateReceipt(request,receipt.AcceptedUtc,ordinaryCrossClock),"exact native admission receipt differs");
    }
}
