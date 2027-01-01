using Library.Execution;

namespace Library.Companion;

// This is only an identity/semantic comparison of two independently collected
// proofs. It is not a fresh native decode, a worker result, or receipt authority.
public sealed record ReviewedPpsDtsFinalPathEvidence(string Algorithm,string CommandSha256,string SourceProofSha256,
    WorkerSource HistoricalCandidate,WorkerSource FinalCandidate,string HistoricalOutputProofSha256,
    string FinalOutputProofSha256,string HistoricalStrictDiagnosticSha256,string FinalStrictDiagnosticSha256,
    string HistoricalDtsNormalizationSha256,string FinalDtsNormalizationSha256,
    bool StructuralComparisonOnly=true,bool Executable=false,bool ArchiveEligible=false);

internal static class ReviewedPpsDtsFinalPathPolicy
{
    internal const string Algorithm="reviewed-pps-dts-final-path-equivalence-v1";
    static string D<T>(T value)=>AvcUnspecifiedProofPolicy.Digest(value);
    static void Require(bool condition,string detail)
    {
        if(!condition)throw new IOException("Reviewed-PPS DTS final-path comparison refused: "+detail);
    }

    internal static ReviewedPpsDtsFinalPathEvidence Compare(ReviewedPpsCandidateCommand command,
        IReadOnlySet<string> approvedCommandDigests,AvcReviewedPpsSourceProof sourceProof,
        HevcReviewedPpsOutputProof historic,HevcReviewedPpsOutputProof fresh)
    {
        ReviewedPpsCandidatePolicy.Validate(command,approvedCommandDigests);
        ReviewedPpsCandidatePolicy.MatchSource(command,sourceProof);
        Require(command.DtsDurationPolicy==DtsDefaultDurationNormalizationProof.Algorithm &&
            historic.DtsNormalization is not null&&historic.DtsNormalizationSha256 is not null&&
            fresh.DtsNormalization is not null&&fresh.DtsNormalizationSha256 is not null,
            "both exact approved normalized DTS proofs required");

        var historical=historic.Core.Candidate;
        var final=fresh.Core.Candidate;
        var destination=ReviewedPpsCandidatePolicy.Destination(command);
        Require(historical.RootId==command.TargetRootId&&historical.RelativePath==destination+".partial"&&
            final.RelativePath==destination&&(final with{RelativePath=historical.RelativePath})==historical,
            "deterministic final must identify same historical partial reservation, hash and observation");
        var sourceReview=command.SourceReview;
        var sourceSha=command.SourceProofSha256;
        HevcUnspecifiedOutputPolicy.MatchReviewedPpsOutput(sourceReview,sourceProof,sourceSha,historical,historic,
            command.DtsDurationPolicy);
        HevcUnspecifiedOutputPolicy.MatchReviewedPpsOutput(sourceReview,sourceProof,sourceSha,final,fresh,
            command.DtsDurationPolicy,command);
        ReviewedPpsCandidatePolicy.CheckProfileTiming(command.Profile,historic.Core.Bitstream);
        ReviewedPpsCandidatePolicy.CheckProfileTiming(command.Profile,fresh.Core.Bitstream);
        var oldStrict=ReviewedPpsDtsIntegrationPolicy.BuildStrictDiagnostic(sourceReview,sourceProof,sourceSha,historic.Core);
        var newStrict=ReviewedPpsDtsIntegrationPolicy.BuildStrictDiagnostic(sourceReview,sourceProof,sourceSha,fresh.Core,command);

        // Rebind only the path-dependent identities for comparison with the
        // historical record. Recompute all dependent hashes, never copy an
        // unvalidated hash from the historical evidence or emit this rebind
        // as a fresh physical final-path proof.
        var reboundCore=fresh.Core with{Candidate=historical,
            ReviewSha256=D(new HevcUnspecifiedOutputReview(sourceReview.Review,sourceSha,historical))};
        var reboundStrict=ReviewedPpsDtsIntegrationPolicy.BuildStrictDiagnostic(sourceReview,sourceProof,sourceSha,reboundCore);
        var reboundReview=fresh.DtsNormalization!.Review with{Candidate=historical,DiagnosticSha256=D(reboundStrict)};
        var reboundDts=fresh.DtsNormalization with{Candidate=historical,Review=reboundReview,
            ReviewSha256=DtsDefaultDurationNormalizationProof.ReviewDigest(reboundReview)};
        var rebound=fresh with{Core=reboundCore,ReviewSha256=reboundCore.ReviewSha256,
            DtsNormalization=reboundDts,DtsNormalizationSha256=D(reboundDts)};
        Require(D(rebound)==D(historic),"fresh normalized output proof differs beyond path-dependent review hashes");
        return new(Algorithm,ReviewedPpsCandidatePolicy.Digest(command),sourceSha,historical,final,D(historic),D(fresh),
            D(oldStrict),D(newStrict),historic.DtsNormalizationSha256!,fresh.DtsNormalizationSha256!);
    }
}
