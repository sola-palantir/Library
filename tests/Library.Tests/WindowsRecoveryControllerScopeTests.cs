using Library.Api;
using Xunit;

namespace Library.Tests;

public sealed class WindowsRecoveryControllerScopeTests
{
    const string State="recovery-controller-state";
    static void Refused(Action action)
    {
        var error=Record.Exception(action);
        Assert.True(error is IOException or UnauthorizedAccessException,
            $"Expected namespace operation refusal, observed {(error is null?"successful operation":error.GetType().Name)}.");
    }
    sealed class Scratch:IDisposable
    {
        public string Root {get;}=Path.Combine(Path.GetTempPath(),"library-recovery-scope-test-"+Guid.NewGuid().ToString("N"));
        public string Parent=>Path.Combine(Root,"ancestor","parent");
        public Scratch()=>Directory.CreateDirectory(Parent);
        public void Dispose()=>Directory.Delete(Root,true);
    }

    [Fact]
    public void WindowsPinnedAncestorsFixedChildAndNativeFileIdentity()
    {
        if(!OperatingSystem.IsWindows())return;
        using var scratch=new Scratch();
        File.WriteAllText(Path.Combine(scratch.Parent,"managed-recovery-plan.json"),"invented plan");
        File.WriteAllText(Path.Combine(scratch.Parent,"recovery-invocation.json"),"invented invocation");
        using(var scope=new WindowsRecoveryControllerScope(scratch.Parent))
        {
            scope.AssertDirectories();
            Assert.Equal(new[]{"managed-recovery-plan.json","recovery-invocation.json"},scope.ParentNames().Order(StringComparer.Ordinal));
            using(var plan=scope.OpenParentRead("managed-recovery-plan.json"))
            {
                var identity=scope.AssertParentFile("managed-recovery-plan.json",plan);
                Assert.Throws<IOException>(()=>scope.AssertParentFile("recovery-invocation.json",plan));
                Assert.Equal(identity,scope.AssertParentFile("managed-recovery-plan.json",plan));
                Refused(()=>File.Move(Path.Combine(scratch.Parent,"managed-recovery-plan.json"),
                    Path.Combine(scratch.Parent,"moved-plan.json")));
            }
            Refused(()=>Directory.Move(Path.Combine(scratch.Root,"ancestor"),Path.Combine(scratch.Root,"moved-ancestor")));
            Refused(()=>Directory.Move(scratch.Parent,Path.Combine(scratch.Root,"ancestor","moved-parent")));
            scope.AssertDirectories();
            Assert.Throws<IOException>(()=>scope.CreateState("../outside"));
            scope.CreateState(State);
            Assert.Throws<IOException>(()=>scope.CreateState(State));
            Assert.Empty(scope.Names());
            Refused(()=>Directory.Move(Path.Combine(scratch.Parent,State),Path.Combine(scratch.Parent,"other-state")));
            Assert.Throws<IOException>(()=>scope.CreateFileNew("../escape.json"));
            Assert.Throws<IOException>(()=>scope.CreateFileNew("00001.json:alternate"));
            Assert.Throws<IOException>(()=>scope.CreateFileNew("CON.json"));
            Assert.Throws<IOException>(()=>scope.OpenParentRead("other.json"));
            WindowsRecoveryControllerScope.FileIdentity original;
            using(var eventFile=scope.CreateFileNew("00001.json"))
            {
                original=scope.AssertFile("00001.json",eventFile);
                eventFile.Write("invented event"u8);eventFile.Flush(true);
                Assert.Equal(original,scope.AssertFile("00001.json",eventFile));
                Assert.Throws<IOException>(()=>scope.AssertFile("00002.json",eventFile));
                Assert.Throws<IOException>(()=>scope.CreateFileNew("00001.json"));
            }
            using(var eventFile=scope.OpenRead("00001.json"))
            {
                Assert.Equal(original,scope.AssertFile("00001.json",eventFile));
                Assert.Equal("invented event",new StreamReader(eventFile,leaveOpen:true).ReadToEnd());
                Assert.Equal(original,scope.AssertFile("00001.json",eventFile));
                using var foreign=File.OpenRead(Path.Combine(scratch.Parent,State,"00001.json"));
                Assert.Throws<IOException>(()=>scope.AssertFile("00001.json",foreign));
            }
            Assert.Equal(new[]{"00001.json"},scope.Names());
            var eventPath=Path.Combine(scratch.Parent,State,"00001.json");
            // Move the now-closed original aside so its native file ID cannot
            // be immediately recycled. Exact path may be reopened only as a
            // distinct identity and must not pass the controller's old ID.
            File.Move(eventPath,eventPath+".retained");
            File.WriteAllText(eventPath,"invented new event");
            using(var replacement=scope.OpenRead("00001.json"))
                Assert.NotEqual(original,scope.AssertFile("00001.json",replacement));
            scope.AssertDirectories();
        }
        // All namespace holds release; normal isolated scratch cleanup works.
        Directory.Move(Path.Combine(scratch.Root,"ancestor"),Path.Combine(scratch.Root,"released"));
    }

    [Fact]
    public void WindowsPreexistingStateNeverAdoptedAndSymlinkRefused()
    {
        if(!OperatingSystem.IsWindows())return;
        using var scratch=new Scratch();
        Directory.CreateDirectory(Path.Combine(scratch.Parent,State));
        File.WriteAllText(Path.Combine(scratch.Parent,State,"existing.txt"),"invented");
        using(var scope=new WindowsRecoveryControllerScope(scratch.Parent))
            Assert.Throws<IOException>(()=>scope.CreateState(State));
        Assert.Equal("invented",File.ReadAllText(Path.Combine(scratch.Parent,State,"existing.txt")));
        // Windows symlink creation may require Developer Mode or elevation;
        // the rest of the exact native tests remain mandatory.
        string target=Path.Combine(scratch.Root,"outside");
        Directory.CreateDirectory(target);
        string alias=Path.Combine(scratch.Parent,"alias");
        try{Directory.CreateSymbolicLink(alias,target);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return;}
        Assert.Throws<IOException>(()=>new WindowsRecoveryControllerScope(alias));
    }
}
