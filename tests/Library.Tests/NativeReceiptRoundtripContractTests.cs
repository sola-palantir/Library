using Library.Api;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Library.Tests;

public sealed class NativeReceiptRoundtripContractTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 18, 0, 0, TimeSpan.Zero);
    private static string H(char value) => new(value,64);
    private static string I(char value) => new(value,32);
    private static string D<T>(T value) => NativeReceiptRoundtrip.Digest(value);
    private static string Raw(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Json<T>(T value) => ExecutionContract.Serialize(value);
    private static string Sign(NativeReceiptPayload value, ECDsa key) =>
        Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(Json(value)), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

    // Invented minimal structural JSON, not a native media proof. A pinned
    // local signing key proves which process possessed that key, not which
    // media bytes actually exist or whether a decode was performed.
    private static NativeReceiptPayload Fixture(ECDsa key, bool dts = false)
    {
        var source = new WorkerSource("source","invented/source.mkv",new(10000,1,"123:4:5"),H('1'));
        var review = new AvcUnspecifiedSourceReview(source,11,22,["eng"],[new(1,"eng","main")],true);
        var sourceReview = new AvcReviewedPpsSourceReview(review,ReviewedPpsCandidateContract.SourceAlgorithm);
        var capability = new NativeCandidateCapability(1,I('a'),new string('b',40),
            NativeCandidateSupervision.FfmpegSha256,NativeCandidateSupervision.FfprobeSha256,
            [ReviewedPpsCandidateContract.Gpu],[new("source",NativeCandidateSupervision.SourceRole),new("stage",NativeCandidateSupervision.StageRole)]);
        var sourceProof = new
        {
            Algorithm = ReviewedPpsCandidateContract.SourceAlgorithm, ReviewSha256 = D(sourceReview),
            Core = new { Algorithm = ReviewedPpsCandidateContract.SourceAlgorithm, ReviewSha256 = D(review),
                Source = source, capability.FfmpegSha256, capability.FfprobeSha256 },
            Executable = false, ArchiveEligible = false
        };
        var command = new ReviewedPpsCandidateCommand(sourceReview,D(sourceProof),I('e'),"stage",
            ReviewedPpsCandidateContract.Gpu,true,dts ? ReviewedPpsCandidateContract.DtsDurationPolicy : null);
        var grant = new NativeCandidateGrant(1,I('c'),capability.WorkerId,D(capability),"source","stage",Now.AddHours(-2),Now.AddHours(2));
        var approval = new NativeCandidateApproval(1,I('d'),grant.GrantId,D(command),command.SourceProofSha256,
            NativeCandidateSupervision.HdrAbsent,NativeCandidateSupervision.NativeEvidence,Now.AddHours(-1),Now.AddHours(1),D(grant));
        var binding = new NativeCandidateResultBinding(I('9'),I('8'),1,Now.AddMinutes(-10),approval.ExpiresUtc,
            command,capability,grant,approval);
        var challenge = new NativeReceiptChallenge(1,I('7'),H('8'),H('9'),
            NativeReceiptRoundtrip.PublicKeyDigest(key.ExportSubjectPublicKeyInfo()),binding,Now.AddSeconds(-10),Now.AddMinutes(2));
        var candidate = new WorkerSource("stage",ReviewedPpsCandidateContract.Destination(command),new(8000,2,"123:4:6"),H('3'));
        var partial = candidate with { RelativePath = candidate.RelativePath + ".partial" };
        var outputReview = D(new { SourceReview = review, command.SourceProofSha256, Candidate = partial });
        var outputProofBase = new
        {
            Algorithm = NativeCandidateResultContract.OutputProofAlgorithm, ReviewSha256 = outputReview,
            command.SourceProofSha256,
            Core = new { Algorithm = NativeCandidateResultContract.OutputProofAlgorithm, ReviewSha256 = outputReview,
                command.SourceProofSha256, Source = source, Candidate = partial,
                capability.FfmpegSha256, capability.FfprobeSha256, ArchiveEligible = false, Executable = false },
            ArchiveEligible = false, Executable = false
        };
        var outputProof = JsonNode.Parse(Json(outputProofBase))!;
        string? dtsSha = null;
        if (dts)
        {
            var evidence = new { Algorithm = ReviewedPpsCandidateContract.DtsDurationPolicy };
            dtsSha = D(evidence);
            outputProof["dtsNormalization"] = JsonNode.Parse(Json(evidence));
            outputProof["dtsNormalizationSha256"] = dtsSha;
        }
        var outputProofSha = Raw(Json(outputProof));
        var nativeResult = Json(new { CommandSha256 = D(command), command.Profile, Source = source,
            TargetRootId = candidate.RootId, candidate.RelativePath, Output = candidate.Observation, candidate.Sha256,
            SourceProof = sourceProof, OutputProof = outputProof, PeakCommittedBytes = 1000000L, ArchiveEligible = false });
        var nativeSha = Raw(nativeResult);
        var fresh = Json(new { Algorithm = NativeReceiptRoundtrip.FreshEvidenceAlgorithm,
            challenge.InvocationSha256, NativeResultSha256 = nativeSha, Source = source, Candidate = candidate,
            command.SourceProofSha256, OriginalOutputProofSha256 = outputProofSha, FreshOutputProofSha256 = H('4'),
            capability.FfmpegSha256, capability.FfprobeSha256, FullDecodePerformed = true });
        var proposal = new NativeCandidateResultProposal(1,I('6'),NativeCandidateResultContract.Kind,
            binding.QueueInstanceId,command.JobId,binding.ClaimId,binding.ClaimRevision,D(command),capability.WorkerId,
            D(capability),D(grant),D(approval),capability.InstallationCommit,capability.FfmpegSha256,
            capability.FfprobeSha256,command.Profile,review.SourceAssetId,review.SourceCopyId,source,
            command.SourceProofSha256,candidate,NativeCandidateResultContract.OutputProofAlgorithm,outputProofSha,
            nativeSha,D(command),nativeSha,nativeSha,true,Raw(fresh),DtsNormalizationSha256:dtsSha);
        return new(1,challenge,proposal,nativeResult,fresh);
    }

    private static void Verify(NativeReceiptPayload payload, ECDsa key, NativeReceiptChallenge? expected = null,
        DateTimeOffset? now = null) => NativeReceiptRoundtrip.Verify(new(payload,Sign(payload,key)),expected??payload.Challenge,
            key.ExportSubjectPublicKeyInfo(),now??Now);

    private static void Refuse(Action action)
    {
        var error = Record.Exception(action);
        Assert.True(error is InvalidDataException or IOException or ArgumentException or JsonException or SqliteException,
            "Expected malformed receipt to be refused: " + error?.GetType().Name);
    }

    private static NativeReceiptPayload ChangeFresh(NativeReceiptPayload p, Action<JsonNode> edit)
    {
        var node = JsonNode.Parse(p.FreshEvidenceJson)!;
        edit(node);
        var fresh = Json(node);
        return p with { FreshEvidenceJson = fresh, Proposal = p.Proposal with { FullDecodeEvidenceSha256 = Raw(fresh) } };
    }

    private static NativeReceiptPayload ChangeNative(NativeReceiptPayload p, string native, string? outputProofSha = null)
    {
        var sha = Raw(native);
        var changed = p with { NativeResultJson = native, Proposal = p.Proposal with { NativeResultSha256 = sha,
            ValidatedJournalSha256 = sha, CompletedJournalSha256 = sha,
            OutputProofSha256 = outputProofSha??p.Proposal.OutputProofSha256 } };
        return ChangeFresh(changed,node => {
            node["nativeResultSha256"] = sha;
            node["originalOutputProofSha256"] = changed.Proposal.OutputProofSha256;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExactChallengeP256AndInventedEvidenceRoundtrip(bool dts)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = Fixture(key,dts);
        Verify(p,key);
        Assert.DoesNotContain("installationTree",Json(p.Challenge),StringComparison.Ordinal);
        Assert.DoesNotContain("installationTree",p.FreshEvidenceJson,StringComparison.Ordinal);
        Refuse(()=>Verify(ChangeFresh(p,node=>node["installationTree"]=new string('a',40)),key));
        var signed = new NativeSignedReceipt(p,Sign(p,key));
        var copy = JsonSerializer.Deserialize<NativeSignedReceipt>(Json(signed),ExecutionContract.Json)!;
        NativeReceiptRoundtrip.Verify(copy,p.Challenge,key.ExportSubjectPublicKeyInfo(),Now);
        Assert.False(p.Proposal.ArchiveEligible);
        Assert.False(p.Proposal.Executable);
    }

    [Fact]
    public void WrongKeyCurveSignatureOrReplayChallengeFails()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var wrongCurve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var p = Fixture(key); var signed = new NativeSignedReceipt(p,Sign(p,key));
        var spki = key.ExportSubjectPublicKeyInfo();
        Refuse(()=>NativeReceiptRoundtrip.Verify(signed,p.Challenge,other.ExportSubjectPublicKeyInfo(),Now));
        Refuse(()=>NativeReceiptRoundtrip.Verify(signed,p.Challenge,[..spki,0],Now));
        Refuse(()=>NativeReceiptRoundtrip.PublicKeyDigest(wrongCurve.ExportSubjectPublicKeyInfo()));
        Refuse(()=>NativeReceiptRoundtrip.PublicKeyDigest([1,2,3]));
        Refuse(()=>NativeReceiptRoundtrip.Verify(signed with { Signature = Sign(p,other) },p.Challenge,spki,Now));
        Refuse(()=>NativeReceiptRoundtrip.Verify(signed with { Signature = signed.Signature+" " },p.Challenge,spki,Now));
        var flipped = Convert.FromBase64String(signed.Signature); flipped[0] ^= 1;
        Refuse(()=>NativeReceiptRoundtrip.Verify(signed with { Signature = Convert.ToBase64String(flipped) },p.Challenge,spki,Now));
        Refuse(()=>Verify(p,key,p.Challenge with { Nonce = H('a') }));
        Refuse(()=>Verify(p,key,p.Challenge with { SessionId = I('a') }));
        Refuse(()=>Verify(p,key,p.Challenge with { InvocationSha256 = H('a') }));
        Refuse(()=>Verify(p,key,p.Challenge with { Binding = p.Challenge.Binding with { ClaimRevision = 2 } }));
    }

    [Fact]
    public void ChallengeRejectsInvalidIntervalIdentityOrRevokedBinding()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = Fixture(key); var c = p.Challenge;
        foreach(var bad in new[]
        {
            c with { Version = 2 }, c with { SessionId = I('0') }, c with { Nonce = H('0') },
            c with { Nonce = H('A') }, c with { PublicKeySha256 = "" },
            c with { IssuedUtc = Now.AddSeconds(1) }, c with { ExpiresUtc = Now },
            c with { ExpiresUtc = c.IssuedUtc.AddMinutes(5).AddTicks(1) },
            c with { IssuedUtc = c.Binding.ClaimedUtc.AddTicks(-1) },
            c with { IssuedUtc = c.IssuedUtc.ToOffset(TimeSpan.FromHours(-6)) },
            c with { Binding = c.Binding with { ExpiresUtc = c.Binding.ExpiresUtc.AddSeconds(1) } },
            c with { Binding = c.Binding with { Grant = c.Binding.Grant with { Revoked = true } } },
            c with { Binding = c.Binding with { Approval = c.Binding.Approval with { Revoked = true } } }
        }) Refuse(()=>NativeReceiptRoundtrip.ValidateChallenge(bad,Now));
        Refuse(()=>Verify(p,key,now:c.ExpiresUtc));
    }

    [Fact]
    public void FreshEvidenceMustMatchEvenWhenResignedAndRehashed()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = Fixture(key);
        foreach(var (field,value) in new (string,string)[]
        {
            ("algorithm","retained"),("invocationSha256",H('a')),("nativeResultSha256",H('a')),
            ("sourceProofSha256",H('a')),("originalOutputProofSha256",H('a')),("freshOutputProofSha256",H('0')),
            ("ffmpegSha256",H('a')),("ffprobeSha256",H('a'))
        }) Refuse(()=>Verify(ChangeFresh(p,n=>n[field]=value),key));
        Refuse(()=>Verify(ChangeFresh(p,n=>n["candidate"]!["relativePath"]="other.mkv"),key));
        Refuse(()=>Verify(ChangeFresh(p,n=>n["fullDecodePerformed"]=false),key));
        Refuse(()=>Verify(ChangeFresh(p,n=>n["unreviewed"]=true),key));
        Refuse(()=>Verify(p with { FreshEvidenceJson=p.FreshEvidenceJson+" " },key));
    }

    [Fact]
    public void NativeResultAndNestedHistoricalEvidenceMustMatchEvenWhenResigned()
    {
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p=Fixture(key);
        var root=JsonNode.Parse(p.NativeResultJson)!;
        root["relativePath"]="other.mkv";
        Refuse(()=>Verify(ChangeNative(p,Json(root)),key));
        root=JsonNode.Parse(p.NativeResultJson)!;
        root["outputProof"]!["core"]!["candidate"]!["relativePath"]=p.Proposal.Candidate.RelativePath;
        Refuse(()=>Verify(ChangeNative(p,Json(root),Raw(Json(root["outputProof"]))),key));
        root=JsonNode.Parse(p.NativeResultJson)!;
        root["outputProof"]!["core"]!["archiveEligible"]=true;
        Refuse(()=>Verify(ChangeNative(p,Json(root),Raw(Json(root["outputProof"]))),key));
        root=JsonNode.Parse(p.NativeResultJson)!;
        root["sourceProof"]!["core"]!["source"]!["relativePath"]="other.mkv";
        Refuse(()=>Verify(ChangeNative(p,Json(root)),key));
        root=JsonNode.Parse(p.NativeResultJson)!;
        root["extra"]=true;
        Refuse(()=>Verify(ChangeNative(p,Json(root)),key));
        Refuse(()=>Verify(ChangeNative(p,p.NativeResultJson.Insert(1,"\"ArchiveEligible\":true,")),key));
        Refuse(()=>Verify(ChangeNative(p,p.NativeResultJson+" "),key));
        Refuse(()=>Verify(p with { NativeResultJson=new string('x',131073) },key));
    }
    private sealed class LocalDb : IDisposable
    {
        private readonly string home = Path.Combine(Path.GetTempPath(),"receipt-local-"+Guid.NewGuid().ToString("N"));
        public LocalDb()
        {
            Directory.CreateDirectory(home);
            Store=NativeCandidateQueueStore.Create(Pathname);
        }
        public string Pathname => Path.Combine(home,"queue.sqlite");
        public NativeCandidateQueueStore Store { get; }
        public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(home,true); }
    }

    private static NativeCandidateResultBinding AdmitClaim(NativeCandidateQueueStore store,NativeReceiptPayload p)
    {
        var b=p.Challenge.Binding;
        store.Admit(b.Command,b.Capability,b.Grant,b.Approval,Now);
        var claim=store.Claim(b.Command.JobId,0,b.Capability.WorkerId,Now);
        return b with { QueueInstanceId=store.InstanceId, ClaimId=claim.ClaimId, ClaimRevision=claim.Revision,
            ClaimedUtc=claim.ClaimedUtc, ExpiresUtc=claim.ExpiresUtc };
    }

    private static NativeReceiptPayload ForSession(NativeReceiptPayload p,NativeReceiptLocalSession session)
    {
        var c=session.Challenge; var b=c.Binding;
        return ChangeFresh(p with { Challenge=c, Proposal=p.Proposal with { QueueInstanceId=b.QueueInstanceId,
            ClaimId=b.ClaimId, ClaimRevision=b.ClaimRevision } },n=>n["invocationSha256"]=c.InvocationSha256);
    }

    private static string SignedJson(NativeReceiptPayload p,ECDsa key) => Json(new NativeSignedReceipt(p,Sign(p,key)));

    [Fact]
    public void LocalSessionRejectsBadSignatureThenPersistsOnlyQuarantineAndRetainsSlot()
    {
        using var db=new LocalDb();
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var wrong=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p=Fixture(key); var b=AdmitClaim(db.Store,p); var job=b.Command.JobId;
        using var first=NativeReceiptLocalSession.Create(db.Store,b,p.Challenge.InvocationSha256,key.ExportSubjectPublicKeyInfo(),Now);
        using var second=NativeReceiptLocalSession.Create(db.Store,b,p.Challenge.InvocationSha256,key.ExportSubjectPublicKeyInfo(),Now);
        var receipt=ForSession(p,first); var signed=SignedJson(receipt,key);
        Refuse(()=>first.AcceptJson(SignedJson(receipt,wrong),b.ClaimRevision,Now));
        Assert.Null(db.Store.Get(job).QuarantinedResult);
        Refuse(()=>second.AcceptJson(signed,b.ClaimRevision,Now));
        var result=first.AcceptJson(signed,b.ClaimRevision,Now);
        Assert.Equal("review-required",result.State.Status);
        Assert.Equal("unverified-result-proposal",result.ReviewReason);
        Assert.Equal(receipt.Proposal,result.QuarantinedResult!.Proposal);
        var reopened=NativeCandidateQueueStore.Open(db.Pathname,db.Store.InstanceId).Get(job);
        Assert.Equal(result.QuarantinedResult,reopened.QuarantinedResult);
        Refuse(()=>first.AcceptJson(signed,b.ClaimRevision,Now));
        Refuse(()=>second.AcceptJson(SignedJson(ForSession(p,second),key),result.State.Revision,Now));
        // Distinct source and approval cannot claim while unresolved slot held.
        var review=b.Command.SourceReview.Review with { SourceAssetId=31,SourceCopyId=32,
            Source=b.Command.SourceReview.Review.Source with { RelativePath="invented/other.mkv",
                Observation=new FileObservation(10000,1,"123:4:7") } };
        var other=b.Command with { JobId=I('3'),SourceReview=b.Command.SourceReview with { Review=review } };
        var approval=b.Approval with { ApprovalId=I('2'),CommandSha256=D(other) };
        db.Store.Admit(other,b.Capability,b.Grant,approval,Now);
        Refuse(()=>db.Store.Claim(other.JobId,0,b.Capability.WorkerId,Now));
    }

    [Theory]
    [InlineData("missing-slot")]
    [InlineData("wrong-slot-owner")]
    [InlineData("raw-revoked-grant")]
    [InlineData("raw-revoked-approval")]
    public void IssuanceRefusesCorruptSlotOrRawRevocationEvenWhenStoredStatusIsRunning(string corruption)
    {
        using var db=new LocalDb();
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p=Fixture(key);var b=AdmitClaim(db.Store,p);
        // Another pending invented job allows testing a changed slot owner
        // without defeating the foreign-key constraint.
        var review=b.Command.SourceReview.Review with { SourceAssetId=31,SourceCopyId=32,
            Source=b.Command.SourceReview.Review.Source with { RelativePath="invented/other.mkv",
                Observation=new FileObservation(10000,1,"123:4:7") } };
        var other=b.Command with { JobId=I('3'),SourceReview=b.Command.SourceReview with { Review=review } };
        var approval=b.Approval with { ApprovalId=I('2'),CommandSha256=D(other) };
        db.Store.Admit(other,b.Capability,b.Grant,approval,Now);
        using(var sql=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=db.Pathname,Pooling=false,ForeignKeys=true}.ToString()))
        {
            sql.Open();using var cmd=sql.CreateCommand();
            cmd.CommandText=corruption switch
            {
                "missing-slot"=>"DELETE FROM active_slot WHERE slot=1",
                "wrong-slot-owner"=>"UPDATE active_slot SET job_id=$other WHERE slot=1",
                "raw-revoked-grant"=>"UPDATE grants SET revoked=1 WHERE id=$grant",
                _=>"UPDATE jobs SET approval_revoked=1 WHERE id=$job"
            };
            cmd.Parameters.AddWithValue("$other",other.JobId);
            cmd.Parameters.AddWithValue("$grant",b.Grant.GrantId);
            cmd.Parameters.AddWithValue("$job",b.Command.JobId);
            Assert.Equal(1,cmd.ExecuteNonQuery());
        }
        var bytes=File.ReadAllBytes(db.Pathname);
        Assert.Equal("running",db.Store.Get(b.Command.JobId).State.Status);
        Refuse(()=>NativeReceiptLocalSession.Create(db.Store,b,p.Challenge.InvocationSha256,key.ExportSubjectPublicKeyInfo(),Now));
        Assert.Equal(bytes,File.ReadAllBytes(db.Pathname));
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("cancelled")]
    [InlineData("stale")]
    [InlineData("expired")]
    public void ValidSignedPayloadCannotBypassChangedOrExpiredQueueState(string state)
    {
        using var db=new LocalDb();
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p=Fixture(key);var b=AdmitClaim(db.Store,p);var job=b.Command.JobId;
        using var session=NativeReceiptLocalSession.Create(db.Store,b,p.Challenge.InvocationSha256,key.ExportSubjectPublicKeyInfo(),Now);
        var signed=SignedJson(ForSession(p,session),key);
        var revision=b.ClaimRevision;var now=Now;
        switch(state)
        {
            case "revoked":db.Store.RevokeApproval(b.Approval.ApprovalId,Now);break;
            case "cancelled":revision=db.Store.Control(job,revision,"cancel",Now).State.Revision;break;
            case "stale":revision--;break;
            case "expired":now=session.Challenge.ExpiresUtc;break;
            default:throw new Exception("Unknown test state.");
        }
        Refuse(()=>session.AcceptJson(signed,revision,now));
        Assert.Null(db.Store.Get(job).QuarantinedResult);
        if(state!="expired")
        {
            // Valid signature was accepted before durable rejection and spent
            // this ephemeral challenge, even if a corrected revision appears.
            var error=Assert.Throws<InvalidDataException>(()=>
                session.AcceptJson(signed,db.Store.Get(job).State.Revision,Now));
            Assert.Contains("consumed",error.Message);
        }
    }

}
