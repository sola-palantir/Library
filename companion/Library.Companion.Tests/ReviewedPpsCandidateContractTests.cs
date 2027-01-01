using System.Text.Json;
using Library.Companion;
using Library.Execution;
using Xunit;

namespace Library.Companion.Tests;

public sealed class ReviewedPpsCandidateContractTests
{
    static ReviewedPpsCandidateCommand Command() =>
        new(new(new(new("source","invented.mkv",new(4096,7,"invented-file"),new('a',64)),
            123,456,["jpn"],[new(1,"jpn","main"),new(2,"eng","subtitle")],true),
            ReviewedPpsCandidateContract.SourceAlgorithm),new('b',64),
            "0123456789abcdef0123456789abcdef","stage",ReviewedPpsCandidateContract.Cpu,true);

    // Golden byte order/digest of the original companion-only control records.
    // These fixtures use only invented identifiers and hashes.
    [Fact]
    public void HistoricalCommandAndReviewDigestsRemainExact()
    {
        var command=Command();
        Assert.Equal("e77754314e342aa21f204b988de47f624a53fc0348597dbca1c972a0ed490a94",ReviewedPpsCandidateContract.Digest(command.SourceReview.Review));
        Assert.Equal("63b54a42404154ca62be5be5d80d0b240bead04114d5b59978c8cf0e534d5851",ReviewedPpsCandidateContract.Digest(command.SourceReview));
        Assert.Equal("7867782fa61a011ca17d8f8862c58d9b440be7d423476d137856ebb87b9494ec",ReviewedPpsCandidateContract.Digest(command));
        Assert.DoesNotContain("editorialClockPolicy",ExecutionContract.Serialize(command));
        Assert.DoesNotContain("dtsDurationPolicy",ExecutionContract.Serialize(command));
        Assert.Equal("reviewed-pps-rf20-0123456789abcdef0123456789abcdef.mkv",ReviewedPpsCandidateContract.Destination(command));
        var optional=command with {Profile=ReviewedPpsCandidateContract.Gpu,
            SourceReview=command.SourceReview with {EditorialClockPolicy=ReviewedPpsCandidateContract.OptionalEditorialClockPolicy},
            DtsDurationPolicy=ReviewedPpsCandidateContract.DtsDurationPolicy};
        Assert.Equal("4aeac515bca3225195d4d2395a2af1c37abdb0ecb0f54f04531be6ad70059bc0",ReviewedPpsCandidateContract.Digest(optional.SourceReview));
        Assert.Equal("ed98b7573eaf7e594f12425e19205d4801c754f55342bee78dce7a32d350837b",ReviewedPpsCandidateContract.Digest(optional));
        Assert.Equal("reviewed-pps-nvenc-cq24-0123456789abcdef0123456789abcdef.mkv",ReviewedPpsCandidateContract.Destination(optional));
        foreach(var c in new[]{command,optional})
        {
            string json=ExecutionContract.Serialize(c);
            var roundtrip=JsonSerializer.Deserialize<ReviewedPpsCandidateCommand>(json,ExecutionContract.Json)!;
            Assert.Equal(json,ExecutionContract.Serialize(roundtrip));
            Assert.Equal(ReviewedPpsCandidateContract.Digest(c),ReviewedPpsCandidatePolicy.Digest(roundtrip));
            ReviewedPpsCandidateContract.Validate(c);
            ReviewedPpsCandidatePolicy.Validate(roundtrip,new HashSet<string>{ReviewedPpsCandidateContract.Digest(c)});
        }
    }
    [Fact]
    public void StructuralValidationDoesNotSubstituteForExactNativeApproval()
    {
        var c=Command();
        ReviewedPpsCandidateContract.Validate(c);
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.Validate(c,new HashSet<string>()));
        var approval=new HashSet<string>{ReviewedPpsCandidateContract.Digest(c)};
        var changed=c with {Profile=ReviewedPpsCandidateContract.Gpu};
        ReviewedPpsCandidateContract.Validate(changed);
        Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.Validate(changed,approval));
        foreach(var invalid in new[]{c with {Profile="preview"},c with {JobId="invalid"},c with {TargetRootId="source"},
            c with {ConfirmFullTitle=false},c with {DtsDurationPolicy="unknown"},
            c with {SourceReview=c.SourceReview with {Algorithm="wrong"}},
            c with {SourceReview=c.SourceReview with {EditorialClockPolicy="wrong"}}})
        {
            Assert.Throws<IOException>(()=>ReviewedPpsCandidateContract.Validate(invalid));
            Assert.Throws<IOException>(()=>ReviewedPpsCandidatePolicy.Validate(invalid,new HashSet<string>{ReviewedPpsCandidateContract.Digest(invalid)}));
        }
        foreach(var source in new[]{c.SourceReview.Review with {ConfirmSourceComplete=false},
            c.SourceReview.Review with {SourceAssetId=0},c.SourceReview.Review with {SourceCopyId=0},
            c.SourceReview.Review with {Source=c.SourceReview.Review.Source with {Observation=new(0,7,"invented-file")}},
            c.SourceReview.Review with {Source=c.SourceReview.Review.Source with {Observation=new(ReviewedPpsCandidateContract.MaximumSourceBytes+1,7,"invented-file")}}})
        {
            var invalid=c with {SourceReview=c.SourceReview with {Review=source}};
            Assert.Throws<ArgumentException>(()=>ReviewedPpsCandidateContract.Validate(invalid));
            Assert.Throws<ArgumentException>(()=>ReviewedPpsCandidatePolicy.Validate(invalid,new HashSet<string>{ReviewedPpsCandidateContract.Digest(invalid)}));
        }
        Assert.Throws<ArgumentException>(()=>ReviewedPpsCandidateContract.Validate(c with {SourceProofSha256="bad"}));
    }
}
