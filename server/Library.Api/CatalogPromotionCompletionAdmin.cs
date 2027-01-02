using System.Diagnostics.CodeAnalysis;
using System.Buffers.Binary;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Library.Execution;

namespace Library.Api;

// A local-only Unix domain socket, not a Kestrel route. The fixed Docker
// admin entry is the sole ordinary writer; browser TCP cannot reach this
// transport. Both processes verify same-euid kernel peer credentials.
internal sealed class CatalogPromotionCompletionAdmin : BackgroundService
{
    readonly OrdinaryCatalogAuthorityService authority;
    readonly CatalogPromotionService promotions;
    readonly SemaphoreSlim mutations;
    readonly Socket listener;
    readonly string directory,path;
    const UnixFileMode OwnerDirectory=UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute;
    const UnixFileMode OwnerSocket=UnixFileMode.UserRead|UnixFileMode.UserWrite;
    [StructLayout(LayoutKind.Sequential)] struct Credentials {public int Pid;public uint Uid,Gid;}
    [DllImport("libc",SetLastError=true)] static extern int getsockopt(int fd,int level,int name,out Credentials result,ref uint size);
    [DllImport("libc")] static extern uint geteuid();
    static void Require([DoesNotReturnIf(false)] bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Trusted promotion completion refused: "+reason+".");}
    static void Peer(Socket socket)
    {
        uint length=(uint)Marshal.SizeOf<Credentials>();
        Require(OperatingSystem.IsLinux()&&getsockopt(checked((int)socket.Handle),1,17,out var peer,ref length)==0&&
            length==Marshal.SizeOf<Credentials>()&&peer.Pid>0&&peer.Uid==geteuid(),"same local administrative account required");
    }
    static string SocketPath(InstalledCatalogCurrencyInstance instance)
    {
        // Private listener uses only the service's internally generated GUID.
        // Full canonical authority validation is performed on both sides of
        // every external request with the actual complete Docker container ID.
        if(!Guid.TryParseExact(instance.CatalogInstanceId,"N",out var id)||id==Guid.Empty||instance.CatalogInstanceId!=id.ToString("N"))
            throw new InvalidDataException("Canonical private administration socket identifier required.");
        return "/tmp/lpc-"+instance.CatalogInstanceId+"/socket";
    }
    static void AssertPath(string directory,string path)
    {
        Require(OperatingSystem.IsLinux()&&(File.GetAttributes(directory)&FileAttributes.ReparsePoint)==0&&
            File.GetUnixFileMode(directory)==OwnerDirectory&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)==0&&
            File.GetUnixFileMode(path)==OwnerSocket,"private exact local socket namespace required");
    }
    internal CatalogPromotionCompletionAdmin(OrdinaryCatalogAuthorityService authority,CatalogPromotionService promotions,SemaphoreSlim mutations)
    {
        this.authority=authority;this.promotions=promotions;this.mutations=mutations;
        if(!OperatingSystem.IsLinux())throw new PlatformNotSupportedException("Linux local administrative channel required.");
        path=SocketPath(authority.Instance);directory=Path.GetDirectoryName(path)!;
        Require(!Directory.Exists(directory)&&!File.Exists(directory),"fresh private administration namespace required");
        Directory.CreateDirectory(directory,OwnerDirectory);
        Socket? candidate=null;
        try
        {
            candidate=new(AddressFamily.Unix,SocketType.Stream,ProtocolType.Unspecified);
            candidate.Bind(new UnixDomainSocketEndPoint(path));File.SetUnixFileMode(path,OwnerSocket);
            AssertPath(directory,path);candidate.Listen(2);listener=candidate;
        }
        catch
        {
            candidate?.Dispose();
            try{if(OperatingSystem.IsLinux()&&Directory.Exists(directory)&&File.GetUnixFileMode(directory)==OwnerDirectory)Directory.Delete(directory,false);}catch(IOException){}catch(UnauthorizedAccessException){}
            throw;
        }
    }
    static async Task<byte[]> ReadRequest(NetworkStream stream,CancellationToken ct)
    {
        var header=new byte[4];await stream.ReadExactlyAsync(header,ct);
        int length=BinaryPrimitives.ReadInt32BigEndian(header);
        Require(length is >0 and <=CatalogPromotionCompletionContract.MaximumRequestBytes,"bounded exact request frame required");
        var raw=new byte[length];await stream.ReadExactlyAsync(raw,ct);return raw;
    }
    static async Task WatchPeer(NetworkStream stream,CancellationTokenSource deadline,CancellationToken stop)
    {
        // No half-close or second request frame: the local Manager must be
        // connected while the atomic operation is pending. Extra input or a
        // disconnected peer cancels before commit whenever still possible.
        try{await stream.ReadExactlyAsync(new byte[1],stop);deadline.Cancel();}
        catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        catch(IOException){deadline.Cancel();}
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while(!stoppingToken.IsCancellationRequested)
        {
            Socket client;
            try{client=await listener.AcceptAsync(stoppingToken);}
            catch(OperationCanceledException)when(stoppingToken.IsCancellationRequested){break;}
            using(client)
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(45));var ct=deadline.Token;
                try
                {
                    Peer(client);AssertPath(directory,path);
                    using var stream=new NetworkStream(client,ownsSocket:false);
                    var raw=await ReadRequest(stream,ct);
                    var request=CatalogPromotionProvisionContract.Parse<CatalogPromotionCompletionRequest>(raw,CatalogPromotionCompletionContract.MaximumRequestBytes);
                    Require(authority.Enabled&&request.Authority is not null&&request.Authority.ContainerId is {Length:64}&&
                        request.Authority.ContainerId[..12]==authority.Instance.ContainerHostname,"exact current ordinary administration context required");
                    InstalledCatalogCurrency.ValidateInstance(authority.Instance,request.Authority.ContainerId);
                    using var endWatch=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var watching=WatchPeer(stream,deadline,endWatch.Token);
                    try
                    {
                        void Live()
                        {
                            ct.ThrowIfCancellationRequested();
                            Require(!client.Poll(0,SelectMode.SelectRead),"administrative peer disconnected or sent unexpected bytes");
                        }
                        // Same gate as every ordinary catalog HTTP mutation.
                        await mutations.WaitAsync(ct);
                        CatalogPromotionView completed;
                        try{Require(authority.Enabled,"ordinary authority unavailable");Live();completed=await promotions.CompleteAdmin(request,ct,Live);}
                        finally{mutations.Release();}
                        var response=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(completed));
                        Require(response.Length<=CatalogPromotionCompletionContract.MaximumResponseBytes,"bounded completion result required");
                        await stream.WriteAsync(response,ct);await stream.FlushAsync(ct);
                    }
                    finally{endWatch.Cancel();await watching;}
                }
                catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or
                    System.Text.Json.JsonException or SocketException or OperationCanceledException or Microsoft.EntityFrameworkCore.DbUpdateException or UnauthorizedAccessException)
                { /* Closed without success. Retain all native evidence; no retry. */ }
            }
        }
    }
    public override void Dispose()
    {
        listener.Dispose();
        // Remove only the exact private endpoint created by this instance.
        // A changed namespace is not cleaned automatically.
        try
        {
            if(OperatingSystem.IsLinux()&&(File.GetAttributes(directory)&FileAttributes.ReparsePoint)==0&&File.GetUnixFileMode(directory)==OwnerDirectory)
            {
                // Socket.Dispose may already have unlinked the endpoint.
                if(File.Exists(path)){AssertPath(directory,path);File.Delete(path);}
                Directory.Delete(directory,false);
            }
        }
        catch(IOException){}catch(UnauthorizedAccessException){}
        base.Dispose();
    }
    internal static async Task<CatalogPromotionView> Exchange(InstalledCatalogCurrencyInstance instance,CatalogPromotionCompletionRequest request,CancellationToken ct)
    {
        InstalledCatalogCurrency.ValidateInstance(instance,request.Authority.ContainerId);
        string path=SocketPath(instance);AssertPath(Path.GetDirectoryName(path)!,path);
        using var socket=new Socket(AddressFamily.Unix,SocketType.Stream,ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path),ct);Peer(socket);
        using var stream=new NetworkStream(socket,ownsSocket:false);
        var bytes=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(request));
        Require(bytes.Length is >0 and <=CatalogPromotionCompletionContract.MaximumRequestBytes,"bounded exact completion input required");
        var header=new byte[4];BinaryPrimitives.WriteInt32BigEndian(header,bytes.Length);
        await stream.WriteAsync(header,ct);await stream.WriteAsync(bytes,ct);await stream.FlushAsync(ct);
        return CatalogPromotionProvisionContract.Parse<CatalogPromotionView>(
            await OrdinaryCatalogPromotionAdmin.Read(stream,CatalogPromotionCompletionContract.MaximumResponseBytes,ct),CatalogPromotionCompletionContract.MaximumResponseBytes);
    }
    internal static async Task<int> Command(string[] args)
    {
        try
        {
            Require(args.Length==7&&args[0]=="--admin-candidate-promotion-complete"&&OperatingSystem.IsLinux()&&Console.IsInputRedirected&&
                OrdinaryInstalledEnvironment.IsExactCurrent()&&!File.Exists("/data/deployment-paused"),"fixed trusted ordinary container administration required");
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));var ct=deadline.Token;
            var raw=await OrdinaryCatalogPromotionAdmin.Read(Console.OpenStandardInput(),CatalogPromotionCompletionContract.MaximumRequestBytes,ct);
            var request=CatalogPromotionProvisionContract.Parse<CatalogPromotionCompletionRequest>(raw,CatalogPromotionCompletionContract.MaximumRequestBytes);
            var a=request.Authority;
            Require(a is not null&&a.InstallationId==args[1]&&a.ManifestSha256==args[2]&&a.ContainerId==args[3]&&a.VolumeName==args[4]&&a.ImageId==args[5]&&
                CatalogCandidatePromotionContract.Digest(request)==args[6],"independently approved exact administrative context/digest differs");
            var instance=await OrdinaryCatalogAuthorityAdmin.Instance(8080,a.ContainerId,ct);
            var completed=await Exchange(instance,request,ct);
            Require(await OrdinaryCatalogAuthorityAdmin.Instance(8080,a.ContainerId,ct)==instance,"ordinary API changed; retained publication requires review");
            Console.WriteLine(ExecutionContract.Serialize(completed));return 0;
        }
        catch(Exception){Console.Error.WriteLine("Ordinary promotion registration refused or uncertain; retained evidence requires review.");return 1;}
    }
}
