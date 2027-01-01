using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Api;

// Isolated, process-local receipt ingress. This is not registered in the
// application, not an authentication endpoint, and cannot create success or
// release reservations. The test controller explicitly supplies the paired
// worker public key; actual installed-worker pairing/authority is future work.
public sealed class NativeReceiptLocalSession : IDisposable
{
    private readonly NativeCandidateQueueStore store;
    private readonly byte[] workerKey;
    private readonly NativeReceiptChallenge expected;
    private readonly object gate = new();
    private bool consumed;
    private static readonly JsonSerializerOptions Strict = new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 64
    };
    private NativeReceiptLocalSession(NativeCandidateQueueStore store, byte[] workerKey,
        NativeReceiptChallenge expected) => (this.store,this.workerKey,this.expected)=(store,workerKey,expected);

    // Return a deep copy: a caller must not mutate the persisted expected
    // challenge's nested command/track/capability arrays.
    public NativeReceiptChallenge Challenge =>
        JsonSerializer.Deserialize<NativeReceiptChallenge>(ExecutionContract.Serialize(expected),Strict)
            ?? throw new InvalidDataException("Missing local receipt challenge.");

    public static NativeReceiptLocalSession Create(NativeCandidateQueueStore store,NativeCandidateResultBinding binding,
        string invocationSha256,byte[] publicKeySpki,DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(publicKeySpki);
        binding=JsonSerializer.Deserialize<NativeCandidateResultBinding>(ExecutionContract.Serialize(binding),Strict)
            ?? throw new InvalidDataException("Missing native receipt binding.");
        var key=publicKeySpki.ToArray();
        // Resolve current persisted claim, active-slot owner and revocation
        // flags together in one read-only transaction before issuing work.
        store.ValidateReceiptChallengeClaim(binding,now);
        var expires=now.AddMinutes(5);
        if(expires>binding.ExpiresUtc)expires=binding.ExpiresUtc;
        var challenge=new NativeReceiptChallenge(NativeReceiptRoundtrip.Version,Guid.NewGuid().ToString("N"),
            Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)),invocationSha256,
            NativeReceiptRoundtrip.PublicKeyDigest(key),binding,now,expires);
        NativeReceiptRoundtrip.ValidateChallenge(challenge,now);
        return new(store,key,challenge);
    }

    // This is the serialized ingress seam for the generated fixture roundtrip,
    // not a listener. The signature is checked against an independently paired
    // public key, then the nonce is consumed before the durable mutation. A
    // signed receipt with stale/revoked/cancelled state cannot be retried with
    // this session. Failed authentication never creates a result.
    public NativeCandidateQueueSnapshot AcceptJson(string json,long expectedRevision,DateTimeOffset now)
    {
        if(string.IsNullOrEmpty(json)||Encoding.UTF8.GetByteCount(json)>512*1024)
            throw new InvalidDataException("Oversized or missing local signed receipt.");
        var receipt=JsonSerializer.Deserialize<NativeSignedReceipt>(json,Strict)
            ?? throw new InvalidDataException("Missing local signed receipt.");
        lock(gate)
        {
            if(consumed)throw new InvalidDataException("Local receipt challenge is already closed or consumed.");
            NativeReceiptRoundtrip.Verify(receipt,expected,workerKey,now);
            consumed=true; // permanent for this ephemeral session, even if the transaction is refused
            return store.QuarantineResult(expected.Binding.Command.JobId,expectedRevision,
                expected.Binding.Capability.WorkerId,receipt.Payload.Proposal,now);
        }
    }

    public void Dispose()
    {
        lock(gate)consumed=true;
    }
}
