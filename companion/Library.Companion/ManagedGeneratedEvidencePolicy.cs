using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;

namespace Library.Companion;

// The activated managed app qualification remains invented-only. This typed
// evidence gate is independent of the shared path/JSON envelope checks and is
// narrower than the reusable native candidate worker's generic SDR proof.
internal static class ManagedGeneratedEvidencePolicy
{
    internal const string EvidenceName="evidence.json";
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false,AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=64
    };
    static void Require(bool pass,string reason)
    {if(!pass)throw new InvalidDataException("Managed generated fixture refused: "+reason);}

    internal static AvcReviewedPpsSourceProof Read(byte[] bytes,ManagedCandidateAppPlan plan)
    {
        Require(bytes is {Length:>0 and <=131072},"bounded exact generated evidence required");
        ExecutionContract.Hash(plan.GeneratedEvidenceSha256);
        Require(Convert.ToHexStringLower(SHA256.HashData(bytes))==plan.GeneratedEvidenceSha256,
            "generated evidence bytes differ from exact approved plan");
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=64});
        var root=doc.RootElement;
        Require(root.ValueKind==JsonValueKind.Object &&
            root.EnumerateObject().Select(p=>p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(
                new[]{"passed","sourceCommit","tree","syntheticOnly","candidateExecution","archiveEligible","checks","proof"}) &&
            bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(root))),
            "exact canonical generated fixture evidence schema required");
        Require(root.GetProperty("passed").GetBoolean()&&root.GetProperty("syntheticOnly").GetBoolean()&&
            !root.GetProperty("candidateExecution").GetBoolean()&&!root.GetProperty("archiveEligible").GetBoolean()&&
            root.GetProperty("sourceCommit").GetString()==plan.InstallationCommit&&
            root.GetProperty("tree").GetString()==plan.InstallationTree,"generated fixture provenance or non-executable disposition differs");
        var checks=root.GetProperty("checks");
        Require(checks.ValueKind==JsonValueKind.Array&&checks.GetArrayLength() is >0 and <=64&&
            checks.EnumerateArray().All(p=>p.ValueKind==JsonValueKind.String&&p.GetString() is {Length:>0 and <=1024}),
            "bounded generated check descriptions required");
        var element=root.GetProperty("proof");
        var proof=element.Deserialize<AvcReviewedPpsSourceProof>(Strict)
            ??throw new InvalidDataException("Missing typed generated source proof.");
        Require(ExecutionContract.Serialize(proof)==element.GetRawText(),"noncanonical typed generated source proof");
        MatchSource(plan.Command,proof);
        return proof;
    }

    internal static void MatchSource(ReviewedPpsCandidateCommand command,AvcReviewedPpsSourceProof proof)
    {
        // Full existing native source proof constraints and command hash bind
        // every observation, not merely caller-declared frame counts.
        ReviewedPpsCandidatePolicy.MatchSource(command,proof);
        var core=proof.Core;var source=command.SourceReview.Review.Source;var pps=proof.ContainerPps;
        Require(command.SourceReview.EditorialClockPolicy is null&&command.DtsDurationPolicy is null&&
            command.TargetRootId=="stage"&&source.RootId=="source"&&source.RelativePath=="invented.mkv"&&
            source.Observation.Bytes is >0 and <=(64L<<20)&&
            command.SourceReview.Review.SourceAssetId==1&&command.SourceReview.Review.SourceCopyId==1&&
            command.SourceReview.Review.OriginalLanguages.SequenceEqual(new[]{"eng"})&&
            command.SourceReview.Review.Tracks.SequenceEqual(new[]{new ReviewedTrack(1,"eng","main"),new ReviewedTrack(2,"eng","subtitle")}),
            "source review is not the fixed generated strict fixture");
        Require(core.Source==source&&core.StreamCount==3&&core.Container.TrackCount==3&&
            core.VideoStreamIndex==0&&core.SampleAspectRatio=="1:1"&&
            core.Container.Width==1920&&core.Container.Height==1080&&core.Bitstream.Width==1920&&core.Bitstream.Height==1080&&
            core.Frames.Count==48&&core.VideoPackets.Count==48&&core.Container.VideoBlockCount==48&&core.Bitstream.Pictures==48&&
            pps==proof.AnnexBPps&&pps.VariantCount==2&&pps.Transitions==1&&pps.VclNals==48&&
            !proof.ArchiveEligible&&!proof.Executable,"not the exact two-segment 1080p 48-picture generated PPS fixture");
        Require(core.SelectedStreams.Length==3&&
            core.SelectedStreams.Select(s=>(s.Index,s.Type,s.Codec,s.Language)).SequenceEqual(new[]{
                (0,"video","h264",""),(1,"audio","pcm_s16le","eng"),(2,"subtitle","subrip","eng")})&&
            core.CopiedPackets.Length==2&&core.CopiedPackets[0].Index==1&&core.CopiedPackets[0].Count is >0 and <=512&&
            core.CopiedPackets[1].Index==2&&core.CopiedPackets[1].Count==1,
            "generated PCM/SRT track inventory or copied packet shape differs");
    }

    internal static void MatchFresh(ReviewedPpsCandidateCommand command,AvcReviewedPpsSourceProof expected,
        AvcReviewedPpsSourceProof fresh)
    {
        MatchSource(command,fresh);
        Require(ExecutionContract.Serialize(fresh)==ExecutionContract.Serialize(expected),
            "fresh pinned native whole-title proof differs from exact generated evidence");
    }

    internal static void MatchResult(ReviewedPpsCandidateCommand command,AvcReviewedPpsSourceProof expected,
        ReviewedPpsCandidateResult result)
    {
        ReviewedPpsCandidatePolicy.Match(command,result);
        MatchFresh(command,expected,result.SourceProof);
        var output=result.OutputProof.Core;
        Require(!result.ArchiveEligible&&!result.OutputProof.ArchiveEligible&&!result.OutputProof.Executable&&
            result.OutputProof.DtsNormalization is null&&result.OutputProof.DtsNormalizationSha256 is null&&
            output.Container.Width==1920&&output.Container.Height==1080&&
            output.Frames.Count==48&&output.VideoPackets.Count==48&&output.Container.VideoBlockCount==48&&output.Bitstream.Pictures==48&&
            output.CopiedPackets.SequenceEqual(expected.Core.CopiedPackets),
            "native output is not the exact strict 48-picture generated candidate");
    }
}
