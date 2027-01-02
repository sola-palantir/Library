using System.Diagnostics.CodeAnalysis;
using Library.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;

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
            Require(args.Length==8&&(args[0] is "--admin-review-access" or "--admin-review-access-renew")&&OperatingSystem.IsLinux()&&Console.IsInputRedirected&&
                OrdinaryInstalledEnvironment.IsExactCurrent()&&
                OrdinaryCatalogAuthorityService.NativeContainer(Environment.MachineName)&&
                !File.Exists(Path.Combine(DataRoot,"deployment-paused")),"exact ordinary current container administration required");
            Require(int.TryParse(args[6],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int port)&&
                args[6]==port.ToString(System.Globalization.CultureInfo.InvariantCulture),"canonical installed catalog port required");
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var ct=deadline.Token;
            if(args[0]=="--admin-review-access-renew")
            {
                var renewal=InstalledReviewAccess.ReadRenewalRequest(await ReadBytes(Console.OpenStandardInput(),InstalledReviewAccess.MaximumRenewalBytes,ct));
                InstalledReviewAccess.ValidateRenewal(renewal,args[1],args[2],args[3],args[4],args[5],port,args[7],DateTimeOffset.UtcNow);
                Require(Environment.MachineName==renewal.Request.ContainerId[..12],"actual ordinary container hostname differs");
                var renewed=await RenewAsync(renewal,args[7],DataRoot,Environment.MachineName,InternalPort,ct);
                Console.WriteLine(ExecutionContract.Serialize(renewed));return 0;
            }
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
        =>InstalledReviewAccess.ReadRequest(await ReadBytes(input,InstalledReviewAccess.MaximumRequestBytes,ct));
    static async Task<byte[]> ReadBytes(Stream input,int maximum,CancellationToken ct)
    {
        var bytes=new byte[maximum+1];int used=0;
        while(used<bytes.Length){int n=await input.ReadAsync(bytes.AsMemory(used),ct);if(n==0)break;used+=n;}
        return bytes.AsSpan(0,used).ToArray();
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

    internal static async Task<InstalledReviewAccessRenewalReceipt> RenewAsync(InstalledReviewAccessRenewalRequest renewal,
        string approvedRenewalSha256,string root,string hostname,int internalPort,CancellationToken ct)
    {
        var request=renewal.Request;
        InstalledReviewAccess.ValidateRenewal(renewal,request.InstallationId,request.ManifestSha256,request.ContainerId,
            request.VolumeName,request.ImageId,request.CatalogPort,approvedRenewalSha256,DateTimeOffset.UtcNow);
        Require(OrdinaryCatalogAuthorityService.NativeContainer(hostname)&&hostname==request.ContainerId[..12]&&
            !File.Exists(Path.Combine(root,"deployment-paused")),"actual running ordinary catalog required");
        var instance=await OrdinaryCatalogAuthorityAdmin.Instance(internalPort,request.ContainerId,ct);
        void ValidatePrior(OrdinaryReviewAccessRecord previous,DateTimeOffset now)
        {
            ct.ThrowIfCancellationRequested();
            // No new connection authority may be inferred from a missing row,
            // writable SQLite open, or uncertain old lease. Expiry/revocation
            // is irreversible for this exact previous immutable profile.
            var connection=new SqliteConnectionStringBuilder{DataSource=Path.Combine(root,"catalog.db"),
                Mode=SqliteOpenMode.ReadOnly,Pooling=false,DefaultTimeout=5}.ToString();
            using var db=new Catalog(new DbContextOptionsBuilder<Catalog>().UseSqlite(connection).Options);
            ReadOnlyConnection.RequireIrreversiblePrior(ReadOnlyConnection.ReadState(db),previous,now);
        }
        var receipt=new OrdinaryReviewAccessStorage(root,hostname).Renew(renewal,approvedRenewalSha256,DateTimeOffset.UtcNow,ValidatePrior);
        Require(await OrdinaryCatalogAuthorityAdmin.Instance(internalPort,request.ContainerId,ct)==instance,
            "ordinary API restarted during renewal; retained lineage requires review");
        return receipt;
    }
}
