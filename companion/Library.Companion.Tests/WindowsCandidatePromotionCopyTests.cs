using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;

public sealed class WindowsCandidatePromotionCopyTests
{
    [Fact]
    public void PromotionFreeSpaceRequiresExactCandidateBytesPlusBoundedReserve()
    {
        long bytes=256L<<20;ulong required=(ulong)(bytes+WindowsCandidatePromotionCopy.FreeSpaceMargin);
        WindowsCandidatePromotionCopy.RequireSpace(required,bytes);
        Assert.Throws<IOException>(()=>WindowsCandidatePromotionCopy.RequireSpace(required-1,bytes));
        Assert.Throws<IOException>(()=>WindowsCandidatePromotionCopy.RequireSpace(ulong.MaxValue,0));
        Assert.Throws<IOException>(()=>WindowsCandidatePromotionCopy.RequireSpace(ulong.MaxValue,(100L<<30)+1));
    }

    sealed class Fixture:IDisposable
    {
        internal string Home=Path.Combine(Path.GetTempPath(),"library-promotion-tests-"+Guid.NewGuid().ToString("N"));
        internal WindowsCandidatePromotionCopyPlan Plan;
        internal string Source=>Path.Combine(Plan.SourceRoot,Plan.Source.RelativePath);
        internal string Stage=>Path.Combine(Plan.StagedRoot,Plan.Staged.RelativePath);
        internal string Target=>Path.Combine(Plan.LibraryRoot,WindowsCandidatePromotionCopy.Destination(Plan.PromotionId));
        internal string Partial=>Target+".partial";
        internal Fixture()
        {
            string source=Path.Combine(Home,"ancestor","source"),stage=Path.Combine(Home,"ancestor","stage"),
                library=Path.Combine(Home,"ancestor","library"),journal=Path.Combine(Home,"ancestor","journal");
            foreach(var path in new[]{source,stage,library,journal})Directory.CreateDirectory(path);
            File.WriteAllBytes(Path.Combine(source,"invented-source.mkv"),"invented original bytes"u8.ToArray());
            File.WriteAllBytes(Path.Combine(stage,"invented-stage.mkv"),"invented approved candidate bytes"u8.ToArray());
            WorkerSource Observe(string id,string root,string name)
            {
                using var read=File.OpenRead(Path.Combine(root,name));
                return new(id,name,WindowsPublication.Observe(read,true),Convert.ToHexStringLower(SHA256.HashData(read)));
            }
            using var directory=new PromotionDirectory(library);using var journalPin=new PromotionDirectory(journal);
            Plan=new(1,Guid.NewGuid().ToString("N"),Guid.NewGuid().ToString("N"),new string('a',64),
                Observe("source",source,"invented-source.mkv"),Observe("stage",stage,"invented-stage.mkv"),source,stage,
                "library",library,journal,directory.LibraryDirectoryIdentitySha256,journalPin.LibraryDirectoryIdentitySha256);
        }
        internal WindowsCandidatePromotionCopyEvidence Run(CancellationToken ct=default)=>WindowsCandidatePromotionCopy.Run(
            Plan,WindowsCandidatePromotionCopy.Digest(Plan),Plan.CatalogPromotionPlanSha256,ct);
        public void Dispose()=>Directory.Delete(Home,true);
        internal void Empty()
        {
            Assert.False(File.Exists(Target));Assert.False(File.Exists(Partial));Assert.Empty(Directory.EnumerateFileSystemEntries(Plan.JournalRoot));
        }
    }
    [Fact]
    public void WindowsInventedExactCopyAndJournalEvidence()
    {
        if(!OperatingSystem.IsWindows())return;
        using var f=new Fixture();
        var source=File.ReadAllBytes(f.Source);var stage=File.ReadAllBytes(f.Stage);
        var result=f.Run();
        Assert.Equal(source,File.ReadAllBytes(f.Source));Assert.Equal(stage,File.ReadAllBytes(f.Stage));
        Assert.Equal(stage,File.ReadAllBytes(f.Target));Assert.False(File.Exists(f.Partial));
        Assert.True(result.IndependentFinalReadback&&result.OriginalRetained&&result.StagedRetained);
        Assert.False(result.ArchiveEligible||result.Executable);
        Assert.Equal(f.Plan.Staged.Sha256,result.Final.Sha256);
        Assert.Equal(f.Plan.LibraryDirectoryIdentitySha256,result.LibraryDirectoryIdentitySha256);
        Assert.Equal(f.Plan.JournalDirectoryIdentitySha256,result.JournalDirectoryIdentitySha256);
        Assert.Equal(f.Plan.LibraryRootId,result.Final.RootId);
        Assert.Equal(WindowsCandidatePromotionCopy.Destination(f.Plan.PromotionId),result.Final.RelativePath);
        using(var final=File.OpenRead(f.Target))Assert.Equal(WindowsPublication.Observe(final,true),result.Final.Observation);
        foreach(var item in new[]{("promotion-intent.json",result.IntentSha256),("promotion-verified.json",result.VerifiedSha256),
            ("promotion-completed.json",result.CompletedSha256)})
            Assert.Equal(item.Item2,Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(f.Plan.JournalRoot,item.Item1)))));
        Assert.Throws<IOException>(()=>f.Run());Assert.Equal(stage,File.ReadAllBytes(f.Target));
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task WindowsFreshRegistrationReadbackRejectsChangedOrDeletedPreviouslyVerifiedBytes(bool deleted)
    {
        if(!OperatingSystem.IsWindows())return;
        using var f=new Fixture();var result=f.Run();
        var source=File.ReadAllBytes(f.Source);var stage=File.ReadAllBytes(f.Stage);
        using var signer=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var receipt=new CatalogPromotionPublication(1,f.Plan.CatalogPromotionPlanSha256,new string('a',64),new string('b',64),new string('c',64),
            WindowsCandidatePromotionCopy.Digest(f.Plan),result.Source,result.Staged,result.Final,result.IntentSha256,result.VerifiedSha256,result.CompletedSha256,
            DateTimeOffset.UtcNow,true,true,true,LibraryDirectoryIdentitySha256:result.LibraryDirectoryIdentitySha256);
        byte[] signedBytes=System.Text.Encoding.UTF8.GetBytes(ExecutionContract.Serialize(receipt));
        byte[] signature=signer.SignData(signedBytes,HashAlgorithmName.SHA256);
        using(var lib=new PromotionDirectory(f.Plan.LibraryRoot))
        using(var held=lib.Read(result.Final.RelativePath))
            await WindowsCandidatePromotionCopy.VerifyPinned(lib,result.Final,held,default);
        if(deleted)File.Delete(f.Target);
        else
        {
            byte[] changed=File.ReadAllBytes(f.Target);changed[0]^=0x01;
            // A same-sized change with the original timestamp must still
            // fail the full-byte reproof, not merely the observation check.
            var timestamp=File.GetLastWriteTimeUtc(f.Target);File.WriteAllBytes(f.Target,changed);File.SetLastWriteTimeUtc(f.Target,timestamp);
        }
        Assert.True(signer.VerifyData(signedBytes,signature,HashAlgorithmName.SHA256));
        using var directory=new PromotionDirectory(f.Plan.LibraryRoot);
        await Assert.ThrowsAnyAsync<IOException>(async ()=>{
            using var held=directory.Read(result.Final.RelativePath);
            await WindowsCandidatePromotionCopy.VerifyPinned(directory,result.Final,held,default);
        });
        Assert.Equal(source,File.ReadAllBytes(f.Source));Assert.Equal(stage,File.ReadAllBytes(f.Stage));
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WindowsOccupiedTargetOrPartialNeverOverwritten(bool final)
    {
        if(!OperatingSystem.IsWindows())return;
        using var f=new Fixture();string path=final?f.Target:f.Partial;
        File.WriteAllText(path,"preexisting");
        Assert.Throws<IOException>(()=>f.Run());
        Assert.Equal("preexisting",File.ReadAllText(path));Assert.Empty(Directory.EnumerateFileSystemEntries(f.Plan.JournalRoot));
        Assert.False(File.Exists(final?f.Partial:f.Target));
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WindowsChangedSourceOrStageRefusedBeforeIntent(bool source)
    {
        if(!OperatingSystem.IsWindows())return;
        using var f=new Fixture();File.AppendAllText(source?f.Source:f.Stage,"changed");
        Assert.Throws<IOException>(()=>f.Run());f.Empty();
    }
    [Fact]
    public void WindowsApprovalCancellationAndReusedStateFailBeforeMutation()
    {
        if(!OperatingSystem.IsWindows())return;
        using var f=new Fixture();string digest=WindowsCandidatePromotionCopy.Digest(f.Plan);
        Assert.Throws<IOException>(()=>WindowsCandidatePromotionCopy.Run(f.Plan,new string('b',64),f.Plan.CatalogPromotionPlanSha256,default));
        Assert.Throws<IOException>(()=>WindowsCandidatePromotionCopy.Run(f.Plan,digest,new string('b',64),default));f.Empty();
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(()=>f.Run(cancellation.Token));f.Empty();
        string existing=Path.Combine(f.Plan.JournalRoot,"prior-attempt");File.WriteAllText(existing,"retain");
        Assert.Throws<IOException>(()=>f.Run());Assert.Equal("retain",File.ReadAllText(existing));Assert.False(File.Exists(f.Target));Assert.False(File.Exists(f.Partial));
    }
    [Fact]
    public void WindowsHardLinkedStageAndRelativeEscapeRefusedBeforeIntent()
    {
        if(!OperatingSystem.IsWindows())return;
        using var f=new Fixture();
        string link=Path.Combine(f.Home,"extra-stage-link.mkv");
        Assert.True(CreateHardLinkW(link,f.Stage,IntPtr.Zero));
        Assert.Throws<IOException>(()=>f.Run());f.Empty();
        File.Delete(link);
        var original=f.Plan;
        f.Plan=original with{Staged=original.Staged with{RelativePath="../invented-stage.mkv"}};
        Assert.ThrowsAny<IOException>(()=>f.Run());f.Plan=original;f.Empty();
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool CreateHardLinkW(string fileName,string existingFileName,IntPtr reserved);
    [Fact]
    public void ApprovedDirectoryIdentityDigestBindsVolumeAndFileIndexNotAliasSpelling()
    {
        const string volume=@"\\?\Volume{11111111-1111-1111-1111-111111111111}\";
        string first=CatalogCandidatePromotionContract.LibraryDirectoryIdentity(volume+"library",11,22,33);
        Assert.Equal(first,CatalogCandidatePromotionContract.LibraryDirectoryIdentity(volume.ToUpperInvariant()+"different-spelling",11,22,33));
        Assert.NotEqual(first,CatalogCandidatePromotionContract.LibraryDirectoryIdentity(volume+"library",11,22,34));
        Assert.NotEqual(first,CatalogCandidatePromotionContract.LibraryDirectoryIdentity(volume+"library",12,22,33));
        Assert.NotEqual(first,CatalogCandidatePromotionContract.LibraryDirectoryIdentity(volume.Replace("11111111","22222222")+"library",11,22,33));
        Assert.Throws<InvalidDataException>(()=>CatalogCandidatePromotionContract.LibraryDirectoryIdentity(@"C:\library",11,22,33));
        Assert.Throws<InvalidDataException>(()=>CatalogCandidatePromotionContract.LibraryDirectoryIdentity(volume+"library",11,0,0));
    }
    [Fact]
    public void WindowsRecreatedDestinationRefusesBeforeIntentEvenWithSameLexicalRootAndContentPlan()
    {
        if(!OperatingSystem.IsWindows())return;
        using var f=new Fixture();
        string? identity=f.Plan.LibraryDirectoryIdentitySha256;
        Assert.NotNull(identity);
        // Keep the old directory object alive under a retained sibling to
        // prevent possible Windows file-index reuse after removal.
        Directory.Move(f.Plan.LibraryRoot,f.Plan.LibraryRoot+"-retained");
        Directory.CreateDirectory(f.Plan.LibraryRoot);
        using(var replaced=new PromotionDirectory(f.Plan.LibraryRoot))Assert.NotEqual(identity,replaced.LibraryDirectoryIdentitySha256);
        Assert.Throws<IOException>(()=>f.Run());f.Empty();
    }
    [Fact]
    public void WindowsRecreatedJournalRefusesBeforeIntentEvenAtSameLexicalRoot()
    {
        if(!OperatingSystem.IsWindows())return;
        using var f=new Fixture();string? identity=f.Plan.JournalDirectoryIdentitySha256;
        Directory.Move(f.Plan.JournalRoot,f.Plan.JournalRoot+"-retained");Directory.CreateDirectory(f.Plan.JournalRoot);
        using(var replaced=new PromotionDirectory(f.Plan.JournalRoot))Assert.NotEqual(identity,replaced.LibraryDirectoryIdentitySha256);
        Assert.Throws<IOException>(()=>f.Run());f.Empty();
    }
    [Fact]
    public void WindowsExactPublicationLeafSupportsNestedPinsAndStillDeniesNamespaceMutation()
    {
        if(!OperatingSystem.IsWindows())return;
        using var f=new Fixture();
        var source=File.ReadAllBytes(f.Source);var stage=File.ReadAllBytes(f.Stage);
        string finalName=WindowsCandidatePromotionCopy.Destination(f.Plan.PromotionId),partialName=finalName+".partial";
        using(var strict=new PromotionDirectory(f.Plan.LibraryRoot))
        {
            Assert.Throws<IOException>(()=>strict.Create(partialName,true));
            f.Empty();
        }
        Assert.Throws<IOException>(()=>PromotionDirectory.ForPublicationDestination(f.Plan.LibraryRoot,"not-a-reviewed-promotion"));
        using var publisherPin=PromotionDirectory.ForPublicationDestination(f.Plan.LibraryRoot,f.Plan.PromotionId);
        using var managerPin=PromotionDirectory.ForPublicationDestination(f.Plan.LibraryRoot,f.Plan.PromotionId);
        Assert.Throws<IOException>(()=>managerPin.Create("wrong.partial",true));
        Assert.Throws<IOException>(()=>managerPin.Create(partialName,false));f.Empty();
        Assert.True(Record.Exception(()=>Directory.Move(f.Plan.LibraryRoot,f.Plan.LibraryRoot+".renamed")) is IOException or UnauthorizedAccessException);
        Assert.True(Record.Exception(()=>Directory.Move(Path.Combine(f.Home,"ancestor"),Path.Combine(f.Home,"renamed"))) is IOException or UnauthorizedAccessException);
        var result=f.Run();
        Assert.Equal(stage,File.ReadAllBytes(f.Target));Assert.Equal(source,File.ReadAllBytes(f.Source));Assert.Equal(stage,File.ReadAllBytes(f.Stage));
        Assert.False(File.Exists(f.Partial));Assert.True(result.IndependentFinalReadback);
        managerPin.RequireDirectoryIdentity(f.Plan.LibraryDirectoryIdentitySha256!);publisherPin.RequireDirectoryIdentity(f.Plan.LibraryDirectoryIdentitySha256!);
        Assert.Throws<IOException>(()=>f.Run()); // no retry, no overwrite
        Assert.Equal(stage,File.ReadAllBytes(f.Target));Assert.False(File.Exists(f.Partial));
    }

    [Fact]
    public void WindowsPhysicalNamespacePinsAndRejectsAliases()
    {
        if(!OperatingSystem.IsWindows())return;
        using var f=new Fixture();
        using(var root=new PromotionDirectory(f.Plan.LibraryRoot))
        {
            var error=Record.Exception(()=>Directory.Move(Path.Combine(f.Home,"ancestor"),Path.Combine(f.Home,"renamed")));
            Assert.True(error is IOException or UnauthorizedAccessException);
            error=Record.Exception(()=>Directory.Move(f.Plan.LibraryRoot,f.Plan.LibraryRoot+".renamed"));
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        var original=f.Plan;
        f.Plan=original with{LibraryRoot=original.StagedRoot};
        Assert.Throws<IOException>(()=>f.Run());f.Plan=original;
        f.Empty();
        string alias=Path.Combine(f.Home,"alias");
        try{Directory.CreateSymbolicLink(alias,f.Plan.StagedRoot);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return;}
        f.Plan=original with{LibraryRoot=alias};
        Assert.Throws<IOException>(()=>f.Run());f.Plan=original;f.Empty();
        Directory.Delete(alias);
    }
}
