using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace Library.Api;

// Explicit administrator-provisioned qualification-only worker identity.
// No private credential is stored, and no public/API issuance route exists.
internal sealed record NativeCandidateTerminalPairing(int Version,string PairingId,string QueueInstanceId,
    NativeCandidateCapability Capability,string InstallationTree,string SourceRootId,string TargetRootId,
    string PublicKeySpki,DateTimeOffset IssuedUtc,DateTimeOffset ExpiresUtc);
internal sealed record NativeCandidateTerminalAuthorization(int Version,string AuthorizationId,string PairingSha256,
    NativeCandidateResultBinding Binding,string InvocationSha256,DateTimeOffset IssuedUtc,DateTimeOffset ExpiresUtc,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ReceiptLifetimePolicy=null);

// Candidate-only accepted evidence. It is neither verified catalog media nor
// archive eligibility, and never authorizes moving/deleting the source.
public sealed record NativeCandidateCompletedEvidence(int Version,string PairingSha256,string AuthorizationSha256,
    string SessionId,string SignedReceiptSha256,string ProposalSha256,string NativeResultSha256,
    WorkerSource Candidate,DateTimeOffset AcceptedUtc,bool ArchiveEligible=false,bool Executable=false);

public sealed partial class NativeCandidateQueueStore
{
    private const int TerminalVersion=1;
    private static readonly JsonSerializerOptions TerminalJson=new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive=false,AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=64
    };
    // Deliberately process/store-instance-bound. A retained durable nonce is
    // not reactivated on restart, even if its signature would still verify.
    private readonly ConcurrentDictionary<string,byte> issuedTerminalSessions=new(StringComparer.Ordinal);

    private static bool TerminalId(string? value)=>value is not null &&
        Guid.TryParseExact(value,"N",out var id) && id!=Guid.Empty && value==id.ToString("N");
    private static bool TerminalHash(string? value,int size)=>value?.Length==size &&
        value.All(c=>"0123456789abcdef".Contains(c)) && value.Any(c=>c!='0');
    private static bool TerminalActive(DateTimeOffset issued,DateTimeOffset expires,DateTimeOffset now,TimeSpan max)=>
        issued.Offset==TimeSpan.Zero && expires.Offset==TimeSpan.Zero && now.Offset==TimeSpan.Zero &&
        issued<=now && now<expires && expires>issued && expires-issued<=max;

    private static T TerminalParse<T>(string value,int maximum=512*1024,bool canonical=false) where T:class
    {
        Require(value is not null && Encoding.UTF8.GetByteCount(value)<=maximum,"oversized terminal receipt/control data");
        var record=JsonSerializer.Deserialize<T>(value!,TerminalJson)
            ?? throw new InvalidDataException("Missing terminal receipt/control data.");
        if(canonical)Require(ExecutionContract.Serialize(record)==value,"noncanonical terminal history data");
        return record;
    }
    private static T Freeze<T>(T record) where T:class=>TerminalParse<T>(ExecutionContract.Serialize(record),262144);

    private static byte[] PairKey(NativeCandidateTerminalPairing pairing)
    {
        byte[] key;
        try { key=Convert.FromBase64String(pairing.PublicKeySpki); }
        catch(FormatException ex){throw new InvalidDataException("Invalid provisioned worker public key.",ex);}
        Require(Convert.ToBase64String(key)==pairing.PublicKeySpki,"noncanonical pairing key");
        _=NativeReceiptRoundtrip.PublicKeyDigest(key);
        return key;
    }
    private void CheckPairing(NativeCandidateTerminalPairing pairing,DateTimeOffset now)
    {
        var cap=pairing.Capability;
        Require(pairing.Version==TerminalVersion && TerminalId(pairing.PairingId) &&
            pairing.QueueInstanceId==InstanceId && cap is not null && cap.Version==NativeCandidateSupervision.Version &&
            TerminalId(cap.WorkerId) && TerminalHash(cap.InstallationCommit,40) && TerminalHash(pairing.InstallationTree,40) &&
            cap.FfmpegSha256==NativeCandidateSupervision.FfmpegSha256 && cap.FfprobeSha256==NativeCandidateSupervision.FfprobeSha256 &&
            cap.Profiles is {Length:>=1 and <=2} && cap.Profiles.All(p=>p is ReviewedPpsCandidateContract.Cpu or ReviewedPpsCandidateContract.Gpu) &&
            cap.Profiles.Distinct(StringComparer.Ordinal).Count()==cap.Profiles.Length &&
            cap.Roots is {Length:>=2 and <=32} && cap.Roots.All(r=>r is not null && r.Role is NativeCandidateSupervision.SourceRole or NativeCandidateSupervision.StageRole) &&
            cap.Roots.Select(r=>r.RootId).Distinct(StringComparer.OrdinalIgnoreCase).Count()==cap.Roots.Length &&
            cap.Roots.Any(r=>r.RootId==pairing.SourceRootId && r.Role==NativeCandidateSupervision.SourceRole) &&
            cap.Roots.Any(r=>r.RootId==pairing.TargetRootId && r.Role==NativeCandidateSupervision.StageRole) &&
            !string.Equals(pairing.SourceRootId,pairing.TargetRootId,StringComparison.OrdinalIgnoreCase) &&
            TerminalActive(pairing.IssuedUtc,pairing.ExpiresUtc,now,TimeSpan.FromHours(24)),
            "invalid or expired administrator pairing");
        _=PairKey(pairing);
    }

    private void CheckAuthorization(NativeCandidateTerminalAuthorization auth,NativeCandidateTerminalPairing pairing,
        Row row,DateTimeOffset now)
    {
        CheckPairing(pairing,now);
        Require(auth.Version==TerminalVersion && TerminalId(auth.AuthorizationId) &&
            auth.PairingSha256==NativeReceiptRoundtrip.Digest(pairing) &&
            TerminalHash(auth.InvocationSha256,64) && auth.Binding is not null &&
            ExecutionContract.Serialize(auth.Binding)==ExecutionContract.Serialize(ResultBinding(row)) &&
            NativeCandidateSupervision.Digest(pairing.Capability)==NativeCandidateSupervision.Digest(row.Capability) &&
            pairing.Capability.WorkerId==row.Snapshot.State.WorkerId &&
            pairing.SourceRootId==row.Command.SourceReview.Review.Source.RootId &&
            pairing.TargetRootId==row.Command.TargetRootId &&
            auth.IssuedUtc>=auth.Binding.ClaimedUtc && auth.IssuedUtc>=pairing.IssuedUtc &&
            auth.ExpiresUtc<=auth.Binding.ExpiresUtc && auth.ExpiresUtc<=pairing.ExpiresUtc &&
            (auth.ReceiptLifetimePolicy!=NativeReceiptVerificationContract.LongLifetimePolicy ||
                row.Command.DtsDurationPolicy is null&&row.Snapshot.Progress is {Phase:"candidate-ready",CompletedMilestones:11,CandidateBytes:>0}) &&
            TerminalActive(auth.IssuedUtc,auth.ExpiresUtc,now,NativeReceiptVerificationContract.MaximumDuration(auth.ReceiptLifetimePolicy)),
            "administrator authorization differs from exact pairing, claim or invocation");
        NativeCandidateSupervision.ValidateApproval(row.Command,row.Capability,row.Grant,row.Approval,now);
    }

    // Only trusted qualification controller/test friend assemblies can
    // provision. Exact approved digest is an immutable review correlation,
    // not an authentication mechanism. No route or untrusted key issuance.
    internal void ProvisionTerminalPairing(NativeCandidateTerminalPairing pairing,string approvedPairingSha256,DateTimeOffset now)
    {
        Require(TerminalEnabled,"terminal authority is disabled");
        Utc(now);pairing=Freeze(pairing);
        Require(NativeReceiptRoundtrip.Digest(pairing)==approvedPairingSha256,"exact administrator pairing approval required");
        CheckPairing(pairing,now);
        using var witnessGuard=LockTerminalWitness();
        using var db=Connect();using var tx=db.BeginTransaction(deferred:false);
        CheckHistory(db,tx);
        Execute(db,tx,"""
            INSERT INTO terminal_pairings(id,worker_id,pairing_sha256,pairing_json)
            VALUES($id,$worker,$sha,$json)
            """,("$id",pairing.PairingId),("$worker",pairing.Capability.WorkerId),
            ("$sha",approvedPairingSha256),("$json",ExecutionContract.Serialize(pairing)));
        CommitMutation(db,tx);
    }

    private static NativeCandidateTerminalPairing LoadPairing(SqliteConnection db,SqliteTransaction tx,string pairingSha)
    {
        using var cmd=Command(db,tx,"SELECT id,worker_id,pairing_sha256,pairing_json FROM terminal_pairings WHERE pairing_sha256=$sha",("$sha",pairingSha));
        using var rd=cmd.ExecuteReader();
        Require(rd.Read(),"approved terminal pairing not provisioned");
        var pairing=TerminalParse<NativeCandidateTerminalPairing>(rd.GetString(3),262144,canonical:true);
        Require(pairing.PairingId==rd.GetString(0) && pairing.Capability.WorkerId==rd.GetString(1) &&
            NativeReceiptRoundtrip.Digest(pairing)==rd.GetString(2) && rd.GetString(2)==pairingSha,
            "persisted terminal pairing differs");
        return pairing;
    }

    // Persists one exact challenge for the already claimed invocation. No
    // reissuance is possible for that job, even after restart or expiry.
    internal NativeReceiptChallenge AuthorizeTerminalReceipt(NativeCandidateTerminalAuthorization authorization,
        string approvedAuthorizationSha256,DateTimeOffset now)
    {
        Require(TerminalEnabled,"terminal authority is disabled");
        Utc(now);authorization=Freeze(authorization);
        Require(NativeReceiptRoundtrip.Digest(authorization)==approvedAuthorizationSha256,"exact administrator invocation authorization required");
        using var witnessGuard=LockTerminalWitness();
        using var db=Connect();using var tx=db.BeginTransaction(deferred:false);
        CheckHistory(db,tx);
        var row=Load(db,tx,authorization.Binding.Command.JobId);
        Require(row.Snapshot.State.Status=="running","terminal challenge requires running job");
        MatchClaim(db,tx,row,authorization.Binding.ClaimId,authorization.Binding.Capability.WorkerId,now);
        Require(row.Snapshot.LastContactUtc is { } contact && now-contact<MaximumProposalContactGap,"stale native claim");
        var pairing=LoadPairing(db,tx,authorization.PairingSha256);
        CheckAuthorization(authorization,pairing,row,now);
        var challenge=new NativeReceiptChallenge(NativeReceiptRoundtrip.Version,Guid.NewGuid().ToString("N"),
            Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)),authorization.InvocationSha256,
            NativeReceiptRoundtrip.PublicKeyDigest(PairKey(pairing)),authorization.Binding,now,authorization.ExpiresUtc,pairing.InstallationTree,authorization.ReceiptLifetimePolicy);
        NativeReceiptRoundtrip.ValidateChallenge(challenge,now);
        Execute(db,tx,"""
            INSERT INTO terminal_authorizations(job_id,pairing_id,authorization_sha256,authorization_json)
            VALUES($job,$pair,$sha,$json)
            """,("$job",row.Snapshot.State.JobId),("$pair",pairing.PairingId),
            ("$sha",approvedAuthorizationSha256),("$json",ExecutionContract.Serialize(authorization)));
        Execute(db,tx,"""
            INSERT INTO terminal_challenges(session_id,job_id,pairing_id,challenge_sha256,challenge_json,consumed)
            VALUES($session,$job,$pair,$sha,$json,0)
            """,("$session",challenge.SessionId),("$job",row.Snapshot.State.JobId),("$pair",pairing.PairingId),
            ("$sha",NativeReceiptRoundtrip.Digest(challenge)),("$json",ExecutionContract.Serialize(challenge)));
        CommitMutation(db,tx);
        Require(issuedTerminalSessions.TryAdd(challenge.SessionId,0),"duplicate ephemeral terminal session");
        return Freeze(challenge);
    }

    private sealed record TerminalChallengeRow(NativeReceiptChallenge Challenge,NativeCandidateTerminalAuthorization Authorization,
        NativeCandidateTerminalPairing Pairing,bool Consumed);

    private TerminalChallengeRow LoadTerminalChallenge(SqliteConnection db,SqliteTransaction tx,string session)
    {
        using var cmd=Command(db,tx,"""
            SELECT c.job_id,c.pairing_id,c.challenge_sha256,c.challenge_json,c.consumed,
                   a.authorization_sha256,a.authorization_json,a.pairing_id,p.pairing_sha256
              FROM terminal_challenges c JOIN terminal_authorizations a ON a.job_id=c.job_id
              JOIN terminal_pairings p ON p.id=c.pairing_id WHERE session_id=$session
            """,("$session",session));
        string pairingSha,job,pairingId;
        NativeReceiptChallenge challenge;
        NativeCandidateTerminalAuthorization authorization;
        bool consumed;
        using(var rd=cmd.ExecuteReader())
        {
            Require(rd.Read(),"unknown durable terminal challenge");
            job=rd.GetString(0);pairingId=rd.GetString(1);pairingSha=rd.GetString(8);
            challenge=TerminalParse<NativeReceiptChallenge>(rd.GetString(3),262144,canonical:true);
            authorization=TerminalParse<NativeCandidateTerminalAuthorization>(rd.GetString(6),262144,canonical:true);
            consumed=rd.GetInt64(4)!=0;
            Require(challenge.SessionId==session && challenge.Binding.Command.JobId==job &&
                authorization.Binding.Command.JobId==job && pairingId==rd.GetString(7) &&
                NativeReceiptRoundtrip.Digest(challenge)==rd.GetString(2) &&
                NativeReceiptRoundtrip.Digest(authorization)==rd.GetString(5),"persisted terminal challenge/authorization differs");
        }
        var pairing=LoadPairing(db,tx,pairingSha);
        Require(pairing.PairingId==pairingId && authorization.PairingSha256==pairingSha &&
            challenge.PublicKeySha256==NativeReceiptRoundtrip.PublicKeyDigest(PairKey(pairing)) &&
            challenge.InvocationSha256==authorization.InvocationSha256 && challenge.InstallationTree==pairing.InstallationTree &&
            ExecutionContract.Serialize(challenge.Binding)==ExecutionContract.Serialize(authorization.Binding) &&
            challenge.IssuedUtc>=authorization.IssuedUtc && challenge.ExpiresUtc<=authorization.ExpiresUtc &&
            challenge.ReceiptLifetimePolicy==authorization.ReceiptLifetimePolicy,
            "terminal challenge is not bound to exact authorized pairing and invocation");
        return new(challenge,authorization,pairing,consumed);
    }

    // The caller is the trusted local controller after authenticating the
    // exact private pipe frame, not a browser, external worker or public route.
    // This updates observational contact ONLY, never expiry, grant, nonce,
    // proof, job disposition, or slot ownership.
    internal NativeCandidateQueueSnapshot ReportReceiptVerification(NativeReceiptChallenge challenge,
        DispatchHeartbeat heartbeat,DateTimeOffset now)
    {
        Require(TerminalEnabled,"terminal authority is disabled");
        Utc(now);challenge=Freeze(challenge);
        using var witnessGuard=LockTerminalWitness();
        using var db=Connect();using var tx=db.BeginTransaction(deferred:false);
        CheckHistory(db,tx);
        // Receipt acceptance consumes the ephemeral authorization under this
        // same witness lock, even when a valid receipt is subsequently refused.
        // A heartbeat waiting behind that attempt must not refresh contact.
        Require(issuedTerminalSessions.ContainsKey(challenge.SessionId),"receipt verification session not issued by this live controller");
        var data=LoadTerminalChallenge(db,tx,challenge.SessionId);
        Require(!data.Consumed && NativeReceiptRoundtrip.Digest(challenge)==NativeReceiptRoundtrip.Digest(data.Challenge),
            "receipt verification differs from exact unconsumed challenge");
        NativeReceiptRoundtrip.ValidateChallenge(challenge,now);
        var row=Load(db,tx,challenge.Binding.Command.JobId);
        Require(row.Snapshot.State.Status=="running"&&row.Snapshot.Progress is {Phase:"candidate-ready",CompletedMilestones:11,CandidateBytes:>0}&&
            row.Snapshot.QuarantinedResult is null&&row.Snapshot.CompletedCandidate is null&&
            row.Snapshot.LastContactUtc is { } contact&&contact<=now&&now-contact<MaximumProposalContactGap,
            "receipt verification requires the fresh running candidate-ready claim");
        MatchClaim(db,tx,row,challenge.Binding.ClaimId,data.Pairing.Capability.WorkerId,now);
        CheckAuthorization(data.Authorization,data.Pairing,row,now);
        DispatchHeartbeat? previous=null;
        if(row.Snapshot.ReceiptVerification is { } observed)
        {
            NativeReceiptVerificationContract.ValidateState(observed,challenge);
            previous=new(challenge.Binding.ClaimId,row.Snapshot.State.CommandSha256,observed.Phase,observed.SessionId,observed.Sequence);
        }
        NativeReceiptVerificationContract.Validate(heartbeat,previous,challenge);
        var evidence=new NativeReceiptVerificationState(challenge.SessionId,heartbeat.Sequence!.Value,heartbeat.Phase,now,challenge.ExpiresUtc);
        NativeReceiptVerificationContract.ValidateState(evidence,challenge);
        var next=row.Snapshot with {State=row.Snapshot.State with {Revision=checked(row.Snapshot.State.Revision+1)},
            LastContactUtc=now,ReceiptVerification=evidence};
        Save(db,tx,row.Snapshot,next);
        CommitMutation(db,tx);
        return next;
    }

    static void CheckReceiptPhaseHistory(NativeCandidateQueueSnapshot snapshot,NativeReceiptChallenge challenge)
    {
        if(snapshot.ReceiptVerification is not { } observed)return;
        NativeReceiptVerificationContract.ValidateState(observed,challenge);
        Require(snapshot.Claim?.ClaimId==challenge.Binding.ClaimId&&snapshot.LastContactUtc==observed.ObservedUtc&&
            snapshot.Progress is {Phase:"candidate-ready",CompletedMilestones:11,CandidateBytes:>0},
            "persisted receipt verification differs from exact claimed candidate-ready evidence");
    }

    static void RequireFinalReceiptPhase(NativeCandidateQueueSnapshot snapshot,NativeReceiptChallenge challenge)
    {
        CheckReceiptPhaseHistory(snapshot,challenge);
        // Legacy/default direct qualification receipts have no phase history;
        // new managed sessions with any recorded phases must finish the exact
        // sequence. An explicitly authorized long challenge always needs it.
        if(challenge.ReceiptLifetimePolicy==NativeReceiptVerificationContract.LongLifetimePolicy||snapshot.ReceiptVerification is not null)
            Require(snapshot.ReceiptVerification is {Phase:NativeReceiptVerificationContract.LastPhase},
                "full receipt reproof phase evidence has not reached its final hash");
    }

    // Actual terminal authority for the isolated administered native exporter.
    // Public key is resolved from the persisted approved pairing, never from
    // caller receipt fields. No success path in ordinary quarantine mode.
    internal NativeCandidateQueueSnapshot AcceptTerminalReceipt(string json,long expectedRevision,DateTimeOffset now)
    {
        Require(TerminalEnabled,"terminal authority is disabled");
        Utc(now);
        var signed=TerminalParse<NativeSignedReceipt>(json);
        var session=signed.Payload.Challenge.SessionId;
        Require(issuedTerminalSessions.ContainsKey(session),"terminal session not issued by this live controller or already consumed");
        using var witnessGuard=LockTerminalWitness();
        using var db=Connect();using var tx=db.BeginTransaction(deferred:false);
        CheckHistory(db,tx);
        var data=LoadTerminalChallenge(db,tx,session);
        Require(!data.Consumed,"durable terminal challenge already consumed");
        NativeReceiptRoundtrip.Verify(signed,data.Challenge,PairKey(data.Pairing),now);
        // A cryptographically valid but refused attempt may not be retried by
        // correcting CAS/authority fields. Invalid signatures do not consume.
        Require(issuedTerminalSessions.TryRemove(session,out _),"terminal session already consumed");
        var row=Load(db,tx,data.Challenge.Binding.Command.JobId);
        Require(row.Snapshot.State.Status=="running" && row.Snapshot.State.Revision==expectedRevision &&
            row.Snapshot.QuarantinedResult is null && row.Snapshot.CompletedCandidate is null,
            "terminal receipt requires exact running revision");
        MatchClaim(db,tx,row,data.Challenge.Binding.ClaimId,data.Pairing.Capability.WorkerId,now);
        CheckAuthorization(data.Authorization,data.Pairing,row,now);
        Require(FreshResultContact(row.Snapshot,signed.Payload.Proposal,now),"stale terminal delivery or conflicting final bytes");
        RequireFinalReceiptPhase(row.Snapshot,data.Challenge);
        Require(signed.Payload.Proposal.DtsNormalizationSha256 is null,"normalized DTS final-path terminal receipt not qualified");
        var canonical=ExecutionContract.Serialize(signed);
        Require(Encoding.UTF8.GetByteCount(canonical)<=512*1024,"oversized terminal signed receipt");
        var evidence=CompletedEvidence(data,signed,now);
        var state=row.Snapshot.State with {Status="candidate-completed",Revision=checked(expectedRevision+1)};
        var next=row.Snapshot with {State=state,CompletedCandidate=evidence,ReviewReason=null};
        Execute(db,tx,"""
            INSERT INTO terminal_receipts(job_id,session_id,signed_sha256,receipt_json,accepted_utc)
            VALUES($job,$session,$sha,$json,$utc)
            """,("$job",state.JobId),("$session",session),("$sha",evidence.SignedReceiptSha256),
            ("$json",canonical),("$utc",now.ToString("O",CultureInfo.InvariantCulture)));
        Require(Execute(db,tx,"UPDATE terminal_challenges SET consumed=1 WHERE session_id=$id AND consumed=0",("$id",session))==1,
            "terminal nonce consumption race");
        Save(db,tx,row.Snapshot,next);
        Require(Execute(db,tx,"DELETE FROM active_slot WHERE slot=1 AND job_id=$job",("$job",state.JobId))==1,
            "active slot does not belong to exact completed candidate");
        // Receipt, state CAS, nonce consumption and slot release are one DB
        // transaction. External generation mismatch on crash blocks all use.
        CommitMutation(db,tx);
        return next;
    }

    private static NativeCandidateCompletedEvidence CompletedEvidence(TerminalChallengeRow data,NativeSignedReceipt signed,DateTimeOffset now)=>
        new(TerminalVersion,NativeReceiptRoundtrip.Digest(data.Pairing),NativeReceiptRoundtrip.Digest(data.Authorization),
            data.Challenge.SessionId,NativeReceiptRoundtrip.Digest(signed),NativeCandidateResultContract.Digest(signed.Payload.Proposal),
            signed.Payload.Proposal.NativeResultSha256,signed.Payload.Proposal.Candidate,now);

    private static string[] TerminalIds(SqliteConnection db,SqliteTransaction tx,string sql)
    {
        using var cmd=Command(db,tx,sql);using var rd=cmd.ExecuteReader();var list=new List<string>();
        while(rd.Read()) {Require(list.Count<MaximumAdmissions,"terminal history exceeds bounded capacity");list.Add(rd.GetString(0));}
        return list.ToArray();
    }

    // Called from CheckHistory under the same transaction. Exact external
    // witness additionally covers every persisted row, including revoked flags.
    private void CheckTerminalHistory(SqliteConnection db,SqliteTransaction tx)
    {
        var pairIds=TerminalIds(db,tx,"SELECT pairing_sha256 FROM terminal_pairings");
        var authJobs=TerminalIds(db,tx,"SELECT job_id FROM terminal_authorizations").ToHashSet(StringComparer.Ordinal);
        var challenges=TerminalIds(db,tx,"SELECT session_id FROM terminal_challenges");
        var receiptJobs=TerminalIds(db,tx,"SELECT job_id FROM terminal_receipts").ToHashSet(StringComparer.Ordinal);
        var completedJobs=TerminalIds(db,tx,"SELECT id FROM jobs WHERE status='candidate-completed'").ToHashSet(StringComparer.Ordinal);
        Require(receiptJobs.SetEquals(completedJobs),"terminal receipt/state history differs");
        if(!TerminalEnabled)Require(pairIds.Length==0 && authJobs.Count==0 && challenges.Length==0 &&
            receiptJobs.Count==0,"terminal history exists in disabled store");
        foreach(var pairSha in pairIds){var pairing=LoadPairing(db,tx,pairSha);CheckPairing(pairing,pairing.IssuedUtc);}
        var verificationJobs=new HashSet<string>(StringComparer.Ordinal);
        foreach(var session in challenges)
        {
            var data=LoadTerminalChallenge(db,tx,session);
            var job=data.Challenge.Binding.Command.JobId;
            Require(authJobs.Remove(job),"orphan or duplicate terminal challenge");
            var row=Load(db,tx,job);
            CheckAuthorization(data.Authorization,data.Pairing,row,data.Authorization.IssuedUtc);
            NativeReceiptRoundtrip.ValidateChallenge(data.Challenge,data.Challenge.IssuedUtc);
            CheckReceiptPhaseHistory(row.Snapshot,data.Challenge);
            if(row.Snapshot.ReceiptVerification is not null)verificationJobs.Add(job);
            if(!data.Consumed)
            {
                Require(!receiptJobs.Contains(job) && row.Snapshot.CompletedCandidate is null,"unconsumed challenge has completed evidence");
                continue;
            }
            Require(receiptJobs.Remove(job) && row.Snapshot.State.Status=="candidate-completed" &&
                row.Snapshot.QuarantinedResult is null && row.Snapshot.ReviewReason is null,
                "consumed terminal challenge has no exact completed state");
            using var cmd=Command(db,tx,"SELECT session_id,signed_sha256,receipt_json,accepted_utc FROM terminal_receipts WHERE job_id=$job",("$job",job));
            using var rd=cmd.ExecuteReader();Require(rd.Read(),"missing accepted terminal receipt");
            var signed=TerminalParse<NativeSignedReceipt>(rd.GetString(2),canonical:true);
            if(!DateTimeOffset.TryParseExact(rd.GetString(3),"O",CultureInfo.InvariantCulture,DateTimeStyles.None,out var accepted))
                throw new InvalidDataException("Invalid terminal receipt timestamp.");
            Require(rd.GetString(0)==session && rd.GetString(1)==NativeReceiptRoundtrip.Digest(signed),
                "persisted signed terminal receipt differs");
            NativeReceiptRoundtrip.Verify(signed,data.Challenge,PairKey(data.Pairing),accepted);
            CheckAuthorization(data.Authorization,data.Pairing,row,accepted);
            RequireFinalReceiptPhase(row.Snapshot,data.Challenge);
            Require(signed.Payload.Proposal.DtsNormalizationSha256 is null && FreshResultContact(row.Snapshot,signed.Payload.Proposal,accepted) &&
                row.Snapshot.CompletedCandidate==CompletedEvidence(data,signed,accepted),"completed candidate evidence differs from authenticated historic receipt");
        }
        Require(authJobs.Count==0 && receiptJobs.Count==0,"missing terminal challenge or receipt history");
        foreach(var id in TerminalIds(db,tx,"SELECT id FROM jobs"))
        {
            var row=Load(db,tx,id);
            Require((row.Snapshot.CompletedCandidate is not null)==completedJobs.Contains(id),
                "completed candidate snapshot differs from receipt history");
            Require((row.Snapshot.ReceiptVerification is not null)==verificationJobs.Contains(id),
                "orphan receipt verification history");
        }
        if(TerminalEnabled)
        {
            var unresolved=TerminalIds(db,tx,"SELECT id FROM jobs WHERE status IN ('running','cancel-requested','review-required')");
            var slot=TerminalIds(db,tx,"SELECT job_id FROM active_slot WHERE slot=1");
            Require(unresolved.Length<=1 && unresolved.SequenceEqual(slot),"terminal-enabled active slot differs from exact unresolved history");
        }
    }
}
