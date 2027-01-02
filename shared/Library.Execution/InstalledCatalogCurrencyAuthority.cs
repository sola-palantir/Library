using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Execution;

// Separately provisioned exact installed catalog authority. Generated fixture
// and trusted ordinary container scopes are distinct; browser input cannot
// mint either authority. Responder private key remains inside its catalog service.
public sealed record InstalledCatalogCurrencyAuthority(int Version,string Scope,string InstallationId,
    string ManifestSha256,string CatalogInstanceId,string GenerationId,string PlanSha256,string SelectionSha256,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? FixtureEvidenceSha256,
    string ResponderPublicKeySpki,DateTimeOffset IssuedUtc,DateTimeOffset ExpiresUtc,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ContainerId=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? VolumeName=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ImageId=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? JobId=null);
public sealed record InstalledCatalogCurrencyChallenge(int Version,string AuthoritySha256,string PlanSha256,
    string SelectionSha256,string SelectionJson,string Nonce,DateTimeOffset RequestedUtc,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? JobId=null);
public sealed record InstalledCatalogCurrencyProof(int Version,string AuthoritySha256,string PlanSha256,
    string SelectionSha256,string CatalogInstanceId,string GenerationId,string ChallengeSha256,
    string Nonce,DateTimeOffset RespondedUtc,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? JobId=null);
public sealed record InstalledCatalogCurrencySignedProof(InstalledCatalogCurrencyProof Proof,string Signature);

// Sent only by the trusted fixed Docker-admin command on private stdin.
// Exact engine identity/volume/image are attested by the installed Manager;
// the Linux application has no Docker daemon access and checks the actual
// process hostname and per-process instance additionally.
public sealed record InstalledCatalogCurrencyProvisionRequest(int Version,string Scope,string InstallationId,
    string ManifestSha256,string ContainerId,string VolumeName,string ImageId,string JobId,string GenerationId,
    string PlanSha256,string SelectionSha256,string SelectionJson,DateTimeOffset PlanExpiresUtc);
public sealed record InstalledCatalogCurrencyInstance(int Version,string Scope,string CatalogInstanceId,string ContainerHostname);

public static class InstalledCatalogCurrency
{
    public const string Scope="generated-installed-catalog-currency-v1";
    public const string OrdinaryScope="installed-catalog-currency-v1";
    public const string InstancePath="/api/media/candidate-selection/native-instance";
    public const string AuthorityFile="candidate-currency-authority.json";
    public static string AuthorityFileName(string jobId,bool ordinary)
    {
        if(!ordinary)return AuthorityFile;
        Require(Id(jobId),"canonical ordinary candidate job identity required");
        return "candidate-currency-authority-"+jobId+".json";
    }
    public const string Path="/api/media/candidate-selection/verify-native";
    public const int MaximumAuthorityBytes=8192;
    public const int MaximumRequestBytes=2*CatalogCandidateSelectionContract.MaximumBytes+4096;
    public const int MaximumProvisionBytes=MaximumRequestBytes;
    const int MaximumProofBytes=8192;
    static readonly TimeSpan ChallengeLifetime=TimeSpan.FromSeconds(15);
    // Windows and the ordinary Linux Docker service have distinct UTC clocks.
    // Only their ordering comparisons permit this bounded difference; both
    // clocks still enforce the actual authority interval and nonce lifetime.
    static TimeSpan ClockOrderingTolerance(InstalledCatalogCurrencyAuthority authority)=>
        authority.Scope==OrdinaryScope?TimeSpan.FromSeconds(1):TimeSpan.Zero;
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json){PropertyNameCaseInsensitive=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=32};
    static void Require([DoesNotReturnIf(false)] bool ok,string message)
    {if(!ok)throw new InvalidDataException("Installed catalog authority refused: "+message+".");}
    public static string Digest<T>(T x)=>NativeReceiptRoundtrip.Digest(x);
    static bool Hash(string? x)=>x is {Length:64}&&x.All(c=>"0123456789abcdef".Contains(c))&&x.Any(c=>c!='0');
    static bool Id(string? x)=>Guid.TryParseExact(x,"N",out var g)&&g!=Guid.Empty&&x==g.ToString("N");
    static bool Volume(string? value,string installation)
    {
        string prefix="library-"+installation+"-";
        return value is not null&&value.Length==prefix.Length+32+5&&value.StartsWith(prefix,StringComparison.Ordinal)&&value.EndsWith("-data",StringComparison.Ordinal)&&
            Id(value[prefix.Length..^5]);
    }
    public static void ValidateInstance(InstalledCatalogCurrencyInstance instance,string containerId)
    {
        Require(instance is not null&&instance.Version==1&&instance.Scope==OrdinaryScope&&Id(instance.CatalogInstanceId)&&
            Hash(containerId)&&instance.ContainerHostname==containerId[..12],"actual ordinary catalog process instance differs");
    }
    public static void ValidateProvisionRequest(InstalledCatalogCurrencyProvisionRequest request,string installationId,
        string manifestSha256,string containerId,string volumeName,string imageId,DateTimeOffset now)
    {
        Require(request is not null&&request.Version==1&&request.Scope==OrdinaryScope&&Id(installationId)&&Hash(manifestSha256)&&
            Hash(containerId)&&Volume(volumeName,installationId)&&imageId is {Length:71}&&imageId.StartsWith("sha256:",StringComparison.Ordinal)&&Hash(imageId[7..])&&
            request.InstallationId==installationId&&request.ManifestSha256==manifestSha256&&request.ContainerId==containerId&&
            request.VolumeName==volumeName&&request.ImageId==imageId&&Id(request.JobId)&&Id(request.GenerationId)&&
            Hash(request.PlanSha256)&&Hash(request.SelectionSha256)&&request.PlanExpiresUtc.Offset==TimeSpan.Zero&&now.Offset==TimeSpan.Zero&&
            request.PlanExpiresUtc>now&&request.PlanExpiresUtc-now<=TimeSpan.FromHours(24)&&
            request.SelectionJson is {Length:>0 and <=CatalogCandidateSelectionContract.MaximumBytes}&&
            Utf8.GetByteCount(ExecutionContract.Serialize(request))<=MaximumProvisionBytes,
            "bounded exact trusted ordinary container/plan provision request");
        _=CatalogCandidateSelectionContract.ReadApproved(Utf8.GetBytes(request.SelectionJson),request.SelectionSha256);
    }
    public static InstalledCatalogCurrencyAuthority CreateOrdinaryAuthority(InstalledCatalogCurrencyProvisionRequest request,
        InstalledCatalogCurrencyInstance instance,string responderPublicKeySpki,DateTimeOffset now)
    {
        ValidateProvisionRequest(request,request.InstallationId,request.ManifestSha256,request.ContainerId,request.VolumeName,request.ImageId,now);
        ValidateInstance(instance,request.ContainerId);
        var expires=request.PlanExpiresUtc<now.AddMinutes(10)?request.PlanExpiresUtc:now.AddMinutes(10);
        var result=new InstalledCatalogCurrencyAuthority(1,OrdinaryScope,request.InstallationId,request.ManifestSha256,instance.CatalogInstanceId,
            request.GenerationId,request.PlanSha256,request.SelectionSha256,null,responderPublicKeySpki,now,expires,
            request.ContainerId,request.VolumeName,request.ImageId,request.JobId);
        Validate(result,Digest(result),request.InstallationId,request.ManifestSha256,request.PlanSha256,request.SelectionSha256,now);
        return result;
    }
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
        Require(authority.Version==1&&Id(authority.InstallationId)&&Id(authority.CatalogInstanceId)&&Id(authority.GenerationId)&&
            (authority.Scope==Scope&&Hash(authority.FixtureEvidenceSha256)&&authority.ContainerId is null&&authority.VolumeName is null&&authority.ImageId is null&&authority.JobId is null||
             authority.Scope==OrdinaryScope&&authority.FixtureEvidenceSha256 is null&&Hash(authority.ContainerId)&&Volume(authority.VolumeName,authority.InstallationId)&&
                authority.ImageId is {Length:71} image&&image.StartsWith("sha256:",StringComparison.Ordinal)&&Hash(image[7..])&&Id(authority.JobId))&&
            authority.InstallationId==installationId&&Hash(manifestSha256)&&authority.ManifestSha256==manifestSha256&&
            Hash(planSha256)&&authority.PlanSha256==planSha256&&Hash(selectionSha256)&&authority.SelectionSha256==selectionSha256&&
            Hash(independentlyApprovedSha256)&&Digest(authority)==independentlyApprovedSha256&&
            authority.IssuedUtc.Offset==TimeSpan.Zero&&authority.ExpiresUtc.Offset==TimeSpan.Zero&&now.Offset==TimeSpan.Zero&&
            authority.IssuedUtc<=now&&now<authority.ExpiresUtc&&authority.ExpiresUtc-authority.IssuedUtc<=TimeSpan.FromMinutes(10),
            "exact independently reviewed installation, manifest, generation and plan required");
        _=Key(authority.ResponderPublicKeySpki);
    }
    public static InstalledCatalogCurrencyChallenge Challenge(InstalledCatalogCurrencyAuthority authority,string authoritySha256,
        byte[] selectionBytes,DateTimeOffset now)
    {
        Validate(authority,authoritySha256,authority.InstallationId,authority.ManifestSha256,authority.PlanSha256,authority.SelectionSha256,now);
        _=CatalogCandidateSelectionContract.ReadApproved(selectionBytes,authority.SelectionSha256);
        var request=new InstalledCatalogCurrencyChallenge(1,authoritySha256,authority.PlanSha256,authority.SelectionSha256,
            Utf8.GetString(selectionBytes),Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)),now,authority.JobId);
        ValidateChallengeCore(authority,authoritySha256,request,now,false);
        return request;
    }
    public static void ValidateChallenge(InstalledCatalogCurrencyAuthority authority,string authoritySha256,
        InstalledCatalogCurrencyChallenge request,DateTimeOffset now)=>
        ValidateChallengeCore(authority,authoritySha256,request,now,true);
    static void ValidateChallengeCore(InstalledCatalogCurrencyAuthority authority,string authoritySha256,
        InstalledCatalogCurrencyChallenge request,DateTimeOffset now,bool responderClock)
    {
        Validate(authority,authoritySha256,authority.InstallationId,authority.ManifestSha256,authority.PlanSha256,authority.SelectionSha256,now);
        Require(request.Version==1&&request.AuthoritySha256==authoritySha256&&request.PlanSha256==authority.PlanSha256&&
            request.SelectionSha256==authority.SelectionSha256&&request.JobId==authority.JobId&&Hash(request.Nonce)&&
            request.SelectionJson is {Length:>0 and <=CatalogCandidateSelectionContract.MaximumBytes}&&
            Utf8.GetByteCount(ExecutionContract.Serialize(request))<=MaximumRequestBytes,
            "mismatched native applicability challenge");
        Require(request.RequestedUtc.Offset==TimeSpan.Zero&&request.RequestedUtc>=authority.IssuedUtc&&
            request.RequestedUtc<authority.ExpiresUtc&&
            request.RequestedUtc-now<=(responderClock?ClockOrderingTolerance(authority):TimeSpan.Zero)&&
            now-request.RequestedUtc<=ChallengeLifetime,"stale or out-of-window native applicability challenge time");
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
            authority.GenerationId,Digest(request),request.Nonce,now,authority.JobId);
    }
    public static void Verify(InstalledCatalogCurrencyAuthority authority,string authoritySha256,
        InstalledCatalogCurrencyChallenge expected,InstalledCatalogCurrencySignedProof signed,DateTimeOffset now)
    {
        ValidateChallengeCore(authority,authoritySha256,expected,now,false);
        var p=signed.Proof;
        Require(p is not null&&p.Version==1&&p.AuthoritySha256==authoritySha256&&p.PlanSha256==authority.PlanSha256&&
            p.SelectionSha256==authority.SelectionSha256,"signed proof authority, plan or selection differs");
        Require(p.CatalogInstanceId==authority.CatalogInstanceId&&p.GenerationId==authority.GenerationId&&p.JobId==authority.JobId,
            "signed proof catalog instance, generation or job differs");
        Require(p.ChallengeSha256==Digest(expected)&&p.Nonce==expected.Nonce,"signed proof challenge or nonce differs");
        Require(p.RespondedUtc.Offset==TimeSpan.Zero&&p.RespondedUtc>=authority.IssuedUtc&&p.RespondedUtc<authority.ExpiresUtc,
            "signed proof timestamp outside exact authority interval");
        var tolerance=ClockOrderingTolerance(authority);
        Require(expected.RequestedUtc-p.RespondedUtc<=tolerance&&p.RespondedUtc-now<=tolerance,
            "signed proof UTC ordering outside allowed clock difference");
        Require(signed.Signature is {Length:88},"signed proof signature length differs");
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
        long monotonicStart=Stopwatch.GetTimestamp();
        var challenge=Challenge(authority,authoritySha,selectionBytes,DateTimeOffset.UtcNow);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(ChallengeLifetime);var ct=timeout.Token;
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
            ct.ThrowIfCancellationRequested();
            Require(Stopwatch.GetElapsedTime(monotonicStart)<=ChallengeLifetime,"native applicability challenge exceeded monotonic lifetime");
            Verify(authority,authoritySha,challenge,signed,DateTimeOffset.UtcNow);
            Require(Stopwatch.GetElapsedTime(monotonicStart)<=ChallengeLifetime,"native applicability proof exceeded monotonic lifetime");
        }
        catch(Exception error)when(error is HttpRequestException or OperationCanceledException or JsonException or DecoderFallbackException)
        {throw new IOException("Authenticated installed catalog verification unavailable; no claim authorized.",error);}
    }
}
