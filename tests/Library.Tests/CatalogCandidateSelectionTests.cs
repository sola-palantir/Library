using System.Text;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Library.Api;
using Library.Execution;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Library.Tests;

public sealed class CatalogCandidateSelectionTests
{
    const long ExactTicks=638923456789012345L;
    static readonly string SourceSha=new('a',64),ProofSha=new('b',64);
    static ReviewSessionOptions Grant(string folder=@"C:\approved\samples")=>new(Guid.NewGuid().ToString("N"),folder,
        "http://127.0.0.1:5090",new string('a',64),DateTimeOffset.UtcNow.AddSeconds(-1),DateTimeOffset.UtcNow.AddMinutes(9));
    sealed class Database:IDbContextFactory<Catalog>,IDisposable
    {
        readonly SqliteConnection connection=new("Data Source=:memory:");
        public Database(){connection.Open();using var db=CreateDbContext();db.Database.EnsureCreated();}
        public Catalog CreateDbContext()=>new(new DbContextOptionsBuilder<Catalog>().UseSqlite(connection).Options);
        public Task<Catalog> CreateDbContextAsync(CancellationToken ct=default)=>Task.FromResult(CreateDbContext());
        public void Dispose()=>connection.Dispose();
    }
    static JsonElement Probe(bool hdr=false)=>JsonSerializer.SerializeToElement(new {
        format=new{format_name="matroska,webm",duration="120.000000"},
        chapters=Array.Empty<object>(),
        streams=new object[]{
            new{index=0,codec_type="video",codec_name="h264",pix_fmt="yuv420p",field_order="progressive",
                width=1920,height=1080,sample_aspect_ratio="1:1",r_frame_rate="24000/1001",
                color_range="tv",color_primaries=hdr?"bt2020":"unknown",color_transfer=hdr?"smpte2084":"unknown",color_space="unknown"},
            new{index=1,codec_type="audio",codec_name="pcm_s16le"},
            new{index=2,codec_type="subtitle",codec_name="subrip"}
        }});
    static async Task<PhysicalCopy> Scan(ReadOnlyReview service,Database factory,ReviewSessionOptions grant,bool hdr=false)
    {
        // Invented metadata-only scan through the existing authenticated
        // catalog service. This is NOT a native preservation/content proof.
        await service.Poll(default);await service.Queue(grant.Folder,default);
        var command=(await service.Poll(default))!;
        await service.Accept(new(command.Id,command.SessionId,command.RootId,
            [new("invented.mkv",new(123456,ExactTicks,"invented-native-identity"),Probe(hdr))],"ffprobe version invented"),default);
        using var db=factory.CreateDbContext();return db.Copies.AsNoTracking().Single();
    }
    static CatalogCandidateSelectionRequest Request(PhysicalCopy copy)=>new(copy.Id,copy.AssetId,ReviewedPpsCandidateContract.Gpu,
        ["eng"],[new(1,"eng","main"),new(2,"eng","subtitle")],true,copy.ScanId!);
    static ReviewedPpsCandidateCommand Command(CatalogCandidateSelection selection,string? hash=null)=>
        new(new(new(new("source",selection.RelativePath,selection.Observation.ToFileObservation(),hash??SourceSha),
            selection.AssetId,selection.CopyId,selection.OriginalLanguages,selection.Tracks,true),ReviewedPpsCandidateContract.SourceAlgorithm),
            ProofSha,Guid.NewGuid().ToString("N"),"stage",selection.Profile,true);

    [Fact]
    public async Task NativeCatalogSelectionCanonicalExactTicksAndNoAuthority()
    {
        using var db=new Database();var grant=Grant();
        using var service=new ReadOnlyReview(new(){ReviewSession=grant,ExecutionBackend=ExecutionMode.Windows},db);
        var copy=await Scan(service,db,grant);
        var preview=await service.SelectCandidate(Request(copy),default);
        var selection=preview.Selection;
        Assert.Equal(CatalogCandidateSelectionContract.ProofRequired,selection.Eligibility);Assert.Empty(selection.Blockers);
        Assert.Equal(ExactTicks.ToString(),selection.Observation.Ticks);
        Assert.Equal(ExactTicks,selection.Observation.ToFileObservation().Ticks);
        Assert.Null(selection.CopySha256);Assert.Null(selection.AssetSha256);
        Assert.False(selection.Executable);Assert.False(selection.ArchiveEligible);
        Assert.Equal(DerivedMedia.Digest(preview.SelectionJson),preview.SelectionSha256);
        Assert.DoesNotContain(grant.Folder,preview.SelectionJson,StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CatalogCandidateSelectionContract.RootMappingIdentity(copy.RootId,"source",grant.Folder),selection.NativeRootMappingIdentity);
        var imported=CatalogCandidateSelectionContract.ReadApproved(Encoding.UTF8.GetBytes(preview.SelectionJson),preview.SelectionSha256);
        Assert.Equal(preview.SelectionJson,ExecutionContract.Serialize(imported));
        CatalogCandidateSelectionContract.Match(imported,preview.SelectionSha256,Command(imported),imported.NativeRootMappingIdentity!);
        var verified=await service.VerifyCandidateSelection(new(preview.SelectionJson,preview.SelectionSha256),default);
        Assert.Equal(preview.SelectionJson,verified.SelectionJson);
        using var catalog=db.CreateDbContext();
        Assert.Null(catalog.Copies.Single().Sha256);Assert.Null(catalog.Assets.Single().Sha256);
        Assert.Empty(catalog.ProcessingLeases);Assert.Empty(catalog.DerivedAssets);Assert.Single(catalog.Jobs);
    }

    [Fact]
    public async Task VerifyRejectsStaleCatalogRevisionObservationAndCurrentMapping()
    {
        using var db=new Database();var grant=Grant();var options=new LibraryOptions{ReviewSession=grant,ExecutionBackend=ExecutionMode.Windows};
        using var service=new ReadOnlyReview(options,db);
        var copy=await Scan(service,db,grant);var p=await service.SelectCandidate(Request(copy),default);
        var verify=new CatalogCandidateSelectionVerifyRequest(p.SelectionJson,p.SelectionSha256);
        // Renewing the same explicitly authorized folder is allowed without
        // changing the historical complete scan or the exact selection.
        options.ReviewSession=Grant(grant.Folder);
        Assert.Equal(p.SelectionJson,(await service.VerifyCandidateSelection(verify,default)).SelectionJson);
        options.ReviewSession=Grant(@"C:\other\folder");
        await Assert.ThrowsAsync<IOException>(()=>service.VerifyCandidateSelection(verify,default));
        options.ReviewSession=Grant(grant.Folder);
        using(var write=db.CreateDbContext()){write.Titles.Single().Revision++;write.SaveChanges();}
        await Assert.ThrowsAsync<IOException>(()=>service.VerifyCandidateSelection(verify,default));
        using(var write=db.CreateDbContext()){write.Titles.Single().Revision--;write.Copies.Single().ModifiedTicks++;write.SaveChanges();}
        await Assert.ThrowsAsync<IOException>(()=>service.VerifyCandidateSelection(verify,default));
        options.ReviewSession=null;
        await Assert.ThrowsAsync<IOException>(()=>service.SelectCandidate(Request(copy),default));
    }

    [Fact]
    public async Task CachedHdrOrUnqualifiedTracksNeverBecomeApprovedSelection()
    {
        using var db=new Database();var grant=Grant();
        using var service=new ReadOnlyReview(new(){ReviewSession=grant,ExecutionBackend=ExecutionMode.Windows},db);
        var copy=await Scan(service,db,grant,true);
        var request=Request(copy);
        var p=await service.SelectCandidate(request,default);
        Assert.Equal(CatalogCandidateSelectionContract.Blocked,p.Selection.Eligibility);Assert.NotEmpty(p.Selection.Blockers);
        Assert.False(p.Selection.Executable);
        Assert.Throws<InvalidDataException>(()=>CatalogCandidateSelectionContract.ValidateApproved(p.Selection,p.SelectionSha256));
        var tracks=await service.SelectCandidate(request with{Tracks=[new(1,"eng","main")]},default);
        Assert.Equal(CatalogCandidateSelectionContract.Blocked,tracks.Selection.Eligibility);
        await Assert.ThrowsAsync<IOException>(()=>service.SelectCandidate(request with{AssetId=copy.AssetId+1},default));
        await Assert.ThrowsAsync<IOException>(()=>service.SelectCandidate(request with{ExpectedScanId=Guid.NewGuid().ToString("N")},default));
    }

    [Fact]
    public async Task MatchRejectsReboundCommandKnownHashesAndPolicyChanges()
    {
        using var db=new Database();var grant=Grant();
        using var service=new ReadOnlyReview(new(){ReviewSession=grant,ExecutionBackend=ExecutionMode.Windows},db);
        var copy=await Scan(service,db,grant);
        using(var write=db.CreateDbContext()){write.Copies.Single().Sha256=SourceSha;write.Assets.Single().Sha256=SourceSha;write.SaveChanges();}
        var p=await service.SelectCandidate(Request(copy),default);
        var s=p.Selection;var c=Command(s);
        void Match(ReviewedPpsCandidateCommand command,string? root=null)=>CatalogCandidateSelectionContract.Match(s,p.SelectionSha256,command,root??s.NativeRootMappingIdentity!);
        Match(c);
        Assert.Throws<InvalidDataException>(()=>Match(Command(s,new string('e',64))));
        Assert.Throws<InvalidDataException>(()=>Match(c with{Profile=ReviewedPpsCandidateContract.Cpu}));
        Assert.Throws<InvalidDataException>(()=>Match(c with{DtsDurationPolicy=ReviewedPpsCandidateContract.DtsDurationPolicy}));
        Assert.Throws<InvalidDataException>(()=>Match(c with{SourceReview=c.SourceReview with{EditorialClockPolicy=ReviewedPpsCandidateContract.OptionalEditorialClockPolicy}}));
        Assert.Throws<InvalidDataException>(()=>Match(c,new string('e',64)));
        Assert.Throws<InvalidDataException>(()=>Match(c with{SourceReview=c.SourceReview with{Review=c.SourceReview.Review with{SourceAssetId=s.AssetId+1}}}));
        Assert.Throws<InvalidDataException>(()=>Match(c with{SourceReview=c.SourceReview with{Review=c.SourceReview.Review with{
            Source=c.SourceReview.Review.Source with{Observation=c.SourceReview.Review.Source.Observation with{Ticks=ExactTicks+1}}}}}));
        Assert.Throws<InvalidDataException>(()=>Match(c with{SourceReview=c.SourceReview with{Review=c.SourceReview.Review with{
            Tracks=[new(2,"eng","subtitle"),new(1,"eng","main")]}}}));
        Assert.Throws<InvalidDataException>(()=>CatalogCandidateSelectionContract.ReadApproved(Encoding.UTF8.GetBytes(p.SelectionJson+"\n"),p.SelectionSha256));
        Assert.Throws<InvalidDataException>(()=>CatalogCandidateSelectionContract.Match(s with{TitleRevision=s.TitleRevision+1},p.SelectionSha256,c,s.NativeRootMappingIdentity!));
        using(var write=db.CreateDbContext()){write.Assets.Single().Sha256=new string('e',64);write.SaveChanges();}
        var conflict=await service.SelectCandidate(Request(copy),default);Assert.Equal(CatalogCandidateSelectionContract.Blocked,conflict.Selection.Eligibility);
    }

    [Fact]
    public void MappingAndObservationRejectAmbiguousPathsAndRoundedTicks()
    {
        var grant=Grant();
        Assert.Equal(CatalogCandidateSelectionContract.RootMappingIdentity(grant.RootId,"source",grant.Folder),
            CatalogCandidateSelectionContract.RootMappingIdentity(grant.RootId,"source",grant.Folder.ToUpperInvariant()));
        Assert.Throws<InvalidDataException>(()=>CatalogCandidateSelectionContract.RootMappingIdentity(grant.RootId,"source",@"C:\approved\..\other"));
        Assert.Throws<InvalidDataException>(()=>CatalogCandidateSelectionContract.RootMappingIdentity(grant.RootId,"source",@"C:\approved\samples."));
        Assert.Throws<InvalidDataException>(()=>CatalogCandidateSelectionContract.RootMappingIdentity(grant.RootId,"library",grant.Folder));
        Assert.Throws<InvalidDataException>(()=>new CatalogCandidateObservation(100,"0"+ExactTicks,"id").ToFileObservation());
        Assert.Throws<InvalidDataException>(()=>new CatalogCandidateObservation(100,"6.38923456789012345e17","id").ToFileObservation());
    }
    [Fact]
    public async Task FixedLoopbackCurrencyUsesActualMappedCatalogServiceAndRejectsRealChangedTitle()
    {
        using var database=new Database();var grant=Grant();
        var options=new LibraryOptions{ReviewSession=grant,ExecutionBackend=ExecutionMode.Windows};
        var connection=new ReadOnlyConnection(options,database);
        using var service=new ReadOnlyReview(options,database,connection);
        var copy=await Scan(service,database,grant);var approved=await service.SelectCandidate(Request(copy),default);
        var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{Args=[]});
        builder.WebHost.UseKestrelCore();builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));builder.Services.AddRouting();
        builder.Services.AddSingleton(options);builder.Services.AddSingleton(connection);builder.Services.AddSingleton(service);
        await using var app=builder.Build();
        app.Use(async(ctx,next)=>{
            if(ctx.Request.Method!="POST"||ctx.Request.Path!=CatalogCandidateCurrency.VerificationPath){ctx.Response.StatusCode=404;return;}
            try{await next();}catch(IOException){ctx.Response.StatusCode=409;}
        });
        app.MapReadOnlyReview();await app.StartAsync();
        try
        {
            int port=new Uri(app.Urls.Single()).Port;var bytes=Encoding.UTF8.GetBytes(approved.SelectionJson);
            await CatalogCandidateCurrency.VerifyAsync(port,bytes,approved.SelectionSha256);
            using(var db=database.CreateDbContext()){db.Titles.Single().Revision++;db.SaveChanges();}
            await Assert.ThrowsAsync<InvalidDataException>(()=>CatalogCandidateCurrency.VerifyAsync(port,bytes,approved.SelectionSha256));
            using(var db=database.CreateDbContext()){db.Titles.Single().Revision--;db.SaveChanges();}
            await CatalogCandidateCurrency.VerifyAsync(port,bytes,approved.SelectionSha256);
            options.ReviewSession=null;
            await Assert.ThrowsAsync<InvalidDataException>(()=>CatalogCandidateCurrency.VerifyAsync(port,bytes,approved.SelectionSha256));
            using(var db=database.CreateDbContext()){Assert.Empty(db.ProcessingLeases);Assert.Empty(db.DerivedAssets);Assert.Single(db.Jobs);}
        }
        finally{await app.StopAsync();}
    }

}
