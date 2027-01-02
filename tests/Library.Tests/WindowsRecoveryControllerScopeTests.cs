using Library.Api;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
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
        string eventPath=Path.Combine(scratch.Parent,State,"00001.json");
        WindowsRecoveryControllerScope.FileIdentity original;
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
            // Actual NTFS directory-list pins also deny this closed child's
            // rename: the journal cannot be substituted during a live scope.
            Refused(()=>File.Move(eventPath,eventPath+".retained"));
            using(var unchanged=scope.OpenRead("00001.json"))
                Assert.Equal(original,scope.AssertFile("00001.json",unchanged));
            Assert.Equal(new[]{"00001.json"},scope.Names());
            scope.AssertDirectories();
        }
        // Once all pins are released, replacement is possible. Retain the
        // original under another name so its native ID cannot be recycled;
        // recreate the exact same bytes under the original name. Independent
        // native observations must distinguish this same-name substitution,
        // and a fresh scope must refuse adoption of the old controller state.
        File.Move(eventPath,eventPath+".retained");
        File.WriteAllText(eventPath,"invented event");
        Assert.Equal(File.ReadAllBytes(eventPath+".retained"),File.ReadAllBytes(eventPath));
        Assert.Equal(original,ObserveIdentity(eventPath+".retained"));
        Assert.NotEqual(original,ObserveIdentity(eventPath));
        using(var reopened=new WindowsRecoveryControllerScope(scratch.Parent))
            Assert.Throws<IOException>(()=>reopened.CreateState(State));
        // All namespace holds release; normal isolated scratch cleanup works.
        Directory.Move(Path.Combine(scratch.Root,"ancestor"),Path.Combine(scratch.Root,"released"));
    }

    [Fact]
    public void WindowsHistoricalStagingReviewPinsOnlyExactApprovedDirectChildNames()
    {
        if(!OperatingSystem.IsWindows())return;
        using var scratch=new Scratch();
        string plan=ManagedCandidateAppPlanContract.PlanName, review=CatalogStagingReviewContract.FileName(new string('a',64));
        string planPath=Path.Combine(scratch.Parent,plan),reviewPath=Path.Combine(scratch.Parent,review);
        File.WriteAllText(planPath,"invented historical plan");File.WriteAllText(reviewPath,"invented review");
        File.WriteAllText(Path.Combine(scratch.Parent,"other.json"),"invented other");
        byte[] original=File.ReadAllBytes(reviewPath);
        using(var scope=new WindowsRecoveryControllerScope(scratch.Parent))
        {
            // The original recovery namespace remains distinct; it cannot
            // open historical plan/review names through its existing API.
            Refused(()=>scope.OpenParentRead(plan));
            Refused(()=>scope.OpenParentRead(review));
            Refused(()=>scope.OpenHistoryParentRead("other.json"));
            Refused(()=>scope.OpenHistoryParentRead("../"+review));
            Refused(()=>scope.OpenHistoryParentRead(review+":stream"));
            using var p=scope.OpenHistoryParentRead(plan);
            using var r=scope.OpenHistoryParentRead(review);
            Assert.False(p.CanWrite);Assert.False(r.CanWrite);
            var planId=scope.AssertHistoryParentFile(plan,p);
            var reviewId=scope.AssertHistoryParentFile(review,r);
            Assert.NotEqual(planId,reviewId);
            Refused(()=>scope.AssertHistoryParentFile(plan,r));
            Refused(()=>File.Move(reviewPath,reviewPath+".renamed"));
            Refused(()=>File.WriteAllText(reviewPath,"substitution"));
            Assert.Equal(reviewId,scope.AssertHistoryParentFile(review,r));
        }
        Assert.Equal(original,File.ReadAllBytes(reviewPath));
        Assert.False(Directory.Exists(Path.Combine(scratch.Parent,State)));
    }

    // Independent native observation for the offline replacement regression;
    // no production scope internals or caller-supplied identity reused.
    static WindowsRecoveryControllerScope.FileIdentity ObserveIdentity(string path)
    {
        using var file=File.OpenRead(path);
        Assert.True(GetFileInformationByHandle(file.SafeFileHandle,out var info));
        return new(info.Volume,info.IndexHigh,info.IndexLow);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct NativeFileInfo
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;
        public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,out NativeFileInfo information);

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
