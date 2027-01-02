using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Library.Companion;
using Library.Execution;

namespace Library.Manager;

// Exact local Manager relay. It launches only the reviewed Companion apphost,
// never interprets protocol payloads, and creates no listener or credentials.
internal static class ManagedCandidateSession
{
    static void Require(bool ok)
    {
        if(!ok)throw new InvalidDataException("Exact locally approved candidate-session plan required.");
    }
    static string Hash(FileStream stream)
    {
        Require(stream.Length is >0 and <= (512L<<20));
        stream.Position=0;string result=Convert.ToHexStringLower(SHA256.HashData(stream));stream.Position=0;return result;
    }
    // Flush every bounded chunk: the controller and worker must observe
    // small hello/start/progress frames before either stream reaches EOF.
    // CopyToAsync followed by a single final flush can deadlock a buffered
    // redirected stdin writer during the handshake.
    static async Task Relay(Stream input,Stream output,CancellationToken ct)
    {
        byte[] buffer=new byte[65536];
        int count;
        while((count=await input.ReadAsync(buffer.AsMemory(),ct))!=0)
        {
            await output.WriteAsync(buffer.AsMemory(0,count),ct);
            await output.FlushAsync(ct);
        }
        await output.FlushAsync(ct);
    }
    static async Task ForwardInput(Stream upstream,Stream child,CancellationToken ct)
    {
        try{await Relay(upstream,child,ct);}
        finally{child.Dispose();} // EOF is delivered to the actual Companion
    }
    static Task ForwardOutput(Stream child,Stream downstream,CancellationToken ct)=>Relay(child,downstream,ct);
    static async Task DrainDiagnostics(Stream child,bool recovery)
    {
        // Only small fixed-schema native phase/category diagnostics permitted.
        // Continue draining after the cap so stderr cannot block the child.
        byte[] chunk=new byte[4096],line=new byte[192];int used=0,emitted=0;bool overflow=false;
        int n;
        while((n=await child.ReadAsync(chunk.AsMemory()))!=0)
        {
            for(int i=0;i<n;i++)
            {
                byte b=chunk[i];
                if(b==10)
                {
                    if(!overflow&&emitted<128)
                    {
                        var text=Encoding.ASCII.GetString(line,0,used).TrimEnd('\r');
                        const string prefix="dispatch-child phase=";
                        int separator=text.IndexOf(" category=",StringComparison.Ordinal);
                        if(text=="candidate-worker refused"||recovery&&text=="candidate-recovery-worker refused"||(text.StartsWith(prefix,StringComparison.Ordinal)&&separator>prefix.Length&&
                            text[prefix.Length..separator] is "local-invocation-preflight" or "write-hello" or "receive-start-frame" or
                                "decode-start-schema" or "validate-start-binding" or "recheck-start-inputs" or "native-execution" or
                                "recheck-native-result" or "receive-receipt-challenge" or "validate-receipt-challenge" or "native-receipt-reproof" or
                                "write-signed-receipt" or "receive-finish"&&
                            text[(separator+10)..] is "end-of-stream" or "cancelled" or "invalid-data" or "invalid-json" or "io" or
                                "cryptographic" or "argument" or "win32" or "other"))
                        {Console.Error.WriteLine(text);emitted++;}
                    }
                    used=0;overflow=false;
                }
                else if(used<line.Length)line[used++]=b;
                else overflow=true;
            }
        }
    }
    static async Task<bool> WaitChild(Process child,TimeSpan cooperative)
    {
        if(child.HasExited)return true;
        using var deadline=new CancellationTokenSource(cooperative);
        try{await child.WaitForExitAsync(deadline.Token);return true;}
        catch(OperationCanceledException)
        {
            if(!child.HasExited)
            {
                try{child.Kill(entireProcessTree:true);}catch(InvalidOperationException){/* exited */}
            }
            using var killed=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try{await child.WaitForExitAsync(killed.Token);}catch(OperationCanceledException){/* report uncertain */}
            return false;
        }
    }
    static void Ignore(Task pending)
    {
        // Console standard-input read may remain blocked on Windows after
        // child exit. Do not wait indefinitely; observe a later fault.
        _=pending.ContinueWith(t=>{_ = t.Exception;},CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
    }
    internal static async Task<int> RunAsync(string[] args)
    {
        if(args.Length!=5||args[0] is not ("candidate-session" or "candidate-recovery-session")||!OperatingSystem.IsWindows()||!Environment.Is64BitProcess||
            !Console.IsInputRedirected||!Console.IsOutputRedirected)
        {Console.Error.WriteLine("candidate-session refused");return 2;}
        try
        {
            string planPath=args[1],approvedSha=args[2],session=args[4];
            ExecutionContract.Hash(approvedSha);
            Require(Guid.TryParseExact(session,"N",out var id)&&id!=Guid.Empty&&id.ToString("N")==session);
            byte[] controller=Convert.FromBase64String(args[3]);
            Require(Convert.ToBase64String(controller)==args[3]);
            _=NativeReceiptRoundtrip.PublicKeyDigest(controller);
            Require(Path.IsPathFullyQualified(planPath)&&Path.GetFullPath(planPath)==planPath);
            using var planScope=new Scope(Path.GetDirectoryName(planPath)!);
            using var planFile=planScope.Read(Path.GetFileName(planPath));
            bool recovery=args[0]=="candidate-recovery-session";
            // Separate explicit plan parser and fixed child mode; the strict
            // candidate plan path and deadline are unchanged.
            ManagedCandidateAppPlan? candidatePlan=null;
            ManagedRecoveryPlan? recoveryPlan=null;
            if(recovery)recoveryPlan=ManagedRecoveryPlanContract.ReadApproved(planPath,approvedSha);
            else candidatePlan=ManagedCandidateAppPlanContract.ReadApproved(planPath,approvedSha);
            string managerPath=recoveryPlan?.ManagerExecutable??candidatePlan!.ManagerExecutable;
            string managerSha=recoveryPlan?.ManagerSha256??candidatePlan!.ManagerSha256;
            string companionPath=recoveryPlan?.CompanionExecutable??candidatePlan!.CompanionExecutable;
            string companionSha=recoveryPlan?.CompanionSha256??candidatePlan!.CompanionSha256;
            Require(Hash(planFile)==approvedSha);
            string? processPath=Environment.ProcessPath;
            Require(processPath is not null&&processPath.Equals(managerPath,StringComparison.OrdinalIgnoreCase)&&
                Path.GetFileName(processPath).Equals("Library.Manager.exe",StringComparison.OrdinalIgnoreCase)&&
                Path.GetFileName(companionPath).Equals("Library.Companion.exe",StringComparison.OrdinalIgnoreCase));
            using var managerScope=new Scope(Path.GetDirectoryName(managerPath)!);
            using var companionScope=new Scope(Path.GetDirectoryName(companionPath)!);
            using var managerExe=managerScope.Read(Path.GetFileName(managerPath));
            using var companionExe=companionScope.Read(Path.GetFileName(companionPath));
            var managerObservation=WindowsPublication.Observe(managerExe,true);
            var companionObservation=WindowsPublication.Observe(companionExe,true);
            var planObservation=WindowsPublication.Observe(planFile,true);
            Require(Hash(managerExe)==managerSha&&Hash(companionExe)==companionSha);
            var start=new ProcessStartInfo(companionPath)
            {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
                RedirectStandardOutput=true,RedirectStandardError=true,
                WorkingDirectory=Path.GetDirectoryName(companionPath)!
            };
            foreach(var argument in new[]{recovery?"candidate-recovery-worker":"candidate-worker",planPath,approvedSha,args[3],session})start.ArgumentList.Add(argument);
            using var timeout=new CancellationTokenSource(recovery?ManagedRecoveryPlanContract.Remaining(recoveryPlan!,DateTimeOffset.UtcNow):
                ManagedCandidateAppPlanContract.Remaining(candidatePlan!,DateTimeOffset.UtcNow));
            timeout.Token.ThrowIfCancellationRequested();
            using var child=Process.Start(start)??throw new IOException("Candidate worker process unavailable.");
            ConsoleCancelEventHandler cancel=(_,e)=>{e.Cancel=true;timeout.Cancel();};
            Console.CancelKeyPress+=cancel;
            using var input=Console.OpenStandardInput();using var output=Console.OpenStandardOutput();
            var childInput=child.StandardInput.BaseStream;
            Task upstream=Task.CompletedTask,downstream=Task.CompletedTask,stderr=Task.CompletedTask;
            bool clean=false;
            try
            {
                // Pump raw framed bytes in independent tasks. No line parsing,
                // deserialization or generic command execution in the relay.
                upstream=Task.Run(()=>ForwardInput(input,childInput,timeout.Token));
                downstream=Task.Run(()=>ForwardOutput(child.StandardOutput.BaseStream,output,timeout.Token));
                stderr=Task.Run(()=>DrainDiagnostics(child.StandardError.BaseStream,recovery));
                var exited=child.WaitForExitAsync();
                var cancellation=Task.Delay(Timeout.InfiniteTimeSpan,timeout.Token);
                var first=await Task.WhenAny(upstream,downstream,exited,cancellation);
                if(first==cancellation||timeout.IsCancellationRequested)throw new OperationCanceledException();
                if(first==upstream)await upstream; // parent EOF delivered by finally
                if(first==downstream)await downstream; // worker output EOF; expect exit
                if(first==downstream)childInput.Dispose();
                if(!await WaitChild(child,TimeSpan.FromSeconds(30)))throw new IOException("Candidate worker exit uncertain.");
                // The child may exit before the final output frame is drained.
                using var drain=new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await downstream.WaitAsync(drain.Token);await stderr.WaitAsync(drain.Token);
                Require(WindowsPublication.Observe(managerExe,true)==managerObservation&&Hash(managerExe)==managerSha&&
                    WindowsPublication.Observe(companionExe,true)==companionObservation&&Hash(companionExe)==companionSha&&
                    WindowsPublication.Observe(planFile,true)==planObservation&&Hash(planFile)==approvedSha);
                clean=child.ExitCode==0;
                return child.ExitCode;
            }
            catch(Exception)
            {
                childInput.Dispose(); // request cooperative disconnection first
                _=await WaitChild(child,TimeSpan.FromSeconds(30));
                Console.Error.WriteLine("candidate-session worker exit uncertain");
                return 3;
            }
            finally
            {
                timeout.Cancel();
                if(!clean&&!child.HasExited)
                {
                    childInput.Dispose();
                    _=await WaitChild(child,TimeSpan.FromSeconds(5));
                }
                Ignore(upstream);Ignore(downstream);Ignore(stderr);
                Console.CancelKeyPress-=cancel;
            }
        }
        catch(Exception)
        {
            Console.Error.WriteLine("candidate-session refused");return 2;
        }
    }
}
