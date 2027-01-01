using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Companion;
using Library.Execution;

// Invented-only native refusal test. The original actual worker creates the
// durable reservation and fully flushed partial itself. No DTS-HD MA native
// positive may be inferred from this PCM/SRT fixture.
public static class AbandonedReviewedPpsRecoveryNativeTest
{
    static string D<T>(T value)=>ReviewedPpsCandidateContract.Digest(value);
    static string Hash(string path){using var read=File.OpenRead(path);return Convert.ToHexStringLower(SHA256.HashData(read));}
    static void Require(bool pass,string message){if(!pass)throw new IOException(message);}
    static void Write(string path,string json){using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);file.Write(Encoding.UTF8.GetBytes(json));file.Flush(true);}
    static Dictionary<string,string> Inventory(params string[] roots)=>roots.SelectMany(root=>Directory.GetFiles(root,"*",SearchOption.AllDirectories))
        .ToDictionary(path=>path,Hash,StringComparer.Ordinal);
    static bool Same(Dictionary<string,string> a,Dictionary<string,string> b)=>a.Count==b.Count&&a.All(x=>b.TryGetValue(x.Key,out var hash)&&hash==x.Value);
    sealed class InterruptAfterEncode : IProgress<Rf20Progress>
    {
        internal bool Observed {get;private set;}
        public void Report(Rf20Progress value)
        {
            if(value.Phase!="verify-inventory")return;
            Require(value.CandidateBytes>0,"Worker must have finalized nonempty encoded candidate before test interruption.");
            Observed=true;
            throw new IOException("Invented qualification interruption after encoded partial before independent validation.");
        }
    }
    public static string Run(string testParent,string toolsRoot,string profile="CPU")=>RunAsync(testParent,toolsRoot,profile).GetAwaiter().GetResult();
    static async Task<string> RunAsync(string testParent,string toolsRoot,string profile)
    {
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)throw new PlatformNotSupportedException("Invented Windows x64 qualification only.");
        Require(profile is "CPU" or "GPU","Explicit invented fixture encoder profile required.");
        testParent=Path.GetFullPath(testParent);toolsRoot=Path.GetFullPath(toolsRoot);
        Require(new DriveInfo(Path.GetPathRoot(testParent)!).AvailableFreeSpace>=51L<<30,"Isolated scratch with 51 GiB free required.");
        string evidence=AvcReviewedPpsProofHarness.Run(testParent,toolsRoot);string home=Path.GetDirectoryName(evidence)!;
        using var homeScope=new Scope(home);
        using var doc=JsonDocument.Parse(File.ReadAllBytes(evidence),new JsonDocumentOptions{MaxDepth=64});
        Require(doc.RootElement.GetProperty("passed").GetBoolean(),"Invented source proof failed.");
        var proof=doc.RootElement.GetProperty("proof").Deserialize<AvcReviewedPpsSourceProof>(ExecutionContract.Json)??throw new IOException("Missing generated proof.");
        var source=Path.Combine(home,"source");var original=Path.Combine(source,"invented.mkv");
        Require(proof.Core.Source.RootId=="source"&&proof.Core.Source.RelativePath=="invented.mkv"&&proof.Core.Source.Sha256==Hash(original)&&
            proof.Core.Frames.Count==48&&proof.Core.SelectedStreams.Any(x=>x.Type=="audio"&&x.Codec.StartsWith("pcm",StringComparison.Ordinal))&&
            !proof.Core.SelectedStreams.Any(x=>x.Codec=="dts"),"Exact generated PCM (not DTS) source proof required.");
        var review=new AvcUnspecifiedSourceReview(proof.Core.Source,1,1,["eng"],[new(1,"eng","main"),new(2,"eng","subtitle")],true);
        var sourceReview=new AvcReviewedPpsSourceReview(review,ReviewedPpsCandidateContract.SourceAlgorithm);
        Require(D(sourceReview)==proof.ReviewSha256,"Generated source review differs.");
        string stage=Directory.CreateDirectory(Path.Combine(home,"abandoned-recovery-stage")).FullName;
        string state=Directory.CreateDirectory(Path.Combine(home,"abandoned-recovery-state")).FullName;
        string invocations=Directory.CreateDirectory(Path.Combine(home,"abandoned-recovery-invocations")).FullName;
        var config=new WindowsWorkerConfiguration(state,[new("source",source,"source"),new("stage",stage,"staging")]);
        var command=new ReviewedPpsCandidateCommand(sourceReview,D(proof),Guid.NewGuid().ToString("N"),"stage",
            profile=="GPU"?ReviewedPpsCandidateContract.Gpu:ReviewedPpsCandidateContract.Cpu,true,ReviewedPpsCandidateContract.DtsDurationPolicy);
        var invocation=new ReviewedPpsLocalInvocation.Invocation(config,command,toolsRoot);
        string invocationPath=Path.Combine(invocations,"historical.json");
        Write(invocationPath,ExecutionContract.Serialize(invocation));
        using var preview=JsonDocument.Parse(ReviewedPpsLocalInvocation.ShowDigest(invocationPath));
        var previewRoot=preview.RootElement;
        string invocationSha=previewRoot.GetProperty("invocationSha256").GetString()!;
        string commandSha=previewRoot.GetProperty("commandSha256").GetString()!;
        Require(previewRoot.GetProperty("invocationBytesSha256").GetString()==Hash(invocationPath)&&commandSha==D(command),"Actual historical invocation approval differs.");
        var originals=Inventory(source);
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(20));var ct=deadline.Token;
        var interrupt=new InterruptAfterEncode();
        try{await new WindowsReviewedPpsCandidateWorker(config,toolsRoot,[commandSha],interrupt).ExecuteAsync(command,ct);}
        catch(IOException error) when(error.Message=="Invented qualification interruption after encoded partial before independent validation."){}
        Require(interrupt.Observed,"Expected deliberate actual-worker interruption was not observed.");
        string finalName=ReviewedPpsCandidateContract.Destination(command),partialName=finalName+".partial";
        string prefix=ReviewedPpsCandidateContract.JournalPrefix+command.JobId;
        var intentPath=Path.Combine(state,prefix+".candidate-intent.json");
        Require(File.Exists(intentPath)&&!File.Exists(Path.Combine(state,prefix+".candidate-validated.json"))&&!File.Exists(Path.Combine(state,prefix+".candidate-completed.json")),"Genuine abandoned worker intent with no validation/completion required.");
        var persisted=JsonSerializer.Deserialize<ReviewedPpsCandidateCommand>(File.ReadAllBytes(intentPath),ExecutionContract.Json);
        Require(persisted is not null&&D(persisted)==commandSha&&File.Exists(Path.Combine(stage,partialName))&&!File.Exists(Path.Combine(stage,finalName))&&Same(originals,Inventory(source)),"Genuine reserved partial or original immutable bytes differ.");
        WorkerSource candidate;
        using(var stageScope=new Scope(stage))using(var read=stageScope.Read(partialName))
        {
            var observation=WindowsPublication.Observe(read,true);var sha=Convert.ToHexStringLower(SHA256.HashData(read));
            Require(observation.Bytes>0&&observation==WindowsPublication.Observe(read,true)&&observation.Identity!=proof.Core.Source.Observation.Identity,"Exact abandoned partial observation required.");
            candidate=new("stage",partialName,observation,sha);
        }
        Require(Hash(intentPath)==commandSha,"Actual durable intent bytes must match exact command digest.");
        var exact=new AbandonedReviewedPpsRecoveryReview(WindowsHevcUnspecifiedOutputInspector.AbandonedRecoveryAlgorithm,
            invocationPath,QualificationProvenance.Commit,QualificationProvenance.Tree,Hash(invocationPath),invocationSha,commandSha,
            Hash(intentPath),command,candidate,D(proof));
        string recoveryPath=Path.Combine(invocations,"recovery.json");
        Write(recoveryPath,ExecutionContract.Serialize(new AbandonedReviewedPpsRecoveryHarness.Invocation(config,exact,proof,toolsRoot)));
        using var recoveryPreview=JsonDocument.Parse(AbandonedReviewedPpsRecoveryHarness.ShowDigest(recoveryPath));
        var approved=recoveryPreview.RootElement;
        string recoveryInvocationSha=approved.GetProperty("invocationSha256").GetString()!;
        Require(approved.GetProperty("sourceCommit").GetString()==QualificationProvenance.Commit&&approved.GetProperty("tree").GetString()==QualificationProvenance.Tree&&
            approved.GetProperty("invocationBytesSha256").GetString()==Hash(recoveryPath)&&approved.GetProperty("reviewSha256").GetString()==D(exact)&&
            !approved.GetProperty("terminalReceiptEligible").GetBoolean()&&!approved.GetProperty("executable").GetBoolean()&&!approved.GetProperty("archiveEligible").GetBoolean(),
            "Exact recovery digest-only preview differs or claims authority.");
        var inspector=new WindowsHevcUnspecifiedOutputInspector(config,toolsRoot);
        var checks=new List<string>();var observedPhases=new List<string>();
        var baseline=Inventory(source,state,stage,invocations);
        try
        {
            _=AbandonedReviewedPpsRecoveryHarness.Run(recoveryPath,recoveryInvocationSha,D(exact),invocationSha,commandSha,D(proof),new string('e',64));
            throw new InvalidOperationException("Incorrect candidate approval unexpectedly admitted wrapper recovery.");
        }
        catch(IOException error) when(error.Message.Contains("six independently supplied exact",StringComparison.Ordinal))
        { checks.Add("operator wrapper refuses wrong candidate approval before root access"); }
        Require(Same(baseline,Inventory(source,state,stage,invocations)),"Wrong wrapper approval changed retained fixture.");
        async Task Refuse(string label,AbandonedReviewedPpsRecoveryReview input,IReadOnlySet<string>? approvals=null,string? expected=null,
            bool capturePhases=false)
        {
            var before=Inventory(source,state,stage,invocations);
            try
            {
                _=await inspector.RecoverAbandonedReviewedPpsVerificationAsync(input,proof,approvals??new HashSet<string>{D(input)},ct,
                    capturePhases?phase=>observedPhases.Add(phase):null);
                throw new InvalidOperationException("Unexpected recovery evidence from invented refusal fixture.");
            }
            catch(Exception error) when(error is IOException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                Require(expected is null||error.Message.Contains(expected,StringComparison.OrdinalIgnoreCase),"Unexpected refusal category: "+label+": "+error.Message);
                Require(Same(before,Inventory(source,state,stage,invocations)),"Read-only refusal changed generated original, state, staging or historical invocation: "+label);
                checks.Add(label);
            }
        }
        await Refuse("missing exact review approval",exact,new HashSet<string>(),"exact approved abandoned");
        await Refuse("wrong approved historical intent digest",exact with{IntentSha256=new string('e',64)},expected:"exact intent");
        await Refuse("wrong candidate reservation path",exact with{Candidate=candidate with{RelativePath="different.mkv.partial"}},expected:"deterministic retained partial");
        await Refuse("changed candidate hash",exact with{Candidate=candidate with{Sha256=new string('e',64)}});
        await Refuse("changed candidate physical identity",exact with{Candidate=candidate with{Observation=candidate.Observation with{Identity="different-invented-identity"}}});
        await Refuse("changed candidate observation ticks",exact with{Candidate=candidate with{Observation=candidate.Observation with{Ticks=candidate.Observation.Ticks+1}}});
        await Refuse("wrong historical invocation SHA",exact with{HistoricalInvocationSha256=new string('e',64)},expected:"historical invocation digest differs");
        using(var held=new FileStream(Path.Combine(state,"media-worker.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            // The refusal helper cannot inventory an exclusively held lock.
            // Capture that baseline beforehand and verify again after release.
            try{_=await inspector.RecoverAbandonedReviewedPpsVerificationAsync(exact,proof,new HashSet<string>{D(exact)},ct);
                throw new InvalidOperationException("Active worker lease unexpectedly admitted recovery.");}
            catch(Exception error) when(error is IOException or System.ComponentModel.Win32Exception){checks.Add("active exclusive worker lock refused");}
        }
        Require(Same(baseline,Inventory(source,state,stage,invocations)),"Exclusive lock refusal changed genuine abandoned fixture.");
        async Task Marker(string path,string label,bool copyPartial=false)
        {
            // A marker created exclusively by this invented test is removed
            // after each separate refusal; never mutate the genuine intent,
            // retained partial, original source, or historical invocation.
            if(copyPartial)File.Copy(Path.Combine(stage,partialName),path,false);else Write(path,"{}");
            try{await Refuse(label,exact,expected:"untorn unvalidated retained partial");}
            finally{File.Delete(path);}
            Require(Same(baseline,Inventory(source,state,stage,invocations)),"Test marker removal changed genuine abandoned fixture.");
        }
        await Marker(Path.Combine(state,prefix+".candidate-validated.json"),"validated marker refused");
        await Marker(Path.Combine(state,prefix+".candidate-completed.json"),"completed marker refused");
        await Marker(Path.Combine(state,prefix+".candidate-intent.json.journal.partial"),"torn marker refused");
        await Marker(Path.Combine(stage,finalName),"ambiguous final and partial refused",true);
        // This precise native refusal is the expected limit of the invented
        // PCM/SRT fixture. It never claims a normalized DTS proof, completed
        // decode, receipt, successful recovery, or archive eligibility.
        await Refuse("exact genuine abandoned PCM copy has no DTS normalization and is refused",exact,
            expected:"exact actual normalized DTS discrepancy",capturePhases:true);
        Require(observedPhases.Contains("recovery-hash-before")&&observedPhases.Contains("verify-inventory")&&!observedPhases.Contains("recovery-hash-after"),
            "Expected actual independent source/output proof attempt and explicit no-DTS recovery refusal.");
        Require(Same(baseline,Inventory(source,state,stage,invocations))&&Same(originals,Inventory(source)),"Final generated source, genuine intent and retained partial changed.");
        // This deliberately malformed structural envelope has no real output
        // proof. Even a fresh wrapper digest cannot promote it to successful
        // supervisor evidence, including attempts to forge checked identities.
        var incomplete=new AbandonedReviewedPpsRecoveryEvidence(exact.Algorithm,D(exact),exact,invocationSha,commandSha,
            exact.IntentSha256,proof.Core.Source,candidate,D(proof),proof,null!,null);
        string[] approvals=[recoveryInvocationSha,D(exact),invocationSha,commandSha,D(proof),candidate.Sha256];
        foreach(var invalid in new[]{
            incomplete with{IntentSha256=new string('e',64)},
            incomplete with{Review=exact with{IntentSha256=new string('e',64)}},
            incomplete with{Source=proof.Core.Source with{Sha256=new string('e',64)}},
            incomplete with{Candidate=candidate with{Observation=candidate.Observation with{Identity="forged-identity"}}},
            incomplete with{FullDecodePerformed=false},incomplete with{TerminalReceiptEligible=true},
            incomplete with{Executable=true},incomplete with{ArchiveEligible=true},incomplete})
        {
            var bytes=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(new {
                algorithm=exact.Algorithm,sourceCommit=QualificationProvenance.Commit,tree=QualificationProvenance.Tree,
                invocationBytesSha256=Hash(recoveryPath),invocationSha256=recoveryInvocationSha,reviewSha256=D(exact),
                historicalInvocationSha256=invocationSha,historicalCommandSha256=commandSha,
                sourceProofSha256=D(proof),candidateSha256=candidate.Sha256,evidenceSha256=D(invalid),evidence=invalid,
                terminalReceiptEligible=false,executable=false,archiveEligible=false}));
            try{_=AbandonedRecoverySupervisor.ValidateActualEvidence(bytes,approved,approvals);
                throw new InvalidOperationException("Forged or incomplete stdout unexpectedly accepted.");}
            catch(IOException error) when(error.Message.Contains("Recovery supervisor refused",StringComparison.Ordinal)) {}
        }
        checks.Add("supervisor refuses freshly digested forged or incomplete typed output envelopes");
        string pinTests=Directory.CreateDirectory(Path.Combine(home,"invented-supervisor-log-pinning")).FullName;
        using(var pinScope=new Scope(pinTests)) AbandonedRecoverySupervisor.QualifyPinnedLogs(pinScope,checks.Add);
        Require(Same(baseline,Inventory(source,state,stage,invocations)),"Supervisor refusal regressions changed genuine abandoned fixture.");
        string resultPath=Path.Combine(home,"abandoned-recovery-native-refusal-evidence.json");
        Write(resultPath,ExecutionContract.Serialize(new{passed=true,syntheticOnly=true,nativeRefusalOnly=true,
            nativeDtsPositiveQualified=false,recoveryEvidenceProduced=false,fullDecodePerformed=false,terminalReceiptEligible=false,executable=false,archiveEligible=false,
            sourceCommit=QualificationProvenance.Commit,tree=QualificationProvenance.Tree,historicalInvocationSha256=invocationSha,historicalCommandSha256=commandSha,
            intentSha256=Hash(intentPath),sourceSha256=proof.Core.Source.Sha256,candidateSha256=candidate.Sha256,
            recoveryInvocationPath=recoveryPath,recoveryInvocationBytesSha256=Hash(recoveryPath),
            approvedInvocationSha256=recoveryInvocationSha,approvedReviewSha256=D(exact),
            approvedHistoricalInvocationSha256=invocationSha,approvedHistoricalCommandSha256=commandSha,
            approvedSourceProofSha256=D(proof),approvedCandidateSha256=candidate.Sha256,checks,observedPhases}));
        return resultPath;
    }
}
