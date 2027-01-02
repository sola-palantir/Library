using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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
    string[]? boundRequestShas;
    bool[]? boundAdopted,boundRevoked;
    bool installedProfileRefused,pendingObserved;
    readonly HashSet<string> expiredProfileIds=new(StringComparer.Ordinal);
    internal sealed record State(string AccessId, ReviewConnectionLease? Lease, bool Revoked,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? RequestSha256=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] int? Generation=null);
    sealed record LeaseAnchor(ReviewConnectionProfile Profile,ReviewConnectionLease Lease,long IssuedTimestamp);
    sealed record RuntimeState(State Durable,LeaseAnchor? Anchor);
    RuntimeState runtime=new(new("",null,false),null);
    readonly record struct ClockObservation(DateTimeOffset Utc,long Timestamp);
    ClockObservation Observe(){long timestamp=clock.GetTimestamp();return new(clock.GetUtcNow(),timestamp);}
    static readonly TimeSpan MaximumDeviation=TimeSpan.FromSeconds(1);
    internal static State? ReadState(Catalog db)=>db.Integrations.SingleOrDefault(d=>d.Id==StateId) is { } document?JobRunner.Decode<State>(document.Payload):null;
    internal static bool Matches(State state,OrdinaryReviewAccessRecord record,int generation)=>
        state.AccessId==record.Request.Profile.AccessId&&((generation==0&&state.RequestSha256 is null&&state.Generation is null)||
        (state.RequestSha256==record.RequestSha256&&state.Generation==generation));
    internal static void RequireIrreversiblePrior(State? state,OrdinaryReviewAccessRecord record,DateTimeOffset now)
    {
        int generation=record.Renewal?.Generation??0;
        if(state is null||!Matches(state,record,generation)||state.Lease?.ExpiresUtc>now||
            generation>0&&!record.Adopted||record.Revoked&&!state.Revoked||
            (!state.Revoked&&record.Request.Profile.ExpiresUtc>now))
            throw new InvalidDataException("Exact durable prior read-only authorization must be revoked or expired with no active lease.");
    }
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
    IReadOnlyList<OrdinaryReviewAccessRecord>? InstalledChain()
    {
        if(installed is null)return null;
        lock(profileGate)
        {
            if(installedProfileRefused)return null;
            try
            {
                var chain=installed.ReadChain(clock.GetUtcNow());
                if(chain is null)
                {
                    if(boundRequestShas is not null)installedProfileRefused=true;
                    return null;
                }
                var shas=chain.Select(InstalledReviewAccess.Digest).ToArray();
                if(boundRequestShas is not null&&(shas.Length<boundRequestShas.Length||
                    !shas.Take(boundRequestShas.Length).SequenceEqual(boundRequestShas)||
                    Enumerable.Range(0,boundRequestShas.Length).Any(i=>boundAdopted![i]&&!chain[i].Adopted||boundRevoked![i]&&!chain[i].Revoked)))
                {installedProfileRefused=true;return null;}
                if(pendingObserved&&boundRequestShas is not null&&shas.Length==boundRequestShas.Length&&
                    Enumerable.Range(0,shas.Length).All(i=>boundAdopted![i]==chain[i].Adopted&&boundRevoked![i]==chain[i].Revoked))
                {installedProfileRefused=true;return null;} // unpublished attempt disappeared rather than completing monotonically
                pendingObserved=false;
                boundRequestShas=shas;boundAdopted=chain.Select(r=>r.Adopted).ToArray();boundRevoked=chain.Select(r=>r.Revoked).ToArray();return chain;
            }
            catch(OrdinaryReviewAccessPendingException){pendingObserved=true;return null;} // no grant while an append is unpublished
            catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or JsonException)
            {installedProfileRefused=true;return null;}
        }
    }
    public ReviewConnectionProfile? Profile=>installed is null?options.ReadOnlyConnection:InstalledChain()?.Last().Request.Profile;
    (OrdinaryReviewAccessRecord Record, ReviewConnectionLease Lease)? ActiveInstalled()
    {
        var chain=InstalledChain();var snapshot=Volatile.Read(ref runtime);
        if(chain is null){_=ActiveLease(null,snapshot,Observe());return null;}
        var record=chain[^1];
        bool exact=!record.Revoked&&(chain.Count==1||record.Adopted)&&Matches(snapshot.Durable,record,chain.Count-1);
        var lease=ActiveLease(exact?record.Request.Profile:null,snapshot,Observe());
        return exact&&lease is not null?(record,lease):null;
    }
    internal string? ActiveInstalledRequestSha256=>ActiveInstalled()?.Record.RequestSha256;
    internal async Task<T> WithActiveInstalledRequestSha256<T>(string expected,Func<T> sign,CancellationToken ct)
    {
        if(expected is not {Length:64}||!expected.All(char.IsAsciiHexDigitLower))
            throw new InvalidDataException("Exact active installed authorization digest required.");
        await gate.WaitAsync(ct);
        try
        {
            if(ActiveInstalledRequestSha256!=expected)throw new InvalidDataException("Exact active installed authorization changed.");
            ct.ThrowIfCancellationRequested();
            T result=sign();
            if(ActiveInstalledRequestSha256!=expected)throw new InvalidDataException("Exact active installed authorization changed.");
            return result;
        }
        finally{gate.Release();}
    }
    public bool Revoked => installed is not null&&InstalledChain()?.Last().Revoked==true||
        Profile is { } profile&&Volatile.Read(ref runtime).Durable is { } current&&current.AccessId==profile.AccessId&&current.Revoked;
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
    public ReviewConnectionLease? Lease=>installed is not null?ActiveInstalled()?.Lease:ActiveLease(Profile,Volatile.Read(ref runtime),Observe());
    public ReviewSessionOptions? Grant
    {
        get
        {
            var active=installed is not null?ActiveInstalled():null;
            var profile=installed is null?Profile:active?.Record.Request.Profile;
            var lease=installed is null?ActiveLease(profile,Volatile.Read(ref runtime),Observe()):active?.Lease;
            return profile is not null&&lease is not null?new(lease.SessionId,profile.Folder,profile.ApiOrigin,profile.TokenSha256,lease.IssuedUtc,lease.ExpiresUtc):null;
        }
    }
    async Task Change(Func<State,ReviewConnectionProfile,State> change,CancellationToken ct,bool onlyInitializeIfUnbound=false,Func<LeaseAnchor?>? newAnchor=null)
    {
        await gate.WaitAsync(ct);
        try
        {
            var chain=InstalledChain();
            var profile=(installed is null?options.ReadOnlyConnection:chain?.Last().Request.Profile)
                ??throw new InvalidOperationException("No exact locally approved read-only access is configured.");
            if(onlyInitializeIfUnbound&&Volatile.Read(ref runtime).Durable.AccessId==profile.AccessId)return;
            await using var db = await factory.CreateDbContextAsync(ct);
            var row = await db.Integrations.SingleOrDefaultAsync(d => d.Id == StateId, ct);
            bool adopting=false;
            var previous = row == null ? new State(profile.AccessId, null, false) : JobRunner.Decode<State>(row.Payload);
            if(installed is not null)
            {
                var record=chain![^1];int generation=chain.Count-1;
                try
                {
                    if(row is null&&generation!=0)
                        throw new InvalidDataException("Renewal requires exact durable prior authority.");
                    if(!Matches(previous,record,generation))
                    {
                        if(generation==0||row is null||record.Adopted||record.Revoked)throw new InvalidDataException("Installed authorization differs from durable identity.");
                        RequireIrreversiblePrior(previous,chain[^2],record.AppendedUtc!.Value);
                        RequireIrreversiblePrior(previous,chain[^2],clock.GetUtcNow());
                        // Verified append can advance exactly one durably terminated identity.
                        adopting=true;
                        previous=new(profile.AccessId,null,false,record.RequestSha256,generation);
                    }
                    else
                    {
                        if(generation>0&&!record.Adopted||record.Revoked&&!previous.Revoked)
                            throw new InvalidDataException("Durable adoption/revocation marker disagrees with catalog; manual review required.");
                        previous=previous with{RequestSha256=record.RequestSha256,Generation=generation};
                    }
                }
                catch(InvalidDataException)
                {
                    lock(profileGate)installedProfileRefused=true;
                    Volatile.Write(ref runtime,new(new("",null,false),null));
                    throw new InvalidOperationException("Installed review authorization differs from durable lineage; manual review required.");
                }
            }
            else if(previous.AccessId!=profile.AccessId)previous=new(profile.AccessId,null,false);
            var next=change(previous,profile);var anchor=newAnchor?.Invoke();
            if(next.Lease is not null&&(anchor is null||anchor.Profile!=profile||anchor.Lease!=next.Lease))
                throw new InvalidOperationException("Only a fresh process-bound lease transition can grant access.");
            Volatile.Write(ref runtime,new(previous with{Lease=null},null)); // persistence failure cannot grant access
            bool CurrentExact()=>installed is null?Profile==profile:InstalledChain() is { } current&&
                current.Count==chain!.Count&&current[^1]==chain[^1];
            if(!CurrentExact())throw new InvalidOperationException("Read-only profile changed during connection transition.");
            if(installed is not null)
            {
                if(adopting){installed.Mark(chain!,"adopt",clock.GetUtcNow());chain=InstalledChain()??throw new InvalidOperationException("Adoption marker unavailable.");}
                if(next.Revoked&&!chain![^1].Revoked){installed.Mark(chain,"revoked",clock.GetUtcNow());chain=InstalledChain()??throw new InvalidOperationException("Revocation marker unavailable.");}
                if(!CurrentExact())throw new InvalidOperationException("Read-only profile changed during marker transition.");
            }
            if (row == null) { row = new() { Id = StateId }; db.Integrations.Add(row); }
            row.Payload = ExecutionContract.Serialize(next); row.Revision++;
            db.Audit("read-only-worker-connection", next.Revoked ? "access revoked" : next.Lease == null ? "disconnected" : "connected; read-only; bounded folder; one-hour maximum");
            await db.SaveChangesAsync(ct);
            if(!CurrentExact())throw new InvalidOperationException("Read-only profile changed during connection transition.");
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
                "Installed read-only access was revoked; separately approved local renewal is required.");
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
        var profile=Profile;var observed=Observe();
        if(installed is not null)_=ActiveInstalled();
        else _=ActiveLease(profile,Volatile.Read(ref runtime),observed);
        var current=Volatile.Read(ref runtime).Durable;
        var chain=InstalledChain();
        return profile is not null&&current.AccessId==profile.AccessId&&!current.Revoked&&SecretMatches(profile,origin,header,observed.Utc)&&
            (installed is null||chain is not null&&!chain[^1].Revoked&&(chain.Count==1||chain[^1].Adopted)&&Matches(current,chain[^1],chain.Count-1));
    }
    // The freshly provisioned DPAPI worker may start before browser Connect.
    // Only an exact matching existing credential can initialize the durable
    // disconnected state; this issues NO lease/token and preserves revocation.
    internal async Task<bool> AuthorizeWorkerAsync(string origin,string header,CancellationToken ct)
    {
        var profile=Profile;var observed=Observe();
        if(installed is not null)_=ActiveInstalled();
        else _=ActiveLease(profile,Volatile.Read(ref runtime),observed);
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
        var lease=installed is not null?ActiveInstalled()?.Lease:ActiveLease(profile,snapshot,observed);bool active=ProfileActive(profile,now);
        bool revoked=installed is not null&&InstalledChain()?.Last().Revoked==true||profile is not null&&current.AccessId==profile.AccessId&&current.Revoked;
        return new {
            configured=profile is not null,state=profile is null?"not-configured":revoked?"revoked":!active?"authorization-expired":
                current.AccessId==profile.AccessId&&current.Lease is not null&&lease is null?"session-expired":lease==null?"disconnected":workerConnected?"connected":"waiting-for-worker",
            folder=profile?.Folder,apiOrigin=profile?.ApiOrigin,accessExpiresUtc=profile?.ExpiresUtc,sessionExpiresUtc=lease?.ExpiresUtc,
            canConnect=profile is not null&&!revoked&&active&&lease is null,
            canDisconnect=lease is not null,rememberedAccess=profile is not null&&!revoked,encoding=false,maxFiles=ReviewScan.MaxFiles,recursive=false,
            credentialStorage="Windows DPAPI for the authorizing Windows account; API stores a hash only",sessionMinutes=60
        };
    }
}
