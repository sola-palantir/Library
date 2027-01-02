using Library.Execution;

namespace Library.Api;

// An admitted recovery instance is intentionally not a catalog instance. It
// never installs catalog/EF, integration, deployment, media, update or runner
// services, and has an independent exact request allowlist.
internal static class RecoveryWorkspaceHost
{
    // The installed supervisor supplies only this fixed environment. Do not
    // invoke the ordinary configuration loader or discover optional JSON,
    // user secrets, environment config providers or default Kestrel endpoints.
    internal static WebApplicationBuilder CreateSupervisedBuilder(string url,Func<string,string?> environment,bool fullTitle=false)
    {
        string scope=fullTitle?"CandidateFullTitle":"CandidateRecovery";
        string option=fullTitle?"CandidateFullTitleScope":"CandidateRecoveryScope";
        if(environment("ASPNETCORE_ENVIRONMENT")!=scope||
            environment("Library__CandidateQueueFixture")!="true"||
            environment("Library__"+option)!="true"||
            fullTitle&&environment("Library__CandidateRecoveryScope") is not (null or "" or "false")||
            environment("Library__ExecutionBackend")!=ExecutionMode.Windows)
            throw new InvalidOperationException("Supervised workspace requires exact isolated environment.");
        if(!Uri.TryCreate(url,UriKind.Absolute,out var address)||address.Scheme!="http"||
            address.Host!="127.0.0.1"||address.Port is <=0 or >65535||url!=$"http://127.0.0.1:{address.Port}")
            throw new InvalidOperationException("Supervised recovery requires exact loopback URL.");
        int? catalogPort=fullTitle?CatalogCandidateCurrency.ParsePort(environment(CatalogCandidateCurrency.PortEnvironment),address.Port):null;
        if(!fullTitle&&environment(CatalogCandidateCurrency.PortEnvironment) is not (null or ""))
            throw new InvalidOperationException("Recovery cannot inherit installed candidate catalog binding.");
        var data=environment("Library__DataPath");
        var plan=environment("Library__CandidateManagedPlanPath");
        var sha=environment("Library__CandidateManagedPlanSha256");
        if(string.IsNullOrWhiteSpace(data)||string.IsNullOrWhiteSpace(plan)||string.IsNullOrWhiteSpace(sha))
            throw new InvalidOperationException("Supervised recovery requires exact approved plan settings.");
        var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{
            Args=[],EnvironmentName=scope,ContentRootPath=AppContext.BaseDirectory,
            WebRootPath="wwwroot",ApplicationName=typeof(RecoveryWorkspaceHost).Assembly.GetName().Name
        });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{
            ["urls"]=url,
            ["Library:CandidateQueueFixture"]="true",
            ["Library:"+option]="true",
            ["Library:ExecutionBackend"]=ExecutionMode.Windows,
            ["Library:DataPath"]=data,
            ["Library:CandidateManagedPlanPath"]=plan,
            ["Library:CandidateManagedPlanSha256"]=sha,
            ["AllowedHosts"]="127.0.0.1"
        });
        if(catalogPort is {} approvedPort)builder.Configuration[CatalogCandidateCurrency.PortConfiguration]=approvedPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        builder.WebHost.UseKestrelCore();
        // Empty builder deliberately omits the default application services.
        // Register only the endpoint routing needed by this dedicated host;
        // do not switch to the ordinary builder or load catalog services.
        builder.Services.AddRouting();
        return builder;
    }

    internal static bool Allows(string method,string path,bool fullTitle=false)
    {
        if(method is "GET" or "HEAD")
            return path is "/" or "/index.html" or "/api/health" or "/api/execution" or "/api/native-candidates" ||
                path.StartsWith("/assets/",StringComparison.Ordinal)&&
                path.Length>8&&path.Length<=256&&path[8..].All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.');
        if(method!="POST")return false;
        var parts=path.Split('/');
        return parts.Length==5&&parts[0]==""&&parts[1]=="api"&&parts[2]=="native-candidates"&&
            parts[3].Length==32&&parts[3].All(c=>char.IsAsciiHexDigitLower(c))&&Guid.TryParseExact(parts[3],"N",out _)&&
            (parts[4]=="control"||parts[4]==(fullTitle?"start":"recover"));
    }

    // EOF, one exact bounded stop line, or malformed transport all stop the
    // supervised instance conservatively. No arbitrary commands are accepted.
    internal static async Task WaitForSupervisorAsync(Stream input,Action stop,CancellationToken ct)
    {
        var bytes=new byte[1];int count=0;
        try
        {
            while(count<6)
            {
                int got=await input.ReadAsync(bytes,ct);
                if(got==0||bytes[0]==(byte)'\n')break;
                count++;
            }
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){return;}
        catch(IOException){/* private supervisor transport closed */}
        finally{if(!ct.IsCancellationRequested)stop();}
    }

    internal static async Task RunAsync(WebApplicationBuilder builder,CandidateQueueFixture accepted,bool supervised,Func<Stream>? testSupervisorInput=null,bool fullTitle=false,
        Func<Action,CancellationToken,Task>? candidateStopWatch=null)
    {
        if((fullTitle?!supervised||!accepted.IsManagedFullTitle||candidateStopWatch is null||testSupervisorInput is not null:
                !accepted.IsRecovery||candidateStopWatch is not null)||testSupervisorInput is not null&&!supervised)
            throw new InvalidOperationException("Supervised workspace requires exact admitted scope.");
        var app=builder.Build();
        app.Lifetime.ApplicationStopping.Register(accepted.Stop);
        app.Use(async(context,next)=>
        {
            context.Response.Headers["X-Content-Type-Options"]="nosniff";
            context.Response.Headers["Referrer-Policy"]="no-referrer";
            context.Response.Headers["Content-Security-Policy"]="default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'";
            context.Response.Headers.CacheControl="no-store";
            if(!CandidateQueueFixture.Local(context))
            {context.Response.StatusCode=403;return;}
            if(!Allows(context.Request.Method,context.Request.Path.Value??"",fullTitle))
            {context.Response.StatusCode=404;return;}
            if(context.Request.Method=="POST"&&!context.Request.HasJsonContentType())
            {context.Response.StatusCode=415;return;}
            try{await next();}
            catch(Exception e) when(e is IOException or InvalidDataException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
            {
                if(context.Response.HasStarted)throw;
                context.Response.StatusCode=409;
                await context.Response.WriteAsJsonAsync(new{category=fullTitle?"candidate-state-refused":"recovery-state-refused"});
            }
        });
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.MapGet("/api/health",()=>new{status="ok",version=ReleaseInfo.Version});
        app.MapGet("/api/execution",()=>new{
            backend=ExecutionMode.Windows,workspaceMode=fullTitle?"candidate":"recovery",candidateQueueEnabled=true,
            workerConnected=false,localExecution=false,mediaTransfer=false,
            message=fullTitle?"Isolated approved strict full-title candidate only; no catalog, recovery or routine processing.":
                "Isolated approved staging recovery only; no catalog or routine processing."
        });
        app.MapCandidateQueueFixture(accepted);
        // Only packaged application root and direct static asset paths are
        // allowed through middleware. There is no generic catalog SPA route.
        app.MapFallbackToFile("index.html");
        if(supervised)
        {
            // Manager owns redirected stdin and child lifetime. A dead or
            // closed supervisor stops this API even if the browser stays open.
            app.Lifetime.ApplicationStarted.Register(()=>
                _=Task.Run(async()=>{
                    if(fullTitle)
                        await candidateStopWatch!(app.Lifetime.StopApplication,app.Lifetime.ApplicationStopping);
                    else
                    {
                        using var input=(testSupervisorInput??Console.OpenStandardInput)();
                        await WaitForSupervisorAsync(input,app.Lifetime.StopApplication,app.Lifetime.ApplicationStopping);
                    }
                }));
        }
        await app.RunAsync();
    }
}
