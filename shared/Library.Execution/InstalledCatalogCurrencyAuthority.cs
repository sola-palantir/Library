using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Execution;

// Separately provisioned, exact generated qualification installation only.
// An ordinary existing install or browser cannot mint this authority. The
// responder private key remains in the isolated generated catalog service.
public sealed record InstalledCatalogCurrencyAuthority(int Version,string Scope,string InstallationId,
    string ManifestSha256,string CatalogInstanceId,string GenerationId,string PlanSha256,string SelectionSha256,
    string FixtureEvidenceSha256,string ResponderPublicKeySpki,DateTimeOffset IssuedUtc,DateTimeOffset ExpiresUtc);
public sealed record InstalledCatalogCurrencyChallenge(int Version,string AuthoritySha256,string PlanSha256,
    string SelectionSha256,string SelectionJson,string Nonce,DateTimeOffset RequestedUtc);
public sealed record InstalledCatalogCurrencyProof(int Version,string AuthoritySha256,string PlanSha256,
    string SelectionSha256,string CatalogInstanceId,string GenerationId,string ChallengeSha256,
    string Nonce,DateTimeOffset RespondedUtc);
public sealed record InstalledCatalogCurrencySignedProof(InstalledCatalogCurrencyProof Proof,string Signature);

public static class InstalledCatalogCurrency
{
    public const string Scope="generated-installed-catalog-currency-v1";
    public const string AuthorityFile="candidate-currency-authority.json";
    public const string Path="/api/media/candidate-selection/verify-native";
    public const int MaximumAuthorityBytes=8192;
    public const int MaximumRequestBytes=2*CatalogCandidateSelectionContract.MaximumBytes+4096;
    const int MaximumProofBytes=8192;
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json){PropertyNameCaseInsensitive=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=32};
    static void Require([DoesNotReturnIf(false)] bool ok,string message)
    {if(!ok)throw new InvalidDataException("Installed catalog authority refused: "+message+".");}
    public static string Digest<T>(T x)=>NativeReceiptRoundtrip.Digest(x);
    static bool Hash(string? x)=>x is {Length:64}&&x.All(c=>"0123456789abcdef".Contains(c))&&x.Any(c=>c!='0');
    static bool Id(string? x)=>Guid.TryParseExact(x,"N",out var g)&&g!=Guid.Empty&&x==g.ToString("N");
    static byte[] Key(string x)
    {
        Require(x is {Length:>0 and <=180},"bounded installed responder key");
        try
        {
            byte[] result=Convert.FromBase64String(x);
            Require(Convert.ToBase64String(result)==x,"canonical responder key");
            _=NativeReceiptRoundtrip.PublicKeyDigest(result);return result;
        }
        catch(FormatException error){throw new InvalidDataException("Invalid installed responder key.",error);}
    }
    public static InstalledCatalogCurrencyAuthority Read(byte[] bytes,string independentlyApprovedSha256,
        string installationId,string manifestSha256,string planSha256,string selectionSha256,DateTimeOffset now)
    {
        Require(bytes is {Length:>0 and <=MaximumAuthorityBytes},"bounded exact locally provisioned authority");
        var authority=JsonSerializer.Deserialize<InstalledCatalogCurrencyAuthority>(bytes,Strict)
            ??throw new InvalidDataException("Missing installed catalog authority.");
        Require(bytes.AsSpan().SequenceEqual(Utf8.GetBytes(ExecutionContract.Serialize(authority))),"canonical local authority bytes");
        Validate(authority,independentlyApprovedSha256,installationId,manifestSha256,planSha256,selectionSha256,now);
        return authority;
    }
    public static void Validate(InstalledCatalogCurrencyAuthority authority,string independentlyApprovedSha256,
        string installationId,string manifestSha256,string planSha256,string selectionSha256,DateTimeOffset now)
    {
        Require(authority.Version==1&&authority.Scope==Scope&&Id(authority.InstallationId)&&Id(authority.CatalogInstanceId)&&Id(authority.GenerationId)&&
            authority.InstallationId==installationId&&Hash(manifestSha256)&&authority.ManifestSha256==manifestSha256&&
            Hash(authority.FixtureEvidenceSha256)&&Hash(planSha256)&&authority.PlanSha256==planSha256&&Hash(selectionSha256)&&authority.SelectionSha256==selectionSha256&&
            Hash(independentlyApprovedSha256)&&Digest(authority)==independentlyApprovedSha256&&
            authority.IssuedUtc.Offset==TimeSpan.Zero&&authority.ExpiresUtc.Offset==TimeSpan.Zero&&now.Offset==TimeSpan.Zero&&
            authority.IssuedUtc<=now&&now<authority.ExpiresUtc&&authority.ExpiresUtc-authority.IssuedUtc<=TimeSpan.FromMinutes(10),
            "exact independently reviewed generated installation, manifest, generation and plan required");
        _=Key(authority.ResponderPublicKeySpki);
    }
    public static InstalledCatalogCurrencyChallenge Challenge(InstalledCatalogCurrencyAuthority authority,string authoritySha256,
        byte[] selectionBytes,DateTimeOffset now)
    {
        Validate(authority,authoritySha256,authority.InstallationId,authority.ManifestSha256,authority.PlanSha256,authority.SelectionSha256,now);
        _=CatalogCandidateSelectionContract.ReadApproved(selectionBytes,authority.SelectionSha256);
        var request=new InstalledCatalogCurrencyChallenge(1,authoritySha256,authority.PlanSha256,authority.SelectionSha256,
            Utf8.GetString(selectionBytes),Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)),now);
        ValidateChallenge(authority,authoritySha256,request,now);
        return request;
    }
    public static void ValidateChallenge(InstalledCatalogCurrencyAuthority authority,string authoritySha256,
        InstalledCatalogCurrencyChallenge request,DateTimeOffset now)
    {
        Validate(authority,authoritySha256,authority.InstallationId,authority.ManifestSha256,authority.PlanSha256,authority.SelectionSha256,now);
        Require(request.Version==1&&request.AuthoritySha256==authoritySha256&&request.PlanSha256==authority.PlanSha256&&
            request.SelectionSha256==authority.SelectionSha256&&Hash(request.Nonce)&&request.RequestedUtc.Offset==TimeSpan.Zero&&
            request.RequestedUtc<=now&&now-request.RequestedUtc<=TimeSpan.FromSeconds(15)&&
            request.SelectionJson is {Length:>0 and <=CatalogCandidateSelectionContract.MaximumBytes}&&
            Utf8.GetByteCount(ExecutionContract.Serialize(request))<=MaximumRequestBytes,
            "stale or mismatched native applicability challenge");
        _=CatalogCandidateSelectionContract.ReadApproved(Utf8.GetBytes(request.SelectionJson),request.SelectionSha256);
    }
    // Only the trusted provisioned catalog service calls this after its live
    // ReadOnlyReview revalidated the actual current catalog row/scan/grant.
    // This class never creates a private key or signs a caller's assertion.
    public static InstalledCatalogCurrencyProof Observation(InstalledCatalogCurrencyAuthority authority,string authoritySha256,
        InstalledCatalogCurrencyChallenge request,CatalogCandidateSelectionPreview actual,DateTimeOffset now)
    {
        ValidateChallenge(authority,authoritySha256,request,now);
        Require(actual.SelectionJson==request.SelectionJson&&actual.SelectionSha256==request.SelectionSha256&&
            ExecutionContract.Serialize(actual.Selection)==request.SelectionJson&&Digest(actual.Selection)==request.SelectionSha256,
            "the current native catalog row/scan differs from the exact approved selection");
        return new(1,authoritySha256,authority.PlanSha256,authority.SelectionSha256,authority.CatalogInstanceId,
            authority.GenerationId,Digest(request),request.Nonce,now);
    }
    public static void Verify(InstalledCatalogCurrencyAuthority authority,string authoritySha256,
        InstalledCatalogCurrencyChallenge expected,InstalledCatalogCurrencySignedProof signed,DateTimeOffset now)
    {
        ValidateChallenge(authority,authoritySha256,expected,now);
        var p=signed.Proof;
        Require(p is not null&&p.Version==1&&p.AuthoritySha256==authoritySha256&&p.PlanSha256==authority.PlanSha256&&
            p.SelectionSha256==authority.SelectionSha256&&p.CatalogInstanceId==authority.CatalogInstanceId&&p.GenerationId==authority.GenerationId&&
            p.ChallengeSha256==Digest(expected)&&p.Nonce==expected.Nonce&&p.RespondedUtc.Offset==TimeSpan.Zero&&
            expected.RequestedUtc<=p.RespondedUtc&&p.RespondedUtc<=now&&signed.Signature is {Length:88},
            "signed proof does not bind the fresh challenge and current installed catalog");
        byte[] signature;
        try{signature=Convert.FromBase64String(signed.Signature);}
        catch(FormatException error){throw new InvalidDataException("Catalog proof signature encoding.",error);}
        using var key=ECDsa.Create();var spki=Key(authority.ResponderPublicKeySpki);key.ImportSubjectPublicKeyInfo(spki,out _);
        Require(signature.Length==64&&Convert.ToBase64String(signature)==signed.Signature&&
            key.VerifyData(Utf8.GetBytes(ExecutionContract.Serialize(p)),signature,HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation),"catalog proof is not signed by the independently provisioned responder");
    }
    public static void VerifyApproved(ManagedCandidateAppPlan plan,string planSha,int port,
        InstalledCatalogCurrencyAuthority authority,string authoritySha,CancellationToken cancellation=default)
    {
        Require(plan.CatalogSelectionSha256 is not null&&ManagedCandidateAppPlanContract.IsFullTitle(plan)&&Digest(plan)==planSha,
            "exact reviewed catalog plan required");
        Validate(authority,authoritySha,authority.InstallationId,authority.ManifestSha256,planSha,plan.CatalogSelectionSha256,DateTimeOffset.UtcNow);
        string path=System.IO.Path.Combine(System.IO.Path.GetDirectoryName(plan.InvocationPath)!,ManagedCandidateAppPlanContract.CatalogSelectionName);
        using var file=ManagedCandidateAppPlanContract.OpenVerifiedFile(path,plan.CatalogSelectionSha256);
        Require(file.Length is >0 and <=CatalogCandidateSelectionContract.MaximumBytes,"bounded exact catalog selection");
        var bytes=new byte[checked((int)file.Length)];file.ReadExactly(bytes);
        VerifyAsync(port,authority,authoritySha,bytes,cancellation).GetAwaiter().GetResult();
    }
    public static async Task VerifyAsync(int port,InstalledCatalogCurrencyAuthority authority,string authoritySha,
        byte[] selectionBytes,CancellationToken cancellation=default)
    {
        Require(port is >=1024 and <=65535,"fixed installed catalog port");
        var challenge=Challenge(authority,authoritySha,selectionBytes,DateTimeOffset.UtcNow);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));var ct=timeout.Token;
        using var http=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false,
            AutomaticDecompression=DecompressionMethods.None,ConnectTimeout=TimeSpan.FromSeconds(5),MaxResponseHeadersLength=16})
            {Timeout=Timeout.InfiniteTimeSpan};
        using var request=new HttpRequestMessage(HttpMethod.Post,new Uri($"http://127.0.0.1:{port}{Path}"));
        request.Content=new StringContent(ExecutionContract.Serialize(challenge),Utf8);
        request.Content.Headers.ContentType=new MediaTypeHeaderValue("application/json");
        try
        {
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            Require(response.StatusCode==HttpStatusCode.OK&&response.Content.Headers.ContentType?.MediaType=="application/json"&&
                response.Content.Headers.ContentLength is not >MaximumProofBytes&&response.Content.Headers.ContentEncoding.Count==0,
                "actual installed catalog responder unavailable");
            using var stream=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var bytes=new byte[MaximumProofBytes+1];int used=0;
            while(used<bytes.Length){int got=await stream.ReadAsync(bytes.AsMemory(used),ct).ConfigureAwait(false);if(got==0)break;used+=got;}
            Require(used is >0 and <=MaximumProofBytes,"bounded signed proof");
            var signed=JsonSerializer.Deserialize<InstalledCatalogCurrencySignedProof>(bytes.AsSpan(0,used),Strict)
                ??throw new InvalidDataException("Installed responder proof missing.");
            Verify(authority,authoritySha,challenge,signed,DateTimeOffset.UtcNow);
        }
        catch(Exception error)when(error is HttpRequestException or OperationCanceledException or JsonException or DecoderFallbackException)
        {throw new IOException("Authenticated installed catalog verification unavailable; no claim authorized.",error);}
    }
}
