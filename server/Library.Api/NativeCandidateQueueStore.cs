using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Library.Api;

// Inert, candidate-only state store. Not registered in DI, API, deployment,
// scheduler or catalog. Inputs must come from a future authenticated, trusted
// controller; this is not a grant issuer or a worker authentication mechanism.
public record NativeCandidateClaimReceipt(string JobId, string ClaimId, string CommandSha256,
    string WorkerId, long Revision, DateTimeOffset ClaimedUtc, DateTimeOffset ExpiresUtc,
    ReviewedPpsCandidateCommand Command);
// An untrusted structurally correlated proposal, not candidate evidence. A
// future authenticated native verifier must independently establish proof and
// reconciliation authority; no code here can promote this record.
public sealed record NativeCandidateQuarantinedResult(NativeCandidateResultProposal Proposal,
    string ProposalSha256, DateTimeOffset ReceivedUtc);
public record NativeCandidateQueueReview(ReviewedPpsCandidateCommand Command, NativeCandidateQueueSnapshot Snapshot);
public record NativeCandidateQueueSnapshot(NativeCandidateQueueState State,
    NativeCandidateClaimReceipt? Claim = null, NativeCandidateProgress? Progress = null,
    DateTimeOffset? LastContactUtc = null, string? ReviewReason = null,
    NativeCandidateQuarantinedResult? QuarantinedResult = null,
    NativeCandidateCompletedEvidence? CompletedCandidate = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    NativeReceiptVerificationState? ReceiptVerification = null);

public sealed partial class NativeCandidateQueueStore
{
    private const int ApplicationId = 0x4c435131; // LCQ1, not a catalog DB
    private const int SchemaVersion = 3;
    public const int MaximumAdmissions = 256;
    private static readonly TimeSpan MaximumProposalContactGap = TimeSpan.FromMinutes(5);
    private readonly string path;
    public string InstanceId { get; }
    private const string SchemaSql = """
            PRAGMA application_id=1279480113;
            PRAGMA user_version=3;
            CREATE TABLE queue_identity (
                singleton INTEGER PRIMARY KEY CHECK(singleton=1), instance_id TEXT UNIQUE NOT NULL
            );
            CREATE TABLE grants (
                id TEXT PRIMARY KEY NOT NULL, digest TEXT NOT NULL, json TEXT NOT NULL,
                revoked INTEGER NOT NULL DEFAULT 0 CHECK(revoked IN (0,1))
            );
            CREATE TABLE jobs (
                id TEXT PRIMARY KEY NOT NULL, approval_id TEXT UNIQUE NOT NULL,
                grant_id TEXT NOT NULL REFERENCES grants(id),
                command_json TEXT NOT NULL, capability_json TEXT NOT NULL, approval_json TEXT NOT NULL,
                approval_revoked INTEGER NOT NULL DEFAULT 0 CHECK(approval_revoked IN (0,1)),
                status TEXT NOT NULL CHECK(status IN ('queued','paused','running','cancel-requested','cancelled','review-required','candidate-completed')),
                revision INTEGER NOT NULL CHECK(revision>=0), snapshot_json TEXT NOT NULL,
                stage_key TEXT UNIQUE NOT NULL
            );
            CREATE TABLE source_reservations (
                key TEXT PRIMARY KEY NOT NULL, job_id TEXT NOT NULL REFERENCES jobs(id)
            );
            CREATE TABLE active_slot (
                slot INTEGER PRIMARY KEY CHECK(slot=1),
                job_id TEXT UNIQUE NOT NULL REFERENCES jobs(id)
            );
            CREATE TABLE quarantined_results (
                job_id TEXT PRIMARY KEY NOT NULL REFERENCES jobs(id),
                proposal_id TEXT UNIQUE NOT NULL,
                proposal_sha256 TEXT UNIQUE NOT NULL,
                quarantine_json TEXT NOT NULL
            );
            CREATE TABLE terminal_state (
                singleton INTEGER PRIMARY KEY CHECK(singleton=1),
                enabled INTEGER NOT NULL CHECK(enabled IN (0,1)),
                generation INTEGER NOT NULL CHECK(generation>=0),
                state_sha256 TEXT NOT NULL
            );
            CREATE TABLE terminal_pairings (
                id TEXT PRIMARY KEY NOT NULL,
                worker_id TEXT UNIQUE NOT NULL,
                pairing_sha256 TEXT UNIQUE NOT NULL,
                pairing_json TEXT NOT NULL
            );
            CREATE TABLE terminal_authorizations (
                job_id TEXT PRIMARY KEY NOT NULL REFERENCES jobs(id),
                pairing_id TEXT NOT NULL REFERENCES terminal_pairings(id),
                authorization_sha256 TEXT UNIQUE NOT NULL,
                authorization_json TEXT NOT NULL
            );
            CREATE TABLE terminal_challenges (
                session_id TEXT PRIMARY KEY NOT NULL,
                job_id TEXT UNIQUE NOT NULL REFERENCES jobs(id),
                pairing_id TEXT NOT NULL REFERENCES terminal_pairings(id),
                challenge_sha256 TEXT UNIQUE NOT NULL,
                challenge_json TEXT NOT NULL,
                consumed INTEGER NOT NULL DEFAULT 0 CHECK(consumed IN (0,1))
            );
            CREATE TABLE terminal_receipts (
                job_id TEXT PRIMARY KEY NOT NULL REFERENCES jobs(id),
                session_id TEXT UNIQUE NOT NULL REFERENCES terminal_challenges(session_id),
                signed_sha256 TEXT UNIQUE NOT NULL,
                receipt_json TEXT NOT NULL,
                accepted_utc TEXT NOT NULL
            );
            """;
    private static readonly Lazy<string> ExpectedSchema = new(BuildExpectedSchema);

    private static readonly JsonSerializerOptions StrictJson = new(ExecutionContract.Json)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 32
    };
    private NativeCandidateQueueStore(string path, string expectedInstanceId, string? witnessPath=null) =>
        (this.path, InstanceId, this.witnessPath) = (path, expectedInstanceId, witnessPath);

    // Explicit creation only. Never overwrite an existing file, silently create
    // on open, migrate a catalog DB, or adopt an unknown schema.
    public static NativeCandidateQueueStore Create(string path)
    {
        var store = new NativeCandidateQueueStore(CheckPath(path), Guid.NewGuid().ToString("N"));
        using (new FileStream(store.path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        using var db = store.Connect(check: false);
        using var tx = db.BeginTransaction(deferred: false);
        Execute(db, tx, SchemaSql);
        Execute(db, tx, "INSERT INTO queue_identity(singleton,instance_id) VALUES(1,$id)", ("$id", store.InstanceId));
        Execute(db,tx,"INSERT INTO terminal_state(singleton,enabled,generation,state_sha256) VALUES(1,0,0,$sha)",("$sha",DisabledWitnessDigest));
        tx.Commit();
        return Open(store.path, store.InstanceId);
    }

    public static NativeCandidateQueueStore Open(string path, string expectedInstanceId)
    {
        if (!ValidInstanceId(expectedInstanceId))
            throw new ArgumentException("Canonical expected instance ID required.");
        var store = new NativeCandidateQueueStore(CheckPath(path), expectedInstanceId);
        using var guard=store.LockTerminalWitness();
        using var db = store.Connect(check: true);
        return store;
    }

    private static string CheckPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            Path.GetFullPath(path) != path || !path.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(Path.GetDirectoryName(path)))
            throw new ArgumentException("An explicit existing separate state directory and canonical .sqlite path are required.");
        // This is a separate, caller-provisioned state root; deployment must
        // enforce ACLs, physical root identity and exclusion from live media.
        for (var directory = new DirectoryInfo(Path.GetDirectoryName(path)!); directory is not null; directory = directory.Parent)
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("State directory reparse points are refused.");
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("State file reparse points are refused.");
        return path;
    }

    private SqliteConnection Connect(bool check = true)
    {
        CheckPath(path);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
            ForeignKeys = true, DefaultTimeout = 10
        }.ToString());
        try
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "PRAGMA synchronous=FULL;";
            cmd.ExecuteNonQuery();
            if (check)
            {
                using var tx = db.BeginTransaction(deferred: true);
                CheckDatabase(db, tx);
                tx.Commit();
            }
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private static bool ValidInstanceId(string? value) =>
        Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty && id.ToString("N") == value;

    // Canonical DDL from compiled code, materialized on the same SQLite
    // implementation. Include every table/index/trigger/view entry, including
    // generated autoindexes (null SQL), not only PRAGMA version markers.
    private static string SchemaFingerprint(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = Command(db, tx, "SELECT type,name,tbl_name,sql FROM sqlite_schema ORDER BY type,name,tbl_name");
        using var rd = cmd.ExecuteReader();
        var rows = new List<string?[]>();
        while (rd.Read())
        {
            Require(rows.Count < 64, "unexpected schema object count");
            rows.Add([rd.GetString(0),rd.GetString(1),rd.GetString(2),rd.IsDBNull(3)?null:rd.GetString(3)]);
        }
        return DerivedMedia.Digest(ExecutionContract.Serialize(rows));
    }

    private static string BuildExpectedSchema()
    {
        using var db = new SqliteConnection("Data Source=:memory:;Pooling=False");
        db.Open();
        using var tx = db.BeginTransaction(deferred:false);
        Execute(db,tx,SchemaSql);
        return SchemaFingerprint(db,tx);
    }

    private void CheckDatabase(SqliteConnection db, SqliteTransaction tx)
    {
        using (var marker=Command(db,tx,"PRAGMA application_id;"))
            Require(Convert.ToInt64(marker.ExecuteScalar())==ApplicationId,"not a native candidate state database");
        using (var version=Command(db,tx,"PRAGMA user_version;"))
            Require(Convert.ToInt64(version.ExecuteScalar())==SchemaVersion,"unsupported native candidate state schema");
        Require(SchemaFingerprint(db,tx)==ExpectedSchema.Value,"state schema differs from exact canonical definition");
        using (var query=Command(db,tx,"SELECT singleton,instance_id FROM queue_identity"))
        using (var rd=query.ExecuteReader())
        {
            Require(rd.Read() && rd.GetInt64(0)==1,"state instance identity missing");
            var observed=rd.GetString(1);
            Require(ValidInstanceId(observed) && !rd.Read(),"invalid state instance identity");
            Require(InstanceId==observed,"state database instance changed");
        }
        CheckTerminalWitness(db,tx);
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction tx, string sql,
        params (string Name, object Value)[] parameters)
    {
        var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        return cmd;
    }

    private static int Execute(SqliteConnection db, SqliteTransaction tx, string sql,
        params (string Name, object Value)[] parameters)
    {
        using var cmd = Command(db, tx, sql, parameters);
        return cmd.ExecuteNonQuery();
    }

    private static T Read<T>(string json)
    {
        if (json.Length > 262144) throw new InvalidDataException("Oversized persisted candidate data.");
        return JsonSerializer.Deserialize<T>(json, StrictJson)
            ?? throw new InvalidDataException("Malformed persisted candidate data.");
    }

    private static void Utc(DateTimeOffset now)
    {
        if (now.Offset != TimeSpan.Zero) throw new ArgumentException("Canonical UTC time required.");
    }

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidDataException("Native candidate queue: " + detail);
    }

    private sealed record Row(NativeCandidateQueueSnapshot Snapshot, ReviewedPpsCandidateCommand Command,
        NativeCandidateCapability Capability, NativeCandidateGrant Grant, NativeCandidateApproval Approval,
        bool GrantRevoked, bool ApprovalRevoked);

    private static Row Load(SqliteConnection db, SqliteTransaction tx, string jobId)
    {
        using var cmd = Command(db, tx, """
            SELECT j.snapshot_json,j.command_json,j.capability_json,g.json,j.approval_json,
                   g.revoked,j.approval_revoked,j.status,j.revision,j.approval_id,j.grant_id,g.digest
              FROM jobs j JOIN grants g ON j.grant_id=g.id WHERE j.id=$job
            """, ("$job", jobId));
        using var rd = cmd.ExecuteReader();
        if (!rd.Read()) throw new InvalidDataException("Unknown native candidate job.");
        var row = new Row(Read<NativeCandidateQueueSnapshot>(rd.GetString(0)),
            Read<ReviewedPpsCandidateCommand>(rd.GetString(1)), Read<NativeCandidateCapability>(rd.GetString(2)),
            Read<NativeCandidateGrant>(rd.GetString(3)), Read<NativeCandidateApproval>(rd.GetString(4)),
            rd.GetInt64(5) != 0, rd.GetInt64(6) != 0);
        var state = row.Snapshot.State ?? throw new InvalidDataException("Persisted queue state missing.");
        Require(state.JobId == jobId && state.JobId == row.Command.JobId && state.Status == rd.GetString(7) &&
            state.Revision == rd.GetInt64(8) && state.ApprovalId == rd.GetString(9) &&
            state.GrantId == rd.GetString(10) && state.GrantId == row.Grant.GrantId &&
            state.ApprovalId == row.Approval.ApprovalId && state.WorkerId == row.Capability.WorkerId &&
            state.CommandSha256 == ReviewedPpsCandidateContract.Digest(row.Command) &&
            state.ApprovalSha256 == NativeCandidateSupervision.Digest(row.Approval) &&
            state.GrantSha256 == NativeCandidateSupervision.Digest(row.Grant) &&
            state.GrantSha256 == rd.GetString(11), "persisted immutable state mismatch");
        return row;
    }

    private static string StageKey(ReviewedPpsCandidateCommand command) =>
        command.TargetRootId.ToUpperInvariant()+"/"+ReviewedPpsCandidateContract.Destination(command).ToUpperInvariant();

    // Verify all bounded historical reservations, including consumed cancelled
    // jobs, before any mutation can rely on their uniqueness. A missing key,
    // extra/orphan key or different owner fails closed, never repairs history.
    private void CheckHistory(SqliteConnection db, SqliteTransaction tx)
    {
        CheckDatabase(db,tx); // same immediate transaction as the mutation
        var jobs = new List<(string Id,string Stage)>();
        using (var query=Command(db,tx,"SELECT id,stage_key FROM jobs"))
        using (var rd=query.ExecuteReader())
        {
            while(rd.Read())
            {
                Require(jobs.Count<MaximumAdmissions,"state history exceeds bounded size");
                jobs.Add((rd.GetString(0),rd.GetString(1)));
            }
        }
        var expected = new Dictionary<string,string>(StringComparer.Ordinal);
        var expectedResults = new Dictionary<string,NativeCandidateQuarantinedResult>(StringComparer.Ordinal);
        var stages = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id,stage) in jobs)
        {
            var row=Load(db,tx,id);
            Require(stage==StageKey(row.Command) && stages.Add(stage),"stage reservation differs from immutable job");
            foreach (var key in NativeCandidateSupervision.SourceReservationKeys(row.Command))
                Require(expected.TryAdd(key,id),"duplicate historical source reservation");
            var snapshot = row.Snapshot;
            if (snapshot.QuarantinedResult is { } result)
            {
                var proposal = result.Proposal ?? throw new InvalidDataException("Quarantined proposal missing.");
                // A historical proposal remains a quarantine, even if the
                // authority was later revoked. Verify exact original binding at
                // its recorded receipt time, never infer current authorization.
                NativeCandidateResultContract.Validate(proposal,ResultBinding(row),result.ReceivedUtc);
                Require(snapshot.State.Status=="review-required" && snapshot.ReviewReason=="unverified-result-proposal" &&
                    FreshResultContact(snapshot,proposal,result.ReceivedUtc) &&
                    result.ProposalSha256==NativeCandidateResultContract.Digest(proposal),
                    "quarantined result differs from immutable history");
                Require(expectedResults.TryAdd(id,result),"duplicate quarantined job");
            }
            else Require(snapshot.ReviewReason!="unverified-result-proposal","quarantined result missing from history");
        }
        using (var check=Command(db,tx,"SELECT key,job_id FROM source_reservations"))
        using (var keys=check.ExecuteReader())
        {
            while(keys.Read())
                Require(expected.Remove(keys.GetString(0),out var owner) && owner==keys.GetString(1),
                    "extra or mismatched source reservation owner");
        }
        Require(expected.Count==0,"historical source reservation missing");
        using (var proposals=Command(db,tx,"SELECT job_id,proposal_id,proposal_sha256,quarantine_json FROM quarantined_results"))
        using (var rows=proposals.ExecuteReader())
        {
            while(rows.Read())
                Require(expectedResults.Remove(rows.GetString(0),out var expectedResult) &&
                    expectedResult.Proposal.ProposalId==rows.GetString(1) &&
                    expectedResult.ProposalSha256==rows.GetString(2) &&
                    ExecutionContract.Serialize(expectedResult)==rows.GetString(3),
                    "quarantined result row/owner differs from immutable history");
        }
        Require(expectedResults.Count==0,"historical quarantined result row missing");
        CheckTerminalHistory(db,tx);
    }

    private static void Save(SqliteConnection db, SqliteTransaction tx, NativeCandidateQueueSnapshot previous,
        NativeCandidateQueueSnapshot next)
    {
        Require(next.State.JobId == previous.State.JobId && next.State.Revision == checked(previous.State.Revision + 1),
            "invalid revision transition");
        Require(Execute(db, tx, """
            UPDATE jobs SET status=$status, revision=$next, snapshot_json=$snapshot
             WHERE id=$id AND revision=$old AND status=$previous
            """, ("$status", next.State.Status), ("$next", next.State.Revision),
            ("$snapshot", ExecutionContract.Serialize(next)), ("$id", next.State.JobId),
            ("$old", previous.State.Revision), ("$previous", previous.State.Status)) == 1, "stale state revision");
    }

    private static void Current(Row row, DateTimeOffset now)
    {
        Require(!row.GrantRevoked && !row.ApprovalRevoked, "grant or approval revoked");
        NativeCandidateSupervision.ValidateApproval(row.Command,row.Capability,row.Grant,row.Approval,now);
    }

    public NativeCandidateQueueSnapshot Admit(ReviewedPpsCandidateCommand command, NativeCandidateCapability capability,
        NativeCandidateGrant grant, NativeCandidateApproval approval, DateTimeOffset now)
    {
        Utc(now);
        // Freeze caller-owned arrays before validating/digesting/persisting the
        // same immutable snapshot. The transport must impose request size caps.
        command = Read<ReviewedPpsCandidateCommand>(ExecutionContract.Serialize(command));
        capability = Read<NativeCandidateCapability>(ExecutionContract.Serialize(capability));
        grant = Read<NativeCandidateGrant>(ExecutionContract.Serialize(grant));
        approval = Read<NativeCandidateApproval>(ExecutionContract.Serialize(approval));
        var state = NativeCandidateSupervision.Admit(command, capability, grant, approval, now,
            new HashSet<string>(), new HashSet<string>(), new HashSet<string>());
        using var guard=LockTerminalWitness();
        using var db = Connect();
        using var tx = db.BeginTransaction(deferred: false);
        CheckHistory(db,tx);
        using (var count = Command(db, tx, "SELECT COUNT(*) FROM jobs"))
            Require(Convert.ToInt64(count.ExecuteScalar()) < MaximumAdmissions, "bounded state capacity reached; review required");
        Execute(db, tx, """
            INSERT INTO grants(id,digest,json) VALUES($id,$digest,$json)
            ON CONFLICT(id) DO NOTHING
            """, ("$id", grant.GrantId), ("$digest", state.GrantSha256), ("$json", ExecutionContract.Serialize(grant)));
        using (var check = Command(db, tx, "SELECT digest,json,revoked FROM grants WHERE id=$id", ("$id", grant.GrantId)))
        using (var rd = check.ExecuteReader())
            Require(rd.Read() && rd.GetString(0) == state.GrantSha256 &&
                rd.GetString(1) == ExecutionContract.Serialize(grant) && rd.GetInt64(2) == 0,
                "different or revoked grant ID");
        var snapshot = new NativeCandidateQueueSnapshot(state);
        Execute(db, tx, """
            INSERT INTO jobs(id,approval_id,grant_id,command_json,capability_json,approval_json,status,revision,snapshot_json,stage_key)
            VALUES($job,$approval,$grant,$command,$capability,$review,$status,$revision,$snapshot,$stage)
            """, ("$job", state.JobId), ("$approval", state.ApprovalId), ("$grant", state.GrantId),
            ("$command", ExecutionContract.Serialize(command)), ("$capability", ExecutionContract.Serialize(capability)),
            ("$review", ExecutionContract.Serialize(approval)), ("$status", state.Status), ("$revision", state.Revision),
            ("$snapshot", ExecutionContract.Serialize(snapshot)),
            ("$stage", StageKey(command)));
        foreach (var key in NativeCandidateSupervision.SourceReservationKeys(command))
            Execute(db, tx, "INSERT INTO source_reservations(key,job_id) VALUES($key,$job)", ("$key", key), ("$job", state.JobId));
        CommitMutation(db,tx);
        return snapshot;
    }

    public NativeCandidateQueueSnapshot Get(string jobId)
    {
        using var guard=LockTerminalWitness();
        using var db = Connect();
        using var tx = db.BeginTransaction(deferred: true);
        CheckHistory(db,tx);
        var snapshot = Load(db, tx, jobId).Snapshot;
        tx.Commit();
        return snapshot;
    }

    // One audited transaction; consumers get exact persisted immutable
    // commands plus their current durable snapshots, never caller-provided
    // command lists or fabricated receipt state.
    public NativeCandidateQueueReview[] ListReviews()
    {
        using var guard=LockTerminalWitness();
        using var db=Connect();
        using var tx=db.BeginTransaction(deferred:true);
        CheckHistory(db,tx);
        var ids=new List<string>();
        using(var cmd=Command(db,tx,"SELECT id FROM jobs ORDER BY rowid"))
        using(var rd=cmd.ExecuteReader())
            while(rd.Read())ids.Add(rd.GetString(0));
        Require(ids.Count<=MaximumAdmissions,"bounded candidate queue history required");
        var rows=ids.Select(id=>{
            var row=Load(db,tx,id);
            return new NativeCandidateQueueReview(row.Command,row.Snapshot);
        }).ToArray();
        tx.Commit();
        return rows;
    }

    public NativeCandidateClaimReceipt Claim(string jobId, long expectedRevision, string authenticatedWorkerId,
        DateTimeOffset now)
    {
        Utc(now);
        using var guard=LockTerminalWitness();
        using var db = Connect();
        using var tx = db.BeginTransaction(deferred: false);
        CheckHistory(db,tx);
        var row = Load(db,tx,jobId);
        Current(row,now);
        var state = NativeCandidateSupervision.Claim(row.Snapshot.State,expectedRevision,row.Command,row.Capability,
            row.Grant,row.Approval,now,authenticatedWorkerId);
        // This singleton is deliberately never released by this foundation.
        // A separate reviewed receipt/reconciliation protocol must release it.
        // Independently refuse historical active/uncertain state, even if a
        // damaged state database lost the slot row.
        using (var existing = Command(db,tx,"SELECT COUNT(*) FROM jobs WHERE status IN ('running','cancel-requested','review-required')"))
            Require(Convert.ToInt64(existing.ExecuteScalar())==0,"active or unresolved claim already exists");
        Execute(db,tx,"INSERT INTO active_slot(slot,job_id) VALUES(1,$job)",("$job",jobId));
        var receipt = new NativeCandidateClaimReceipt(jobId,Guid.NewGuid().ToString("N"),state.CommandSha256,
            state.WorkerId,state.Revision,now,row.Approval.ExpiresUtc,row.Command);
        Save(db,tx,row.Snapshot,row.Snapshot with { State=state, Claim=receipt, LastContactUtc=now });
        CommitMutation(db,tx);
        return receipt;
    }

    public NativeCandidateQueueSnapshot Control(string jobId,long expectedRevision,string action,DateTimeOffset now)
    {
        Utc(now);
        using var guard=LockTerminalWitness();
        using var db = Connect();
        using var tx = db.BeginTransaction(deferred:false);
        CheckHistory(db,tx);
        var row = Load(db,tx,jobId);
        if (action is "pause" or "resume") Current(row,now);
        var state = NativeCandidateSupervision.Transition(row.Snapshot.State,expectedRevision,action);
        var next = row.Snapshot with { State=state, ReviewReason=action=="mark-uncertain"?"operator-uncertain":row.Snapshot.ReviewReason };
        Save(db,tx,row.Snapshot,next); CommitMutation(db,tx); return next;
    }

    private static void MatchClaim(SqliteConnection db, SqliteTransaction tx, Row row, string claimId,
        string authenticatedWorkerId, DateTimeOffset now)
    {
        Current(row,now);
        var snapshot=row.Snapshot; var claim=snapshot.Claim;
        Require(snapshot.State.Status is "running" or "cancel-requested" && claim is not null &&
            claim.ClaimId==claimId && claim.WorkerId==authenticatedWorkerId &&
            claim.WorkerId==snapshot.State.WorkerId && claim.JobId==snapshot.State.JobId &&
            claim.CommandSha256==snapshot.State.CommandSha256 && claim.Revision>0 &&
            claim.Revision<=snapshot.State.Revision && claim.ExpiresUtc==row.Approval.ExpiresUtc &&
            ReviewedPpsCandidateContract.Digest(claim.Command)==claim.CommandSha256 &&
            snapshot.LastContactUtc is not null && now>=snapshot.LastContactUtc && now>=claim.ClaimedUtc &&
            now<claim.ExpiresUtc, "stale, expired or mismatched authenticated claim correlation");
        using var check=Command(db,tx,"SELECT job_id FROM active_slot WHERE slot=1");
        Require((string?)check.ExecuteScalar()==snapshot.State.JobId,"active slot mismatch");
    }

    private NativeCandidateResultBinding ResultBinding(Row row)
    {
        var snapshot=row.Snapshot;
        var claim=snapshot.Claim ?? throw new InvalidDataException("Native result proposal requires the original persisted claim.");
        Require(claim.JobId==snapshot.State.JobId && claim.WorkerId==snapshot.State.WorkerId &&
            claim.CommandSha256==snapshot.State.CommandSha256 && claim.Revision>0 &&
            claim.Revision<=snapshot.State.Revision && claim.ExpiresUtc==row.Approval.ExpiresUtc &&
            ReviewedPpsCandidateContract.Digest(claim.Command)==claim.CommandSha256,
            "persisted claim does not bind exact native result proposal");
        return new(InstanceId,claim.ClaimId,claim.Revision,claim.ClaimedUtc,claim.ExpiresUtc,
            row.Command,row.Capability,row.Grant,row.Approval);
    }

    // Read-only transactional issuance check: the challenge producer must
    // inspect the exact persisted active slot and revocation flags, not merely
    // a running status in a returned snapshot. Admission still rechecks
    // current authority when the receipt arrives.
    internal void ValidateReceiptChallengeClaim(NativeCandidateResultBinding binding,DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(binding);
        Utc(now);
        using var guard=LockTerminalWitness();
        using var db=Connect();using var tx=db.BeginTransaction(deferred:true);
        CheckHistory(db,tx);
        var row=Load(db,tx,binding.Command.JobId);
        Require(row.Snapshot.State.Status=="running","receipt challenge requires a running claim");
        MatchClaim(db,tx,row,binding.ClaimId,binding.Capability.WorkerId,now);
        Require(ExecutionContract.Serialize(ResultBinding(row))==ExecutionContract.Serialize(binding) &&
            row.Snapshot.LastContactUtc is { } contact && contact<=now && now-contact<MaximumProposalContactGap,
            "receipt challenge differs from exact current fresh claim");
        tx.Commit();
    }

    private static bool FreshResultContact(NativeCandidateQueueSnapshot snapshot,
        NativeCandidateResultProposal proposal,DateTimeOffset now) =>
        snapshot.LastContactUtc is { } contact && contact<=now && now-contact<MaximumProposalContactGap &&
        (snapshot.Progress is not { CompletedMilestones: >=5 } finalized ||
            finalized.CandidateBytes==proposal.Candidate.Observation.Bytes);

    // Deliberately NOT completion or independently validated output. Even an
    // exact-looking result and matching journal hashes are caller assertions
    // until a separately authenticated native verifier establishes authority.
    // Record at most one immutable proposal and retain the active slot and
    // every reservation. There is no success/slot-release path in schema v2.
    public NativeCandidateQueueSnapshot QuarantineResult(string jobId,long expectedRevision,
        string authenticatedWorkerId, NativeCandidateResultProposal proposal,DateTimeOffset now)
    {
        Utc(now);
        proposal=Read<NativeCandidateResultProposal>(ExecutionContract.Serialize(proposal));
        using var guard=LockTerminalWitness();
        using var db=Connect();using var tx=db.BeginTransaction(deferred:false);
        CheckHistory(db,tx);
        var row=Load(db,tx,jobId);
        Require(row.Snapshot.State.Status=="running" && row.Snapshot.State.Revision==expectedRevision &&
            row.Snapshot.QuarantinedResult is null,"result proposal requires the exact current running claim");
        MatchClaim(db,tx,row,proposal.ClaimId,authenticatedWorkerId,now);
        NativeCandidateResultContract.Validate(proposal,ResultBinding(row),now);
        Require(FreshResultContact(row.Snapshot,proposal,now),"stale result delivery or conflicting finalized candidate bytes");
        var quarantined=new NativeCandidateQuarantinedResult(proposal,NativeCandidateResultContract.Digest(proposal),now);
        var state=NativeCandidateSupervision.Transition(row.Snapshot.State,expectedRevision,"mark-uncertain");
        var next=row.Snapshot with {State=state,ReviewReason="unverified-result-proposal",
            QuarantinedResult=quarantined};
        Execute(db,tx,"""
            INSERT INTO quarantined_results(job_id,proposal_id,proposal_sha256,quarantine_json)
            VALUES($job,$proposal,$sha,$json)
            """,("$job",jobId),("$proposal",proposal.ProposalId),("$sha",quarantined.ProposalSha256),
            ("$json",ExecutionContract.Serialize(quarantined)));
        Save(db,tx,row.Snapshot,next);
        CommitMutation(db,tx);return next;
    }

    public NativeCandidateQueueSnapshot ReportProgress(string jobId,string claimId,string authenticatedWorkerId,
        NativeCandidateProgress progress,DateTimeOffset now)
    {
        Utc(now);
        using var guard=LockTerminalWitness();
        using var db=Connect(); using var tx=db.BeginTransaction(deferred:false);
        CheckHistory(db,tx);
        var row=Load(db,tx,jobId);
        MatchClaim(db,tx,row,claimId,authenticatedWorkerId,now);
        NativeCandidateProgressContract.Validate(progress,row.Snapshot.Progress,row.Command.SourceReview.Review.Source.Observation.Bytes);
        Require(progress.Phase!="reconciling" && (row.Snapshot.Progress is not null || progress.Phase=="hashing-source"),
            "fresh claim must begin with hashing; reconciliation is not supported");
        var next=row.Snapshot with {State=row.Snapshot.State with {Revision=checked(row.Snapshot.State.Revision+1)},
            Progress=progress,LastContactUtc=now};
        Save(db,tx,row.Snapshot,next); CommitMutation(db,tx); return next;
    }

    public NativeCandidateQueueSnapshot ReportReview(string jobId,string claimId,string authenticatedWorkerId,
        string reason,DateTimeOffset now)
    {
        Utc(now);
        Require(reason is "retained-partial" or "cancelled-unconfirmed" or "disconnected","unqualified review reason");
        using var guard=LockTerminalWitness();
        using var db=Connect(); using var tx=db.BeginTransaction(deferred:false);
        CheckHistory(db,tx);
        var row=Load(db,tx,jobId);
        MatchClaim(db,tx,row,claimId,authenticatedWorkerId,now);
        var result=Uncertain(db,tx,row,reason);
        CommitMutation(db,tx); return result;
    }

    private static NativeCandidateQueueSnapshot Uncertain(SqliteConnection db,SqliteTransaction tx,Row row,string reason)
    {
        var prev=row.Snapshot;
        var state=NativeCandidateSupervision.Transition(prev.State,prev.State.Revision,"mark-uncertain");
        var next=prev with {State=state,ReviewReason=reason};
        Save(db,tx,prev,next); return next;
    }

    private static string[] Jobs(SqliteConnection db,SqliteTransaction tx)
    {
        using var cmd=Command(db,tx,"SELECT id FROM jobs WHERE status IN ('queued','paused','running','cancel-requested')");
        using var rd=cmd.ExecuteReader(); var ids=new List<string>();
        while(rd.Read()) ids.Add(rd.GetString(0));
        return ids.ToArray();
    }

    // Explicit recovery maintenance only. A stale or expired claim is uncertain,
    // never queued again; retained active/source reservations do not disappear.
    public int Sweep(DateTimeOffset now,TimeSpan staleAfter)
    {
        Utc(now);
        if(staleAfter<=TimeSpan.Zero || staleAfter>TimeSpan.FromHours(1)) throw new ArgumentException("Bounded stale interval required.");
        using var guard=LockTerminalWitness();
        using var db=Connect();using var tx=db.BeginTransaction(deferred:false);
        CheckHistory(db,tx);
        int changed=0;
        foreach(var id in Jobs(db,tx))
        {
            var row=Load(db,tx,id);var snapshot=row.Snapshot;
            bool expired=row.GrantRevoked||row.ApprovalRevoked||now<row.Grant.IssuedUtc||now<row.Approval.IssuedUtc||
                now>=row.Grant.ExpiresUtc||now>=row.Approval.ExpiresUtc;
            if(snapshot.State.Status is "running" or "cancel-requested")
            {
                if(expired||snapshot.LastContactUtc is null||now-snapshot.LastContactUtc>=staleAfter)
                {Uncertain(db,tx,row,expired?"authority-expired-or-revoked":"worker-stale");changed++;}
            }
            else if(expired)
            {
                Save(db,tx,snapshot,snapshot with {State=NativeCandidateSupervision.Transition(snapshot.State,snapshot.State.Revision,"cancel"),ReviewReason="authority-expired-or-revoked"});
                changed++;
            }
        }
        CommitMutation(db,tx);return changed;
    }

    public void RevokeGrant(string grantId,DateTimeOffset now) => Revoke(grantId,now,grant:true);
    public void RevokeApproval(string approvalId,DateTimeOffset now) => Revoke(approvalId,now,grant:false);
    private void Revoke(string id,DateTimeOffset now,bool grant)
    {
        Utc(now);
        using var guard=LockTerminalWitness();
        using var db=Connect();using var tx=db.BeginTransaction(deferred:false);
        CheckHistory(db,tx);
        var sql=grant?"UPDATE grants SET revoked=1 WHERE id=$id":"UPDATE jobs SET approval_revoked=1 WHERE approval_id=$id";
        Require(Execute(db,tx,sql,("$id",id))==1,"unknown authority to revoke");
        foreach(var job in Jobs(db,tx))
        {
            var row=Load(db,tx,job);
            if(!(grant?row.Grant.GrantId==id:row.Approval.ApprovalId==id))continue;
            var snapshot=row.Snapshot;
            if(snapshot.State.Status is "running" or "cancel-requested")Uncertain(db,tx,row,"authority-revoked");
            else Save(db,tx,snapshot,snapshot with {State=NativeCandidateSupervision.Transition(snapshot.State,snapshot.State.Revision,"cancel"),ReviewReason="authority-revoked"});
        }
        CommitMutation(db,tx);
    }
}
