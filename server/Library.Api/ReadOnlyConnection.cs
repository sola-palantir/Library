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
    readonly TimeProvider clock;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly object profileGate=new();
    string? boundRequestSha;
    bool installedProfileRefused;
    readonly HashSet<string> expiredProfileIds=new(StringComparer.Ordinal);
    // State is the exact historical persisted JSON shape. A lease never
    // becomes effective merely because these durable bytes appear active.
    // The process-local anchor is atomically paired with freshly saved state.
    record State(string AccessId, ReviewConnectionLease? Lease, bool Revoked);
    sealed record LeaseAnchor(ReviewConnectionProfile Profile,ReviewConnectionLease Lease,long IssuedTimestamp);
    sealed record RuntimeState(State Durable,LeaseAnchor? Anchor);
    RuntimeState runtime=new(new("",null,false),null);
    readonly record struct ClockObservation(DateTimeOffset Utc,long Timestamp);
    ClockObservation Observe(){long timestamp=clock.GetTimestamp();return new(clock.GetUtcNow(),timestamp);}
    static readonly TimeSpan MaximumDeviation=TimeSpan.FromSeconds(1);
    public ReadOnlyConnection(LibraryOptions options,IDbContextFactory<Catalog> factory)
        :this(options,factory,CanUseInstalled(options)?
            new OrdinaryReviewAccessStorage(options.DataPath,Environment.MachineName):null){}
    // Internal generated test scope only. Product use is selected by exact
    // ordinary Linux-in-Docker runtime, not by a new option or HTTP input.
    internal ReadOnlyConnection(LibraryOptions options,IDbContextFactory<Catalog> factory,OrdinaryReviewAccessStorage? installed,TimeProvider? clock=null)
    {this.options=options;this.factory=factory;this.installed=installed;this.clock=clock??TimeProvider.System;}
    static bool CanUseInstalled(LibraryOptions options)=>OperatingSystem.IsLinux()&&
        OrdinaryCatalogAuthorityService.NativeContainer(Environment.MachineName)&&OrdinaryInstalledEnvironment.IsExactCurrent()&&
        OrdinaryCatalogAuthorityService.ExactOrdinaryOptions(options);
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
                    var record=installed.ReadCurrent(clock.GetUtcNow());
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
    public bool Revoked => Volatile.Read(ref runtime).Durable.Revoked;
    public bool Configured => Profile != null;
    bool ProfileActive(ReviewConnectionProfile? profile,DateTimeOffset now)
    {
        if(profile is null)return false;
        lock(profileGate)
        {
            // Once this exact identity is observed expired, a backwards
            // wall correction cannot reauthorize it in this process. An
            // issued-in-the-future profile is only temporarily unavailable.
            if(now>=profile.ExpiresUtc)expiredProfileIds.Add(profile.AccessId);
            return !expiredProfileIds.Contains(profile.AccessId)&&profile.Active(now);
        }
    }
    bool ValidLease(ReviewConnectionProfile? profile,RuntimeState current,ClockObservation observed)
    {
        var durable=current.Durable;var anchor=current.Anchor;var lease=durable.Lease;
        if(profile is null||anchor is null||lease is null||anchor.Profile!=profile||anchor.Lease!=lease||
            durable.Revoked||durable.AccessId!=profile.AccessId||!ProfileActive(profile,observed.Utc)||
            lease.RootId!=profile.RootId||lease.IssuedUtc<profile.IssuedUtc||lease.ExpiresUtc>profile.ExpiresUtc||
            observed.Utc<lease.IssuedUtc||observed.Utc>=lease.ExpiresUtc)return false;
        var duration=lease.ExpiresUtc-lease.IssuedUtc;
        if(duration<=TimeSpan.Zero||duration>TimeSpan.FromHours(1))return false;
        var elapsed=clock.GetElapsedTime(anchor.IssuedTimestamp,observed.Timestamp);
        if(elapsed<TimeSpan.Zero||elapsed>=duration)return false;
        // Both values are bounded by the original <=1h lease. No backward
        // wall movement can extend that elapsed deadline. A material clock
        // discontinuity invalidates the exact lease, never rebases it.
        var wallElapsed=observed.Utc-lease.IssuedUtc;
        return (wallElapsed-elapsed).Duration()<=MaximumDeviation;
    }
    ReviewConnectionLease? ActiveLease(ReviewConnectionProfile? profile,RuntimeState current,ClockObservation observed)
    {
        // Observe absolute profile expiry even when disconnected.
        bool active=ProfileActive(profile,observed.Utc);
        if(current.Anchor is null)return null;
        if(!active||!ValidLease(profile,current,observed))
        {
            // Sticky for this exact process lease, even if UTC later
            // corrects. A concurrent explicit transition may replace it.
            Interlocked.CompareExchange(ref runtime,current with{Anchor=null},current);return null;
        }
        return ReferenceEquals(Volatile.Read(ref runtime),current)?current.Durable.Lease:null;
    }
    public ReviewConnectionLease? Lease
    {
        get{var profile=Profile;return ActiveLease(profile,Volatile.Read(ref runtime),Observe());}
    }
    public ReviewSessionOptions? Grant
    {
        get
        {
            var profile=Profile;
            var lease=ActiveLease(profile,Volatile.Read(ref runtime),Observe());
            return profile is not null&&lease is not null?new(lease.SessionId,profile.Folder,profile.ApiOrigin,profile.TokenSha256,lease.IssuedUtc,lease.ExpiresUtc):null;
        }
    }
    async Task Change(Func<State,ReviewConnectionProfile,State> change,CancellationToken ct,bool onlyInitializeIfUnbound=false,Func<LeaseAnchor?>? newAnchor=null)
    {
        await gate.WaitAsync(ct);
        try
        {
            var profile=Profile??throw new InvalidOperationException("No exact locally approved read-only access is configured.");
            if(onlyInitializeIfUnbound&&Volatile.Read(ref runtime).Durable.AccessId==profile.AccessId)return;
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
            var next=change(previous,profile);var anchor=newAnchor?.Invoke();
            if(next.Lease is not null&&(anchor is null||anchor.Profile!=profile||anchor.Lease!=next.Lease))
                throw new InvalidOperationException("Only a fresh process-bound lease transition can grant access.");
            Volatile.Write(ref runtime,new(previous with{Lease=null},null)); // persistence failure cannot grant access
            if(Profile!=profile)throw new InvalidOperationException("Read-only profile changed during connection transition.");
            if (row == null) { row = new() { Id = StateId }; db.Integrations.Add(row); }
            row.Payload = ExecutionContract.Serialize(next); row.Revision++;
            db.Audit("read-only-worker-connection", next.Revoked ? "access revoked" : next.Lease == null ? "disconnected" : "connected; read-only; bounded folder; one-hour maximum");
            await db.SaveChangesAsync(ct);
            if(Profile!=profile)throw new InvalidOperationException("Read-only profile changed during connection transition.");
            var published=new RuntimeState(next,anchor);
            if(anchor is not null&&!ValidLease(profile,published,Observe()))
            {
                Volatile.Write(ref runtime,published with{Anchor=null});
                throw new InvalidOperationException("Clock changed or authorization expired during connection; explicitly reconnect.");
            }
            Volatile.Write(ref runtime,published);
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
        if(Profile is not { } expected||!ProfileActive(expected,clock.GetUtcNow()))
            throw new InvalidOperationException("No approved, unexpired Windows worker access is configured. Connect cannot create or renew credentials.");
        if(!string.Equals(folder,expected.Folder,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Connect is restricted to the approved folder shown here.");
        LeaseAnchor? anchor=null;
        return Change((s,profile)=>{
            var observed=Observe();
            if(profile!=expected||!ProfileActive(profile,observed.Utc))throw new InvalidOperationException("Exact approved worker access changed or expired.");
            if(s.Revoked)throw new InvalidOperationException(installed is null?"Read-only access was revoked. A new local authorization is required.":
                "Installed read-only access was revoked; this create-only authorization cannot be replaced or renewed.");
            // The durable old lease is not a live process grant. A still
            // valid anchor requires Disconnect; an invalidated or restarted
            // one can never revive, only this explicit new Connect can replace it.
            if(ActiveLease(profile,Volatile.Read(ref runtime),observed) is not null)
                throw new InvalidOperationException("Disconnect the existing session before reconnecting.");
            var now=observed.Utc;var expires=profile.ExpiresUtc-now<=TimeSpan.FromHours(1)?profile.ExpiresUtc:now.AddHours(1);
            var lease=new ReviewConnectionLease(Guid.NewGuid().ToString("N"),profile.RootId,now,expires);
            anchor=new(profile,lease,observed.Timestamp);
            return s with{Lease=lease};
        },ct,newAnchor:()=>anchor);
    }
    public Task Disconnect(bool revoke,CancellationToken ct)=>Configured?Change((s,_)=>s with{Lease=null,Revoked=s.Revoked||revoke},ct):Task.CompletedTask;
    bool SecretMatches(ReviewConnectionProfile? profile,string origin,string header,DateTimeOffset now)
    {
        if(profile is not { } p||!ProfileActive(p,now)||origin!=p.ApiOrigin||
            !header.StartsWith("Bearer ",StringComparison.Ordinal))return false;
        var token=header[7..];
        return token.Length==64&&token.All(char.IsAsciiHexDigit)&&CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.ASCII.GetBytes(token)),Convert.FromHexString(p.TokenSha256));
    }
    public bool Authorize(string origin,string header)
    {
        var profile=Profile;var current=Volatile.Read(ref runtime);var observed=Observe();
        _=ActiveLease(profile,current,observed); // observe discontinuity even on credential-only polling
        var durable=Volatile.Read(ref runtime).Durable;
        return profile is not null&&durable.AccessId==profile.AccessId&&!durable.Revoked&&SecretMatches(profile,origin,header,observed.Utc);
    }
    // The freshly provisioned DPAPI worker may start before browser Connect.
    // Only an exact matching existing credential can initialize the durable
    // disconnected state; this issues NO lease/token and preserves revocation.
    internal async Task<bool> AuthorizeWorkerAsync(string origin,string header,CancellationToken ct)
    {
        var profile=Profile;var observed=Observe();
        _=ActiveLease(profile,Volatile.Read(ref runtime),observed);
        if(!SecretMatches(profile,origin,header,observed.Utc))return false;
        if(installed is not null&&Volatile.Read(ref runtime).Durable.AccessId!=profile!.AccessId)
        {
            try{await Change((s,_)=>s with{Lease=null},ct,onlyInitializeIfUnbound:true);}
            catch(InvalidOperationException)when(installedProfileRefused){return false;}
        }
        return Authorize(origin,header);
    }
    public object Status(bool workerConnected)
    {
        var profile=Profile;var snapshot=Volatile.Read(ref runtime);var observed=Observe();var current=snapshot.Durable;var now=observed.Utc;
        var lease=ActiveLease(profile,snapshot,observed);bool active=ProfileActive(profile,now);
        return new {
            configured=profile is not null,state=profile is null?"not-configured":current.Revoked?"revoked":!active?"authorization-expired":
                current.Lease is not null&&lease is null?"session-expired":lease==null?"disconnected":workerConnected?"connected":"waiting-for-worker",
            folder=profile?.Folder,apiOrigin=profile?.ApiOrigin,accessExpiresUtc=profile?.ExpiresUtc,sessionExpiresUtc=lease?.ExpiresUtc,
            canConnect=profile is not null&&!current.Revoked&&active&&lease is null,
            canDisconnect=lease is not null,rememberedAccess=profile is not null&&!current.Revoked,encoding=false,maxFiles=ReviewScan.MaxFiles,recursive=false,
            credentialStorage="Windows DPAPI for the authorizing Windows account; API stores a hash only",sessionMinutes=60
        };
    }
}
