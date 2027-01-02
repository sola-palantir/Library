using System.Globalization;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Microsoft.Data.Sqlite;

namespace Library.Api;

// Historical observation only. This does not issue a grant, claim, nonce,
// promotion authorization, or catalog/archive eligibility. The caller must
// retain independent expected identities and revalidate the actual files.
internal sealed record NativeCandidateTerminalEvidenceReview(string QueueInstanceId,string JobId,
    string CommandSha256,string SignedReceiptSha256);
internal sealed record NativeCandidateTerminalEvidence(string Algorithm,string QueueInstanceId,long WitnessGeneration,
    string WitnessStateSha256,ReviewedPpsCandidateCommand Command,NativeCandidateCompletedEvidence Completed,
    string SignedReceiptJson,string PairedPublicKeySpki,bool PromotionAuthorized=false);

public sealed partial class NativeCandidateQueueStore
{
    // Only a stopped, administrator-controlled workspace may be reviewed.
    // The existing witness lock blocks concurrent cooperative writers while
    // examining the database. It is not an OS process-exit certificate, nor
    // does it protect against joint state+witness rollback/substitution.
    internal static NativeCandidateTerminalEvidence ReadCompletedTerminalEvidence(string path,string witnessPath,
        NativeCandidateTerminalEvidenceReview expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        Require(ValidInstanceId(expected.QueueInstanceId)&&TerminalId(expected.JobId)&&
            TerminalHash(expected.CommandSha256,64)&&TerminalHash(expected.SignedReceiptSha256,64),
            "independently recorded exact terminal review identities required");
        path=CheckPath(path);
        witnessPath=CheckWitnessPath(path,witnessPath);
        var store=new NativeCandidateQueueStore(path,expected.QueueInstanceId,witnessPath);
        using var dbDirectory=PinEvidenceDirectory(Path.GetDirectoryName(path)!);
        using var witnessDirectory=PinEvidenceDirectory(Path.GetDirectoryName(witnessPath)!);
        // Reuse the same stable lock bytes and exclusive sharing semantics,
        // but unlike mutation-capable open, request only read access.
        using var guard=store.LockTerminalWitness(readOnly:true);
        store.AssertSettledEvidenceFiles();
        // Hold regular DB and witness files against cooperative writes and
        // replacement (Windows FileShare.Read) for the whole review.
        using var pinnedDb=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        using var pinnedWitness=new FileStream(witnessPath,FileMode.Open,FileAccess.Read,FileShare.Read);
        AssertEvidenceFileIdentity(path,pinnedDb.SafeFileHandle,dbDirectory);
        AssertEvidenceFileIdentity(witnessPath,pinnedWitness.SafeFileHandle,witnessDirectory);
        AssertRollbackJournalHeader(pinnedDb);
        store.AssertSettledEvidenceFiles();
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false,ForeignKeys=true,DefaultTimeout=10
        }.ToString());
        db.Open();
        using(var mode=db.CreateCommand())
        {
            mode.CommandText="PRAGMA journal_mode;";
            Require(string.Equals(mode.ExecuteScalar() as string,"delete",StringComparison.OrdinalIgnoreCase),
                "read-only terminal evidence requires settled rollback-journal mode");
            mode.CommandText="PRAGMA query_only=ON;";
            mode.ExecuteNonQuery();
        }
        using var tx=db.BeginTransaction(deferred:true);
        store.CheckHistory(db,tx);
        // A coherent terminal witness can still describe unresolved work.
        // Do not export from an active or pending workspace.
        Require(TerminalIds(db,tx,"SELECT id FROM jobs WHERE status NOT IN ('candidate-completed','cancelled')").Length==0&&
            TerminalIds(db,tx,"SELECT job_id FROM active_slot").Length==0,
            "terminal evidence requires stopped settled job history");
        var row=Load(db,tx,expected.JobId);
        Require(row.Snapshot.State.Status=="candidate-completed"&&row.Snapshot.CompletedCandidate is not null&&
            row.Snapshot.State.CommandSha256==expected.CommandSha256&&
            row.Snapshot.CompletedCandidate.SignedReceiptSha256==expected.SignedReceiptSha256,
            "terminal evidence differs from independently recorded exact job, command or receipt");
        var completed=row.Snapshot.CompletedCandidate!;
        var data=store.LoadTerminalChallenge(db,tx,completed.SessionId);
        Require(data.Consumed,"terminal receipt challenge is not consumed");
        string signedJson;
        DateTimeOffset accepted;
        using(var cmd=Command(db,tx,"SELECT session_id,signed_sha256,receipt_json,accepted_utc FROM terminal_receipts WHERE job_id=$job",("$job",expected.JobId)))
        using(var rd=cmd.ExecuteReader())
        {
            Require(rd.Read()&&rd.GetString(0)==completed.SessionId&&rd.GetString(1)==expected.SignedReceiptSha256,
                "exact accepted terminal receipt missing");
            signedJson=rd.GetString(2);
            if(!DateTimeOffset.TryParseExact(rd.GetString(3),"O",CultureInfo.InvariantCulture,DateTimeStyles.None,out accepted))
                throw new InvalidDataException("Invalid completed evidence timestamp.");
            Require(!rd.Read(),"duplicate accepted terminal receipt");
        }
        var signed=TerminalParse<NativeSignedReceipt>(signedJson,canonical:true);
        Require(NativeReceiptRoundtrip.Digest(signed)==expected.SignedReceiptSha256&&
            completed==CompletedEvidence(data,signed,accepted),"completed receipt projection differs");
        // CheckHistory already verifies all historical signatures; explicitly
        // reverify this exported receipt at its recorded acceptance instant.
        NativeReceiptRoundtrip.Verify(signed,data.Challenge,PairKey(data.Pairing),accepted);
        store.CheckAuthorization(data.Authorization,data.Pairing,row,accepted);
        RequireFinalReceiptPhase(row.Snapshot,data.Challenge);
        var marker=ReadTerminalMarker(db,tx,true);
        store.CheckTerminalWitness(db,tx);
        var evidence=new NativeCandidateTerminalEvidence("native-candidate-terminal-readonly-evidence-v1",store.InstanceId,
            marker.Generation,marker.StateSha256,row.Command,completed,signedJson,data.Pairing.PublicKeySpki);
        tx.Commit();
        db.Close();
        AssertEvidenceFileIdentity(path,pinnedDb.SafeFileHandle,dbDirectory);
        AssertEvidenceFileIdentity(witnessPath,pinnedWitness.SafeFileHandle,witnessDirectory);
        AssertRollbackJournalHeader(pinnedDb);
        store.AssertSettledEvidenceFiles();
        return evidence;
    }

    // Local administrator export for a *previously accepted* strict
    // catalog-bound candidate. The prior plan digest and expected receipt IDs
    // come from independent retained review; no unsigned caller history is
    // accepted as a completed catalog proof and no new permission is issued.
    internal static CatalogPromotionHistory ReadCatalogPromotionHistory(string path,string witnessPath,
        NativeCandidateTerminalEvidenceReview expected,string approvedCandidatePlanPath,string approvedCandidatePlanSha256)
    {
        var evidence=ReadCompletedTerminalEvidence(path,witnessPath,expected);
        using var pinnedPlan=ManagedCandidateAppPlanContract.OpenVerifiedFile(approvedCandidatePlanPath,approvedCandidatePlanSha256);
        var plan=ManagedCandidateAppPlanContract.ReadApproved(approvedCandidatePlanPath,approvedCandidatePlanSha256,evidence.Completed.AcceptedUtc);
        Require(ManagedCandidateAppPlanContract.IsFullTitle(plan)&&plan.CatalogSelectionSha256 is {Length:64}&&
            plan.CommandSha256==expected.CommandSha256&&ExecutionContract.Serialize(plan.Command)==ExecutionContract.Serialize(evidence.Command)&&
            plan.Command.SourceReview.EditorialClockPolicy is null&&plan.Command.DtsDurationPolicy is null,
            "exact historical strict catalog-bound plan required");
        var signed=TerminalParse<NativeSignedReceipt>(evidence.SignedReceiptJson,canonical:true);
        var binding=signed.Payload.Challenge;
        Require(binding.InvocationSha256==plan.InvocationSha256&&binding.InstallationTree==plan.InstallationTree&&
            binding.Binding.Capability.InstallationCommit==plan.InstallationCommit&&
            binding.ReceiptLifetimePolicy==NativeReceiptVerificationContract.LongLifetimePolicy&&
            binding.Binding.QueueInstanceId==evidence.QueueInstanceId&&
            signed.Payload.Proposal.Candidate==evidence.Completed.Candidate,
            "historical receipt differs from exact approved plan provenance");
        string selectionPath=Path.Combine(Path.GetDirectoryName(plan.InvocationPath)!,ManagedCandidateAppPlanContract.CatalogSelectionName);
        using var selectionFile=ManagedCandidateAppPlanContract.OpenVerifiedFile(selectionPath,plan.CatalogSelectionSha256!);
        Require(selectionFile.Length is >0 and <=CatalogCandidateSelectionContract.MaximumBytes,"bounded exact historical catalog selection");
        var bytes=new byte[checked((int)selectionFile.Length)];selectionFile.ReadExactly(bytes);
        Require(selectionFile.ReadByte()==-1,"historical selection changed");
        var selection=CatalogCandidateSelectionContract.ReadApproved(bytes,plan.CatalogSelectionSha256!);
        CatalogCandidateSelectionContract.Match(selection,plan.CatalogSelectionSha256!,plan.Command,
            selection.NativeRootMappingIdentity??throw new InvalidDataException("Historical selection root mapping missing."));
        var history=new CatalogPromotionHistory(1,evidence.QueueInstanceId,evidence.WitnessGeneration,evidence.WitnessStateSha256,
            approvedCandidatePlanSha256,plan.InvocationSha256,selection,plan.CatalogSelectionSha256!,
            evidence.Completed.SignedReceiptSha256,evidence.SignedReceiptJson,evidence.PairedPublicKeySpki,
            evidence.Completed.AcceptedUtc);
        _=CatalogCandidatePromotionContract.ValidateHistory(history,CatalogCandidatePromotionContract.Digest(history));
        return history;
    }

    private static void AssertRollbackJournalHeader(FileStream file)
    {
        // SQLite read-only WAL access may itself create SHM/WAL sidecars in a
        // writable directory. Reject WAL-format main DBs using the pinned
        // file's header before SQLite opens the pathname. Offset 18/19 are
        // respectively the DB write/read file format versions (1 rollback,
        // 2 WAL). The full SQLite schema/history checks still follow.
        Span<byte> header=stackalloc byte[100];
        file.Position=0;
        file.ReadExactly(header);
        Require(header[..16].SequenceEqual("SQLite format 3\0"u8)&&header[18]==1&&header[19]==1,
            "terminal database is not settled rollback-journal format");
    }

    private static WindowsRecoveryControllerScope? PinEvidenceDirectory(string path)
    {
        // Reuse the qualified read-only directory-chain physical pin. We
        // neither create a recovery state directory nor open its journal.
        // A FILE_READ_ATTRIBUTES-only leaf handle is not a reliable sharing
        // lock; the scope requests real FILE_LIST_DIRECTORY access on every
        // ancestor in the physical volume namespace and checks DOS aliases.
        return OperatingSystem.IsWindows()?new WindowsRecoveryControllerScope(path):null;
    }

    private static string EvidencePhysicalName(SafeFileHandle handle)
    {
        var name=new StringBuilder(32768);
        var size=TerminalFinalPath(handle,name,(uint)name.Capacity,1);
        if(size==0)throw new Win32Exception(Marshal.GetLastWin32Error());
        Require(size<name.Capacity&&name.ToString().StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase),
            "canonical physical terminal evidence entry required");
        return name.ToString().TrimEnd('\\');
    }

    private static void AssertEvidenceFileIdentity(string path,SafeFileHandle file,WindowsRecoveryControllerScope? directory)
    {
        if(directory is null)return;
        directory.AssertDirectories();
        string physical=PhysicalTerminalDirectory(Path.GetDirectoryName(path)!);
        Require(string.Equals(EvidencePhysicalName(file),physical+"\\"+Path.GetFileName(path),StringComparison.Ordinal),
            "terminal evidence file no longer belongs to exact pinned physical directory");
        directory.AssertDirectories();
    }

    private void AssertSettledEvidenceFiles()
    {
        _=CheckPath(path);
        _=CheckWitnessPath(path,witnessPath!);
        RegularWitnessEntry(path,true);
        RegularWitnessEntry(witnessPath!,true);
        foreach(var suffix in new[]{"-journal","-wal","-shm"})
            Require(!ExistsEntry(path+suffix),"unresolved database sidecar; read-only evidence refuses recovery");
    }
}
