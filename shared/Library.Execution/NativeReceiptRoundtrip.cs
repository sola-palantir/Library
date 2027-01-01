using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Execution;

// Inactive, single local receipt round-trip contract. Controller must supply
// its own trusted challenge and pinned public key, not accept them from the
// receipt. A signature binds claims to that key; it does not establish native
// execution or permit successful state, archive, execution, or slot release.
public sealed record NativeReceiptChallenge(int Version, string SessionId, string Nonce,
    string InvocationSha256, string PublicKeySha256, NativeCandidateResultBinding Binding,
    DateTimeOffset IssuedUtc, DateTimeOffset ExpiresUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InstallationTree = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReceiptLifetimePolicy = null);
public sealed record NativeReceiptPayload(int Version, NativeReceiptChallenge Challenge,
    NativeCandidateResultProposal Proposal, string NativeResultJson, string FreshEvidenceJson);
public sealed record NativeSignedReceipt(NativeReceiptPayload Payload, string Signature);

public static class NativeReceiptRoundtrip
{
    public const int Version = 1;
    public const int MaximumPayloadBytes = 512 * 1024;
    public const string FreshEvidenceAlgorithm = "reviewed-pps-completed-readonly-reverification-v1";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static string Digest<T>(T value) => RawDigest(ExecutionContract.Serialize(value));

    private static string RawDigest(string value) => Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(value)));

    private static void Require([DoesNotReturnIf(false)] bool condition, string detail)
    {
        if (!condition) throw new InvalidDataException("Native receipt roundtrip: " + detail);
    }

    private static bool Id(string? value) => value is not null &&
        Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty && value == id.ToString("N");
    private static bool Hash(string? value) => value is { Length: 64 } &&
        value.All(c => "0123456789abcdef".Contains(c)) && value.Any(c => c != '0');

    private static bool SameHash(string? value, string? expected) =>
        Hash(value) && Hash(expected) &&
        CryptographicOperations.FixedTimeEquals(Convert.FromHexString(value!), Convert.FromHexString(expected!));

    private static ECDsa ImportKey(byte[] spki)
    {
        Require(spki is { Length: > 0 and <= 128 }, "bounded canonical P-256 public key required");
        spki = spki.ToArray();
        var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(spki, out var read);
            Require(read == spki.Length && key.KeySize == 256 &&
                key.ExportParameters(false).Curve.Oid.Value == "1.2.840.10045.3.1.7" &&
                CryptographicOperations.FixedTimeEquals(key.ExportSubjectPublicKeyInfo(), spki),
                "only exact canonical P-256 SubjectPublicKeyInfo is allowed");
            return key;
        }
        catch (CryptographicException error)
        {
            key.Dispose();
            throw new InvalidDataException("Native receipt roundtrip: invalid public key.", error);
        }
        catch { key.Dispose(); throw; }
    }

    public static string PublicKeyDigest(byte[] spki)
    {
        using var key = ImportKey(spki);
        return Convert.ToHexStringLower(SHA256.HashData(key.ExportSubjectPublicKeyInfo()));
    }

    public static void ValidateChallenge(NativeReceiptChallenge challenge, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        var b = challenge.Binding;
        Require(challenge.Version == Version && Id(challenge.SessionId) && Hash(challenge.Nonce) &&
            Hash(challenge.InvocationSha256) && Hash(challenge.PublicKeySha256) && b is not null &&
            (challenge.InstallationTree is null || challenge.InstallationTree is {Length:40} tree &&
                tree.All(c => "0123456789abcdef".Contains(c)) && tree.Any(c => c != '0')) &&
            (challenge.ReceiptLifetimePolicy!=NativeReceiptVerificationContract.LongLifetimePolicy || challenge.InstallationTree is not null) &&
            Id(b.QueueInstanceId) && Id(b.ClaimId) && b.ClaimRevision > 0 &&
            challenge.IssuedUtc.Offset == TimeSpan.Zero && challenge.ExpiresUtc.Offset == TimeSpan.Zero &&
            now.Offset == TimeSpan.Zero && b.ClaimedUtc.Offset == TimeSpan.Zero && b.ExpiresUtc.Offset == TimeSpan.Zero &&
            b.ClaimedUtc <= challenge.IssuedUtc && challenge.IssuedUtc <= now && now < challenge.ExpiresUtc &&
            challenge.ExpiresUtc - challenge.IssuedUtc <= NativeReceiptVerificationContract.MaximumDuration(challenge.ReceiptLifetimePolicy) &&
            challenge.ExpiresUtc <= b.ExpiresUtc && b.Approval is not null && b.ExpiresUtc == b.Approval.ExpiresUtc,
            "invalid challenge, claim binding, or expired UTC validity window");
        NativeCandidateSupervision.ValidateApproval(b!.Command, b.Capability, b.Grant, b.Approval, b.ClaimedUtc);
        NativeCandidateSupervision.ValidateApproval(b.Command, b.Capability, b.Grant, b.Approval, now);
    }

    public static void ValidatePayload(NativeReceiptPayload payload, NativeReceiptChallenge expectedChallenge,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ValidateChallenge(expectedChallenge, now);
        ValidateChallenge(payload.Challenge, now);
        Require(payload.Version == Version && SameHash(Digest(payload.Challenge), Digest(expectedChallenge)) &&
            payload.NativeResultJson is { Length: > 0 and <= 131072 } &&
            payload.FreshEvidenceJson is { Length: > 0 and <= 131072 },
            "receipt does not match the independently supplied challenge or bounded evidence");
        try
        {
            NativeCandidateResultContract.Validate(payload.Proposal, expectedChallenge.Binding, now);
            Require(Utf8.GetByteCount(payload.NativeResultJson) <= 131072 &&
                Utf8.GetByteCount(payload.FreshEvidenceJson) <= 131072 &&
                Utf8.GetByteCount(ExecutionContract.Serialize(payload)) <= MaximumPayloadBytes,
                "receipt exceeds bounded UTF-8 payload size");
            var p = payload.Proposal;
            Require(SameHash(RawDigest(payload.NativeResultJson), p.NativeResultSha256) &&
                SameHash(RawDigest(payload.FreshEvidenceJson), p.FullDecodeEvidenceSha256),
                "raw native result or fresh evidence digest differs");
            using var result = ParseObject(payload.NativeResultJson);
            MatchNativeResult(result.RootElement, p, expectedChallenge.Binding);
            using var fresh = ParseObject(payload.FreshEvidenceJson);
            MatchFreshEvidence(fresh.RootElement, p, expectedChallenge);
        }
        catch (Exception error) when (error is JsonException or EncoderFallbackException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException("Native receipt roundtrip: malformed bounded JSON evidence.", error);
        }
    }

    public static void Verify(NativeSignedReceipt signed, NativeReceiptChallenge expectedChallenge,
        byte[] spki, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(signed);
        ValidatePayload(signed.Payload, expectedChallenge, now);
        using var key = ImportKey(spki);
        Require(SameHash(Convert.ToHexStringLower(SHA256.HashData(key.ExportSubjectPublicKeyInfo())), expectedChallenge.PublicKeySha256),
            "public key differs from controller challenge");
        Require(signed.Signature is { Length: 88 }, "canonical fixed-length P1363 signature required");
        byte[] signature;
        try { signature = Convert.FromBase64String(signed.Signature); }
        catch (FormatException error) { throw new InvalidDataException("Native receipt roundtrip: invalid signature encoding.", error); }
        // Validate the exact signed snapshot too: nested binding lists are
        // mutable arrays despite the enclosing immutable record.
        var canonicalPayload = ExecutionContract.Serialize(signed.Payload);
        Require(Utf8.GetByteCount(canonicalPayload) <= MaximumPayloadBytes, "oversized signed payload");
        var snapshot = JsonSerializer.Deserialize<NativeReceiptPayload>(canonicalPayload, ExecutionContract.Json);
        Require(snapshot is not null, "missing signed payload");
        ValidatePayload(snapshot, expectedChallenge, now);
        Require(signature.Length == 64 && Convert.ToBase64String(signature) == signed.Signature &&
            key.VerifyData(Utf8.GetBytes(canonicalPayload), signature,
                HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation),
            "signature does not authenticate this exact bounded payload");
    }

    private static JsonDocument ParseObject(string text)
    {
        var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 64 });
        try
        {
            Require(document.RootElement.ValueKind == JsonValueKind.Object, "JSON evidence must be an object");
            UniqueProperties(document.RootElement);
            Require(ExecutionContract.Serialize(document.RootElement) == text, "evidence must be exact compact native JSON");
            return document;
        }
        catch { document.Dispose(); throw; }
    }

    private static void UniqueProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                Require(names.Add(property.Name), "duplicate JSON property");
                UniqueProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) UniqueProperties(item);
    }

    private static JsonElement Object(JsonElement element, string name)
    {
        var field = element.GetProperty(name);
        Require(field.ValueKind == JsonValueKind.Object, name + " must be an object");
        return field;
    }

    private static string? Text(JsonElement element, string name) => element.GetProperty(name).GetString();
    private static bool Bool(JsonElement element, string name) => element.GetProperty(name).GetBoolean();
    private static bool Exact<T>(JsonElement element, string name, T expected) =>
        element.GetProperty(name).GetRawText() == ExecutionContract.Serialize(expected);
    private static bool RawHash(JsonElement element, string name, string expected) =>
        SameHash(RawDigest(element.GetProperty(name).GetRawText()), expected);
    private static void MatchKeys(JsonElement element, params string[] keys) =>
        Require(element.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(keys),
            "unexpected or missing JSON evidence fields");

    private static void MatchNativeResult(JsonElement result, NativeCandidateResultProposal p,
        NativeCandidateResultBinding binding)
    {
        MatchKeys(result, "commandSha256", "profile", "source", "targetRootId", "relativePath", "output",
            "sha256", "sourceProof", "outputProof", "peakCommittedBytes", "archiveEligible");
        Require(Text(result,"commandSha256") == p.CommandSha256 && Text(result,"profile") == p.Profile &&
            Exact(result,"source",p.Source) && Text(result,"targetRootId") == p.Candidate.RootId &&
            Text(result,"relativePath") == p.Candidate.RelativePath && Exact(result,"output",p.Candidate.Observation) &&
            Text(result,"sha256") == p.Candidate.Sha256 && !Bool(result,"archiveEligible") &&
            result.GetProperty("peakCommittedBytes").TryGetInt64(out var peak) && peak is > 0 and <= (8L << 30) &&
            RawHash(result,"sourceProof",p.SourceProofSha256) && RawHash(result,"outputProof",p.OutputProofSha256),
            "native result does not match proposal");
        var s = Object(result,"sourceProof");
        var sc = Object(s,"core");
        Require(Text(s,"algorithm") == ReviewedPpsCandidateContract.SourceAlgorithm &&
            Text(s,"reviewSha256") == Digest(binding.Command.SourceReview) &&
            !Bool(s,"archiveEligible") && !Bool(s,"executable") &&
            Text(sc,"algorithm") == ReviewedPpsCandidateContract.SourceAlgorithm &&
            Text(sc,"reviewSha256") == Digest(binding.Command.SourceReview.Review) &&
            Exact(sc,"source",p.Source) && Text(sc,"ffmpegSha256") == p.FfmpegSha256 &&
            Text(sc,"ffprobeSha256") == p.FfprobeSha256,
            "nested source proof differs from approved source review, identity or tools");
        var o = Object(result,"outputProof");
        var oc = Object(o,"core");
        // Original native output proof binds the exclusive .partial handle
        // before publication; final proposal must bind the same observation/hash
        // at deterministic published staging path. Do not rewrite historical proof.
        var partial = p.Candidate with { RelativePath = p.Candidate.RelativePath + ".partial" };
        var outputReviewSha = Digest(new { SourceReview = binding.Command.SourceReview.Review,
            SourceProofSha256 = p.SourceProofSha256, Candidate = partial });
        Require(Text(o,"algorithm") == p.OutputProofAlgorithm && Text(oc,"algorithm") == p.OutputProofAlgorithm &&
            Text(o,"reviewSha256") == outputReviewSha && Text(oc,"reviewSha256") == outputReviewSha &&
            Text(o,"sourceProofSha256") == p.SourceProofSha256 && Text(oc,"sourceProofSha256") == p.SourceProofSha256 &&
            !Bool(o,"archiveEligible") && !Bool(o,"executable") && !Bool(oc,"archiveEligible") && !Bool(oc,"executable") &&
            Exact(oc,"source",p.Source) && Exact(oc,"candidate",partial) &&
            Text(oc,"ffmpegSha256") == p.FfmpegSha256 && Text(oc,"ffprobeSha256") == p.FfprobeSha256,
            "nested historical output proof differs from source, reserved partial or tools");
        // Structural DTS correlation is not qualification: the isolated
        // native exporter currently refuses normalized DTS final-path reproof.
        var hasDts = o.TryGetProperty("dtsNormalization", out var dts);
        var hasDtsHash = o.TryGetProperty("dtsNormalizationSha256", out var dtsHash);
        Require(p.DtsNormalizationSha256 is null ? !hasDts && !hasDtsHash :
            hasDts && hasDtsHash && dts.ValueKind == JsonValueKind.Object &&
            dtsHash.GetString() == p.DtsNormalizationSha256 && SameHash(RawDigest(dts.GetRawText()), p.DtsNormalizationSha256),
            "DTS proof digest or disposition differs");
    }

    private static void MatchFreshEvidence(JsonElement fresh, NativeCandidateResultProposal p,
        NativeReceiptChallenge challenge)
    {
        string[] keys = ["algorithm","invocationSha256","nativeResultSha256","source","candidate",
            "sourceProofSha256","originalOutputProofSha256","freshOutputProofSha256","ffmpegSha256","ffprobeSha256",
            "fullDecodePerformed"];
        MatchKeys(fresh, challenge.InstallationTree is null ? keys : [..keys,"installationTree"]);
        Require(challenge.InstallationTree is null || Text(fresh,"installationTree") == challenge.InstallationTree,
            "fresh evidence differs from paired installation tree");
        Require(Text(fresh,"algorithm") == FreshEvidenceAlgorithm &&
            Text(fresh,"invocationSha256") == challenge.InvocationSha256 &&
            Text(fresh,"nativeResultSha256") == p.NativeResultSha256 &&
            Exact(fresh,"source",p.Source) && Exact(fresh,"candidate",p.Candidate) &&
            Text(fresh,"sourceProofSha256") == p.SourceProofSha256 &&
            Text(fresh,"originalOutputProofSha256") == p.OutputProofSha256 &&
            Hash(Text(fresh,"freshOutputProofSha256")) && Text(fresh,"ffmpegSha256") == p.FfmpegSha256 &&
            Text(fresh,"ffprobeSha256") == p.FfprobeSha256 && Bool(fresh,"fullDecodePerformed"),
            "fresh evidence differs from invocation, prior evidence, published candidate or pinned tools");
    }
}
