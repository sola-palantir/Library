using System.Diagnostics.CodeAnalysis;

namespace Library.Execution;

// This is an attestation by the trusted local Manager, not a filesystem
// permission, bearer credential or proof supplied by the ordinary browser.
// Its transport must authenticate the local administrative boundary.
public sealed record CatalogPromotionCompletionRequest(int Version,string Scope,string PromotionId,
    CatalogPromotionProvisionAuthority Authority,CatalogPromotionLocalEvidenceBinding LocalEvidence,
    string NativeAdmissionReceiptSha256,string ApprovedLocalReceiptSha256,CatalogPromotionSignedPublication SignedPublication,
    WorkerSource Original,WorkerSource Staged,WorkerSource Published,string LibraryDirectoryIdentitySha256,
    string IntentSha256,string VerifiedSha256,string CompletedSha256,DateTimeOffset ObservedUtc,int ExpectedRevision=1,
    bool RegistrationOnly=true);

public static class CatalogPromotionCompletionContract
{
    public const string Scope="installed-catalog-promotion-completion-v1",AuditAction="catalog-candidate-promotion-admin-readback";
    public const int Version=1,MaximumRequestBytes=2*CatalogCandidatePromotionContract.MaximumPlanBytes,MaximumResponseBytes=65536;
    static string D<T>(T value)=>CatalogCandidatePromotionContract.Digest(value);
    static bool Hash(string? s)=>s is {Length:64}&&s.All(char.IsAsciiHexDigitLower)&&s.Any(x=>x!='0');
    static void Require([DoesNotReturnIf(false)]bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Exact trusted promotion completion refused: "+reason+".");}
    public static void Validate(CatalogPromotionCompletionRequest request,CatalogPromotionPlan plan,
        CatalogPromotionProvisionAuthority authority,CatalogPromotionLocalEvidenceBinding local,
        CatalogPromotionNativeAdmissionReceipt admission,DateTimeOffset acceptedUtc,bool ordinaryCrossClock=false)
    {
        Require(request is not null&&plan is not null&&authority is not null&&local is not null&&admission is not null&&
            request.Version==Version&&request.Scope==Scope&&request.RegistrationOnly&&request.ExpectedRevision==1&&
            request.PromotionId==plan.PromotionId&&request.Authority==authority&&request.LocalEvidence==local&&
            request.SignedPublication?.Publication is not null&&Hash(request.ApprovedLocalReceiptSha256)&&
            request.NativeAdmissionReceiptSha256==D(admission)&&admission.Action==CatalogPromotionNativeAdmissionContract.Start&&
            admission.PromotionId==plan.PromotionId&&admission.AuthoritySha256==D(authority)&&admission.PlanSha256==D(plan)&&
            admission.ReviewAccessRequestSha256==authority.ReviewAccessRequestSha256&&admission.ReviewSha256==local.ReviewSha256&&
            (!ordinaryCrossClock||authority.Version==CatalogPromotionProvisionContract.Version&&authority.Scope==CatalogPromotionProvisionContract.Scope),
            "exact prior protected authority and native start required");
        CatalogPromotionNativeAdmissionContract.ValidateLocalEvidence(local,plan);
        var p=request.SignedPublication.Publication;
        Require(request.Original==plan.Original&&request.Staged==plan.Staged&&request.Published==p.Published&&
            p.Original==request.Original&&p.Staged==request.Staged&&
            request.LibraryDirectoryIdentitySha256==plan.LibraryDirectoryIdentitySha256&&
            p.LibraryDirectoryIdentitySha256==request.LibraryDirectoryIdentitySha256&&
            request.IntentSha256==p.IntentSha256&&request.VerifiedSha256==p.VerifiedSha256&&request.CompletedSha256==p.CompletedSha256&&
            Hash(request.IntentSha256)&&Hash(request.VerifiedSha256)&&Hash(request.CompletedSha256)&&
            request.ObservedUtc.Offset==TimeSpan.Zero&&acceptedUtc.Offset==TimeSpan.Zero&&
            request.ObservedUtc>=p.VerifiedUtc&&p.VerifiedUtc.Offset==TimeSpan.Zero&&p.VerifiedUtc>=plan.IssuedUtc&&
            (ordinaryCrossClock?CatalogPromotionCrossHostClock.Ordered(admission.AcceptedUtc,p.VerifiedUtc)&&
                CatalogPromotionCrossHostClock.Fresh(request.ObservedUtc,acceptedUtc,TimeSpan.FromMinutes(5)):
                p.VerifiedUtc>=admission.AcceptedUtc&&request.ObservedUtc<=acceptedUtc&&acceptedUtc-request.ObservedUtc<=TimeSpan.FromMinutes(5))&&
            p.VerifiedUtc<plan.ExpiresUtc&&request.ObservedUtc<plan.ExpiresUtc&&acceptedUtc<plan.ExpiresUtc,
            "fresh exact original, staged, final, root and journal readback required");
    }
}
