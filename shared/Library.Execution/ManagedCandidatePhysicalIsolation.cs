using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Library.Execution;

// Local NTFS directory identity verification before plan-driven state creation.
// All ancestor directories are held against rename/delete while resolving the
// complete volume-GUID namespace; no reparse traversal, UNC or drive aliases
// can make separate lexical roots appear safe if they physically overlap.
internal static class ManagedCandidatePhysicalIsolation
{
    static void Require(bool ok)
    {if(!ok)throw new InvalidDataException("Full-title physical root isolation refused.");}
    static bool Same(string a,string b)=>a.Equals(b,StringComparison.OrdinalIgnoreCase);
    static bool Under(string a,string b)=>Same(a,b)||a.StartsWith(b+"\\",StringComparison.OrdinalIgnoreCase);
    static bool Disjoint(string a,string b)=>!Under(a,b)&&!Under(b,a);

    internal static void Validate(string parent,string source,string stage,string state,string tools,string manager,string companion)
    {
        Require(OperatingSystem.IsWindows());
        List<SafeFileHandle> handles=[];
        try
        {
            string Hold(string input)=>HoldDirectory(input,handles);
            string p=Hold(parent),src=Hold(source),stg=Hold(stage),sta=Hold(state),tool=Hold(tools);
            string invocation=Hold(Path.Combine(parent,"invocation"));
            string managerDir=Hold(Path.GetDirectoryName(manager)!);
            string companionDir=Hold(Path.GetDirectoryName(companion)!);
            string package=Hold(Path.GetDirectoryName(Path.GetDirectoryName(manager)!)!);
            Require(Same(invocation,p+"\\invocation")&&
                Same(stg,invocation+"\\receipt-worker-stage")&&Same(sta,invocation+"\\receipt-worker-state")&&
                Same(managerDir,package+"\\manager")&&Same(companionDir,package+"\\companion")&&
                Disjoint(managerDir,companionDir)&&Disjoint(stg,sta)&&
                Disjoint(p,src)&&Disjoint(p,tool)&&Disjoint(p,package)&&
                Disjoint(src,tool)&&Disjoint(src,package)&&Disjoint(tool,package));
        }
        finally{foreach(var handle in Enumerable.Reverse(handles))handle.Dispose();}
    }
    // The separate recovery controller and package are physically isolated from
    // all historical media/state/tools roots. Historical invocation may share
    // an ancestor with other roots but cannot itself be inside one.
    internal static void ValidateRecovery(string[] roots,string historicalDirectory)
    {
        Require(OperatingSystem.IsWindows());
        List<SafeFileHandle> handles=[];
        try
        {
            var physical=roots.Select(r=>HoldDirectory(r,handles)).ToArray();
            var historical=HoldDirectory(historicalDirectory,handles);
            for(int i=0;i<physical.Length;i++)
            {
                Require(!Under(historical,physical[i]));
                for(int j=i+1;j<physical.Length;j++)Require(Disjoint(physical[i],physical[j]));
            }
        }
        finally{foreach(var handle in Enumerable.Reverse(handles))handle.Dispose();}
    }
    static string HoldDirectory(string input,List<SafeFileHandle> handles)
    {
        var path=ManagedCandidateAppPlanContract.Absolute(input);
        string root=Path.GetPathRoot(path)!;
        Require(new DriveInfo(root).DriveFormat=="NTFS");
        string current=root;
        SafeFileHandle? last=null;
        foreach(string part in path[root.Length..].Split(Path.DirectorySeparatorChar,StringSplitOptions.RemoveEmptyEntries))
        {
            current=Path.Combine(current,part);
            var handle=CreateFile(current,0,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
            if(handle.IsInvalid){handle.Dispose();throw new Win32Exception(Marshal.GetLastWin32Error());}
            handles.Add(handle);
            Require(GetFileInformationByHandle(handle,out var info)&&(info.Attributes&0x400)==0&&(info.Attributes&0x10)!=0);
            last=handle;
        }
        Require(last is not null);
        var value=new StringBuilder(32768);
        uint length=FinalPath(last!,value,(uint)value.Capacity,1);
        Require(length>0&&length<value.Capacity&&value.ToString().StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase));
        return value.ToString().TrimEnd('\\');
    }
    [StructLayout(LayoutKind.Sequential)] struct FileInfo
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;
        public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfo info);
    [DllImport("kernel32.dll",EntryPoint="GetFinalPathNameByHandleW",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern uint FinalPath(SafeFileHandle handle,StringBuilder path,uint size,uint flags);
}
