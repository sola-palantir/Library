using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Execution;
using Microsoft.EntityFrameworkCore;

namespace Library.Api;

// Durable revocation and session state share the existing catalog transaction
// boundary. No registration/credential minting endpoint. Static offline
// authorization remains supported in its previous scope; ordinary installed
// Docker may additionally read one independently provisioned protected profile.
public sealed class ReadOnlyConnection
{
    const string StateId = "read-only-worker-connection";
    readonly LibraryOptions options;
    readonly IDbContextFactory<Catalog> factory;
    readonly OrdinaryReviewAccessStorage? installed;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly object profileGate=new();
    string? boundRequestSha;
    bool installedProfileRefused;
    State state = new("", null, false);
    record State(string AccessId, ReviewConnectionLease? Lease, bool Revoked);
    public ReadOnlyConnection(LibraryOptions options,IDbContextFactory<Catalog> factory)
        :this(options,factory,CanUseInstalled(options)?
            new OrdinaryReviewAccessStorage(options.DataPath,Environment.MachineName):null){}
    // Internal generated test scope only. Product use is selected by exact
    // ordinary Linux-in-Docker runtime, not by a new option or HTTP input.
    internal ReadOnlyConnection(LibraryOptions options,IDbContextFactory<Catalog> factory,OrdinaryReviewAccessStorage? installed)
    {this.options=options;this.factory=factory;this.installed=installed;}
    static bool CanUseInstalled(LibraryOptions options)=>OperatingSystem.IsLinux()&&options.DataPath=="/data"&&
        OrdinaryCatalogAuthorityService.NativeContainer(Environment.MachineName)&&options.ExecutionBackend==ExecutionMode.Windows&&
        !options.CandidateQueueFixture&&!options.CandidateFullTitleScope&&!options.CandidateRecoveryScope&&
        options.ReadOnlyConnection is null&&options.ReviewSession is null;
    public ReviewConnectionProfile? Profile
    {
        get
        {
            if(installed is null)return options.ReadOnlyConnection;
            lock(profileGate)
            {
                if(installedProfileRefused)return null;
                try
                {
                    var record=installed.ReadCurrent(DateTimeOffset.UtcNow);
                    if(record is null)
                    {
                        if(boundRequestSha is not null)installedProfileRefused=true;
                        return null;
                    }
                    if(boundRequestSha is not null&&record.RequestSha256!=boundRequestSha)
                    {installedProfileRefused=true;return null;}
                    boundRequestSha=record.RequestSha256;return record.Request.Profile;
                }
                catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or JsonException)
                {installedProfileRefused=true;return null;}
            }
        }
    }
    public bool Revoked => Volatile.Read(ref state).Revoked;
    public bool Configured => Profile != null;
    static ReviewConnectionLease? ActiveLease(ReviewConnectionProfile? profile,State current,DateTimeOffset now)=>
        profile?.Active(now)==true&&!current.Revoked&&current.AccessId==profile.AccessId&&current.Lease?.ExpiresUtc>now?current.Lease:null;
    public ReviewConnectionLease? Lease=>ActiveLease(Profile,Volatile.Read(ref state),DateTimeOffset.UtcNow);
    public ReviewSessionOptions? Grant
    {
        get
        {
            var profile=Profile;
            var lease=ActiveLease(profile,Volatile.Read(ref state),DateTimeOffset.UtcNow);
            return profile is not null&&lease is not null?new(lease.SessionId,profile.Folder,profile.ApiOrigin,profile.TokenSha256,lease.IssuedUtc,lease.ExpiresUtc):null;
        }
    }
    async Task Change(Func<State,ReviewConnectionProfile,State> change,CancellationToken ct,bool onlyInitializeIfUnbound=false)
    {
        await gate.WaitAsync(ct);
        try
        {
            var profile=Profile??throw new InvalidOperationException("No exact locally approved read-only access is configured.");
            if(onlyInitializeIfUnbound&&Volatile.Read(ref state).AccessId==profile.AccessId)return;
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.Integrations.SingleOrDefaultAsync(d => d.Id == StateId, ct);
            var previous = row == null ? new State(profile.AccessId, null, false) : JobRunner.Decode<State>(row.Payload);
            if(previous.AccessId!=profile.AccessId)
            {
                // Existing static explicit offline authorizations preserve
                // their historical behavior. Installed create-only profile
                // never resets an older persisted revocation/identity.
                if(installed is not null)
                {
                    lock(profileGate)installedProfileRefused=true;
                    throw new InvalidOperationException("Installed review authorization differs from durable access identity; manual review required.");
                }
                previous=new(profile.AccessId,null,false);
            }
            var next=change(previous,profile);
            Volatile.Write(ref state,previous with{Lease=null}); // persistence failure cannot grant access
            if(Profile!=profile)throw new InvalidOperationException("Read-only profile changed during connection transition.");
            if (row == null) { row = new() { Id = StateId }; db.Integrations.Add(row); }
            row.Payload = ExecutionContract.Serialize(next); row.Revision++;
            db.Audit("read-only-worker-connection", next.Revoked ? "access revoked" : next.Lease == null ? "disconnected" : "connected; read-only; bounded folder; one-hour maximum");
            await db.SaveChangesAsync(ct);
            if(Profile!=profile)throw new InvalidOperationException("Read-only profile changed during connection transition.");
            Volatile.Write(ref state,next);
        }
        finally { gate.Release(); }
    }
    public async Task Initialize(CancellationToken ct)
    {
        if(!Configured)return;
        try{await Change((s,_)=>s with{Lease=null},ct);}
        catch(InvalidOperationException)when(installed is not null&&installedProfileRefused)
        {/* Refuse changed installed authority without preventing ordinary catalog startup. */}
    }
    public Task Connect(string folder,CancellationToken ct)
    {
        if(Profile is not { } expected||!expected.Active(DateTimeOffset.UtcNow))
            throw new InvalidOperationException("No approved, unexpired Windows worker access is configured. Connect cannot create or renew credentials.");
        if(!string.Equals(folder,expected.Folder,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Connect is restricted to the approved folder shown here.");
        return Change((s,profile)=>{
            if(profile!=expected||!profile.Active(DateTimeOffset.UtcNow))throw new InvalidOperationException("Exact approved worker access changed or expired.");
            if(s.Revoked)throw new InvalidOperationException(installed is null?"Read-only access was revoked. A new local authorization is required.":
                "Installed read-only access was revoked; this create-only authorization cannot be replaced or renewed.");
            if(s.Lease?.ExpiresUtc>DateTimeOffset.UtcNow)throw new InvalidOperationException("Disconnect the existing session before reconnecting.");
            var now=DateTimeOffset.UtcNow;var expires=now.AddHours(1);if(expires>profile.ExpiresUtc)expires=profile.ExpiresUtc;
            return s with{Lease=new(Guid.NewGuid().ToString("N"),profile.RootId,now,expires)};
        },ct);
    }
    public Task Disconnect(bool revoke,CancellationToken ct)=>Configured?Change((s,_)=>s with{Lease=null,Revoked=s.Revoked||revoke},ct):Task.CompletedTask;
    static bool SecretMatches(ReviewConnectionProfile? profile,string origin,string header)
    {
        if(profile is not { } p||!p.Active(DateTimeOffset.UtcNow)||origin!=p.ApiOrigin||
            !header.StartsWith("Bearer ",StringComparison.Ordinal))return false;
        var token=header[7..];
        return token.Length==64&&token.All(char.IsAsciiHexDigit)&&CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.ASCII.GetBytes(token)),Convert.FromHexString(p.TokenSha256));
    }
    public bool Authorize(string origin,string header)
    {
        var current=Volatile.Read(ref state);var profile=Profile;
        return profile is not null&&current.AccessId==profile.AccessId&&!current.Revoked&&SecretMatches(profile,origin,header);
    }
    // The freshly provisioned DPAPI worker may start before browser Connect.
    // Only an exact matching existing credential can initialize the durable
    // disconnected state; this issues NO lease/token and preserves revocation.
    internal async Task<bool> AuthorizeWorkerAsync(string origin,string header,CancellationToken ct)
    {
        var profile=Profile;
        if(!SecretMatches(profile,origin,header))return false;
        if(installed is not null&&Volatile.Read(ref state).AccessId!=profile!.AccessId)
        {
            try{await Change((s,_)=>s with{Lease=null},ct,onlyInitializeIfUnbound:true);}
            catch(InvalidOperationException)when(installedProfileRefused){return false;}
        }
        return Authorize(origin,header);
    }
    public object Status(bool workerConnected)
    {
        var profile=Profile;var current=Volatile.Read(ref state);var now=DateTimeOffset.UtcNow;
        var lease=ActiveLease(profile,current,now);
        return new {
            configured=profile is not null,state=profile is null?"not-configured":current.Revoked?"revoked":!profile.Active(now)?"authorization-expired":
                current.Lease?.ExpiresUtc<=now?"session-expired":lease==null?"disconnected":workerConnected?"connected":"waiting-for-worker",
            folder=profile?.Folder,apiOrigin=profile?.ApiOrigin,accessExpiresUtc=profile?.ExpiresUtc,sessionExpiresUtc=lease?.ExpiresUtc,
            canConnect=profile is not null&&!current.Revoked&&profile.Active(now)&&lease is null,
            canDisconnect=lease is not null,rememberedAccess=profile is not null&&!current.Revoked,encoding=false,maxFiles=ReviewScan.MaxFiles,recursive=false,
            credentialStorage="Windows DPAPI for the authorizing Windows account; API stores a hash only",sessionMinutes=60
        };
    }
}
