using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Library.Execution;
using Microsoft.Win32.SafeHandles;

namespace Library.Api;

internal sealed record OrdinaryCatalogPromotionRecord(int Version,string DataRootIdentity,
    CatalogPromotionProvisionRequest Request,CatalogPromotionProvisionAuthority Authority);

// All opens are relative to held non-symlink directories. The immutable
// protected record contains reviewed public evidence only, never a private key.
internal sealed class OrdinaryCatalogPromotionStorage(string dataRoot)
{
    internal const string RootName="candidate-promotion-v1";
    const int PrivateDirectoryMode=448; // 0700
    const int PrivateFileMode=384; // 0600
    const int MaximumRecordBytes=CatalogPromotionProvisionContract.MaximumRequestBytes+8192;
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json){PropertyNameCaseInsensitive=false,
        UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=32};
    static void Require([DoesNotReturnIf(false)]bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Ordinary catalog promotion refused: "+reason+".");}
    static int Fd(SafeFileHandle h)=>h.DangerousGetHandle().ToInt32();
    static SafeFileHandle Checked(int fd)
    {
        if(fd>=0)return new SafeFileHandle((IntPtr)fd,true);
        int error=Marshal.GetLastPInvokeError();
        if(error==2)throw new FileNotFoundException("Exact ordinary promotion entry is absent.");
        throw new IOException("Ordinary promotion native entry open/create refused.",new Win32Exception(error));
    }
    [DllImport("libc",SetLastError=true)]static extern uint geteuid();
    [DllImport("libc",SetLastError=true)]static extern int statx(int dirfd,string path,int flags,uint mask,IntPtr buffer);
    sealed record Metadata(int Mode,uint Owner,uint Links,string Identity,long Bytes);
    static Metadata Stat(SafeFileHandle h)
    {
        var buffer=Marshal.AllocHGlobal(256);
        try
        {
            Require(statx(Fd(h),"",0x1000,0x7ff,buffer)==0&&((uint)Marshal.ReadInt32(buffer)&0x30f)==0x30f,
                "required Linux inode metadata unavailable");
            return new(Marshal.ReadInt16(buffer,28)&0xffff,(uint)Marshal.ReadInt32(buffer,20),(uint)Marshal.ReadInt32(buffer,16),
                $"{(uint)Marshal.ReadInt32(buffer,136)}:{(uint)Marshal.ReadInt32(buffer,140)}:{(ulong)Marshal.ReadInt64(buffer,32)}",
                Marshal.ReadInt64(buffer,40));
        }
        finally{Marshal.FreeHGlobal(buffer);}
    }
    static void AssertDirectory(SafeFileHandle h,bool exactPrivate)
    {
        var meta=Stat(h);Require((meta.Mode&0xf000)==0x4000&&meta.Owner==geteuid()&&
            (!exactPrivate||(meta.Mode&0xfff)==PrivateDirectoryMode),"directory owner/mode must match exact protected scope");
    }
    static void AssertFile(SafeFileHandle h,bool exactPrivate=true)
    {
        var meta=Stat(h);Require((meta.Mode&0xf000)==0x8000&&meta.Links==1&&meta.Owner==geteuid()&&
            (!exactPrivate||(meta.Mode&0xfff)==PrivateFileMode),"single-link regular authority file with exact owner/mode required");
    }
    SafeFileHandle Data()
    {
        Require(OperatingSystem.IsLinux()&&Path.IsPathFullyQualified(dataRoot)&&Path.GetFullPath(dataRoot)==dataRoot&&dataRoot!="/",
            "explicit Linux catalog data directory required");
        var h=Checked(Native.open(dataRoot,Native.Directory|Native.NoFollow|Native.CloseOnExec,0));
        try{AssertDirectory(h,false);return h;}catch{h.Dispose();throw;}
    }
    static SafeFileHandle DirectoryAt(SafeFileHandle parent,string name)
    {
        var h=Checked(Native.openat(Fd(parent),name,Native.Directory|Native.NoFollow|Native.CloseOnExec,0));
        try{AssertDirectory(h,true);return h;}catch{h.Dispose();throw;}
    }
    static void Sync(SafeFileHandle h)=>Require(Native.fsync(Fd(h))==0,"authority directory sync failed");
    static SafeFileHandle RootAt(SafeFileHandle data,bool create)
    {
        if(create)
        {
            int result=Native.mkdirat(Fd(data),RootName,PrivateDirectoryMode);
            Require(result==0||Marshal.GetLastPInvokeError()==17,"authority namespace creation failed");
            if(result==0)Sync(data);
        }
        return DirectoryAt(data,RootName);
    }
    static SafeFileHandle CreateDirectoryAt(SafeFileHandle parent,string name)
    {
        Require(Native.mkdirat(Fd(parent),name,PrivateDirectoryMode)==0,"per-job authority or nonce directory collision; no retry");
        Sync(parent);return DirectoryAt(parent,name);
    }
    static SafeFileHandle ReadHandle(SafeFileHandle parent,string name,bool exactPrivate=true)
    {
        var h=Checked(Native.openat(Fd(parent),name,Native.NoFollow|Native.CloseOnExec|Native.NonBlock,0));
        try{AssertFile(h,exactPrivate);return h;}catch{h.Dispose();throw;}
    }
    static byte[] Read(SafeFileHandle parent,string name,int max)
    {
        using var handle=ReadHandle(parent,name);var before=Stat(handle);
        Require(before.Bytes>0&&before.Bytes<=max,"bounded exact protected authority record required");
        using var stream=new FileStream(handle,FileAccess.Read);
        var bytes=new byte[checked((int)before.Bytes)];stream.ReadExactly(bytes);
        Require(stream.ReadByte()==-1&&Stat(handle)==before,"authority file changed while reading");return bytes;
    }
    static void WriteNew(SafeFileHandle parent,string name,byte[] bytes)
    {
        using var handle=Checked(Native.openat(Fd(parent),name,1|64|128|Native.NoFollow|Native.CloseOnExec|Native.NonBlock,PrivateFileMode));
        AssertFile(handle);using var stream=new FileStream(handle,FileAccess.Write);
        stream.Write(bytes);stream.Flush(true);Sync(parent);
    }
    static string[] Names(SafeFileHandle dir,int maximum)
    {
        var names=Directory.EnumerateFileSystemEntries("/proc/self/fd/"+Fd(dir)).Take(maximum+1).Select(Path.GetFileName).ToArray();
        Require(names.Length<=maximum&&names.All(x=>x is not null),"authority directory exceeded exact entry bound");
        return names.Select(x=>x!).ToArray();
    }
    static T Parse<T>(byte[] bytes) where T:class
    {
        var value=JsonSerializer.Deserialize<T>(bytes,Strict)??throw new InvalidDataException("Missing exact authority record.");
        Require(bytes.AsSpan().SequenceEqual(Utf8.GetBytes(ExecutionContract.Serialize(value))),"authority record is not canonical");
        return value;
    }
    void AssertIdentity(SafeFileHandle data,SafeFileHandle root,SafeFileHandle job,string jobId)
    {
        using var current=Data();Require(Stat(current).Identity==Stat(data).Identity,"catalog data mapping changed");
        using var rootAgain=RootAt(current,false);Require(Stat(rootAgain).Identity==Stat(root).Identity,"authority root mapping changed");
        using var jobAgain=DirectoryAt(rootAgain,jobId);Require(Stat(jobAgain).Identity==Stat(job).Identity,"per-job authority mapping changed");
    }
    static string CopyName(long copyId)
    {
        Require(copyId>0,"positive exact source copy ID required");return copyId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
    internal CatalogPromotionProvisionAuthority Create(CatalogPromotionProvisionRequest request,DateTimeOffset now,string reviewAccessRequestSha256)
    {
        var authority=CatalogPromotionProvisionContract.Create(request,now,reviewAccessRequestSha256);
        string name=CopyName(authority.SourceCopyId);
        using var data=Data();
        using(var catalog=ReadHandle(data,"catalog.db",false))Require(Stat(catalog).Bytes>0,"existing catalog database required");
        using var root=RootAt(data,true);using var job=CreateDirectoryAt(root,name);
        var record=new OrdinaryCatalogPromotionRecord(CatalogPromotionProvisionContract.Version,Stat(data).Identity,request,authority);
        byte[] bytes=Utf8.GetBytes(ExecutionContract.Serialize(record));
        Require(bytes.Length<=MaximumRecordBytes,"bounded public provision");
        WriteNew(job,"authority.json",bytes);
        AssertIdentity(data,root,job,name);
        return authority;
    }
    internal OrdinaryCatalogPromotionRecord? ReadRecord(long copyId,string hostname)
    {
        if(copyId<=0)return null;
        string name=CopyName(copyId);
        using var data=Data();
        SafeFileHandle? root=null,job=null;
        try
        {
            try{root=RootAt(data,false);job=DirectoryAt(root,name);}
            catch(FileNotFoundException){return null;}
            Require(Names(job,1).SequenceEqual(new[]{"authority.json"}),"incomplete or unexpected per-copy promotion record");
            var bytes=Read(job,"authority.json",MaximumRecordBytes);
            var record=Parse<OrdinaryCatalogPromotionRecord>(bytes);
            Require(record.Version==CatalogPromotionProvisionContract.Version&&record.DataRootIdentity==Stat(data).Identity&&record.Authority is not null&&record.Request is not null&&
                record.Authority.SourceCopyId==copyId,"wrong protected data root or copy identity");
            CatalogPromotionProvisionContract.ValidateAuthority(record.Request,record.Authority);
            Require(hostname==record.Authority.ContainerId[..12],"actual container changed");
            AssertIdentity(data,root,job,name);
            Require(Read(job,"authority.json",MaximumRecordBytes).AsSpan().SequenceEqual(bytes),"promotion provision changed");
            return record;
        }
        finally{job?.Dispose();root?.Dispose();}
    }
    internal static CatalogPromotionProvisioning ToProvision(OrdinaryCatalogPromotionRecord record)
    {
        var p=record.Request;return new(p.History,p.HistorySha256,p.Plan,p.PlanSha256,p.PublisherPublicKeySpki,p.DestinationBinding,
            record.Authority.ReviewAccessRequestSha256,CatalogCandidatePromotionContract.Digest(record.Authority),p.LocalEvidence){NativeProvisionedUtc=record.Authority.ProvisionedUtc};
    }
    internal CatalogPromotionProvisioning? ReadProvision(long copyId,string hostname)=>ReadRecord(copyId,hostname) is {} record?ToProvision(record):null;

}
