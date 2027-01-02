using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Library.Execution;
using Microsoft.Win32.SafeHandles;

namespace Library.Companion;

// Narrow proof-preparation metadata namespace. Unlike the ordinary Scope
// (which supports later native publication), every directory here is held
// with FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES and read sharing only.
// Only three fixed CREATE_NEW metadata files may be written as direct
// children of the existing pinned invocation directory. No media or plan
// publication, no repair, and no pre-existing file adoption.
internal sealed class CatalogProofMetadataScope : IDisposable
{
    const uint DirectoryRead=0x81,GenericRead=0x80000000,GenericWrite=0x40000000;
    const uint ShareRead=1,OpenExisting=3,CreateNew=1,DirectoryFlags=0x02200000,FileFlags=0x00200000,WriteThrough=0x80000000;
    const uint DirectoryAttribute=0x10,ReparseAttribute=0x400;
    static readonly string[] OrderedNames=[ManagedCandidateAppPlanContract.CatalogSelectionName,
        ManagedCandidateAppPlanContract.FullTitleProofName,"receipt-invocation.json"];
    internal readonly record struct FileIdentity(uint Volume,uint IndexHigh,uint IndexLow);
    sealed record HeldDirectory(SafeFileHandle Handle,string Path,FileIdentity Identity);
    sealed record HeldFile(FileStream Stream,string Name,string Path,FileIdentity Identity,byte[] Sha,long Bytes);
    readonly List<HeldDirectory> directories=[];
    readonly List<HeldFile> files=[];
    readonly string lexicalParent,lexicalInvocation,lexicalStage,lexicalState;
    readonly HeldDirectory parent,invocation,stage,state;
    bool disposed;
    public string ParentPhysical=>parent.Path;
    public string InvocationPhysical=>invocation.Path;
    public string StagePhysical=>stage.Path;
    public string StatePhysical=>state.Path;

    static void Require([DoesNotReturnIf(false)] bool ok,string reason)
    {if(!ok)throw new IOException("Catalog proof metadata namespace refused: "+reason+".");}
    static IOException NativeError(string operation)=>new("Catalog proof metadata namespace refused: "+operation+".");
    static bool EqualPath(string a,string b)=>string.Equals(a,b,StringComparison.Ordinal);
    static string Child(string root,string name)=>root.TrimEnd('\\')+"\\"+name;

    internal CatalogProofMetadataScope(string parentPath)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows NTFS metadata namespace required.");
        lexicalParent=ManagedCandidateAppPlanContract.Absolute(parentPath);
        string name=Path.GetFileName(lexicalParent),prefix=ManagedCandidateAppPlanContract.FullTitleParentPrefix;
        Require(name.StartsWith(prefix,StringComparison.Ordinal)&&Guid.TryParseExact(name[prefix.Length..],"N",out var id)&&
            id!=Guid.Empty&&name==prefix+id.ToString("N"),"exact full-title proof parent");
        lexicalInvocation=Path.Combine(lexicalParent,"invocation");
        lexicalStage=Path.Combine(lexicalInvocation,"receipt-worker-stage");
        lexicalState=Path.Combine(lexicalInvocation,"receipt-worker-state");
        try
        {
            string root=Path.GetPathRoot(lexicalParent)!;
            using var initial=OpenNative(root,DirectoryRead,ShareRead,OpenExisting,DirectoryFlags);
            var rootInfo=Info(initial);
            Require((rootInfo.Attributes&(DirectoryAttribute|ReparseAttribute))==DirectoryAttribute,"ordinary volume root");
            var volumePath=FinalPath(initial);
            Require(IsVolumeRoot(volumePath)&&IsNtfs(initial),"local NTFS volume GUID root required");
            AddDirectory(volumePath,volumePath,Identity(rootInfo));
            string current=volumePath;
            foreach(string part in lexicalParent[root.Length..].Split('\\'))
            {
                ValidateComponent(part);current=Child(current,part);AddDirectory(current,current,null);
            }
            parent=directories[^1];
            string inv=Child(parent.Path,"invocation");
            invocation=AddDirectory(inv,inv,null);
            string stagePath=Child(inv,"receipt-worker-stage"),statePath=Child(inv,"receipt-worker-state");
            stage=AddDirectory(stagePath,stagePath,null);state=AddDirectory(statePath,statePath,null);
            AssertFresh();
        }
        catch{Dispose();throw;}
    }

    static bool IsVolumeRoot(string path)
    {
        const string prefix=@"\\?\Volume{";
        return path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&path.EndsWith("}\\",StringComparison.Ordinal)&&
            Guid.TryParseExact(path[prefix.Length..^2],"D",out _);
    }
    static void ValidateComponent(string part)
    {
        Require(!string.IsNullOrEmpty(part)&&part.Length<=255&&part is not ("." or "..")&&
            !part.EndsWith(' ')&&!part.EndsWith('.')&&!part.Any(c=>char.IsControl(c)||"<>:\"/\\|?*".Contains(c)),
            "unsafe direct child");
        string stem=part.Split('.')[0].ToUpperInvariant();
        Require(stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")&&
            !(stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&
                (char.IsDigit(stem[3])||stem[3] is '¹' or '²' or '³')),"reserved device name");
    }
    static SafeFileHandle OpenNative(string path,uint access,uint share,uint disposition,uint flags)
    {
        var handle=CreateFileW(path,access,share,IntPtr.Zero,disposition,flags,IntPtr.Zero);
        if(handle.IsInvalid){handle.Dispose();throw NativeError("native handle open failed");}
        return handle;
    }
    static FileInfoNative Info(SafeFileHandle h)
    {
        Require(!h.IsClosed&&!h.IsInvalid,"stable native file identity");
        Require(GetFileInformationByHandle(h,out var info),"stable native file identity");
        return info;
    }
    static FileIdentity Identity(FileInfoNative info)=>new(info.Volume,info.IndexHigh,info.IndexLow);
    static string FinalPath(SafeFileHandle h)
    {
        var value=new StringBuilder(32768);
        uint length=GetFinalPathNameByHandleW(h,value,(uint)value.Capacity,1);
        Require(length>0&&length<value.Capacity&&value.ToString().StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase),
            "canonical physical volume path unavailable");
        return value.ToString();
    }
    static bool IsNtfs(SafeFileHandle root)
    {
        var fs=new StringBuilder(64);
        return GetVolumeInformationByHandleW(root,null,0,out _,out _,out _,fs,(uint)fs.Capacity)&&
            fs.ToString().Equals("NTFS",StringComparison.Ordinal);
    }
    HeldDirectory AddDirectory(string openPath,string expectedPath,FileIdentity? expectedIdentity)
    {
        var handle=OpenNative(openPath,DirectoryRead,ShareRead,OpenExisting,DirectoryFlags);
        try
        {
            var info=Info(handle);
            var id=Identity(info);
            Require((info.Attributes&(DirectoryAttribute|ReparseAttribute))==DirectoryAttribute&&
                EqualPath(FinalPath(handle),expectedPath)&&(expectedIdentity is null||expectedIdentity==id),
                "directory identity/path differs");
            if(directories.Count>0)Require(id.Volume==directories[0].Identity.Volume,"directory crosses physical volume");
            var held=new HeldDirectory(handle,expectedPath,id);
            directories.Add(held);return held;
        }
        catch{handle.Dispose();throw;}
    }
    public void AssertDirectories()
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        foreach(var d in directories)
        {
            var info=Info(d.Handle);
            Require((info.Attributes&(DirectoryAttribute|ReparseAttribute))==DirectoryAttribute&&
                Identity(info)==d.Identity&&EqualPath(FinalPath(d.Handle),d.Path),"held directory identity or path changed");
        }
        void CheckLexical(string lexical,HeldDirectory expected)
        {
            using var handle=OpenNative(lexical,DirectoryRead,ShareRead,OpenExisting,DirectoryFlags);
            var info=Info(handle);
            Require((info.Attributes&(DirectoryAttribute|ReparseAttribute))==DirectoryAttribute&&
                Identity(info)==expected.Identity&&EqualPath(FinalPath(handle),expected.Path),"lexical directory no longer identifies held physical directory");
        }
        CheckLexical(Path.GetPathRoot(lexicalParent)!,directories[0]);
        CheckLexical(lexicalParent,parent);CheckLexical(lexicalInvocation,invocation);
        CheckLexical(lexicalStage,stage);CheckLexical(lexicalState,state);
    }

    // Selection reads are immutable inputs; never permit the selection input
    // itself to be owned by the metadata output directory under an alias.
    internal void RequireOutside(FileStream file)
    {
        AssertDirectories();
        var actual=FinalPath(file.SafeFileHandle);
        Require(!ManagedCandidateAppPlanContract.SameOrUnder(actual,parent.Path),"input overlaps metadata parent");
    }
    static string[] Enumerate(HeldDirectory directory)
    {
        // Win32 enumeration is direct and non-recursive; no managed path
        // normalization/reparse traversal and no wildcard from caller input.
        var names=new List<string>();
        var search=FindFirstFileW(Child(directory.Path,"*"),out var data);
        if(search.IsInvalid)
        {
            int error=Marshal.GetLastWin32Error();search.Dispose();
            if(error==2)return [];
            throw NativeError("directory enumeration failed");
        }
        using(search)
        {
            do
            {
                if(data.Name is not ("." or ".."))
                {
                    Require(names.Count<16,"controller directory entry budget exceeded");
                    names.Add(data.Name);
                }
            }
            while(FindNextFileW(search,out data));
            Require(Marshal.GetLastWin32Error()==18,"directory enumeration incomplete");
        }
        return names.ToArray();
    }
    void AssertInventory()
    {
        AssertDirectories();
        Require(Enumerate(parent).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{"invocation"})&&
            Enumerate(invocation).ToHashSet(StringComparer.Ordinal).SetEquals(
                new[]{"receipt-worker-stage","receipt-worker-state"}.Concat(files.Select(f=>f.Name)))&&
            Enumerate(stage).Length==0&&Enumerate(state).Length==0,"unexpected metadata or worker directory entries");
        foreach(var f in files)AssertFile(f);
        AssertDirectories();
    }
    public void AssertFresh()
    {
        Require(files.Count==0,"metadata scope already used");
        AssertInventory();
    }
    public void AssertComplete()
    {
        Require(files.Count==OrderedNames.Length,"incomplete proof metadata preparation");
        AssertInventory();
    }
    static FileIdentity CheckRegular(SafeFileHandle handle,string expected)
    {
        var info=Info(handle);
        Require((info.Attributes&(DirectoryAttribute|ReparseAttribute))==0&&info.Links==1&&EqualPath(FinalPath(handle),expected),
            "exact singly-linked regular metadata file required");
        return Identity(info);
    }
    static void AssertFile(HeldFile file)
    {
        Require(CheckRegular(file.Stream.SafeFileHandle,file.Path)==file.Identity&&file.Stream.Length==file.Bytes,
            "held metadata file identity or length changed");
        file.Stream.Position=0;
        Require(CryptographicOperations.FixedTimeEquals(SHA256.HashData(file.Stream),file.Sha),"held metadata bytes changed");
        file.Stream.Position=0;
    }
    internal void WriteNew(string name,byte[] bytes)
    {
        Require(files.Count<OrderedNames.Length&&name==OrderedNames[files.Count]&&bytes.Length is >0 and <=131072,
            "exact next bounded proof metadata artifact required");
        AssertInventory();
        string physical=Child(invocation.Path,name);
        // CREATE_NEW, no DELETE access, no overwrite, exact physical direct
        // child. Keep the opened output handle exclusive through all three
        // writes and final verification; a failure leaves evidence unapproved.
        var handle=OpenNative(physical,GenericRead|GenericWrite,0,CreateNew,FileFlags|WriteThrough);
        FileStream? file=null;bool retained=false;
        try
        {
            var identity=CheckRegular(handle,physical);
            Require(identity.Volume==invocation.Identity.Volume,"metadata file volume differs");
            file=new FileStream(handle,FileAccess.ReadWrite);
            AssertDirectories();
            Require(CheckRegular(file.SafeFileHandle,physical)==identity&&file.Length==0,"new metadata reservation changed");
            file.Write(bytes);file.Flush(true);
            var held=new HeldFile(file,name,physical,identity,SHA256.HashData(bytes),bytes.Length);
            AssertFile(held);files.Add(held);retained=true;
            AssertInventory();
        }
        catch{if(!retained){if(file is not null)file.Dispose();else handle.Dispose();}throw;}
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        for(int i=files.Count-1;i>=0;i--)files[i].Stream.Dispose();
        for(int i=directories.Count-1;i>=0;i--)directories[i].Handle.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileInfoNative
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;
        public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct FindData
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;
        public uint SizeHigh,SizeLow,Reserved0,Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=14)] public string AlternateName;
    }
    sealed class FindHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public FindHandle():base(true){}
        protected override bool ReleaseHandle()=>FindClose(handle);
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern SafeFileHandle CreateFileW(string name,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoNative information);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder name,uint capacity,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetVolumeInformationByHandleW(SafeFileHandle handle,StringBuilder? name,uint nameLength,
        out uint serial,out uint componentLength,out uint flags,StringBuilder fs,uint fsLength);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern FindHandle FindFirstFileW(string path,out FindData data);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool FindNextFileW(FindHandle handle,out FindData data);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool FindClose(IntPtr handle);
}
