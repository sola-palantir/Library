using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Execution;
using Microsoft.Win32.SafeHandles;

namespace Library.Api;

// Installed-only authority: private inherited stdin peer + exact live
// retained Manager image and the SAME exclusive maintenance lease object.
// No environment value, local HTTP caller, or frame alone grants admission.
internal sealed class InstalledCandidateSupervisor:IDisposable
{
    readonly SafeFileHandle process,lease;
    readonly InstalledCandidateStopPipe stopPipe;
    readonly WindowsRecoveryControllerScope home,release,manager,api,events,configuration;
    readonly FileStream managerImage,apiImage,manifest,installation,authorityFile;
    readonly string managerNative,apiNative;
    readonly string[] eventNames;
    readonly List<FileStream> eventFiles=[];
    readonly string[] eventHashes;
    readonly ManagedCandidateAppPlan plan;
    bool disposed;
    internal CandidateSupervisorStartup Startup{get;}
    internal InstalledCatalogCurrencyAuthority Authority{get;}
    Stream Input{get;}
    static void Require([DoesNotReturnIf(false)]bool ok,string reason)
    {if(!ok)throw new IOException("Installed candidate supervisor refused: "+reason+".");}
    static bool Same(string a,string b)=>a.Equals(b,StringComparison.Ordinal);
    static string FinalPath(SafeFileHandle h,uint flags)
    {
        var b=new StringBuilder(32768);uint n=GetFinalPathNameByHandleW(h,b,(uint)b.Capacity,flags);
        Require(n>0&&n<b.Capacity,"native handle path unavailable");return b.ToString();
    }
    static string Image(SafeFileHandle h)
    {
        var b=new StringBuilder(32768);uint n=(uint)b.Capacity;
        Require(QueryFullProcessImageNameW(h,1,b,ref n)&&n>0&&n<b.Capacity,"actual process image unavailable");return b.ToString();
    }
    static string Hash(FileStream f,long max)
    {
        Require(f.Length is >0&&f.Length<=max,"bounded installed evidence required");
        f.Position=0;string sha=Convert.ToHexStringLower(SHA256.HashData(f));f.Position=0;return sha;
    }
    static JsonDocument Read(FileStream f)
    {
        Require(f.Length is >0 and <=1048576,"bounded installed metadata");
        f.Position=0;var d=JsonDocument.Parse(f,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=32});f.Position=0;return d;
    }
    static string Field(JsonElement j,string name)=>j.GetProperty(name).GetString()??throw new IOException("Missing installed evidence field.");
    static string ObserveIdentity(SafeFileHandle h)
    {
        Require(!h.IsInvalid&&!h.IsClosed,"exact file identity unavailable");
        Require(GetFileInformationByHandle(h,out var info),"exact file identity unavailable");
        Require((info.Attributes&0x410)==0&&info.Links==1,"single-link regular file required");
        return $"{info.Volume}:{info.IndexHigh}:{info.IndexLow}";
    }
    static byte[] ReadBoundedFrame(SafeFileHandle h,Stream input)
    {
        var timer=Stopwatch.StartNew();
        void ReadExact(byte[] bytes)
        {
            int offset=0;
            while(offset<bytes.Length)
            {
                Require(timer.Elapsed<TimeSpan.FromSeconds(15),"private startup frame deadline");
                Require(PeekNamedPipe(h,IntPtr.Zero,0,IntPtr.Zero,out uint available,IntPtr.Zero),"private startup pipe unavailable");
                if(available==0){Thread.Sleep(10);continue;}
                int n=input.Read(bytes,offset,(int)Math.Min(available,(uint)(bytes.Length-offset)));
                Require(n>0,"private startup frame truncated");offset+=n;
            }
        }
        byte[] prefix=new byte[4];ReadExact(prefix);int size=BinaryPrimitives.ReadInt32LittleEndian(prefix);
        Require(size is >0 and <=CandidateSupervisorStartup.MaximumBytes,"bounded private startup frame");
        var body=new byte[size];ReadExact(body);return body;
    }
    internal static InstalledCandidateSupervisor Authenticate(string planPath,string planSha,int catalogPort,int workspacePort)
    {
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)throw new PlatformNotSupportedException("Installed Windows x64 candidate supervisor required.");
        var h=new SafeFileHandle(GetStdHandle(-10),false);
        Require(!h.IsInvalid,"private inherited stdin missing");
        var peer=InstalledCandidateStopPipe.ReadPeer(h);var input=new FileStream(h,FileAccess.Read,1,false);
        try
        {
            var frame=CandidateSupervisorStartup.Decode(ReadBoundedFrame(h,input));
            Require(frame.ManagerPid==peer&&frame.PlanPath==planPath&&frame.PlanSha256==planSha&&
                frame.CatalogPort==catalogPort&&frame.WorkspacePort==workspacePort,"startup frame differs from actual pipe peer or approved scope");
            return new InstalledCandidateSupervisor(h,input,frame);
        }
        catch{input.Dispose();throw;}
    }
    InstalledCandidateSupervisor(SafeFileHandle pipe,Stream input,CandidateSupervisorStartup startup)
    {
        stopPipe=new(pipe,input);Input=input;Startup=startup;
        process=OpenProcess(0x00101040,false,(uint)startup.ManagerPid); // SYNCHRONIZE | QUERY_LIMITED_INFORMATION | DUP_HANDLE
        Require(!process.IsInvalid,"actual supervisor process unavailable");
        lease=new SafeFileHandle(new IntPtr(startup.LeaseHandle),true);
        try
        {
            Require(WaitForSingleObject(process,0)==258,"supervisor exited");
            home=new(startup.InstallationHome);
            string releasePath=Path.Combine(homePath(),startup.ReleaseDirectory.Replace('/','\\'));
            release=new(releasePath);manager=new(Path.Combine(releasePath,"recovery-workspace","manager"));
            api=new(Path.Combine(releasePath,"recovery-workspace","api"));events=new(Path.Combine(homePath(),"events"));
            configuration=new(Path.Combine(homePath(),"configuration"));
            Require(Same(release.SupervisorPhysicalRoot,home.SupervisorPhysicalRoot.TrimEnd('\\')+"\\"+startup.ReleaseDirectory.Replace('/','\\'))&&
                Same(manager.SupervisorPhysicalRoot,release.SupervisorPhysicalRoot+"\\recovery-workspace\\manager")&&
                Same(api.SupervisorPhysicalRoot,release.SupervisorPhysicalRoot+"\\recovery-workspace\\api")&&
                Same(events.SupervisorPhysicalRoot,home.SupervisorPhysicalRoot+"\\events")&&
                Same(configuration.SupervisorPhysicalRoot,home.SupervisorPhysicalRoot+"\\configuration"),"installed physical namespace differs");
            installation=home.OpenSupervisorRead("installation.json");manifest=release.OpenSupervisorRead("release.json");
            managerImage=manager.OpenSupervisorRead("Library.Manager.exe");apiImage=api.OpenSupervisorRead("Library.Api.exe");
            managerNative=FinalPath(managerImage.SafeFileHandle,2);apiNative=FinalPath(apiImage.SafeFileHandle,2);
            Require(Same(Image(process),managerNative),"pipe peer is not actual retained Manager image");
            using var own=OpenProcess(0x1000,false,(uint)Environment.ProcessId);
            Require(!own.IsInvalid&&Same(Image(own),apiNative),"candidate is not exact retained API image");
            plan=ManagedCandidateAppPlanContract.ReadApproved(startup.PlanPath,startup.PlanSha256);
            Require(plan.ManagerExecutable==Path.Combine(releasePath,"recovery-workspace","manager","Library.Manager.exe")&&
                plan.CompanionExecutable==Path.Combine(releasePath,"recovery-workspace","companion","Library.Companion.exe")&&
                plan.CatalogSelectionSha256 is not null&&ManagedCandidateAppPlanContract.IsFullTitle(plan),
                "exact catalog-bound retained native plan required");
            // Filename is derived from exact approved job and authenticated startup
            // scope after verifying the actual retained Manager peer. Never
            // accept a file path from the browser or startup text.
            using var scopeDoc=JsonDocument.Parse(startup.CatalogAuthorityJson,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=16});
            string scope=Field(scopeDoc.RootElement,"scope");
            Require(scope is InstalledCatalogCurrency.Scope or InstalledCatalogCurrency.OrdinaryScope,"installed authority scope");
            authorityFile=configuration.OpenSupervisorRead(InstalledCatalogCurrency.AuthorityFileName(plan.Command.JobId,scope==InstalledCatalogCurrency.OrdinaryScope));
            Require(Hash(authorityFile,InstalledCatalogCurrency.MaximumAuthorityBytes)==startup.CatalogAuthoritySha256,
                "exact independently provisioned authority file differs");
            var authorityBytes=new byte[checked((int)authorityFile.Length)];authorityFile.ReadExactly(authorityBytes);authorityFile.Position=0;
            Require(authorityBytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(startup.CatalogAuthorityJson)),
                "private frame authority differs from pinned installation authority");
            Authority=InstalledCatalogCurrency.Read(authorityBytes,startup.CatalogAuthoritySha256,startup.InstallationId,
                startup.ManifestSha256,startup.PlanSha256,plan.CatalogSelectionSha256!,DateTimeOffset.UtcNow);
            Require(Authority.Scope!=InstalledCatalogCurrency.OrdinaryScope||Authority.JobId==plan.Command.JobId,
                "ordinary authority differs from exact reviewed job");
            Require(SetHandleInformation(lease,1,0)&&GetHandleInformation(lease,out uint leaseFlags)&&(leaseFlags&1)==0,
                "prevent descendant inheritance of the authenticated lease handle");
            eventNames=events.ParentNames().Order(StringComparer.Ordinal).ToArray();
            Require(eventNames.Length is >0 and <=4096,"bounded installation Ready journal required");
            eventHashes=new string[eventNames.Length];
            string previous="";
            for(int i=0;i<eventNames.Length;i++)
            {
                Require(eventNames[i]==$"{i+1:D8}.json","incomplete installation state journal");
                var f=events.OpenSupervisorRead(eventNames[i]);eventFiles.Add(f);eventHashes[i]=Hash(f,1048576);
                using var d=Read(f);var row=d.RootElement;
                Require(row.GetProperty("sequence").GetInt32()==i+1&&Field(row,"previousHash")==previous,"installation journal chain differs");
                previous=eventHashes[i];
                if(i==eventNames.Length-1)
                {
                    var state=row.GetProperty("state");var candidate=state.GetProperty("candidate");
                    Require(Field(state,"phase")=="Ready"&&Field(candidate,"directory")==startup.ReleaseDirectory&&
                        Field(candidate,"manifestSha256")==startup.ManifestSha256&&Field(candidate,"version")==ReleaseInfo.Version,
                        "exact current Ready release required");
                    if(Authority.Scope==InstalledCatalogCurrency.OrdinaryScope)
                        Require(Field(candidate,"volume")==Authority.VolumeName&&Field(candidate,"imageId")==Authority.ImageId&&
                            Field(candidate,"container").StartsWith("library-"+startup.InstallationId+"-",StringComparison.Ordinal),
                            "ordinary authority differs from exact current Ready catalog resource lineage");
                }
            }
            AssertLive();
        }
        catch{Dispose();throw;}
        string homePath()=>startup.InstallationHome;
    }
    internal void AssertLive()
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        Require(stopPipe.Peer()==Startup.ManagerPid&&WaitForSingleObject(process,0)==258&&Same(Image(process),managerNative),
            "private supervisor peer changed or exited");
        home.AssertDirectories();release.AssertDirectories();manager.AssertDirectories();api.AssertDirectories();events.AssertDirectories();configuration.AssertDirectories();
        Require(Same(FinalPath(lease,1),home.SupervisorPhysicalRoot.TrimEnd('\\')+"\\manager.lock")&&ObserveIdentity(lease)==Startup.LeaseIdentity,
            "inherited maintenance lease does not name exact installation lock");
        Require(DuplicateHandle(process,new IntPtr(Startup.ParentLeaseHandle),GetCurrentProcess(),out var parentLease,0,false,2),
            "exact supervisor lease handle unavailable");
        using(parentLease)Require(CompareObjectHandles(lease,parentLease),"inherited lease is not the same supervisor file object");
        // Never create/reacquire a lease. A read-open probe must fail with
        // sharing violation; a successful open indicates missing exclusivity.
        using(var probe=CreateFileW(home.SupervisorPhysicalRoot.TrimEnd('\\')+"\\manager.lock",0x80000000,1,
            IntPtr.Zero,3,0x00200000,IntPtr.Zero))
            Require(probe.IsInvalid&&Marshal.GetLastWin32Error()==32,"existing maintenance lease is not exclusive");
        using(var d=Read(installation))
        {Require(Field(d.RootElement,"id")==Startup.InstallationId&&d.RootElement.GetProperty("port").GetInt32()==Startup.CatalogPort,
            "installed identity/normal catalog port differs");}
        Require(Hash(manifest,1048576)==Startup.ManifestSha256,"exact installed manifest differs");
        Require(Hash(authorityFile,InstalledCatalogCurrency.MaximumAuthorityBytes)==Startup.CatalogAuthoritySha256,
            "installed authority changed");
        InstalledCatalogCurrency.Validate(Authority,Startup.CatalogAuthoritySha256,Startup.InstallationId,Startup.ManifestSha256,
            Startup.PlanSha256,plan.CatalogSelectionSha256!,DateTimeOffset.UtcNow);
        using(var d=Read(manifest))
        {
            var m=d.RootElement;
            Require(Field(m,"version")==ReleaseInfo.Version&&Field(m,"sourceCommit")==plan.InstallationCommit&&
                Field(m,"sourceTree")==plan.InstallationTree&&Field(m,"recoveryWorkspace")=="installed-staging-recovery-v1",
                "retained native package provenance differs");
            var files=m.GetProperty("files").EnumerateArray().ToArray();
            string Artifact(string path,FileStream file)
            {
                var entry=files.Single(x=>Field(x,"path")==path);
                Require(entry.GetProperty("bytes").GetInt64()==file.Length,"retained artifact size differs");
                string sha=Field(entry,"sha256");Require(Hash(file,512L<<20)==sha,"retained artifact hash differs");return sha;
            }
            Require(Artifact("recovery-workspace/manager/Library.Manager.exe",managerImage)==plan.ManagerSha256,
                "retained peer image differs from approved plan");
            _=Artifact("recovery-workspace/api/Library.Api.exe",apiImage);
            var comp=files.Single(x=>Field(x,"path")=="recovery-workspace/companion/Library.Companion.exe");
            Require(Field(comp,"sha256")==plan.CompanionSha256,"retained Companion plan differs");
        }
        Require(events.ParentNames().Order(StringComparer.Ordinal).SequenceEqual(eventNames),"installation Ready journal changed");
        for(int i=0;i<eventNames.Length;i++)Require(Hash(eventFiles[i],1048576)==eventHashes[i],"installation journal evidence changed");
        Require(NativeReceiptRoundtrip.Digest(ManagedCandidateAppPlanContract.ReadApproved(Startup.PlanPath,Startup.PlanSha256))==
            NativeReceiptRoundtrip.Digest(plan),"reviewed candidate plan changed");
    }
    internal Task WaitForStopAsync(Action stop,CancellationToken ct)=>stopPipe.WaitForStopAsync(stop,ct);
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        foreach(var f in eventFiles)f.Dispose();
        managerImage?.Dispose();apiImage?.Dispose();manifest?.Dispose();installation?.Dispose();
        authorityFile?.Dispose();configuration?.Dispose();events?.Dispose();api?.Dispose();manager?.Dispose();release?.Dispose();home?.Dispose();
        lease?.Dispose();process?.Dispose();Input.Dispose();
    }
    [StructLayout(LayoutKind.Sequential)] struct NativeInfo
    { public uint Attributes;public System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow; }
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]static extern bool GetHandleInformation(SafeFileHandle h,out uint flags);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]static extern bool SetHandleInformation(SafeFileHandle h,uint mask,uint flags);
    [DllImport("kernel32.dll",SetLastError=true)]static extern IntPtr GetStdHandle(int n);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]static extern bool PeekNamedPipe(SafeFileHandle h,IntPtr buffer,uint bytes,IntPtr read,out uint available,IntPtr left);
    [DllImport("kernel32.dll",SetLastError=true)]static extern SafeFileHandle OpenProcess(uint rights,[MarshalAs(UnmanagedType.Bool)]bool inherit,uint pid);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]static extern bool QueryFullProcessImageNameW(SafeFileHandle h,uint flags,StringBuilder name,ref uint length);
    [DllImport("kernel32.dll",SetLastError=true)]static extern uint WaitForSingleObject(SafeFileHandle h,uint ms);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]static extern bool GetFileInformationByHandle(SafeFileHandle h,out NativeInfo info);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]static extern uint GetFinalPathNameByHandleW(SafeFileHandle h,StringBuilder name,uint length,uint flags);
    [DllImport("kernel32.dll")]static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]static extern bool DuplicateHandle(SafeFileHandle source,IntPtr handle,IntPtr target,out SafeFileHandle copy,uint access,[MarshalAs(UnmanagedType.Bool)]bool inherit,uint options);
    [DllImport("kernelbase.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]static extern bool CompareObjectHandles(SafeFileHandle a,SafeFileHandle b);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
}
