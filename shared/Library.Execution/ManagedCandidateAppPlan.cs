using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Execution;

// Explicit, locally reviewed qualification launch plan; no network or
// browser-created plan. The manager, app and Companion separately verify it.
public sealed record ManagedCandidateAppPlan(int Version,string InstallationCommit,string InstallationTree,
    string InvocationPath,string InvocationBytesSha256,string InvocationSha256,string CommandSha256,
    ReviewedPpsCandidateCommand Command,string ManagerExecutable,string ManagerSha256,
    string CompanionExecutable,string CompanionSha256,string GeneratedEvidenceSha256,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Scope=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ApprovedUntilUtc=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ApprovedFromUtc=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? CatalogSelectionSha256=null);

public static class ManagedCandidateAppPlanContract
{
    public const string ParentPrefix="library-candidate-managed-qualification-";
    public const string FixturePrefix="avc-reviewed-pps-synthetic-";
    public const string PlanName="managed-candidate-plan.json";
    public const string FullTitleScope="admin-reviewed-strict-full-title-v1";
    public const string FullTitleParentPrefix="library-candidate-full-title-";
    public const string FullTitleProofName="source-proof.json";
    public const string CatalogSelectionName="catalog-selection.json";
    const string InvocationAlgorithm="reviewed-pps-local-full-title-invocation-v1";
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,MaxDepth=64
    };
    static void Require([DoesNotReturnIf(false)] bool ok,string detail)
    {if(!ok)throw new InvalidDataException("Managed candidate plan: "+detail);}
    public static string Digest<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    static bool Hex(string? value,int length)=>value?.Length==length&&
        value.All(c=>"0123456789abcdef".Contains(c))&&value.Any(c=>c!='0');
    static bool Named(string name,string prefix)=>name.StartsWith(prefix,StringComparison.Ordinal)&&
        Guid.TryParseExact(name[prefix.Length..],"N",out var id)&&id!=Guid.Empty&&name[prefix.Length..]==id.ToString("N");
    public static string Absolute(string path)
    {
        Require(!string.IsNullOrWhiteSpace(path)&&Path.IsPathFullyQualified(path),"canonical local absolute path required");
        string full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        Require(full==path&&full!=Path.GetPathRoot(full),"canonical non-root path required");
        if(OperatingSystem.IsWindows())
            Require(full.Length>=4&&char.IsAsciiLetter(full[0])&&full[1]==':'&&full[2]=='\\'&&
                !full[3..].Contains(':')&&!full.Contains('/'),"local Windows drive path required");
        return full;
    }
    public static bool SameOrUnder(string path,string root)=>path.Equals(root,StringComparison.OrdinalIgnoreCase)||
        path.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    static void CheckParents(string path)
    {
        for(var dir=new DirectoryInfo(path);dir is not null;dir=dir.Parent)
            Require(dir.Exists&&(dir.Attributes&FileAttributes.ReparsePoint)==0,"missing or reparse parent");
    }
    public static FileStream OpenVerifiedFile(string path,string sha)
    {
        path=Absolute(path);Require(Hex(sha,64),"exact nonzero SHA required");
        CheckParents(Path.GetDirectoryName(path)!);
        var info=new FileInfo(path);
        Require(info.Exists&&(info.Attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))==0,"bounded regular file required");
        var read=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            Require(read.Length>0&&read.Length<=512L<<20,"approved file exceeds qualification byte budget");
            Require(Convert.ToHexStringLower(SHA256.HashData(read))==sha,"approved file bytes differ");
            read.Position=0;return read;
        }
        catch{read.Dispose();throw;}
    }
    static byte[] ReadBounded(FileStream read,int maximum)
    {
        Require(read.Length is >0&&read.Length<=maximum,"bounded JSON required");
        var bytes=new byte[checked((int)read.Length)];read.ReadExactly(bytes);
        Require(read.ReadByte()==-1,"JSON length changed");read.Position=0;return bytes;
    }
    public static bool IsFullTitle(ManagedCandidateAppPlan plan)=>plan.Scope==FullTitleScope;

    // The historical generated fixture has its original fixed budget and
    // omitted scope/time fields. Real-title approval is an immutable UTC
    // issue/expiry interval; a restart never creates a new allowance.
    public static TimeSpan Remaining(ManagedCandidateAppPlan plan,DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if(plan.Scope is null)
        {
            Require(plan.ApprovedFromUtc is null&&plan.ApprovedUntilUtc is null,
                "generated plan must not contain full-title approval dates");
            return TimeSpan.FromMinutes(25);
        }
        Require(IsFullTitle(plan)&&plan.ApprovedFromUtc is {} issued&&plan.ApprovedUntilUtc is {} expires&&
            issued.Offset==TimeSpan.Zero&&expires.Offset==TimeSpan.Zero&&now.Offset==TimeSpan.Zero&&
            issued<=now&&now<expires&&expires-issued<=TimeSpan.FromHours(24),
            "explicit active exact full-title UTC approval within 24 hours required");
        return plan.ApprovedUntilUtc!.Value-now;
    }

    public static ManagedCandidateAppPlan ReadApproved(string planPath,string approvedSha,DateTimeOffset? now=null)
    {
        planPath=Absolute(planPath);
        var parent=Path.GetDirectoryName(planPath)!;
        Require(Path.GetFileName(planPath)==PlanName&&
            (Named(Path.GetFileName(parent),ParentPrefix)||Named(Path.GetFileName(parent),FullTitleParentPrefix)),
            "explicit named candidate qualification root required");
        using var planFile=OpenVerifiedFile(planPath,approvedSha);
        var bytes=ReadBounded(planFile,131072);
        var plan=JsonSerializer.Deserialize<ManagedCandidateAppPlan>(bytes,Strict)??throw new InvalidDataException("Missing approved plan.");
        Require(bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(plan))),
            "exact canonical reviewed plan JSON required");
        ValidateApprovedPlan(planPath,plan,now);
        return plan;
    }

    // Preparation may validate the exact typed plan before exclusively writing
    // its new file. This method does not approve, create or modify anything;
    // the launch path must independently ReadApproved at the exact SHA.
    public static void ValidateApprovedPlan(string planPath,ManagedCandidateAppPlan plan,DateTimeOffset? now=null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        planPath=Absolute(planPath);
        var parent=Path.GetDirectoryName(planPath)!;
        CheckParents(parent);
        bool fullTitle=IsFullTitle(plan);
        _=Remaining(plan,now??DateTimeOffset.UtcNow);
        Require(Path.GetFileName(planPath)==PlanName&&Named(Path.GetFileName(parent),fullTitle?FullTitleParentPrefix:ParentPrefix),
            "plan scope and named qualification root must match");
        Require(plan.Version==1&&Hex(plan.InstallationCommit,40)&&Hex(plan.InstallationTree,40)&&
            Hex(plan.InvocationBytesSha256,64)&&Hex(plan.InvocationSha256,64)&&Hex(plan.CommandSha256,64)&&
            Hex(plan.ManagerSha256,64)&&Hex(plan.CompanionSha256,64)&&Hex(plan.GeneratedEvidenceSha256,64), "invalid plan version/provenance/digests");
        ReviewedPpsCandidateContract.Validate(plan.Command);
        var command=plan.Command;var review=command.SourceReview.Review;
        if(fullTitle)
            Require(Digest(command)==plan.CommandSha256&&review.Source.RootId=="source"&&
                SafeRelative(review.Source.RelativePath)&&Hex(review.Source.Sha256,64)&&
                review.Source.Observation.Bytes is >0 and <=ReviewedPpsCandidateContract.MaximumSourceBytes&&
                review.Source.Observation.Ticks is >0 && review.Source.Observation.Ticks<=DateTime.MaxValue.Ticks&&
                review.Source.Observation.Identity.Length<=256&&!string.IsNullOrWhiteSpace(review.Source.Observation.Identity)&&
                review.Source.Observation.Identity.All(c=>!char.IsControl(c))&&
                Guid.TryParseExact(command.JobId,"N",out var id)&&id!=Guid.Empty&&command.JobId==id.ToString("N")&&
                command.TargetRootId=="stage"&&command.SourceReview.EditorialClockPolicy is null&&command.DtsDurationPolicy is null&&
                review.OriginalLanguages.All(l=>!string.IsNullOrWhiteSpace(l))&&
                review.Tracks.All(t=>t is not null&&t.Index>=0&&!string.IsNullOrWhiteSpace(t.Language)&&
                    t.Role is "main" or "commentary" or "descriptive" or "subtitle")&&
                review.Tracks.Select(t=>t.Index).Distinct().Count()==review.Tracks.Length,
                "only exact strict reviewed full-title source and distinct staging candidate allowed");
        else
            Require(plan.CatalogSelectionSha256 is null&&Digest(command)==plan.CommandSha256&&review.Source.RootId=="source"&&
            review.Source.RelativePath=="invented.mkv"&&review.SourceAssetId==1&&review.SourceCopyId==1&&
            review.Source.Observation.Bytes<=64L<<20&&command.TargetRootId=="stage"&&
            command.SourceReview.EditorialClockPolicy is null&&command.DtsDurationPolicy is null&&
            review.OriginalLanguages.SequenceEqual(new[]{"eng"})&&
            review.Tracks.SequenceEqual(new[]{new ReviewedTrack(1,"eng","main"),new ReviewedTrack(2,"eng","subtitle")}),
            "only exact generated strict reviewed candidate allowed");

        string invocation=Absolute(plan.InvocationPath),fixture=Path.GetDirectoryName(invocation)!;
        Require(fullTitle
            ? fixture==Path.Combine(parent,"invocation")&&Path.GetFileName(invocation)=="receipt-invocation.json"
            : Path.GetDirectoryName(fixture)==parent&&Named(Path.GetFileName(fixture),FixturePrefix)&&
                Path.GetFileName(invocation)=="receipt-invocation.json",
            "invocation must stay in exact scope-bound fixed directory");
        using var invocationFile=OpenVerifiedFile(invocation,plan.InvocationBytesSha256);
        var invocationBytes=ReadBounded(invocationFile,131072);
        using var doc=JsonDocument.Parse(invocationBytes,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=64});
        var body=doc.RootElement;
        Require(body.EnumerateObject().Select(x=>x.Name).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{"configuration","command","toolsRoot"}),
            "exact local invocation shape required");
        var parsed=body.GetProperty("command").Deserialize<ReviewedPpsCandidateCommand>(Strict);
        Require(parsed is not null&&ExecutionContract.Serialize(parsed)==ExecutionContract.Serialize(command),"invocation command differs from approved plan");
        var config=body.GetProperty("configuration");
        string workerState=Path.Combine(fixture,"receipt-worker-state"),workerStage=Path.Combine(fixture,"receipt-worker-stage");
        Require(config.EnumerateObject().Select(x=>x.Name).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{"stateRoot","roots"})&&
            config.GetProperty("stateRoot").GetString()==workerState,"fixed scoped worker state required");
        var roots=config.GetProperty("roots").EnumerateArray().ToArray();
        Require(roots.Length==2,"exact source/stage root mapping required");
        string sourceRoot=fullTitle?Absolute(roots[0].GetProperty("path").GetString()??""):Path.Combine(fixture,"source");
        Require(Root(roots[0],"source",sourceRoot,"source")&&
            Root(roots[1],"stage",workerStage,"staging"),"exact scoped source/stage mapping required");
        string tools=Absolute(body.GetProperty("toolsRoot").GetString()??"");
        if(OperatingSystem.IsWindows())
        {
            if(fullTitle)NativeCandidatePathBudget.ValidateFullTitleStagingParent(Path.GetDirectoryName(parent)!);
            NativeCandidatePathBudget.ValidateWorkerPaths(workerState,workerStage);
            NativeCandidatePathBudget.ValidateInputs(sourceRoot,review.Source.RelativePath,tools);
        }
        CheckParents(tools);Require(!SameOrUnder(tools,parent)&&!SameOrUnder(parent,tools),"tools must stay outside fixture");
        Require(Digest(new {algorithm=InvocationAlgorithm,sourceCommit=plan.InstallationCommit,tree=plan.InstallationTree,
            invocationPath=invocation,invocationBytesSha256=plan.InvocationBytesSha256,commandSha256=plan.CommandSha256})==plan.InvocationSha256,
            "exact approved invocation digest differs");
        using var generatedEvidence=fullTitle?null:OpenVerifiedFile(Path.Combine(fixture,"evidence.json"),plan.GeneratedEvidenceSha256);
        if(fullTitle)
        {
            CheckParents(sourceRoot);CheckParents(workerState);CheckParents(workerStage);
            using var proofFile=OpenVerifiedFile(Path.Combine(fixture,FullTitleProofName),plan.GeneratedEvidenceSha256);
            ValidateFullTitleProof(ReadBounded(proofFile,131072),plan);
            if(plan.CatalogSelectionSha256 is {} selectionSha)
            {
                using var selectionFile=OpenVerifiedFile(Path.Combine(fixture,CatalogSelectionName),selectionSha);
                ValidateCatalogSelection(ReadBounded(selectionFile,131072),selectionSha,command,sourceRoot);
            }
            else Require(!File.Exists(Path.Combine(fixture,CatalogSelectionName)),"catalog-bound selection requires explicit approved digest in plan");
        }
        else
        {
            // Historical generated fixture retains its byte-exact plan and
            // evidence/source hashing requirements.
            ValidateGeneratedEvidence(ReadBounded(generatedEvidence!,131072),plan);
        }
        using var generatedSource=fullTitle?null:OpenVerifiedFile(Path.Combine(fixture,"source","invented.mkv"),review.Source.Sha256);
        if(!fullTitle)Require(generatedSource!.Length==review.Source.Observation.Bytes,"generated source observation differs");
        string manager=Absolute(plan.ManagerExecutable),companion=Absolute(plan.CompanionExecutable);
        string managerDir=Path.GetDirectoryName(manager)!,companionDir=Path.GetDirectoryName(companion)!;
        Require(Path.GetFileName(manager)=="Library.Manager.exe"&&Path.GetFileName(companion)=="Library.Companion.exe"&&
            Path.GetFileName(managerDir)=="manager"&&Path.GetFileName(companionDir)=="companion"&&
            Path.GetDirectoryName(managerDir)==Path.GetDirectoryName(companionDir)&&
            !SameOrUnder(manager,parent)&&!SameOrUnder(companion,parent)&&manager!=companion,
            "exact approved manager/companion package executable identities outside scratch required");
        using var m=OpenVerifiedFile(manager,plan.ManagerSha256);using var c=OpenVerifiedFile(companion,plan.CompanionSha256);

        if(fullTitle)
        {
            // Physically separate roots on Windows (including drive/short-name
            // aliases), with no reparse parent. This metadata-only observation
            // does not hash a large media file or substitute for native proof.
            string packageRoot=Path.GetDirectoryName(managerDir)!;
            Require(!Overlaps(parent,sourceRoot)&&!Overlaps(parent,tools)&&!Overlaps(parent,packageRoot)&&
                !Overlaps(sourceRoot,tools)&&!Overlaps(sourceRoot,packageRoot)&&
                !Overlaps(tools,packageRoot)&&!Overlaps(workerState,workerStage),"full-title source, scratch, tools and package roots must be distinct");
            if(OperatingSystem.IsWindows())
                ManagedCandidatePhysicalIsolation.Validate(parent,sourceRoot,workerStage,workerState,tools,manager,companion);
            var sourcePath=Path.Combine(sourceRoot,review.Source.RelativePath.Replace('/',Path.DirectorySeparatorChar));
            Require(SameOrUnder(sourcePath,sourceRoot)&&sourcePath!=sourceRoot,"source path escaped root");
            ObserveFullTitleSource(sourcePath,review.Source.Observation);
            _=Remaining(plan,now??DateTimeOffset.UtcNow);
        }
    }

    // The catalog request carries only selection/review intent, never source
    // authority. The native inspector and candidate separately prove exact
    // source identity, SHA, metadata, packets and frames. A canonical file is
    // bound to the independently approved plan, not accepted from a browser.
    public static CatalogCandidateSelection ReadCatalogSelection(byte[] bytes,string approvedSha)=>
        CatalogCandidateSelectionContract.ReadApproved(bytes,approvedSha);
    public static CatalogCandidateSelection ValidateCatalogSelection(byte[] bytes,string approvedSha,ReviewedPpsCandidateCommand command,string sourceRoot)
    {
        var selection=ReadCatalogSelection(bytes,approvedSha);
        CatalogCandidateSelectionContract.Match(selection,approvedSha,command,
            CatalogCandidateSelectionContract.RootMappingIdentity(selection.CopyRootId,selection.CopyRole,sourceRoot));
        return selection;
    }

    static bool Overlaps(string a,string b)=>SameOrUnder(a,b)||SameOrUnder(b,a);
    static bool SafeRelative(string? relative)=>relative is not null&&relative.Length is >0 and <=1024&&
        !relative.Contains('\\')&&!relative.StartsWith('/')&&relative.Split('/').All(p=>p.Length is >0 and <=255&&
            p is not ("." or "..")&&!p.EndsWith('.')&&!p.EndsWith(' ')&&
            p.All(c=>!char.IsControl(c)&&! "<>:\"|?*".Contains(c))&&!Device(p));
    static bool Device(string part)
    {
        string stem=part.Split('.')[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"||
            stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&char.IsDigit(stem[3]);
    }
    static void ObserveFullTitleSource(string path,FileObservation approved)
    {
        path=Absolute(path);CheckParents(Path.GetDirectoryName(path)!);
        var info=new FileInfo(path);
        void Match()
        {
            info.Refresh();
            Require(info.Exists&&(info.Attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))==0&&
                info.Length==approved.Bytes&&info.LastWriteTimeUtc.Ticks==approved.Ticks,
                "reviewed source size or UTC write observation changed");
        }
        Match();
        using var read=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        Require(read.Length==approved.Bytes&&read.Length is >0 and <=ReviewedPpsCandidateContract.MaximumSourceBytes,
            "reviewed source length exceeds full-title bound or differs");
        Match();
        // Deliberately no content read: the Windows native worker pins and
        // recomputes the entire exact reviewed hash and typed source proof.
    }
    // A bounded structural gate over the exact administrator-reviewed native
    // proof record, not a replacement for the native typed proof validator.
    // The source bytes are independently pinned and scanned in the native
    // worker. Strict mode never permits editorial-clock omission or DTS
    // normalization; copied DTS audio itself is not categorically excluded.
    public static void ValidateFullTitleProof(byte[] bytes,ManagedCandidateAppPlan plan)
    {
        Require(IsFullTitle(plan)&&bytes.Length is >0 and <=131072&&
            Convert.ToHexStringLower(SHA256.HashData(bytes))==plan.GeneratedEvidenceSha256&&
            plan.GeneratedEvidenceSha256==plan.Command.SourceProofSha256&&
            plan.Command.SourceReview.EditorialClockPolicy is null&&plan.Command.DtsDurationPolicy is null,
            "exact strict full-title source proof bytes required");
        try
        {
            using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=64});
            var proof=doc.RootElement;
            Require(bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(proof)))&&
                Digest(proof)==plan.Command.SourceProofSha256&&
                Keys(proof,"algorithm","reviewSha256","core","containerPps","annexBPps","executable","archiveEligible"),
                "exact canonical typed strict source proof envelope required");
            var review=plan.Command.SourceReview;
            var core=proof.GetProperty("core");
            Require(proof.GetProperty("algorithm").GetString()==ReviewedPpsCandidateContract.SourceAlgorithm&&
                proof.GetProperty("reviewSha256").GetString()==Digest(review)&&!proof.GetProperty("executable").GetBoolean()&&
                !proof.GetProperty("archiveEligible").GetBoolean()&&
                Keys(core,"algorithm","reviewSha256","source","ffmpegSha256","ffprobeSha256","probeSha256","streamsSha256",
                    "videoStreamIndex","selectedStreams","streamCount","sampleAspectRatio","container","bitstream","videoPackets","frames","copiedPackets")&&
                core.GetProperty("algorithm").GetString()==ReviewedPpsCandidateContract.SourceAlgorithm&&
                core.GetProperty("reviewSha256").GetString()==Digest(review.Review)&&
                core.GetProperty("source").Deserialize<WorkerSource>(Strict)==review.Review.Source&&
                core.GetProperty("ffmpegSha256").GetString()==NativeCandidateSupervision.FfmpegSha256&&
                core.GetProperty("ffprobeSha256").GetString()==NativeCandidateSupervision.FfprobeSha256&&
                HashFields(core,"probeSha256","streamsSha256"),
                "source proof differs from reviewed source, pinned tools or immutable review");

            var container=core.GetProperty("container");var bits=core.GetProperty("bitstream");
            var packets=core.GetProperty("videoPackets");var frames=core.GetProperty("frames");
            var pps=proof.GetProperty("containerPps");var annexPps=proof.GetProperty("annexBPps");
            Require(Keys(container,"trackNumber","trackUid","codecId","codecPrivateSha256","spsSha256","ppsSha256",
                    "naluLengthBytes","width","height","rangeEvidence","colourTripletEvidence","metadataSha256","segmentDataOffset",
                    "segmentEndOffset","tracksDataOffset","tracksEndOffset","trackCount","videoBlockCount","videoPayloadBytes",
                    "videoPayloadSha256","nonConfigNals","nonConfigNalSha256")&&
                Keys(bits,"annexBSha256","bytes","nals","sps","pps","pictures","sei","parameterSetSha256","rangeEvidence",
                    "colourTripletEvidence","width","height","spsSha256","ppsSha256","nonConfigNals","nonConfigNalSha256")&&
                Keys(packets,"count","bytes","sha256","payloadSha256")&&Keys(frames,"count","rawSha256","semanticSha256")&&
                Keys(pps,"baselinePpsSha256","variantCount","variantSetSha256","transitions","transitionSha256","vclNals",
                    "activePpsSequenceSha256")&&Digest(pps)==Digest(annexPps),
                "strict source proof observation fields or independently bound PPS evidence differ");
            int width=container.GetProperty("width").GetInt32(),height=container.GetProperty("height").GetInt32();
            long pictures=bits.GetProperty("pictures").GetInt64();
            long payload=packets.GetProperty("bytes").GetInt64(),max=review.Review.Source.Observation.Bytes;
            long nonConfig=bits.GetProperty("nonConfigNals").GetInt64();
            int variants=pps.GetProperty("variantCount").GetInt32();
            long transitions=pps.GetProperty("transitions").GetInt64(),vcl=pps.GetProperty("vclNals").GetInt64();
            string[] triplet=(container.GetProperty("colourTripletEvidence").GetString()??"").Split(';');
            var ratio=(core.GetProperty("sampleAspectRatio").GetString()??"").Split(':');
            Require(container.GetProperty("codecId").GetString()=="V_MPEG4/ISO/AVC"&&
                container.GetProperty("rangeEvidence").GetString() is "absent" or "unspecified" or "broadcast-limited"&&
                triplet.Length==3&&triplet[0] is "matrix=absent" or "matrix=code2"&&
                triplet[1] is "transfer=absent" or "transfer=code2"&&triplet[2] is "primaries=absent" or "primaries=code2"&&
                bits.GetProperty("rangeEvidence").GetString() is "explicit-limited" or "inferred-limited"&&
                bits.GetProperty("colourTripletEvidence").GetString() is "explicit-unspecified" or "omitted-unspecified"&&
                width is >=16 and <=1920&&height is >=16 and <=1080&&width%2==0&&height%2==0&&
                bits.GetProperty("width").GetInt32()==width&&bits.GetProperty("height").GetInt32()==height&&
                ratio.Length==2&&int.TryParse(ratio[0],NumberStyles.None,CultureInfo.InvariantCulture,out int n)&&n>0&&
                int.TryParse(ratio[1],NumberStyles.None,CultureInfo.InvariantCulture,out int d)&&d>0&&
                HashFields(container,"codecPrivateSha256","spsSha256","ppsSha256","metadataSha256","videoPayloadSha256","nonConfigNalSha256")&&
                HashFields(bits,"annexBSha256","parameterSetSha256","spsSha256","ppsSha256","nonConfigNalSha256")&&
                HashFields(frames,"rawSha256","semanticSha256")&&HashFields(packets,"sha256","payloadSha256")&&
                HashFields(pps,"baselinePpsSha256","variantSetSha256","transitionSha256","activePpsSequenceSha256")&&
                SameText(container,"spsSha256",bits,"spsSha256")&&SameText(container,"ppsSha256",bits,"ppsSha256")&&
                SameText(pps,"baselinePpsSha256",bits,"ppsSha256")&&
                bits.GetProperty("bytes").GetInt64()>0&&bits.GetProperty("bytes").GetInt64()<=max&&
                bits.GetProperty("nals").GetInt64()>0&&bits.GetProperty("sps").GetInt64()>0&&bits.GetProperty("pps").GetInt64()>0&&
                bits.GetProperty("sei").GetInt64()>=0&&pictures>0&&
                frames.GetProperty("count").GetInt64()==pictures&&packets.GetProperty("count").GetInt64()==pictures&&
                container.GetProperty("videoBlockCount").GetInt64()==pictures&&payload>0&&payload<=max&&
                container.GetProperty("videoPayloadBytes").GetInt64()==payload&&
                SameText(container,"videoPayloadSha256",packets,"payloadSha256")&&
                nonConfig>0&&container.GetProperty("nonConfigNals").GetInt64()==nonConfig&&
                SameText(container,"nonConfigNalSha256",bits,"nonConfigNalSha256")&&
                variants is >=1 and <=104&&transitions>=variants-1&&transitions<=bits.GetProperty("pps").GetInt64()&&
                vcl>=pictures&&vcl<=nonConfig,
                "source proof is not a strict complete limited/unspecified AVC observation");

            var streams=core.GetProperty("selectedStreams").Deserialize<SelectedStream[]>(Strict);
            int streamCount=core.GetProperty("streamCount").GetInt32(),video=core.GetProperty("videoStreamIndex").GetInt32();
            Require(streamCount is >=2 and <=256&&streamCount==container.GetProperty("trackCount").GetInt32()&&
                streams is {Length:>=2 and <=256}&&streams.Length<=streamCount&&streams.All(s=>s is not null&&s.Index>=0&&
                    !string.IsNullOrWhiteSpace(s.Codec)&&s.Language is not null&&s.Dispositions is not null&&
                    s.Dispositions.All(f=>!string.IsNullOrWhiteSpace(f))&&s.Type is "video" or "audio" or "subtitle")&&
                streams.Select(s=>s.Index).Distinct().Count()==streams.Length&&
                streams.Count(s=>s.Type=="video")==1&&streams.Count(s=>s.Type=="video"&&s.Index==video&&s.Codec=="h264")==1&&
                streams.Any(s=>s.Type=="audio"),
                "exact bounded AVC and reviewed copied stream inventory required");
            var copied=core.GetProperty("copiedPackets").EnumerateArray().ToArray();
            var selected=streams.Where(s=>s.Type!="video").ToArray();
            Require(copied.Length==selected.Length&&copied.Select((p,i)=>Keys(p,"index","count","sha256")&&
                p.GetProperty("index").GetInt32()==selected[i].Index&&HashFields(p,"sha256")&&
                p.GetProperty("count").GetInt64()>=(selected[i].Type=="audio"?1:0)).All(x=>x),
                "copied track evidence does not bind the exact selected streams");
        }
        catch(Exception error) when(error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {throw new InvalidDataException("Managed candidate plan: malformed strict source proof.",error);}
    }
    static bool Keys(JsonElement value,params string[] fields)=>value.ValueKind==JsonValueKind.Object&&
        value.EnumerateObject().Select(p=>p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(fields);
    static bool HashFields(JsonElement value,params string[] fields)=>fields.All(f=>Hex(value.GetProperty(f).GetString(),64));
    static bool SameText(JsonElement a,string aKey,JsonElement b,string bKey)=>
        a.GetProperty(aKey).GetString()==b.GetProperty(bKey).GetString();

    public static void ValidateGeneratedEvidence(byte[] bytes,ManagedCandidateAppPlan plan)
    {
        Require(bytes.Length is >0 and <=131072&&Convert.ToHexStringLower(SHA256.HashData(bytes))==plan.GeneratedEvidenceSha256,
            "generated evidence bytes differ");
        try
        {
            using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=64});
            var e=doc.RootElement;var proof=e.GetProperty("proof");var core=proof.GetProperty("core");
            var pps=proof.GetProperty("containerPps");
            Require(e.GetProperty("passed").GetBoolean()&&e.GetProperty("syntheticOnly").GetBoolean()&&
                !e.GetProperty("candidateExecution").GetBoolean()&&!e.GetProperty("archiveEligible").GetBoolean()&&
                e.GetProperty("sourceCommit").GetString()==plan.InstallationCommit&&e.GetProperty("tree").GetString()==plan.InstallationTree&&
                Digest(proof)==plan.Command.SourceProofSha256&&proof.GetProperty("reviewSha256").GetString()==Digest(plan.Command.SourceReview)&&
                proof.GetProperty("algorithm").GetString()==ReviewedPpsCandidateContract.SourceAlgorithm&&
                core.GetProperty("source").Deserialize<WorkerSource>(Strict)==plan.Command.SourceReview.Review.Source&&
                !proof.GetProperty("archiveEligible").GetBoolean()&&!proof.GetProperty("executable").GetBoolean()&&
                core.GetProperty("frames").GetProperty("count").GetInt64()==48&&
                core.GetProperty("videoPackets").GetProperty("count").GetInt64()==48&&
                pps.GetProperty("variantCount").GetInt32()==2&&Digest(pps)==Digest(proof.GetProperty("annexBPps"))&&
                core.GetProperty("selectedStreams").EnumerateArray().Select(x=>x.GetProperty("codec").GetString())
                    .SequenceEqual(new[]{"h264","pcm_s16le","subrip"}), "exact generated fixture proof differs");
        }
        catch(Exception e) when(e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {throw new InvalidDataException("Managed candidate plan: malformed generated evidence.",e);}
    }
    static bool Root(JsonElement root,string id,string path,string role)=>
        root.EnumerateObject().Select(x=>x.Name).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{"id","path","role"})&&
        root.GetProperty("id").GetString()==id&&root.GetProperty("path").GetString()==path&&root.GetProperty("role").GetString()==role;
}
