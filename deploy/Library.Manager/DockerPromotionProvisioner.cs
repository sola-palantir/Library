using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Library.Execution;

namespace Library.Manager;

// Local trusted Docker daemon administrative path only. The browser cannot
// choose a container, command, stdout key, destination path or config grant.
// Exact current Ready release and independently approved plan are supplied by
// the Manager holding the installation maintenance lease.
internal sealed record VerifiedPromotionCatalogContainer(string Id,string ImageId,string VolumeName,string ContainerName);
internal static class DockerPromotionProvisioner
{
    static void Require(bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Installed catalog provisioning refused: "+reason+".");}
    static bool Hash(string? x)=>x is {Length:64}&&x.All(c=>char.IsAsciiHexDigitLower(c))&&x.Any(c=>c!='0');
    static VerifiedPromotionCatalogContainer ToPromotion(VerifiedOwnedCatalogContainer owned)=>
        new(owned.Id,owned.ImageId,owned.VolumeName,owned.ContainerName);
    // Same exact installed command, workdir, user, mounts, loopback and
    // allowlisted environment as the established PR37 ordinary authority.
    // The existing review-access Inspect additionally bounds process IO and time.
    internal static VerifiedPromotionCatalogContainer VerifyInspection(Installation installation,Release release,string containerJson,string volumeJson)=>
        ToPromotion(DockerReviewAccessProvisioner.VerifyInspection(installation,release,containerJson,volumeJson));
    internal static VerifiedPromotionCatalogContainer Inspect(Installation installation,Release release)=>
        ToPromotion(DockerReviewAccessProvisioner.Inspect(installation,release));
    internal static string[] ExactProvisionArguments(VerifiedPromotionCatalogContainer container,CatalogPromotionProvisionRequest request)
    {
        Require(container.Id==request.ContainerId&&container.ImageId==request.ImageId&&container.VolumeName==request.VolumeName&&Hash(container.Id),
            "verified Docker engine identity differs from exact provision request");
        return ["exec","-i",container.Id,"dotnet","/app/Library.Api.dll","--admin-candidate-promotion",
            request.InstallationId,request.ManifestSha256,request.ContainerId,request.VolumeName,request.ImageId,CatalogCandidatePromotionContract.Digest(request)];
    }
    static async Task<byte[]> ReadBounded(Stream stream,int maximum,CancellationToken ct)
    {
        byte[] bytes=new byte[maximum+1];int used=0;
        while(used<bytes.Length){int n=await stream.ReadAsync(bytes.AsMemory(used),ct);if(n==0)break;used+=n;}
        Require(used<=maximum,"Docker admin response exceeded bound");return bytes.AsSpan(0,used).ToArray();
    }
    internal static async Task<byte[]> Execute(VerifiedPromotionCatalogContainer container,CatalogPromotionProvisionRequest request,CancellationToken token)
    {
        byte[] raw=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(request));
        Require(raw.Length is >0 and <=CatalogPromotionProvisionContract.MaximumRequestBytes,"bounded canonical trusted stdin");
        var start=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in ExactProvisionArguments(container,request))start.ArgumentList.Add(arg);
        using var process=Process.Start(start)??throw new IOException("Trusted Docker administrative command unavailable.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));var ct=deadline.Token;
        var stdout=ReadBounded(process.StandardOutput.BaseStream,8192,ct);
        var stderr=ReadBounded(process.StandardError.BaseStream,8192,ct);
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(raw,ct);
            await process.StandardInput.BaseStream.FlushAsync(ct);process.StandardInput.Close();
            await process.WaitForExitAsync(ct);
            var response=await stdout;_ = await stderr;
            Require(process.ExitCode==0&&response.Length>0,"trusted fixed Docker provision command refused; no retry");
            // CLI writes canonical public JSON followed by at most one LF.
            int length=response.Length;
            if(response[length-1]==10)length--;
            if(length>0&&response[length-1]==13)length--;
            return response.AsSpan(0,length).ToArray();
        }
        catch
        {
            // Never retry after uncertain Docker exec, even if a create-only
            // record might have been written. No container/volume mutation
            // or arbitrary subprocess termination beyond this owned CLI.
            if(!process.HasExited)try{process.Kill(entireProcessTree:true);}catch{}
            throw;
        }
    }
    internal static string[] ExactAdmissionArguments(VerifiedPromotionCatalogContainer container,CatalogPromotionNativeAdmissionRequest request)
    {
        var a=request.Authority??throw new InvalidDataException("Exact retained promotion authority required.");
        Require(container.Id==a.ContainerId&&container.ImageId==a.ImageId&&container.VolumeName==a.VolumeName&&Hash(container.Id)&&
            request.Action is CatalogPromotionNativeAdmissionContract.Start or CatalogPromotionNativeAdmissionContract.Cancel,
            "exact retained ordinary container and admission action required");
        return ["exec","-i",container.Id,"dotnet","/app/Library.Api.dll","--admin-candidate-promotion-admission",
            a.InstallationId,a.ManifestSha256,a.ContainerId,a.VolumeName,a.ImageId,CatalogCandidatePromotionContract.Digest(request)];
    }
    internal static async Task<CatalogPromotionNativeAdmissionReceipt> AdmitAsync(VerifiedPromotionCatalogContainer container,CatalogPromotionNativeAdmissionRequest request,CancellationToken token)
    {
        byte[] raw=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(request));
        Require(raw.Length is >0 and <=CatalogPromotionNativeAdmissionContract.MaximumRequestBytes,"bounded exact native admission request");
        var start=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in ExactAdmissionArguments(container,request))start.ArgumentList.Add(arg);
        using var child=Process.Start(start)??throw new IOException("Trusted Docker promotion admission unavailable.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(45));var ct=deadline.Token;
        var stdout=ReadBounded(child.StandardOutput.BaseStream,CatalogPromotionNativeAdmissionContract.MaximumReceiptBytes+2,ct);
        var stderr=ReadBounded(child.StandardError.BaseStream,8192,ct);
        try
        {
            await child.StandardInput.BaseStream.WriteAsync(raw,ct);await child.StandardInput.BaseStream.FlushAsync(ct);child.StandardInput.Close();
            await child.WaitForExitAsync(ct);var response=await stdout;_=await stderr;
            Require(child.ExitCode==0&&response.Length>0,"trusted fixed native admission refused or uncertain; no retry");
            int length=response.Length;if(response[length-1]==10)length--;if(length>0&&response[length-1]==13)length--;
            var receipt=CatalogPromotionProvisionContract.Parse<CatalogPromotionNativeAdmissionReceipt>(response.AsSpan(0,length).ToArray(),CatalogPromotionNativeAdmissionContract.MaximumReceiptBytes);
            CatalogPromotionNativeAdmissionContract.ValidateReceipt(request,receipt,ordinaryCrossClock:true);return receipt;
        }
        catch{if(!child.HasExited)try{child.Kill(entireProcessTree:true);}catch{}throw;}
    }

    internal static string[] ExactCompletionArguments(VerifiedPromotionCatalogContainer container,CatalogPromotionCompletionRequest request)
    {
        var a=request.Authority??throw new InvalidDataException("Exact retained promotion authority required.");
        Require(container.Id==a.ContainerId&&container.ImageId==a.ImageId&&container.VolumeName==a.VolumeName&&Hash(container.Id)&&
            request.Scope==CatalogPromotionCompletionContract.Scope&&request.RegistrationOnly&&request.ExpectedRevision==1,
            "exact retained ordinary container and registration-only action required");
        return ["exec","-i",container.Id,"dotnet","/app/Library.Api.dll","--admin-candidate-promotion-complete",
            a.InstallationId,a.ManifestSha256,a.ContainerId,a.VolumeName,a.ImageId,CatalogCandidatePromotionContract.Digest(request)];
    }
    internal static async Task<byte[]> CompleteAsync(VerifiedPromotionCatalogContainer container,CatalogPromotionCompletionRequest request,CancellationToken token)
    {
        byte[] raw=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(request));
        Require(raw.Length is >0 and <=CatalogPromotionCompletionContract.MaximumRequestBytes,"bounded exact local completion request");
        var start=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in ExactCompletionArguments(container,request))start.ArgumentList.Add(arg);
        using var child=Process.Start(start)??throw new IOException("Trusted Docker promotion completion unavailable.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(45));var ct=deadline.Token;
        var stdout=ReadBounded(child.StandardOutput.BaseStream,CatalogPromotionCompletionContract.MaximumResponseBytes+2,ct);
        var stderr=ReadBounded(child.StandardError.BaseStream,8192,ct);
        try
        {
            await child.StandardInput.BaseStream.WriteAsync(raw,ct);await child.StandardInput.BaseStream.FlushAsync(ct);child.StandardInput.Close();
            await child.WaitForExitAsync(ct);var response=await stdout;_=await stderr;
            Require(child.ExitCode==0&&response.Length>0,"trusted fixed completion refused or uncertain; no retry");
            int length=response.Length;if(response[length-1]==10)length--;if(length>0&&response[length-1]==13)length--;
            return response.AsSpan(0,length).ToArray();
        }
        catch{if(!child.HasExited)try{child.Kill(entireProcessTree:true);}catch{}throw;}
    }

}
