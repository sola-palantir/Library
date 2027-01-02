using System.Diagnostics;
using System.Text.Json;
using Library.Execution;

internal static partial class NativeReceiptQualification
{
    // Qualification executable only. All inputs come from the independently
    // proven generated installation and never from a product API or user media.
    static async Task<JsonElement> RenderedBrowser(string scratch,string mode,int port,object parameters,CancellationToken ct)
    {
        Require(OperatingSystem.IsWindows()&&ReviewNamed(scratch,"library-installed-review-access-ci-")&&
            mode is "selection" or "start" or "candidate-terminal" or "promotion-approve" or "promotion-completed" or "promotion-cancelled",
            "Generated isolated rendered browser scope required.");
        string script=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","browser","qualify-installed-rendered.cjs"));
        Require(File.Exists(script)&&!File.Exists(Path.Combine(scratch,mode+".png")),"Fresh exact packaged browser actor required.");
        var json=System.Text.Json.Nodes.JsonNode.Parse(ExecutionContract.Serialize(parameters))!.AsObject();
        json["scratch"]=scratch;json["mode"]=mode;json["port"]=port;
        string input=json.ToJsonString(ExecutionContract.Json);
        Require(input.Length<8192,"Generated browser actor input exceeded bound.");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var start=new ProcessStartInfo("node.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        start.ArgumentList.Add(script);
        using var child=Process.Start(start)??throw new IOException("Packaged rendered browser actor unavailable.");
        try
        {
            var stdout=ReviewBounded(child.StandardOutput.BaseStream,8192,timeout.Token);
            var stderr=ReviewBounded(child.StandardError.BaseStream,2048,timeout.Token);
            await child.StandardInput.WriteAsync(input.AsMemory(),timeout.Token);child.StandardInput.Close();
            await child.WaitForExitAsync(timeout.Token);
            string output=Utf8.GetString(await stdout),error=Utf8.GetString(await stderr).Trim();
            if(child.ExitCode!=0)
            {
                // Fixed diagnostic category only. Never relay raw browser logs.
                string diagnostic=System.Text.RegularExpressions.Regex.IsMatch(error,@"^Rendered generated qualification refused: [a-z-]+ \([A-Za-z]+\)$")?error:"Rendered generated qualification refused.";
                throw new IOException(diagnostic);
            }
            using var doc=JsonDocument.Parse(output);
            var result=doc.RootElement;
            Require(result.GetProperty("passed").GetBoolean()&&Text(result,"mode")==mode&&
                Hash(Path.Combine(scratch,mode+".png"))==Text(result,"screenshotSha256"),
                "Actual generated rendered browser evidence differs.");
            return result.Clone();
        }
        finally
        {
            if(!child.HasExited){child.Kill(entireProcessTree:true);child.WaitForExit(5000);}
        }
    }
}
