using System.Diagnostics;
using Library.Execution;
using Library.Manager;
using Xunit;

namespace Library.Tests;

public sealed class InstalledRecoveryLauncherTests
{
    static readonly string Sha=new('a',64),Commit=new('b',40),Tree=new('c',40);
    static readonly DateTimeOffset Now=new(2027,1,1,0,0,0,TimeSpan.Zero);
    sealed class Scratch:IDisposable
    {
        public string Root {get;}=Path.Combine(Path.GetTempPath(),"library-installed-recovery-tests-"+Guid.NewGuid().ToString("N"));
        public Scratch()=>Directory.CreateDirectory(Root);
        public void Dispose()=>Directory.Delete(Root,true);
    }
    static (Installation Installation,Release Release,Manifest Manifest,string Home,string PlanPath,ManagedRecoveryPlan Plan) Fixture(Scratch scratch)
    {
        string home=Path.Combine(scratch.Root,"home"),directory="releases/"+Guid.NewGuid().ToString("N");
        string root=Path.Combine(home,directory.Replace('/',Path.DirectorySeparatorChar));
        string parent=Path.Combine(scratch.Root,ManagedRecoveryPlanContract.ParentPrefix+Guid.NewGuid().ToString("N"));
        string path=Path.Combine(parent,ManagedRecoveryPlanContract.PlanName);
        var source=new WorkerSource("source","invented.mkv",new(100,1,"invented-source"),Sha);
        var cmd=new ReviewedPpsCandidateCommand(new(new(source,1,1,["eng"],[new(1,"eng","main")],true),
            ReviewedPpsCandidateContract.SourceAlgorithm),Sha,Guid.NewGuid().ToString("N"),"stage",ReviewedPpsCandidateContract.Cpu,true,ReviewedPpsCandidateContract.DtsDurationPolicy);
        var install=new Installation(Guid.NewGuid().ToString("N"),5088);
        var manifest=new Manifest(1,"0.3.0-preview.999",1,1,6,"catalog-only","sha256:"+Sha,"image.tar",false,
            [new(InstalledRecoveryLauncher.Api,1,Sha),new(InstalledRecoveryLauncher.Manager,1,Sha),new(InstalledRecoveryLauncher.Companion,1,Sha)],
            Commit,Tree,Bundle.RecoveryWorkspaceCapability);
        var release=new Release(directory,Sha,manifest.Version,manifest.CatalogSchema,manifest.ImageId,"invented-volume","invented-container");
        var plan=new ManagedRecoveryPlan(1,Commit,Tree,Path.Combine(parent,ManagedRecoveryPlanContract.InvocationName),Sha,Sha,Sha,
            cmd,ReviewedPpsCandidateContract.Digest(cmd),new("stage",ReviewedPpsCandidateContract.Destination(cmd)+".partial",new(90,1,"invented-candidate"),new string('d',64)),
            Path.Combine(root,InstalledRecoveryLauncher.Manager.Replace('/',Path.DirectorySeparatorChar)),Sha,
            Path.Combine(root,InstalledRecoveryLauncher.Companion.Replace('/',Path.DirectorySeparatorChar)),Sha,Now,Now.AddHours(1),false);
        return(install,release,manifest,home,path,plan);
    }
    [Fact]
    public void BindingRefusesMissingCapabilityWrongProvenanceApphostOrPort()
    {
        using var scratch=new Scratch();var f=Fixture(scratch);
        void Validate(Manifest manifest,ManagedRecoveryPlan plan,int port=5192,string? path=null)=>
            InstalledRecoveryLauncher.ValidateBinding(f.Installation,f.Release,manifest,f.Home,path??f.PlanPath,plan,port,Now);
        Validate(f.Manifest,f.Plan);
        Assert.Throws<InvalidDataException>(()=>Validate(f.Manifest with{RecoveryWorkspace=null},f.Plan));
        Assert.Throws<InvalidDataException>(()=>Validate(f.Manifest with{SourceTree=new string('e',40)},f.Plan));
        Assert.Throws<InvalidDataException>(()=>Validate(f.Manifest,f.Plan with{ManagerExecutable=Path.Combine(scratch.Root,"foreign.exe")}));
        Assert.Throws<InvalidDataException>(()=>Validate(f.Manifest,f.Plan with{CompanionSha256=new string('e',64)}));
        Assert.Throws<InvalidDataException>(()=>Validate(f.Manifest,f.Plan,f.Installation.Port));
        Assert.Throws<InvalidDataException>(()=>Validate(f.Manifest,f.Plan,80));
        Assert.Throws<InvalidDataException>(()=>Validate(f.Manifest,f.Plan with{ApprovedUntilUtc=Now}));
        string underHome=Path.Combine(f.Home,"nested",ManagedRecoveryPlanContract.PlanName);
        Assert.Throws<InvalidDataException>(()=>Validate(f.Manifest,f.Plan,path:underHome));
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Root));
    }
    [Fact]
    public void RecoveryExistingLeaseNeverCreatesOrCompetes()
    {
        using var scratch=new Scratch();
        string malformed=Path.Combine(scratch.Root,"malformed");Directory.CreateDirectory(malformed);
        Assert.True(Record.Exception(()=>new StateStore(malformed,requireExistingLease:true)) is IOException or System.ComponentModel.Win32Exception);
        Assert.Empty(Directory.EnumerateFileSystemEntries(malformed));
        string home=Path.Combine(scratch.Root,"installed");
        using var owner=new StateStore(home,true);
        Assert.True(Record.Exception(()=>new StateStore(home,requireExistingLease:true)) is IOException or System.ComponentModel.Win32Exception);
    }
    [Fact]
    public void WindowsPinnedTreeRejectsAncestorRenameUnlistedFileAndArtifactMutation()
    {
        if(!OperatingSystem.IsWindows())return;
        using var scratch=new Scratch();string root=Path.Combine(scratch.Root,"ancestor","package");
        Directory.CreateDirectory(root);string file=Path.Combine(root,"app.exe");
        File.WriteAllText(file,"invented artifact");var artifacts=new[]{new Artifact("app.exe",new FileInfo(file).Length,Bundle.HashFile(file))};
        using(var scope=new RecoveryPinnedNamespace())
        {
            scope.PinInventory(root,artifacts);scope.AssertAll(rehash:true);
            Assert.True(Record.Exception(()=>Directory.Move(Path.Combine(scratch.Root,"ancestor"),Path.Combine(scratch.Root,"moved"))) is IOException or UnauthorizedAccessException);
            Assert.True(Record.Exception(()=>File.AppendAllText(file,"changed")) is IOException or UnauthorizedAccessException);
            File.WriteAllText(Path.Combine(root,"unlisted.dll"),"invented unexpected file");
            Assert.Throws<IOException>(()=>scope.PinInventory(root,artifacts));
        }
        Directory.Move(Path.Combine(scratch.Root,"ancestor"),Path.Combine(scratch.Root,"released"));
    }

    static string DotnetPath()
    {
        // Resolve the SDK host already used by the test runner. The fixture is
        // invoked directly as managed code, not through PowerShell cmdlets.
        string? supplied=Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if(supplied is not null&&Path.IsPathFullyQualified(supplied)&&File.Exists(supplied))return supplied;
        foreach(string? directory in new[]{Environment.GetEnvironmentVariable("DOTNET_ROOT")}.Concat(
            (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator)))
        {
            if(string.IsNullOrEmpty(directory)||!Path.IsPathFullyQualified(directory))continue;
            string path=Path.Combine(directory,"dotnet.exe");if(File.Exists(path))return path;
        }
        throw new InvalidOperationException("Pinned test SDK host unavailable.");
    }
    static string FixtureDll()=>Path.Combine(AppContext.BaseDirectory,"Library.ContainmentFixture.dll");
    static Dictionary<string,string> TestEnv(Scratch scratch)
    {
        string win=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return new(StringComparer.OrdinalIgnoreCase){["SystemRoot"]=win,["WINDIR"]=win,["PATH"]=Path.Combine(win,"System32"),
            ["USERPROFILE"]=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),["TEMP"]=scratch.Root,["TMP"]=scratch.Root};
    }
    [Fact]
    public void WindowsReadinessRequiresExactIpv4ListenerOwner()
    {
        if(!OperatingSystem.IsWindows())return;
        var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
        try
        {
            listener.Start();
            int port=((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            Assert.True(InstalledRecoveryLauncher.OwnLoopbackListener(port,Environment.ProcessId));
            Assert.False(InstalledRecoveryLauncher.OwnLoopbackListener(port,Environment.ProcessId+1));
        }
        finally{listener.Stop();}
    }
    [Fact]
    public void WindowsPrivateJobChildReceivesOnlyFixedStopPipe()
    {
        if(!OperatingSystem.IsWindows())return;
        using var scratch=new Scratch();
        using var child=RecoveryContainedProcess.Start(DotnetPath(),AppContext.BaseDirectory,
            [FixtureDll(),"stop"],TestEnv(scratch));
        Assert.False(child.Exited);Assert.False(child.NoActiveChildren());
        child.RequestStop();
        Assert.True(child.Wait(TimeSpan.FromSeconds(30)));Assert.Equal(0,child.ExitCode);
        Assert.True(SpinWait.SpinUntil(child.NoActiveChildren,TimeSpan.FromSeconds(5)));
    }
    [Fact]
    public void WindowsPinnedApphostUsesVerifiedDosAliasAndChecksActualSuspendedImage()
    {
        if(!OperatingSystem.IsWindows())return;
        using var scratch=new Scratch();string package=Path.Combine(scratch.Root,"package");Directory.CreateDirectory(package);
        // Exercise a real framework-dependent apphost, not PowerShell or a
        // fake process. Production self-contained package is tested separately
        // by the installed Windows rehearsal using the same launch method.
        string[] names=["Library.ContainmentFixture.exe","Library.ContainmentFixture.dll","Library.ContainmentFixture.runtimeconfig.json","Library.ContainmentFixture.deps.json"];
        foreach(string name in names)File.Copy(Path.Combine(AppContext.BaseDirectory,name),Path.Combine(package,name));
        var artifacts=names.Select(name=>{string file=Path.Combine(package,name);return new Artifact(name,new FileInfo(file).Length,Bundle.HashFile(file));}).ToArray();
        using var pinned=new RecoveryPinnedNamespace();pinned.PinInventory(package,artifacts);
        string app=Path.Combine(package,names[0]);var image=pinned.VerifiedLaunchImage(app);
        Assert.Equal(app,image.Lexical);Assert.StartsWith(@"\Device\",image.Native);
        string cwd=pinned.PinDirectory(package).Physical;
        var env=TestEnv(scratch);env["DOTNET_ROOT"]=Path.GetDirectoryName(DotnetPath())!;env["DOTNET_ROOT_X64"]=env["DOTNET_ROOT"];
        string marker=Path.Combine(scratch.Root,"must-not-execute.txt");bool checkedAlias=false;
        Assert.Throws<IOException>(()=>RecoveryContainedProcess.Start(image.Lexical,cwd,["spawn",marker],env,image.Native+"-wrong",()=>checkedAlias=true));
        Assert.False(checkedAlias);Assert.False(File.Exists(marker)); // mismatch refused before resume
        using(var child=RecoveryContainedProcess.Start(image.Lexical,cwd,["stop"],env,image.Native,()=>{
            Assert.Equal(image,pinned.VerifiedLaunchImage(app));checkedAlias=true;
        }))
        {
            Assert.True(checkedAlias);Assert.False(child.Exited);child.RequestStop();
            Assert.True(child.Wait(TimeSpan.FromSeconds(30)));Assert.Equal(0,child.ExitCode);
            Assert.True(SpinWait.SpinUntil(child.NoActiveChildren,TimeSpan.FromSeconds(5)));
        }
        pinned.AssertAll(rehash:true);Assert.False(File.Exists(marker));
    }
    [Fact]
    public void WindowsPrivateAnonymousPipeAuthenticatesPeerAndSameExclusiveInheritedLease()
    {
        if(!OperatingSystem.IsWindows())return;
        using var scratch=new Scratch();
        string lockPath=Path.Combine(scratch.Root,"manager.lock");
        using var lease=new FileStream(lockPath,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
        var frame=Library.Execution.CandidateSupervisorStartup.Create(scratch.Root,Guid.NewGuid().ToString("N"),
            "releases/"+Guid.NewGuid().ToString("N"),new string('a',64),Path.Combine(scratch.Root,"managed-candidate-plan.json"),
            new string('b',64),5080,5090,"1:2:3","{}",new string('c',64));
        using(var child=RecoveryContainedProcess.Start(DotnetPath(),AppContext.BaseDirectory,[FixtureDll(),"peer"],TestEnv(scratch),
            candidateStartup:frame,maintenanceLease:lease.SafeFileHandle))
        {
            child.RequestStop();Assert.True(child.Wait(TimeSpan.FromSeconds(20)));
            Assert.Equal(0,child.ExitCode);
        }
        string pollMarker=Path.Combine(scratch.Root,"peer-poll.txt");
        using(var child=RecoveryContainedProcess.Start(DotnetPath(),AppContext.BaseDirectory,[FixtureDll(),"peer-poll",pollMarker],TestEnv(scratch),
            candidateStartup:frame,maintenanceLease:lease.SafeFileHandle))
        {
            // Old pending synchronous stop read blocks the peer query until
            // stop, so this marker can never appear before RequestStop.
            Assert.True(SpinWait.SpinUntil(()=>File.Exists(pollMarker)||child.Exited,TimeSpan.FromSeconds(10))&&
                File.Exists(pollMarker)&&!child.Exited,"live stop watcher blocked the repeat peer queries");
            child.RequestStop();Assert.True(child.Wait(TimeSpan.FromSeconds(20)));
            Assert.Equal(0,child.ExitCode);
            Assert.Equal(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),File.ReadAllText(pollMarker));
        }
        using(var child=RecoveryContainedProcess.Start(DotnetPath(),AppContext.BaseDirectory,[FixtureDll(),"peer"],TestEnv(scratch),
            candidateStartup:frame with{ManagerPid=Environment.ProcessId+1},maintenanceLease:lease.SafeFileHandle))
        {
            Assert.True(child.Wait(TimeSpan.FromSeconds(20)));Assert.Equal(22,child.ExitCode);
        }
        using(var wrongLease=new FileStream(Path.Combine(scratch.Root,"wrong.lock"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
        using(var child=RecoveryContainedProcess.Start(DotnetPath(),AppContext.BaseDirectory,[FixtureDll(),"peer"],TestEnv(scratch),
            candidateStartup:frame,maintenanceLease:wrongLease.SafeFileHandle))
        {
            Assert.True(child.Wait(TimeSpan.FromSeconds(20)));Assert.Equal(28,child.ExitCode);
        }
        Assert.Throws<IOException>(()=>new FileStream(lockPath,FileMode.Open,FileAccess.Read,FileShare.Read));
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("eof")]
    [InlineData("malformed")]
    [InlineData("cancel")]
    public void WindowsCandidateStopWatcherDoesNotBlockPeerAndFailsClosed(string mode)
    {
        if(!OperatingSystem.IsWindows())return;
        using var scratch=new Scratch();
        string marker=Path.Combine(scratch.Root,"stop-poll.txt");
        var start=new ProcessStartInfo(DotnetPath()){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true};
        foreach(var arg in new[]{FixtureDll(),"stop-poll",marker,mode})start.ArgumentList.Add(arg);
        using var child=Process.Start(start)!;
        try
        {
            Assert.True(SpinWait.SpinUntil(()=>File.Exists(marker)||child.HasExited,TimeSpan.FromSeconds(10))&&
                File.Exists(marker),"peer queries stalled while stop watcher polled");
            if(mode=="stop")child.StandardInput.Write("stop\n");
            if(mode=="malformed")child.StandardInput.Write("x");
            if(mode!="cancel"){child.StandardInput.Flush();if(mode=="eof")child.StandardInput.Close();}
            Assert.True(child.WaitForExit(15000),"private stop/cancellation did not resolve promptly");
            Assert.Equal(0,child.ExitCode);
            Assert.Equal(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),File.ReadAllText(marker));
        }
        finally{if(!child.HasExited){child.Kill(true);Assert.True(child.WaitForExit(5000));}}
    }

    [Fact]
    public void WindowsPrivateJobCloseTerminatesSurvivingDescendant()
    {
        if(!OperatingSystem.IsWindows())return;
        using var scratch=new Scratch();
        string marker=Path.Combine(scratch.Root,"invented-child-id.txt");
        // Direct managed fixture avoids shell startup/cmdlet delays. It writes
        // the actual descendant PID and exits without waiting for the sleeper.
        using var child=RecoveryContainedProcess.Start(DotnetPath(),AppContext.BaseDirectory,
            [FixtureDll(),"spawn",marker],TestEnv(scratch));
        Assert.True(child.Wait(TimeSpan.FromSeconds(30)),"Fixed fixture root did not exit within its deadline; marker present: "+File.Exists(marker));
        Assert.Equal(0,child.ExitCode);
        Assert.False(child.NoActiveChildren()); // API-like root exited, descendant still lives
        int pid=int.Parse(File.ReadAllText(marker),System.Globalization.CultureInfo.InvariantCulture);
        using var descendant=Process.GetProcessById(pid);
        Assert.False(descendant.HasExited);
        child.Dispose(); // only exact Job Object, not arbitrary PID/process kill
        Assert.True(descendant.WaitForExit(10000));
    }
}
