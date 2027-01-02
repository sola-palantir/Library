using System.Net;
using System.Text;
using System.Text.Json;
using Library.Execution;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Library.Tests;

public sealed class CatalogCurrencyTests
{
    static string H(char c)=>new(c,64);
    internal static CatalogCandidateSelection SelectionFor(ReviewedPpsCandidateCommand command,string windowsRoot)
    {
        var review=command.SourceReview.Review;string id="review-"+DerivedMedia.Digest(windowsRoot.ToUpperInvariant())[..24];
        return new(1,review.SourceCopyId,review.SourceAssetId,1,2,3,id,review.Source.RelativePath,"source","observed",
            CatalogCandidateObservation.From(review.Source.Observation),review.Source.Sha256,review.Source.Sha256,
            Guid.NewGuid().ToString("N"),CatalogCandidateSelectionContract.RootMappingIdentity(id,"source",windowsRoot),
            command.Profile,review.OriginalLanguages,review.Tracks,true,CatalogCandidateSelectionContract.ProofRequired,[]);
    }
    static CatalogCandidateSelectionPreview Fixture()
    {
        var source=new WorkerSource("source","invented.mkv",new(100,1,"invented-identity"),H('1'));
        var command=new ReviewedPpsCandidateCommand(new(new(source,1,2,["eng"],[new(1,"eng","main")],true),
            ReviewedPpsCandidateContract.SourceAlgorithm),H('2'),Guid.NewGuid().ToString("N"),"stage",ReviewedPpsCandidateContract.Cpu,true);
        return CatalogCandidateSelectionContract.Preview(SelectionFor(command,@"C:\Invented\Catalog"));
    }
    internal sealed class LoopbackCatalog : IAsyncDisposable
    {
        readonly WebApplication app;
        public int Port{get;}
        public volatile string Mode="correct";
        public int Calls,Redirects;
        LoopbackCatalog(WebApplication app,int port){this.app=app;Port=port;}
        internal static async Task<LoopbackCatalog> OpenAsync(CatalogCandidateSelectionPreview preview)
        {
            var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{Args=[]});
            builder.WebHost.UseKestrelCore();builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
            builder.Services.AddRouting();var app=builder.Build();LoopbackCatalog? server=null;
            app.MapPost(CatalogCandidateCurrency.VerificationPath,async (HttpContext ctx)=>{
                Interlocked.Increment(ref server!.Calls);
                using var body=new StreamReader(ctx.Request.Body,Encoding.UTF8);
                var expected=new CatalogCandidateSelectionVerifyRequest(preview.SelectionJson,preview.SelectionSha256);
                if(await body.ReadToEndAsync()!=ExecutionContract.Serialize(expected)){ctx.Response.StatusCode=400;return;}
                ctx.Response.ContentType="application/json";
                switch(server.Mode)
                {
                    case "stale":ctx.Response.StatusCode=409;return;
                    case "redirect":ctx.Response.StatusCode=307;ctx.Response.Headers.Location="/unexpected";return;
                    case "malformed":await ctx.Response.WriteAsync("{broken");return;
                    case "oversize":await ctx.Response.WriteAsync(new string('x',4*CatalogCandidateSelectionContract.MaximumBytes+5000));return;
                    case "wrong-digest":await ctx.Response.WriteAsync(ExecutionContract.Serialize(preview with{SelectionSha256=H('e')}));return;
                    case "wrong-json":await ctx.Response.WriteAsync(ExecutionContract.Serialize(preview with{SelectionJson=preview.SelectionJson+" "}));return;
                    case "wrong-object":await ctx.Response.WriteAsync(ExecutionContract.Serialize(preview with{Selection=preview.Selection with{TitleRevision=77}}));return;
                    default:await ctx.Response.WriteAsync(ExecutionContract.Serialize(preview));return;
                }
            });
            app.MapPost("/unexpected",()=>{Interlocked.Increment(ref server!.Redirects);return Results.Ok(preview);});
            await app.StartAsync();
            server=new LoopbackCatalog(app,new Uri(app.Urls.Single()).Port);return server;
        }
        public async ValueTask DisposeAsync(){await app.StopAsync();await app.DisposeAsync();}
    }

    [Fact]
    public async Task FixedLoopbackVerificationRequiresExactCanonicalSelectionAndNeverFollowsRedirect()
    {
        var preview=Fixture();await using var catalog=await LoopbackCatalog.OpenAsync(preview);
        var bytes=Encoding.UTF8.GetBytes(preview.SelectionJson);
        await CatalogCandidateCurrency.VerifyAsync(catalog.Port,bytes,preview.SelectionSha256);
        foreach(string mode in new[]{"stale","redirect","malformed","oversize","wrong-digest","wrong-json","wrong-object"})
        {
            catalog.Mode=mode;
            var error=await Record.ExceptionAsync(()=>CatalogCandidateCurrency.VerifyAsync(catalog.Port,bytes,preview.SelectionSha256));
            Assert.True(error is IOException or InvalidDataException,"Expected currency refusal for "+mode+": "+error);
        }
        Assert.Equal(8,catalog.Calls);Assert.Equal(0,catalog.Redirects);
        await Assert.ThrowsAsync<InvalidDataException>(()=>CatalogCandidateCurrency.VerifyAsync(catalog.Port,bytes,H('e')));
        Assert.Equal(8,catalog.Calls);
    }
    [Theory]
    [InlineData(null)] [InlineData("http://127.0.0.1:5088")] [InlineData("05088")]
    [InlineData("+5088")] [InlineData("5088 ")] [InlineData("80")] [InlineData("65536")] [InlineData("5192")]
    public void PortMustBeExactRetainedDistinctNumericLoopbackPort(string? port)=>
        Assert.Throws<InvalidDataException>(()=>CatalogCandidateCurrency.ParsePort(port,5192));
}
