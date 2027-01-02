using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Library.Api;

// Fixed local NTFS controller namespace only. Opens the volume root first,
// then each directory by its physical Volume GUID path. Every directory is
// held against write/delete sharing through the controller lifetime; every
// file operation is one exact direct child of a pinned directory. Never
// follows a reparse point, short-name alias, hard link or arbitrary path.
internal sealed class WindowsRecoveryControllerScope : IDisposable
{
    // FILE_READ_ATTRIBUTES alone bypasses ordinary sharing enforcement:
    // actually request FILE_LIST_DIRECTORY (read-data for a directory) on
    // every held directory and alias check, without any write/delete access.
    const uint DirectoryRead=0x81, GenericRead=0x80000000, GenericWrite=0x40000000;
    const uint ShareRead=1, OpenExisting=3, CreateNew=1;
    const uint DirectoryFlags=0x02200000, FileFlags=0x00200000, WriteThrough=0x80000000;
    const uint DirectoryAttribute=0x10, ReparseAttribute=0x400;
    const string StateName="recovery-controller-state";
    const string PlanName="managed-recovery-plan.json", InvocationName="recovery-invocation.json";
    internal readonly record struct FileIdentity(uint Volume,uint IndexHigh,uint IndexLow);
    sealed record HeldDirectory(SafeFileHandle Handle,string Path,FileIdentity Identity);
    sealed record HeldFile(bool Parent,string Name,string Path,FileIdentity Identity);
    readonly List<HeldDirectory> directories=[];
    readonly ConditionalWeakTable<FileStream,HeldFile> files=new();
    readonly string lexicalParent;
    readonly HeldDirectory parent;
    HeldDirectory? state;
    bool disposed;

    static void Require([DoesNotReturnIf(false)] bool ok,string reason)
    {
        if(!ok)throw new IOException("Recovery controller namespace refused: "+reason);
    }
    // No OS error text, raw path or native handle value is exposed.
    static IOException NativeError(string operation)=>new("Recovery controller namespace refused: "+operation+".");
    static bool EqualPath(string x,string y)=>string.Equals(x,y,StringComparison.Ordinal);
    static string Child(string root,string name)=>root.TrimEnd('\\')+"\\"+name;

    public WindowsRecoveryControllerScope(string parent)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Recovery controller scope requires Windows NTFS.");
        Require(!string.IsNullOrWhiteSpace(parent)&&Path.IsPathFullyQualified(parent)&&parent.Length>=4&&
            char.IsAsciiLetter(parent[0])&&parent[1]==':'&&parent[2]=='\\'&&!parent[3..].Contains(':')&&!parent.Contains('/'),
            "canonical local drive directory");
        string full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        Require(full==parent&&Path.GetPathRoot(full)!=full,"canonical non-root parent");
        lexicalParent=parent;
        try
        {
            string root=Path.GetPathRoot(parent)!;
            using var initial=OpenNative(root,DirectoryRead,ShareRead,OpenExisting,DirectoryFlags);
            var rootInfo=Info(initial);
            Require((rootInfo.Attributes&(DirectoryAttribute|ReparseAttribute))==DirectoryAttribute,"ordinary volume root");
            var volumePath=FinalPath(initial);
            Require(IsVolumeRoot(volumePath),"exact volume GUID root");
            Require(IsNtfs(initial),"local NTFS volume required");
            // Open the physical volume root while the DOS root handle is
            // still held. Thereafter all traversal uses its stable namespace.
            AddDirectory(volumePath,volumePath,Identity(rootInfo));
            string current=volumePath;
            foreach(string part in parent[root.Length..].Split('\\'))
            {
                ValidateComponent(part);
                current=Child(current,part);
                AddDirectory(current,current,null);
            }
            this.parent=directories[^1];
            AssertDirectories();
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
    static void StateFileName(string name)
    {
        ValidateComponent(name);
        Require(name=="attempt.lock"||(name.Length==10&&name.EndsWith(".json",StringComparison.Ordinal)&&
            name[..5].All(char.IsAsciiDigit)&&int.TryParse(name[..5],out int i)&&i<32768),"unexpected recovery controller file name");
    }
    static void ParentFileName(string name)
    {
        ValidateComponent(name);
        Require(name is PlanName or InvocationName,"unexpected recovery plan file name");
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
                Identity(info)==d.Identity&&EqualPath(FinalPath(d.Handle),d.Path),"pinned directory identity/path changed");
        }
        // The app and shared plan contract may still consult the DOS parent.
        // Re-resolve it while all physical directory identities are held.
        using var lexicalRoot=OpenNative(Path.GetPathRoot(lexicalParent)!,DirectoryRead,ShareRead,OpenExisting,DirectoryFlags);
        var rootInfo=Info(lexicalRoot);
        Require((rootInfo.Attributes&(DirectoryAttribute|ReparseAttribute))==DirectoryAttribute&&
            Identity(rootInfo)==directories[0].Identity&&EqualPath(FinalPath(lexicalRoot),directories[0].Path),
            "lexical drive no longer identifies pinned volume root");
        using var lexical=OpenNative(lexicalParent,DirectoryRead,ShareRead,OpenExisting,DirectoryFlags);
        var observed=Info(lexical);
        Require((observed.Attributes&(DirectoryAttribute|ReparseAttribute))==DirectoryAttribute&&
            Identity(observed)==parent.Identity&&EqualPath(FinalPath(lexical),parent.Path),"lexical parent no longer identifies pinned directory");
    }
    public void CreateState(string name)
    {
        Require(name==StateName&&state is null,"exact fresh controller state directory required");
        AssertDirectories();
        string path=Child(parent.Path,name);
        // No Directory.CreateDirectory recursion or pre-existing directory
        // adoption. Creation and subsequent no-reparse open are in the exact
        // held physical namespace.
        if(!CreateDirectoryW(path,IntPtr.Zero))throw NativeError("fresh controller directory creation failed");
        state=AddDirectory(path,path,null);
        AssertDirectories();
        Require(Names().Length==0,"new controller state is not empty");
    }

    HeldDirectory State()
    {AssertDirectories();return state??throw new IOException("Recovery controller namespace refused: state not created.");}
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
                    Require(names.Count<32770,"controller directory entry budget exceeded");
                    names.Add(data.Name);
                }
            }
            while(FindNextFileW(search,out data));
            Require(Marshal.GetLastWin32Error()==18,"directory enumeration incomplete");
        }
        return names.ToArray();
    }
    public string[] Names()
    {var names=Enumerate(State());AssertDirectories();return names;}
    public string[] ParentNames()
    {AssertDirectories();var names=Enumerate(parent);AssertDirectories();return names;}

    static FileIdentity CheckRegular(SafeFileHandle handle,string expected)
    {
        var info=Info(handle);
        Require((info.Attributes&(DirectoryAttribute|ReparseAttribute))==0&&info.Links==1&&EqualPath(FinalPath(handle),expected),
            "exact singly-linked regular file required");
        return Identity(info);
    }
    static void HistoryFileName(string name)
    {
        ValidateComponent(name);
        Require(name==ManagedCandidateAppPlanContract.PlanName||CatalogStagingReviewContract.IsCanonicalFileName(name),
            "unexpected staging history review file name");
    }
    FileStream Open(string name,bool inParent,bool create,bool history=false)
    {
        if(history){Require(inParent&&!create,"history files are read only");HistoryFileName(name);}
        else if(inParent)ParentFileName(name);else StateFileName(name);
        var owner=inParent?parent:State();
        AssertDirectories();
        string path=Child(owner.Path,name);
        var handle=OpenNative(path,create?GenericRead|GenericWrite:GenericRead,create?0u:ShareRead,
            create?CreateNew:OpenExisting,FileFlags|(create?WriteThrough:0));
        FileStream? stream=null;
        try
        {
            var identity=CheckRegular(handle,path);
            Require(identity.Volume==owner.Identity.Volume,"file crossed physical volume");
            stream=new FileStream(handle,create?FileAccess.ReadWrite:FileAccess.Read);
            files.Add(stream,new(inParent,name,path,identity));
            Assert(stream,name,inParent,history);
            return stream;
        }
        catch
        {
            if(stream is not null)stream.Dispose();else handle.Dispose();
            throw;
        }
    }
    public FileStream CreateFileNew(string name)=>Open(name,false,true);
    public FileStream OpenRead(string name)=>Open(name,false,false);
    public FileStream OpenParentRead(string name)=>Open(name,true,false);
    // Separate fixed read-only installation identity artifacts. This does
    // not change recovery-controller file or state creation allowlists.
    internal string SupervisorPhysicalRoot{get{AssertDirectories();return parent.Path;}}
    internal FileStream OpenSupervisorRead(string name)
    {
        ValidateComponent(name);
        const string prefix="candidate-currency-authority-";
        bool ordinaryAuthority=name.StartsWith(prefix,StringComparison.Ordinal)&&name.EndsWith(".json",StringComparison.Ordinal)&&
            name.Length==prefix.Length+32+5&&Guid.TryParseExact(name[prefix.Length..^5],"N",out var authorityId)&&
            authorityId!=Guid.Empty&&name==prefix+authorityId.ToString("N")+".json";
        Require(name is "installation.json" or "release.json" or "Library.Manager.exe" or "Library.Api.exe" or "candidate-currency-authority.json"||
            ordinaryAuthority||name.Length==13&&name.EndsWith(".json",StringComparison.Ordinal)&&name[..8].All(char.IsAsciiDigit),
            "unexpected installed supervisor evidence filename");
        AssertDirectories();string physical=Child(parent.Path,name);
        var handle=OpenNative(physical,GenericRead,ShareRead,OpenExisting,FileFlags);
        try
        {
            var id=CheckRegular(handle,physical);
            Require(id.Volume==parent.Identity.Volume,"supervisor file crossed volume");
            return new FileStream(handle,FileAccess.Read);
        }
        catch{handle.Dispose();throw;}
    }

    // Separate read-only entry point, deliberately cannot create/reopen
    // arbitrary names or expand the existing recovery controller policy.
    internal FileStream OpenHistoryParentRead(string name)=>Open(name,true,false,history:true);
    FileIdentity Assert(FileStream file,string name,bool inParent,bool history=false)
    {
        AssertDirectories();
        if(history){Require(inParent,"history files are direct children");HistoryFileName(name);}
        else if(inParent)ParentFileName(name);else StateFileName(name);
        Require(file is not null&&file.CanRead&&file.CanSeek,"exact scope-owned native file handle required");
        if(!files.TryGetValue(file,out var held)||held.Parent!=inParent||held.Name!=name)
            throw new IOException("Recovery controller namespace refused: exact scope-owned file handle required.");
        var identity=CheckRegular(file.SafeFileHandle,held.Path);
        Require(identity==held.Identity,"native file identity changed");
        return identity;
    }
    public FileIdentity AssertFile(string name,FileStream file)=>Assert(file,name,false);
    public FileIdentity AssertParentFile(string name,FileStream file)=>Assert(file,name,true);
    internal FileIdentity AssertHistoryParentFile(string name,FileStream file)=>Assert(file,name,true,history:true);
    public void Dispose()
    {
        if(disposed)return;disposed=true;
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
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool CreateDirectoryW(string path,IntPtr security);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern FindHandle FindFirstFileW(string path,out FindData data);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool FindNextFileW(FindHandle handle,out FindData data);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool FindClose(IntPtr handle);
}
