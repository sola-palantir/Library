using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Companion;
using Library.Execution;
using Microsoft.Win32.SafeHandles;

// Durable observation of one exact read-only child invocation. This cannot
// create/retry a worker, accept a terminal result, or register a background
// service. If the supervisor disappears, absence of exit.json is uncertainty.
public static class AbandonedRecoverySupervisor
{
    const string Algorithm="reviewed-pps-abandoned-supervised-observation-v1";
    const string ChildName="run-reviewed-pps-abandoned-verification.ps1";
    const string CompletionAlgorithm="reviewed-pps-abandoned-staging-completion-supervised-v1";
    const string CompletionChildName="run-reviewed-pps-abandoned-completion.ps1";
    const string CompletionSupervisorName="run-reviewed-pps-abandoned-completion-supervised.ps1";
    const long MaxStdout=2L<<20,MaxStderr=256L<<10;
    const int MaxInput=524288;
    static void Require([DoesNotReturnIf(false)] bool pass,string message)
    {if(!pass)throw new IOException("Recovery supervisor refused: "+message);}
    static string Hash(FileStream file)
    {file.Position=0;var hash=Convert.ToHexStringLower(SHA256.HashData(file));file.Position=0;return hash;}
    static string HashBytes(byte[] value)=>Convert.ToHexStringLower(SHA256.HashData(value));
    static string Absolute(string path)
    {
        Require(Path.IsPathFullyQualified(path)&&Path.GetFullPath(path)==path&&Path.TrimEndingDirectorySeparator(path)==path&&
            path.Length>=4&&char.IsAsciiLetter(path[0])&&path[1]==':'&&path[2]=='\\'&&!path[3..].Contains(':')&&
            !path.Contains('/'),"canonical local Windows path required");
        return path;
    }
    static bool Under(string child,string root)=>child.Equals(root,StringComparison.OrdinalIgnoreCase)||child.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase);
    static bool Overlap(string a,string b)=>Under(a,b)||Under(b,a);
    static string Physical(Scope scope)
    {
        Require(new DriveInfo(Path.GetPathRoot(scope.Root)!).DriveFormat=="NTFS","local NTFS required");
        using var handle=CreateFile(scope.Root,0,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
        if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
        var buffer=new StringBuilder(32768);
        uint n=FinalPath(handle,buffer,(uint)buffer.Capacity,1);
        Require(n>0&&n<buffer.Capacity&&buffer.ToString().StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase),"physical NTFS identity unavailable");
        return buffer.ToString().TrimEnd('\\');
    }
    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",EntryPoint="GetFinalPathNameByHandleW",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern uint FinalPath(SafeFileHandle handle,StringBuilder path,uint size,uint flags);
    static byte[] Read(FileStream file,int maximum)
    {
        Require(file.Length is >0&&file.Length<=maximum,"bounded nonempty input required");
        file.Position=0;var bytes=new byte[checked((int)file.Length)];file.ReadExactly(bytes);
        Require(file.ReadByte()==-1,"input changed while reading");file.Position=0;return bytes;
    }
    static void WriteNew(Scope scope,string name,object value)
    {
        using var file=WindowsPublication.Open(scope,name+".partial");
        var bytes=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(value));file.Write(bytes);file.Flush(true);
        // Atomic no-overwrite publication of the evidence marker only,
        // never of media. Interruption leaves an unmistakable partial marker.
        WindowsPublication.Publish(scope,file,name);
    }
    static FileStream Log(Scope scope,string name)
    {
        var file=new FileStream(scope.Resolve(name),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read);
        try{_=WindowsPublication.Observe(file,true);return file;}catch{file.Dispose();throw;}
    }
    static async Task PumpAsync(Stream input,FileStream output,long maximum,CancellationToken ct)
    {
        byte[] buffer=new byte[32768];long total=0;int n;
        while((n=await input.ReadAsync(buffer.AsMemory(),ct))!=0)
        {
            Require(n<=maximum-total,"bounded child output exceeded");
            await output.WriteAsync(buffer.AsMemory(0,n),ct);output.Flush(true);total+=n;
        }
    }
    static bool False(JsonElement value,string key)=>value.GetProperty(key).ValueKind==JsonValueKind.False;
    static string Text(JsonElement value,string key)=>value.GetProperty(key).GetString()??throw new IOException("Missing approved evidence field.");
    static void MatchApproval(JsonElement value,string[] approvals)
    {
        string[] fields=["invocationSha256","reviewSha256","historicalInvocationSha256","historicalCommandSha256","sourceProofSha256","candidateSha256"];
        Require(fields.Select(f=>Text(value,f)).SequenceEqual(approvals)&&
            Text(value,"algorithm")==WindowsHevcUnspecifiedOutputInspector.AbandonedRecoveryAlgorithm&&
            Text(value,"sourceCommit")==QualificationProvenance.Commit&&Text(value,"tree")==QualificationProvenance.Tree&&
            False(value,"terminalReceiptEligible")&&False(value,"executable")&&False(value,"archiveEligible"),
            "exact approved recovery envelope and provenance differ");
    }
    static void MatchCompletionApproval(JsonElement value,string[] approvals,bool reconcile)
    {
        string[] fields=["invocationSha256","reviewSha256","historicalInvocationSha256","historicalCommandSha256","sourceProofSha256","candidateSha256","approvedRecoveryEvidenceSha256"];
        Require(fields.Select(f=>Text(value,f)).SequenceEqual(approvals)&&
            Text(value,"algorithm")==AbandonedReviewedPpsCompletionPolicy.Algorithm&&
            Text(value,"sourceCommit")==QualificationProvenance.Commit&&Text(value,"tree")==QualificationProvenance.Tree&&
            value.GetProperty("reconcile").GetBoolean()==reconcile&&
            False(value,"terminalReceiptEligible")&&False(value,"executable")&&False(value,"archiveEligible"),
            "exact approved staging-completion envelope, provenance or reconcile disposition differs");
    }

    static string ValidateActualCompletion(byte[] bytes,JsonElement preview,string[] approvals,bool reconcile,
        AbandonedReviewedPpsCompletionHarness.Invocation input)
    {
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=64});
        var root=doc.RootElement;
        MatchCompletionApproval(root,approvals,reconcile);
        Require(Text(root,"invocationBytesSha256")==Text(preview,"invocationBytesSha256"),"child completion invocation bytes differ");
        var resultElement=root.GetProperty("result");string resultSha=Text(root,"resultSha256");
        ExecutionContract.Hash(resultSha);
        var strict=new JsonSerializerOptions(ExecutionContract.Json){
            PropertyNameCaseInsensitive=false,UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
            AllowDuplicateProperties=false,MaxDepth=64};
        var result=resultElement.Deserialize<AbandonedReviewedPpsCompletionEvidence>(strict)
            ??throw new IOException("Missing actual recovered staging result.");
        Require(ExecutionContract.Serialize(result)==resultElement.GetRawText()&&
            AbandonedReviewedPpsCompletionPolicy.ValidateResultStructure(input.Review,input.Recovery,result,approvals[1])==resultSha&&
            result.ApprovedRecoveryEvidenceSha256==approvals[6]&&result.SourceProofSha256==approvals[4]&&
            result.HistoricalCandidate.Sha256==approvals[5]&&result.FinalCandidate.Sha256==approvals[5]&&
            result.Review.RecoveryReview.HistoricalInvocationSha256==approvals[2]&&result.Review.RecoveryReview.HistoricalCommandSha256==approvals[3]&&
            result.FullDecodePerformed&&!result.TerminalReceiptEligible&&!result.Executable&&!result.ArchiveEligible,
            "actual staged completion evidence or authority changed");
        return resultSha;
    }

    // The evidence is never authoritative outside this read-only verification
    // contract. Re-validate all immutable typed bindings independently of the
    // exit code, including the exact review, historical intent, source/output
    // proofs and sole approved DTS normalization evidence.
    internal static string ValidateActualEvidence(byte[] bytes,JsonElement preview,string[] approvals)
    {
        using var result=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=64});
        var root=result.RootElement;MatchApproval(root,approvals);
        Require(Text(root,"invocationBytesSha256")==Text(preview,"invocationBytesSha256"),"child invocation bytes differ");
        var proof=root.GetProperty("evidence");string evidenceSha=Text(root,"evidenceSha256");
        ExecutionContract.Hash(evidenceSha);
        var strict=new JsonSerializerOptions(ExecutionContract.Json){
            PropertyNameCaseInsensitive=false,UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
            AllowDuplicateProperties=false,MaxDepth=64};
        var typed=proof.Deserialize<AbandonedReviewedPpsRecoveryEvidence>(strict)
            ??throw new IOException("Missing native full proof.");
        var reviewed=preview.GetProperty("review").Deserialize<AbandonedReviewedPpsRecoveryReview>(strict)
            ??throw new IOException("Missing exact approved review.");
        var historical=reviewed.HistoricalCommand;
        var source=historical.SourceReview.Review.Source;var candidate=reviewed.Candidate;
        string D<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
        Require(ExecutionContract.Serialize(typed)==proof.GetRawText()&&D(typed)==evidenceSha&&
            typed.Algorithm==WindowsHevcUnspecifiedOutputInspector.AbandonedRecoveryAlgorithm&&
            typed.ReviewSha256==approvals[1]&&D(typed.Review)==approvals[1]&&D(reviewed)==approvals[1]&&
            ExecutionContract.Serialize(typed.Review)==ExecutionContract.Serialize(reviewed)&&
            reviewed.Algorithm==WindowsHevcUnspecifiedOutputInspector.AbandonedRecoveryAlgorithm&&
            typed.HistoricalInvocationSha256==approvals[2]&&reviewed.HistoricalInvocationSha256==approvals[2]&&
            typed.HistoricalCommandSha256==approvals[3]&&reviewed.HistoricalCommandSha256==approvals[3]&&D(historical)==approvals[3]&&
            typed.IntentSha256==reviewed.IntentSha256&&typed.IntentSha256==approvals[3]&&
            historical.DtsDurationPolicy==ReviewedPpsCandidateContract.DtsDurationPolicy&&
            historical.SourceProofSha256==approvals[4]&&reviewed.SourceProofSha256==approvals[4]&&
            typed.SourceProofSha256==approvals[4]&&typed.Source==source&&typed.Candidate==candidate&&candidate.Sha256==approvals[5]&&
            candidate.RootId==historical.TargetRootId&&candidate.RelativePath==ReviewedPpsCandidateContract.Destination(historical)+".partial"&&
            typed.FullDecodePerformed&&!typed.TerminalReceiptEligible&&!typed.Executable&&!typed.ArchiveEligible,
            "actual child review, command, intent, source/candidate or disposition differs");
        var sp=typed.SourceProof;var op=typed.OutputProof;
        Require(sp is not null&&sp.Core is not null&&D(sp)==approvals[4]&&
            sp.Algorithm==ReviewedPpsCandidateContract.SourceAlgorithm&&sp.ReviewSha256==D(historical.SourceReview)&&sp.Core.Source==source&&
            sp.Core.FfmpegSha256==NativeMediaProcessor.FfmpegSha256&&sp.Core.FfprobeSha256==NativeMediaProcessor.FfprobeSha256&&
            !sp.Executable&&!sp.ArchiveEligible&&op is not null&&op.Core is not null&&
            op.Algorithm=="hevc-unspecified-colour-reviewed-pps-output-proof-v2"&&op.Core.Algorithm==op.Algorithm&&
            op.Core.FfmpegSha256==sp.Core.FfmpegSha256&&op.Core.FfprobeSha256==sp.Core.FfprobeSha256&&
            !op.Executable&&!op.ArchiveEligible&&!op.Core.Executable&&!op.Core.ArchiveEligible&&
            op.SourceProofSha256==approvals[4]&&op.Core.SourceProofSha256==approvals[4]&&op.Core.Source==source&&op.Core.Candidate==candidate&&
            op.ReviewSha256==D(new HevcUnspecifiedOutputReview(historical.SourceReview.Review,approvals[4],candidate))&&
            op.Core.ReviewSha256==op.ReviewSha256&&op.Core.Bitstream is not null&&op.Core.Bitstream.ColourTripletEvidence=="explicit-unspecified"&&
            typed.DtsNormalizationSha256 is not null&&op.DtsNormalizationSha256==typed.DtsNormalizationSha256&&
            op.DtsNormalization is not null&&D(op.DtsNormalization)==typed.DtsNormalizationSha256,
            "actual child source/output proof or normalized DTS binding differs");
        var dts=op.DtsNormalization;
        Require(dts.Algorithm==ReviewedPpsCandidateContract.DtsDurationPolicy&&!dts.Executable&&!dts.ArchiveEligible&&
            dts.Source==source&&dts.Candidate==candidate&&dts.Review is not null&&dts.Review.Source==source&&dts.Review.Candidate==candidate&&
            dts.Review.Policy==historical.DtsDurationPolicy&&dts.Review.SourceProofSha256==approvals[4]&&
            dts.Review.FfmpegSha256==sp.Core.FfmpegSha256&&dts.Review.FfprobeSha256==sp.Core.FfprobeSha256&&D(dts.Review)==dts.ReviewSha256,
            "actual child DTS normalization source, candidate, review or policy differs");
        return evidenceSha;
    }

    // Invented-only qualification helper uses the identical pinned logging
    // creation path and verifies an attempted overwrite/rename is refused.
    internal static void QualifyPinnedLogs(Scope fresh,Action<string> check)
    {
        using var stdout=Log(fresh,"stdout.json");using var stderr=Log(fresh,"stderr.log");
        var outInitial=WindowsPublication.Observe(stdout,true);var errInitial=WindowsPublication.Observe(stderr,true);
        byte[] a=Encoding.UTF8.GetBytes("invented stdout"),b=Encoding.UTF8.GetBytes("invented stderr");
        stdout.Write(a);stderr.Write(b);stdout.Flush(true);stderr.Flush(true);
        var o=WindowsPublication.Observe(stdout,true);var e=WindowsPublication.Observe(stderr,true);
        Require(o.Identity==outInitial.Identity&&e.Identity==errInitial.Identity,"log identity differs");
        void Refused(Action attempt)
        {
            try{attempt();}
            catch(IOException){return;}
            catch(UnauthorizedAccessException){return;}
            throw new IOException("Pinned log replacement unexpectedly succeeded.");
        }
        foreach(string name in new[]{"stdout.json","stderr.log"})
        {
            string path=fresh.Resolve(name);
            Refused(()=>File.Move(path,path+".changed"));
            Refused(()=>{using var F=new FileStream(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete);});
        }
        Require(Read(stdout,1024).AsSpan().SequenceEqual(a)&&Read(stderr,1024).AsSpan().SequenceEqual(b)&&
            Hash(stdout)==HashBytes(a)&&Hash(stderr)==HashBytes(b)&&WindowsPublication.Observe(stdout,true)==o&&WindowsPublication.Observe(stderr,true)==e,
            "pinned log bytes or observed identity changed");
        check("actual supervisor logs exclude replacement/write through validation and hashing");
    }

    public static string Run(string packageRoot,string invocationPath,string evidenceDirectory,string approvedManifestSha256,
        string approvedInvocationSha256,string approvedReviewSha256,string approvedHistoricalInvocationSha256,
        string approvedHistoricalCommandSha256,string approvedSourceProofSha256,string approvedCandidateSha256)
    {
        return RunAsync(packageRoot,invocationPath,evidenceDirectory,approvedManifestSha256,
            [approvedInvocationSha256,approvedReviewSha256,approvedHistoricalInvocationSha256,approvedHistoricalCommandSha256,
            approvedSourceProofSha256,approvedCandidateSha256]).GetAwaiter().GetResult();
    }
    public static string RunCompletion(string packageRoot,string invocationPath,string evidenceDirectory,string approvedManifestSha256,
        string approvedInvocationSha256,string approvedReviewSha256,string approvedHistoricalInvocationSha256,
        string approvedHistoricalCommandSha256,string approvedSourceProofSha256,string approvedCandidateSha256,
        string approvedRecoveryEvidenceSha256,bool reconcile)
    {
        return RunAsync(packageRoot,invocationPath,evidenceDirectory,approvedManifestSha256,
            [approvedInvocationSha256,approvedReviewSha256,approvedHistoricalInvocationSha256,approvedHistoricalCommandSha256,
                approvedSourceProofSha256,approvedCandidateSha256,approvedRecoveryEvidenceSha256],
            completion:true,reconcile:reconcile).GetAwaiter().GetResult();
    }
    static async Task<string> RunAsync(string packageRoot,string invocationPath,string evidenceDirectory,string manifestSha,string[] approvals,
        bool completion=false,bool reconcile=false)
    {
        Require(OperatingSystem.IsWindows()&&Environment.Is64BitProcess,"Windows x64 required");
        Require(approvals.Length==(completion?7:6)&&(!reconcile||completion),"exact fixed supervisor scope required");
        string algorithm=completion?CompletionAlgorithm:Algorithm;
        string childName=completion?CompletionChildName:ChildName;
        ExecutionContract.Hash(manifestSha);foreach(var digest in approvals)ExecutionContract.Hash(digest);
        packageRoot=Absolute(packageRoot);invocationPath=Absolute(invocationPath);evidenceDirectory=Absolute(evidenceDirectory);
        using var package=new Scope(packageRoot);using var invocationScope=new Scope(Path.GetDirectoryName(invocationPath)!);
        using var evidence=new Scope(evidenceDirectory);
        Require(!Directory.EnumerateFileSystemEntries(evidence.Root).Any(),"fresh empty evidence directory required");
        using var inv=invocationScope.Read(Path.GetFileName(invocationPath));var invocationObservation=WindowsPublication.Observe(inv,true);
        var invBytes=Read(inv,MaxInput);string rawSha=HashBytes(invBytes);
        using var preview=JsonDocument.Parse(completion?AbandonedReviewedPpsCompletionHarness.ShowDigest(invocationPath,reconcile):
            AbandonedReviewedPpsRecoveryHarness.ShowDigest(invocationPath));
        var p=preview.RootElement;
        AbandonedReviewedPpsCompletionHarness.Invocation? completionInput=null;
        if(completion)
        {
            MatchCompletionApproval(p,approvals,reconcile);
            completionInput=JsonSerializer.Deserialize<AbandonedReviewedPpsCompletionHarness.Invocation>(invBytes,ExecutionContract.Json)
                ??throw new IOException("Missing approved completion request.");
        }
        else MatchApproval(p,approvals);
        Require(Text(p,"invocationBytesSha256")==rawSha,"approved invocation bytes differ");
        string ValidatePinnedOutput(byte[] output)=>completion?
            ValidateActualCompletion(output,p,approvals,reconcile,completionInput!):ValidateActualEvidence(output,p,approvals);
        var config=p.GetProperty("configuration");var reviewed=p.GetProperty("review");
        if(completion)reviewed=reviewed.GetProperty("recoveryReview");
        // Ensure evidence writes cannot land inside any media, worker, tools,
        // invocation or package path, including aliases to the same NTFS volume.
        var paths=config.GetProperty("roots").EnumerateArray().Select(x=>Text(x,"path"))
            .Append(Text(config,"stateRoot")).Append(Text(p,"toolsRoot")).Append(Path.GetDirectoryName(Text(reviewed,"historicalInvocationPath"))!)
            .Append(package.Root).Append(invocationScope.Root).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string evidencePhysical=Physical(evidence);
        foreach(var path in paths)
        {
            var canonical=Absolute(path);Require(!Overlap(evidence.Root,canonical),"evidence overlaps approved input/logical root");
            using var scope=new Scope(canonical);
            Require(!Overlap(evidencePhysical,Physical(scope)),"evidence physically overlaps approved input root");
        }
        using var manifest=package.Read("manifest.json");
        Require(Hash(manifest)==manifestSha,"approved manifest bytes differ");
        using var manifestDoc=JsonDocument.Parse(Read(manifest,524288),new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=16});
        var m=manifestDoc.RootElement;
        Require(Text(m,"source_commit")==QualificationProvenance.Commit&&Text(m,"git_tree")==QualificationProvenance.Tree,
            "approved manifest provenance differs");
        string[] names=[childName,completion?CompletionSupervisorName:"run-reviewed-pps-abandoned-supervised.ps1",
            "Rf20Harness.dll","Library.Companion.dll","Library.Execution.dll"];
        var pins=new List<(string Name,FileStream File,FileObservation Observation,string Sha)>();
        try
        {
            foreach(string name in names)
            {
                var entry=m.GetProperty("files").EnumerateArray().Where(x=>Text(x,"path")==name).ToArray();
                Require(entry.Length==1,"exact package manifest member required");
                var file=package.Read(name);
                try
                {
                    var observation=WindowsPublication.Observe(file,true);var sha=Hash(file);
                    Require(sha==Text(entry[0],"sha256")&&observation.Bytes==entry[0].GetProperty("bytes").GetInt64(),"package member differs");
                    pins.Add((name,file,observation,sha));
                }
                catch{file.Dispose();throw;}
            }
            void CheckPins()
            {
                Require(WindowsPublication.Observe(inv,true)==invocationObservation&&Hash(inv)==rawSha&&Hash(manifest)==manifestSha,
                    "pinned invocation or manifest changed");
                foreach(var pin in pins)
                    Require(WindowsPublication.Observe(pin.File,true)==pin.Observation&&Hash(pin.File)==pin.Sha,"pinned package member changed");
            }
            CheckPins();
            string host=Environment.ProcessPath??throw new IOException("PowerShell host unavailable.");
            Require(Path.GetFileName(host).Equals("pwsh.exe",StringComparison.OrdinalIgnoreCase)&&Environment.Version.Major>=10,
                "exact local PowerShell 7 .NET 10+ host required");
            var psi=new ProcessStartInfo(host)
            {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
                WorkingDirectory=evidence.Root
            };
            foreach(var arg in new[]{"-NoProfile","-NonInteractive","-File",package.Resolve(childName),"-InvocationJson",invocationPath,
                "-ApprovedInvocationSha256",approvals[0],"-ApprovedReviewSha256",approvals[1],
                "-ApprovedHistoricalInvocationSha256",approvals[2],"-ApprovedHistoricalCommandSha256",approvals[3],
                "-ApprovedSourceProofSha256",approvals[4],"-ApprovedCandidateSha256",approvals[5]})
                psi.ArgumentList.Add(arg);
            if(completion)
            {
                psi.ArgumentList.Add("-ApprovedRecoveryEvidenceSha256");psi.ArgumentList.Add(approvals[6]);
                if(reconcile)psi.ArgumentList.Add("-Reconcile");
            }
            // The launch marker is written before spawning. A missing exit
            // marker, even if logs look promising, is not successful proof.
            using var stdout=Log(evidence,"stdout.json");using var stderr=Log(evidence,"stderr.log");
            var initialOut=WindowsPublication.Observe(stdout,true);var initialErr=WindowsPublication.Observe(stderr,true);
            var launchRecord=new{algorithm,startedUtc=DateTimeOffset.UtcNow,
                sourceCommit=QualificationProvenance.Commit,tree=QualificationProvenance.Tree,manifestSha256=manifestSha,
                invocationBytesSha256=rawSha,invocationSha256=approvals[0],reviewSha256=approvals[1],
                historicalInvocationSha256=approvals[2],historicalCommandSha256=approvals[3],
                sourceProofSha256=approvals[4],candidateSha256=approvals[5],supervisorProcessId=Environment.ProcessId,
                packageMembers=pins.Select(x=>new{name=x.Name,sha256=x.Sha}).ToArray(),
                terminalReceiptEligible=false,executable=false,archiveEligible=false};
            if(completion)
            {
                // Separate, durable immutable scope; the historical read-only
                // supervisor's launch envelope stays byte-shape compatible.
                WriteNew(evidence,"completion-approval.json",new{algorithm,reconcile,
                    approvedRecoveryEvidenceSha256=approvals[6],invocationSha256=approvals[0],
                    terminalReceiptEligible=false,executable=false,archiveEligible=false});
            }
            WriteNew(evidence,"launch.json",launchRecord);
            using var child=Process.Start(psi)??throw new IOException("Fixed recovery child process unavailable.");
            try
            {
                WriteNew(evidence,"child.json",new{algorithm,childProcessId=child.Id,startedUtc=DateTimeOffset.UtcNow,
                    invocationSha256=approvals[0],terminalReceiptEligible=false,executable=false,archiveEligible=false});
            }
            catch
            {
                // If durable child identification cannot be recorded, stop
                // only this exact newly launched read-only child and refuse.
                if(!child.HasExited){try{child.Kill(entireProcessTree:true);}catch(InvalidOperationException){}}
                try{await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}catch(TimeoutException){}
                throw;
            }
            using var deadline=new CancellationTokenSource(TimeSpan.FromHours(12)+TimeSpan.FromMinutes(2));
            ConsoleCancelEventHandler cancel=(_,e)=>{e.Cancel=true;deadline.Cancel();};Console.CancelKeyPress+=cancel;
            int? exitCode=null;bool completed=false;string category="unconfirmed";string? evidenceSha=null;
            var outPump=PumpAsync(child.StandardOutput.BaseStream,stdout,MaxStdout,deadline.Token);
            var errPump=PumpAsync(child.StandardError.BaseStream,stderr,MaxStderr,deadline.Token);
            var wait=child.WaitForExitAsync(deadline.Token);
            try
            {
                // Cancel promptly on a pump limit, transport error or timeout;
                // only an actually observed exit + both drained streams qualifies.
                foreach(var task in new[]{outPump,errPump,wait})
                    _=task.ContinueWith(t=>{if(t.IsFaulted||t.IsCanceled){try{deadline.Cancel();}catch(ObjectDisposedException){}}},
                        CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
                await Task.WhenAll(outPump,errPump,wait).WaitAsync(deadline.Token);
                exitCode=child.ExitCode;category=exitCode==0?"evidence-refused":"child-refused";
                stdout.Flush(true);stderr.Flush(true);
                CheckPins();
                if(exitCode==0)
                {
                    // All child pumps are drained and the original log handles
                    // still deny write/delete. Parse these very same bytes.
                    evidenceSha=ValidatePinnedOutput(Read(stdout,(int)MaxStdout));
                    completed=true;category=completion?"recovered-staging-completion-observed":"readonly-proof-observed";
                }
            }
            catch(Exception e) when(e is IOException or OperationCanceledException or JsonException or InvalidOperationException or ArgumentException)
            {
                category=deadline.IsCancellationRequested?"cancelled-or-bound":"evidence-refused";
                if(!child.HasExited){try{child.Kill(entireProcessTree:true);}catch(InvalidOperationException){}}
                try{await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}catch(TimeoutException){}
                if(child.HasExited)exitCode=child.ExitCode;
            }
            finally
            {
                Console.CancelKeyPress-=cancel;
                if(!child.HasExited){try{child.Kill(entireProcessTree:true);}catch(InvalidOperationException){}}
                deadline.Cancel();
                try{await Task.WhenAll(outPump,errPump).WaitAsync(TimeSpan.FromSeconds(10));}catch{}
                // Keep the original read/write log handles held through final
                // parse, hash and atomic exit marker. Never reopen either path.
            }
            // No exit marker without actual observed child exit and stopped
            // pumps; partial refusal logs are not a signed or worker receipt.
            Require(exitCode is not null&&child.HasExited&&outPump.IsCompleted&&errPump.IsCompleted,
                "child exit or log drain remains unknown");
            stdout.Flush(true);stderr.Flush(true);
            var finalOut=WindowsPublication.Observe(stdout,true);var finalErr=WindowsPublication.Observe(stderr,true);
            Require(finalOut.Identity==initialOut.Identity&&finalErr.Identity==initialErr.Identity&&
                finalOut.Bytes==stdout.Length&&finalErr.Bytes==stderr.Length&&finalOut.Bytes<=MaxStdout&&finalErr.Bytes<=MaxStderr,
                "original log identity or byte bound differs");
            string finalOutSha=Hash(stdout),finalErrSha=Hash(stderr);
            void CheckFinalLogs()
            {
                Require(WindowsPublication.Observe(stdout,true)==finalOut&&WindowsPublication.Observe(stderr,true)==finalErr&&
                    Hash(stdout)==finalOutSha&&Hash(stderr)==finalErrSha,"original pinned log bytes or observation changed");
            }
            if(completed)
            {
                // Revalidate the exact same pinned bytes used for the marker.
                Require(ValidatePinnedOutput(Read(stdout,(int)MaxStdout))==evidenceSha,"pinned result evidence changed");
                CheckPins();
            }
            CheckFinalLogs();
            object receipt=completion?new{algorithm,completed,category,reconcile,observedExitCode=exitCode,observedUtc=DateTimeOffset.UtcNow,
                childProcessId=child.Id,invocationSha256=approvals[0],reviewSha256=approvals[1],approvedRecoveryEvidenceSha256=approvals[6],
                stdoutBytes=finalOut.Bytes,stdoutSha256=finalOutSha,stderrBytes=finalErr.Bytes,stderrSha256=finalErrSha,
                recoveredStagingResultSha256=completed?evidenceSha:null,terminalReceiptEligible=false,executable=false,archiveEligible=false}:
                new{algorithm,completed,category,observedExitCode=exitCode,observedUtc=DateTimeOffset.UtcNow,
                childProcessId=child.Id,invocationSha256=approvals[0],reviewSha256=approvals[1],
                stdoutBytes=finalOut.Bytes,stdoutSha256=finalOutSha,stderrBytes=finalErr.Bytes,stderrSha256=finalErrSha,
                recoveryEvidenceSha256=completed?evidenceSha:null,terminalReceiptEligible=false,executable=false,archiveEligible=false};
            WriteNew(evidence,"exit.json",receipt);
            // Both logs remain pinned until after atomically publishing this
            // marker; a later external edit can only invalidate its hashes.
            CheckFinalLogs();
            return ExecutionContract.Serialize(receipt);
        }
        finally{foreach(var pin in pins)pin.File.Dispose();}
    }
}
