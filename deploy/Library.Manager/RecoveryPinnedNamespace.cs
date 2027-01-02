using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Library.Manager;

// Private installed-workspace namespace. Every actual directory is held from
// its NTFS volume root, denying write/delete sharing, except the two exact
// controller/witness leaves and one explicitly selected promotion destination
// leaf. Those deny delete sharing while allowing authorized direct-child
// SQLite/witness operations or the independent no-replace native publication.
// Files are opened
// OPEN_REPARSE_POINT via the expected physical path, checked for a single link
// and exact path/identity, and held read-only while the child is alive.
internal sealed class RecoveryPinnedNamespace : IDisposable
{
    internal sealed record DirectoryPin(string Lexical,string Physical,SafeFileHandle Handle,Identity Id,
        bool MutableControllerLeaf=false,bool MutablePromotionDestination=false)
    {
        internal bool MutableLeaf=>MutableControllerLeaf||MutablePromotionDestination;
    }
    internal readonly record struct Identity(uint Volume,uint IndexHigh,uint IndexLow);
    sealed record FilePin(string Physical,FileStream Stream,Identity Id,long Bytes,string Sha);
    readonly Dictionary<string,DirectoryPin> dirs=new(StringComparer.Ordinal);
    readonly Dictionary<string,FilePin> files=new(StringComparer.Ordinal);
    static void Require([DoesNotReturnIf(false)] bool ok,string detail)
    {if(!ok)throw new IOException("Installed recovery namespace refused: "+detail+".");}
    static IOException Error()=>new("Installed recovery namespace refused: native handle open failed.");
    static string Child(string path,string name)=>path.TrimEnd('\\')+"\\"+name;
    internal static bool Under(string path,string parent)=>path.Equals(parent,StringComparison.OrdinalIgnoreCase)||
        path.StartsWith(parent.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
    static bool Same(string a,string b)=>a.Equals(b,StringComparison.Ordinal);
    static Identity Id(FileInfoNative x)=>new(x.Volume,x.IndexHigh,x.IndexLow);
    static FileInfoNative Info(SafeFileHandle handle)
    {Require(GetFileInformationByHandle(handle,out var info),"file identity unavailable");return info;}
    static string PathOf(SafeFileHandle handle)
    {
        var name=new StringBuilder(32768);uint count=GetFinalPathNameByHandleW(handle,name,(uint)name.Capacity,1);
        Require(count>0&&count<name.Capacity&&name.ToString().StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase),"canonical physical path unavailable");
        return name.ToString();
    }
    static SafeFileHandle Open(string path,uint access,uint flags,uint share=1)
    {
        var h=CreateFileW(path,access,share,IntPtr.Zero,3,flags,IntPtr.Zero);
        if(h.IsInvalid){h.Dispose();throw Error();}return h;
    }
    static void Component(string part)
    {
        Library.Companion.Scope.Relative(part);
        Require(!part.Contains('/')&&part.Length<=255,"exact single path component required");
    }
    DirectoryPin Add(string lexical,string physical,Identity? expected=null,bool mutableControllerLeaf=false,bool mutablePromotionDestination=false)
    {
        Require(!(mutableControllerLeaf&&mutablePromotionDestination),"exact directory pin purpose required");
        bool mutable=mutableControllerLeaf||mutablePromotionDestination;
        var h=Open(physical,0x81,0x02200000,mutable?3u:1u);
        try
        {
            var info=Info(h);var id=Id(info);
            Require((info.Attributes&0x410)==0x10&&Same(PathOf(h),physical)&&(expected is null||expected==id),"directory identity/path mismatch");
            Require(!dirs.Values.Any(p=>p.Id==id&&(p.MutableLeaf||mutable)),
                "mutable leaf already pinned or aliases an existing physical directory");
            var pin=new DirectoryPin(lexical,physical,h,id,mutableControllerLeaf,mutablePromotionDestination);dirs.Add(lexical,pin);return pin;
        }
        catch{h.Dispose();throw;}
    }
    // Private strict traversal admits the already verified volume root as
    // parent for a destination directly under the drive. Public PinDirectory
    // still requires an exact local non-root path.
    DirectoryPin PinStrictPath(string lexical)
    {
        string root=Path.GetPathRoot(lexical)!;
        Require(root.Length==3&&root[1]==':'&&root[2]=='\\',"local drive required");
        if(!dirs.TryGetValue(root,out var current))
        {
            using var dos=Open(root,0x81,0x02200000);
            var info=Info(dos);string physical=PathOf(dos);
            var fs=new StringBuilder(64);
            Require((info.Attributes&0x410)==0x10&&physical.EndsWith("}\\",StringComparison.Ordinal)&&
                GetVolumeInformationByHandleW(dos,null,0,out _,out _,out _,fs,(uint)fs.Capacity)&&fs.ToString()=="NTFS",
                "local NTFS volume root required");
            current=Add(root,physical,Id(info));
        }
        string path=root;
        if(lexical!=root)
        foreach(string component in lexical[root.Length..].Split('\\'))
        {
            Component(component);path=Child(path,component);
            if(!dirs.TryGetValue(path,out var next))
                next=Add(path,Child(current.Physical,component));
            Require(!next.MutableLeaf,"strict namespace cannot traverse or repin a mutable leaf");
            current=next;
        }
        // Exact lexical mapping independently checked while all ancestor
        // directory objects are held.
        AssertDirectory(current);
        return current;
    }
    public DirectoryPin PinDirectory(string lexical)=>
        PinStrictPath(Library.Execution.ManagedCandidateAppPlanContract.Absolute(lexical));

    void RequireStrictHeld(DirectoryPin pin)
    {
        Require(dirs.TryGetValue(pin.Lexical,out var exact)&&ReferenceEquals(exact,pin)&&!pin.MutableLeaf,
            "exact held strict directory required");
    }
    // This is not a general mutable directory option. Only the selected
    // non-root library destination leaf may allow WRITE sharing; every
    // ancestor is held strict. Neither DELETE access nor DELETE sharing is
    // granted, no existing pin is converted, and no child is traversable.
    internal DirectoryPin PinMutablePromotionDestination(string lexical)
    {
        lexical=Library.Execution.ManagedCandidateAppPlanContract.Absolute(lexical);
        _=Library.Execution.CatalogPromotionProvisionContract.LibraryRootId(lexical);
        string name=Path.GetFileName(lexical);Component(name);
        string parentPath=Path.GetDirectoryName(lexical)??throw Error();
        var parent=PinStrictPath(parentPath);RequireStrictHeld(parent);AssertDirectory(parent);
        Require(lexical==Child(parent.Lexical,name)&&!dirs.ContainsKey(lexical)&&!dirs.Values.Any(p=>p.MutablePromotionDestination),
            "one fresh exact promotion destination leaf required");
        var leaf=Add(lexical,Child(parent.Physical,name),mutablePromotionDestination:true);
        try
        {
            AssertDirectory(leaf);AssertDirectory(parent);
            Require(leaf.Id.Volume==parent.Id.Volume&&leaf.Id!=parent.Id,"promotion destination leaf physical identity differs");
            return leaf;
        }
        catch
        {
            dirs.Remove(lexical);leaf.Handle.Dispose();throw;
        }
    }
    // No generic mutable directory option. The installed candidate controller
    // owns exactly these two direct children of its already-held strict
    // admission parent. Keep all ancestors strict; never grant DELETE share,
    // repin an existing strict leaf, or allow artifact traversal below it.
    internal DirectoryPin PinMutableControllerLeaf(DirectoryPin parent,string name)
    {
        Require(name is "controller-state" or "admin-witness","only exact controller/witness leaf names are mutable");
        Require(dirs.TryGetValue(parent.Lexical,out var existing)&&ReferenceEquals(existing,parent)&&!parent.MutableLeaf,
            "exact previously held strict controller parent required");
        string parentName=Path.GetFileName(parent.Lexical);
        string prefix=Library.Execution.ManagedCandidateAppPlanContract.FullTitleParentPrefix;
        Require(parentName.StartsWith(prefix,StringComparison.Ordinal)&&
            Guid.TryParseExact(parentName[prefix.Length..],"N",out var id)&&id!=Guid.Empty&&parentName[prefix.Length..]==id.ToString("N"),
            "exact strict full-title controller parent required");
        AssertDirectory(parent);Component(name);
        var lexical=Child(parent.Lexical,name);var physical=Child(parent.Physical,name);
        Require(!dirs.ContainsKey(lexical),"controller leaf already pinned");
        var leaf=Add(lexical,physical,mutableControllerLeaf:true);
        try
        {
            AssertDirectory(leaf);AssertDirectory(parent);
            Require(leaf.Id.Volume==parent.Id.Volume&&leaf.Id!=parent.Id,"controller leaf physical identity differs");
            return leaf;
        }
        catch
        {
            dirs.Remove(lexical);leaf.Handle.Dispose();throw;
        }
    }
    void AssertDirectory(DirectoryPin pin)
    {
        var info=Info(pin.Handle);
        Require((info.Attributes&0x410)==0x10&&Id(info)==pin.Id&&Same(PathOf(pin.Handle),pin.Physical),"pinned directory changed");
        using var lexical=Open(pin.Lexical,0x81,0x02200000,pin.MutableLeaf?3u:1u);
        var check=Info(lexical);
        Require((check.Attributes&0x410)==0x10&&Id(check)==pin.Id&&Same(PathOf(lexical),pin.Physical),"lexical mapping changed");
    }
    internal FileStream PinFile(string path,string sha,long? exactBytes=null)
    {
        Require(Bundle.Digest(sha),"exact file digest required");
        path=Library.Execution.ManagedCandidateAppPlanContract.Absolute(path);
        var owner=PinDirectory(Path.GetDirectoryName(path)!);string name=Path.GetFileName(path);Component(name);
        if(files.TryGetValue(path,out var already))
        {
            Require(already.Sha==sha&&(exactBytes is null||already.Bytes==exactBytes),"conflicting pinned artifact");
            already.Stream.Position=0;return already.Stream;
        }
        string physical=Child(owner.Physical,name);
        var h=Open(physical,0x80000000,0x00200000);FileStream? stream=null;
        try
        {
            var info=Info(h);var identity=Id(info);
            Require((info.Attributes&0x410)==0&&info.Links==1&&Same(PathOf(h),physical)&&identity.Volume==owner.Id.Volume,"exact singly-linked artifact required");
            stream=new FileStream(h,FileAccess.Read);
            long bytes=stream.Length;
            Require(bytes is >0 and <=(512L<<20)&&(exactBytes is null||bytes==exactBytes)&&Bundle.Hash(stream)==sha,"pinned artifact bytes differ");
            stream.Position=0;
            files.Add(path,new(physical,stream,identity,bytes,sha));return stream;
        }
        catch{if(stream is not null)stream.Dispose();else h.Dispose();throw;}
    }
    internal Identity AssertLease(DirectoryPin owner,FileStream lease)
    {
        RequireStrictHeld(owner);AssertDirectory(owner);
        Require(lease.CanRead&&lease.CanWrite,"exact live installation lease required");
        var handle=lease.SafeFileHandle;var info=Info(handle);var identity=Id(info);
        Require((info.Attributes&0x410)==0&&info.Links==1&&identity.Volume==owner.Id.Volume&&
            Same(PathOf(handle),Child(owner.Physical,"manager.lock")),"installation lease is not the exact pinned existing file");
        return identity;
    }
    internal sealed record LaunchImage(string Lexical,string Native);
    static string NativePathOf(SafeFileHandle handle)
    {
        // QueryFullProcessImageNameW(PROCESS_NAME_NATIVE) reports this same
        // NT device namespace for the actual suspended image, not its DOS alias.
        var name=new StringBuilder(32768);uint count=GetFinalPathNameByHandleW(handle,name,(uint)name.Capacity,2);
        Require(count>0&&count<name.Capacity&&name.ToString().StartsWith(@"\Device\",StringComparison.Ordinal),"native image path unavailable");
        return name.ToString();
    }
    internal LaunchImage VerifiedLaunchImage(string lexical)
    {
        // CreateProcessW refuses a Volume-GUID application name (87). The
        // only allowed DOS launch spelling is the canonical alias of the
        // already-held exact file, independently reopened under pinned
        // ancestors. Never accept a fallback path or caller-supplied alias.
        Require(files.TryGetValue(lexical,out var pin),"launch artifact not pinned");
        var owner=PinDirectory(Path.GetDirectoryName(lexical)!);AssertDirectory(owner);
        var info=Info(pin.Stream.SafeFileHandle);
        Require((info.Attributes&0x410)==0&&info.Links==1&&Id(info)==pin.Id&&Same(PathOf(pin.Stream.SafeFileHandle),pin.Physical),"launch artifact identity changed");
        using var dos=Open(lexical,0x80000000,0x00200000);
        var check=Info(dos);string native=NativePathOf(pin.Stream.SafeFileHandle);
        Require((check.Attributes&0x410)==0&&check.Links==1&&Id(check)==pin.Id&&Same(PathOf(dos),pin.Physical)&&
            Same(NativePathOf(dos),native),"launch alias does not resolve to held artifact");
        return new(lexical,native);
    }
    internal string[] Names(DirectoryPin dir)
    {
        RequireStrictHeld(dir);AssertDirectory(dir);
        var names=new List<string>();
        var search=FindFirstFileW(Child(dir.Physical,"*"),out var data);
        if(search.IsInvalid)
        {
            int error=Marshal.GetLastWin32Error();search.Dispose();
            if(error==2)return [];
            throw new IOException("Installed recovery namespace refused: directory enumeration failed.");
        }
        using(search)
        {
            do
            {
                if(data.Name is not ("." or ".."))
                {Require(names.Count<4000,"bounded package directory listing");names.Add(data.Name);}
            }while(FindNextFileW(search,out data));
            Require(Marshal.GetLastWin32Error()==18,"directory enumeration incomplete");
        }
        AssertDirectory(dir);return names.ToArray();
    }
    internal void CreateFreshDirectory(DirectoryPin parent,string name)
    {
        RequireStrictHeld(parent);Component(name);
        Require(name.StartsWith("library-recovery-runtime-",StringComparison.Ordinal)&&
            Guid.TryParseExact(name["library-recovery-runtime-".Length..],"N",out var id)&&id!=Guid.Empty,
            "fixed fresh recovery runtime directory");
        AssertDirectory(parent);
        // Exact physical namespace, create only; collision never adopted.
        Require(CreateDirectoryW(Child(parent.Physical,name),IntPtr.Zero),"fresh runtime directory creation failed");
        AssertDirectory(parent);
    }
    // Only the trusted local Manager writes a public per-job ordinary
    // authority receipt. Exact physical directory and CREATE_NEW; there is
    // no overwrite or generic path writer. The private key stays in Docker.
    internal FileStream CreateOrdinaryCatalogAuthority(DirectoryPin installation,string jobId,byte[] bytes,string approvedSha)
    {
        Require(bytes is {Length:>0 and <=Library.Execution.InstalledCatalogCurrency.MaximumAuthorityBytes}&&
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes))==approvedSha,"exact bounded returned public authority");
        RequireStrictHeld(installation);AssertDirectory(installation);
        var owner=PinDirectory(Child(installation.Lexical,"configuration"));
        Require(owner.Physical==Child(installation.Physical,"configuration"),"exact installed configuration namespace");
        string name=Library.Execution.InstalledCatalogCurrency.AuthorityFileName(jobId,true);
        Component(name);AssertDirectory(owner);
        string physical=Child(owner.Physical,name),lexical=Child(owner.Lexical,name);
        var handle=CreateFileW(physical,0xC0000000,0,IntPtr.Zero,1,0x80200000,IntPtr.Zero);
        if(handle.IsInvalid){handle.Dispose();throw Error();}
        Identity identity;
        using(var file=new FileStream(handle,FileAccess.ReadWrite))
        {
            var info=Info(file.SafeFileHandle);identity=Id(info);
            Require((info.Attributes&0x410)==0&&info.Links==1&&identity.Volume==owner.Id.Volume&&PathOf(file.SafeFileHandle)==physical,
                "created exact single-link authority file identity");
            file.Write(bytes);file.Flush(true);file.Position=0;
            Require(file.Length==bytes.Length&&Bundle.Hash(file)==approvedSha&&Id(Info(file.SafeFileHandle))==identity&&PathOf(file.SafeFileHandle)==physical,
                "public authority exact write/readback differs");
        }
        var held=PinFile(lexical,approvedSha,bytes.Length);
        Require(Id(Info(held.SafeFileHandle))==identity,"created authority file was replaced");
        AssertDirectory(owner);return held;
    }

    // Only a newly created fixed credential workspace can be written.
    // Direct CREATE_NEW + flushed readback avoids a rename under held
    // strict directory handles; an interrupted file is never adopted.
    internal const string ReviewCredentialPrefix="library-review-access-";
    internal DirectoryPin CreateReviewCredentialRoot(DirectoryPin scratch,string id)
    {
        RequireStrictHeld(scratch);
        Require(Guid.TryParseExact(id,"N",out var parsed)&&parsed!=Guid.Empty&&parsed.ToString("N")==id,"canonical credential identifier");
        AssertDirectory(scratch);string name=ReviewCredentialPrefix+id;
        Require(CreateDirectoryW(Child(scratch.Physical,name),IntPtr.Zero),"fresh review credential directory creation failed");
        var owner=PinDirectory(Child(scratch.Lexical,name));AssertDirectory(scratch);
        Require(owner.Physical==Child(scratch.Physical,name)&&Names(owner).Length==0,"fresh exact empty credential directory");
        return owner;
    }
    static bool ReviewCredential(DirectoryPin owner)
    {
        string name=Path.GetFileName(owner.Lexical);
        return !owner.MutableLeaf&&name.StartsWith(ReviewCredentialPrefix,StringComparison.Ordinal)&&
            Guid.TryParseExact(name[ReviewCredentialPrefix.Length..],"N",out var id)&&id!=Guid.Empty&&name==ReviewCredentialPrefix+id.ToString("N");
    }
    internal FileStream CreateReviewWorkerLease(DirectoryPin owner)
    {
        Require(ReviewCredential(owner)&&Names(owner).Length==0,"fresh exact credential lease required");
        string physical=Child(owner.Physical,"worker.lock");
        var handle=CreateFileW(physical,0xC0000000,0,IntPtr.Zero,1,0x80200000,IntPtr.Zero);
        if(handle.IsInvalid){handle.Dispose();throw Error();}
        var file=new FileStream(handle,FileAccess.ReadWrite);
        try{AssertReviewWorkerLease(owner,file);return file;}catch{file.Dispose();throw;}
    }
    internal void AssertReviewWorkerLease(DirectoryPin owner,FileStream file)
    {
        AssertDirectory(owner);
        var info=Info(file.SafeFileHandle);
        Require(ReviewCredential(owner)&&file.CanRead&&file.CanWrite&&(info.Attributes&0x410)==0&&info.Links==1&&
            Id(info).Volume==owner.Id.Volume&&PathOf(file.SafeFileHandle)==Child(owner.Physical,"worker.lock"),"exact held review worker lock required");
    }
    // The previous credential is only observed; never open its lock for
    // writing, create a missing lock, decrypt its secret, or reuse its token.
    internal FileStream OpenPreviousReviewLease(DirectoryPin owner)
    {
        Require(ReviewCredential(owner)&&Names(owner).ToHashSet(StringComparer.Ordinal).SetEquals(
            new[]{"worker.lock","worker-access.dpapi","api-profile.json","review-access-provision.json"}),
            "exact complete previous credential directory required");
        string physical=Child(owner.Physical,"worker.lock");
        var handle=Open(physical,0x80000000,0x00200000,0);
        var file=new FileStream(handle,FileAccess.Read);
        try{AssertPreviousReviewLease(owner,file);return file;}catch{file.Dispose();throw;}
    }
    internal void AssertPreviousReviewLease(DirectoryPin owner,FileStream file)
    {
        AssertDirectory(owner);
        var info=Info(file.SafeFileHandle);
        Require(ReviewCredential(owner)&&file.CanRead&&!file.CanWrite&&file.Length==0&&(info.Attributes&0x410)==0&&info.Links==1&&
            Id(info).Volume==owner.Id.Volume&&PathOf(file.SafeFileHandle)==Child(owner.Physical,"worker.lock"),"exact read-only prior worker lock required");
    }
    internal FileStream PinPreviousReviewFile(DirectoryPin owner,FileStream lease,string name)
    {
        AssertPreviousReviewLease(owner,lease);
        int cap=name switch{"worker-access.dpapi"=>32768,"api-profile.json"=>8192,"review-access-provision.json"=>4096,_=>0};
        Require(cap>0,"only fixed previous credential metadata or protected bytes");
        string physical=Child(owner.Physical,name),lexical=Child(owner.Lexical,name);
        Require(!files.ContainsKey(lexical),"previous credential file already independently pinned");
        var handle=Open(physical,0x80000000,0x00200000);
        FileStream? file=null;
        try
        {
            var info=Info(handle);var identity=Id(info);
            Require((info.Attributes&0x410)==0&&info.Links==1&&identity.Volume==owner.Id.Volume&&PathOf(handle)==physical,"exact regular previous credential leaf required");
            file=new FileStream(handle,FileAccess.Read);long bytes=file.Length;
            Require(bytes>0&&bytes<=cap,"bounded exact previous credential leaf required");
            string sha=Bundle.Hash(file);file.Position=0;
            files.Add(lexical,new(physical,file,identity,bytes,sha));AssertPreviousReviewLease(owner,lease);return file;
        }
        catch{if(file is not null)file.Dispose();else handle.Dispose();throw;}
    }

    internal FileStream CreateReviewCredentialFile(DirectoryPin owner,FileStream lease,string name,byte[] bytes)
    {
        AssertReviewWorkerLease(owner,lease);
        string[] names=["worker.lock","worker-access.dpapi","api-profile.json","review-access-provision.json"];
        int index=Array.IndexOf(names,name);
        Require(index>=1&&Names(owner).ToHashSet(StringComparer.Ordinal).SetEquals(names.Take(index))&&
            bytes is {Length:>0}&&bytes.Length<=(index==1?32768:8192),"fixed exact credential file sequence and byte budget required");
        string sha=Convert.ToHexStringLower(SHA256.HashData(bytes));string physical=Child(owner.Physical,name),lexical=Child(owner.Lexical,name);
        var handle=CreateFileW(physical,0xC0000000,0,IntPtr.Zero,1,0x80200000,IntPtr.Zero);
        if(handle.IsInvalid){handle.Dispose();throw Error();}
        Identity identity;
        using(var file=new FileStream(handle,FileAccess.ReadWrite))
        {
            var info=Info(file.SafeFileHandle);identity=Id(info);
            Require((info.Attributes&0x410)==0&&info.Links==1&&identity.Volume==owner.Id.Volume&&PathOf(file.SafeFileHandle)==physical,"exact created credential identity");
            file.Write(bytes);file.Flush(true);file.Position=0;
            Require(file.Length==bytes.Length&&Bundle.Hash(file)==sha&&Id(Info(file.SafeFileHandle))==identity&&PathOf(file.SafeFileHandle)==physical,"exact credential readback differs");
        }
        var held=PinFile(lexical,sha,bytes.Length);
        Require(Id(Info(held.SafeFileHandle))==identity,"created credential file replaced");
        AssertReviewWorkerLease(owner,lease);return held;
    }

    // Local wizard may create only the exact fresh candidate metadata
    // skeleton. No arbitrary recursive directory creation or adoption.
    internal DirectoryPin CreateCandidateSkeleton(DirectoryPin scratch,string id)
    {
        RequireStrictHeld(scratch);
        Require(Guid.TryParseExact(id,"N",out var parsed)&&parsed!=Guid.Empty&&parsed.ToString("N")==id,
            "canonical fresh candidate identifier");
        DirectoryPin ChildNew(DirectoryPin parent,string name)
        {
            Component(name);AssertDirectory(parent);
            Require(CreateDirectoryW(Child(parent.Physical,name),IntPtr.Zero),"fresh candidate directory creation failed");
            AssertDirectory(parent);
            var created=PinDirectory(Child(parent.Lexical,name));
            Require(created.Physical==Child(parent.Physical,name)&&Names(created).Length==0,"new exact empty candidate directory");
            return created;
        }
        var root=ChildNew(scratch,Library.Execution.ManagedCandidateAppPlanContract.FullTitleParentPrefix+id);
        var invocation=ChildNew(root,"invocation");
        _=ChildNew(invocation,"receipt-worker-stage");_=ChildNew(invocation,"receipt-worker-state");
        return root;
    }

    internal const string PromotionWorkspacePrefix=Library.Execution.CatalogPromotionPathBudget.WorkspacePrefix;
    // A separately approved fresh local metadata workspace only. Exact
    // four sibling roles, no arbitrary directory creation or adoption.
    internal DirectoryPin CreatePromotionSkeleton(DirectoryPin scratch,string id)
    {
        Require(Guid.TryParseExact(id,"N",out var parsed)&&parsed!=Guid.Empty&&parsed.ToString("N")==id,
            "canonical fresh promotion identifier");
        Require(dirs.TryGetValue(scratch.Lexical,out var existing)&&ReferenceEquals(existing,scratch)&&!scratch.MutableLeaf,
            "exact held scratch parent required");
        DirectoryPin ChildNew(DirectoryPin parent,string name)
        {
            Component(name);AssertDirectory(parent);
            Require(CreateDirectoryW(Child(parent.Physical,name),IntPtr.Zero),"fresh promotion directory creation failed");
            AssertDirectory(parent);var created=PinDirectory(Child(parent.Lexical,name));
            Require(created.Physical==Child(parent.Physical,name)&&Names(created).Length==0,"new exact empty promotion directory");
            return created;
        }
        var root=ChildNew(scratch,PromotionWorkspacePrefix+id);
        foreach(string name in new[]{"review","journal","receipt","runtime"})_=ChildNew(root,name);
        return root;
    }

    // Compare actual inventory (including directory entries) with every
    // exactly listed fixed-subtree artifact; unlisted DLL/config/static
    // assets, links, case aliases or empty directories fail closed.
    internal void PinInventory(string root,IReadOnlyList<Artifact> artifacts)
    {
        var expected=artifacts.ToDictionary(x=>x.Path,StringComparer.Ordinal);
        void Visit(DirectoryPin dir,string relative)
        {
            var discovered=Names(dir);
            Require(discovered.Distinct(StringComparer.OrdinalIgnoreCase).Count()==discovered.Length,"case-colliding package names");
            foreach(string name in discovered)
            {
                Component(name);string child=Child(dir.Lexical,name);
                string rel=relative.Length==0?name:relative+"/"+name;
                if(expected.Remove(rel,out var a))PinFile(child,a.Sha256,a.Bytes);
                else
                {
                    Require(expected.Keys.Any(x=>x.StartsWith(rel+"/",StringComparison.Ordinal)),"unlisted package entry");
                    Visit(PinDirectory(child),rel);
                }
            }
        }
        Visit(PinDirectory(root),"");
        Require(expected.Count==0,"missing package artifact");
    }
    public void AssertAll(bool rehash=false)
    {
        foreach(var dir in dirs.Values)AssertDirectory(dir);
        foreach(var file in files.Values)
        {
            var info=Info(file.Stream.SafeFileHandle);
            Require((info.Attributes&0x410)==0&&info.Links==1&&Id(info)==file.Id&&Same(PathOf(file.Stream.SafeFileHandle),file.Physical)&&
                file.Stream.Length==file.Bytes,"pinned file identity changed");
            if(rehash){file.Stream.Position=0;Require(Bundle.Hash(file.Stream)==file.Sha,"pinned file hash changed");file.Stream.Position=0;}
        }
    }
    public void Dispose()
    {
        foreach(var f in files.Values)f.Stream.Dispose();files.Clear();
        foreach(var d in dirs.Values.Reverse())d.Handle.Dispose();dirs.Clear();
    }
    [StructLayout(LayoutKind.Sequential)] struct FileInfoNative
    {public uint Attributes;public System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct FindData
    {
        public uint Attributes;public System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;
        public uint SizeHigh,SizeLow,Reserved0,Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=14)] public string AlternateName;
    }
    sealed class FindHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public FindHandle():base(true){}
        protected override bool ReleaseHandle()=>FindClose(handle);
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool CreateDirectoryW(string path,IntPtr security);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern FindHandle FindFirstFileW(string path,out FindData data);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool FindNextFileW(FindHandle handle,out FindData data);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool FindClose(IntPtr handle);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoNative info);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder name,uint size,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetVolumeInformationByHandleW(SafeFileHandle handle,StringBuilder? name,uint nameLength,out uint serial,out uint componentLength,out uint flags,StringBuilder fs,uint fsLength);
}
