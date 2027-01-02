using Library.Companion;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;

public sealed class CatalogProofMetadataScopeTests
{
    static string Selection=>ManagedCandidateAppPlanContract.CatalogSelectionName;
    static string Proof=>ManagedCandidateAppPlanContract.FullTitleProofName;
    const string Invocation="receipt-invocation.json";
    sealed class Scratch:IDisposable
    {
        public string Root {get;}=Path.Combine(Path.GetTempPath(),"library-proof-metadata-tests-"+Guid.NewGuid().ToString("N"));
        public string Ancestor=>Path.Combine(Root,"ancestor");
        public string Parent {get;}
        public string InvocationDir=>Path.Combine(Parent,"invocation");
        public string Stage=>Path.Combine(InvocationDir,"receipt-worker-stage");
        public string State=>Path.Combine(InvocationDir,"receipt-worker-state");
        public Scratch()
        {
            Parent=Path.Combine(Ancestor,ManagedCandidateAppPlanContract.FullTitleParentPrefix+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Stage);Directory.CreateDirectory(State);
        }
        public void Dispose()=>Directory.Delete(Root,true);
    }
    static void Refused(Action action)=>Assert.True(Record.Exception(action) is IOException or UnauthorizedAccessException);

    [Fact]
    public void WindowsCatalogProofHoldsAncestorParentInvocationAndExactOutputFiles()
    {
        if(!OperatingSystem.IsWindows())return;
        using var scratch=new Scratch();
        string outside=Path.Combine(scratch.Root,"outside-selection.json");File.WriteAllText(outside,"invented input");
        using(var metadata=new CatalogProofMetadataScope(scratch.Parent))
        {
            metadata.AssertFresh();
            using(var input=File.OpenRead(outside))metadata.RequireOutside(input);
            Refused(()=>Directory.Move(scratch.Ancestor,Path.Combine(scratch.Root,"moved-ancestor")));
            Refused(()=>Directory.Move(scratch.Parent,Path.Combine(scratch.Ancestor,"moved-parent")));
            Refused(()=>Directory.Move(scratch.InvocationDir,Path.Combine(scratch.Parent,"moved-invocation")));
            Refused(()=>Directory.Move(scratch.Stage,Path.Combine(scratch.InvocationDir,"moved-stage")));
            Refused(()=>Directory.Move(scratch.State,Path.Combine(scratch.InvocationDir,"moved-state")));
            Assert.Throws<IOException>(()=>metadata.WriteNew("../outside.json","invented"u8.ToArray()));
            Assert.Throws<IOException>(()=>metadata.WriteNew(Proof,"invented out-of-order proof"u8.ToArray()));
            metadata.WriteNew(Selection,"invented selection"u8.ToArray());
            string selectionPath=Path.Combine(scratch.InvocationDir,Selection);
            Refused(()=>File.Move(selectionPath,selectionPath+".moved"));
            Refused(()=>File.AppendAllText(selectionPath,"tamper"));
            Assert.Throws<IOException>(()=>metadata.WriteNew(Selection,"overwrite"u8.ToArray()));
            metadata.WriteNew(Proof,"invented proof"u8.ToArray());
            metadata.WriteNew(Invocation,"invented invocation"u8.ToArray());
            metadata.AssertComplete();
            Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Stage));
            Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.State));
        }
        Assert.Equal("invented selection",File.ReadAllText(Path.Combine(scratch.InvocationDir,Selection)));
        Assert.Equal("invented proof",File.ReadAllText(Path.Combine(scratch.InvocationDir,Proof)));
        Assert.Equal("invented invocation",File.ReadAllText(Path.Combine(scratch.InvocationDir,Invocation)));
        Assert.Equal("invented input",File.ReadAllText(outside));
        // All holds release after the metadata phase.
        Directory.Move(scratch.Ancestor,Path.Combine(scratch.Root,"released"));
    }

    [Fact]
    public void WindowsCatalogProofRefusesExistingOrInjectedNamespaceEntries()
    {
        if(!OperatingSystem.IsWindows())return;
        using var scratch=new Scratch();
        var existing=Path.Combine(scratch.InvocationDir,Selection);
        File.WriteAllText(existing,"existing exact bytes");
        Assert.Throws<IOException>(()=>new CatalogProofMetadataScope(scratch.Parent));
        Assert.Equal("existing exact bytes",File.ReadAllText(existing));
        File.Delete(existing);
        using(var metadata=new CatalogProofMetadataScope(scratch.Parent))
        {
            // Child creation may still be permitted beneath the held
            // directories. If an unexpected entry appears, the next exact
            // metadata operation fails closed before opening its output.
            string injected=Path.Combine(scratch.InvocationDir,"unexpected.json");
            var error=Record.Exception(()=>File.WriteAllText(injected,"invented injection"));
            if(error is null)
            {
                Assert.Throws<IOException>(()=>metadata.WriteNew(Selection,"invented"u8.ToArray()));
                Assert.False(File.Exists(existing));
                Assert.Equal("invented injection",File.ReadAllText(injected));
            }
            else Assert.True(error is IOException or UnauthorizedAccessException);
        }
    }

    [Fact]
    public void WindowsCatalogProofRefusesReparseInvocationWhenCreationPermitted()
    {
        if(!OperatingSystem.IsWindows())return;
        using var scratch=new Scratch();
        Directory.Move(scratch.InvocationDir,Path.Combine(scratch.Root,"outside-invocation"));
        try{Directory.CreateSymbolicLink(scratch.InvocationDir,Path.Combine(scratch.Root,"outside-invocation"));}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return;}
        Assert.Throws<IOException>(()=>new CatalogProofMetadataScope(scratch.Parent));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(scratch.Root,"outside-invocation")));
    }
}
