using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Execution;

// This record is allowed only from an independently reviewed stopped,
// witnessed candidate ledger and its exact administrator-approved catalog plan.
// A receipt or public key supplied by an untrusted client is not authority.
public sealed record CatalogPromotionHistory(int Version,string QueueInstanceId,long WitnessGeneration,
    string WitnessStateSha256,string ApprovedCandidatePlanSha256,string InvocationSha256,
    CatalogCandidateSelection Selection,string SelectionSha256,string SignedReceiptSha256,
    string SignedReceiptJson,string PairedPublicKeySpki,DateTimeOffset AcceptedUtc);

public sealed record CatalogPromotionPlan(int Version,string PromotionId,string HistorySha256,
    string SelectionSha256,string CommandSha256,string CandidateReceiptSha256,
    WorkerSource Original,WorkerSource Staged,string LibraryRootId,string LibraryRootMappingSha256,
    string Destination,string PublisherKeySha256,DateTimeOffset IssuedUtc,DateTimeOffset ExpiresUtc,
    bool PreserveOriginal=true,bool PreserveStaged=true,bool ArchiveEligible=false,bool Executable=false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? LibraryDirectoryIdentitySha256=null);

public sealed record CatalogPromotionPublication(int Version,string PromotionPlanSha256,
    string HistorySha256,string SelectionSha256,string CandidateReceiptSha256,string NativeCopyEvidenceSha256,
    WorkerSource Original,WorkerSource Staged,WorkerSource Published,string IntentSha256,
    string VerifiedSha256,string CompletedSha256,DateTimeOffset VerifiedUtc,
    bool IndependentReadback,bool OriginalRetained,bool StagedRetained,
    bool ArchiveEligible=false,bool Executable=false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? LibraryDirectoryIdentitySha256=null);

public sealed record CatalogPromotionSignedPublication(CatalogPromotionPublication Publication,string Signature);

// Pure exact binding/signature checks. This does not confer filesystem
// permission, promote anything, register a catalog copy, issue a new key,
// or make the copy eligible for optical archival. A trusted local Manager
// must independently pin the history and publisher key; a trusted API must
// persist the exact approved plan atomically before accepting a receipt.
public static class CatalogCandidatePromotionContract
{
    public const int Version=1;
    public const int MaximumHistoryBytes=800*1024;
    public const int MaximumPlanBytes=65536;
    public static string Digest<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    static void Require([DoesNotReturnIf(false)] bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Catalog promotion refused: "+reason+".");}
    static bool Hash(string? value)=>value is {Length:64}&&value.All(c=>"0123456789abcdef".Contains(c))&&value.Any(c=>c!='0');
    static bool Id(string? value)=>Guid.TryParseExact(value,"N",out var id)&&id!=Guid.Empty&&value==id.ToString("N");
    static bool SameIdentity(WorkerSource a,WorkerSource b)=>string.Equals(a.Observation.Identity,b.Observation.Identity,StringComparison.OrdinalIgnoreCase);
    static bool Observation(FileObservation? value)=>value is {Bytes:>0 and <=ReviewedPpsCandidateContract.MaximumSourceBytes,Ticks:>0}&&
        value.Ticks<=DateTime.MaxValue.Ticks&&value.Identity is {Length:>0 and <=256}&&!string.IsNullOrWhiteSpace(value.Identity)&&!value.Identity.Any(char.IsControl);
    static bool RootId(string? value)=>value is {Length:>0 and <=64}&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_');
    static bool Component(string value)
    {
        if(value.Length is <1 or >240||value is "." or ".."||value.EndsWith(' ')||value.EndsWith('.')||
            value.Any(c=>char.IsControl(c)||"\\/:<>\"|?*".Contains(c)))return false;
        string stem=value.Split('.')[0].ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")&&
            !(stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&
                (char.IsDigit(stem[3])||stem[3] is '¹' or '²' or '³'));
    }
    static bool File(WorkerSource? value)=>value is not null&&RootId(value.RootId)&&Hash(value.Sha256)&&
        value.RelativePath is not null&&Component(value.RelativePath)&&Observation(value.Observation);
    public static string Destination(string promotionId)
    {
        Require(Id(promotionId),"canonical promotion ID required");
        return "library-candidate-"+promotionId+".mkv";
    }
    public static string LibraryRootMapping(string rootId,string path)
    {
        Require(RootId(rootId)&&rootId is not ("source" or "stage")&&path is {Length:>=4 and <=240}&&
            char.IsAsciiLetter(path[0])&&path[1]==':'&&path[2]=='\\'&&path[3..].Split('\\').All(Component),
            "exact configured local library root required");
        return Digest(new {algorithm="catalog-native-promotion-library-root-v1",rootId,role="library",windowsPath=path.ToUpperInvariant()});
    }
    // The digest binds the *directory object*, not a drive spelling or its
    // relative path. The Windows caller obtains the volume GUID, serial and
    // NTFS file index from the independently asserted directory handle.
    // Identical volume aliases therefore derive one identity; a replaced
    // directory or remapped drive cannot satisfy the approved physical pin.
    public static string LibraryDirectoryIdentity(string physicalVolumePath,uint volumeSerial,uint fileIndexHigh,uint fileIndexLow)
    {
        const string prefix=@"\\?\Volume{";
        Guid volumeId=Guid.Empty;
        Require(physicalVolumePath is not null&&physicalVolumePath.Length>=prefix.Length+38&&
            physicalVolumePath.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&
            physicalVolumePath[prefix.Length+36]=='}'&&physicalVolumePath[prefix.Length+37]=='\\'&&
            Guid.TryParseExact(physicalVolumePath.AsSpan(prefix.Length,36),"D",out volumeId)&&volumeId!=Guid.Empty&&
            (fileIndexHigh!=0||fileIndexLow!=0),"canonical native NTFS directory identity required");
        return Digest(new {algorithm="catalog-native-promotion-library-directory-v1",volumeId=volumeId.ToString("N"),
            volumeSerial,fileIndexHigh,fileIndexLow});
    }
    static byte[] Key(string value)
    {
        try
        {
            Require(value is {Length:>0 and <=180},"bounded public key required");
            byte[] key=Convert.FromBase64String(value);
            Require(Convert.ToBase64String(key)==value,"canonical public key encoding");
            _=NativeReceiptRoundtrip.PublicKeyDigest(key);
            return key;
        }
        catch(FormatException error){throw new InvalidDataException("Catalog promotion refused: invalid public key.",error);}
    }
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,MaxDepth=64
    };
    public static NativeSignedReceipt ValidateHistory(CatalogPromotionHistory history,string independentlyReviewedHistorySha256)
    {
        ArgumentNullException.ThrowIfNull(history);
        Require(history.Version==Version&&Id(history.QueueInstanceId)&&history.WitnessGeneration>0&&
            Hash(history.WitnessStateSha256)&&Hash(history.ApprovedCandidatePlanSha256)&&Hash(history.InvocationSha256)&&
            Hash(history.SelectionSha256)&&Hash(history.SignedReceiptSha256)&&history.Selection is not null&&
            history.SignedReceiptJson is {Length:>0 and <=NativeReceiptRoundtrip.MaximumPayloadBytes}&&
            history.AcceptedUtc.Offset==TimeSpan.Zero&&Hash(independentlyReviewedHistorySha256)&&
            Encoding.UTF8.GetByteCount(ExecutionContract.Serialize(history))<=MaximumHistoryBytes&&
            Digest(history)==independentlyReviewedHistorySha256,"independently reviewed exact historical evidence required");
        var signed=JsonSerializer.Deserialize<NativeSignedReceipt>(history.SignedReceiptJson,Strict);
        Require(signed is not null&&ExecutionContract.Serialize(signed)==history.SignedReceiptJson&&
            Digest(signed)==history.SignedReceiptSha256,"exact canonical previously accepted signed receipt");
        var challenge=signed.Payload.Challenge;
        NativeReceiptRoundtrip.Verify(signed,challenge,Key(history.PairedPublicKeySpki),history.AcceptedUtc);
        var command=challenge.Binding.Command;
        var p=signed.Payload.Proposal;
        Require(challenge.Binding.QueueInstanceId==history.QueueInstanceId&&
            challenge.InvocationSha256==history.InvocationSha256&&
            challenge.ReceiptLifetimePolicy==NativeReceiptVerificationContract.LongLifetimePolicy&&
            command.DtsDurationPolicy is null&&command.SourceReview.EditorialClockPolicy is null&&
            p.DtsNormalizationSha256 is null&&p.FullDecodePerformed&&!p.ArchiveEligible&&!p.Executable,
            "only exact previously accepted strict full-title candidate history");
        CatalogCandidateSelectionContract.Match(history.Selection,history.SelectionSha256,command,
            history.Selection.NativeRootMappingIdentity??throw new InvalidDataException("Missing catalog root mapping."));
        return signed;
    }
    public static CatalogPromotionPlan Prepare(CatalogPromotionHistory history,string reviewedHistorySha256,
        string promotionId,string libraryRootId,string libraryRootMappingSha256,string publisherKeySpki,
        DateTimeOffset now,DateTimeOffset expires,string? libraryDirectoryIdentitySha256=null)
    {
        var p=ValidateHistory(history,reviewedHistorySha256).Payload.Proposal;
        var plan=new CatalogPromotionPlan(Version,promotionId,reviewedHistorySha256,history.SelectionSha256,p.CommandSha256,
            history.SignedReceiptSha256,p.Source,p.Candidate,libraryRootId,libraryRootMappingSha256,Destination(promotionId),
            NativeReceiptRoundtrip.PublicKeyDigest(Key(publisherKeySpki)),now,expires,
            LibraryDirectoryIdentitySha256:libraryDirectoryIdentitySha256);
        ValidatePlan(plan,history,reviewedHistorySha256,publisherKeySpki,now);
        return plan;
    }
    public static void ValidatePlan(CatalogPromotionPlan plan,CatalogPromotionHistory history,string independentlyReviewedHistorySha256,
        string independentlyProvisionedPublisherKeySpki,DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var p=ValidateHistory(history,independentlyReviewedHistorySha256).Payload.Proposal;
        Require(plan.Version==Version&&Id(plan.PromotionId)&&plan.HistorySha256==independentlyReviewedHistorySha256&&
            plan.SelectionSha256==history.SelectionSha256&&plan.CommandSha256==p.CommandSha256&&
            plan.CandidateReceiptSha256==history.SignedReceiptSha256&&plan.Original==p.Source&&plan.Staged==p.Candidate&&
            File(plan.Original)&&File(plan.Staged)&&!SameIdentity(plan.Original,plan.Staged)&&
            RootId(plan.LibraryRootId)&&!new[]{plan.Original.RootId,plan.Staged.RootId,history.Selection.CopyRootId}
                .Contains(plan.LibraryRootId,StringComparer.OrdinalIgnoreCase)&&Hash(plan.LibraryRootMappingSha256)&&
            (plan.LibraryDirectoryIdentitySha256 is null||Hash(plan.LibraryDirectoryIdentitySha256))&&
            plan.Destination==Destination(plan.PromotionId)&&
            plan.PublisherKeySha256==NativeReceiptRoundtrip.PublicKeyDigest(Key(independentlyProvisionedPublisherKeySpki))&&
            plan.IssuedUtc.Offset==TimeSpan.Zero&&plan.ExpiresUtc.Offset==TimeSpan.Zero&&now.Offset==TimeSpan.Zero&&
            history.AcceptedUtc<=plan.IssuedUtc&&plan.IssuedUtc<=now&&now<plan.ExpiresUtc&&
            plan.ExpiresUtc-plan.IssuedUtc<=TimeSpan.FromHours(12)&&
            plan.PreserveOriginal&&plan.PreserveStaged&&!plan.ArchiveEligible&&!plan.Executable&&
            Encoding.UTF8.GetByteCount(ExecutionContract.Serialize(plan))<=MaximumPlanBytes,
            "immutable approved strict staging-copy plan or independent publisher identity differs");
    }
    public static void ValidatePublication(CatalogPromotionPublication result,CatalogPromotionPlan plan,
        string approvedPlanSha256,DateTimeOffset now,bool ordinaryCrossClock=false)
    {
        ArgumentNullException.ThrowIfNull(result);ArgumentNullException.ThrowIfNull(plan);
        Require(Hash(approvedPlanSha256)&&Digest(plan)==approvedPlanSha256&&result.Version==Version&&
            result.LibraryDirectoryIdentitySha256==plan.LibraryDirectoryIdentitySha256&&
            (plan.LibraryDirectoryIdentitySha256 is null||Hash(plan.LibraryDirectoryIdentitySha256))&&
            result.PromotionPlanSha256==approvedPlanSha256&&result.HistorySha256==plan.HistorySha256&&
            result.SelectionSha256==plan.SelectionSha256&&result.CandidateReceiptSha256==plan.CandidateReceiptSha256&&
            result.Original==plan.Original&&result.Staged==plan.Staged&&File(result.Published)&&
            result.Published.RootId==plan.LibraryRootId&&result.Published.RelativePath==plan.Destination&&
            result.Published.Observation.Bytes==plan.Staged.Observation.Bytes&&result.Published.Sha256==plan.Staged.Sha256&&
            !SameIdentity(result.Published,plan.Original)&&!SameIdentity(result.Published,plan.Staged)&&
            Hash(result.NativeCopyEvidenceSha256)&&Hash(result.IntentSha256)&&Hash(result.VerifiedSha256)&&Hash(result.CompletedSha256)&&
            new[]{result.IntentSha256,result.VerifiedSha256,result.CompletedSha256}.Distinct(StringComparer.Ordinal).Count()==3&&
            result.VerifiedUtc.Offset==TimeSpan.Zero&&now.Offset==TimeSpan.Zero&&
            plan.IssuedUtc<=result.VerifiedUtc&&now<plan.ExpiresUtc&&result.VerifiedUtc<plan.ExpiresUtc&&
            (ordinaryCrossClock?Hash(plan.LibraryDirectoryIdentitySha256)&&CatalogPromotionCrossHostClock.Ordered(result.VerifiedUtc,now):result.VerifiedUtc<=now)&&
            result.IndependentReadback&&result.OriginalRetained&&result.StagedRetained&&!result.ArchiveEligible&&!result.Executable&&
            Encoding.UTF8.GetByteCount(ExecutionContract.Serialize(result))<=MaximumPlanBytes,
            "exact independently verified final copy publication differs or has expired");
    }
    public static void VerifyPublication(CatalogPromotionSignedPublication signed,CatalogPromotionPlan plan,
        string approvedPlanSha256,string independentlyProvisionedPublisherKeySpki,DateTimeOffset now,bool ordinaryCrossClock=false)
    {
        ArgumentNullException.ThrowIfNull(signed);
        ValidatePublication(signed.Publication,plan,approvedPlanSha256,now,ordinaryCrossClock);
        byte[] spki=Key(independentlyProvisionedPublisherKeySpki);
        Require(NativeReceiptRoundtrip.PublicKeyDigest(spki)==plan.PublisherKeySha256&&signed.Signature is {Length:88},
            "independent approved publisher key differs");
        byte[] signature;
        try{signature=Convert.FromBase64String(signed.Signature);}
        catch(FormatException error){throw new InvalidDataException("Catalog promotion signature invalid.",error);}
        using var key=ECDsa.Create();key.ImportSubjectPublicKeyInfo(spki,out _);
        Require(signature.Length==64&&Convert.ToBase64String(signature)==signed.Signature&&key.VerifyData(
            Encoding.UTF8.GetBytes(ExecutionContract.Serialize(signed.Publication)),signature,HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation),"signed publication differs from the pinned publisher");
    }
}
