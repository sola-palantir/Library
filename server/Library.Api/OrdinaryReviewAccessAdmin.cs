using System.Diagnostics.CodeAnalysis;
using Library.Execution;

namespace Library.Api;

// Trusted local Docker-admin CLI only. No generic path/command/HTTP mint,
// no token accepted. Manager independently verifies exact owned Ready Docker
// container, image, volume, port, environment and the approved request digest.
internal static class OrdinaryReviewAccessAdmin
{
    const string DataRoot="/data";
    const int InternalPort=8080;
    static void Require([DoesNotReturnIf(false)]bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Ordinary review access refused: "+reason+".");}
    internal static async Task<int> Command(string[] args)
    {
        try
        {
            Require(args.Length==8&&args[0]=="--admin-review-access"&&OperatingSystem.IsLinux()&&Console.IsInputRedirected&&
                Environment.GetEnvironmentVariable("Library__DataPath")==DataRoot&&
                Environment.GetEnvironmentVariable("Library__ExecutionBackend")==ExecutionMode.Windows&&
                OrdinaryCatalogAuthorityService.NativeContainer(Environment.MachineName)&&
                Environment.GetEnvironmentVariable("LIBRARY_CONFIG") is null&&
                !Environment.GetEnvironmentVariables().Keys.Cast<object>().Select(k=>k.ToString()??"").Any(k=>
                    k.StartsWith("Library__ReadOnlyConnection",StringComparison.OrdinalIgnoreCase)||
                    k.StartsWith("Library__ReviewSession",StringComparison.OrdinalIgnoreCase)||
                    k.StartsWith("Library__Candidate",StringComparison.OrdinalIgnoreCase))&&
                !File.Exists(Path.Combine(DataRoot,"deployment-paused")),"exact ordinary current container administration required");
            Require(int.TryParse(args[6],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int port)&&
                args[6]==port.ToString(System.Globalization.CultureInfo.InvariantCulture),"canonical installed catalog port required");
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var ct=deadline.Token;
            var request=await ReadRequest(Console.OpenStandardInput(),ct);
            InstalledReviewAccess.ValidateRequest(request,args[1],args[2],args[3],args[4],args[5],port,args[7],DateTimeOffset.UtcNow);
            Require(Environment.MachineName==request.ContainerId[..12],"actual ordinary container hostname differs");
            var receipt=await ProvisionAsync(request,args[7],DataRoot,Environment.MachineName,InternalPort,ct);
            Console.WriteLine(ExecutionContract.Serialize(receipt));return 0;
        }
        catch(Exception)
        {
            Console.Error.WriteLine("Ordinary read-only access provisioning refused; no retry, replacement or renewal authorized.");return 1;
        }
    }
    internal static async Task<InstalledReviewAccessProvisionRequest> ReadRequest(Stream input,CancellationToken ct)
    {
        var bytes=new byte[InstalledReviewAccess.MaximumRequestBytes+1];int used=0;
        while(used<bytes.Length){int n=await input.ReadAsync(bytes.AsMemory(used),ct);if(n==0)break;used+=n;}
        return InstalledReviewAccess.ReadRequest(bytes.AsSpan(0,used).ToArray());
    }
    // Only fixed public command supplies /data and internal 8080; isolated
    // generated tests may invoke this with real temporary catalog/loopback.
    internal static async Task<InstalledReviewAccessProvisionReceipt> ProvisionAsync(InstalledReviewAccessProvisionRequest request,
        string approvedRequestSha256,string root,string hostname,int internalPort,CancellationToken ct)
    {
        InstalledReviewAccess.ValidateRequest(request,request.InstallationId,request.ManifestSha256,request.ContainerId,
            request.VolumeName,request.ImageId,request.CatalogPort,approvedRequestSha256,DateTimeOffset.UtcNow);
        Require(OrdinaryCatalogAuthorityService.NativeContainer(hostname)&&hostname==request.ContainerId[..12]&&
            !File.Exists(Path.Combine(root,"deployment-paused")),"actual running ordinary catalog required");
        var instance=await OrdinaryCatalogAuthorityAdmin.Instance(internalPort,request.ContainerId,ct);
        ct.ThrowIfCancellationRequested();
        var receipt=new OrdinaryReviewAccessStorage(root,hostname).Create(request,approvedRequestSha256,DateTimeOffset.UtcNow);
        Require(await OrdinaryCatalogAuthorityAdmin.Instance(internalPort,request.ContainerId,ct)==instance,
            "ordinary API restarted during provisioning; retain existing profile and review");
        return receipt;
    }
}
