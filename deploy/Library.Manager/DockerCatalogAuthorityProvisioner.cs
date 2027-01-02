using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Execution;

namespace Library.Manager;

// Local trusted Docker daemon administrative path only. The browser cannot
// choose a container, command, stdout key, destination path or config grant.
// Exact current Ready release and independently approved plan are supplied by
// the Manager holding the installation maintenance lease.
internal sealed record VerifiedOwnedCatalogContainer(string Id,string ImageId,string VolumeName,string ContainerName);
internal static class DockerCatalogAuthorityProvisioner
{
    static void Require(bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Installed catalog provisioning refused: "+reason+".");}
    static bool Hash(string? x)=>x is {Length:64}&&x.All(c=>char.IsAsciiHexDigitLower(c))&&x.Any(c=>c!='0');
    static string S(JsonElement j,string name)=>j.GetProperty(name).GetString()??throw new InvalidDataException("Missing installed container evidence.");
    static JsonElement Single(string text)
    {
        Require(text.Length is >0 and <=65536,"bounded Docker inspection evidence");
        using var doc=JsonDocument.Parse(text,new JsonDocumentOptions{MaxDepth=32,AllowDuplicateProperties=false});
        Require(doc.RootElement.ValueKind==JsonValueKind.Array&&doc.RootElement.GetArrayLength()==1,"exact single Docker object");
        return doc.RootElement[0].Clone();
    }
    internal static VerifiedOwnedCatalogContainer VerifyInspection(Installation installation,Release release,string containerJson,string volumeJson)
    {
        var container=Single(containerJson);var volume=Single(volumeJson);
        string id=S(container,"Id");var config=container.GetProperty("Config");
        var state=container.GetProperty("State");var host=container.GetProperty("HostConfig");
        Require(Hash(id)&&S(container,"Name")=="/"+release.Container&&S(container,"Image")==release.ImageId&&
            S(config.GetProperty("Labels"),"com.library.install")==installation.Id&&S(config,"Hostname")==id[..12]&&
            state.GetProperty("Running").GetBoolean()&&S(state.GetProperty("Health"),"Status")=="healthy"&&
            host.GetProperty("ReadonlyRootfs").GetBoolean(),"actual current owned healthy retained container required");
        Require(config.GetProperty("Entrypoint").ValueKind==JsonValueKind.Array&&
            config.GetProperty("Entrypoint").EnumerateArray().Select(x=>x.GetString()).SequenceEqual(new[]{"dotnet","Library.Api.dll"})&&
            (config.GetProperty("Cmd").ValueKind==JsonValueKind.Null||
                config.GetProperty("Cmd").ValueKind==JsonValueKind.Array&&config.GetProperty("Cmd").GetArrayLength()==0)&&
            S(config,"WorkingDir")=="/app"&&S(config,"User")=="app",
            "exact retained image entrypoint with no alternate command, work directory or user required");
        Require(S(volume,"Name")==release.Volume&&S(volume.GetProperty("Labels"),"com.library.install")==installation.Id&&
            S(volume,"Driver")=="local","actual current owned local catalog volume required");
        var mounts=container.GetProperty("Mounts").EnumerateArray().Where(m=>S(m,"Type")!="tmpfs").ToArray();
        Require(mounts.Length==1&&S(mounts[0],"Type")=="volume"&&S(mounts[0],"Name")==release.Volume&&
            S(mounts[0],"Destination")=="/data"&&mounts[0].GetProperty("RW").GetBoolean(),"exact catalog-only data mount required");
        var bindings=host.GetProperty("PortBindings");
        Require(bindings.EnumerateObject().Count()==1&&bindings.TryGetProperty("8080/tcp",out var ports)&&ports.GetArrayLength()==1&&
            S(ports[0],"HostIp")=="127.0.0.1"&&S(ports[0],"HostPort")==installation.Port.ToString(CultureInfo.InvariantCulture),
            "exact installed catalog-only loopback binding required");
        var env=config.GetProperty("Env").EnumerateArray().Select(e=>e.GetString()??"").ToArray();
        Require(OrdinaryInstalledEnvironment.IsExactDockerInspection(env),
            "exact ordinary installed catalog-only environment; alternate, legacy or fixture configuration refused");
        return new(id,release.ImageId,release.Volume,release.Container);
    }
    internal static VerifiedOwnedCatalogContainer Inspect(Installation installation,Release release)=>
        VerifyInspection(installation,release,DockerRuntime.Run("container","inspect",release.Container),
            DockerRuntime.Run("volume","inspect",release.Volume));
    internal static string[] ExactProvisionArguments(VerifiedOwnedCatalogContainer container,InstalledCatalogCurrencyProvisionRequest request)
    {
        Require(container.Id==request.ContainerId&&container.ImageId==request.ImageId&&container.VolumeName==request.VolumeName&&Hash(container.Id),
            "verified Docker engine identity differs from exact provision request");
        return ["exec","-i",container.Id,"dotnet","Library.Api.dll","--admin-candidate-authority",
            request.InstallationId,request.ManifestSha256,request.ContainerId,request.VolumeName,request.ImageId];
    }
    static async Task<byte[]> ReadBounded(Stream stream,int maximum,CancellationToken ct)
    {
        byte[] bytes=new byte[maximum+1];int used=0;
        while(used<bytes.Length){int n=await stream.ReadAsync(bytes.AsMemory(used),ct);if(n==0)break;used+=n;}
        Require(used<=maximum,"Docker admin response exceeded bound");return bytes.AsSpan(0,used).ToArray();
    }
    static async Task<byte[]> Execute(VerifiedOwnedCatalogContainer container,InstalledCatalogCurrencyProvisionRequest request,CancellationToken token)
    {
        byte[] raw=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(request));
        Require(raw.Length is >0 and <=InstalledCatalogCurrency.MaximumProvisionBytes,"bounded canonical trusted stdin");
        var start=new ProcessStartInfo("docker"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in ExactProvisionArguments(container,request))start.ArgumentList.Add(arg);
        using var process=Process.Start(start)??throw new IOException("Trusted Docker administrative command unavailable.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));var ct=deadline.Token;
        var stdout=ReadBounded(process.StandardOutput.BaseStream,InstalledCatalogCurrency.MaximumAuthorityBytes+2,ct);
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
    internal static async Task<(InstalledCatalogCurrencyAuthority Authority,string Sha256,byte[] Bytes)> Provision(
        Installation installation,Release release,ManagedCandidateAppPlan plan,string approvedPlanSha,
        byte[] canonicalSelection,CancellationToken ct=default)
    {
        Require(ManagedCandidateAppPlanContract.IsFullTitle(plan)&&plan.CatalogSelectionSha256 is not null&&
            NativeReceiptRoundtrip.Digest(plan)==approvedPlanSha&&plan.Command.DtsDurationPolicy is null&&
            plan.Command.SourceReview.EditorialClockPolicy is null&&plan.ApprovedUntilUtc is not null,
            "exact independently approved strict source plan required");
        _=CatalogCandidateSelectionContract.ReadApproved(canonicalSelection,plan.CatalogSelectionSha256!);
        var owned=Inspect(installation,release);
        var request=new InstalledCatalogCurrencyProvisionRequest(1,InstalledCatalogCurrency.OrdinaryScope,
            installation.Id,release.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId,
            plan.Command.JobId,Guid.NewGuid().ToString("N"),approvedPlanSha,plan.CatalogSelectionSha256!,
            Encoding.UTF8.GetString(canonicalSelection),plan.ApprovedUntilUtc!.Value);
        InstalledCatalogCurrency.ValidateProvisionRequest(request,installation.Id,release.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId,DateTimeOffset.UtcNow);
        var bytes=await Execute(owned,request,ct);
        string sha=Convert.ToHexStringLower(SHA256.HashData(bytes));
        var authority=InstalledCatalogCurrency.Read(bytes,sha,installation.Id,release.ManifestSha256,
            approvedPlanSha,request.SelectionSha256,DateTimeOffset.UtcNow);
        Require(authority.Scope==InstalledCatalogCurrency.OrdinaryScope&&authority.ContainerId==owned.Id&&
            authority.VolumeName==owned.VolumeName&&authority.ImageId==owned.ImageId&&authority.JobId==request.JobId&&
            authority.GenerationId==request.GenerationId&&authority.ExpiresUtc<=request.PlanExpiresUtc&&
            Inspect(installation,release)==owned,"exact actual current owned responder differs after provision");
        await InstalledCatalogCurrency.VerifyAsync(installation.Port,authority,sha,canonicalSelection,ct);
        Require(Inspect(installation,release)==owned,"current installed container changed during authenticated challenge");
        return(authority,sha,bytes);
    }
}
