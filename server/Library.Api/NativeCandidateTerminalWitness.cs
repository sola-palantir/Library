using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;

namespace Library.Api;

// Isolated terminal qualification mode only. The witness is a second,
// separately administered state file, NOT a backup or recovery mechanism.
// A trusted administrator must protect its directory and the SQLite state
// directory against replacement, aliasing, and joint rollback. A crash between
// the database commit and witness replacement is deliberately unavailable.
public sealed partial class NativeCandidateQueueStore
{
    private const string WitnessAlgorithm = "native-candidate-terminal-witness-v1";
    private const string DisabledWitnessDigest = "0000000000000000000000000000000000000000000000000000000000000000";
    private readonly string? witnessPath;
    // The live application uses one durable store for background progress,
    // terminal receipt acceptance and browser polling. Serialize those calls
    // before consulting even the path/.next guards; otherwise an ordinary
    // in-process reader can mistake its writer's atomic transition for a torn
    // update or fail on the writer's exclusive OS handle. Another store/process
    // still cannot bypass the exclusive file lock or adopt a torn witness.
    private readonly SemaphoreSlim terminalOperation = new(1,1);

    private sealed class TerminalOperationGuard(FileStream file,SemaphoreSlim gate):IDisposable
    {
        public void Dispose()
        {
            try{file.Dispose();}
            finally{gate.Release();}
        }
    }
    internal bool TerminalEnabled => witnessPath is not null;
    private sealed record TerminalWitness(string Algorithm,string InstanceId,long Generation,string StateSha256);
    private sealed record TerminalDbMarker(long Generation,string StateSha256);

    internal static NativeCandidateQueueStore CreateTerminalQualification(string path,string witnessPath)
    {
        path=CheckPath(path);
        witnessPath=CheckWitnessPath(path,witnessPath);
        Require(!ExistsEntry(path) && !ExistsEntry(witnessPath) &&
            !ExistsEntry(witnessPath+".lock") && !ExistsEntry(witnessPath+".next"),
            "terminal qualification requires new database and witness paths");
        var store=new NativeCandidateQueueStore(path,Guid.NewGuid().ToString("N"),witnessPath);
        // The lock has a separate stable name because the witness itself is
        // replaced atomically. Never create missing lock/witness on reopen.
        using (var lockFile=new FileStream(witnessPath+".lock",FileMode.CreateNew,FileAccess.Write,FileShare.None,
            4096,FileOptions.WriteThrough))
        {
            lockFile.Write(Encoding.ASCII.GetBytes(store.InstanceId));
            lockFile.Flush(true);
        }
        using(var guard=store.LockTerminalWitness(allowUninitialized:true))
        {
            using(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { }
            using var db=store.Connect(check:false);
            using var tx=db.BeginTransaction(deferred:false);
            Execute(db,tx,SchemaSql);
            Execute(db,tx,"INSERT INTO queue_identity(singleton,instance_id) VALUES(1,$id)",("$id",store.InstanceId));
            var initial=new TerminalWitness(WitnessAlgorithm,store.InstanceId,0,TerminalContentDigest(db,tx));
            Execute(db,tx,"INSERT INTO terminal_state(singleton,enabled,generation,state_sha256) VALUES(1,1,0,$sha)",
                ("$sha",initial.StateSha256));
            tx.Commit();
            store.WriteTerminalWitness(initial,replace:false);
        }
        return OpenTerminalQualification(path,store.InstanceId,witnessPath);
    }

    internal static NativeCandidateQueueStore OpenTerminalQualification(string path,string expectedInstanceId,string witnessPath)
    {
        Require(ValidInstanceId(expectedInstanceId),"canonical expected terminal queue instance required");
        path=CheckPath(path);
        witnessPath=CheckWitnessPath(path,witnessPath);
        var store=new NativeCandidateQueueStore(path,expectedInstanceId,witnessPath);
        using var guard=store.LockTerminalWitness();
        using var db=store.Connect(check:true);
        using var tx=db.BeginTransaction(deferred:true);
        store.CheckHistory(db,tx);
        tx.Commit();
        return store;
    }

    private static bool ExistsEntry(string path)
    {
        try{_ = File.GetAttributes(path);return true;}
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
    }

    private static void RegularWitnessEntry(string path,bool required)
    {
        try
        {
            var attributes=File.GetAttributes(path);
            Require((attributes & (FileAttributes.Directory|FileAttributes.ReparsePoint))==0,"witness entry is not an ordinary file");
        }
        catch(FileNotFoundException) when(!required) { }
    }

    private static string CheckWitnessPath(string dbPath,string witness)
    {
        if(string.IsNullOrWhiteSpace(witness)||!Path.IsPathFullyQualified(witness)||
            Path.GetFullPath(witness)!=witness||!witness.EndsWith(".json",StringComparison.OrdinalIgnoreCase)||
            !Directory.Exists(Path.GetDirectoryName(witness)))
            throw new ArgumentException("Explicit canonical .json witness in a separate existing admin directory required.");
        if(OperatingSystem.IsWindows())
            Require(witness.Length>=4 && char.IsAsciiLetter(witness[0]) && witness[1]==':' && witness[2]=='\\' &&
                !witness[3..].Contains(':') && !witness.Contains('/'),"canonical local drive witness path required");
        var dbRoot=Path.GetDirectoryName(dbPath)!;
        var witnessRoot=Path.GetDirectoryName(witness)!;
        foreach(var root in new[]{dbRoot,witnessRoot})
        {
            for(var directory=new DirectoryInfo(root);directory is not null;directory=directory.Parent)
                Require((directory.Attributes&FileAttributes.ReparsePoint)==0,"state or witness directory reparse point refused");
        }
        var a=PhysicalTerminalDirectory(dbRoot);
        var b=PhysicalTerminalDirectory(witnessRoot);
        var comparison=OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
        static string WithSeparator(string p)=>Path.TrimEndingDirectorySeparator(p)+Path.DirectorySeparatorChar;
        Require(!a.Equals(b,comparison) &&
            !WithSeparator(a).StartsWith(WithSeparator(b),comparison) &&
            !WithSeparator(b).StartsWith(WithSeparator(a),comparison),
            "state and witness require physically separate non-overlapping directories");
        RegularWitnessEntry(witness,false);
        RegularWitnessEntry(witness+".lock",false);
        Require(!ExistsEntry(witness+".next"),"incomplete witness update; terminal qualification requires review");
        return witness;
    }

    // On Windows, normalized Volume GUID paths catch short names and drive
    // aliases, beyond the lexical and reparse checks. On Linux, the native
    // qualification harness has ordinary caller-provisioned non-symlink paths;
    // a trusted administrator must also prohibit bind mounts/joint rollback.
    private static string PhysicalTerminalDirectory(string root)
    {
        if(!OperatingSystem.IsWindows()) return Path.GetFullPath(root);
        using var handle=TerminalCreateFile(root,0,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
        if(handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var name=new StringBuilder(32768);
        uint size=TerminalFinalPath(handle,name,(uint)name.Capacity,1);
        if(size==0) throw new Win32Exception(Marshal.GetLastWin32Error());
        Require(size<name.Capacity && name.ToString().StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase),
            "canonical physical terminal directory required");
        return name.ToString().TrimEnd('\\');
    }
    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle TerminalCreateFile(string name,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",EntryPoint="GetFinalPathNameByHandleW",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern uint TerminalFinalPath(SafeFileHandle handle,StringBuilder path,uint size,uint flags);

    // Stable sidecar serializes all terminal operations across independent
    // connections/processes, including the interval AFTER database COMMIT.
    // FileMode.Open cannot recreate a removed lock. The exact instance bytes
    // ensure that a different lock file cannot be adopted inadvertently.
    private IDisposable? LockTerminalWitness(bool allowUninitialized=false,bool readOnly=false)
    {
        if(witnessPath is null)return null;
        if(!terminalOperation.Wait(TimeSpan.FromSeconds(10)))
            throw new IOException("Terminal store operation wait exceeded its bounded deadline.");
        FileStream? guard=null;
        try
        {
            _=CheckWitnessPath(path,witnessPath);
            RegularWitnessEntry(witnessPath+".lock",true);
            if(!allowUninitialized)RegularWitnessEntry(witnessPath,true);
            guard=new FileStream(witnessPath+".lock",FileMode.Open,readOnly?FileAccess.Read:FileAccess.ReadWrite,FileShare.None);
            Require(guard.Length==32,"invalid terminal witness lock identity");
            var bytes=new byte[32];guard.ReadExactly(bytes);
            Require(Encoding.ASCII.GetString(bytes)==InstanceId,"terminal witness lock instance changed");
            _=CheckWitnessPath(path,witnessPath);
            return new TerminalOperationGuard(guard,terminalOperation);
        }
        catch
        {
            try{guard?.Dispose();}
            finally{terminalOperation.Release();}
            throw;
        }
    }

    private TerminalWitness ReadTerminalWitness()
    {
        Require(witnessPath is not null,"terminal mode witness is absent");
        RegularWitnessEntry(witnessPath!,true);
        using var file=new FileStream(witnessPath!,FileMode.Open,FileAccess.Read,FileShare.Read);
        Require(file.Length is >0 and <=4096,"bounded terminal witness required");
        var bytes=new byte[checked((int)file.Length)];file.ReadExactly(bytes);
        Require(file.ReadByte()==-1,"terminal witness length changed");
        var witness=JsonSerializer.Deserialize<TerminalWitness>(bytes,StrictJson) ??
            throw new InvalidDataException("Terminal witness missing.");
        Require(bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(witness))) &&
            witness.Algorithm==WitnessAlgorithm && witness.InstanceId==InstanceId && witness.Generation>=0,
            "terminal witness is noncanonical, foreign or malformed");
        ExecutionContract.Hash(witness.StateSha256);
        return witness;
    }

    private void WriteTerminalWitness(TerminalWitness witness,bool replace)
    {
        Require(witnessPath is not null,"terminal mode witness is absent");
        string path=witnessPath!;
        _=CheckWitnessPath(this.path,path);
        if(replace)RegularWitnessEntry(path,true);
        else Require(!ExistsEntry(path),"initial terminal witness already exists");
        Require(!ExistsEntry(path+".next"),"unresolved terminal witness update");
        var bytes=Encoding.UTF8.GetBytes(ExecutionContract.Serialize(witness));
        // A torn write/failed rename leaves .next; never delete or repair it.
        using(var file=new FileStream(path+".next",FileMode.CreateNew,FileAccess.Write,FileShare.None,
            4096,FileOptions.WriteThrough))
        {
            file.Write(bytes);file.Flush(true);
        }
        File.Move(path+".next",path,overwrite:replace);
    }

    private static TerminalDbMarker ReadTerminalMarker(SqliteConnection db,SqliteTransaction tx,bool enabled)
    {
        using var cmd=Command(db,tx,"SELECT singleton,enabled,generation,state_sha256 FROM terminal_state");
        using var rows=cmd.ExecuteReader();
        Require(rows.Read() && rows.GetInt64(0)==1 && rows.GetInt64(1)==(enabled?1:0),
            "terminal qualification mode differs from explicitly opened state");
        var result=new TerminalDbMarker(rows.GetInt64(2),rows.GetString(3));
        Require(result.Generation>=0&&!rows.Read(),"invalid terminal generation marker");
        ExecutionContract.Hash(result.StateSha256);
        return result;
    }

    private void CheckTerminalWitness(SqliteConnection db,SqliteTransaction tx)
    {
        var marker=ReadTerminalMarker(db,tx,TerminalEnabled);
        if(!TerminalEnabled)
        {
            Require(marker.Generation==0 && marker.StateSha256==DisabledWitnessDigest,"disabled state has unexpected terminal generation");
            return;
        }
        var witness=ReadTerminalWitness();
        Require(marker.Generation==witness.Generation && marker.StateSha256==witness.StateSha256 &&
            marker.StateSha256==TerminalContentDigest(db,tx),
            "terminal state/witness content or generation mismatch; no automatic recovery");
    }

    private void CommitMutation(SqliteConnection db,SqliteTransaction tx)
    {
        if(!TerminalEnabled){tx.Commit();return;}
        var before=ReadTerminalMarker(db,tx,true);
        var witness=ReadTerminalWitness();
        Require(before.Generation==witness.Generation && before.StateSha256==witness.StateSha256 &&
            before.Generation<long.MaxValue,"terminal generation changed or exhausted");
        var next=new TerminalWitness(WitnessAlgorithm,InstanceId,checked(before.Generation+1),TerminalContentDigest(db,tx));
        Require(Execute(db,tx,"UPDATE terminal_state SET generation=$next,state_sha256=$sha WHERE singleton=1 AND enabled=1 AND generation=$old AND state_sha256=$before",
            ("$next",next.Generation),("$sha",next.StateSha256),("$old",before.Generation),("$before",before.StateSha256))==1,
            "terminal generation CAS failed");
        tx.Commit();
        // Intentionally after COMMIT: loss of either side causes refusal,
        // not re-adoption, blind retries, or rollback of accepted history.
        WriteTerminalWitness(next,replace:true);
    }

    // Canonical row order, table/field boundaries, type-tagged values and
    // length-prefixing avoid ambiguous concatenation. Bounded entire queue
    // history includes consumed rows, revocations, active slot and all proof
    // receipts; terminal_state is excluded to avoid circular self-hashing.
    private static string TerminalContentDigest(SqliteConnection db,SqliteTransaction tx)
    {
        var tables=new (string Name,string Order,int Maximum)[]
        {
            ("queue_identity","singleton",1),("grants","id",MaximumAdmissions),("jobs","id",MaximumAdmissions),
            ("source_reservations","key",MaximumAdmissions*3),("active_slot","slot",1),
            ("quarantined_results","job_id",MaximumAdmissions),("terminal_pairings","id",MaximumAdmissions),
            ("terminal_authorizations","job_id",MaximumAdmissions),("terminal_challenges","session_id",MaximumAdmissions),
            ("terminal_receipts","job_id",MaximumAdmissions)
        };
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Append(string tag,string value)
        {
            var bytes=Encoding.UTF8.GetBytes(value);
            Require(bytes.Length<=2*1024*1024,"terminal content field exceeds bounded evidence");
            hash.AppendData(Encoding.ASCII.GetBytes(tag+bytes.Length.ToString(CultureInfo.InvariantCulture)+":"));
            hash.AppendData(bytes);
        }
        Append("domain:",WitnessAlgorithm);
        foreach(var (name,order,maximum) in tables)
        {
            Append("table:",name);
            using var query=Command(db,tx,$"SELECT * FROM {name} ORDER BY {order}");
            using var rows=query.ExecuteReader();
            Append("fields:",rows.FieldCount.ToString(CultureInfo.InvariantCulture));
            for(int i=0;i<rows.FieldCount;i++)Append("field:",rows.GetName(i));
            int count=0;
            while(rows.Read())
            {
                Require(++count<=maximum,"terminal history row bound exceeded");
                Append("row:",count.ToString(CultureInfo.InvariantCulture));
                for(int i=0;i<rows.FieldCount;i++)
                {
                    object value=rows.GetValue(i);
                    switch(value)
                    {
                        case string text:Append("s:",text);break;
                        case long number:Append("i:",number.ToString(CultureInfo.InvariantCulture));break;
                        default:throw new InvalidDataException("Unexpected terminal database field type.");
                    }
                }
            }
            Append("rows:",count.ToString(CultureInfo.InvariantCulture));
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
