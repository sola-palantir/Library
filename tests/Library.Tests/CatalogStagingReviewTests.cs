using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Api;
using Library.Execution;
using Xunit;

namespace Library.Tests;

// Structural invented review and plan bytes only. The actual read-only
// terminal ledger is separately exercised by NativeCandidateTerminalTests.
public sealed class CatalogStagingReviewTests
{
    static string H(char value)=>new(value,64);
    static string Id(char value)=>new(value,32);
    static string D<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    static string Raw(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
    static byte[] Canonical<T>(T value)=>Encoding.UTF8.GetBytes(ExecutionContract.Serialize(value));
    static CatalogStagingReview Review()=>new(1,Id('1'),Id('2'),H('a'),H('b'),H('c'),H('d'));
    static void Refuse(Action action)
    {
        var error=Record.Exception(action);
        Assert.True(error is IOException or InvalidDataException or ArgumentException or JsonException,"Expected staging review refusal; got "+error?.GetType().Name);
    }

    [Fact]
    public void ExactBrowserSchemaAndFileNameAreCanonicalAndContainOnlySevenIdentifiers()
    {
        var review=Review();
        string expected="{\"version\":1,\"queueInstanceId\":\""+Id('1')+"\",\"jobId\":\""+Id('2')+
            "\",\"commandSha256\":\""+H('a')+"\",\"signedReceiptSha256\":\""+H('b')+
            "\",\"approvedCandidatePlanSha256\":\""+H('c')+"\",\"catalogSelectionSha256\":\""+H('d')+"\"}";
        byte[] bytes=Canonical(review);
        Assert.Equal(expected,Encoding.UTF8.GetString(bytes));
        string sha=Raw(bytes);
        Assert.Equal(review,CatalogStagingReviewContract.ReadApproved(bytes,sha));
        string name=CatalogStagingReviewContract.FileName(sha);
        Assert.True(CatalogStagingReviewContract.IsCanonicalFileName(name));
        Assert.False(CatalogStagingReviewContract.IsCanonicalFileName(name+".txt"));
        Assert.False(CatalogStagingReviewContract.IsCanonicalFileName("../"+name));
        Assert.False(CatalogStagingReviewContract.IsCanonicalFileName(name.ToUpperInvariant()));
    }

    [Fact]
    public void RefusesChangedCanonicalBytesWrongDigestAndUnknownAuthorityFields()
    {
        var review=Review();
        var bytes=Canonical(review);var json=Encoding.UTF8.GetString(bytes);
        Refuse(()=>CatalogStagingReviewContract.ReadApproved(bytes,H('e')));
        foreach(var changed in new[]{json+"\n"," "+json,
            json.Replace("\"version\":1","\"version\":1,\"version\":1"),
            json.Replace("\"version\":1","\"version\":1,\"executable\":true"),
            json.Replace("\"version\":1","\"Version\":1"),
            json.Replace("\"jobId\":\""+Id('2')+"\",",""),
            json.Replace("\"version\":1,\"queueInstanceId\":\""+Id('1')+"\"",
                "\"queueInstanceId\":\""+Id('1')+"\",\"version\":1")})
        {
            var raw=Encoding.UTF8.GetBytes(changed);
            Refuse(()=>CatalogStagingReviewContract.ReadApproved(raw,Raw(raw)));
        }
        var bom=Encoding.UTF8.GetPreamble().Concat(bytes).ToArray();
        Refuse(()=>CatalogStagingReviewContract.ReadApproved(bom,Raw(bom)));
        var tooLarge=new byte[4097];
        Refuse(()=>CatalogStagingReviewContract.ReadApproved(tooLarge,Raw(tooLarge)));
        foreach(var changed in new[]{review with{QueueInstanceId=Id('0')},review with{JobId=Id('F')},
            review with{CommandSha256=H('0')},review with{SignedReceiptSha256=H('F')},
            review with{ApprovedCandidatePlanSha256="wrong"},review with{CatalogSelectionSha256=H('0')},review with{Version=2}})
        {
            var raw=Canonical(changed);
            Refuse(()=>CatalogStagingReviewContract.ReadApproved(raw,Raw(raw)));
        }
    }

    static (CatalogStagingReview Review,ManagedCandidateAppPlan Plan) BoundPlan()
    {
        var source=new WorkerSource("source","invented.mkv",new(10000,1,"1:2:3"),H('a'));
        var review=new AvcReviewedPpsSourceReview(new(source,1,2,["eng"],[new ReviewedTrack(1,"eng","main")],true),
            ReviewedPpsCandidateContract.SourceAlgorithm);
        var cmd=new ReviewedPpsCandidateCommand(review,H('b'),Id('2'),"stage",ReviewedPpsCandidateContract.Cpu,true);
        var from=new DateTimeOffset(2027,1,1,0,0,0,TimeSpan.Zero);
        var plan=new ManagedCandidateAppPlan(1,new string('a',40),new string('b',40),"invented invocation",H('c'),H('d'),D(cmd),cmd,
            "invented manager",H('e'),"invented companion",H('f'),H('9'),ManagedCandidateAppPlanContract.FullTitleScope,
            from.AddHours(1),from,H('d'));
        return (new(1,Id('1'),cmd.JobId,D(cmd),H('7'),D(plan),plan.CatalogSelectionSha256!),plan);
    }

    [Fact]
    public void HistoricalPlanReaderBindsExactReviewWithoutTreatingItAsPublicationAuthority()
    {
        var f=BoundPlan();
        var bytes=Canonical(f.Plan);
        Assert.Equal(Json(f.Plan),Json(CatalogStagingHistoryExport.ReadHistoricalPlan(bytes,f.Review)));
        foreach(var changed in new[]{f.Review with{ApprovedCandidatePlanSha256=H('e')},
            f.Review with{CatalogSelectionSha256=H('e')},f.Review with{CommandSha256=H('e')},f.Review with{JobId=Id('3')}})
            Refuse(()=>CatalogStagingHistoryExport.ReadHistoricalPlan(bytes,changed));
        foreach(var plan in new[]{f.Plan with{Scope=null},f.Plan with{CatalogSelectionSha256=null},
            f.Plan with{Command=f.Plan.Command with{DtsDurationPolicy=ReviewedPpsCandidateContract.DtsDurationPolicy}}})
        {
            var review=f.Review with{ApprovedCandidatePlanSha256=D(plan),CatalogSelectionSha256=plan.CatalogSelectionSha256??H('c')};
            Refuse(()=>CatalogStagingHistoryExport.ReadHistoricalPlan(Canonical(plan),review));
        }
        var altered=Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes)+" ");
        Refuse(()=>CatalogStagingHistoryExport.ReadHistoricalPlan(altered,f.Review with{ApprovedCandidatePlanSha256=Raw(altered)}));
    }
    static string Json<T>(T value)=>ExecutionContract.Serialize(value);

    [Fact]
    public void LedgerPathsAreDerivedOnlyFromExactHistoricalNamedParentAndNoFilesCreated()
    {
        string parent=Path.Combine(Path.GetTempPath(),ManagedCandidateAppPlanContract.FullTitleParentPrefix+Guid.NewGuid().ToString("N"));
        string plan=Path.Combine(parent,ManagedCandidateAppPlanContract.PlanName);
        var paths=CatalogStagingHistoryExport.HistoricalPaths(plan);
        Assert.Equal(parent,paths.Parent);
        Assert.Equal(Path.Combine(parent,"controller-state","queue.sqlite"),paths.Database);
        Assert.Equal(Path.Combine(parent,"admin-witness","witness.json"),paths.Witness);
        Assert.False(Directory.Exists(parent));
        foreach(var wrong in new[]{Path.Combine(parent,"wrong-plan.json"),Path.Combine(parent,"nested",ManagedCandidateAppPlanContract.PlanName),
            Path.Combine(Path.GetTempPath(),"library-candidate-full-title-"+Id('0'),ManagedCandidateAppPlanContract.PlanName),
            Path.Combine(parent,"..","other",ManagedCandidateAppPlanContract.PlanName),"relative.json"})
            Refuse(()=>CatalogStagingHistoryExport.HistoricalPaths(wrong));
        Assert.False(Directory.Exists(parent));
    }
    [Fact]
    public void InvalidCliArgumentsRefuseWithoutAnyOutputOrPathDisclosure()
    {
        using var output=new StringWriter();using var error=new StringWriter();
        Assert.Equal(2,CatalogStagingHistoryExport.Command([CatalogStagingHistoryExport.Option,"private-path"],output,error));
        Assert.Empty(output.ToString());Assert.DoesNotContain("private-path",error.ToString(),StringComparison.Ordinal);
        Assert.Contains("refused",error.ToString(),StringComparison.OrdinalIgnoreCase);
    }
}
