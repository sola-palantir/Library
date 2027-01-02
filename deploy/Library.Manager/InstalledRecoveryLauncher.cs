using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using Library.Execution;

namespace Library.Manager;

// Optional installed foreground recovery workspace. No Docker operation,
// normal queue/catalog binding, worker service, generic command, automatic
// retry, or archive/pairing authority. The installation's normal exclusive
// Manager lease remains held across the entire private Job Object lifetime.
internal static class InstalledRecoveryLauncher
{
    internal const string Prefix="recovery-workspace/";
    internal const string Api="recovery-workspace/api/Library.Api.exe";
    internal const string Manager="recovery-workspace/manager/Library.Manager.exe";
    internal const string Companion="recovery-workspace/companion/Library.Companion.exe";
    internal static void Require(bool value,string message)
    {if(!value)throw new InvalidDataException("Installed recovery workspace refused: "+message+".");}
    internal static string D<T>(T value)=>NativeReceiptRoundtrip.Digest(value);
    internal static string Lexical(string root,string relative)=>Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar));
    internal static bool Disjoint(string a,string b)=>!ManagedCandidateAppPlanContract.SameOrUnder(a,b)&&!ManagedCandidateAppPlanContract.SameOrUnder(b,a);

    internal static void ValidateBinding(Installation installation,Release release,Manifest manifest,string home,
        string planPath,ManagedRecoveryPlan plan,int port,DateTimeOffset now)
    {
        Require(port is >=1024 and <=65535&&port!=installation.Port,"explicit distinct loopback port required");
        Require(manifest.RecoveryWorkspace==Bundle.RecoveryWorkspaceCapability&&manifest.SourceCommit==plan.InstallationCommit&&
            manifest.SourceTree==plan.InstallationTree&&manifest.Version==release.Version&&manifest.CatalogSchema==release.Schema&&
            manifest.ImageId==release.ImageId,"exact current retained release capability and provenance required");
        Require(ManagedRecoveryPlanContract.Remaining(plan,now)>TimeSpan.Zero,"current independent recovery approval required");
        string root=Lexical(home,release.Directory),parent=Path.GetDirectoryName(planPath)!;
        Require(Path.GetFileName(planPath)==ManagedRecoveryPlanContract.PlanName&&
            parent!=home&&Disjoint(parent,home)&&plan.InvocationPath==Path.Combine(parent,ManagedRecoveryPlanContract.InvocationName),
            "separate external approved recovery parent required");
        var manager=manifest.Files.SingleOrDefault(a=>a.Path==Manager);
        var companion=manifest.Files.SingleOrDefault(a=>a.Path==Companion);
        var api=manifest.Files.SingleOrDefault(a=>a.Path==Api);
        Require(manager is not null&&companion is not null&&api is not null&&
            plan.ManagerExecutable==Lexical(root,Manager)&&plan.CompanionExecutable==Lexical(root,Companion)&&
            plan.ManagerSha256==manager.Sha256&&plan.CompanionSha256==companion.Sha256,
            "exact installed recovery package apphosts required");
    }

    static Dictionary<string,string> EnvironmentFor(string parent,string planPath,string planSha,string runtime,bool fullTitle=false,int? catalogPort=null)
    {
        // Build from nothing, never inherit ASPNETCORE_URLS, user config,
        // startup hooks, .NET resolution variables or tool/credential env.
        string windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Require(!string.IsNullOrWhiteSpace(windows)&&!string.IsNullOrWhiteSpace(profile),"local OS profile unavailable");
        var env=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){
            ["SystemRoot"]=windows,["WINDIR"]=windows,["PATH"]=Path.Combine(windows,"System32")+";"+windows,
            ["USERPROFILE"]=profile,["TEMP"]=runtime,["TMP"]=runtime,
            ["DOTNET_BUNDLE_EXTRACT_BASE_DIR"]=runtime,["DOTNET_CLI_TELEMETRY_OPTOUT"]="1",
            ["DOTNET_GENERATE_ASPNET_CERTIFICATE"]="false",["ASPNETCORE_ENVIRONMENT"]="CandidateRecovery",
            ["Library__CandidateQueueFixture"]="true",["Library__CandidateRecoveryScope"]="true",
            ["Library__ExecutionBackend"]="windows-worker",["Library__DataPath"]=Path.Combine(parent,"catalog"),
            ["Library__CandidateManagedPlanPath"]=planPath,["Library__CandidateManagedPlanSha256"]=planSha};
        if(fullTitle)
        {
            env["ASPNETCORE_ENVIRONMENT"]="CandidateFullTitle";
            env.Remove("Library__CandidateRecoveryScope");
            env["Library__CandidateFullTitleScope"]="true";
            Require(catalogPort is >=1024 and <=65535,"exact installed catalog port required");
            env[CatalogCandidateCurrency.PortEnvironment]=catalogPort!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return env;
    }
    static void ProbeFreePort(int port)
    {
        // Refuse an occupied loopback endpoint before any API launch. The
        // child must independently bind exactly this endpoint; no fallback.
        var test=new TcpListener(IPAddress.Loopback,port);
        try{test.Server.ExclusiveAddressUse=true;test.Start();}
        catch(SocketException){throw new IOException("Recovery workspace loopback port unavailable.");}
        finally{test.Stop();}
    }

    static async Task ObserveOperatorInput(TaskCompletionSource<bool> stop)
    {
        if(!Console.IsInputRedirected)return;
        try
        {
            using var input=Console.OpenStandardInput();byte[] bytes=new byte[1];var line=new List<byte>(6);
            while(line.Count<=6)
            {
                if(await input.ReadAsync(bytes)==0||bytes[0]==10){stop.TrySetResult(true);return;}
                line.Add(bytes[0]);
                // A different or overlong line is never a command. Stop
                // conservatively rather than interpreting arbitrary input.
                if(!"stop\r"u8.StartsWith(CollectionsMarshal.AsSpan(line)))
                {stop.TrySetResult(true);return;}
            }
        }
        catch(IOException){}
        finally{stop.TrySetResult(true);}
    }
    static async Task<bool> Ready(RecoveryContainedProcess child,int port,string planSha,Task stop,DateTimeOffset approvalExpiry,ManagedCandidateAppPlan? candidatePlan=null)
    {
        using var http=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(2),
            BaseAddress=new Uri($"http://127.0.0.1:{port}/")};
        var end=DateTimeOffset.UtcNow.AddSeconds(30);
        while(DateTimeOffset.UtcNow<end&&DateTimeOffset.UtcNow<approvalExpiry&&!stop.IsCompleted&&!child.Exited)
        {
            try
            {
                if(!OwnLoopbackListener(port,child.ProcessId)){await Task.WhenAny(Task.Delay(250),stop);continue;}
                using var readDeadline=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                using var response=await http.GetAsync("api/native-candidates",HttpCompletionOption.ResponseHeadersRead,readDeadline.Token);
                if(response.IsSuccessStatusCode&&response.Content.Headers.ContentLength is not > (2<<20))
                {
                    using var stream=await response.Content.ReadAsStreamAsync(readDeadline.Token);using var bounded=new MemoryStream();
                    byte[] buffer=new byte[8192];
                    while(bounded.Length<=2<<20)
                    {
                        int n=await stream.ReadAsync(buffer,readDeadline.Token);
                        if(n==0)break;bounded.Write(buffer,0,n);
                    }
                    if(bounded.Length<=2<<20)
                    {
                        using var doc=JsonDocument.Parse(bounded.ToArray());
                        var root=doc.RootElement;
                        bool exact=candidatePlan is null
                            ?root.GetProperty("mode").GetString()=="managed-recovery"&&
                                root.GetProperty("recovery").GetProperty("recoveryPlanSha256").GetString()==planSha
                            :CandidateReady(root,planSha,candidatePlan);
                        if(exact&&!child.Exited&&OwnLoopbackListener(port,child.ProcessId))return true;
                    }
                }
            }
            catch(Exception error) when(error is HttpRequestException or IOException or JsonException or InvalidOperationException or
                KeyNotFoundException or OperationCanceledException){}
            await Task.WhenAny(Task.Delay(250),stop);
        }
        return false;
    }

    // Independent readiness admission, not a successful candidate result.
    // The installed child must expose only the single exact approved strict
    // full-title job, not a generated queue/normal catalog or another plan.
    internal static bool CandidateReady(JsonElement root,string planSha,ManagedCandidateAppPlan plan)
    {
        if(!ManagedCandidateAppPlanContract.IsFullTitle(plan)||root.GetProperty("mode").GetString()!="managed-native"||
            root.GetProperty("scope").GetString()!=ManagedCandidateAppPlanContract.FullTitleScope||
            root.GetProperty("approvedPlanSha256").GetString()!=planSha||plan.CatalogSelectionSha256 is null||
            !root.TryGetProperty("catalogSelectionSha256",out var selection)||selection.GetString()!=plan.CatalogSelectionSha256)return false;
        var jobs=root.GetProperty("jobs");
        if(jobs.ValueKind!=JsonValueKind.Array||jobs.GetArrayLength()!=1)return false;
        var job=jobs[0];
        return job.GetProperty("jobId").GetString()==plan.Command.JobId&&
            job.GetProperty("commandSha256").GetString()==plan.CommandSha256&&
            job.GetProperty("sourceProofSha256").GetString()==plan.Command.SourceProofSha256&&
            job.GetProperty("sourceSha256").GetString()==plan.Command.SourceReview.Review.Source.Sha256&&
            job.GetProperty("profile").GetString()==plan.Command.Profile&&
            job.GetProperty("launchAllowed").GetBoolean()&&
            job.GetProperty("snapshot").GetProperty("state").GetProperty("status").GetString()=="queued";
    }

    internal static bool OwnLoopbackListener(int port,int pid)
    {
        // Verify actual Windows IPv4 LISTEN owner, not a response from an
        // unrelated process that won the loopback port race. No network probe
        // outside the exact local approved port.
        if(!OperatingSystem.IsWindows())return false;
        int size=0;uint status=GetExtendedTcpTable(IntPtr.Zero,ref size,false,2,3,0);
        if(status!=122||size<4||size>4*1024*1024)return false;
        IntPtr buffer=Marshal.AllocHGlobal(size);
        try
        {
            if(GetExtendedTcpTable(buffer,ref size,false,2,3,0)!=0)return false;
            int count=Marshal.ReadInt32(buffer);
            if(count<0||count>(size-4)/24)return false;
            int matches=0;
            for(int i=0;i<count;i++)
            {
                int offset=4+i*24;
                int state=Marshal.ReadInt32(buffer,offset);
                uint address=unchecked((uint)Marshal.ReadInt32(buffer,offset+4));
                ushort raw=unchecked((ushort)Marshal.ReadInt32(buffer,offset+8));
                int local=unchecked((ushort)IPAddress.NetworkToHostOrder(unchecked((short)raw)));
                if(state!=2||local!=port)continue;
                int owner=Marshal.ReadInt32(buffer,offset+20);
                if(address!=0x0100007f||owner!=pid)return false;
                matches++;
            }
            return matches==1;
        }
        finally{Marshal.FreeHGlobal(buffer);}
    }
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(IntPtr table,ref int size,[MarshalAs(UnmanagedType.Bool)]bool order,int addressFamily,int tableClass,uint reserved);

    // Pin only reviewed metadata directories/files; never open or hash the
    // historical media or candidate here. Native Companion independently
    // recomputes all preservation evidence before staging completion.
    static string[] HistoricalDirectories(ManagedRecoveryPlan plan,FileStream invocation)
    {
        invocation.Position=0;
        Require(invocation.Length is >0 and <=ManagedRecoveryPlanContract.MaxInvocationBytes,"bounded invocation");
        using var doc=JsonDocument.Parse(invocation,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=64});
        var body=doc.RootElement;var cfg=body.GetProperty("configuration");
        var result=cfg.GetProperty("roots").EnumerateArray().Select(x=>x.GetProperty("path").GetString()!).ToList();
        result.Add(cfg.GetProperty("stateRoot").GetString()!);result.Add(body.GetProperty("toolsRoot").GetString()!);
        result.Add(Path.GetDirectoryName(body.GetProperty("review").GetProperty("recoveryReview").GetProperty("historicalInvocationPath").GetString()!)!);
        invocation.Position=0;return result.ToArray();
    }

    public static int Run(string home,string planPath,string planSha,int port)
    {
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)throw new PlatformNotSupportedException("Windows x64 foreground recovery required.");
        // Pin the physical installation namespace before the existing
        // maintenance lock is opened. Never create/adopt a lock, installation
        // or update state from a malformed/foreign path.
        using var pinned=new RecoveryPinnedNamespace();
        home=ManagedCandidateAppPlanContract.Absolute(home);
        var homePin=pinned.PinDirectory(home);
        using var store=new StateStore(home,requireExistingLease:true);
        var leaseIdentity=pinned.AssertLease(homePin,store.HeldLease);
        var installed=store.Read()??throw new IOException("No installed release.");
        Require(installed.Phase=="Ready","current Ready installed release required");
        Require(port is >=1024 and <=65535&&port!=store.Installation.Port,"explicit distinct loopback port required");
        string releaseRoot=Lexical(store.Home,installed.Candidate.Directory);
        planPath=ManagedCandidateAppPlanContract.Absolute(planPath);
        string parent=Path.GetDirectoryName(planPath)!;
        var parentPin=pinned.PinDirectory(parent);
        Require(!RecoveryPinnedNamespace.Under(parentPin.Physical,homePin.Physical)&&
            !RecoveryPinnedNamespace.Under(homePin.Physical,parentPin.Physical),"external recovery workspace overlaps installation");
        pinned.PinFile(Path.Combine(releaseRoot,"release.json"),installed.Candidate.ManifestSha256);
        var manifest=Bundle.Read(releaseRoot,installed.Candidate.ManifestSha256);
        Require(manifest.RecoveryWorkspace==Bundle.RecoveryWorkspaceCapability,"installed release does not carry recovery workspace");
        pinned.PinFile(planPath,planSha);
        var plan=ManagedRecoveryPlanContract.ReadApproved(planPath,planSha);
        var invocation=pinned.PinFile(plan.InvocationPath,plan.InvocationBytesSha256);
        ValidateBinding(store.Installation,installed.Candidate,manifest,store.Home,planPath,plan,port,DateTimeOffset.UtcNow);
        // Only the installed current single-file recovery Manager is an
        // operator entry point. A downloaded/legacy multi-file manager or
        // stale retained release cannot authorize this launch.
        Require(ReleaseInfo.Version==manifest.Version&&Environment.ProcessPath==plan.ManagerExecutable,
            "launch from the exact current installed recovery Manager apphost");
        string[] historical;
        // Never retain the historical stage/state directory sharing handles
        // across native execution: its own approved atomic publication/journal
        // transitions must remain possible. The native worker re-pins them.
        using(var historicalScope=new RecoveryPinnedNamespace())
        {
            historical=HistoricalDirectories(plan,invocation).Select(x=>historicalScope.PinDirectory(x).Physical).ToArray();
            foreach(var item in historical)
                Require(!RecoveryPinnedNamespace.Under(item,homePin.Physical)&&
                    !RecoveryPinnedNamespace.Under(homePin.Physical,item)&&
                    !RecoveryPinnedNamespace.Under(item,parentPin.Physical)&&
                    !RecoveryPinnedNamespace.Under(parentPin.Physical,item),"historical namespace overlaps installation or recovery controller");
        }
        Require(pinned.Names(parentPin).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{ManagedRecoveryPlanContract.PlanName,ManagedRecoveryPlanContract.InvocationName}),
            "fresh exact recovery parent required; prior attempts are never reopened");
        string workspace=Lexical(releaseRoot,Prefix.TrimEnd('/'));
        var artifacts=manifest.Files.Where(x=>x.Path.StartsWith(Prefix,StringComparison.Ordinal))
            .Select(x=>x with {Path=x.Path[Prefix.Length..]}).ToArray();
        pinned.PinInventory(workspace,artifacts);
        Require(D(ManagedRecoveryPlanContract.ReadApproved(planPath,planSha))==D(plan),"approved plan changed");
        return RunContainedWorkspace(pinned,homePin,parentPin,store,leaseIdentity,releaseRoot,workspace,artifacts,
            historical,parent,planPath,planSha,port,plan.ApprovedUntilUtc,
            ()=>Require(pinned.Names(parentPin).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{ManagedRecoveryPlanContract.PlanName,ManagedRecoveryPlanContract.InvocationName}),
                "fresh recovery parent changed before launch"));
    }

    // Shared foreground containment only. Each entry point has independently
    // established its own exact plan, physical roots and immutable apphosts.
    // The existing recovery path retains its mode, message, budget and stop.
    internal static int RunContainedWorkspace(RecoveryPinnedNamespace pinned,RecoveryPinnedNamespace.DirectoryPin homePin,
        RecoveryPinnedNamespace.DirectoryPin parentPin,StateStore store,RecoveryPinnedNamespace.Identity leaseIdentity,
        string releaseRoot,string workspace,Artifact[] artifacts,string[] historical,string parent,string planPath,
        string planSha,int port,DateTimeOffset approvalExpiry,Action assertFresh,ManagedCandidateAppPlan? candidatePlan=null,CandidateSupervisorStartup? candidateStartup=null,Action<string>? onReady=null,Func<bool>? operatorStop=null)
    {
        bool fullTitle=candidatePlan is not null;
        Require(fullTitle==(candidateStartup is not null),"exact installed candidate supervisor context required");
        string label=fullTitle?"candidate":"recovery";
        // Use a unique private runtime extraction directory, never a shared
        // .NET bundle cache or the historical/controller/installation roots.
        string runtimeParent=Path.GetDirectoryName(parent)!;
        var temp=pinned.PinDirectory(runtimeParent);
        string runtime=Path.Combine(runtimeParent,"library-recovery-runtime-"+Guid.NewGuid().ToString("N"));
        string runtimePhysical=temp.Physical.TrimEnd('\\')+"\\"+Path.GetFileName(runtime);
        Require(new[]{homePin.Physical,parentPin.Physical}.Concat(historical).All(x=>!RecoveryPinnedNamespace.Under(runtimePhysical,x)&&
            !RecoveryPinnedNamespace.Under(x,runtimePhysical)),"runtime extraction overlaps reviewed roots");
        pinned.CreateFreshDirectory(temp,Path.GetFileName(runtime));
        // The extraction subtree itself is intentionally mutable and not
        // pinned for the whole run. Keep its already-held physical parent,
        // verify fresh identity/emptiness in a transient scope, and let the
        // private .NET apphost create its own cache beneath the exact root.
        using(var extractionScope=new RecoveryPinnedNamespace())
        {
            var runtimePin=extractionScope.PinDirectory(runtime);
            Require(runtimePin.Physical==runtimePhysical&&extractionScope.Names(runtimePin).Length==0,"fresh runtime extraction directory required");
        }
        ProbeFreePort(port);
        pinned.PinInventory(workspace,artifacts);pinned.AssertAll(rehash:true);
        Require(pinned.AssertLease(homePin,store.HeldLease)==leaseIdentity,"installation maintenance lease changed");
        assertFresh();
        string executable=Lexical(releaseRoot,Api);
        string working=pinned.PinDirectory(Path.GetDirectoryName(executable)!).Physical;
        var url=$"http://127.0.0.1:{port}";
        var stop=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;stop.TrySetResult(true);};
        Console.CancelKeyPress+=handler;
        try
        {
            if(operatorStop is null)_=ObserveOperatorInput(stop);
            Console.WriteLine("Starting isolated "+label+" workspace at "+url);
            if(stop.Task.IsCompleted||operatorStop?.Invoke()==true)return 2;
            var image=pinned.VerifiedLaunchImage(executable);
            using var child=RecoveryContainedProcess.Start(image.Lexical,working,
                [fullTitle?"--supervised-candidate":"--supervised-recovery","--urls",url],EnvironmentFor(parent,planPath,planSha,runtime,fullTitle,fullTitle?store.Installation.Port:null),image.Native,
                ()=>Require(pinned.VerifiedLaunchImage(executable)==image,"exact launch alias changed while child suspended"),
                candidateStartup,candidateStartup is null?null:store.HeldLease.SafeFileHandle);
            bool ready=Ready(child,port,planSha,stop.Task,approvalExpiry,candidatePlan).GetAwaiter().GetResult();
            if(ready)
            {
                if(fullTitle)
                {
                    // The admitted full-title controller has its own SQLite
                    // queue and independently witnessed state. Hold their
                    // exact directory identities (not database files) from
                    // readiness until shutdown. Only these two direct leaf
                    // directories share write access, never delete sharing;
                    // SQLite journals and witness replacement remain legal.
                    // Native worker stage/state are intentionally NOT pinned.
                    var controller=pinned.PinMutableControllerLeaf(parentPin,"controller-state");
                    var witness=pinned.PinMutableControllerLeaf(parentPin,"admin-witness");
                    Require(controller.Physical==parentPin.Physical.TrimEnd('\\')+"\\controller-state"&&
                        witness.Physical==parentPin.Physical.TrimEnd('\\')+"\\admin-witness"&&controller.Id!=witness.Id,
                        "exact isolated queue and witness physical directories required");
                    pinned.AssertAll();
                }
                Console.WriteLine((fullTitle?"Candidate":"Recovery")+" workspace ready at "+url);
                if(operatorStop?.Invoke()!=true)onReady?.Invoke(url);
                var nextCheck=DateTimeOffset.UtcNow;
                while(!child.Exited&&!stop.Task.IsCompleted&&operatorStop?.Invoke()!=true&&DateTimeOffset.UtcNow<approvalExpiry)
                {
                    if(DateTimeOffset.UtcNow>=nextCheck)
                    {
                        pinned.PinInventory(workspace,artifacts);pinned.AssertAll();
                        Require(pinned.AssertLease(homePin,store.HeldLease)==leaseIdentity,"installation maintenance lease changed");
                        nextCheck=DateTimeOffset.UtcNow.AddSeconds(5);
                    }
                    Thread.Sleep(200);
                }
            }
            if(!child.Exited)
            {
                child.RequestStop();
                if(!child.Wait(TimeSpan.FromSeconds(45)))
                {Console.Error.WriteLine((fullTitle?"Candidate":"Recovery")+" workspace shutdown uncertain; retained for review.");return 3;}
            }
            // Clean API exit also requires the exact job to contain no
            // surviving native child. Dispose will kill anything uncertain.
            var end=DateTimeOffset.UtcNow.AddSeconds(5);
            while(!child.NoActiveChildren()&&DateTimeOffset.UtcNow<end)Thread.Sleep(50);
            if(!ready||child.ExitCode!=0||!child.NoActiveChildren())
            {Console.Error.WriteLine((fullTitle?"Candidate":"Recovery")+" workspace refused or stopped uncertain; retained for review. Child exit: "+child.ExitCode+".");return 3;}
            pinned.PinInventory(workspace,artifacts);pinned.AssertAll(rehash:true);
            Require(pinned.AssertLease(homePin,store.HeldLease)==leaseIdentity,"installation maintenance lease changed");
            Console.WriteLine((fullTitle?"Candidate":"Recovery")+" workspace closed; staged-only evidence retained.");return 0;
        }
        finally{Console.CancelKeyPress-=handler;}
    }
}
