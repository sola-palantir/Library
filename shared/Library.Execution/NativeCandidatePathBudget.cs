using System.Globalization;

namespace Library.Execution;

// Native Windows publication currently uses raw Win32 CreateFile paths. The
// retained apphosts are not longPathAware, even when the host registry enables
// long paths. Do not rely on .NET path APIs succeeding or change host policy.
// This is a conservative operational bound, not a filesystem authority check.
public sealed class NativeCandidatePathBudgetException(string message):IOException(message) { }

public static class NativeCandidatePathBudget
{
    public const int MaximumPathCharacters=259; // MAX_PATH includes terminating NUL
    const string Id="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    static readonly string[] JournalSuffixes=[
        ".candidate-intent.json",".candidate-validated.json",".candidate-completed.json",
        ".recovery-intent.json",".recovery-verified.json",".recovery-completed.json"];
    static readonly string[] StageLeaves=[
        ReviewedPpsCandidateContract.Destination(ReviewedPpsCandidateContract.Cpu,Id),
        ReviewedPpsCandidateContract.Destination(ReviewedPpsCandidateContract.Gpu,Id)];

    static IEnumerable<string> WorkerPaths(string state,string stage)
    {
        yield return Path.Combine(state,"media-worker.lock");
        foreach(string suffix in JournalSuffixes)
        {
            string leaf=ReviewedPpsCandidateContract.JournalPrefix+Id+suffix;
            yield return Path.Combine(state,leaf);
            yield return Path.Combine(state,leaf+".journal.partial");
        }
        foreach(string leaf in StageLeaves)
        {
            yield return Path.Combine(stage,leaf);
            yield return Path.Combine(stage,leaf+".partial");
        }
    }
    static IEnumerable<string> FullTitlePaths(string parent)
    {
        string invocation=Path.Combine(parent,"invocation");
        foreach(string path in WorkerPaths(Path.Combine(invocation,"receipt-worker-state"),Path.Combine(invocation,"receipt-worker-stage")))
            yield return path;
        // Fixed plan, proof, controller database (including SQLite sidecars)
        // and witness names are shorter than the reserved journal maximum.
        yield return Path.Combine(parent,ManagedCandidateAppPlanContract.PlanName);
        yield return Path.Combine(invocation,"receipt-invocation.json");
        yield return Path.Combine(invocation,ManagedCandidateAppPlanContract.FullTitleProofName);
        yield return Path.Combine(invocation,ManagedCandidateAppPlanContract.CatalogSelectionName);
        yield return Path.Combine(parent,"controller-state","queue.sqlite-wal");
        yield return Path.Combine(parent,"controller-state","queue.sqlite-shm");
        yield return Path.Combine(parent,"admin-witness","witness.json.lock");
    }
    public static int LongestWorkerPathCharacters(string state,string stage)=>WorkerPaths(state,stage).Max(x=>x.Length);
    public static int LongestFullTitlePathCharacters(string stagingParent)=>FullTitlePaths(Path.Combine(stagingParent,
        ManagedCandidateAppPlanContract.FullTitleParentPrefix+Id)).Max(x=>x.Length);
    public static int MaximumStagingParentCharacters=>MaximumPathCharacters-1-
        FullTitlePaths(ManagedCandidateAppPlanContract.FullTitleParentPrefix+Id).Max(x=>x.Length);

    public static void ValidateFullTitleStagingParent(string stagingParent)
    {
        int length=LongestFullTitlePathCharacters(stagingParent);
        if(length>MaximumPathCharacters)
            throw new NativeCandidatePathBudgetException(string.Create(CultureInfo.InvariantCulture,
                $"The selected staging folder is too deep for the supported Windows native candidate paths (projected {length}, maximum {MaximumPathCharacters} characters). Choose a shorter local NTFS staging parent of at most {MaximumStagingParentCharacters} characters, for example C:\\LibraryStage. Existing files are not moved or renamed."));
    }
    public static void ValidateWorkerPaths(string state,string stage)
    {
        int length=LongestWorkerPathCharacters(state,stage);
        if(length>MaximumPathCharacters)
            throw new NativeCandidatePathBudgetException(string.Create(CultureInfo.InvariantCulture,
                $"A reviewed native candidate or recovery journal path would exceed the supported Windows limit (projected {length}, maximum {MaximumPathCharacters} characters). Choose shorter local staging/state folders for a new review. Do not move, rename or retry retained evidence."));
    }
    public static void ValidateExistingPath(string path,string role)
    {
        if(path.Length>MaximumPathCharacters)
            throw new NativeCandidatePathBudgetException(string.Create(CultureInfo.InvariantCulture,
                $"The reviewed {role} is too deep for the supported Windows native path limit ({path.Length}, maximum {MaximumPathCharacters} characters). Choose a supported shorter local path and review it separately. Do not move or rename retained evidence."));
    }
    public static void ValidateInputs(string sourceRoot,string relativePath,string toolsRoot)
    {
        ValidateSource(sourceRoot,relativePath);ValidateTools(toolsRoot);
    }
    public static void ValidateSource(string sourceRoot,string relativePath)=>
        ValidateExistingPath(Path.Combine(sourceRoot,relativePath.Replace('/',Path.DirectorySeparatorChar)),"source path");
    public static void ValidateTools(string toolsRoot)
    {
        ValidateExistingPath(Path.Combine(toolsRoot,"bin","ffmpeg.exe"),"FFmpeg tool path");
        ValidateExistingPath(Path.Combine(toolsRoot,"bin","ffprobe.exe"),"FFprobe tool path");
    }
}
