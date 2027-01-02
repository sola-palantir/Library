using System.Text;
using Library.Execution;
using Library.Manager;
using Xunit;

namespace Library.Tests;

public sealed class InstalledReviewAccessRenewalWizardTests
{
    static string Id()=>Guid.NewGuid().ToString("N");
    static string H(char x)=>new(x,64);
    static byte[] J<T>(T value)=>Encoding.UTF8.GetBytes(ExecutionContract.Serialize(value));
    static string D<T>(T value)=>InstalledReviewAccess.Digest(value);
    static (Installation,Release,VerifiedOwnedCatalogContainer) Context()
    {
        var install=new Installation(Id(),5092);
        var release=new Release("releases/"+Id(),H('a'),"1.0.0",7,"sha256:"+H('b'),
            $"library-{install.Id}-{Id()}-data",$"library-{install.Id}-{Id()}-api");
        return(install,release,new(H('c'),release.ImageId,release.Volume,release.Container));
    }
    static ReviewConnectionProfile Profile(Installation install,DateTimeOffset issued,char token)=>
        new(Id(),@"C:\Invented-Source",$"http://127.0.0.1:{install.Port}",DerivedMedia.Digest(H(token)),issued,issued.AddDays(7));
    static string Folder(ReviewConnectionProfile profile)=>RecoveryPinnedNamespace.ReviewCredentialPrefix+profile.AccessId;

    [Fact]
    public void PreviousInitialAndRenewalReceiptsBindExactCurrentInstallationAndFreshGeneration()
    {
        var (install,release,owned)=Context();var now=DateTimeOffset.UtcNow;
        var old=Profile(install,now.AddDays(-8),'1'); // explicit invented expired scope
        var request=DockerReviewAccessProvisioner.Request(install,release,owned,old);string sha=D(request);
        var receipt=InstalledReviewAccess.Receipt(request,sha);
        var previous=PreviousReviewAccessContract.Read(J(old),J(receipt),Folder(old),install,release,owned,now);
        Assert.Equal(0,previous.Generation);Assert.Equal(sha,previous.RequestSha256);Assert.Equal(D(receipt),previous.ReceiptSha256);
        Assert.False(previous.Profile.Active(now));
        var fresh=Profile(install,now.AddSeconds(-1),'2');
        var newRequest=DockerReviewAccessProvisioner.Request(install,release,owned,fresh);
        var renewal=PreviousReviewAccessContract.Next(previous,newRequest);string approved=D(renewal);
        InstalledReviewAccess.ValidateRenewal(renewal,install.Id,release.ManifestSha256,owned.Id,owned.VolumeName,owned.ImageId,install.Port,approved,now);
        Assert.Equal(old.AccessId,renewal.PreviousAccessId);Assert.Equal(sha,renewal.PreviousRequestSha256);Assert.Equal(1,renewal.Generation);
        var renewed=InstalledReviewAccess.RenewalReceipt(renewal,approved);
        var next=PreviousReviewAccessContract.Read(J(fresh),J(renewed),Folder(fresh),install,release,owned,now);
        Assert.Equal(1,next.Generation);Assert.Equal(D(newRequest),next.RequestSha256);Assert.Equal(D(renewed),next.ReceiptSha256);
        // A local still-active metadata record is not proof of an eligible
        // renewal; only actual backend durable revoke/expiry+lease gate is.
        Assert.True(next.Profile.Active(now));
        var later=Profile(install,now,'3');
        Assert.Equal(2,PreviousReviewAccessContract.Next(next,DockerReviewAccessProvisioner.Request(install,release,owned,later)).Generation);
        Assert.Equal(new[]{"exec","-i",owned.Id,"dotnet","Library.Api.dll","--admin-review-access-renew",install.Id,release.ManifestSha256,
            owned.Id,owned.VolumeName,owned.ImageId,install.Port.ToString(),approved},DockerReviewAccessProvisioner.ExactRenewalArguments(owned,renewal,approved,now));
        Assert.DoesNotContain(H('2'),ExecutionContract.Serialize(renewal));Assert.DoesNotContain(fresh.TokenSha256,ExecutionContract.Serialize(renewed));
        Assert.Throws<InvalidDataException>(()=>DockerReviewAccessProvisioner.ExactRenewalArguments(owned,renewal,H('f'),now));
        Assert.Throws<InvalidDataException>(()=>DockerReviewAccessProvisioner.ExactRenewalArguments(owned,renewal,approved,fresh.ExpiresUtc));
        Assert.Throws<InvalidDataException>(()=>PreviousReviewAccessContract.Read(J(fresh),J(renewed with{RenewalSha256=H('f')}),Folder(fresh),install,release,owned,now));
        Assert.Throws<InvalidDataException>(()=>PreviousReviewAccessContract.Read(J(fresh),J(renewed with{PreviousRequestSha256=H('f')}),Folder(fresh),install,release,owned,now));
        var atLimit=renewal with{Generation=InstalledReviewAccess.MaximumGeneration};
        Assert.Throws<InvalidDataException>(()=>PreviousReviewAccessContract.Read(J(fresh),J(InstalledReviewAccess.RenewalReceipt(atLimit,D(atLimit))),
            Folder(fresh),install,release,owned,now));
    }
    [Fact]
    public void PreviousMetadataAndContextCannotBeSubstitutedOrReused()
    {
        var (install,release,owned)=Context();var now=DateTimeOffset.UtcNow;var old=Profile(install,now.AddDays(-1),'1');
        var request=DockerReviewAccessProvisioner.Request(install,release,owned,old);var receipt=InstalledReviewAccess.Receipt(request,D(request));
        var prior=PreviousReviewAccessContract.Read(J(old),J(receipt),Folder(old),install,release,owned,now);
        foreach(var bad in new[]{receipt with{ProfileSha256=H('e')},receipt with{RequestSha256=H('e')},receipt with{AccessId=Id()},receipt with{ExpiresUtc=now},
            receipt with{ContainerId=H('f')},receipt with{InstallationId=Id()}})
            Assert.Throws<InvalidDataException>(()=>PreviousReviewAccessContract.Read(J(old),J(bad),Folder(old),install,release,owned,now));
        Assert.Throws<InvalidDataException>(()=>PreviousReviewAccessContract.Read(J(old),J(receipt),RecoveryPinnedNamespace.ReviewCredentialPrefix+Id(),install,release,owned,now));
        Assert.Throws<InvalidDataException>(()=>PreviousReviewAccessContract.Read(J(old),J(receipt),Folder(old),install,release with{ManifestSha256=H('f')},owned,now));
        Assert.Throws<InvalidDataException>(()=>PreviousReviewAccessContract.Read(J(old),J(receipt),Folder(old),install,release,owned with{Id=H('f')},now));
        Assert.Throws<InvalidDataException>(()=>PreviousReviewAccessContract.Read(J(old),J(receipt),Folder(old),install with{Port=5093},release,owned,now));
        Assert.Throws<InvalidDataException>(()=>PreviousReviewAccessContract.Read([..J(old),(byte)' '],J(receipt),Folder(old),install,release,owned,now));
        Assert.Throws<InvalidDataException>(()=>PreviousReviewAccessContract.Read(J(old),[..J(receipt),(byte)' '],Folder(old),install,release,owned,now));
        var fresh=Profile(install,now,'2');
        Assert.Throws<InvalidDataException>(()=>PreviousReviewAccessContract.Next(prior,DockerReviewAccessProvisioner.Request(install,release,owned,fresh with{AccessId=old.AccessId})));
        Assert.Throws<InvalidDataException>(()=>PreviousReviewAccessContract.Next(prior,DockerReviewAccessProvisioner.Request(install,release,owned,fresh with{TokenSha256=old.TokenSha256})));
        foreach(string folder in new[]{@"D:\Invented-New-Source",@"c:\Invented-Source",@"C:\invented-source"})
        {
            var altered=fresh with{Folder=folder};
            Assert.Throws<InvalidDataException>(()=>InstalledReviewAccess.ValidateRenewalSource(old,altered));
            Assert.Throws<InvalidDataException>(()=>PreviousReviewAccessContract.Next(prior,DockerReviewAccessProvisioner.Request(install,release,owned,altered)));
        }
        Assert.Equal(old.RootId,(fresh with{Folder=old.Folder.ToLowerInvariant()}).RootId);
        Assert.NotEqual(old.RootId,(fresh with{Folder=@"D:\Invented-New-Source"}).RootId);
        string forgedRoot=ExecutionContract.Serialize(old).Replace(old.RootId,"review-"+H('f')[..24],StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(()=>PreviousReviewAccessContract.Read(Encoding.UTF8.GetBytes(forgedRoot),J(receipt),Folder(old),install,release,owned,now));

    }
    [Fact]
    public void WindowsRenewalRequiresSamePinnedPhysicalSourceAndExactLexicalFolder()
    {
        if(OperatingSystem.IsWindows())ExerciseWindowsRenewalSourcePin();
    }
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static void ExerciseWindowsRenewalSourcePin()
    {
        string parent=Path.Combine(Path.GetTempPath(),"library-renewal-source-"+Id());
        string source=Directory.CreateDirectory(Path.Combine(parent,"InventedSource")).FullName;
        string other=Directory.CreateDirectory(Path.Combine(parent,"OtherSource")).FullName;
        try
        {
            using var pins=new RecoveryPinnedNamespace();
            var prior=pins.PinDirectory(source);
            var exact=InstalledReviewAccessRenewalWizard.ConfirmSource(pins,prior,source,source);
            Assert.Equal(prior.Id,exact.Id);Assert.Equal(prior.Physical,exact.Physical);
            Assert.Throws<InvalidDataException>(()=>InstalledReviewAccessRenewalWizard.ConfirmSource(pins,prior,source,other));
            Assert.Throws<InvalidDataException>(()=>InstalledReviewAccessRenewalWizard.ConfirmSource(pins,prior,source,source.ToLowerInvariant()));
            var wrong=pins.PinDirectory(other);
            Assert.Throws<InvalidDataException>(()=>InstalledReviewAccessRenewalWizard.ConfirmSource(pins,wrong,source,source));
            // Simulate a claimed previous identity differing from the live
            // pinned identity without changing any actual directory.
            var wrongId=prior with{Id=wrong.Id};
            Assert.Throws<InvalidDataException>(()=>InstalledReviewAccessRenewalWizard.ConfirmSource(pins,wrongId,source,source));
            Assert.True(Record.Exception(()=>Directory.Move(source,Path.Combine(parent,"moved"))) is IOException or UnauthorizedAccessException);
            Assert.True(Directory.Exists(source));Assert.False(Directory.Exists(Path.Combine(parent,"moved")));
            pins.AssertAll(rehash:true);
        }
        finally{Directory.Delete(parent,true);}
    }

    [Fact]
    public void WindowsPriorCredentialIsOnlyReadAndNeverReplacedOrUnlockedWhileInUse()
    {
        if(!OperatingSystem.IsWindows())return;
        string parent=Path.Combine(Path.GetTempPath(),"library-renewal-namespace-"+Id());Directory.CreateDirectory(parent);
        string old=Path.Combine(parent,RecoveryPinnedNamespace.ReviewCredentialPrefix+Id());Directory.CreateDirectory(old);
        var contents=new Dictionary<string,byte[]>{{"worker.lock",[]},{"worker-access.dpapi","invented encrypted old bytes"u8.ToArray()},
            {"api-profile.json","invented old metadata"u8.ToArray()},{"review-access-provision.json","invented old receipt"u8.ToArray()}};
        try
        {
            foreach(var x in contents)File.WriteAllBytes(Path.Combine(old,x.Key),x.Value);
            using(var pins=new RecoveryPinnedNamespace())
            {
                var oldPin=pins.PinDirectory(old);
                using(var active=new FileStream(Path.Combine(old,"worker.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                    Assert.Throws<IOException>(()=>pins.OpenPreviousReviewLease(oldPin));
                using var prior=pins.OpenPreviousReviewLease(oldPin);
                Assert.True(prior.CanRead);Assert.False(prior.CanWrite);
                Assert.Throws<IOException>(()=>pins.OpenPreviousReviewLease(oldPin));
                foreach(var name in new[]{"worker-access.dpapi","api-profile.json","review-access-provision.json"})
                {
                    var file=pins.PinPreviousReviewFile(oldPin,prior,name);
                    var bytes=new byte[file.Length];file.ReadExactly(bytes);Assert.Equal(contents[name],bytes);
                    Assert.ThrowsAny<IOException>(()=>File.WriteAllBytes(Path.Combine(old,name),[9]));
                }
                Assert.Throws<IOException>(()=>pins.PinPreviousReviewFile(oldPin,prior,"arbitrary.json"));
                pins.AssertPreviousReviewLease(oldPin,prior);pins.AssertAll(rehash:true);
                var scratch=pins.PinDirectory(parent);var fresh=pins.CreateReviewCredentialRoot(scratch,Id());
                using var next=pins.CreateReviewWorkerLease(fresh);
                pins.CreateReviewCredentialFile(fresh,next,"worker-access.dpapi","new invented bytes"u8.ToArray());
                pins.CreateReviewCredentialFile(fresh,next,"api-profile.json","new invented metadata"u8.ToArray());
                pins.CreateReviewCredentialFile(fresh,next,"review-access-provision.json","new invented receipt"u8.ToArray());
                pins.AssertPreviousReviewLease(oldPin,prior);pins.AssertAll(rehash:true);
            }
            foreach(var x in contents)Assert.Equal(x.Value,File.ReadAllBytes(Path.Combine(old,x.Key)));
        }
        finally{Directory.Delete(parent,true);}
    }
}
