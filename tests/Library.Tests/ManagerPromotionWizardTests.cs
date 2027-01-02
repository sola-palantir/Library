using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Text;
using Library.Companion;
using Library.Execution;
using Library.Manager;
using Xunit;

namespace Library.Tests;

public sealed partial class NativeCandidateTerminalTests
{
    [Fact]
    public async Task PromotionWizardBindsExactReadOnlyHistoryAndSeparateDestinationToPublicPlan()
    {
        using var f=await PromotionFixture.Create();var history=f.Provision.History;
        var command=CatalogCandidatePromotionContract.ValidateHistory(history,D(history)).Payload.Challenge.Binding.Command;
        string source=@"C:\Invented-Promotion-Source",stage=@"D:\Invented-Historical-Stage",library=@"E:\Invented-Final-Library";
        string journal=@"F:\Invented-Evidence\journal",receipts=@"F:\Invented-Evidence\receipt";
        var invocation=new NativeReceiptLocalInvocation(new WindowsWorkerConfiguration(@"D:\Invented-State",
            [new("source",source,"source"),new("stage",stage,"staging")]),command,@"G:\Invented-Tools");
        var prior=new ManagedCandidateAppPlan(1,new string('a',40),new string('b',40),@"D:\Invented-Invocation\receipt-invocation.json",
            D(invocation),history.InvocationSha256,D(command),command,@"C:\Invented-Manager.exe",H('a'),@"C:\Invented-Companion.exe",H('b'),H('c'),
            ManagedCandidateAppPlanContract.FullTitleScope,f.At.AddHours(1),f.At.AddHours(-1),history.SelectionSha256);
        history=history with{ApprovedCandidatePlanSha256=D(prior)};
        var staging=new CatalogStagingReview(1,history.QueueInstanceId,command.JobId,D(command),history.SignedReceiptSha256,D(prior),history.SelectionSha256);
        byte[] raw=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(staging));string sha=Convert.ToHexStringLower(SHA256.HashData(raw));
        Assert.Equal(staging,InstalledPromotionWizard.ReadStagingReview(CatalogStagingReviewContract.FileName(sha),raw,out string actual));Assert.Equal(sha,actual);
        Assert.Throws<InvalidDataException>(()=>InstalledPromotionWizard.ReadStagingReview("renamed.json",raw,out _));
        Assert.Throws<InvalidDataException>(()=>InstalledPromotionWizard.ReadStagingReview(CatalogStagingReviewContract.FileName(H('f')),raw,out _));
        string historical=@"D:\Historical-Workspace\managed-candidate-plan.json",id=Id();
        var review=InstalledPromotionWizard.PrepareLocalReview(staging,history,prior,historical,invocation,library,journal,receipts,id,f.Provision.PublisherPublicKeySpki,f.At,H('c'),H('d'),H('e'));
        Assert.Equal(CatalogPromotionProvisionContract.LibraryRootId(library),review.Plan.LibraryRootId);
        Assert.Equal(CatalogPromotionProvisionContract.LibraryRootId(library.ToLowerInvariant()),review.Plan.LibraryRootId);
        Assert.NotEqual(CatalogPromotionProvisionContract.LibraryRootId(library+"-other"),review.Plan.LibraryRootId);
        Assert.Equal(CatalogCandidatePromotionContract.LibraryRootMapping(review.Plan.LibraryRootId,library),review.Plan.LibraryRootMappingSha256);
        Assert.Equal(H('c'),review.Plan.LibraryDirectoryIdentitySha256);
        Assert.Equal(review.Plan.LibraryDirectoryIdentitySha256,review.CopyPlan.LibraryDirectoryIdentitySha256);
        Assert.Equal(H('d'),review.CopyPlan.JournalDirectoryIdentitySha256);Assert.Equal(H('e'),review.ReceiptDirectoryIdentitySha256);
        Assert.Equal(review.Plan.LibraryDirectoryIdentitySha256,CatalogPromotionProvisionContract.Destination(review.Plan,review.PlanSha256,library).DirectoryIdentitySha256);
        Assert.Equal(history.SelectionSha256,review.Plan.SelectionSha256);Assert.Equal(history.SignedReceiptSha256,review.Plan.CandidateReceiptSha256);
        Assert.Equal(CatalogCandidatePromotionContract.Destination(id),review.Plan.Destination);
        Assert.Equal(f.At.AddHours(12),review.Plan.ExpiresUtc);Assert.True(review.Plan.PreserveOriginal);Assert.True(review.Plan.PreserveStaged);
        Assert.False(review.Plan.ArchiveEligible);Assert.False(review.Plan.Executable);
        string summary=InstalledPromotionWizard.ReviewSummary(review,D(review));
        foreach(string detail in new[]{review.HistorySha256,review.PlanSha256,D(review),review.Plan.PublisherKeySha256,review.Plan.LibraryRootMappingSha256,review.Plan.LibraryDirectoryIdentitySha256!,review.CopyPlan.JournalDirectoryIdentitySha256!,review.ReceiptDirectoryIdentitySha256!,library})Assert.Contains(detail,summary);
        Assert.Throws<InvalidDataException>(()=>InstalledPromotionWizard.PrepareLocalReview(staging with{SignedReceiptSha256=H('f')},history,prior,historical,invocation,library,journal,receipts,id,f.Provision.PublisherPublicKeySpki,f.At,H('c'),H('d'),H('e')));
        Assert.Throws<InvalidDataException>(()=>InstalledPromotionWizard.PrepareLocalReview(staging,history,prior,historical,invocation with{ToolsRoot=@"C:\Changed-Tools"},library,journal,receipts,id,f.Provision.PublisherPublicKeySpki,f.At,H('c'),H('d'),H('e')));
        Assert.Throws<InvalidDataException>(()=>InstalledPromotionWizard.PrepareLocalReview(staging,history,prior,historical,invocation,source,journal,receipts,id,f.Provision.PublisherPublicKeySpki,f.At,H('c'),H('d'),H('e')));
        Assert.Throws<InvalidDataException>(()=>InstalledPromotionWizard.PrepareLocalReview(staging,history,prior,historical,invocation,library,library,receipts,id,f.Provision.PublisherPublicKeySpki,f.At,H('c'),H('d'),H('e')));
    }
    [Fact]
    public void PromotionWizardRejectsPhysicalOverlapAndPrivateCaptureBoundsBeforeLaunch()
    {
        string root=@"\\?\Volume{11111111-1111-1111-1111-111111111111}\";
        string source=root+"source",staging=root+"stage",scratch=root+"scratch\\library-promotion-"+Id(),library=root+"library";
        InstalledPromotionWizard.CheckRoots(library,scratch,[source,staging,root+"tools",root+"installation"]);
        Assert.Throws<InvalidDataException>(()=>InstalledPromotionWizard.CheckRoots(source,scratch,[source,staging]));
        Assert.Throws<InvalidDataException>(()=>InstalledPromotionWizard.CheckRoots(library,source+@"\nested",[source,staging]));
        Assert.Throws<InvalidDataException>(()=>InstalledPromotionWizard.CheckRoots(library,library+@"\nested",[source,staging]));
        Assert.Throws<InvalidDataException>(()=>InstalledPromotionWizard.CheckRoots(staging.ToUpperInvariant()+@"\nested",scratch,[source,staging]));
        byte[] exact=Encoding.UTF8.GetBytes("invented history");using var stream=new MemoryStream(exact);
        Assert.Equal(exact,RecoveryContainedProcess.ReadHistoryBounded(stream));
        using var empty=new MemoryStream();Assert.Throws<IOException>(()=>RecoveryContainedProcess.ReadHistoryBounded(empty));
        using var oversized=new MemoryStream(new byte[CatalogCandidatePromotionContract.MaximumHistoryBytes+1]);
        Assert.Throws<IOException>(()=>RecoveryContainedProcess.ReadHistoryBounded(oversized));
        Assert.Throws<IOException>(()=>RecoveryContainedProcess.Start("Library.Api.exe","invented",["--version"],new Dictionary<string,string>(),"invented",()=>{},captureStagingHistory:true));
        Assert.Throws<IOException>(()=>RecoveryContainedProcess.Start("untrusted.exe","invented",["--export-catalog-promotion-history","r","s","p"],new Dictionary<string,string>(),"invented",()=>{},captureStagingHistory:true));
    }
    [Fact]
    public void WindowsPromotionWorkspaceCreatesOnlyFixedSiblingsAndRefusesAdoption()
    {
        if(!OperatingSystem.IsWindows())return;
        string parent=Path.Combine(Path.GetTempPath(),"library-promotion-skeleton-test-"+Id());Directory.CreateDirectory(parent);
        try
        {
            using var pinned=new RecoveryPinnedNamespace();var root=pinned.PinDirectory(parent);string id=Id();
            var created=pinned.CreatePromotionSkeleton(root,id);
            Assert.Equal(new[]{"journal","receipt","review","runtime"},pinned.Names(created).Order().ToArray());
            foreach(string leaf in pinned.Names(created))Assert.Empty(pinned.Names(pinned.PinDirectory(Path.Combine(created.Lexical,leaf))));
            Assert.Throws<IOException>(()=>pinned.CreatePromotionSkeleton(root,id));
            Assert.Throws<IOException>(()=>pinned.CreatePromotionSkeleton(root,"../invalid"));pinned.AssertAll(true);
        }
        finally{Directory.Delete(parent,true);}
    }
    [Fact]
    public void WindowsMutablePromotionDestinationPinAllowsDirectRenameAndRejectsTraversalOrSubstitution()
    {
        if(!OperatingSystem.IsWindows())return;
        string parent=Path.Combine(Path.GetTempPath(),"library-promotion-pin-test-"+Id());
        string destination=Path.Combine(parent,"destination"),source=Path.Combine(parent,"source"),nested=Path.Combine(destination,"nested");
        Directory.CreateDirectory(nested);Directory.CreateDirectory(source);
        try
        {
            using var pins=new RecoveryPinnedNamespace();
            var strictParent=pins.PinDirectory(parent);var strictSource=pins.PinDirectory(source);
            var leaf=pins.PinMutablePromotionDestination(destination);
            Assert.True(leaf.MutablePromotionDestination);Assert.False(leaf.MutableControllerLeaf);
            Assert.False(strictParent.MutableLeaf);Assert.False(strictSource.MutableLeaf);
            Assert.Equal(strictParent.Physical.TrimEnd('\\')+"\\destination",leaf.Physical);
            Assert.NotEqual(strictParent.Id,leaf.Id);
            // A held FILE_ADD_FILE writer must coexist only at the selected
            // destination, including repeated lexical physical revalidation.
            using(var writer=ControllerPinProbe(destination,2,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero))
            {
                Assert.False(writer.IsInvalid);pins.AssertAll();
            }
            foreach(var strict in new[]{strictParent,strictSource})
            {
                using var refused=ControllerPinProbe(strict.Lexical,2,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
                int error=refused.IsInvalid?Marshal.GetLastWin32Error():0;
                Assert.True(refused.IsInvalid);Assert.Equal(32,error);
            }
            // Actual existing Windows no-replace publication implementation
            // with held outer strict ancestors and mutable destination pin.
            byte[] bytes="invented exact promotion bytes"u8.ToArray();
            using(var scope=new Scope(destination))
            {
                using(var partial=WindowsPublication.Open(scope,"invented.partial"))
                {
                    partial.Write(bytes);partial.Flush(true);
                    WindowsPublication.Publish(scope,partial,"invented.mkv");pins.AssertAll();
                }
                Assert.Equal(bytes,File.ReadAllBytes(Path.Combine(destination,"invented.mkv")));
                Assert.False(File.Exists(Path.Combine(destination,"invented.partial")));
                using(var collision=WindowsPublication.Open(scope,"collision.partial"))
                {
                    collision.Write("different invented bytes"u8);collision.Flush(true);
                    var failure=Assert.Throws<Win32Exception>(()=>WindowsPublication.Publish(scope,collision,"invented.mkv"));
                    Assert.Equal(183,failure.NativeErrorCode);
                }
            }
            Assert.Equal(bytes,File.ReadAllBytes(Path.Combine(destination,"invented.mkv")));
            Assert.True(File.Exists(Path.Combine(destination,"collision.partial")));
            foreach(var path in new[]{destination,parent})
            {
                string moved=path+"-substitution";
                var failure=Record.Exception(()=>Directory.Move(path,moved));
                Assert.True(failure is IOException or UnauthorizedAccessException);
                Assert.True(Directory.Exists(path));Assert.False(Directory.Exists(moved));
            }
            Assert.Throws<IOException>(()=>pins.PinDirectory(destination));
            Assert.Throws<IOException>(()=>pins.PinDirectory(nested));
            Assert.Throws<IOException>(()=>pins.PinMutablePromotionDestination(destination));
            Assert.Throws<IOException>(()=>pins.PinMutablePromotionDestination(nested));
            Assert.Throws<IOException>(()=>pins.PinMutablePromotionDestination(source));
            using(var strictFirst=new RecoveryPinnedNamespace())
            {
                _=strictFirst.PinDirectory(source);
                Assert.Throws<IOException>(()=>strictFirst.PinMutablePromotionDestination(source));
            }
            Assert.Throws<IOException>(()=>pins.PinMutableControllerLeaf(leaf,"controller-state"));
            string alias=Path.Combine(parent,"DESTINATION");
            var aliasFailure=Record.Exception(()=>pins.PinDirectory(alias));
            Assert.True(aliasFailure is IOException or InvalidDataException);
            string sha=Convert.ToHexStringLower(SHA256.HashData(bytes));
            Assert.Throws<IOException>(()=>pins.PinFile(Path.Combine(destination,"invented.mkv"),sha));
            Assert.Throws<IOException>(()=>pins.Names(leaf));
            Assert.Throws<IOException>(()=>pins.CreateFreshDirectory(leaf,"library-recovery-runtime-"+Id()));
            Assert.Throws<IOException>(()=>pins.CreateCandidateSkeleton(leaf,Id()));
            Assert.Throws<IOException>(()=>pins.CreatePromotionSkeleton(leaf,Id()));
            Assert.Throws<IOException>(()=>pins.CreateReviewCredentialRoot(leaf,Id()));
            Assert.Throws<IOException>(()=>pins.CreateReviewWorkerLease(leaf));
            Assert.Throws<IOException>(()=>pins.CreateOrdinaryCatalogAuthority(leaf,Id(),bytes,sha));
            Assert.Empty(Directory.GetFileSystemEntries(nested));
            Assert.Empty(Directory.GetFileSystemEntries(source));
            pins.AssertAll(true);
        }
        finally{Directory.Delete(parent,true);}
    }

}
