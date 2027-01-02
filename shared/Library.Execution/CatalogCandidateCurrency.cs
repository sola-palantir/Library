using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Execution;

// The port comes only from the installed Manager's retained installation
// configuration through the private supervised app launch. Neither the local
// plan nor any browser request can supply a host, URL, proxy or redirect.
public static class CatalogCandidateCurrency
{
    public const string PortEnvironment="Library__CandidateCatalogPort";
    public const string PortConfiguration="Library:CandidateCatalogPort";
    public const string VerificationPath="/api/media/candidate-selection/verify";
    const int MaximumResponse=4*CatalogCandidateSelectionContract.MaximumBytes+4096;
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json){PropertyNameCaseInsensitive=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=32};
    public static int ParsePort(string? value,int workspacePort)
    {
        if(!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int port)||port is <1024 or >65535||
            port==workspacePort||port.ToString(CultureInfo.InvariantCulture)!=value)
            throw new InvalidDataException("Exact separate installed catalog loopback port required.");
        return port;
    }
    public static void VerifyApproved(ManagedCandidateAppPlan plan,int catalogPort,CancellationToken cancellation=default)
    {
        if(!ManagedCandidateAppPlanContract.IsFullTitle(plan)||plan.CatalogSelectionSha256 is not {} sha)
            throw new InvalidDataException("Installed catalog selection binding required.");
        string path=Path.Combine(Path.GetDirectoryName(plan.InvocationPath)!,ManagedCandidateAppPlanContract.CatalogSelectionName);
        using var file=ManagedCandidateAppPlanContract.OpenVerifiedFile(path,sha);
        if(file.Length is <=0 or >CatalogCandidateSelectionContract.MaximumBytes)
            throw new InvalidDataException("Bounded canonical approved selection required.");
        byte[] bytes=new byte[checked((int)file.Length)];file.ReadExactly(bytes);
        VerifyAsync(catalogPort,bytes,sha,cancellation).GetAwaiter().GetResult();
    }

    public static async Task VerifyAsync(int catalogPort,byte[] canonicalSelection,string selectionSha256,CancellationToken cancellation=default)
    {
        if(catalogPort is <1024 or >65535)throw new InvalidDataException("Installed catalog port is invalid.");
        var selection=CatalogCandidateSelectionContract.ReadApproved(canonicalSelection,selectionSha256);
        var selectionJson=Utf8.GetString(canonicalSelection);
        var payload=ExecutionContract.Serialize(new CatalogCandidateSelectionVerifyRequest(selectionJson,selectionSha256));
        if(Utf8.GetByteCount(payload)>2*CatalogCandidateSelectionContract.MaximumBytes+4096)
            throw new InvalidDataException("Bounded catalog verification request required.");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));var ct=timeout.Token;
        using var client=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,
            AutomaticDecompression=DecompressionMethods.None,ConnectTimeout=TimeSpan.FromSeconds(5),UseCookies=false,
            MaxResponseHeadersLength=16}){Timeout=Timeout.InfiniteTimeSpan};
        using var request=new HttpRequestMessage(HttpMethod.Post,new Uri($"http://127.0.0.1:{catalogPort}{VerificationPath}"));
        request.Content=new StringContent(payload,Utf8);request.Content.Headers.ContentType=new MediaTypeHeaderValue("application/json");
        try
        {
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            if(response.StatusCode!=HttpStatusCode.OK||response.Content.Headers.ContentType?.MediaType!="application/json"||
                response.Content.Headers.ContentLength>MaximumResponse||response.Content.Headers.ContentEncoding.Count!=0)
                throw new InvalidDataException("Current catalog did not verify exact approved selection.");
            using var input=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var bytes=new byte[MaximumResponse+1];int used=0;
            while(used<bytes.Length)
            {
                int got=await input.ReadAsync(bytes.AsMemory(used),ct).ConfigureAwait(false);
                if(got==0)break;used+=got;
            }
            if(used is <1 or >MaximumResponse)throw new InvalidDataException("Catalog verification response exceeds bound.");
            var current=JsonSerializer.Deserialize<CatalogCandidateSelectionPreview>(bytes.AsSpan(0,used),Strict)
                ??throw new InvalidDataException("Current catalog verification response missing.");
            if(current.Selection is null||current.SelectionJson!=selectionJson||current.SelectionSha256!=selectionSha256||
                ExecutionContract.Serialize(current.Selection)!=selectionJson||CatalogCandidateSelectionContract.Digest(current.Selection)!=selectionSha256||
                CatalogCandidateSelectionContract.Digest(selection)!=selectionSha256)
                throw new InvalidDataException("Current catalog selection changed; approve a new exact plan.");
            CatalogCandidateSelectionContract.ValidateApproved(current.Selection,selectionSha256);
        }
        catch(Exception error)when(error is HttpRequestException or OperationCanceledException or JsonException or DecoderFallbackException)
        {throw new IOException("Exact current catalog verification unavailable; candidate remains unclaimed.",error);}
    }
}
