using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Library.Api;

internal static class ManagedDispatchController
{
    internal static async Task<ManagedCandidateDispatchController> StartAsync(string home,string tools,string invocationSha,
        string commandSha,CancellationToken ct)
    {
        var exe=Environment.ProcessPath??throw new IOException("Missing exact qualification apphost.");
        if(!Path.GetFileName(exe).Equals("NativeReceiptQualification.exe",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Self-contained qualification apphost required.");
        var own=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string session=Guid.NewGuid().ToString("N");
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=new UTF8Encoding(false)};
        foreach(var arg in new[]{"--dispatch-child",home,tools,invocationSha,commandSha,
            Convert.ToBase64String(own.ExportSubjectPublicKeyInfo()),session})start.ArgumentList.Add(arg);
        Process process;
        try {process=Process.Start(start)??throw new IOException("Could not start isolated Companion child.");}
        catch {own.Dispose();throw;}
        return await ManagedCandidateDispatchController.AcceptLaunchedAsync(process,own,session,invocationSha,commandSha,
            QualificationProvenance.Commit,QualificationProvenance.Tree,ct);
    }
}
