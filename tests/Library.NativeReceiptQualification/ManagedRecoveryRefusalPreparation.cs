using System.Text.Json;
using Library.Execution;

internal static partial class NativeReceiptQualification
{
    // Deliberately malformed invented structural evidence: cannot pass the
    // typed Companion proof gate. This qualifies actual API/Manager/Companion
    // refusal without fabricating a successful DTS-HD MA native fixture.
    static int PrepareManagedRecoveryRefusal(string[] args)
    {
        try
        {
            Require(args.Length==4&&OperatingSystem.IsWindows()&&Environment.Is64BitProcess,"Exact invented recovery refusal prep arguments required.");
            string top=Absolute(args[1]),manager=Absolute(args[2]),companion=Absolute(args[3]);
            const string prefix="library-managed-recovery-refusal-";
            var name=Path.GetFileName(top);
            Require(name.StartsWith(prefix,StringComparison.Ordinal)&&Guid.TryParseExact(name[prefix.Length..],"N",out var id)&&id!=Guid.Empty&&name[prefix.Length..]==id.ToString("N")&&Directory.Exists(top)&&!Directory.EnumerateFileSystemEntries(top).Any(),"Fresh named invented scratch required.");
            string package=Path.GetDirectoryName(Path.GetDirectoryName(manager)!)!;
            Require(!Overlaps(top,package)&&!Overlaps(PhysicalDirectory(top),PhysicalDirectory(package)),"Invented refusal scratch cannot overlap package.");
            for(DirectoryInfo? dir=new(top);dir is not null;dir=dir.Parent)
                Require((dir.Attributes&FileAttributes.ReparsePoint)==0,"Invented refusal root must not traverse reparse points.");
            string Dir(string n)=>Directory.CreateDirectory(Path.Combine(top,n)).FullName;
            var parent=Dir(ManagedRecoveryPlanContract.ParentPrefix+Id());var sourceRoot=Dir("invented-source");var stage=Dir("invented-stage");
            var state=Dir("invented-state");var tools=Dir("invented-tools");var historic=Dir("invented-history");
            string original=Path.Combine(sourceRoot,"invented.mkv");WriteNew(original,"Invented nonmedia sentinel; not a DTS-HD MA source.");
            var src=new WorkerSource("source","invented.mkv",new(new FileInfo(original).Length,File.GetLastWriteTimeUtc(original).Ticks,"invented-original"),Hash(original));
            var sr=new AvcReviewedPpsSourceReview(new(src,1,1,["eng"],[new(1,"eng","main")],true),ReviewedPpsCandidateContract.SourceAlgorithm);
            var proof=new{algorithm=ReviewedPpsCandidateContract.SourceAlgorithm,core=new{source=src},executable=false,archiveEligible=false};
            var command=new ReviewedPpsCandidateCommand(sr,Digest(proof),Id(),"stage",ReviewedPpsCandidateContract.Gpu,true,ReviewedPpsCandidateContract.DtsDurationPolicy);
            string partialName=ReviewedPpsCandidateContract.Destination(command)+".partial",partialPath=Path.Combine(stage,partialName);
            WriteNew(partialPath,"Invented nonmedia retained partial sentinel.");
            var partial=new WorkerSource("stage",partialName,new(new FileInfo(partialPath).Length,File.GetLastWriteTimeUtc(partialPath).Ticks,"invented-partial"),Hash(partialPath));
            var config=new{stateRoot=state,roots=new[]{new{id="source",path=sourceRoot,role="source"},new{id="stage",path=stage,role="staging"}}};
            string oldPath=Path.Combine(historic,"old.json");WriteNew(oldPath,ExecutionContract.Serialize(new{configuration=config,command,toolsRoot=tools}));
            var cmdSha=Digest(command);var oldSha=Hash(oldPath);
            string commit=QualificationProvenance.Commit,tree=QualificationProvenance.Tree;
            var oldInvocation=Digest(new{algorithm=InvocationAlgorithm,sourceCommit=commit,tree,invocationPath=oldPath,invocationBytesSha256=oldSha,commandSha256=cmdSha});
            var historical=new{algorithm=ManagedRecoveryPlanContract.HistoricalAlgorithm,historicalInvocationPath=oldPath,historicalInstallationCommit=commit,historicalInstallationTree=tree,
                historicalInvocationBytesSha256=oldSha,historicalInvocationSha256=oldInvocation,historicalCommandSha256=cmdSha,intentSha256=cmdSha,historicalCommand=command,candidate=partial,sourceProofSha256=Digest(proof)};
            var prior=new{algorithm=ManagedRecoveryPlanContract.HistoricalAlgorithm,reviewSha256=Digest(historical),review=historical,historicalInvocationSha256=oldInvocation,
                historicalCommandSha256=cmdSha,intentSha256=cmdSha,source=src,candidate=partial,sourceProofSha256=Digest(proof),sourceProof=proof,
                outputProof=new{invented="intentionally invalid"},dtsNormalizationSha256=new string('a',64),fullDecodePerformed=true,terminalReceiptEligible=false,executable=false,archiveEligible=false};
            var review=new{algorithm=ManagedRecoveryPlanContract.Algorithm,recoveryReview=historical,approvedRecoveryEvidenceSha256=Digest(prior),confirmStagingOnly=true};
            var inv=Path.Combine(parent,ManagedRecoveryPlanContract.InvocationName);WriteNew(inv,ExecutionContract.Serialize(new{configuration=config,review,recovery=prior,toolsRoot=tools}));
            var now=DateTimeOffset.UtcNow;var plan=new ManagedRecoveryPlan(1,commit,tree,inv,Hash(inv),Digest(review),Digest(prior),command,cmdSha,partial,manager,Hash(manager),companion,Hash(companion),now,now.AddMinutes(10),false);
            string planPath=Path.Combine(parent,ManagedRecoveryPlanContract.PlanName);WriteNew(planPath,ExecutionContract.Serialize(plan));
            string planSha=Hash(planPath);_=ManagedRecoveryPlanContract.ReadApproved(planPath,planSha);
            Console.WriteLine(ExecutionContract.Serialize(new{inventedRefusalOnly=true,Parent=parent,planPath,planSha256=planSha,original,partialPath,sourceSha256=src.Sha256,partialSha256=partial.Sha256,state,stage,tools}));
            return 0;
        }
        catch(Exception){Console.Error.WriteLine("Invented recovery refusal preparation failed.");return 2;}
    }
}
