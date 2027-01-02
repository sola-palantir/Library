using System.Security.Cryptography;
using System.Text;
using Library.Execution;

namespace Library.Companion;

// Read-only native proof from an explicitly reviewed exact catalog selection.
// This writes only three bounded review artifacts into a new isolated metadata
// directory. It creates neither an approved plan, a queue claim nor media.
internal static class CatalogCandidateProofPreparation
{
    const string InvocationAlgorithm="reviewed-pps-local-full-title-invocation-v1";
    static void Require(bool ok)
    {if(!ok)throw new InvalidDataException("Exact catalog source proof request refused.");}
    static bool Commit(string text)=>text.Length==40&&text.All(c=>"0123456789abcdef".Contains(c))&&text.Any(c=>c!='0');
    static bool Overlaps(string a,string b)=>ManagedCandidateAppPlanContract.SameOrUnder(a,b)||ManagedCandidateAppPlanContract.SameOrUnder(b,a);
    static byte[] Read(FileStream file)
    {
        Require(file.Length is >0 and <=CatalogCandidateSelectionContract.MaximumBytes);file.Position=0;
        var bytes=new byte[checked((int)file.Length)];file.ReadExactly(bytes);Require(file.ReadByte()==-1);file.Position=0;return bytes;
    }
    static async Task<string> Hash(FileStream file,CancellationToken ct)
    {file.Position=0;string sha=Convert.ToHexStringLower(await SHA256.HashDataAsync(file,ct));file.Position=0;return sha;}
    static string Sha(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal static async Task<int> RunAsync(string[] args)
    {
        if(args.Length!=8||args[0]!="candidate-prove-catalog"||!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)
        {Console.Error.WriteLine("candidate-prove-catalog refused");return 2;}
        using var deadline=new CancellationTokenSource(TimeSpan.FromHours(12));
        ConsoleCancelEventHandler cancel=(_,e)=>{e.Cancel=true;deadline.Cancel();};Console.CancelKeyPress+=cancel;
        try
        {
            string selectionPath=ManagedCandidateAppPlanContract.Absolute(args[1]),selectionSha=args[2];
            string sourceRoot=ManagedCandidateAppPlanContract.Absolute(args[3]),toolsRoot=ManagedCandidateAppPlanContract.Absolute(args[4]);
            string parent=ManagedCandidateAppPlanContract.Absolute(args[5]),commit=args[6],tree=args[7];
            Require(Commit(commit)&&Commit(tree));
            using var selectionFile=ManagedCandidateAppPlanContract.OpenVerifiedFile(selectionPath,selectionSha);
            byte[] selectionBytes=Read(selectionFile);var selection=ManagedCandidateAppPlanContract.ReadCatalogSelection(selectionBytes,selectionSha);
            Require(CatalogCandidateSelectionContract.RootMappingIdentity(selection.CopyRootId,selection.CopyRole,sourceRoot)==selection.NativeRootMappingIdentity);
            string prefix=ManagedCandidateAppPlanContract.FullTitleParentPrefix,name=Path.GetFileName(parent);
            Require(name.StartsWith(prefix,StringComparison.Ordinal)&&Guid.TryParseExact(name[prefix.Length..],"N",out var parentId)&&parentId!=Guid.Empty&&name==prefix+parentId.ToString("N"));
            string invocationDirectory=Path.Combine(parent,"invocation"),stage=Path.Combine(invocationDirectory,"receipt-worker-stage"),state=Path.Combine(invocationDirectory,"receipt-worker-state");
            NativeCandidatePathBudget.ValidateFullTitleStagingParent(Path.GetDirectoryName(parent)!);
            NativeCandidatePathBudget.ValidateWorkerPaths(state,stage);
            NativeCandidatePathBudget.ValidateInputs(sourceRoot,selection.RelativePath,toolsRoot);
            string companion=ManagedCandidateAppPlanContract.Absolute(Environment.ProcessPath??throw new InvalidDataException("Installed companion apphost required."));
            Require(Path.GetFileName(companion)=="Library.Companion.exe"&&Path.GetFileName(Path.GetDirectoryName(companion)!)=="companion");
            string package=Path.GetDirectoryName(Path.GetDirectoryName(companion)!)!;
            // Metadata-only namespace pin begins before the source proof,
            // holds the NTFS root/ancestors and exact existing children until
            // all bounded metadata writes are independently read back.
            using var metadata=new CatalogProofMetadataScope(parent);
            using var sourceScope=new Scope(sourceRoot);using var toolsScope=new Scope(toolsRoot);using var packageScope=new Scope(package);
            string[] distinct=[parent,sourceRoot,toolsRoot,package];
            string[] physical=[metadata.ParentPhysical,ManagedCandidateDispatchWorker.Physical(sourceScope),
                ManagedCandidateDispatchWorker.Physical(toolsScope),ManagedCandidateDispatchWorker.Physical(packageScope)];
            for(int i=0;i<distinct.Length;i++)for(int j=i+1;j<distinct.Length;j++)Require(!Overlaps(distinct[i],distinct[j])&&!Overlaps(physical[i],physical[j]));
            Require(!ManagedCandidateAppPlanContract.SameOrUnder(selectionPath,parent));
            metadata.RequireOutside(selectionFile);
            metadata.AssertFresh();var config=new WindowsWorkerConfiguration(state,[new("source",sourceRoot,"source"),new("stage",stage,"staging")]);
            WindowsMediaWorker.ValidateRoots(config);
            using var original=sourceScope.Read(selection.RelativePath);
            var observation=WindowsPublication.Observe(original,true);
            Require(observation==selection.Observation.ToFileObservation());
            string sourceSha=await Hash(original,deadline.Token);
            Require(WindowsPublication.Observe(original,true)==observation&&(selection.CopySha256 is null||selection.CopySha256==sourceSha)&&
                (selection.AssetSha256 is null||selection.AssetSha256==sourceSha));
            var source=new WorkerSource("source",selection.RelativePath,observation,sourceSha);
            var review=new AvcReviewedPpsSourceReview(new(source,selection.AssetId,selection.CopyId,selection.OriginalLanguages,selection.Tracks,selection.ConfirmSourceComplete),ReviewedPpsCandidateContract.SourceAlgorithm);
            using var ffmpeg=toolsScope.Read("bin/ffmpeg.exe");using var ffprobe=toolsScope.Read("bin/ffprobe.exe");
            var inspector=new WindowsAvcUnspecifiedSourceInspector(config,toolsRoot);
            // Operator's selection digest authorized only this read-only proof;
            // an independently reviewed command/plan approval happens afterward.
            var proof=await inspector.InspectReviewedPpsPinnedAsync(review,new HashSet<string>(StringComparer.Ordinal){AvcUnspecifiedProofPolicy.Digest(review)},
                sourceScope,original,toolsScope,ffmpeg,ffprobe,deadline.Token);
            byte[] proofBytes=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(proof));string proofSha=Sha(proofBytes);
            var command=new ReviewedPpsCandidateCommand(review,proofSha,Guid.NewGuid().ToString("N"),"stage",selection.Profile,true);
            ManagedCandidateAppPlanContract.ValidateCatalogSelection(selectionBytes,selectionSha,command,sourceRoot);
            Require(WindowsPublication.Observe(original,true)==observation&&await Hash(original,deadline.Token)==sourceSha&&
                WindowsPublication.Observe(original,true)==observation&&Read(selectionFile).AsSpan().SequenceEqual(selectionBytes));
            Require(ManagedCandidateDispatchWorker.Physical(sourceScope)==physical[1]&&ManagedCandidateDispatchWorker.Physical(toolsScope)==physical[2]&&
                ManagedCandidateDispatchWorker.Physical(packageScope)==physical[3]);
            metadata.RequireOutside(selectionFile);metadata.AssertFresh();deadline.Token.ThrowIfCancellationRequested();
            var invocation=new NativeReceiptLocalInvocation(config,command,toolsRoot);
            byte[] invocationBytes=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(invocation));
            string invocationPath=Path.Combine(invocationDirectory,"receipt-invocation.json"),invocationBytesSha=Sha(invocationBytes),commandSha=ReviewedPpsCandidateContract.Digest(command);
            string invocationSha=NativeReceiptRoundtrip.Digest(new{algorithm=InvocationAlgorithm,sourceCommit=commit,tree,invocationPath,invocationBytesSha256=invocationBytesSha,commandSha256=commandSha});
            metadata.WriteNew(ManagedCandidateAppPlanContract.CatalogSelectionName,selectionBytes);
            metadata.WriteNew(ManagedCandidateAppPlanContract.FullTitleProofName,proofBytes);
            metadata.WriteNew("receipt-invocation.json",invocationBytes);
            metadata.AssertComplete();
            Console.WriteLine(ExecutionContract.Serialize(new{algorithm="catalog-native-readonly-proof-preparation-v1",selectionSha256=selectionSha,sourceSha256=sourceSha,sourceProofSha256=proofSha,
                invocationBytesSha256=invocationBytesSha,invocationSha256=invocationSha,commandSha256=commandSha,jobId=command.JobId,profile=command.Profile,wholeTitleProofPerformed=true,planApproved=false,executable=false,archiveEligible=false}));
            return 0;
        }
        catch(Exception){Console.Error.WriteLine("candidate-prove-catalog refused; no candidate was authorized");return 2;}
        finally{Console.CancelKeyPress-=cancel;}
    }
}
