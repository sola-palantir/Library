using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Execution;
using Microsoft.Win32.SafeHandles;

namespace Library.Api;

internal sealed record OrdinaryCatalogAuthorityRecord(int Version,string DataRootIdentity,string ReviewAccessRequestSha256,
    InstalledCatalogCurrencyProvisionRequest Request,InstalledCatalogCurrencyAuthority Authority,string AuthoritySha256);
internal sealed record OrdinaryCatalogAuthorityNonce(string Nonce,string AuthoritySha256,string ChallengeSha256);

// The ordinary Linux container owns this private create-only namespace. All
// opens are relative to held non-symlink directories. Private responder key
// bytes never appear in a public authority, log, catalog DB, or HTTP reply.
internal sealed class OrdinaryCatalogAuthorityStorage(string dataRoot)
{
    internal const string RootName="candidate-currency-v1";
    internal const int MaximumNonces=32;
    const int PrivateDirectoryMode=448; // 0700
    const int PrivateFileMode=384; // 0600
    const int MaximumRecordBytes=InstalledCatalogCurrency.MaximumProvisionBytes+InstalledCatalogCurrency.MaximumAuthorityBytes+4096;
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly JsonSerializerOptions Strict=new(ExecutionContract.Json){PropertyNameCaseInsensitive=false,
        UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false,MaxDepth=32};
    static void Require([DoesNotReturnIf(false)]bool ok,string reason)
    {if(!ok)throw new InvalidDataException("Ordinary catalog authority refused: "+reason+".");}
    static bool Id(string? value)=>Guid.TryParseExact(value,"N",out var id)&&id!=Guid.Empty&&id.ToString("N")==value;
    static bool Hash(string? value)=>value is {Length:64}&&value.All(char.IsAsciiHexDigitLower)&&value.Any(c=>c!='0');
    static int Fd(SafeFileHandle h)=>h.DangerousGetHandle().ToInt32();
    static SafeFileHandle Checked(int fd)
    {
        if(fd>=0)return new SafeFileHandle((IntPtr)fd,true);
        int error=Marshal.GetLastPInvokeError();
        if(error==2)throw new FileNotFoundException("Exact ordinary authority entry is absent.");
        throw new IOException("Ordinary authority native entry open/create refused.",new Win32Exception(error));
    }
    [DllImport("libc",SetLastError=true)]static extern uint geteuid();
    [DllImport("libc",SetLastError=true)]static extern int statx(int dirfd,string path,int flags,uint mask,IntPtr buffer);
    [DllImport("libc",SetLastError=true)]static extern int flock(int fd,int operation);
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
    internal InstalledCatalogCurrencyAuthority Create(InstalledCatalogCurrencyProvisionRequest request,
        InstalledCatalogCurrencyInstance instance,string reviewAccessRequestSha256,DateTimeOffset now)
    {
        Require(Hash(reviewAccessRequestSha256),"exact active installed review authorization digest required");
        InstalledCatalogCurrency.ValidateProvisionRequest(request,request.InstallationId,request.ManifestSha256,request.ContainerId,
            request.VolumeName,request.ImageId,now);InstalledCatalogCurrency.ValidateInstance(instance,request.ContainerId);
        using var data=Data();
        // Catalog must already exist. This command never initializes a new
        // catalog, opens its SQLite writer, creates a review grant or scans.
        using(var catalog=ReadHandle(data,"catalog.db",false))Require(Stat(catalog).Bytes>0,"existing catalog database required");
        using var root=RootAt(data,true);using var job=CreateDirectoryAt(root,request.JobId);
        using var nonces=CreateDirectoryAt(job,"nonces");
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicKey=Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var authority=InstalledCatalogCurrency.CreateOrdinaryAuthority(request,instance,publicKey,now);
        string digest=InstalledCatalogCurrency.Digest(authority);
        var record=new OrdinaryCatalogAuthorityRecord(2,Stat(data).Identity,reviewAccessRequestSha256,request,authority,digest);
        byte[] secret=key.ExportPkcs8PrivateKey();
        try{WriteNew(job,"private.pkcs8",secret);}
        finally{CryptographicOperations.ZeroMemory(secret);}
        WriteNew(job,"nonce.lock",Utf8.GetBytes(digest));
        // Public projection returned only after all create-only private
        // entries exist and the record is durably written LAST.
        var bytes=Utf8.GetBytes(ExecutionContract.Serialize(record));Require(bytes.Length<=MaximumRecordBytes,"bounded authority record");
        WriteNew(job,"authority.json",bytes);
        AssertIdentity(data,root,job,request.JobId);
        return authority;
    }

    // The lock and opened directory handles remain held while the caller
    // revalidates the actual current catalog and signs. A nonce marker is
    // durable BEFORE signing, including on stale/failed verification. No
    // reissue or automatic cleanup/retry after restart or interrupted write.
    internal sealed class ReservedChallenge : IDisposable
    {
        readonly OrdinaryCatalogAuthorityStorage owner;
        readonly SafeFileHandle data,root,job,nonces,locked;
        readonly byte[] recordBytes;
        readonly ECDsa key;
        readonly string reservedChallengeSha;
        int signed;
        internal OrdinaryCatalogAuthorityRecord Record{get;}
        internal ReservedChallenge(OrdinaryCatalogAuthorityStorage owner,SafeFileHandle data,SafeFileHandle root,SafeFileHandle job,
            SafeFileHandle nonces,SafeFileHandle locked,byte[] recordBytes,OrdinaryCatalogAuthorityRecord record,ECDsa key,string reservedChallengeSha)
        {this.owner=owner;this.data=data;this.root=root;this.job=job;this.nonces=nonces;this.locked=locked;this.recordBytes=recordBytes;Record=record;this.key=key;this.reservedChallengeSha=reservedChallengeSha;}
        internal InstalledCatalogCurrencySignedProof Sign(InstalledCatalogCurrencyChallenge request,
            CatalogCandidateSelectionPreview current,InstalledCatalogCurrencyInstance instance,string activeReviewAccessRequestSha256,DateTimeOffset now)
        {
            Require(Interlocked.Exchange(ref signed,1)==0&&InstalledCatalogCurrency.Digest(request)==reservedChallengeSha&&
                Hash(activeReviewAccessRequestSha256)&&activeReviewAccessRequestSha256==Record.ReviewAccessRequestSha256,
                "reserved ordinary challenge signing is one-use and exact to current review authorization");
            InstalledCatalogCurrency.ValidateInstance(instance,Record.Request.ContainerId);
            Require(instance.CatalogInstanceId==Record.Authority.CatalogInstanceId,"ordinary catalog process restarted");
            owner.AssertIdentity(data,root,job,Record.Request.JobId);
            using(var currentNonces=DirectoryAt(job,"nonces"))Require(Stat(currentNonces).Identity==Stat(nonces).Identity,"nonce namespace changed");
            Require(Read(job,"authority.json",MaximumRecordBytes).AsSpan().SequenceEqual(recordBytes),"authority record changed");
            var proof=InstalledCatalogCurrency.Observation(Record.Authority,Record.AuthoritySha256,request,current,now);
            return new(proof,Convert.ToBase64String(key.SignData(Utf8.GetBytes(ExecutionContract.Serialize(proof)),HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
        }
        public void Dispose(){key.Dispose();locked.Dispose();nonces.Dispose();job.Dispose();root.Dispose();data.Dispose();}
    }

    internal ReservedChallenge? Reserve(InstalledCatalogCurrencyChallenge challenge,InstalledCatalogCurrencyInstance instance,
        string activeReviewAccessRequestSha256,DateTimeOffset now)
    {
        Require(Hash(activeReviewAccessRequestSha256),"exact active installed review authorization required");
        Require(challenge is not null&&Id(challenge.JobId)&&Hash(challenge.AuthoritySha256)&&Hash(challenge.Nonce),"exact per-job authority challenge required");
        SafeFileHandle? data=null,root=null,job=null,nonces=null,locked=null;ECDsa? key=null;
        bool handed=false;
        try
        {
            data=Data();
            // No provision => absent endpoint result. No directory or file
            // creation from an unauthenticated challenge.
            try{root=RootAt(data,false);job=DirectoryAt(root,challenge.JobId!);}
            catch(FileNotFoundException){return null;}
            Require(Names(job,4).ToHashSet(StringComparer.Ordinal).SetEquals(new[]{"private.pkcs8","authority.json","nonce.lock","nonces"}),
                "incomplete or unexpected per-job authority record");
            byte[] bytes=Read(job,"authority.json",MaximumRecordBytes);var record=Parse<OrdinaryCatalogAuthorityRecord>(bytes);
            var provision=record.Request;var authority=record.Authority;
            Require(provision is not null&&authority is not null,"ordinary authority record is incomplete");
            Require(record.Version==2&&record.DataRootIdentity==Stat(data).Identity&&Hash(record.ReviewAccessRequestSha256)&&
                record.ReviewAccessRequestSha256==activeReviewAccessRequestSha256&&provision.JobId==challenge.JobId&&
                authority.Scope==InstalledCatalogCurrency.OrdinaryScope&&authority.JobId==challenge.JobId&&
                authority.CatalogInstanceId==instance.CatalogInstanceId&&record.AuthoritySha256==challenge.AuthoritySha256&&
                provision.SelectionJson==challenge.SelectionJson,"exact ordinary authority, catalog process, data and selection differ");
            InstalledCatalogCurrency.ValidateInstance(instance,provision.ContainerId);
            var expected=InstalledCatalogCurrency.CreateOrdinaryAuthority(provision,instance,authority.ResponderPublicKeySpki,authority.IssuedUtc);
            Require(expected==authority&&InstalledCatalogCurrency.Digest(authority)==record.AuthoritySha256,
                "ordinary authority differs from exact trusted provision");
            InstalledCatalogCurrency.ValidateChallenge(authority,record.AuthoritySha256,challenge,now);
            locked=ReadHandle(job,"nonce.lock");
            Require(flock(Fd(locked),2|4)==0,"concurrent ordinary authority challenge refused");
            using(var currentLock=ReadHandle(job,"nonce.lock"))Require(Stat(currentLock).Identity==Stat(locked).Identity,"authority nonce lock identity changed");
            Require(Utf8.GetString(Read(job,"nonce.lock",64))==record.AuthoritySha256,"authority nonce lock differs");
            nonces=DirectoryAt(job,"nonces");
            var seen=Names(nonces,MaximumNonces);
            Require(seen.Length<MaximumNonces&&seen.All(Hash),"bounded exact nonce history exhausted or malformed");
            foreach(string prior in seen)
            {
                var marker=Parse<OrdinaryCatalogAuthorityNonce>(Read(nonces,prior,512));
                Require(marker.Nonce==prior&&marker.AuthoritySha256==record.AuthoritySha256&&Hash(marker.ChallengeSha256),"nonce history marker changed");
            }
            Require(!seen.Contains(challenge.Nonce,StringComparer.Ordinal),"authority challenge nonce already consumed");
            var secret=Read(job,"private.pkcs8",1024);
            try
            {
                key=ECDsa.Create();key.ImportPkcs8PrivateKey(secret,out int consumed);
                Require(consumed==secret.Length&&Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())==authority.ResponderPublicKeySpki,
                    "private responder key differs from independently approved public authority");
                _=NativeReceiptRoundtrip.PublicKeyDigest(key.ExportSubjectPublicKeyInfo());
            }
            finally{CryptographicOperations.ZeroMemory(secret);}
            AssertIdentity(data,root,job,challenge.JobId!);
            WriteNew(nonces,challenge.Nonce,Utf8.GetBytes(ExecutionContract.Serialize(new OrdinaryCatalogAuthorityNonce(
                challenge.Nonce,record.AuthoritySha256,InstalledCatalogCurrency.Digest(challenge)))));
            var result=new ReservedChallenge(this,data,root,job,nonces,locked,bytes,record,key,InstalledCatalogCurrency.Digest(challenge));
            handed=true;return result;
        }
        finally
        {
            if(!handed){key?.Dispose();locked?.Dispose();nonces?.Dispose();job?.Dispose();root?.Dispose();data?.Dispose();}
        }
    }
}
