using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Library.Execution;

namespace Library.Manager;

// Native, foreground-only child containment. A private Job Object with
// KILL_ON_JOB_CLOSE is configured before CreateProcess; the exact child is
// created suspended and assigned before it can execute. No breakaway flags,
// shell, network listener, arbitrary inherited handles or background service.
internal sealed class RecoveryLaunchNativeException(string operation,int nativeCode):IOException("Native recovery launch refused.")
{
    internal string Operation {get;}=operation;
    internal int NativeCode {get;}=nativeCode;
}
internal sealed class RecoveryContainedProcess : IDisposable
{
    readonly SafeFileHandle job,process;
    public int ProcessId {get;}
    readonly FileStream input;
    readonly FileStream? historyOutput;
    bool historyReadStarted;
    bool disposed;
    static IOException Failed(string operation)=>new("Recovery workspace process refused: "+operation+".");
    static void Require(bool ok,string message){if(!ok)throw Failed(message);}
    static void RequireNative(bool ok,string operation)
    {if(!ok)throw new RecoveryLaunchNativeException(operation,Marshal.GetLastPInvokeError());}
    RecoveryContainedProcess(SafeFileHandle job,SafeFileHandle process,FileStream input,int processId,FileStream? historyOutput)
        =>(this.job,this.process,this.input,ProcessId,this.historyOutput)=(job,process,input,processId,historyOutput);

    internal static string Quote(string value)
    {
        // Standard Windows argv parsing; quote all arguments and escape
        // backslashes before embedded quotes and the terminal quote.
        if(value.Contains('\0'))throw Failed("invalid process argument");
        var b=new StringBuilder("\"");int slashes=0;
        foreach(char c in value)
        {
            if(c=='\\'){slashes++;continue;}
            if(c=='"'){b.Append('\\',slashes*2+1).Append('"');slashes=0;continue;}
            b.Append('\\',slashes).Append(c);slashes=0;
        }
        return b.Append('\\',slashes*2).Append('"').ToString();
    }
    internal static RecoveryContainedProcess Start(string executable,string workingDirectory,
        string[] arguments,IReadOnlyDictionary<string,string> environment,
        string? expectedNativeImage=null,Action? assertLaunchAlias=null,
        CandidateSupervisorStartup? candidateStartup=null,SafeFileHandle? maintenanceLease=null,bool captureStagingHistory=false)
    {
        Require((expectedNativeImage is null)==(assertLaunchAlias is null),"paired image and alias validation required");
        Require((candidateStartup is null)==(maintenanceLease is null),"paired startup frame and inherited lease required");
        Require(!captureStagingHistory||candidateStartup is null&&expectedNativeImage is not null&&Path.GetFileName(executable)=="Library.Api.exe"&&
            arguments.Length==4&&arguments[0]=="--export-catalog-promotion-history","capture only exact pinned read-only staging history command");
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)throw new PlatformNotSupportedException("Windows x64 recovery containment required.");
        var job=CreateJobObjectW(IntPtr.Zero,null);
        if(job.IsInvalid){int native=Marshal.GetLastPInvokeError();job.Dispose();throw new RecoveryLaunchNativeException("create-private-job",native);}
        SafeFileHandle? process=null,thread=null,reader=null,writer=null,nul=null,childLease=null,outputReader=null,outputWriter=null;
        IntPtr attributes=IntPtr.Zero,handles=IntPtr.Zero,jobs=IntPtr.Zero,env=IntPtr.Zero;
        bool attributesInitialized=false,assigned=false;
        try
        {
            var limits=new ExtendedLimits{Basic=new BasicLimits{LimitFlags=0x00002000}}; // KILL_ON_JOB_CLOSE
            RequireNative(SetInformationJobObject(job,9,ref limits,(uint)Marshal.SizeOf<ExtendedLimits>()),"set-private-job-policy");
            var security=new SecurityAttributes{Length=Marshal.SizeOf<SecurityAttributes>(),Inherit=1};
            RequireNative(CreatePipe(out reader,out writer,ref security,candidateStartup is null?4096u:65536u),"create-stop-pipe");
            RequireNative(SetHandleInformation(writer,1,0),"protect-controller-pipe");
            // Do not inherit a terminal handle or raw diagnostics from media
            // tools. API readiness is separately checked by the foreground Manager.
            nul=CreateFileW("NUL",0x40000000,3,ref security,3,0,IntPtr.Zero);
            RequireNative(!nul.IsInvalid,"open-output-sink");
            if(captureStagingHistory)
            {
                RequireNative(CreatePipe(out outputReader,out outputWriter,ref security,65536),"create-private-history-output");
                RequireNative(SetHandleInformation(outputReader,1,0),"protect-private-history-reader");
            }
            nuint bytes=0;_=InitializeProcThreadAttributeList(IntPtr.Zero,2,0,ref bytes);
            Require(bytes>0&&bytes<=65536,"explicit inherited handle list size");
            attributes=Marshal.AllocHGlobal(checked((int)bytes));
            RequireNative(InitializeProcThreadAttributeList(attributes,2,0,ref bytes),"initialize-child-attributes");
            attributesInitialized=true;
            int handleCount=2+(candidateStartup is null?0:1)+(captureStagingHistory?1:0);
            byte[]? frame=null;
            if(candidateStartup is not null)
            {
                Require(maintenanceLease is {IsInvalid:false,IsClosed:false},"exact live maintenance lease");
                RequireNative(DuplicateHandle(GetCurrentProcess(),maintenanceLease!,GetCurrentProcess(),out childLease,
                    0,true,2),"duplicate-private-maintenance-lease");
                candidateStartup=candidateStartup with{LeaseHandle=childLease!.DangerousGetHandle().ToInt64(),
                    ParentLeaseHandle=maintenanceLease!.DangerousGetHandle().ToInt64()};
                frame=candidateStartup.EncodeFrame();
            }
            handles=Marshal.AllocHGlobal(IntPtr.Size*handleCount);
            Marshal.WriteIntPtr(handles,0,reader.DangerousGetHandle());
            Marshal.WriteIntPtr(handles,IntPtr.Size,nul.DangerousGetHandle());
            if(childLease is not null)Marshal.WriteIntPtr(handles,IntPtr.Size*2,childLease.DangerousGetHandle());
            if(outputWriter is not null)Marshal.WriteIntPtr(handles,IntPtr.Size*2,outputWriter.DangerousGetHandle());
            RequireNative(UpdateProcThreadAttribute(attributes,0,(UIntPtr)0x00020002,handles,(nuint)(IntPtr.Size*handleCount),IntPtr.Zero,IntPtr.Zero),
                "set-child-handle-list");
            // Assign at creation, not merely after CreateProcess returns:
            // abrupt Manager death in the suspended-create/assign window
            // must not leave even a suspended uncontained child. Windows 10+
            // job-list attribute failure refuses launch; no fallback.
            jobs=Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(jobs,job.DangerousGetHandle());
            RequireNative(UpdateProcThreadAttribute(attributes,0,(UIntPtr)0x0002000D,jobs,(nuint)IntPtr.Size,IntPtr.Zero,IntPtr.Zero),
                "set-child-job-list");
            var startup=new StartupInfoEx{Startup=new StartupInfo{
                Size=Marshal.SizeOf<StartupInfoEx>(),Flags=0x100,StdInput=reader.DangerousGetHandle(),
                StdOutput=(outputWriter??nul).DangerousGetHandle(),StdError=nul.DangerousGetHandle()},Attributes=attributes};
            var entries=environment.OrderBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).ToArray();
            Require(entries.Length>0&&entries.Select(x=>x.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count()==entries.Length&&
                entries.All(x=>x.Key.Length>0&&!x.Key.Contains('=')&&!x.Key.Contains('\0')&&!x.Value.Contains('\0')),
                "explicit clean child environment");
            string block=string.Join('\0',entries.Select(x=>x.Key+"="+x.Value))+"\0\0";
            Require(block.Length<=32767,"bounded child environment");
            env=Marshal.StringToHGlobalUni(block);
            var line=new StringBuilder(string.Join(' ',new[]{executable}.Concat(arguments).Select(Quote)));
            Require(line.Length<=32766,"bounded exact child command");
            RequireNative(CreateProcessW(executable,line,IntPtr.Zero,IntPtr.Zero,true,0x08080404,env,workingDirectory,ref startup,out var child),
                "create-suspended-child"); // NO_WINDOW | EXTENDED_STARTUPINFO | UNICODE_ENVIRONMENT | SUSPENDED
            process=new SafeFileHandle(child.Process,true);thread=new SafeFileHandle(child.Thread,true);
            RequireNative(IsProcessInJob(process,job,out bool contained),"query-child-job");
            Require(contained,"exact child containment confirmation");
            assigned=true;
            if(expectedNativeImage is not null)
            {
                // Check the actual image selected by the OS before any user
                // code executes. A DOS alias remap must never authorize a
                // different executable. On mismatch, the private job closes
                // with the child still suspended; no fallback/retry.
                var image=new StringBuilder(32768);uint length=(uint)image.Capacity;
                RequireNative(QueryFullProcessImageNameW(process,1,image,ref length),"query-suspended-image");
                Require(length>0&&length<image.Capacity&&image.ToString().Equals(expectedNativeImage,StringComparison.Ordinal),"suspended image differs from held native artifact");
                assertLaunchAlias!();
            }
            reader.Dispose();reader=null;nul.Dispose();nul=null;childLease?.Dispose();childLease=null;outputWriter?.Dispose();outputWriter=null;
            var stream=new FileStream(writer,FileAccess.Write,4096,false);writer=null;
            FileStream? captured=null;
            try
            {
                if(outputReader is not null){captured=new FileStream(outputReader,FileAccess.Read,4096,false);outputReader=null;}
                uint suspension=ResumeThread(thread);
                RequireNative(suspension!=uint.MaxValue,"resume-suspended-child");
                Require(suspension==1,"suspended child resume");
                thread.Dispose();thread=null;
                if(frame is not null)
                {
                    var send=Task.Run(()=>{stream.Write(frame);stream.Flush();});
                    if(!send.Wait(TimeSpan.FromSeconds(15)))throw Failed("private startup frame deadline");
                    send.GetAwaiter().GetResult();
                }
                var result=new RecoveryContainedProcess(job,process,stream,checked((int)child.ProcessId),captured);
                process=null;return result;
            }
            catch{job.Dispose();stream.Dispose();captured?.Dispose();throw;}
        }
        catch
        {
            // If assignment failed, the child is still suspended and must be
            // terminated explicitly. Once assigned, closing the private job
            // kills it and all descendants, even on abrupt Manager death.
            if(process is not null&&!assigned)_=TerminateProcess(process,3);
            job.Dispose();process?.Dispose();throw;
        }
        finally
        {
            thread?.Dispose();reader?.Dispose();writer?.Dispose();nul?.Dispose();childLease?.Dispose();outputReader?.Dispose();outputWriter?.Dispose();
            if(attributesInitialized)DeleteProcThreadAttributeList(attributes);
            if(attributes!=IntPtr.Zero)Marshal.FreeHGlobal(attributes);
            if(handles!=IntPtr.Zero)Marshal.FreeHGlobal(handles);
            if(jobs!=IntPtr.Zero)Marshal.FreeHGlobal(jobs);
            if(env!=IntPtr.Zero)Marshal.FreeHGlobal(env);
        }
    }
    internal static byte[] ReadHistoryBounded(Stream stream)
    {
        byte[] bytes=new byte[CatalogCandidatePromotionContract.MaximumHistoryBytes+1];int used=0;
        while(used<bytes.Length){int n=stream.Read(bytes,used,bytes.Length-used);if(n==0)break;used+=n;}
        Require(used>0&&used<bytes.Length,"bounded private history output");return bytes.AsSpan(0,used).ToArray();
    }
    internal Task<byte[]> ReadHistoryOutputAsync()
    {
        Require(historyOutput is not null&&!historyReadStarted,"single exact history output read");historyReadStarted=true;
        return Task.Run(()=>ReadHistoryBounded(historyOutput!));
    }
    public bool Exited
    {
        get
        {
            uint wait=WaitForSingleObject(process,0);
            Require(wait is 0 or 258,"child process observation");
            return wait==0;
        }
    }
    public int ExitCode
    {
        get{Require(Exited,"child still active");Require(GetExitCodeProcess(process,out uint code),"clean child exit observation");return unchecked((int)code);}
    }
    public bool Wait(TimeSpan timeout)
    {
        uint milliseconds=(uint)Math.Clamp(timeout.TotalMilliseconds,0,uint.MaxValue-1d);
        uint wait=WaitForSingleObject(process,milliseconds);
        Require(wait is 0 or 258,"bounded child process wait");return wait==0;
    }
    public bool NoActiveChildren()
    {
        // Query before releasing the job; a clean API exit with a surviving
        // worker remains uncertain and is never reported as clean shutdown.
        Require(QueryInformationJobObject(job,1,out var accounting,(uint)Marshal.SizeOf<BasicAccounting>(),IntPtr.Zero),
            "private job accounting");
        return accounting.ActiveProcesses==0;
    }
    public void RequestStop()
    {
        try{input.Write("stop\n"u8);input.Flush();}catch(IOException){}
        finally{input.Dispose();}
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        input.Dispose();
        // Close kills any remaining processes in this exact private job.
        job.Dispose();process.Dispose();historyOutput?.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)] struct SecurityAttributes
    {public int Length;public IntPtr Descriptor;public int Inherit;}
    [StructLayout(LayoutKind.Sequential)] struct BasicLimits
    {
        public long PerProcessUserTimeLimit,PerJobUserTimeLimit;public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize,MaximumWorkingSetSize;public uint ActiveProcessLimit;
        public UIntPtr Affinity;public uint PriorityClass,SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] struct IoCounters
    {public ulong ReadOperationCount,WriteOperationCount,OtherOperationCount,ReadTransferCount,WriteTransferCount,OtherTransferCount;}
    [StructLayout(LayoutKind.Sequential)] struct ExtendedLimits
    {public BasicLimits Basic;public IoCounters Io;public UIntPtr ProcessMemoryLimit,JobMemoryLimit,PeakProcessMemoryUsed,PeakJobMemoryUsed;}
    [StructLayout(LayoutKind.Sequential)] struct BasicAccounting
    {public long TotalUserTime,TotalKernelTime,ThisPeriodTotalUserTime,ThisPeriodTotalKernelTime;public uint TotalPageFaultCount,TotalProcesses,ActiveProcesses,TotalTerminatedProcesses;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct StartupInfo
    {
        public int Size;public string? Reserved,Desktop,Title;
        public uint X,Y,XSize,YSize,XCountChars,YCountChars,FillAttribute,Flags;
        public ushort ShowWindow,Reserved2;public IntPtr ReservedBytes,StdInput,StdOutput,StdError;
    }
    [StructLayout(LayoutKind.Sequential)] struct StartupInfoEx
    {public StartupInfo Startup;public IntPtr Attributes;}
    [StructLayout(LayoutKind.Sequential)] struct ProcessInformation
    {public IntPtr Process,Thread;public uint ProcessId,ThreadId;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern SafeFileHandle CreateJobObjectW(IntPtr attributes,string? name);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool SetInformationJobObject(SafeFileHandle job,int infoClass,ref ExtendedLimits info,uint length);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool QueryInformationJobObject(SafeFileHandle job,int infoClass,out BasicAccounting info,uint length,IntPtr returnedLength);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool IsProcessInJob(SafeFileHandle process,SafeFileHandle job,[MarshalAs(UnmanagedType.Bool)]out bool result);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool CreatePipe(out SafeFileHandle read,out SafeFileHandle write,ref SecurityAttributes attributes,uint size);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool SetHandleInformation(SafeFileHandle handle,uint mask,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint share,ref SecurityAttributes security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool InitializeProcThreadAttributeList(IntPtr list,uint count,uint flags,ref nuint size);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool UpdateProcThreadAttribute(IntPtr list,uint flags,UIntPtr attribute,IntPtr value,nuint size,IntPtr previous,IntPtr returned);
    [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool CreateProcessW(string application,StringBuilder command,IntPtr processAttributes,IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inherit,uint flags,IntPtr environment,string directory,ref StartupInfoEx startup,out ProcessInformation result);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool QueryFullProcessImageNameW(SafeFileHandle process,uint flags,StringBuilder name,ref uint size);
    [DllImport("kernel32.dll",SetLastError=true)] static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport("kernel32.dll",SetLastError=true)] static extern uint WaitForSingleObject(SafeFileHandle handle,uint milliseconds);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetExitCodeProcess(SafeFileHandle process,out uint code);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool TerminateProcess(SafeFileHandle process,uint exitCode);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool DuplicateHandle(IntPtr source,SafeFileHandle handle,IntPtr target,out SafeFileHandle duplicate,
        uint access,[MarshalAs(UnmanagedType.Bool)]bool inherit,uint options);
}
