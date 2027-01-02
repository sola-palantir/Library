using System.Text.Json;
using Library.Execution;
using Library.Manager;
using Xunit;

namespace Library.Tests;

public sealed class InstalledCandidateLauncherTests
{
    static string H(char c)=>new(c,64);
    static readonly DateTimeOffset Now=new(2027,1,1,0,0,0,TimeSpan.Zero);
    static string D<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    static (Installation Installation,Release Release,Manifest Manifest,string Home,string PlanPath,ManagedCandidateAppPlan Plan) Fixture()
    {
        string parent=Path.Combine(Path.GetTempPath(),"installed-candidate-binding-"+Guid.NewGuid().ToString("N"));
        string home=Path.Combine(parent,"home"),directory="releases/"+Guid.NewGuid().ToString("N");
        string root=Path.Combine(home,directory.Replace('/',Path.DirectorySeparatorChar));
        string candidate=Path.Combine(parent,ManagedCandidateAppPlanContract.FullTitleParentPrefix+Guid.NewGuid().ToString("N"));
        string path=Path.Combine(candidate,ManagedCandidateAppPlanContract.PlanName);
        var source=new WorkerSource("source","invented.mkv",new(100,1,"invented-source"),H('a'));
        var cmd=new ReviewedPpsCandidateCommand(new(new(source,1,1,["eng"],[new(1,"eng","main")],true),
            ReviewedPpsCandidateContract.SourceAlgorithm),H('b'),Guid.NewGuid().ToString("N"),"stage",ReviewedPpsCandidateContract.Cpu,true);
        string commit=new('c',40),tree=new('d',40);
        var install=new Installation(Guid.NewGuid().ToString("N"),5088);
        var manifest=new Manifest(1,"0.3.0-preview.999",1,1,6,"catalog-only","sha256:"+H('a'),"image.tar",false,
            [new(InstalledRecoveryLauncher.Api,1,H('a')),new(InstalledRecoveryLauncher.Manager,1,H('a')),new(InstalledRecoveryLauncher.Companion,1,H('a'))],
            commit,tree,Bundle.RecoveryWorkspaceCapability);
        var release=new Release(directory,H('a'),manifest.Version,manifest.CatalogSchema,manifest.ImageId,"invented-volume","invented-container");
        var plan=new ManagedCandidateAppPlan(1,commit,tree,Path.Combine(candidate,"invocation","receipt-invocation.json"),
            H('e'),H('f'),D(cmd),cmd,Path.Combine(root,InstalledRecoveryLauncher.Manager.Replace('/',Path.DirectorySeparatorChar)),H('a'),
            Path.Combine(root,InstalledRecoveryLauncher.Companion.Replace('/',Path.DirectorySeparatorChar)),H('a'),cmd.SourceProofSha256,
            ManagedCandidateAppPlanContract.FullTitleScope,Now.AddHours(1),Now.AddMinutes(-1),H('9'));
        return(install,release,manifest,home,path,plan);
    }
    [Fact]
    public void ExactInstalledStrictBindingRefusesLegacyScopeWrongProvenanceOptionalPolicyAndPort()
    {
        var f=Fixture();
        void Valid(ManagedCandidateAppPlan plan,Manifest? manifest=null,int port=5192,string? path=null)=>
            InstalledCandidateLauncher.ValidateBinding(f.Installation,f.Release,manifest??f.Manifest,f.Home,path??f.PlanPath,plan,port,Now);
        Valid(f.Plan);
        Assert.Throws<InvalidDataException>(()=>Valid(f.Plan with{CatalogSelectionSha256=null}));
        Assert.Throws<InvalidDataException>(()=>Valid(f.Plan with{CatalogSelectionSha256=H('0')}));
        Assert.Throws<InvalidDataException>(()=>Valid(f.Plan with{Scope=null,ApprovedFromUtc=null,ApprovedUntilUtc=null}));
        Assert.Throws<InvalidDataException>(()=>Valid(f.Plan with{ApprovedUntilUtc=Now}));
        Assert.Throws<InvalidDataException>(()=>Valid(f.Plan with{InstallationCommit=new string('e',40)}));
        Assert.Throws<InvalidDataException>(()=>Valid(f.Plan,f.Manifest with{RecoveryWorkspace=null}));
        Assert.Throws<InvalidDataException>(()=>Valid(f.Plan,f.Manifest with{SourceTree=new string('e',40)}));
        Assert.Throws<InvalidDataException>(()=>Valid(f.Plan with{ManagerExecutable=Path.Combine(f.Home,"other.exe")}));
        Assert.Throws<InvalidDataException>(()=>Valid(f.Plan with{CompanionSha256=H('d')}));
        Assert.Throws<InvalidDataException>(()=>Valid(f.Plan with{GeneratedEvidenceSha256=H('e')}));
        Assert.Throws<InvalidDataException>(()=>Valid(f.Plan,port:f.Installation.Port));
        Assert.Throws<InvalidDataException>(()=>Valid(f.Plan,port:80));
        Assert.Throws<InvalidDataException>(()=>Valid(f.Plan,path:Path.Combine(f.Home,"nested",ManagedCandidateAppPlanContract.PlanName)));
        var dts=f.Plan.Command with{DtsDurationPolicy=ReviewedPpsCandidateContract.DtsDurationPolicy};
        Assert.Throws<InvalidDataException>(()=>Valid(f.Plan with{Command=dts,CommandSha256=D(dts)}));
        var clock=f.Plan.Command with{SourceReview=f.Plan.Command.SourceReview with{EditorialClockPolicy=ReviewedPpsCandidateContract.OptionalEditorialClockPolicy}};
        Assert.Throws<InvalidDataException>(()=>Valid(f.Plan with{Command=clock,CommandSha256=D(clock)}));
        Assert.False(Directory.Exists(f.Home));
    }

    [Fact]
    public void ReadinessRequiresExactApprovedSingleQueuedStrictCandidateAndNeverGeneratedOrRecovery()
    {
        var f=Fixture();var plan=f.Plan;
        JsonElement Body(string mode="managed-native",string? scope=ManagedCandidateAppPlanContract.FullTitleScope,
            string? approved=null,string? jobId=null,string? commandSha=null,string? proofSha=null,string? sourceSha=null,
            string? profile=null,string state="queued",bool launchAllowed=true,int jobs=1,string? selectionSha=null)
        {
            var row=new{jobId=jobId??plan.Command.JobId,commandSha256=commandSha??plan.CommandSha256,
                sourceProofSha256=proofSha??plan.Command.SourceProofSha256,sourceSha256=sourceSha??plan.Command.SourceReview.Review.Source.Sha256,
                profile=profile??plan.Command.Profile,launchAllowed,snapshot=new{state=new{status=state}}};
            return JsonSerializer.SerializeToElement(new{mode,scope,approvedPlanSha256=approved??H('f'),catalogSelectionSha256=selectionSha??plan.CatalogSelectionSha256,
                jobs=Enumerable.Repeat(row,jobs).ToArray()},ExecutionContract.Json);
        }
        bool Ready(JsonElement body)=>InstalledRecoveryLauncher.CandidateReady(body,H('f'),plan);
        Assert.True(Ready(Body()));
        Assert.False(Ready(Body(mode:"invented-queue")));Assert.False(Ready(Body(mode:"managed-recovery")));
        Assert.False(Ready(Body(selectionSha:H('1'))));
        Assert.False(Ready(Body(scope:null)));Assert.False(Ready(Body(approved:H('a'))));
        Assert.False(Ready(Body(jobId:new string('e',32))));Assert.False(Ready(Body(commandSha:H('d'))));
        Assert.False(Ready(Body(proofSha:H('e'))));Assert.False(Ready(Body(sourceSha:H('c'))));
        Assert.False(Ready(Body(profile:ReviewedPpsCandidateContract.Gpu)));
        Assert.False(Ready(Body(state:"running",launchAllowed:false)));Assert.False(Ready(Body(jobs:0)));Assert.False(Ready(Body(jobs:2)));
    }
}
