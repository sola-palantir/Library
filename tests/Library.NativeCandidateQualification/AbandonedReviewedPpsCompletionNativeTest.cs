using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Companion;
using Library.Execution;

// Invented-only native refusal and raw NTFS publication primitive test.
// PCM/SRT fixture cannot supply the genuine normalized DTS-HD MA evidence
// required for a positive completion. Never manufacture that proof.
public static class AbandonedReviewedPpsCompletionNativeTest
{
    static string D<T>(T value)=>ReviewedPpsCandidateContract.Digest(value);
    static string Hash(string path){using var file=File.OpenRead(path);return Convert.ToHexStringLower(SHA256.HashData(file));}
    static void Require(bool pass,string detail){if(!pass)throw new IOException(detail);}
    static void Write(string path,string json){using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);file.Write(Encoding.UTF8.GetBytes(json));file.Flush(true);}
    static Dictionary<string,string> Inventory(params string[] roots)=>roots.SelectMany(root=>Directory.GetFiles(root,"*",SearchOption.AllDirectories))
        .ToDictionary(path=>path,Hash,StringComparer.Ordinal);
    static bool Same(Dictionary<string,string> x,Dictionary<string,string> y)=>x.Count==y.Count&&x.All(a=>y.TryGetValue(a.Key,out string? b)&&a.Value==b);
    public static string Run(string testParent,string toolsRoot,string profile="CPU")=>RunAsync(testParent,toolsRoot,profile).GetAwaiter().GetResult();

    static async Task<string> RunAsync(string testParent,string toolsRoot,string profile)
    {
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)throw new PlatformNotSupportedException("Invented Windows x64 qualification only.");
        string priorTestPath=AbandonedReviewedPpsRecoveryNativeTest.Run(testParent,toolsRoot,profile);
        string home=Path.GetDirectoryName(priorTestPath)!;
        using var prior=JsonDocument.Parse(File.ReadAllBytes(priorTestPath));
        var p=prior.RootElement;
        Require(p.GetProperty("passed").GetBoolean()&&p.GetProperty("syntheticOnly").GetBoolean()&&p.GetProperty("nativeRefusalOnly").GetBoolean()&&
            !p.GetProperty("nativeDtsPositiveQualified").GetBoolean()&&!p.GetProperty("recoveryEvidenceProduced").GetBoolean(),
            "Expected actual invented recovery refusal, not production proof.");
        string recoveryPath=p.GetProperty("recoveryInvocationPath").GetString()!;
        var recovery=JsonSerializer.Deserialize<AbandonedReviewedPpsRecoveryHarness.Invocation>(File.ReadAllBytes(recoveryPath),ExecutionContract.Json)
            ??throw new IOException("Missing generated refusal review.");
        var exact=recovery.Review;var source=exact.HistoricalCommand.SourceReview.Review.Source;
        var checks=new List<string>();
        var roots=recovery.Configuration.Roots.Select(r=>r.Path).Append(recovery.Configuration.StateRoot)
            .Append(Path.GetDirectoryName(recoveryPath)!).ToArray();
        var baseline=Inventory(roots);
        string operatorRoot=Directory.CreateDirectory(Path.Combine(home,"invented-completion-invocations")).FullName;
        // Deliberately malformed incomplete evidence only. It is never
        // represented as a positive historical certificate or result.
        var incomplete=new AbandonedReviewedPpsRecoveryEvidence(exact.Algorithm,D(exact),exact,
            exact.HistoricalInvocationSha256,exact.HistoricalCommandSha256,exact.IntentSha256,source,exact.Candidate,
            exact.SourceProofSha256,recovery.SourceProof,null!,null,FullDecodePerformed:false);
        var inspector=new WindowsHevcUnspecifiedOutputInspector(recovery.Configuration,recovery.ToolsRoot);
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(20));
        async Task Refuse(string label,AbandonedReviewedPpsRecoveryEvidence bad,bool reconcile,bool supplyReview)
        {
            var review=new AbandonedReviewedPpsCompletionReview(AbandonedReviewedPpsCompletionPolicy.Algorithm,exact,D(bad),true);
            var path=Path.Combine(operatorRoot,Guid.NewGuid().ToString("N")+".json");
            Write(path,ExecutionContract.Serialize(new AbandonedReviewedPpsCompletionHarness.Invocation(recovery.Configuration,review,bad,recovery.ToolsRoot)));
            try
            {
                _=AbandonedReviewedPpsCompletionHarness.ShowDigest(path,reconcile);
                throw new InvalidOperationException("Incomplete generated recovery unexpectedly admitted by digest preview.");
            }
            catch(IOException){checks.Add(label+" preview refused");}
            // Even exact freshly calculated review/evidence digests are not
            // sufficient. The actual CLI runner independently refuses this
            // malformed input before consulting historical state.
            try
            {
                _=AbandonedReviewedPpsCompletionHarness.Run(path,new string('e',64),D(review),
                    exact.HistoricalInvocationSha256,exact.HistoricalCommandSha256,exact.SourceProofSha256,
                    exact.Candidate.Sha256,D(bad),reconcile);
                throw new InvalidOperationException("Incomplete generated recovery unexpectedly admitted by operator Run.");
            }
            catch(IOException){checks.Add(label+" operator Run refused");}
            int phaseCount=0,checkpointCount=0;
            try
            {
                _=await inspector.CompleteAbandonedReviewedPpsAsync(review,bad,supplyReview?new HashSet<string>{D(review)}:new HashSet<string>(),
                    reconcile,deadline.Token,_=>phaseCount++,_=>checkpointCount++);
                throw new InvalidOperationException("Incomplete generated recovery unexpectedly admitted by actual core.");
            }
            catch(IOException error) when(error.Message.Contains("Abandoned staging completion refused",StringComparison.Ordinal)){
                checks.Add(label+" native core refused");
            }
            Require(phaseCount==0&&checkpointCount==0&&Same(baseline,Inventory(roots)),
                "Incomplete approval reached native media/checkpoint path or changed genuine abandoned fixture.");
        }
        await Refuse("missing prior output proof",incomplete,false,true);
        await Refuse("missing prior output proof in reconciliation",incomplete,true,true);
        await Refuse("false full-decode claim with absent prior proof",incomplete with{FullDecodePerformed=true},false,true);
        await Refuse("forged terminal flag",incomplete with{TerminalReceiptEligible=true},true,true);
        await Refuse("missing exact new approval",incomplete,false,false);

        // Exercise only the raw publication primitive with tiny invented
        // nonmedia data in a separate scope. This must not be called a
        // recovered completion, and creates no real completion journals.
        string primitive=Directory.CreateDirectory(Path.Combine(home,"invented-completion-publication-primitive")).FullName;
        using(var scope=new Scope(primitive))
        {
            var partial="primitive.partial";var final="primitive.final";
            byte[] payload=Encoding.UTF8.GetBytes("invented raw no-overwrite publication primitive");
            FileObservation observed;
            using(var reserved=WindowsPublication.Open(scope,partial))
            {
                reserved.Write(payload);reserved.Flush(true);
                observed=WindowsPublication.Observe(reserved,true);
            }
            Write(Path.Combine(primitive,final),"collision-marker");
            string collisionSha=Hash(Path.Combine(primitive,final));
            using(var retained=WindowsPublication.Open(scope,partial,existing:true))
            {
                Require(WindowsPublication.Observe(retained,true)==observed,"Retained primitive identity differs.");
                try{WindowsPublication.Publish(scope,retained,final);throw new InvalidOperationException("No-overwrite collision unexpectedly replaced destination.");}
                catch(System.ComponentModel.Win32Exception){checks.Add("actual NTFS collision refused; partial retained");}
                Require(WindowsPublication.Observe(retained,true)==observed,"No-overwrite refusal changed retained handle.");
            }
            Require(Hash(Path.Combine(primitive,final))==collisionSha&&File.Exists(Path.Combine(primitive,partial)),"Collision bytes or path changed.");
            // Remove only our own marker; publication now tests the raw
            // filesystem primitive, not the completion product or journals.
            File.Delete(Path.Combine(primitive,final));
            using(var retained=WindowsPublication.Open(scope,partial,existing:true))
            {
                WindowsPublication.Publish(scope,retained,final);
                Require(WindowsPublication.Observe(retained,true)==observed,"Raw publication changed reserved identity/observation.");
            }
            Require(!File.Exists(Path.Combine(primitive,partial))&&Hash(Path.Combine(primitive,final))==Convert.ToHexStringLower(SHA256.HashData(payload)),
                "Raw primitive published different bytes or retained both names.");
            checks.Add("actual same-volume NTFS no-overwrite publication preserved raw identity and bytes");
        }
        Require(Same(baseline,Inventory(roots)),"Genuine abandoned fixture or historical invocation changed.");
        string resultPath=Path.Combine(home,"abandoned-completion-native-refusal-evidence.json");
        Write(resultPath,ExecutionContract.Serialize(new{passed=true,syntheticOnly=true,nativeRefusalOnly=true,rawPublicationPrimitiveQualified=true,
            nativeDtsPositiveQualified=false,completionEvidenceProduced=false,terminalReceiptEligible=false,executable=false,archiveEligible=false,
            sourceCommit=QualificationProvenance.Commit,tree=QualificationProvenance.Tree,priorRecoveryRefusalSha256=Hash(priorTestPath),
            historicalCommandSha256=exact.HistoricalCommandSha256,sourceSha256=source.Sha256,candidateSha256=exact.Candidate.Sha256,checks}));
        return resultPath;
    }
}
