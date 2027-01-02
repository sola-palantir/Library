using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text;
using Microsoft.Win32.SafeHandles;

// Deliberately tiny generated-data diagnostic. No installed authority is
// issued. Proves anonymous inherited pipe peer PID and duplicated same
// exclusive file object really work on the hosted Windows runtime.
internal static class PeerFixture
{
    internal static int Run()
    {
        if(!OperatingSystem.IsWindows())return 19;
        using var pipe=new SafeFileHandle(GetStdHandle(-10),false);
        if(GetFileType(pipe)!=3||!GetNamedPipeClientProcessId(pipe,out uint peer))return 20;
        using var input=new FileStream(pipe,FileAccess.Read,1,false);
        try
        {
            byte[] prefix=new byte[4];input.ReadExactly(prefix);int n=BinaryPrimitives.ReadInt32LittleEndian(prefix);
            if(n is <1 or >32768)return 21;
            byte[] body=new byte[n];input.ReadExactly(body);
            using var document=JsonDocument.Parse(body);var frame=document.RootElement;
            if(peer!=frame.GetProperty("managerPid").GetInt32())return 22;
            using var process=OpenProcess(0x00101040,false,peer);
            using var inherited=new SafeFileHandle(new IntPtr(frame.GetProperty("leaseHandle").GetInt64()),true);
            if(process.IsInvalid||inherited.IsInvalid||!DuplicateHandle(process,new IntPtr(frame.GetProperty("parentLeaseHandle").GetInt64()),
                GetCurrentProcess(),out var copy,0,false,2))return 23;
            using(copy)if(!CompareObjectHandles(inherited,copy))return 24;
            string expected=Path.Combine(frame.GetProperty("installationHome").GetString()!,"manager.lock");
            var actual=new StringBuilder(32768);uint length=GetFinalPathNameByHandleW(inherited,actual,(uint)actual.Capacity,0);
            if(length==0||actual.ToString()!=@"\\?\"+expected)return 28;
            using var probe=CreateFileW(expected,0x80000000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
            if(!probe.IsInvalid||Marshal.GetLastWin32Error()!=32)return 25;
            // Receive the existing exact stop line after one startup frame.
            byte[] stop=new byte[5];input.ReadExactly(stop);
            return stop.AsSpan().SequenceEqual("stop\n"u8)?0:26;
        }
        catch{return 27;}
    }
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int n);
    [DllImport("kernel32.dll")] static extern uint GetFileType(SafeFileHandle h);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool GetNamedPipeClientProcessId(SafeFileHandle h,out uint pid);
    [DllImport("kernel32.dll",SetLastError=true)] static extern SafeFileHandle OpenProcess(uint rights,[MarshalAs(UnmanagedType.Bool)]bool inherit,uint pid);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]static extern bool DuplicateHandle(SafeFileHandle source,IntPtr handle,IntPtr target,out SafeFileHandle copy,uint access,[MarshalAs(UnmanagedType.Bool)]bool inherit,uint options);
    [DllImport("kernelbase.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]static extern bool CompareObjectHandles(SafeFileHandle a,SafeFileHandle b);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]static extern uint GetFinalPathNameByHandleW(SafeFileHandle h,StringBuilder name,uint length,uint flags);
}
