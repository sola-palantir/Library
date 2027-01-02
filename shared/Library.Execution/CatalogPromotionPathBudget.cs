using System.Globalization;

namespace Library.Execution;

// Promotion opens child handles by physical volume path, but the verified
// lexical root and exact no-replace rename use Win32 lexical paths. Retain
// the same conservative 259 UTF-16 limit as the reviewed candidate workflow.
// This adds an operational bound, never substitutes for identity/lease,
// no-overwrite, physical-root or exact approval checks.
public static class CatalogPromotionPathBudget
{
    public const string WorkspacePrefix="library-promotion-";
    const string Id="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    // The exact installed read-only history apphost extracts its private
    // bundled runtime beneath runtime. Reserve 128 chars for application name,
    // bundle directory and native library leaf; this exceeds observed retained
    // Library.Api bundle extraction paths. No path is renamed or truncated.
    public const int RuntimeRelativePathReserve=128;
    static readonly string[] JournalLeaves=["promotion-intent.json","promotion-verified.json","promotion-completed.json"];
    static readonly string[] ReviewLeaves=["promotion-history.json","promotion-review.json","promotion-authority.json",
        "promotion-native-start.json","promotion-cancelled-before-start.json"];
    const string ReceiptLeaf="promotion-publication-receipt.json";
    static string Join(string root,string child)=>root.TrimEnd('\\')+"\\"+child;

    static IEnumerable<string> WorkspacePaths(string parent)
    {
        string root=Join(parent,WorkspacePrefix+Id);
        foreach(string leaf in ReviewLeaves)yield return Join(Join(root,"review"),leaf);
        foreach(string leaf in JournalLeaves)yield return Join(Join(root,"journal"),leaf);
        yield return Join(Join(root,"receipt"),ReceiptLeaf);
        // Length-only projection, not a name to create or open.
        yield return Join(Join(root,"runtime"),new string('x',RuntimeRelativePathReserve));
    }
    public static int LongestDestinationPathCharacters(string root)=>
        Join(root,CatalogCandidatePromotionContract.Destination(Id)+".partial").Length;
    public static int LongestEvidencePathCharacters(string parent)=>WorkspacePaths(parent).Max(x=>x.Length);
    public static int MaximumDestinationRootCharacters=>NativeCandidatePathBudget.MaximumPathCharacters-1-
        (CatalogCandidatePromotionContract.Destination(Id)+".partial").Length;
    public static int MaximumEvidenceParentCharacters=>NativeCandidatePathBudget.MaximumPathCharacters-
        LongestEvidencePathCharacters("");

    static void Bound(int length,string kind,int maximum,string action)
    {
        if(length>NativeCandidatePathBudget.MaximumPathCharacters)
            throw new NativeCandidatePathBudgetException(string.Create(CultureInfo.InvariantCulture,
                $"The selected promotion {kind} is too deep for the supported native Windows limit (projected {length}, maximum {NativeCandidatePathBudget.MaximumPathCharacters} characters). {action} (at most {maximum} characters). No existing files are moved or renamed."));
    }
    public static void ValidateNewWorkspace(string library,string scratch)
    {
        Bound(LongestDestinationPathCharacters(library),"destination",MaximumDestinationRootCharacters,"Choose a shorter distinct local NTFS library folder");
        Bound(LongestEvidencePathCharacters(scratch),"evidence parent",MaximumEvidenceParentCharacters,"Choose a shorter separate local NTFS evidence parent");
    }
    public static void ValidateFreshCopy(string library,string journal)
    {
        Bound(LongestDestinationPathCharacters(library),"destination",MaximumDestinationRootCharacters,"Choose a shorter distinct local NTFS library folder");
        foreach(string leaf in JournalLeaves)NativeCandidatePathBudget.ValidateExistingPath(Join(journal,leaf),"promotion journal path");
    }
    public static void ValidateFreshReceipt(string receipts)=>
        NativeCandidatePathBudget.ValidateExistingPath(Join(receipts,ReceiptLeaf),"promotion signed receipt path");
}
