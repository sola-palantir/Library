namespace Library.Execution;

// Latest authenticated receipt reproof observation, not verification success,
// encoding progress, a lease renewal or permission to release a candidate.
public sealed record NativeReceiptVerificationState(string SessionId,long Sequence,string Phase,
    DateTimeOffset ObservedUtc,DateTimeOffset ExpiresUtc);

public static class NativeReceiptVerificationContract
{
    public const string LongLifetimePolicy="bounded-full-title-reproof-v1";
    public const int MaximumReports=2048; // twelve hours at 30s plus phase transitions
    public const string FirstPhase="receipt-hash-before";
    public const string LastPhase="receipt-hash-after";
    static readonly string[] Phases=[FirstPhase,"preflight-inventory","preflight-frames","preflight-packets",
        "verify-inventory","verify-frames","verify-packets","verify-decode","verify-hashes",LastPhase];
    static void Require(bool pass,string detail)
    {if(!pass)throw new InvalidDataException("Native receipt verification: "+detail);}
    public static TimeSpan MaximumDuration(string? policy) => policy switch
    {
        null=>TimeSpan.FromMinutes(5),
        LongLifetimePolicy=>TimeSpan.FromHours(12),
        _=>throw new InvalidDataException("Native receipt verification: unknown lifetime policy.")
    };

    // Only exact actual strict native exporter phases. The currently
    // unqualified normalized-DTS final receipt cannot use this path.
    public static void Validate(DispatchHeartbeat current,DispatchHeartbeat? previous,NativeReceiptChallenge challenge)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(challenge);
        string command=ReviewedPpsCandidateContract.Digest(challenge.Binding.Command);
        bool Bound(DispatchHeartbeat x)=>x.ClaimId==challenge.Binding.ClaimId&&x.CommandSha256==command&&
            x.ReceiptSessionId==challenge.SessionId&&x.Sequence is >0 and <=MaximumReports&&
            Array.IndexOf(Phases,x.Phase)>=0;
        Require(Bound(current),"heartbeat differs from exact challenge, command, claim, phase or report bound");
        int rank=Array.IndexOf(Phases,current.Phase);
        if(previous is null)
            Require(current.Sequence==1&&rank==0,"receipt reproof must start at the actual first hash phase");
        else
        {
            int prior=Array.IndexOf(Phases,previous.Phase);
            Require(Bound(previous)&&current.Sequence==previous.Sequence+1&&rank>=prior&&rank<=prior+1,
                "receipt reproof phase or sequence regressed, skipped, or replayed");
        }
    }

    public static void ValidateState(NativeReceiptVerificationState state,NativeReceiptChallenge challenge)
    {
        int rank=Array.IndexOf(Phases,state.Phase);
        Require(state.SessionId==challenge.SessionId&&rank>=0&&state.Sequence>=rank+1&&state.Sequence<=MaximumReports&&
            state.ObservedUtc.Offset==TimeSpan.Zero&&state.ObservedUtc>=challenge.IssuedUtc&&
            state.ObservedUtc<challenge.ExpiresUtc&&state.ExpiresUtc==challenge.ExpiresUtc,
            "durable receipt phase, sequence, session or hard expiry differs");
    }
}
