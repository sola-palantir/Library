using System.Net;
using Library.Api;
using Library.Companion;
using Library.Execution;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

internal static partial class NativeReceiptQualification
{
    // Only called after the existing harness created and proved its exact
    // fresh invented source. This is the real catalog service and route with
    // a persistent disposable catalog/active review session, not a mock
    // successful response or ordinary installed catalog import.
    private sealed class GeneratedCatalogCurrencyFixture : IDisposable
    {
        sealed class Factory(string path):IDbContextFactory<Catalog>
        {
            public Catalog CreateDbContext()=>new(new DbContextOptionsBuilder<Catalog>().UseSqlite("Data Source="+path+";Pooling=False").Options);
        }
        readonly WebApplication app;
        readonly ReadOnlyReview service;
        readonly DateTimeOffset expires;
        public CatalogCandidateSelectionPreview Preview {get;}
        GeneratedCatalogCurrencyFixture(WebApplication app,ReadOnlyReview service,DateTimeOffset expires,CatalogCandidateSelectionPreview preview)
        {this.app=app;this.service=service;this.expires=expires;Preview=preview;}
        public static async Task<GeneratedCatalogCurrencyFixture> OpenAsync(string inputParent,string source,string tools,int port,
            ReviewedPpsCandidateCommand command)
        {
            Require(Path.GetDirectoryName(Path.GetDirectoryName(source))==inputParent&&Path.GetFileName(source)=="source"&&
                command.SourceReview.Review.Source.RelativePath=="invented.mkv", "Exact generated source fixture required for catalog scan.");
            string data=Path.Combine(inputParent,"catalog-currency-fixture");
            Require(!Directory.Exists(data),"Fresh isolated generated catalog fixture required.");Directory.CreateDirectory(data);
            var factory=new Factory(Path.Combine(data,"catalog.sqlite"));
            using(var db=factory.CreateDbContext())
            {
                CatalogSchema.Initialize(db);
                if(!db.Settings.Any()){db.Settings.Add(new Setting());db.SaveChanges();}
            }
            DateTimeOffset now=DateTimeOffset.UtcNow;var expires=now.AddMinutes(10);
            var grant=new ReviewSessionOptions(Id(),source,$"http://127.0.0.1:{port}",new string('a',64),now,expires);
            grant.Validate();
            var options=new LibraryOptions{ExecutionBackend=ExecutionMode.Windows,ReviewSession=grant,DataPath=data};
            var connection=new ReadOnlyConnection(options,factory);
            var service=new ReadOnlyReview(options,factory,connection);
            WebApplication? app=null;
            try
            {
                await service.Poll(default);await service.Queue(source,default);
                var scan=await service.Poll(default)??throw new IOException("Exact generated read-only scan not queued.");
                // Use actual pinned native ffprobe and file observation rather
                // than fabricated selection metadata; catalog Accept creates
                // the actual completed scan/copy/title revision.
                var result=await new ReadOnlyScanner(source,tools).Scan(scan,CancellationToken.None);
                Require(result.Files.Length==1&&result.Files[0].RelativePath=="invented.mkv"&&
                    result.Files[0].Observation==command.SourceReview.Review.Source.Observation,"Generated catalog scan differs from independent native proof.");
                await service.Accept(result,default);
                var review=command.SourceReview.Review;
                long copyId,assetId;string scanId;
                using(var db=factory.CreateDbContext())
                {
                    var copy=db.Copies.AsNoTracking().Single();copyId=copy.Id;assetId=copy.AssetId;scanId=copy.ScanId!;
                    Require(copyId==review.SourceCopyId&&assetId==review.SourceAssetId&&scanId==scan.Id,
                        "Generated catalog scan does not match independently established source IDs.");
                }
                var preview=await service.SelectCandidate(new(copyId,assetId,command.Profile,review.OriginalLanguages,review.Tracks,true,scanId),default);
                CatalogCandidateSelectionContract.Match(preview.Selection,preview.SelectionSha256,command,
                    CatalogCandidateSelectionContract.RootMappingIdentity(grant.RootId,"source",source));
                var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{Args=[]});
                builder.WebHost.UseKestrelCore();builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,port));builder.Services.AddRouting();
                builder.Services.AddSingleton(options);builder.Services.AddSingleton<IDbContextFactory<Catalog>>(factory);
                builder.Services.AddSingleton(connection);builder.Services.AddSingleton(service);
                app=builder.Build();
                app.Use(async(ctx,next)=>{
                    bool verify=ctx.Request.Method=="POST"&&ctx.Request.Path==CatalogCandidateCurrency.VerificationPath;
                    bool ordinaryRead=ctx.Request.Method=="GET"&&(ctx.Request.Path=="/api/deployment/readiness"||
                        ctx.Request.Path=="/api/settings");
                    if(!verify&&!ordinaryRead){ctx.Response.StatusCode=404;return;}
                    try{await next();}
                    catch(Exception error)when(error is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
                    {ctx.Response.StatusCode=409;}
                });
                app.MapReadOnlyReview();
                // These actual catalog-only observations let the installed
                // rehearsal verify the ordinary service remains unchanged.
                // No other deployment/catalog route is admitted.
                app.MapGet("/api/deployment/readiness",async ()=>
                {
                    using var db=factory.CreateDbContext();return await Deployment.Readiness(db,options);
                });
                app.MapGet("/api/settings",async ()=>
                {
                    using var db=factory.CreateDbContext();return new {preferences=await db.Settings.SingleAsync(),
                        roots=options.Roots.Select(r=>new {r.Id,r.Label,r.ContainerPath,r.WindowsPath,r.Role,online=false})};
                });
                await app.StartAsync();
                await CatalogCandidateCurrency.VerifyAsync(port,Utf8.GetBytes(preview.SelectionJson),preview.SelectionSha256);
                return new(app,service,expires,preview);
            }
            catch
            {
                if(app is not null)await app.DisposeAsync();service.Dispose();throw;
            }
        }
        public void WaitForStop()
        {
            Require(Console.IsInputRedirected,"Generated catalog fixture requires private redirected stop input.");
            var remaining=expires-DateTimeOffset.UtcNow;
            if(remaining<=TimeSpan.Zero)return;
            using var deadline=new CancellationTokenSource(remaining);
            var byteBuffer=new byte[1];using var input=Console.OpenStandardInput();
            try
            {
                // No commands except stop/EOF; refuse arbitrary data and
                // always terminate at the existing ten-minute grant limit.
                foreach(byte expected in "stop\n"u8)
                {
                    // The native console pipe may not support cancellation
                    // of an already-blocked read. Bound the wait separately.
                    var read=input.ReadAsync(byteBuffer,deadline.Token).AsTask();
                    if(Task.WhenAny(read,Task.Delay(Timeout.InfiniteTimeSpan,deadline.Token)).GetAwaiter().GetResult()!=read||
                        read.GetAwaiter().GetResult()==0||byteBuffer[0]!=expected)break;
                }
            }
            catch(OperationCanceledException)when(deadline.IsCancellationRequested){}
        }
        public void Dispose()
        {
            try{app.StopAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();}
            finally{app.DisposeAsync().AsTask().GetAwaiter().GetResult();service.Dispose();}
        }
    }
}
