using Library.Execution;
using Xunit;

namespace Library.Tests;

public sealed class NativeCandidatePathBudgetTests
{
    static string PathOfLength(int count,char value='x')
    {
        string root=Path.GetPathRoot(Path.GetFullPath("."))!;
        return root+new string(value,count-root.Length);
    }

    [Theory]
    [InlineData('x')]
    [InlineData('é')]
    public void FullTitleStagingParentExactBoundaryAndOneOver(char part)
    {
        int maximum=NativeCandidatePathBudget.MaximumStagingParentCharacters;
        Assert.Equal(78,maximum);
        string supported=PathOfLength(maximum,part),tooDeep=PathOfLength(maximum+1,part);
        Assert.Equal(NativeCandidatePathBudget.MaximumPathCharacters,NativeCandidatePathBudget.LongestFullTitlePathCharacters(supported));
        NativeCandidatePathBudget.ValidateFullTitleStagingParent(supported);
        Assert.Equal(NativeCandidatePathBudget.MaximumPathCharacters+1,NativeCandidatePathBudget.LongestFullTitlePathCharacters(tooDeep));
        var error=Assert.Throws<NativeCandidatePathBudgetException>(()=>NativeCandidatePathBudget.ValidateFullTitleStagingParent(tooDeep));
        Assert.Contains("Choose a shorter",error.Message);
    }

    [Fact]
    public void WorkerBudgetReservesTemporaryCandidateAndRecoveryJournalsAndBothProfiles()
    {
        string id=new string('a',32);
        string longest=ReviewedPpsCandidateContract.JournalPrefix+id+".candidate-completed.json.journal.partial";
        string state=PathOfLength(NativeCandidatePathBudget.MaximumPathCharacters-1-longest.Length);
        string gpuPartial="reviewed-pps-nvenc-cq24-"+id+".mkv.partial";
        string stage=PathOfLength(NativeCandidatePathBudget.MaximumPathCharacters-1-gpuPartial.Length);
        Assert.Equal(NativeCandidatePathBudget.MaximumPathCharacters,NativeCandidatePathBudget.LongestWorkerPathCharacters(state,stage));
        NativeCandidatePathBudget.ValidateWorkerPaths(state,stage);
        Assert.Throws<NativeCandidatePathBudgetException>(()=>NativeCandidatePathBudget.ValidateWorkerPaths(state+"x",stage));
        Assert.Throws<NativeCandidatePathBudgetException>(()=>NativeCandidatePathBudget.ValidateWorkerPaths(state,stage+"x"));
        foreach(string suffix in new[]{".candidate-intent.json.journal.partial",".candidate-validated.json.journal.partial",
            ".recovery-intent.json.journal.partial",".recovery-verified.json.journal.partial",".recovery-completed.json.journal.partial"})
            Assert.True(Path.Combine(state,ReviewedPpsCandidateContract.JournalPrefix+id+suffix).Length<=NativeCandidatePathBudget.MaximumPathCharacters);
        Assert.True(Path.Combine(stage,"reviewed-pps-rf20-"+id+".mkv.partial").Length<=NativeCandidatePathBudget.MaximumPathCharacters);
    }

    [Fact]
    public void ExistingSourceAndToolPathsUseExactUtf16Length()
    {
        NativeCandidatePathBudget.ValidateExistingPath(PathOfLength(259,'é'),"source path");
        Assert.Throws<NativeCandidatePathBudgetException>(()=>NativeCandidatePathBudget.ValidateExistingPath(PathOfLength(260,'é'),"source path"));
        var source=PathOfLength(245);
        var tools=PathOfLength(40);
        NativeCandidatePathBudget.ValidateInputs(source,"a/b.mkv",tools);
        Assert.Throws<NativeCandidatePathBudgetException>(()=>NativeCandidatePathBudget.ValidateInputs(source,"a/"+new string('b',20)+".mkv",tools));
        Assert.Throws<NativeCandidatePathBudgetException>(()=>NativeCandidatePathBudget.ValidateInputs(source,"a.mkv",PathOfLength(250)));
    }
}
