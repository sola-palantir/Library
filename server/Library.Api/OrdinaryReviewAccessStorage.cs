using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Execution;
using Microsoft.Win32.SafeHandles;

namespace Library.Api;

internal sealed record OrdinaryReviewAccessRecord(int Version,string DataRootIdentity,
    InstalledReviewAccessProvisionRequest Request,string RequestSha256);

// Only fixed private Linux data-volume entries, owned by the ordinary app
// uid. Create-only directory and atomic no-replace file publication. A torn
// directory or partial file grants nothing and cannot be automatically repaired.
internal sealed class OrdinaryReviewAccessStorage(string dataRoot,string hostname)
{
    internal const string RootName="review-access-v1";
    const string RecordName="profile.json",PartialName="profile.partial";
    const int PrivateDirectoryMode=448,PrivateFileMode=384;
    const int MaximumRecordBytes=InstalledReviewAccess.MaximumRequestBytes+1024;
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json){
        PropertyNameCaseInsensitive=false,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,MaxDepth=24};
    static void Require([DoesNotReturnIf(false)]bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Ordinary review access refused: "+reason+".");}
    static int Fd(SafeFileHandle h)=>h.DangerousGetHandle().ToInt32();
    static SafeFileHandle Checked(int fd)
    {
        if(fd>=0)return new((IntPtr)fd,true);
        int error=Marshal.GetLastPInvokeError();
        if(error==2)throw new FileNotFoundException("Exact ordinary review access entry absent.");
        throw new IOException("Ordinary review access native entry refused.",new Win32Exception(error));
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
    static void DirectoryMetadata(SafeFileHandle handle,bool exactPrivate)
    {
        var m=Stat(handle);Require((m.Mode&0xf000)==0x4000&&m.Owner==geteuid()&&
            (!exactPrivate||(m.Mode&0xfff)==PrivateDirectoryMode),"required protected directory owner/mode");
    }
    static void FileMetadata(SafeFileHandle handle,bool exactPrivate=true)
    {
        var m=Stat(handle);Require((m.Mode&0xf000)==0x8000&&m.Owner==geteuid()&&m.Links==1&&
            (!exactPrivate||(m.Mode&0xfff)==PrivateFileMode),"required single-link regular file owner/mode");
    }
    SafeFileHandle Data()
    {
        Require(OperatingSystem.IsLinux()&&Path.IsPathFullyQualified(dataRoot)&&Path.GetFullPath(dataRoot)==dataRoot&&dataRoot!="/"&&
            OrdinaryCatalogAuthorityService.NativeContainer(hostname),"exact local ordinary catalog data/hostname required");
        var h=Checked(Native.open(dataRoot,Native.Directory|Native.NoFollow|Native.CloseOnExec,0));
        try{DirectoryMetadata(h,false);return h;}catch{h.Dispose();throw;}
    }
    static SafeFileHandle Root(SafeFileHandle data)
    {
        var h=Checked(Native.openat(Fd(data),RootName,Native.Directory|Native.NoFollow|Native.CloseOnExec,0));
        try{DirectoryMetadata(h,true);return h;}catch{h.Dispose();throw;}
    }
    static SafeFileHandle ReadHandle(SafeFileHandle dir,string name,bool exactPrivate=true)
    {
        var h=Checked(Native.openat(Fd(dir),name,Native.NoFollow|Native.CloseOnExec|Native.NonBlock,0));
        try{FileMetadata(h,exactPrivate);return h;}catch{h.Dispose();throw;}
    }
    static void Sync(SafeFileHandle h)=>Require(Native.fsync(Fd(h))==0,"durable ordinary review directory sync failed");
    static string[] Names(SafeFileHandle h)=>Directory.EnumerateFileSystemEntries("/proc/self/fd/"+Fd(h)).Take(3)
        .Select(p=>Path.GetFileName(p)!).Order(StringComparer.Ordinal).ToArray();
    void AssertMapping(SafeFileHandle data,SafeFileHandle root)
    {
        using var current=Data();using var currentRoot=Root(current);
        Require(Stat(data).Identity==Stat(current).Identity&&Stat(root).Identity==Stat(currentRoot).Identity,
            "protected ordinary profile mapping changed");
    }
    void Validate(OrdinaryReviewAccessRecord record,string dataIdentity,DateTimeOffset now,bool requireActive)
    {
        Require(record.Version==1&&record.DataRootIdentity==dataIdentity&&record.Request.ContainerId is {Length:64}&&
            record.Request.ContainerId[..12]==hostname,"exact bound container/data identity differs");
        var r=record.Request;
        InstalledReviewAccess.ValidateRequest(r,r.InstallationId,r.ManifestSha256,r.ContainerId,r.VolumeName,r.ImageId,
            r.CatalogPort,record.RequestSha256,now,requireActive);
    }
    internal InstalledReviewAccessProvisionReceipt Create(InstalledReviewAccessProvisionRequest request,string approvedRequestSha256,DateTimeOffset now)
    {
        using var data=Data();using(var db=ReadHandle(data,"catalog.db",false))Require(Stat(db).Bytes>0,"existing ordinary catalog required");
        var record=new OrdinaryReviewAccessRecord(1,Stat(data).Identity,request,approvedRequestSha256);
        Validate(record,Stat(data).Identity,now,true);
        // Only one independently provisioned authorization per fresh exact
        // installed catalog data scope. No replacement, retry or auto-renewal.
        Require(Native.mkdirat(Fd(data),RootName,PrivateDirectoryMode)==0,"ordinary profile already exists or prior attempt requires review");
        Sync(data);using var root=Root(data);
        Require(Names(root).Length==0,"fresh empty protected profile directory required");
        var bytes=Utf8.GetBytes(ExecutionContract.Serialize(record));
        Require(bytes.Length<=MaximumRecordBytes,"bounded protected ordinary profile");
        using(var handle=Checked(Native.openat(Fd(root),PartialName,1|64|128|Native.NoFollow|Native.CloseOnExec|Native.NonBlock,PrivateFileMode)))
        {
            FileMetadata(handle);using var output=new FileStream(handle,FileAccess.Write);
            output.Write(bytes);output.Flush(true);
        }
        Sync(root);AssertMapping(data,root);
        Require(Native.renameat2(Fd(root),PartialName,Fd(root),RecordName,1)==0,"no-replace durable profile publication failed");
        Sync(root);AssertMapping(data,root);
        var read=ReadCurrent(now)??throw new IOException("Published profile unavailable.");
        Require(ExecutionContract.Serialize(read)==ExecutionContract.Serialize(record),"protected profile readback differs");
        return InstalledReviewAccess.Receipt(request,approvedRequestSha256);
    }
    internal OrdinaryReviewAccessRecord? ReadCurrent(DateTimeOffset now)
    {
        using var data=Data();
        SafeFileHandle root;
        try{root=Root(data);}catch(FileNotFoundException){return null;}
        using(root)
        {
            var names=Names(root);
            // During atomic first provisioning, the unpublished partial (or
            // fresh empty directory) is not a profile. A retained torn
            // attempt remains unusable and Create cannot replace it.
            if(names.Length==0||names.SequenceEqual(new[]{PartialName}))return null;
            Require(names.SequenceEqual(new[]{RecordName}),"unexpected protected profile inventory");
            using var h=ReadHandle(root,RecordName);
            var before=Stat(h);Require(before.Bytes is >0&&before.Bytes<=MaximumRecordBytes,"bounded protected profile record");
            using var file=new FileStream(h,FileAccess.Read);
            byte[] bytes=new byte[checked((int)before.Bytes)];file.ReadExactly(bytes);
            Require(file.ReadByte()==-1&&Stat(h)==before,"ordinary profile changed during read");
            var record=JsonSerializer.Deserialize<OrdinaryReviewAccessRecord>(bytes,Strict)
                ??throw new InvalidDataException("Missing protected ordinary profile.");
            Require(bytes.AsSpan().SequenceEqual(Utf8.GetBytes(ExecutionContract.Serialize(record))),"canonical protected profile required");
            Validate(record,Stat(data).Identity,now,false); // expired access remains visible, never active
            AssertMapping(data,root);Require(Names(root).SequenceEqual(new[]{RecordName}),"protected profile inventory changed");
            using(var again=ReadHandle(root,RecordName))Require(Stat(again)==before,"protected profile file identity changed");
            return record;
        }
    }
}
