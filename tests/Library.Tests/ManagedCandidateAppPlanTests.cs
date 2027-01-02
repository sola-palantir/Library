using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
            var sourceReview=new AvcReviewedPpsSourceReview(review,ReviewedPpsCandidateContract.SourceAlgorithm);
            var commit=new string('b',40);var tree=new string('c',40);
            var pps=new {variantCount=2};
            var proof=new {algorithm=ReviewedPpsCandidateContract.SourceAlgorithm,reviewSha256=D(sourceReview),
                core=new {source=review.Source,frames=new{count=48},videoPackets=new{count=48},
                    selectedStreams=new[]{new{codec="h264"},new{codec="pcm_s16le"},new{codec="subrip"}}},
                containerPps=pps,annexBPps=pps,executable=false,archiveEligible=false};
            var evidence=Path.Combine(Fixture,"evidence.json");
            File.WriteAllText(evidence,ExecutionContract.Serialize(new{passed=true,sourceCommit=commit,tree,syntheticOnly=true,
                candidateExecution=false,archiveEligible=false,proof}));
            var command=new ReviewedPpsCandidateCommand(sourceReview,
                D(proof),Guid.NewGuid().ToString("N"),"stage",ReviewedPpsCandidateContract.Cpu,true);
            string invocation=Path.Combine(Fixture,"receipt-invocation.json");
            var config=new {stateRoot=Path.Combine(Fixture,"receipt-worker-state"),roots=new[]{
                new{id="source",path=Path.Combine(Fixture,"source"),role="source"},
                new{id="stage",path=Path.Combine(Fixture,"receipt-worker-stage"),role="staging"}}};
            File.WriteAllText(invocation,ExecutionContract.Serialize(new{configuration=config,command,toolsRoot=Tools}));
            var commandSha=D(command);var invocationBytesSha=Hash(invocation);
            var invocationSha=D(new{algorithm="reviewed-pps-local-full-title-invocation-v1",sourceCommit=commit,tree,
                invocationPath=invocation,invocationBytesSha256=invocationBytesSha,commandSha256=commandSha});
            Plan=new(1,commit,tree,invocation,invocationBytesSha,invocationSha,commandSha,command,
                manager,Hash(manager),companion,Hash(companion),Hash(evidence));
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
            Path.Combine(s.Fixture,"source","invented.mkv"),Path.Combine(s.Fixture,"evidence.json")})
        {
            var old=File.ReadAllBytes(file);File.AppendAllText(file,"changed");
            Assert.Throws<InvalidDataException>(()=>ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,approved));
            File.WriteAllBytes(file,old);
        }
        Assert.Equal(s.Plan.CommandSha256,ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,approved).CommandSha256);
    }
    [Theory]
    [InlineData("\"count\":48","\"count\":24")]
    [InlineData("\"variantCount\":2","\"variantCount\":1")]
    [InlineData("pcm_s16le","aac")]
    [InlineData("\"syntheticOnly\":true","\"syntheticOnly\":false")]
    public void FreshEvidenceAndCommandDigestsCannotApproveDifferentFixture(string before,string after)
    {
        using var s=new Scratch();
        var path=Path.Combine(s.Fixture,"evidence.json");
        var altered=File.ReadAllText(path).Replace(before,after,StringComparison.Ordinal);
        File.WriteAllText(path,altered);
        using var document=System.Text.Json.JsonDocument.Parse(altered);
        var command=s.Plan.Command with{SourceProofSha256=D(document.RootElement.GetProperty("proof"))};
        var commandHash=D(command);
        using var inv=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(s.Plan.InvocationPath));
        var original=inv.RootElement;
        File.WriteAllText(s.Plan.InvocationPath,ExecutionContract.Serialize(new{configuration=original.GetProperty("configuration"),
            command,toolsRoot=s.Tools}));
        var bytesHash=Hash(s.Plan.InvocationPath);
        var invocationSha=D(new{algorithm="reviewed-pps-local-full-title-invocation-v1",sourceCommit=s.Plan.InstallationCommit,
            tree=s.Plan.InstallationTree,invocationPath=s.Plan.InvocationPath,invocationBytesSha256=bytesHash,commandSha256=commandHash});
        var plan=s.Plan with {Command=command,CommandSha256=commandHash,InvocationBytesSha256=bytesHash,
            InvocationSha256=invocationSha,GeneratedEvidenceSha256=Hash(path)};
        Assert.Throws<InvalidDataException>(()=>ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,s.Write(plan)));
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
    // Invented structural proof and local fixture only. No native parser,
    // actual media, launch, encoding, approval issuance or archive operation.
    static readonly DateTimeOffset FullNow=new(2026,12,31,18,0,0,TimeSpan.Zero);
    static string H(char c)=>new(c,64);
    internal sealed class FullTitleScratch:IDisposable
    {
        public string Home {get;}=Path.Combine(Path.GetTempPath(),"full-title-plan-test-"+Guid.NewGuid().ToString("N"));
        public string Parent {get;}
        public string Invocation {get;}
        public string SourceRoot {get;}
        public string Source {get;}
        public string Tools {get;}
        public string Stage=>Path.Combine(Invocation,"receipt-worker-stage");
        public string WorkerState=>Path.Combine(Invocation,"receipt-worker-state");
        public string Proof=>Path.Combine(Invocation,ManagedCandidateAppPlanContract.FullTitleProofName);
        public string Pathname=>Path.Combine(Parent,ManagedCandidateAppPlanContract.PlanName);
        public ManagedCandidateAppPlan Plan {get;}
        public FullTitleScratch(long sourceBytes=100000,bool catalogLeaf=false)
        {
            Directory.CreateDirectory(Home);
            Parent=Directory.CreateDirectory(Path.Combine(Home,ManagedCandidateAppPlanContract.FullTitleParentPrefix+Guid.NewGuid().ToString("N"))).FullName;
            Invocation=Directory.CreateDirectory(Path.Combine(Parent,"invocation")).FullName;
            SourceRoot=Directory.CreateDirectory(Path.Combine(Home,"external-source")).FullName;
            Source=Path.Combine(catalogLeaf?SourceRoot:Directory.CreateDirectory(Path.Combine(SourceRoot,"nested")).FullName,"approved.mkv");
            Tools=Directory.CreateDirectory(Path.Combine(Home,"tools")).FullName;
            Directory.CreateDirectory(Stage);Directory.CreateDirectory(WorkerState);
            var package=Directory.CreateDirectory(Path.Combine(Home,"package")).FullName;
            var manager=Path.Combine(Directory.CreateDirectory(Path.Combine(package,"manager")).FullName,"Library.Manager.exe");
            var companion=Path.Combine(Directory.CreateDirectory(Path.Combine(package,"companion")).FullName,"Library.Companion.exe");
            File.WriteAllText(manager,"invented non-executable manager bytes");File.WriteAllText(companion,"invented non-executable companion bytes");
            using(var source=new FileStream(Source,FileMode.CreateNew,FileAccess.Write,FileShare.None))source.SetLength(sourceBytes);
            // Large sparse test deliberately has an invented digest: the shared
            // gate cannot hash/claim its bytes; the native proof must do that.
            string sourceHash=sourceBytes>512L<<20?H('1'):Hash(Source);
            var review=new AvcUnspecifiedSourceReview(
                new WorkerSource("source",catalogLeaf?"approved.mkv":"nested/approved.mkv",
                    new(sourceBytes,File.GetLastWriteTimeUtc(Source).Ticks,"1:2:3"),sourceHash),
                17,21,["jpn"],[new(1,"jpn","main"),new(2,"eng","subtitle")],true);
            var sourceReview=new AvcReviewedPpsSourceReview(review,ReviewedPpsCandidateContract.SourceAlgorithm);
            var pps=new {baselinePpsSha256=H('a'),variantCount=2,variantSetSha256=H('b'),transitions=1L,
                transitionSha256=H('c'),vclNals=2400L,activePpsSequenceSha256=H('d')};
            var proof=new {
                algorithm=ReviewedPpsCandidateContract.SourceAlgorithm,reviewSha256=D(sourceReview),
                core=new {algorithm=ReviewedPpsCandidateContract.SourceAlgorithm,reviewSha256=D(review),source=review.Source,
                    ffmpegSha256=NativeCandidateSupervision.FfmpegSha256,ffprobeSha256=NativeCandidateSupervision.FfprobeSha256,
                    probeSha256=H('a'),streamsSha256=H('b'),videoStreamIndex=0,
                    selectedStreams=new[]{new SelectedStream(0,"video","h264","",[]),new(1,"audio","dts","jpn",[]),new(2,"subtitle","subrip","eng",[])},
                    streamCount=3,sampleAspectRatio="1:1",
                    container=new {trackNumber=1L,trackUid=1UL,codecId="V_MPEG4/ISO/AVC",codecPrivateSha256=H('a'),
                        spsSha256=H('e'),ppsSha256=H('a'),naluLengthBytes=4,width=1920,height=1080,
                        rangeEvidence="absent",colourTripletEvidence="matrix=absent;transfer=absent;primaries=absent",
                        metadataSha256=H('b'),segmentDataOffset=100L,segmentEndOffset=sourceBytes,tracksDataOffset=200L,
                        tracksEndOffset=400L,trackCount=3,videoBlockCount=2400L,videoPayloadBytes=70000L,
                        videoPayloadSha256=H('c'),nonConfigNals=2450L,nonConfigNalSha256=H('d')},
                    bitstream=new {annexBSha256=H('f'),bytes=80000L,nals=2453L,sps=1L,pps=2L,pictures=2400L,sei=1L,
                        parameterSetSha256=H('b'),rangeEvidence="inferred-limited",colourTripletEvidence="omitted-unspecified",width=1920,height=1080,
                        spsSha256=H('e'),ppsSha256=H('a'),nonConfigNals=2450L,nonConfigNalSha256=H('d')},
                    videoPackets=new {count=2400L,bytes=70000L,sha256=H('e'),payloadSha256=H('c')},
                    frames=new {count=2400L,rawSha256=H('f'),semanticSha256=H('b')},
                    copiedPackets=new[]{new {index=1,count=1200L,sha256=H('a')},new{index=2,count=5L,sha256=H('b')}}},
                containerPps=pps,annexBPps=pps,executable=false,archiveEligible=false};
            File.WriteAllText(Proof,ExecutionContract.Serialize(proof));
            var command=new ReviewedPpsCandidateCommand(sourceReview,Hash(Proof),Guid.NewGuid().ToString("N"),"stage",ReviewedPpsCandidateContract.Cpu,true);
            string commit=new string('b',40),tree=new string('c',40),invocationPath=Path.Combine(Invocation,"receipt-invocation.json");
            var seed=new ManagedCandidateAppPlan(1,commit,tree,invocationPath,H('1'),H('2'),D(command),command,manager,Hash(manager),companion,Hash(companion),
                Hash(Proof),ManagedCandidateAppPlanContract.FullTitleScope,FullNow.AddHours(10),FullNow.AddHours(-1));
            Plan=Rebind(seed,command);
        }
        public ManagedCandidateAppPlan Rebind(ManagedCandidateAppPlan plan,ReviewedPpsCandidateCommand command,
            string? sourceRoot=null,string? stage=null,string? state=null,string? tools=null)
        {
            var config=new {stateRoot=state??WorkerState,roots=new[]{
                new{id="source",path=sourceRoot??SourceRoot,role="source"},new{id="stage",path=stage??Stage,role="staging"}}};
            File.WriteAllText(plan.InvocationPath,ExecutionContract.Serialize(new{configuration=config,command,toolsRoot=tools??Tools}));
            var sha=Hash(plan.InvocationPath);var commandSha=D(command);
            var invocationSha=D(new{algorithm="reviewed-pps-local-full-title-invocation-v1",sourceCommit=plan.InstallationCommit,
                tree=plan.InstallationTree,invocationPath=plan.InvocationPath,invocationBytesSha256=sha,commandSha256=commandSha});
            return plan with{Command=command,CommandSha256=commandSha,InvocationBytesSha256=sha,InvocationSha256=invocationSha};
        }
        public string Write(ManagedCandidateAppPlan plan)
        {File.WriteAllText(Pathname,ExecutionContract.Serialize(plan));return Hash(Pathname);}
        public void Dispose()=>Directory.Delete(Home,true);
    }
    static void Refuses(Action action)
    {
        var error=Record.Exception(action);
        Assert.True(error is IOException or InvalidDataException or ArgumentException or JsonException,
            "Expected fail-closed full-title gate, got "+error);
    }
    static ManagedCandidateAppPlan Read(FullTitleScratch scratch,ManagedCandidateAppPlan plan,DateTimeOffset? now=null)=>
        ManagedCandidateAppPlanContract.ReadApproved(scratch.Pathname,scratch.Write(plan),now??FullNow);

    [Fact]
    public void FullTitlePlanBindsExactCanonicalNativeProofAndImmutableUtcBudget()
    {
        using var s=new FullTitleScratch();
        Assert.False(File.Exists(s.Pathname));
        ManagedCandidateAppPlanContract.ValidateApprovedPlan(s.Pathname,s.Plan,FullNow);
        Assert.False(File.Exists(s.Pathname)); // pre-write validation isn't issuance
        var approved=s.Write(s.Plan);
        Assert.Equal(D(s.Plan),approved);
        var plan=ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,approved,FullNow);
        Assert.True(ManagedCandidateAppPlanContract.IsFullTitle(plan));
        Assert.Equal(ExecutionContract.Serialize(s.Plan),ExecutionContract.Serialize(plan));
        Assert.Equal(TimeSpan.FromHours(10),ManagedCandidateAppPlanContract.Remaining(plan,FullNow));
        Assert.Equal(TimeSpan.FromHours(3),ManagedCandidateAppPlanContract.Remaining(plan,FullNow.AddHours(7)));
        using var generated=new Scratch();
        Assert.DoesNotContain("\"scope\"",ExecutionContract.Serialize(generated.Plan));
        Assert.DoesNotContain("approvedUntilUtc",ExecutionContract.Serialize(generated.Plan));
        Assert.DoesNotContain("approvedFromUtc",ExecutionContract.Serialize(generated.Plan));
        Assert.Equal(TimeSpan.FromMinutes(25),ManagedCandidateAppPlanContract.Remaining(generated.Plan,FullNow));
    }

    [Fact]
    public void CatalogSelectionRequiresExactAdditionalPlanDigestWithoutChangingHistoricalShape()
    {
        using var s=new FullTitleScratch();
        Assert.DoesNotContain("catalogSelectionSha256",ExecutionContract.Serialize(s.Plan));
        Assert.Throws<InvalidDataException>(()=>ManagedCandidateAppPlanContract.ValidateApprovedPlan(s.Pathname,s.Plan with{CatalogSelectionSha256=H('e')},FullNow));
        File.WriteAllText(Path.Combine(s.Invocation,ManagedCandidateAppPlanContract.CatalogSelectionName),"invented unapproved catalog binding");
        Assert.Throws<InvalidDataException>(()=>ManagedCandidateAppPlanContract.ValidateApprovedPlan(s.Pathname,s.Plan,FullNow));
    }
    [Fact]
    public void CanonicalCatalogSelectionBindsExactReviewedCommandAndNativeRootWithoutProofAuthority()
    {
        using var s=new FullTitleScratch();const string root=@"C:\Invented\CatalogSource";
        string rootId="review-"+DerivedMedia.Digest(root.ToUpperInvariant())[..24];
        var review=s.Plan.Command.SourceReview.Review;
        var source=review.Source with{RelativePath="approved.mkv"};
        var command=s.Plan.Command with{SourceReview=s.Plan.Command.SourceReview with{Review=review with{Source=source}}};
        var selection=new CatalogCandidateSelection(1,review.SourceCopyId,review.SourceAssetId,11,12,3,rootId,"approved.mkv","source","observed",
            CatalogCandidateObservation.From(source.Observation),null,null,Guid.NewGuid().ToString("N"),CatalogCandidateSelectionContract.RootMappingIdentity(rootId,"source",root),
            command.Profile,review.OriginalLanguages,review.Tracks,true,CatalogCandidateSelectionContract.ProofRequired,[]);
        byte[] bytes=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(selection));string sha=Convert.ToHexStringLower(SHA256.HashData(bytes));
        Assert.Equal(sha,CatalogCandidateSelectionContract.Digest(ManagedCandidateAppPlanContract.ValidateCatalogSelection(bytes,sha,command,root)));
        Assert.Throws<InvalidDataException>(()=>ManagedCandidateAppPlanContract.ValidateCatalogSelection(bytes,H('e'),command,root));
        Assert.Throws<InvalidDataException>(()=>ManagedCandidateAppPlanContract.ValidateCatalogSelection(bytes,sha,command,@"C:\Invented\OtherSource"));
        Assert.Throws<InvalidDataException>(()=>ManagedCandidateAppPlanContract.ValidateCatalogSelection(bytes,sha,command with{Profile=ReviewedPpsCandidateContract.Gpu==command.Profile?ReviewedPpsCandidateContract.Cpu:ReviewedPpsCandidateContract.Gpu},root));
        var bound=s.Plan with{CatalogSelectionSha256=sha};Assert.Contains(sha,ExecutionContract.Serialize(bound));Assert.NotEqual(D(s.Plan),D(bound));
    }

    [Fact]
    public void WrongScopeOrAbsoluteApprovalWindowCannotBeRenewedByReadingPlan()
    {
        using var s=new FullTitleScratch();
        foreach(var plan in new[]{
            s.Plan with{Scope=null},s.Plan with{Scope="arbitrary"},s.Plan with{ApprovedUntilUtc=null},
            s.Plan with{ApprovedFromUtc=null},s.Plan with{ApprovedUntilUtc=FullNow},
            s.Plan with{ApprovedFromUtc=FullNow.AddTicks(1)},s.Plan with{ApprovedUntilUtc=FullNow.AddHours(24)},
            s.Plan with{ApprovedFromUtc=FullNow.AddHours(-1).ToOffset(TimeSpan.FromHours(-6))},
            s.Plan with{ApprovedUntilUtc=FullNow.AddHours(10).ToOffset(TimeSpan.FromHours(-6))}
        })Refuses(()=>Read(s,plan));
        var approved=s.Write(s.Plan);
        Refuses(()=>ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,approved,s.Plan.ApprovedUntilUtc!.Value));
        Refuses(()=>ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,approved,FullNow.ToOffset(TimeSpan.FromHours(-6))));
        using var generated=new Scratch();
        Refuses(()=>ManagedCandidateAppPlanContract.ReadApproved(generated.Pathname,generated.Write(
            generated.Plan with{ApprovedFromUtc=FullNow,ApprovedUntilUtc=FullNow.AddHours(1)}),FullNow));
    }

    [Fact]
    public void FreshInvocationDigestsCannotApproveUnsafeSourceOrOverlappingRoots()
    {
        using var s=new FullTitleScratch();
        var command=s.Plan.Command;var review=command.SourceReview.Review;
        foreach(var relative in new[]{"../approved.mkv","nested\\approved.mkv","/approved.mkv","nested/CON.mkv","nested/../approved.mkv","nested/file. "})
        {
            var changed=command with{SourceReview=command.SourceReview with{Review=review with{Source=review.Source with{RelativePath=relative}}}};
            Refuses(()=>Read(s,s.Rebind(s.Plan,changed)));
        }
        foreach(var changed in new[]{
            command with{TargetRootId="other"},command with{Profile="unqualified"},
            command with{DtsDurationPolicy=ReviewedPpsCandidateContract.DtsDurationPolicy},
            command with{SourceReview=command.SourceReview with{EditorialClockPolicy=ReviewedPpsCandidateContract.OptionalEditorialClockPolicy}},
            command with{SourceReview=command.SourceReview with{Review=review with{Source=review.Source with{RootId="other"}}}}
        })Refuses(()=>Read(s,s.Rebind(s.Plan,changed)));
        foreach(var root in new[]{s.Parent,s.Stage,s.Tools,Path.GetDirectoryName(Path.GetDirectoryName(s.Plan.ManagerExecutable)!)!})
            Refuses(()=>Read(s,s.Rebind(s.Plan,command,sourceRoot:root)));
        Refuses(()=>Read(s,s.Rebind(s.Plan,command,stage:s.SourceRoot)));
        Refuses(()=>Read(s,s.Rebind(s.Plan,command,state:s.Tools)));
        Refuses(()=>Read(s,s.Rebind(s.Plan,command,tools:s.SourceRoot)));
        Refuses(()=>Read(s,s.Rebind(s.Plan,command,tools:Path.GetDirectoryName(Path.GetDirectoryName(s.Plan.ManagerExecutable)!)!)));
    }

    [Fact]
    public void SourceMetadataGateRefusesChangedSizeOrUtcWriteObservationButDoesNotClaimContentProof()
    {
        using var s=new FullTitleScratch();
        var original=File.ReadAllBytes(s.Source);
        var timestamp=File.GetLastWriteTimeUtc(s.Source);
        var approved=s.Write(s.Plan);
        File.AppendAllText(s.Source,"changed size");
        Refuses(()=>ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,approved,FullNow));
        File.WriteAllBytes(s.Source,original);
        File.SetLastWriteTimeUtc(s.Source,timestamp.AddMinutes(1));
        Refuses(()=>ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,approved,FullNow));
        // Same-size, same-timestamp invented content change demonstrates that
        // this shared gate is not pretending to independently hash media.
        original[0]^=1;File.WriteAllBytes(s.Source,original);
        File.SetLastWriteTimeUtc(s.Source,timestamp);
        Assert.NotEqual(s.Plan.Command.SourceReview.Review.Source.Sha256,Hash(s.Source));
        Assert.Equal(s.Plan.CommandSha256,ManagedCandidateAppPlanContract.ReadApproved(s.Pathname,approved,FullNow).CommandSha256);
    }

    [Fact]
    public void LargeSparseTitleIsNotReadOrHashedBySharedPlanGate()
    {
        if(OperatingSystem.IsWindows())return; // avoid materializing a large file on Windows CI
        using var s=new FullTitleScratch((513L<<20)+1);
        Assert.Equal((513L<<20)+1,new FileInfo(s.Source).Length);
        Assert.Equal(s.Plan.CommandSha256,Read(s,s.Plan).CommandSha256);
    }

    [Fact]
    public void RehashedProofCannotApproveWrongReviewColourEditorialOrTimelineEvidence()
    {
        using var s=new FullTitleScratch();
        var original=File.ReadAllText(s.Proof);
        Action<JsonNode>[] edits=[
            p=>p["algorithm"]="unqualified",
            p=>p["reviewSha256"]=H('f'),
            p=>p["core"]!["reviewSha256"]=H('f'),
            p=>p["core"]!["source"]!["observation"]!["identity"]="changed",
            p=>p["core"]!["ffmpegSha256"]=H('f'),
            p=>p["core"]!["container"]!["colourTripletEvidence"]="matrix=bt2020;transfer=code2;primaries=code2",
            p=>p["core"]!["bitstream"]!["rangeEvidence"]="full",
            p=>p["core"]!["frames"]!["count"]=2399,
            p=>p["core"]!["frames"]!["editorialClockFrames"]=2400,
            p=>p["containerEditorialClock"]=new JsonObject(),
            p=>p["containerPps"]!["variantCount"]=3,
            p=>p["core"]!["copiedPackets"]![0]!["index"]=9,
            p=>p["executable"]=true,
            p=>p["archiveEligible"]=true
        ];
        foreach(var edit in edits)
        {
            var node=JsonNode.Parse(original)!;edit(node);
            File.WriteAllText(s.Proof,ExecutionContract.Serialize(node));
            var changed=s.Plan.Command with{SourceProofSha256=Hash(s.Proof)};
            var altered=s.Rebind(s.Plan with{GeneratedEvidenceSha256=Hash(s.Proof)},changed);
            Refuses(()=>Read(s,altered));
        }
        File.WriteAllText(s.Proof,original);
        var restored=s.Rebind(s.Plan,s.Plan.Command);
        Assert.Equal(restored.CommandSha256,Read(s,restored).CommandSha256);
    }

    [Fact]
    public void SourceFileAndRootSymlinkAliasesAreRefusedBeforeNativeLaunch()
    {
        if(OperatingSystem.IsWindows())return; // Windows alias/reparse checks use physical NTFS handle gate
        using var s=new FullTitleScratch();
        string actual=s.Source+".retained";
        File.Move(s.Source,actual);
        File.CreateSymbolicLink(s.Source,actual);
        Refuses(()=>Read(s,s.Plan));
        File.Delete(s.Source);File.Move(actual,s.Source);
        string alias=Path.Combine(s.Home,"source-alias");
        Directory.CreateSymbolicLink(alias,s.SourceRoot);
        Refuses(()=>Read(s,s.Rebind(s.Plan,s.Plan.Command,sourceRoot:alias)));
    }

    [Fact]
    public void FreshDigestsNeverApproveNoncanonicalProofFile()
    {
        using var s=new FullTitleScratch();
        File.AppendAllText(s.Proof," ");
        var command=s.Plan.Command with{SourceProofSha256=Hash(s.Proof)};
        var plan=s.Rebind(s.Plan with{GeneratedEvidenceSha256=Hash(s.Proof)},command);
        Refuses(()=>Read(s,plan));
    }

}
