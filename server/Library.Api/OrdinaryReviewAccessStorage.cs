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
    InstalledReviewAccessProvisionRequest Request,string RequestSha256,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] InstalledReviewAccessRenewalRequest? Renewal=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? RenewalSha256=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? AppendedUtc=null,
    [property:JsonIgnore] bool Adopted=false,[property:JsonIgnore] bool Revoked=false);
internal sealed record OrdinaryReviewAccessMarker(int Version,string Kind,int Generation,string RequestSha256);
internal sealed class OrdinaryReviewAccessPendingException:IOException;


// Only fixed private Linux data-volume entries, owned by the ordinary app
// uid. Create-only directory and atomic no-replace file publication. A torn
// directory or partial file grants nothing and cannot be automatically repaired.
internal sealed class OrdinaryReviewAccessStorage(string dataRoot,string hostname)
{
    internal const string RootName="review-access-v1";
    const string RecordName="profile.json",PartialName="profile.partial";
    const int PrivateDirectoryMode=448,PrivateFileMode=384;
    const int MaximumRecordBytes=2*InstalledReviewAccess.MaximumRenewalBytes+2048;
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
    static string[] Names(SafeFileHandle h)=>Directory.EnumerateFileSystemEntries("/proc/self/fd/"+Fd(h)).Take(3*(InstalledReviewAccess.MaximumGeneration+1)+2)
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
        // Initial profile remains immutable. Only separately approved,
        // linked generations may subsequently append under this directory.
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
    static string GenerationName(int generation)=>generation==0?RecordName:$"renewal-{generation:D3}.json";
    static string GenerationPartial(int generation)=>$"renewal-{generation:D3}.partial";
    static bool SameInstallation(InstalledReviewAccessProvisionRequest x,InstalledReviewAccessProvisionRequest y)=>
        x.InstallationId==y.InstallationId&&x.ManifestSha256==y.ManifestSha256&&x.ContainerId==y.ContainerId&&
        x.VolumeName==y.VolumeName&&x.ImageId==y.ImageId&&x.CatalogPort==y.CatalogPort;
    static void ValidateLink(OrdinaryReviewAccessRecord record,IReadOnlyList<OrdinaryReviewAccessRecord> prior,DateTimeOffset now)
    {
        if(prior.Count==0)
        {
            Require(record.Renewal is null&&record.RenewalSha256 is null&&record.AppendedUtc is null,"initial profile cannot claim renewal lineage");
            return;
        }
        var previous=prior[^1];var renewal=record.Renewal;
        Require(renewal is not null&&record.RenewalSha256 is not null&&record.AppendedUtc is { } appended&&
            appended.Offset==TimeSpan.Zero&&appended<=now&&appended>=previous.Request.Profile.IssuedUtc&&
            (previous.AppendedUtc is null||appended>=previous.AppendedUtc)&&renewal.Generation==prior.Count&&
            renewal.PreviousAccessId==previous.Request.Profile.AccessId&&renewal.PreviousRequestSha256==previous.RequestSha256&&
            record.Request==renewal.Request&&SameInstallation(previous.Request,record.Request)&&
            prior.All(r=>r.Request.Profile.AccessId!=record.Request.Profile.AccessId&&r.Request.Profile.TokenSha256!=record.Request.Profile.TokenSha256),
            "exact linked nonreused renewal generation required");
        InstalledReviewAccess.ValidateRenewalSource(previous.Request.Profile,record.Request.Profile);
        InstalledReviewAccess.ValidateRenewal(renewal,record.Request.InstallationId,record.Request.ManifestSha256,
            record.Request.ContainerId,record.Request.VolumeName,record.Request.ImageId,record.Request.CatalogPort,
            record.RenewalSha256,record.AppendedUtc!.Value);
    }
    internal InstalledReviewAccessRenewalReceipt Renew(InstalledReviewAccessRenewalRequest renewal,string approvedSha,DateTimeOffset now,
        Action<OrdinaryReviewAccessRecord,DateTimeOffset> assertIrreversiblePrior)
    {
        var request=renewal.Request;
        InstalledReviewAccess.ValidateRenewal(renewal,request.InstallationId,request.ManifestSha256,request.ContainerId,
            request.VolumeName,request.ImageId,request.CatalogPort,approvedSha,now);
        using var data=Data();using(var db=ReadHandle(data,"catalog.db",false))Require(Stat(db).Bytes>0,"existing ordinary catalog required");
        using var root=Root(data);
        var prior=ReadChain(data,root,now)??throw new InvalidDataException("Existing complete prior profile required.");
        Require(prior.Count==renewal.Generation&&(prior.Count==1||prior[^1].Adopted),"exact next generation after durable adoption required");
        var record=new OrdinaryReviewAccessRecord(1,Stat(data).Identity,request,InstalledReviewAccess.Digest(request),renewal,approvedSha,now);
        Validate(record,Stat(data).Identity,now,true);ValidateLink(record,prior,now);
        assertIrreversiblePrior(prior[^1],now);
        var previousNames=Names(root);
        Require(previousNames.Contains(GenerationName(prior.Count-1)),"exact prior protected chain required");
        string partial=GenerationPartial(renewal.Generation),final=GenerationName(renewal.Generation);
        var bytes=Utf8.GetBytes(ExecutionContract.Serialize(record));Require(bytes.Length<=MaximumRecordBytes,"bounded renewal record");
        using(var handle=Checked(Native.openat(Fd(root),partial,1|64|128|Native.NoFollow|Native.CloseOnExec|Native.NonBlock,PrivateFileMode)))
        {
            FileMetadata(handle);using var output=new FileStream(handle,FileAccess.Write);
            output.Write(bytes);output.Flush(true);
        }
        Sync(root);AssertMapping(data,root);
        Require(Names(root).SequenceEqual(previousNames.Append(partial).Order(StringComparer.Ordinal)),"unexpected renewal inventory; retained partial");
        assertIrreversiblePrior(prior[^1],DateTimeOffset.UtcNow);
        Require(Native.renameat2(Fd(root),partial,Fd(root),final,1)==0,"no-replace durable renewal publication failed");
        Sync(root);AssertMapping(data,root);
        var read=ReadChain(data,root,DateTimeOffset.UtcNow)??throw new IOException("Published renewal unavailable.");
        Require(read.Count==prior.Count+1&&read.Take(prior.Count).SequenceEqual(prior)&&(read[^1] with{Adopted=false,Revoked=false})==record,
            "protected renewal readback differs");
        return InstalledReviewAccess.RenewalReceipt(renewal,approvedSha);
    }
    internal IReadOnlyList<OrdinaryReviewAccessRecord>? ReadChain(DateTimeOffset now)
    {
        using var data=Data();
        SafeFileHandle root;
        try{root=Root(data);}catch(FileNotFoundException){return null;}
        using(root)return ReadChain(data,root,now);
    }
    IReadOnlyList<OrdinaryReviewAccessRecord>? ReadChain(SafeFileHandle data,SafeFileHandle root,DateTimeOffset now)
    {
        var names=Names(root);
        if(names.Length==0||names.SequenceEqual(new[]{PartialName}))return null;
        Require(names.Length<=3*(InstalledReviewAccess.MaximumGeneration+1)+1&&names.Contains(RecordName),"unexpected protected profile inventory");
        int count=1;
        while(count<=InstalledReviewAccess.MaximumGeneration&&names.Contains(GenerationName(count)))count++;
        var expected=Enumerable.Range(0,count).Select(GenerationName).ToArray();
        var valid=new HashSet<string>(expected,StringComparer.Ordinal);
        for(int i=0;i<count;i++)
        {
            if(i>0&&names.Contains(MarkerName("adopt",i)))valid.Add(MarkerName("adopt",i));
            if(names.Contains(MarkerName("revoked",i)))valid.Add(MarkerName("revoked",i));
            Require(i==0||i==count-1||valid.Contains(MarkerName("adopt",i)),"prior renewal adoption marker missing");
        }
        string[] extra=names.Where(n=>!valid.Contains(n)).ToArray();
        // One exact unpublished next append or latest marker grants nothing.
        // A retained partial cannot be retried or repaired automatically.
        if(extra.Length==1&&(extra[0]==GenerationPartial(count)||extra[0]==MarkerPartial("adopt",count-1)||
            extra[0]==MarkerPartial("revoked",count-1)))throw new OrdinaryReviewAccessPendingException();
        Require(extra.Length==0,"unexpected or skipped protected generation");
        var records=new List<OrdinaryReviewAccessRecord>();
        var metadata=new List<Metadata>();
        var dataIdentity=Stat(data).Identity;
        foreach(string name in expected)
        {
            using var h=ReadHandle(root,name);
            var before=Stat(h);Require(before.Bytes is >0&&before.Bytes<=MaximumRecordBytes,"bounded protected profile record");
            using var file=new FileStream(h,FileAccess.Read);
            byte[] bytes=new byte[checked((int)before.Bytes)];file.ReadExactly(bytes);
            Require(file.ReadByte()==-1&&Stat(h)==before,"ordinary profile changed during read");
            var record=JsonSerializer.Deserialize<OrdinaryReviewAccessRecord>(bytes,Strict)
                ??throw new InvalidDataException("Missing protected ordinary profile.");
            Require(bytes.AsSpan().SequenceEqual(Utf8.GetBytes(ExecutionContract.Serialize(record))),"canonical protected profile required");
            Validate(record,dataIdentity,now,false);ValidateLink(record,records,now);
            int i=records.Count;
            bool adopted=i>0&&valid.Contains(MarkerName("adopt",i));
            bool revoked=valid.Contains(MarkerName("revoked",i));
            if(adopted)ValidateMarker(root,"adopt",i,record.RequestSha256);
            if(revoked)ValidateMarker(root,"revoked",i,record.RequestSha256);
            records.Add(record with{Adopted=adopted,Revoked=revoked});metadata.Add(before);
        }
        AssertMapping(data,root);
        if(!Names(root).SequenceEqual(names))throw new OrdinaryReviewAccessPendingException();
        for(int i=0;i<expected.Length;i++)
            using(var again=ReadHandle(root,expected[i]))Require(Stat(again)==metadata[i],"protected profile file identity changed");
        return records;
    }
    internal OrdinaryReviewAccessRecord? ReadCurrent(DateTimeOffset now)=>ReadChain(now)?.Last();

    static string MarkerName(string kind,int generation)=>$"{kind}-{generation:D3}.json";
    static string MarkerPartial(string kind,int generation)=>$"{kind}-{generation:D3}.partial";
    static void ValidateMarker(SafeFileHandle root,string kind,int generation,string requestSha)
    {
        var marker=new OrdinaryReviewAccessMarker(1,kind,generation,requestSha);
        var expected=Utf8.GetBytes(ExecutionContract.Serialize(marker));
        using var h=ReadHandle(root,MarkerName(kind,generation));
        var before=Stat(h);Require(before.Bytes==expected.Length,"bounded exact generation marker");
        using var file=new FileStream(h,FileAccess.Read);var bytes=new byte[expected.Length];file.ReadExactly(bytes);
        Require(bytes.AsSpan().SequenceEqual(expected)&&file.ReadByte()==-1&&Stat(h)==before,"exact generation marker differs");
        using(var again=ReadHandle(root,MarkerName(kind,generation)))Require(Stat(again)==before,"generation marker identity changed");
    }
    internal void Mark(IReadOnlyList<OrdinaryReviewAccessRecord> approved,string kind,DateTimeOffset now)
    {
        Require(kind is "adopt" or "revoked","fixed marker kind");
        using var data=Data();using var root=Root(data);
        var current=ReadChain(data,root,now)??throw new InvalidDataException("Missing protected lineage.");
        Require(current.SequenceEqual(approved),"protected lineage changed before marker");
        int generation=current.Count-1;
        Require(kind=="adopt"?generation>0&&!current[^1].Adopted:!current[^1].Revoked,"marker already exists or invalid generation");
        var names=Names(root);string partial=MarkerPartial(kind,generation),final=MarkerName(kind,generation);
        var marker=new OrdinaryReviewAccessMarker(1,kind,generation,current[^1].RequestSha256);
        using(var handle=Checked(Native.openat(Fd(root),partial,1|64|128|Native.NoFollow|Native.CloseOnExec|Native.NonBlock,PrivateFileMode)))
        {
            FileMetadata(handle);using var output=new FileStream(handle,FileAccess.Write);output.Write(Utf8.GetBytes(ExecutionContract.Serialize(marker)));output.Flush(true);
        }
        Sync(root);AssertMapping(data,root);
        Require(Names(root).SequenceEqual(names.Append(partial).Order(StringComparer.Ordinal)),"unexpected marker inventory; retained partial");
        Require(Native.renameat2(Fd(root),partial,Fd(root),final,1)==0,"no-replace marker publication failed");
        Sync(root);AssertMapping(data,root);ValidateMarker(root,kind,generation,current[^1].RequestSha256);
    }
}
