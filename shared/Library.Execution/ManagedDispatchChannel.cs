using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace Library.Execution;

// Managed local process transport. This channel has no listener, addresses,
// credentials or generic dispatch API. The controller starts the exact local
// child and exclusively owns its inherited anonymous pipe ends. The child's
// first hello is authenticated to the *key learned on that private pipe*;
// this is not public-key discovery or authentication suitable for a network.
public sealed record DispatchHello(string TransportSpki, string ReceiptSpki,
    string InstallationCommit, string InstallationTree);

public sealed record DispatchStart(NativeCandidateResultBinding Binding,string CommandSha256,string InvocationSha256);
public sealed record DispatchCancel(string ClaimId,string CommandSha256);
public sealed record DispatchReview(string ClaimId,string CommandSha256,string Reason);
public sealed record DispatchHeartbeat(string ClaimId,string CommandSha256,string Phase,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ReceiptSessionId=null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? Sequence=null);

public sealed class DispatchMessage
{
    private readonly JsonElement payload;
    private readonly Action fault;
    internal DispatchMessage(string kind, long sequence, JsonElement payload, Action fault)
        => (Kind, Sequence, this.payload, this.fault) = (kind, sequence, payload.Clone(), fault);
    public string Kind { get; }
    public long Sequence { get; }

    // Materialize only the specific message type expected by the caller's
    // qualification state machine. Unknown, duplicate, missing or noncanonical
    // fields are refused rather than interpreted as another request.
    public T Read<T>()
    {
        try { return DispatchChannel.ReadExact<T>(payload); }
        catch { fault(); throw; }
    }
}

public sealed class DispatchChannel : IDisposable
{
    public const int Version = 1;
    public const int MaximumFrameBytes = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Strict = new(ExecutionContract.Json)
    {
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 64
    };

    // The signed body binds protocol version, private launch session,
    // sender direction, exact contiguous sequence, kind and complete payload.
    private sealed record Body(int Version, string SessionId, string Direction,
        long Sequence, string Kind, JsonElement Payload);
    private sealed record Wire(Body Body, string Signature);

    private readonly Stream read;
    private readonly Stream write;
    private readonly string sessionId;
    private readonly string ownDirection;
    private readonly string peerDirection;
    private readonly ECDsa ownKey;
    private readonly byte[] ownSpki;
    private readonly SemaphoreSlim sendGate = new(1,1);
    private readonly SemaphoreSlim receiveGate = new(1,1);
    private byte[]? peerSpki;
    private ECDsa? peerKey;
    private long sendSequence;
    private long receiveSequence;
    private int faulted;
    private int disposed;

    // The caller owns the streams and the signing key. A worker must know the
    // controller's exact P-256 SPKI from the private launch arguments. Only a
    // controller may initially omit the worker key and pin the first hello.
    public DispatchChannel(Stream read, Stream write, string sessionId,
        string ownDirection, ECDsa ownKey, byte[]? peerSpki)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(ownKey);
        Require(read.CanRead && write.CanWrite && Id(sessionId) &&
            ownDirection is "controller" or "worker" &&
            (ownDirection == "controller" || peerSpki is not null),
            "exact private launch session, role, pipe ends and controller key required");
        this.read = read; this.write = write; this.sessionId = sessionId;
        this.ownDirection = ownDirection;
        peerDirection = ownDirection == "controller" ? "worker" : "controller";
        this.ownKey = ownKey;
        ownSpki = ownKey.ExportSubjectPublicKeyInfo();
        _ = NativeReceiptRoundtrip.PublicKeyDigest(ownSpki);
        if (peerSpki is not null)
        {
            var copy = peerSpki.ToArray();
            Require(!CryptographicOperations.FixedTimeEquals(copy, ownSpki),"transport peers require distinct keys");
            peerKey = Import(copy);
            this.peerSpki = copy;
        }
    }

    public byte[]? PeerSpki => Volatile.Read(ref peerSpki)?.ToArray();

    private static void Require([DoesNotReturnIf(false)] bool condition, string detail)
    {
        if (!condition) throw new InvalidDataException("Private dispatch frame: " + detail);
    }

    private static bool Id(string? value) =>
        Guid.TryParseExact(value,"N",out var id) && id != Guid.Empty && value == id.ToString("N");

    private static bool Commit(string? value) => value is { Length:40 } &&
        value.All(c=>"0123456789abcdef".Contains(c)) && value.Any(c=>c!='0');

    private static bool KindAllowed(string direction,string? kind) => direction switch
    {
        "controller" => kind is "start" or "challenge" or "cancel" or "finish",
        "worker" => kind is "hello" or "progress" or "result" or "receipt" or "refusal" or "review" or "heartbeat",
        _ => false
    };

    private static ECDsa Import(byte[] spki)
    {
        // The shared verifier rejects noncanonical DER, trailing bytes and
        // any curve other than named P-256; no private material is imported.
        _ = NativeReceiptRoundtrip.PublicKeyDigest(spki);
        var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(spki,out var count);
            Require(count == spki.Length,"trailing public-key bytes");
            return key;
        }
        catch { key.Dispose();throw; }
    }

    private static byte[] HelloKey(string? value)
    {
        Require(value is { Length: >0 and <=172 },"bounded canonical public-key encoding required");
        byte[] decoded;
        try { decoded = Convert.FromBase64String(value); }
        catch(FormatException error){throw new InvalidDataException("Invalid hello public-key encoding.",error);}
        Require(Convert.ToBase64String(decoded)==value,"noncanonical hello public-key encoding");
        _ = NativeReceiptRoundtrip.PublicKeyDigest(decoded);
        return decoded;
    }

    private static byte[] ValidateHello(JsonElement payload)
    {
        var hello = ReadExact<DispatchHello>(payload);
        var transport = HelloKey(hello.TransportSpki);
        var receipt = HelloKey(hello.ReceiptSpki);
        Require(Commit(hello.InstallationCommit) && Commit(hello.InstallationTree) &&
            !CryptographicOperations.FixedTimeEquals(transport,receipt),
            "hello requires distinct transport/receipt public keys and explicit installation commit/tree");
        return transport;
    }

    private static void Unique(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var property in element.EnumerateObject())
            {
                Require(names.Add(property.Name),"duplicate or case-ambiguous payload property");
                Unique(property.Value);
            }
        }
        else if(element.ValueKind==JsonValueKind.Array)
            foreach(var child in element.EnumerateArray())Unique(child);
    }

    internal static T ReadExact<T>(JsonElement payload)
    {
        try
        {
            Unique(payload);
            var value=payload.Deserialize<T>(Strict);
            // Match the exact representation used in the authenticated Wire.Body.
            // JsonElement writes scalar strings through its JSON encoder (for
            // example a DateTimeOffset UTC '+' is represented as \u002B), while
            // the typed DateTimeOffset converter writes '+' directly. Comparing
            // typed JSON to the raw nested frame falsely rejects real claims.
            Require(value is not null &&
                ExecutionContract.Serialize(JsonSerializer.SerializeToElement(value,ExecutionContract.Json))==payload.GetRawText(),
                "payload is missing fields or not the exact canonical expected message schema");
            return value;
        }
        catch(JsonException error){throw new InvalidDataException("Invalid typed private dispatch payload.",error);}
    }

    private void Fault() => Interlocked.Exchange(ref faulted,1);
    private void CheckLive()
    {
        Require(Volatile.Read(ref disposed)==0 && Volatile.Read(ref faulted)==0,
            "channel is closed or faulted; no retry or continuation");
    }

    private static byte[] Signature(string? value)
    {
        Require(value is { Length:88 },"fixed P1363 signature required");
        byte[] bytes;
        try { bytes=Convert.FromBase64String(value); }
        catch(FormatException error){throw new InvalidDataException("Invalid frame signature encoding.",error);}
        Require(bytes.Length==64 && Convert.ToBase64String(bytes)==value,"noncanonical frame signature");
        return bytes;
    }

    public async Task SendAsync<T>(string kind,T payload,CancellationToken ct=default)
    {
        await sendGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CheckLive();
            ct.ThrowIfCancellationRequested();
            Require(KindAllowed(ownDirection,kind),"kind is not permitted in this direction");
            var sequence=checked(sendSequence+1);
            Require(ownDirection!="worker" || (sequence==1)==(kind=="hello"),
                "worker hello must occur exactly once as its first frame");
            Require(ownDirection!="controller" ||
                Volatile.Read(ref receiveSequence)>0 && Volatile.Read(ref peerSpki) is not null,
                "controller must authenticate worker hello before sending");

            var element=JsonSerializer.SerializeToElement(payload,ExecutionContract.Json);
            Require(element.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null),
                "missing frame payload");
            Unique(element);
            if(kind=="hello")
                Require(CryptographicOperations.FixedTimeEquals(ValidateHello(element),ownSpki),
                    "worker hello transport key differs from signing key");
            var body=new Body(Version,sessionId,ownDirection,sequence,kind,element);
            var signed=ownKey.SignData(Utf8.GetBytes(ExecutionContract.Serialize(body)),
                HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            Require(signed.Length==64,"P-256 signature has unexpected length");
            var bytes=Utf8.GetBytes(ExecutionContract.Serialize(new Wire(body,Convert.ToBase64String(signed))));
            Require(bytes.Length is >0 and <=MaximumFrameBytes,"frame exceeds byte cap");
            var prefix=new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(prefix,bytes.Length);
            await write.WriteAsync(prefix,ct).ConfigureAwait(false);
            await write.WriteAsync(bytes,ct).ConfigureAwait(false);
            await write.FlushAsync(ct).ConfigureAwait(false);
            Volatile.Write(ref sendSequence,sequence);
        }
        catch { Fault(); throw; }
        finally { sendGate.Release(); }
    }

    // Separate read/write gates permit a cancel control to be sent while
    // receiving telemetry. Cancellation/EOF after beginning a frame faults the
    // channel so an uncertain partial frame cannot be retried on this stream.
    public async Task<DispatchMessage> ReceiveAsync(CancellationToken ct=default)
    {
        await receiveGate.WaitAsync(ct).ConfigureAwait(false);
        ECDsa? firstPeer=null;
        try
        {
            CheckLive();
            ct.ThrowIfCancellationRequested();
            Require(ownDirection!="worker" || Volatile.Read(ref sendSequence)>0,
                "worker must send its hello before accepting controller frames");
            var prefix=new byte[4];
            await read.ReadExactlyAsync(prefix,ct).ConfigureAwait(false);
            var length=BinaryPrimitives.ReadInt32BigEndian(prefix);
            Require(length is >0 and <=MaximumFrameBytes,"invalid bounded frame length");
            var bytes=new byte[length];
            await read.ReadExactlyAsync(bytes,ct).ConfigureAwait(false);
            var frame=JsonSerializer.Deserialize<Wire>(bytes,Strict);
            Require(frame is not null && frame.Body is not null &&
                bytes.AsSpan().SequenceEqual(Utf8.GetBytes(ExecutionContract.Serialize(frame))),
                "noncanonical frame envelope");
            var body=frame.Body;
            var sequence=checked(receiveSequence+1);
            Require(body.Version==Version && body.SessionId==sessionId &&
                body.Direction==peerDirection && body.Sequence==sequence &&
                KindAllowed(peerDirection,body.Kind) &&
                body.Payload.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null),
                "version, session, direction, sequence, kind, or payload differs");
            Require(peerDirection!="worker" || (sequence==1)==(body.Kind=="hello"),
                "worker hello must occur exactly once as its first frame");
            Unique(body.Payload);

            byte[]? learned=null;
            var verificationKey=peerKey;
            if(body.Kind=="hello")
            {
                learned=ValidateHello(body.Payload);
                Require(!CryptographicOperations.FixedTimeEquals(learned,ownSpki),
                    "worker and controller transport keys must differ");
                if(peerSpki is not null)
                    Require(CryptographicOperations.FixedTimeEquals(learned,peerSpki),
                        "hello transport key differs from pinned peer");
                else
                {
                    Require(ownDirection=="controller" && sequence==1,
                        "only controller may learn first worker transport key");
                    firstPeer=Import(learned);
                    verificationKey=firstPeer;
                }
            }
            Require(verificationKey is not null &&
                verificationKey.VerifyData(Utf8.GetBytes(ExecutionContract.Serialize(body)),
                    Signature(frame.Signature),HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation),
                "frame signature does not authenticate the exact payload");
            // Pin only after all frame checks including signature succeeded.
            if(firstPeer is not null)
            {
                peerKey=firstPeer;firstPeer=null;
                Volatile.Write(ref peerSpki,learned!.ToArray());
            }
            Volatile.Write(ref receiveSequence,sequence);
            return new DispatchMessage(body.Kind,sequence,body.Payload,Fault);
        }
        catch(JsonException error){Fault();throw new InvalidDataException("Malformed private dispatch frame.",error);}
        catch { Fault(); throw; }
        finally { firstPeer?.Dispose();receiveGate.Release(); }
    }

    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)==0)
        {
            Fault();
            peerKey?.Dispose();
        }
        // The caller owns pipe ends and ownKey; the small managed gates are
        // intentionally not disposed while a concurrent I/O may be unwinding.
    }
}
