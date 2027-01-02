using Library.Execution;
using Xunit;

namespace Library.Tests;

public sealed class CatalogPromotionPathBudgetTests
{
    static string RootOfLength(int length,char value='x')=>"C:\\"+new string(value,length-3);

    [Theory]
    [InlineData('x')]
    [InlineData('é')]
    public void ExactDestinationAndEvidenceBoundaries(char value)
    {
        string library=RootOfLength(CatalogPromotionPathBudget.MaximumDestinationRootCharacters,value);
        string evidence=RootOfLength(CatalogPromotionPathBudget.MaximumEvidenceParentCharacters,value);
        Assert.Equal(NativeCandidatePathBudget.MaximumPathCharacters,CatalogPromotionPathBudget.LongestDestinationPathCharacters(library));
        Assert.Equal(NativeCandidatePathBudget.MaximumPathCharacters,CatalogPromotionPathBudget.LongestEvidencePathCharacters(evidence));
        CatalogPromotionPathBudget.ValidateNewWorkspace(library,evidence);
        Assert.Throws<NativeCandidatePathBudgetException>(()=>CatalogPromotionPathBudget.ValidateNewWorkspace(library+value,evidence));
        Assert.Throws<NativeCandidatePathBudgetException>(()=>CatalogPromotionPathBudget.ValidateNewWorkspace(library,evidence+value));
    }

    [Fact]
    public void FreshCopyJournalAndSignedReceiptUseLongestExactLeaf()
    {
        string destination=RootOfLength(CatalogPromotionPathBudget.MaximumDestinationRootCharacters);
        string journal=RootOfLength(NativeCandidatePathBudget.MaximumPathCharacters-1-"promotion-completed.json".Length);
        string receipt=RootOfLength(NativeCandidatePathBudget.MaximumPathCharacters-1-"promotion-publication-receipt.json".Length);
        CatalogPromotionPathBudget.ValidateFreshCopy(destination,journal);
        CatalogPromotionPathBudget.ValidateFreshReceipt(receipt);
        Assert.Throws<NativeCandidatePathBudgetException>(()=>CatalogPromotionPathBudget.ValidateFreshCopy(destination+"x",journal));
        Assert.Throws<NativeCandidatePathBudgetException>(()=>CatalogPromotionPathBudget.ValidateFreshCopy(destination,journal+"x"));
        Assert.Throws<NativeCandidatePathBudgetException>(()=>CatalogPromotionPathBudget.ValidateFreshReceipt(receipt+"x"));
    }
}
