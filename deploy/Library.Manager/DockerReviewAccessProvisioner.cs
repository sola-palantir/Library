using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Library.Execution;

namespace Library.Manager;

// Fixed trusted local Docker-admin operation, no browser-issued command,
// source/tool path, raw token or generic stdin adapter.
internal static class DockerReviewAccessProvisioner
{
    static void Require(bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Installed review access provision refused: "+reason+".");}
    internal static VerifiedOwnedCatalogContainer VerifyInspection(Installation installation,Release release,string containerJson,string volumeJson)=>
        DockerCatalogAuthorityProvisioner.VerifyInspection(installation,release,containerJson,volumeJson);
    internal static VerifiedOwnedCatalogContainer Inspect(Installation installation,Release release)=>
        InspectAsync(installation,release,CancellationToken.None).GetAwaiter().GetResult();
    static async Task<VerifiedOwnedCatalogContainer> InspectAsync(Installation installation,Release release,CancellationToken token)
    {
        async Task<string> Read(string kind,string name)
        {
            // Bounded fixed read-only inspect commands; don't dump Docker
            // configuration or its environment into the operator output.
            var start=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var a in new[]{kind,"inspect",name})start.ArgumentList.Add(a);
            using var proc=Process.Start(start)??throw new IOException("Fixed Docker inspection unavailable.");
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);limit.CancelAfter(TimeSpan.FromSeconds(15));
            var stdout=ReadBounded(proc.StandardOutput.BaseStream,65536,limit.Token);
            var stderr=ReadBounded(proc.StandardError.BaseStream,8192,limit.Token);
            try
            {
                await proc.WaitForExitAsync(limit.Token);var bytes=await stdout;_=await stderr;
                Require(proc.ExitCode==0,"current owned Docker inspection refused");return new UTF8Encoding(false,true).GetString(bytes);
            }
            catch{if(!proc.HasExited)try{proc.Kill(entireProcessTree:true);}catch{}throw;}
        }
        return VerifyInspection(installation,release,await Read("container",release.Container),await Read("volume",release.Volume));
    }
    internal static InstalledReviewAccessProvisionRequest Request(Installation installation,Release release,
        VerifiedOwnedCatalogContainer owned,ReviewConnectionProfile profile)
    {
        Require(owned.ImageId==release.ImageId&&owned.VolumeName==release.Volume&&owned.ContainerName==release.Container,"current owned catalog binding differs");
        return new(1,InstalledReviewAccess.Scope,installation.Id,release.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId,
            installation.Port,profile,InstalledReviewAccess.Digest(profile));
    }
    internal static string[] ExactArguments(VerifiedOwnedCatalogContainer owned,InstalledReviewAccessProvisionRequest request,
        string approvedSha,DateTimeOffset now)
    {
        InstalledReviewAccess.ValidateRequest(request,request.InstallationId,request.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId,
            request.CatalogPort,approvedSha,now);
        return ["exec","-i",owned.Id,"dotnet","Library.Api.dll","--admin-review-access",
            request.InstallationId,request.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId,
            request.CatalogPort.ToString(CultureInfo.InvariantCulture),approvedSha];
    }
    internal static string[] ExactRenewalArguments(VerifiedOwnedCatalogContainer owned,InstalledReviewAccessRenewalRequest renewal,
        string approvedSha,DateTimeOffset now)
    {
        var request=renewal.Request;
        InstalledReviewAccess.ValidateRenewal(renewal,request.InstallationId,request.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId,
            request.CatalogPort,approvedSha,now);
        return ["exec","-i",owned.Id,"dotnet","Library.Api.dll","--admin-review-access-renew",
            request.InstallationId,request.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId,
            request.CatalogPort.ToString(CultureInfo.InvariantCulture),approvedSha];
    }
    static async Task<byte[]> ReadBounded(Stream stream,int max,CancellationToken ct)
    {
        var bytes=new byte[max+1];int used=0;
        while(used<bytes.Length){int n=await stream.ReadAsync(bytes.AsMemory(used),ct);if(n==0)break;used+=n;}
        Require(used<=max,"bounded fixed Docker response required");return bytes[..used];
    }
    internal static async Task<(InstalledReviewAccessProvisionReceipt Receipt,byte[] Bytes)> Provision(Installation installation,
        Release release,VerifiedOwnedCatalogContainer independentlyReviewed,InstalledReviewAccessProvisionRequest request,string approvedSha,CancellationToken token)
    {
        Require(await InspectAsync(installation,release,token)==independentlyReviewed,"current owned container changed before provision");
        InstalledReviewAccess.ValidateRequest(request,installation.Id,release.ManifestSha256,independentlyReviewed.Id,
            release.Volume,release.ImageId,installation.Port,approvedSha,DateTimeOffset.UtcNow);
        byte[] raw=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(request));
        var start=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in ExactArguments(independentlyReviewed,request,approvedSha,DateTimeOffset.UtcNow))start.ArgumentList.Add(arg);
        using var proc=Process.Start(start)??throw new IOException("Fixed trusted Docker review provision unavailable.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(45));var ct=deadline.Token;
        var stdout=ReadBounded(proc.StandardOutput.BaseStream,InstalledReviewAccess.MaximumReceiptBytes+2,ct);
        var stderr=ReadBounded(proc.StandardError.BaseStream,8192,ct);
        try
        {
            await proc.StandardInput.BaseStream.WriteAsync(raw,ct);await proc.StandardInput.BaseStream.FlushAsync(ct);proc.StandardInput.Close();
            await proc.WaitForExitAsync(ct);var result=await stdout;_=await stderr;
            Require(proc.ExitCode==0&&result.Length>0,"fixed review provision refused; retain local credential, no retry");
            int length=result.Length;if(result[length-1]==10)length--;if(length>0&&result[length-1]==13)length--;
            byte[] receiptBytes=result[..length];var receipt=InstalledReviewAccess.ReadReceipt(receiptBytes,request,approvedSha);
            Require(await InspectAsync(installation,release,ct)==independentlyReviewed&&request.Profile.Active(DateTimeOffset.UtcNow),
                "current owned catalog changed or local authorization expired; no renewal");
            return(receipt,receiptBytes);
        }
        catch{if(!proc.HasExited)try{proc.Kill(entireProcessTree:true);}catch{}throw;}
    }
    internal static async Task<(InstalledReviewAccessRenewalReceipt Receipt,byte[] Bytes)> Renew(Installation installation,
        Release release,VerifiedOwnedCatalogContainer independentlyReviewed,InstalledReviewAccessRenewalRequest renewal,
        string approvedSha,CancellationToken token)
    {
        Require(await InspectAsync(installation,release,token)==independentlyReviewed,"current owned container changed before renewal");
        InstalledReviewAccess.ValidateRenewal(renewal,installation.Id,release.ManifestSha256,independentlyReviewed.Id,
            release.Volume,release.ImageId,installation.Port,approvedSha,DateTimeOffset.UtcNow);
        byte[] raw=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(renewal));
        Require(raw.Length is >0 and <=InstalledReviewAccess.MaximumRenewalBytes,"bounded canonical renewal required");
        var start=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in ExactRenewalArguments(independentlyReviewed,renewal,approvedSha,DateTimeOffset.UtcNow))start.ArgumentList.Add(arg);
        using var proc=Process.Start(start)??throw new IOException("Fixed trusted Docker review renewal unavailable.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(45));var ct=deadline.Token;
        var stdout=ReadBounded(proc.StandardOutput.BaseStream,InstalledReviewAccess.MaximumReceiptBytes+2,ct);
        var stderr=ReadBounded(proc.StandardError.BaseStream,8192,ct);
        try
        {
            await proc.StandardInput.BaseStream.WriteAsync(raw,ct);await proc.StandardInput.BaseStream.FlushAsync(ct);proc.StandardInput.Close();
            await proc.WaitForExitAsync(ct);var result=await stdout;_=await stderr;
            Require(proc.ExitCode==0&&result.Length>0,"fixed renewal refused; retain new credential, no retry");
            int length=result.Length;if(result[length-1]==10)length--;if(length>0&&result[length-1]==13)length--;
            byte[] receiptBytes=result[..length];var receipt=InstalledReviewAccess.ReadRenewalReceipt(receiptBytes,renewal,approvedSha);
            Require(await InspectAsync(installation,release,ct)==independentlyReviewed&&renewal.Request.Profile.Active(DateTimeOffset.UtcNow),
                "current owned catalog changed or new local authorization expired");
            return(receipt,receiptBytes);
        }
        catch{if(!proc.HasExited)try{proc.Kill(entireProcessTree:true);}catch{}throw;}
    }

}
