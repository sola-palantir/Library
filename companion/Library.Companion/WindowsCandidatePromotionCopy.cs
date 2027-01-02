using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;
using Microsoft.Win32.SafeHandles;

namespace Library.Companion;

// This internal copy primitive is NOT catalog authority or media qualification.
// The caller must independently authenticate the staged candidate and obtain the
// exact outer promotion approval before calling. No API, CLI, import, or cleanup.
internal sealed record WindowsCandidatePromotionCopyPlan(
    int Version,string PromotionId,string JobId,string CatalogPromotionPlanSha256,
    WorkerSource Source,WorkerSource Staged,string SourceRoot,string StagedRoot,
    string LibraryRootId,string LibraryRoot,string JournalRoot,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? LibraryDirectoryIdentitySha256=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? JournalDirectoryIdentitySha256=null);

internal sealed record WindowsCandidatePromotionCopyEvidence(
    int Version,string PromotionId,string JobId,string CatalogPromotionPlanSha256,string CopyPlanSha256,
    WorkerSource Source,WorkerSource Staged,WorkerSource Final,string IntentSha256,
    string VerifiedSha256,string CompletedSha256,bool IndependentFinalReadback=true,
    bool OriginalRetained=true,bool StagedRetained=true,bool ArchiveEligible=false,bool Executable=false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? LibraryDirectoryIdentitySha256=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? JournalDirectoryIdentitySha256=null);

internal static class WindowsCandidatePromotionCopy
{
    const long MaximumBytes=100L<<30;
    const int BufferBytes=1<<20;
    internal const long FreeSpaceMargin=64L<<20;
    internal static async Task VerifyPinned(PromotionDirectory directory,WorkerSource expected,FileStream file,CancellationToken ct)
    {
        directory.AssertRegular(expected.RelativePath,file);
        Require(WindowsPublication.Observe(file,true)==expected.Observation&&file.Length==expected.Observation.Bytes,"exact retained physical observation changed");
        file.Position=0;using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);var buffer=new byte[1024*1024];long count=0;
        while(count<expected.Observation.Bytes)
        {int n=await file.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,expected.Observation.Bytes-count)),ct);Require(n>0,"retained physical bytes truncated");hash.AppendData(buffer,0,n);count+=n;}
        Require(file.ReadByte()==-1&&Convert.ToHexStringLower(hash.GetHashAndReset())==expected.Sha256&&WindowsPublication.Observe(file,true)==expected.Observation,
            "retained original/staging/publication bytes differ");
        directory.AssertRegular(expected.RelativePath,file);
    }
    internal static void RequireSpace(ulong available,long stagedBytes)
    {Require(stagedBytes is >0 and <=MaximumBytes&&available>=(ulong)(stagedBytes+FreeSpaceMargin),"insufficient destination space for exact staged bytes plus reserve");}
    internal static string Digest(WindowsCandidatePromotionCopyPlan plan)=>NativeReceiptRoundtrip.Digest(plan);
    internal static string Destination(string id)=>$"library-candidate-{id}.mkv";
    static void Require([DoesNotReturnIf(false)] bool condition,string detail)
    {if(!condition)throw new IOException("Candidate promotion copy refused: "+detail+".");}
    static bool GuidId(string s)=>Guid.TryParseExact(s,"N",out var id)&&id!=Guid.Empty&&s==id.ToString("N");
    static bool Sha(string s)=>s is {Length:64}&&s.Any(c=>c!='0')&&s.All(c=>char.IsAsciiHexDigitLower(c)||char.IsAsciiDigit(c));
    static bool RootId(string s)=>s is {Length:>0 and <=128}&&s.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_');
    static void CheckSource(WorkerSource value)
    {
        Require(value is not null&&RootId(value.RootId)&&Sha(value.Sha256)&&value.Observation is not null&&
            value.Observation.Bytes is >0 and <=MaximumBytes&&value.Observation.Ticks>0&&
            value.Observation.Identity is {Length:>0 and <=128},"invalid exact source observation");
        try{Scope.Relative(value.RelativePath);}
        catch(InvalidDataException){throw new IOException("Candidate promotion copy refused: unsafe relative source name.");}
        Require(!value.RelativePath.Contains('/')&&value.RelativePath.Length<=255,"source must be a direct child");
    }
    static string Hash(FileStream stream,long bytes,CancellationToken ct)
    {
        Require(stream.Length==bytes,"file length changed");stream.Position=0;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[BufferBytes];long count=0;
        while(count<bytes)
        {
            ct.ThrowIfCancellationRequested();
            int n=stream.Read(buffer,0,(int)Math.Min(buffer.Length,bytes-count));
            Require(n>0,"file truncated");hash.AppendData(buffer.AsSpan(0,n));count+=n;
        }
        Require(stream.ReadByte()==-1&&stream.Length==bytes,"file length changed");
        ct.ThrowIfCancellationRequested();stream.Position=0;
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
    static void Verify(PromotionDirectory root,WorkerSource value,FileStream file,CancellationToken ct)
    {
        root.AssertRegular(value.RelativePath,file);
        Require(WindowsPublication.Observe(file,true)==value.Observation&&Hash(file,value.Observation.Bytes,ct)==value.Sha256&&
            WindowsPublication.Observe(file,true)==value.Observation,"source/candidate observation or SHA differs");
        root.AssertRegular(value.RelativePath,file);
    }
    static bool Overlaps(string a,string b)=>ManagedCandidateAppPlanContract.SameOrUnder(a,b)||
        ManagedCandidateAppPlanContract.SameOrUnder(b,a);
    static string Journal(PromotionDirectory journal,string name,object record,List<FileStream> holds)
    {
        journal.AssertDirectories();
        Require(journal.Names().ToHashSet(StringComparer.Ordinal).SetEquals(
            new[]{"promotion-intent.json","promotion-verified.json","promotion-completed.json"}.Take(holds.Count)),
            "journal directory is not fresh or expected sequence differs");
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(record,ExecutionContract.Json);
        Require(bytes.Length is >0 and <=131072,"journal byte budget exceeded");
        var file=journal.Create(name,false);holds.Add(file);
        file.Write(bytes);file.Flush(true);file.Position=0;
        string sha=Convert.ToHexStringLower(SHA256.HashData(bytes));
        Require(Hash(file,bytes.Length,CancellationToken.None)==sha,"journal readback differs");
        journal.AssertRegular(name,file);
        Require(journal.Names().ToHashSet(StringComparer.Ordinal).SetEquals(
            new[]{"promotion-intent.json","promotion-verified.json","promotion-completed.json"}.Take(holds.Count)),
            "journal directory entry sequence changed");
        return sha;
    }
    // Once the intent is durable, failures leave every existing artifact in
    // place. A renamed final without completed evidence is NOT a completed
    // promotion; this method refuses state reuse and offers no retry/repair.
    internal static WindowsCandidatePromotionCopyEvidence Run(WindowsCandidatePromotionCopyPlan plan,
        string approvedCopyPlanSha256,string approvedCatalogPromotionPlanSha256,CancellationToken cancellation)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows NTFS promotion required.");
        Require(plan is not null&&plan.Version==1&&GuidId(plan.PromotionId)&&GuidId(plan.JobId)&&
            Sha(plan.CatalogPromotionPlanSha256)&&plan.CatalogPromotionPlanSha256==approvedCatalogPromotionPlanSha256&&
            Sha(approvedCopyPlanSha256)&&Digest(plan)==approvedCopyPlanSha256&&RootId(plan.LibraryRootId)&&
            (plan.LibraryDirectoryIdentitySha256 is null&&plan.JournalDirectoryIdentitySha256 is null||
                Sha(plan.LibraryDirectoryIdentitySha256!)&&Sha(plan.JournalDirectoryIdentitySha256!)&&plan.LibraryDirectoryIdentitySha256!=plan.JournalDirectoryIdentitySha256),
            "exact independently approved immutable copy plan required");
        CheckSource(plan.Source);CheckSource(plan.Staged);
        Require(new[]{plan.Source.RootId,plan.Staged.RootId,plan.LibraryRootId}.Distinct(StringComparer.OrdinalIgnoreCase).Count()==3&&
            plan.Source.Observation.Identity!=plan.Staged.Observation.Identity,"distinct source/stage/library roles required");
        var roots=new[]{plan.SourceRoot,plan.StagedRoot,plan.LibraryRoot,plan.JournalRoot}.Select(ManagedCandidateAppPlanContract.Absolute).ToArray();
        for(int i=0;i<roots.Length;i++)for(int j=i+1;j<roots.Length;j++)Require(!Overlaps(roots[i],roots[j]),"overlapping local roots");
        CatalogPromotionPathBudget.ValidateFreshCopy(roots[2],roots[3]);
        cancellation.ThrowIfCancellationRequested();
        using var sourceRoot=new PromotionDirectory(roots[0]);
        using var stageRoot=new PromotionDirectory(roots[1]);
        using var library=PromotionDirectory.ForPublicationDestination(roots[2],plan.PromotionId);
        using var journal=new PromotionDirectory(roots[3]);
        var scopes=new[]{sourceRoot,stageRoot,library,journal};
        for(int i=0;i<scopes.Length;i++)for(int j=i+1;j<scopes.Length;j++)
            Require(!Overlaps(scopes[i].Physical,scopes[j].Physical),"overlapping physical roots");
        void CheckRoots()
        {
            foreach(var scope in scopes)scope.AssertDirectories();
            if(plan.LibraryDirectoryIdentitySha256 is {} expected)library.RequireDirectoryIdentity(expected);
            if(plan.JournalDirectoryIdentitySha256 is {} expectedJournal)journal.RequireDirectoryIdentity(expectedJournal);
        }
        string destination=Destination(plan.PromotionId),partial=destination+".partial";
        CheckRoots();Require(journal.Names().Length==0,"fresh journal root required");
        library.RequireAbsent(destination);library.RequireAbsent(partial);RequireSpace(library.AvailableFreeBytes(),plan.Staged.Observation.Bytes);
        using var source=sourceRoot.Read(plan.Source.RelativePath);
        using var staged=stageRoot.Read(plan.Staged.RelativePath);
        Verify(sourceRoot,plan.Source,source,cancellation);Verify(stageRoot,plan.Staged,staged,cancellation);
        cancellation.ThrowIfCancellationRequested();CheckRoots();
        var journals=new List<FileStream>();
        try
        {
            string intent=Journal(journal,"promotion-intent.json",new{version=1,plan,copyPlanSha256=approvedCopyPlanSha256,destination,partial},journals);
            cancellation.ThrowIfCancellationRequested();
            library.RequireAbsent(destination);library.RequireAbsent(partial);RequireSpace(library.AvailableFreeBytes(),plan.Staged.Observation.Bytes);
            FileObservation partialObservation;
            using(var output=library.Create(partial,true))
            {
                staged.Position=0;var buffer=new byte[BufferBytes];long remaining=plan.Staged.Observation.Bytes;
                while(remaining>0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int n=staged.Read(buffer,0,(int)Math.Min(buffer.Length,remaining));
                    Require(n>0,"staged candidate truncated");output.Write(buffer,0,n);remaining-=n;
                }
                Require(staged.ReadByte()==-1,"staged candidate length changed");
                output.Flush(true);library.AssertRegular(partial,output);
                partialObservation=WindowsPublication.Observe(output,true);
                Require(Hash(output,plan.Staged.Observation.Bytes,cancellation)==plan.Staged.Sha256&&
                    partialObservation.Bytes==plan.Staged.Observation.Bytes,"copied candidate differs");
                Verify(sourceRoot,plan.Source,source,cancellation);Verify(stageRoot,plan.Staged,staged,cancellation);
                CheckRoots();cancellation.ThrowIfCancellationRequested();
                string verified=Journal(journal,"promotion-verified.json",new{version=1,intentSha256=intent,
                    partial=new WorkerSource(plan.LibraryRootId,partial,partialObservation,plan.Staged.Sha256)},journals);
                cancellation.ThrowIfCancellationRequested();
                library.RequireAbsent(destination);library.Publish(output,partial,destination);
                output.Flush(true);
                library.AssertRegular(destination,output);
                Require(WindowsPublication.Observe(output,true).Identity==partialObservation.Identity,"renamed candidate identity differs");
                // Close exclusive writable handle before the independent readback.
                output.Dispose();
                using var finalRead=library.Read(destination);
                var final=new WorkerSource(plan.LibraryRootId,destination,WindowsPublication.Observe(finalRead,true),plan.Staged.Sha256);
                Require(final.Observation.Identity==partialObservation.Identity&&final.Observation.Bytes==partialObservation.Bytes,
                    "final candidate identity/length differs");
                Verify(library,final,finalRead,cancellation);
                Verify(sourceRoot,plan.Source,source,cancellation);Verify(stageRoot,plan.Staged,staged,cancellation);
                CheckRoots();library.RequireAbsent(partial);cancellation.ThrowIfCancellationRequested();
                string completed=Journal(journal,"promotion-completed.json",new{version=1,intentSha256=intent,
                    verifiedSha256=verified,final,independentFinalReadback=true,originalRetained=true,stagedRetained=true},journals);
                foreach(var file in journals)file.Flush(true);
                CheckRoots();
                return new(1,plan.PromotionId,plan.JobId,plan.CatalogPromotionPlanSha256,approvedCopyPlanSha256,
                    plan.Source,plan.Staged,final,intent,verified,completed,
                    LibraryDirectoryIdentitySha256:plan.LibraryDirectoryIdentitySha256 is null?null:library.LibraryDirectoryIdentitySha256,
                    JournalDirectoryIdentitySha256:plan.JournalDirectoryIdentitySha256 is null?null:journal.LibraryDirectoryIdentitySha256);
            }
        }
        finally{foreach(var file in journals)file.Dispose();}
    }
}

// Narrow local namespace; no ordinary Scope modifications. Every physical
// ancestor and nonpublication leaf keeps actual list access/read-only sharing.
// Only the exact reviewed publication destination leaf also permits WRITE
// sharing (never DELETE), needed by NTFS to rename its already exclusive child.
internal sealed class PromotionDirectory:IDisposable
{
    const uint DirectoryRead=0x81,GenericRead=0x80000000,GenericWrite=0x40000000,DeleteAccess=0x10000;
    const uint ShareRead=1,ShareReadWrite=3,OpenExisting=3,CreateNew=1,DirectoryFlags=0x02200000,FileFlags=0x00200000,WriteThrough=0x80000000;
    const uint DirectoryAttribute=0x10,ReparseAttribute=0x400;
    internal readonly record struct FileIdentity(uint Volume,uint IndexHigh,uint IndexLow);
    sealed record HeldDirectory(SafeFileHandle Handle,string Path,FileIdentity Identity,uint Sharing);
    readonly List<HeldDirectory> directories=[];
    readonly string lexical;
    readonly string? publicationFinal;
    readonly HeldDirectory root;
    bool disposed;
    internal string Physical=>root.Path;
    internal string LibraryDirectoryIdentitySha256
    {
        get
        {
            AssertDirectories();
            return CatalogCandidatePromotionContract.LibraryDirectoryIdentity(root.Path,root.Identity.Volume,root.Identity.IndexHigh,root.Identity.IndexLow);
        }
    }
    internal void RequireDirectoryIdentity(string expected)
    {
        Require(expected is {Length:64}&&expected.All(char.IsAsciiHexDigitLower)&&expected.Any(c=>c!='0')&&
            LibraryDirectoryIdentitySha256==expected,"exact independently reviewed destination directory identity changed");
    }
    static void Require([DoesNotReturnIf(false)]bool ok,string reason)
    {if(!ok)throw NativeError(reason);}
    static IOException NativeError(string operation)=>new("Candidate promotion namespace refused: "+operation+".");
    static bool EqualPath(string a,string b)=>string.Equals(a,b,StringComparison.Ordinal);
    static string Child(string root,string name)=>root.TrimEnd('\\')+"\\"+name;
    public PromotionDirectory(string path):this(path,null){}
    internal static PromotionDirectory ForPublicationDestination(string path,string promotionId)
    {
        Require(Guid.TryParseExact(promotionId,"N",out var id)&&id!=Guid.Empty&&id.ToString("N")==promotionId,
            "exact reviewed promotion identity required for destination publication");
        return new PromotionDirectory(path,WindowsCandidatePromotionCopy.Destination(promotionId));
    }
    private PromotionDirectory(string path,string? publicationFinal)
    {
        this.publicationFinal=publicationFinal;
        lexical=ManagedCandidateAppPlanContract.Absolute(path);
        try
        {
            string drive=Path.GetPathRoot(lexical)!;
            using var initial=OpenNative(drive,DirectoryRead,ShareRead,OpenExisting,DirectoryFlags);
            var info=Info(initial);string physical=FinalPath(initial);
            Require((info.Attributes&(DirectoryAttribute|ReparseAttribute))==DirectoryAttribute&&IsVolumeRoot(physical)&&IsNtfs(initial),"local NTFS volume root required");
            AddDirectory(physical,physical,Identity(info));
            var parts=lexical[drive.Length..].Split(Path.DirectorySeparatorChar);
            for(int i=0;i<parts.Length;i++)
            {
                string part=parts[i];ValidateComponent(part);physical=Child(physical,part);
                AddDirectory(physical,physical,null,i==parts.Length-1&&publicationFinal is not null?ShareReadWrite:ShareRead);
            }
            root=directories[^1];AssertDirectories();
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
    HeldDirectory AddDirectory(string openPath,string expectedPath,FileIdentity? expectedIdentity,uint sharing=ShareRead)
    {
        var handle=OpenNative(openPath,DirectoryRead,sharing,OpenExisting,DirectoryFlags);
        try
        {
            var info=Info(handle);
            var id=Identity(info);
            Require((info.Attributes&(DirectoryAttribute|ReparseAttribute))==DirectoryAttribute&&
                EqualPath(FinalPath(handle),expectedPath)&&(expectedIdentity is null||expectedIdentity==id),
                "directory identity/path differs");
            if(directories.Count>0)Require(id.Volume==directories[0].Identity.Volume,"directory crosses physical volume");
            var held=new HeldDirectory(handle,expectedPath,id,sharing);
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
                Identity(info)==d.Identity&&EqualPath(FinalPath(d.Handle),d.Path),"held directory identity/path changed");
        }
        void Check(string path,HeldDirectory expected)
        {
            using var h=OpenNative(path,DirectoryRead,expected.Sharing,OpenExisting,DirectoryFlags);
            var info=Info(h);Require((info.Attributes&(DirectoryAttribute|ReparseAttribute))==DirectoryAttribute&&
                Identity(info)==expected.Identity&&EqualPath(FinalPath(h),expected.Path),"lexical root changed");
        }
        Check(Path.GetPathRoot(lexical)!,directories[0]);Check(lexical,root);
    }
    internal string[] Names()
    {
        AssertDirectories();
        var names=new List<string>();using var search=FindFirstFileW(Child(Physical,"*"),out var data);
        if(search.IsInvalid){Require(Marshal.GetLastWin32Error()==2,"directory listing failed");return [];}
        do{if(data.Name is not ("." or "..")){Require(names.Count<16,"journal entry budget exceeded");names.Add(data.Name);}}
        while(FindNextFileW(search,out data));
        Require(Marshal.GetLastWin32Error()==18,"directory listing incomplete");return names.ToArray();
    }
    internal ulong AvailableFreeBytes()
    {
        AssertDirectories();
        Require(GetDiskFreeSpaceExW(Physical,out var available,out _,out _),"pinned destination free-space query failed");
        AssertDirectories();return available;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern bool GetDiskFreeSpaceExW(string path,out ulong available,out ulong total,out ulong free);
    internal void RequireAbsent(string name)
    {
        ValidateComponent(name);AssertDirectories();
        using var search=FindFirstFileW(Child(Physical,name),out _);
        Require(search.IsInvalid&&Marshal.GetLastWin32Error()==2,"target name already exists or unavailable");
    }
    internal void AssertRegular(string name,FileStream stream)
    {
        ValidateComponent(name);AssertDirectories();
        var h=stream.SafeFileHandle;var info=Info(h);
        Require((info.Attributes&(DirectoryAttribute|ReparseAttribute))==0&&info.Links==1&&
            info.Volume==root.Identity.Volume&&EqualPath(FinalPath(h),Child(Physical,name)),"exact single-link regular child required");
    }
    FileStream Open(string name,uint access,uint sharing,uint disposition,FileAccess mode)
    {
        ValidateComponent(name);AssertDirectories();
        var h=OpenNative(Child(Physical,name),access,sharing,disposition,FileFlags|(disposition==CreateNew?WriteThrough:0));
        FileStream? stream=null;
        try{stream=new FileStream(h,mode);AssertRegular(name,stream);return stream;}
        catch{if(stream is not null)stream.Dispose();else h.Dispose();throw;}
    }
    internal FileStream Read(string name)=>Open(name,GenericRead,ShareRead,OpenExisting,FileAccess.Read);
    internal FileStream Create(string name,bool publishable)
    {
        Require(publicationFinal is null?!publishable:publishable&&name==publicationFinal+".partial",
            "only the exact reviewed publication destination may reserve its fixed publishable partial");
        return Open(name,GenericRead|GenericWrite|(publishable?DeleteAccess:0),0,CreateNew,FileAccess.ReadWrite);
    }
    internal void Publish(FileStream file,string from,string to)
    {
        Require(publicationFinal is not null&&from==publicationFinal+".partial"&&to==publicationFinal,
            "only the exact reviewed partial may be published to its fixed unused final name");
        AssertRegular(from,file);RequireAbsent(to);ValidateComponent(to);
        var identity=Identity(Info(file.SafeFileHandle));
        // Exact handle rename, no replace; no source/stage handle ever has DELETE.
        var name=Encoding.Unicode.GetBytes(Child(lexical,to));
        int offset=IntPtr.Size==8?20:12,size=checked(offset+name.Length+2);
        var buffer=Marshal.AllocHGlobal(size);
        try
        {
            for(int i=0;i<size;i++)Marshal.WriteByte(buffer,i,0);
            Marshal.WriteInt32(buffer,IntPtr.Size==8?16:8,name.Length);
            Marshal.Copy(name,0,IntPtr.Add(buffer,offset),name.Length);
            if(!SetFileInformationByHandle(file.SafeFileHandle,3,buffer,(uint)size))
            {
                int error=Marshal.GetLastWin32Error();
                throw NativeError("no-replace publication failed; partial retained; Win32 error "+error.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        finally{Marshal.FreeHGlobal(buffer);}
        AssertRegular(to,file);
        Require(Identity(Info(file.SafeFileHandle))==identity,"renamed publication file identity changed");
    }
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
    static extern FindHandle FindFirstFileW(string path,out FindData data);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool FindNextFileW(FindHandle handle,out FindData data);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool FindClose(IntPtr handle);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,IntPtr info,uint bytes);
}
