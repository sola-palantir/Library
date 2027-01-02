using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Execution;

// Catalog handoff only. Ticks are a decimal string because JavaScript cannot
// safely roundtrip .NET UTC ticks as a JSON number. The native WorkerSource
// observation remains exact Int64; no rounding or reserialization in the UI.
public sealed record CatalogCandidateObservation(long Bytes,string Ticks,string Identity)
{
    public static CatalogCandidateObservation From(FileObservation value) =>
        new(value.Bytes,value.Ticks.ToString(CultureInfo.InvariantCulture),value.Identity);
    public FileObservation ToFileObservation()
    {
        if(!long.TryParse(Ticks,NumberStyles.None,CultureInfo.InvariantCulture,out long ticks)||ticks<=0||
            ticks>DateTime.MaxValue.Ticks||ticks.ToString(CultureInfo.InvariantCulture)!=Ticks||
            Bytes<=0||Bytes>ReviewedPpsCandidateContract.MaximumSourceBytes||
            string.IsNullOrWhiteSpace(Identity)||Identity.Length>256||Identity.Any(char.IsControl))
            throw new InvalidDataException("Invalid exact catalog file observation.");
        return new(Bytes,ticks,Identity);
    }
}
public sealed record CatalogCandidateSelectionRequest(
    [property:JsonRequired] long CopyId,[property:JsonRequired] long AssetId,
    [property:JsonRequired] string Profile,[property:JsonRequired] string[] OriginalLanguages,
    [property:JsonRequired] ReviewedTrack[] Tracks,[property:JsonRequired] bool ConfirmSourceComplete,
    [property:JsonRequired] string ExpectedScanId);

public sealed record CatalogCandidateSelection(int Version,long CopyId,long AssetId,long TitleId,long EditionId,int TitleRevision,
    string CopyRootId,string RelativePath,string CopyRole,string CopyState,CatalogCandidateObservation Observation,
    string? CopySha256,string? AssetSha256,string? ScanId,string? NativeRootMappingIdentity,string Profile,
    string[] OriginalLanguages,ReviewedTrack[] Tracks,bool ConfirmSourceComplete,string Eligibility,string[] Blockers,
    bool Executable=false,bool ArchiveEligible=false);
public sealed record CatalogCandidateSelectionPreview(CatalogCandidateSelection Selection,string SelectionJson,string SelectionSha256);
public sealed record CatalogCandidateSelectionVerifyRequest([property:JsonRequired] string SelectionJson,[property:JsonRequired] string SelectionSha256);

public static class CatalogCandidateSelectionContract
{
    public const int Version=1;
    public const int MaximumBytes=65536;
    public const string ProofRequired="whole-title-proof-required";
    public const string Blocked="blocked";
    // IDs are displayed and selected in a JavaScript application. Reject
    // values that cannot roundtrip exactly across that boundary.
    const long MaxSafeId=9007199254740991L;
    static void Require([DoesNotReturnIf(false)] bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Catalog candidate selection refused: "+reason+".");}
    public static string Digest<T>(T value)=>ReviewedPpsCandidateContract.Digest(value);
    static bool Hex(string? value,int length)=>value is not null&&value.Length==length&&
        value.All(c=>"0123456789abcdef".Contains(c))&&value.Any(c=>c!='0');
    static bool Id(long value)=>value>0&&value<=MaxSafeId;
    static bool Scan(string? value)=>Guid.TryParseExact(value,"N",out var id)&&id!=Guid.Empty&&value==id.ToString("N");
    static bool Profile(string? value)=>value is ReviewedPpsCandidateContract.Cpu or ReviewedPpsCandidateContract.Gpu;
    static bool ReviewRoot(string? value)=>value is {Length:31}&&value.StartsWith("review-",StringComparison.Ordinal)&&
        value[7..].All(c=>"0123456789abcdef".Contains(c));
    static bool Component(string? value)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>255||value is "." or ".."||value.EndsWith('.')||value.EndsWith(' ')||
            value.Any(c=>char.IsControl(c)||"\\/:<>\"|?*".Contains(c)))return false;
        string stem=value.Split('.')[0].ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")&&
            !(stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&
                (char.IsDigit(stem[3])||stem[3] is '¹' or '²' or '³'));
    }
    static bool Language(string? language)
    {
        try{return language is not null&&DerivedMedia.Language(language)==language;}
        catch(ArgumentException){return false;}
    }
    static void TrackReview(string[] originals,ReviewedTrack[] tracks)
    {
        Require(originals is {Length:<=10}&&tracks is {Length:>=1 and <=256}&&
            originals.All(Language)&&originals.Distinct(StringComparer.Ordinal).Count()==originals.Length&&
            tracks.All(t=>t is not null&&t.Index>=0&&Language(t.Language)&&t.Role is "main" or "commentary" or "descriptive" or "subtitle")&&
            tracks.Select(t=>t.Index).Distinct().Count()==tracks.Length,"bounded normalized explicit track/language review");
    }
    public static void ValidateRequest(CatalogCandidateSelectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Require(Id(request.CopyId)&&Id(request.AssetId)&&Profile(request.Profile)&&Scan(request.ExpectedScanId)&&
            request.ConfirmSourceComplete,"exact native scan/copy, strict profile and source completion review");
        TrackReview(request.OriginalLanguages,request.Tracks);
        Require(Encoding.UTF8.GetByteCount(ExecutionContract.Serialize(request))<=MaximumBytes,"oversized selection request");
    }

    // Opaque identifier, not a filesystem permission or authorization.
    // Canonical Windows drive syntax can be validated identically by the
    // Linux catalog and native local Manager. Physical path/identity checks
    // and explicit local source-root approval are separate native steps.
    public static string RootMappingIdentity(string rootId,string role,string windowsPath)
    {
        Require(ReviewRoot(rootId)&&role=="source"&&windowsPath is {Length:>=4 and <=240}&&
            char.IsAsciiLetter(windowsPath[0])&&windowsPath[1]==':'&&windowsPath[2]=='\\'&&
            windowsPath[3..].Split('\\').All(Component),"canonical native review folder mapping");
        string normalized=windowsPath.ToUpperInvariant();
        Require(rootId=="review-"+DerivedMedia.Digest(normalized)[..24],"native review folder root identity differs");
        return Digest(new{algorithm="catalog-native-root-mapping-v1",rootId,role,windowsPath=normalized});
    }

    public static void Validate(CatalogCandidateSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        Require(selection.Version==Version&&Id(selection.CopyId)&&Id(selection.AssetId)&&Id(selection.TitleId)&&Id(selection.EditionId)&&
            selection.TitleRevision>=0&&ReviewRoot(selection.CopyRootId)&&Component(selection.RelativePath)&&selection.RelativePath.Length<=240&&
            selection.CopyRole=="source"&&selection.CopyState=="observed"&&selection.Observation is not null&&
            Scan(selection.ScanId)&&Profile(selection.Profile)&&selection.ConfirmSourceComplete&&
            (selection.CopySha256 is null||Hex(selection.CopySha256,64))&&
            (selection.AssetSha256 is null||Hex(selection.AssetSha256,64))&&
            (selection.NativeRootMappingIdentity is null||Hex(selection.NativeRootMappingIdentity,64))&&
            selection.Blockers is {Length:<=16}&&selection.Blockers.All(x=>!string.IsNullOrWhiteSpace(x)&&x.Length<=240&&!x.Any(char.IsControl))&&
            selection.Blockers.Distinct(StringComparer.Ordinal).Count()==selection.Blockers.Length&&
            !selection.Executable&&!selection.ArchiveEligible,"immutable metadata-only catalog selection");
        _=selection.Observation!.ToFileObservation();
        TrackReview(selection.OriginalLanguages,selection.Tracks);
        Require(selection.Eligibility==Blocked&&selection.Blockers.Length>0||
            selection.Eligibility==ProofRequired&&selection.Blockers.Length==0&&selection.NativeRootMappingIdentity is not null&&
                (selection.CopySha256 is null||selection.AssetSha256 is null||selection.CopySha256==selection.AssetSha256),
            "selection advisory eligibility differs");
        Require(Encoding.UTF8.GetByteCount(ExecutionContract.Serialize(selection))<=MaximumBytes,"oversized selection");
    }
    public static void ValidateSelection(CatalogCandidateSelection selection)=>Validate(selection);
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,MaxDepth=32
    };
    public static CatalogCandidateSelection ReadApproved(byte[] canonicalUtf8,string approvedSelectionSha256)
    {
        Require(canonicalUtf8 is {Length:>0 and <=MaximumBytes},"bounded canonical selection bytes");
        var selection=JsonSerializer.Deserialize<CatalogCandidateSelection>(canonicalUtf8,Strict)
            ??throw new InvalidDataException("Missing catalog candidate selection.");
        Require(canonicalUtf8.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(selection))),
            "noncanonical catalog selection");
        ValidateApproved(selection,approvedSelectionSha256);
        return selection;
    }
    public static void ValidateApproved(CatalogCandidateSelection selection,string approvedSelectionSha256)
    {
        Validate(selection);
        Require(Hex(approvedSelectionSha256,64)&&Digest(selection)==approvedSelectionSha256&&
            selection.Eligibility==ProofRequired,"exact unblocked metadata-only selection digest required");
    }
    public static CatalogCandidateSelectionPreview Preview(CatalogCandidateSelection selection)
    {
        Validate(selection);
        string json=ExecutionContract.Serialize(selection);
        return new(selection,json,DerivedMedia.Digest(json));
    }

    // Independent catalog binding, not a native proof nor permission to
    // encode. The caller supplies an explicitly locally reviewed root
    // mapping identity and separately verifies its physical source and proof.
    public static void Match(CatalogCandidateSelection selection,string approvedSelectionSha256,
        ReviewedPpsCandidateCommand command,string locallyReviewedRootMappingIdentity)
    {
        ValidateApproved(selection,approvedSelectionSha256);
        ReviewedPpsCandidateContract.Validate(command);
        var review=command.SourceReview.Review;var source=review.Source;
        Require(selection.NativeRootMappingIdentity is not null&&selection.NativeRootMappingIdentity==locallyReviewedRootMappingIdentity&&
            command.Profile==selection.Profile&&command.TargetRootId=="stage"&&command.SourceReview.EditorialClockPolicy is null&&
            command.DtsDurationPolicy is null&&command.ConfirmFullTitle&&source.RootId=="source"&&
            review.SourceCopyId==selection.CopyId&&review.SourceAssetId==selection.AssetId&&
            source.RelativePath==selection.RelativePath&&source.Observation==selection.Observation.ToFileObservation()&&
            Hex(source.Sha256,64)&&Hex(command.SourceProofSha256,64)&&
            (selection.CopySha256 is null||selection.CopySha256==source.Sha256)&&
            (selection.AssetSha256 is null||selection.AssetSha256==source.Sha256)&&
            review.ConfirmSourceComplete==selection.ConfirmSourceComplete&&
            review.OriginalLanguages.SequenceEqual(selection.OriginalLanguages)&&review.Tracks.SequenceEqual(selection.Tracks),
            "candidate command differs from exact catalog source/track/root/profile review");
    }
}
