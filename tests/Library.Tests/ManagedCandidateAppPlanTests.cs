using System.Security.Cryptography;
using System.Text;
using Library.Execution;
using Xunit;

namespace Library.Tests;

public sealed class ManagedCandidateAppPlanTests
{
    sealed class Scratch:IDisposable
    {
        public string Home {get;}=Path.Combine(Path.GetTempPath(),"managed-plan-test-"+Guid.NewGuid().ToString("N"));
        public string Parent {get;}
        public string Fixture {get;}
        public string Pathname=>Path.Combine(Parent,ManagedCandidateAppPlanContract.PlanName);
        public string Tools=>Path.Combine(Home,"tools");
        public ManagedCandidateAppPlan Plan {get;}
        public Scratch()
        {
            Directory.CreateDirectory(Home);
            Parent=Directory.CreateDirectory(Path.Combine(Home,ManagedCandidateAppPlanContract.ParentPrefix+Guid.NewGuid().ToString("N"))).FullName;
            Fixture=Directory.CreateDirectory(Path.Combine(Parent,ManagedCandidateAppPlanContract.FixturePrefix+Guid.NewGuid().ToString("N"))).FullName;
            Directory.CreateDirectory(Tools);
            var manager=Path.Combine(Directory.CreateDirectory(Path.Combine(Home,"manager")).FullName,"Library.Manager.exe");
            var companion=Path.Combine(Directory.CreateDirectory(Path.Combine(Home,"companion")).FullName,"Library.Companion.exe");
            File.WriteAllText(manager,"invented non-executable manager bytes");File.WriteAllText(companion,"invented non-executable companion bytes");
            var source=Path.Combine(Directory.CreateDirectory(Path.Combine(Fixture,"source")).FullName,"invented.mkv");
            File.WriteAllText(source,"invented structural source bytes; never encoded");
            var review=new AvcUnspecifiedSourceReview(new WorkerSource("source","invented.mkv",new(new FileInfo(source).Length,1,"1:2:3"),Hash(source)),
                1,1,["eng"],[new(1,"eng","main"),new(2,"eng","subtitle")],true);
            var command=new ReviewedPpsCandidateCommand(new(review,ReviewedPpsCandidateContract.SourceAlgorithm),
                new string('a',64),Guid.NewGuid().ToString("N"),"stage",ReviewedPpsCandidateContract.Cpu,true);
            string invocation=Path.Combine(Fixture,"receipt-invocation.json");
            var config=new {stateRoot=Path.Combine(Fixture,"receipt-worker-state"),roots=new[]{
                new{id="source",path=Path.Combine(Fixture,"source"),role="source"},
                new{id="stage",path=Path.Combine(Fixture,"receipt-worker-stage"),role="staging"}}};
            File.WriteAllText(invocation,ExecutionContract.Serialize(new{configuration=config,command,toolsRoot=Tools}));
            var commit=new string('b',40);var tree=new string('c',40);var commandSha=D(command);var invocationBytesSha=Hash(invocation);
            var invocationSha=D(new{algorithm="reviewed-pps-local-full-title-invocation-v1",sourceCommit=commit,tree,
                invocationPath=invocation,invocationBytesSha256=invocationBytesSha,commandSha256=commandSha});
            Plan=new(1,commit,tree,invocation,invocationBytesSha,invocationSha,commandSha,command,
                manager,Hash(manager),companion,Hash(companion));
        }
        public string Write(ManagedCandidateAppPlan plan)
        {File.WriteAllText(Pathname,ExecutionContract.Serialize(plan));return Hash(Pathname);}
        public void Dispose()=>Directory.Delete(Home,true);
    }
    static string D<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    static string Hash(string file)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
    [Fact]
    public void ApprovedExactFixedPlanRoundTripsWithoutExecutingAnything()
    {
        using var s=new Scratch();
        var approved=s.Write(s.Plan);
        Assert.Equal(D(s.Plan),approved);
        var plan=ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,approved);
        Assert.Equal(ExecutionContract.Serialize(s.Plan),ExecutionContract.Serialize(plan));
        using var pin=ManagedCandidateAppPlanContract.OpenVerifiedFile(plan.ManagerExecutable,plan.ManagerSha256);
        Assert.True(pin.Length>0);
    }
    [Fact]
    public void ChangedPlanInvocationSourceAndManagerOrCompanionAreRefused()
    {
        using var s=new Scratch();
        var approved=s.Write(s.Plan);
        Assert.Throws<InvalidDataException>(()=>ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,new string('e',64)));
        File.AppendAllText(s.Pathname," ");
        Assert.Throws<InvalidDataException>(()=>ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,Hash(s.Pathname)));
        approved=s.Write(s.Plan);
        foreach(var file in new[]{s.Plan.InvocationPath,s.Plan.ManagerExecutable,s.Plan.CompanionExecutable,
            Path.Combine(s.Fixture,"source","invented.mkv")})
        {
            var old=File.ReadAllBytes(file);File.AppendAllText(file,"changed");
            Assert.Throws<InvalidDataException>(()=>ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,approved));
            File.WriteAllBytes(file,old);
        }
        Assert.Equal(s.Plan.CommandSha256,ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,approved).CommandSha256);
    }
    [Fact]
    public void FreshDigestsCannotApproveWrongGeneratedScopeOrUnqualifiedProfile()
    {
        using var s=new Scratch();
        var command=s.Plan.Command with {TargetRootId="other"};
        var wrong=s.Plan with {Command=command,CommandSha256=D(command)};
        Assert.Throws<InvalidDataException>(()=>ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,s.Write(wrong)));
        wrong=s.Plan with {ManagerExecutable=Path.Combine(s.Parent,"Library.Manager.exe")};
        Assert.Throws<InvalidDataException>(()=>ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,s.Write(wrong)));
        wrong=s.Plan with {InvocationPath=Path.Combine(s.Parent,"receipt-invocation.json")};
        Assert.Throws<InvalidDataException>(()=>ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,s.Write(wrong)));
        wrong=s.Plan with {CompanionSha256=new string('e',64)};
        Assert.Throws<InvalidDataException>(()=>ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,s.Write(wrong)));
    }
}
