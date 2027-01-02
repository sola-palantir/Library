using Library.Api;
using Library.Manager;
using Xunit.Abstractions;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using System.Net;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Library.Tests;

// Invented controller and key material only. Structural fixture JSON is not
// proof of a real encode; the separate native qualification harness must use
// the actual freshly reverified exporter while retaining private key custody.
public sealed partial class NativeCandidateTerminalTests
{
    private readonly ITestOutputHelper output;
    public NativeCandidateTerminalTests(ITestOutputHelper output)=>this.output=output;
    private static readonly DateTimeOffset Now = new(2026,12,31,18,0,0,TimeSpan.Zero);
    private static string H(char value) => new(value,64);
    private static string I(char value) => new(value,32);
    private static string Id() => Guid.NewGuid().ToString("N");
    private static string D<T>(T value) => NativeReceiptRoundtrip.Digest(value);
    private static string Raw(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Json<T>(T value) => ExecutionContract.Serialize(value);
    private static string Sign(NativeReceiptPayload value,ECDsa key) =>
        Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(Json(value)),HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    private static string SignedJson(NativeReceiptPayload p,ECDsa key) => Json(new NativeSignedReceipt(p,Sign(p,key)));

    // Invented minimal structural JSON, not a native media proof. A pinned
    // local signing key proves which process possessed that key, not which
    // media bytes actually exist or whether a decode was performed.
    private static NativeReceiptPayload Fixture(ECDsa key, int ordinal = 1, bool dts = false, bool directSource = false)
    {
        var source = new WorkerSource("source", directSource?$"source-{ordinal}.mkv":$"invented/source-{ordinal}.mkv",new(10000,1,$"123:4:{ordinal}"),H('1'));
        var review = new AvcUnspecifiedSourceReview(source,100+ordinal,200+ordinal,["eng"],[new(1,"eng","main")],true);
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
        var command = new ReviewedPpsCandidateCommand(sourceReview,D(sourceProof),Id(),"stage",
            ReviewedPpsCandidateContract.Gpu,true,dts ? ReviewedPpsCandidateContract.DtsDurationPolicy : null);
        var grant = new NativeCandidateGrant(1,I('c'),capability.WorkerId,D(capability),"source","stage",Now.AddHours(-2),Now.AddHours(2));
        var approval = new NativeCandidateApproval(1,Id(),grant.GrantId,D(command),command.SourceProofSha256,
            NativeCandidateSupervision.HdrAbsent,NativeCandidateSupervision.NativeEvidence,Now.AddHours(-1),Now.AddHours(1),D(grant));
        var binding = new NativeCandidateResultBinding(I('9'),I('8'),1,Now.AddMinutes(-10),approval.ExpiresUtc,
            command,capability,grant,approval);
        var challenge = new NativeReceiptChallenge(1,I('7'),H('8'),D($"invented invocation {ordinal}"),
            NativeReceiptRoundtrip.PublicKeyDigest(key.ExportSubjectPublicKeyInfo()),binding,Now.AddSeconds(-10),Now.AddMinutes(2));
        var candidate = new WorkerSource("stage",ReviewedPpsCandidateContract.Destination(command),new(8000,2,$"123:5:{ordinal}"),H('3'));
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
        var proposal = new NativeCandidateResultProposal(1,Id(),NativeCandidateResultContract.Kind,
            binding.QueueInstanceId,command.JobId,binding.ClaimId,binding.ClaimRevision,D(command),capability.WorkerId,
            D(capability),D(grant),D(approval),capability.InstallationCommit,capability.FfmpegSha256,
            capability.FfprobeSha256,command.Profile,review.SourceAssetId,review.SourceCopyId,source,
            command.SourceProofSha256,candidate,NativeCandidateResultContract.OutputProofAlgorithm,outputProofSha,
            nativeSha,D(command),nativeSha,nativeSha,true,Raw(fresh),DtsNormalizationSha256:dtsSha);
        return new(1,challenge,proposal,nativeResult,fresh);
    }

    private sealed class TempDb : IDisposable
    {
        private readonly string home=Path.Combine(Path.GetTempPath(),"candidate-terminal-"+Id());
        public TempDb(bool terminal=true)
        {
            Directory.CreateDirectory(Path.Combine(home,"state"));
            Directory.CreateDirectory(Path.Combine(home,"admin"));
            Store=terminal?NativeCandidateQueueStore.CreateTerminalQualification(Pathname,Witness):
                NativeCandidateQueueStore.Create(Pathname);
        }
        public string Pathname=>Path.Combine(home,"state","queue.sqlite");
        public string Witness=>Path.Combine(home,"admin","witness.json");
        public string Rollback=>Path.Combine(home,"old.sqlite");
        public NativeCandidateQueueStore Store {get;}
        public NativeCandidateQueueStore Open()=>NativeCandidateQueueStore.OpenTerminalQualification(Pathname,Store.InstanceId,Witness);
        public void Corrupt(string sql)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=Pathname,Pooling=false,ForeignKeys=true}.ToString());
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
        }
        // All terminal-store and diagnostic raw connections are explicitly
        // nonpooled. Do not clear unrelated test/catalog connection pools
        // while parallel fixtures are using them.
        public void Dispose(){Directory.Delete(home,true);}
    }

    private static bool IsRefusal(Exception? e)=> e is InvalidDataException or IOException or ArgumentException or
        SqliteException or JsonException or CryptographicException or UnauthorizedAccessException;
    private static Exception Refuse(Action action)
    {
        var error=Record.Exception(action);
        Assert.True(IsRefusal(error),"Expected refusal: "+error);
        return error!;
    }

    private static NativeCandidateTerminalPairing Pairing(NativeCandidateQueueStore store,NativeReceiptPayload p,ECDsa key) =>
        new(1,Id(),store.InstanceId,p.Challenge.Binding.Capability,new string('c',40),
            p.Challenge.Binding.Command.SourceReview.Review.Source.RootId,p.Challenge.Binding.Command.TargetRootId,
            Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),Now.AddMinutes(-1),Now.AddHours(1));

    private static NativeCandidateResultBinding AdmitClaim(NativeCandidateQueueStore store,NativeReceiptPayload p)
    {
        var b=p.Challenge.Binding;
        store.Admit(b.Command,b.Capability,b.Grant,b.Approval,Now);
        var claim=store.Claim(b.Command.JobId,0,b.Capability.WorkerId,Now);
        return b with { QueueInstanceId=store.InstanceId,ClaimId=claim.ClaimId,ClaimRevision=claim.Revision,
            ClaimedUtc=claim.ClaimedUtc,ExpiresUtc=claim.ExpiresUtc };
    }

    private static NativeCandidateTerminalAuthorization Authorization(NativeCandidateTerminalPairing pairing,
        NativeCandidateResultBinding b,NativeReceiptPayload p)=>new(1,Id(),D(pairing),b,p.Challenge.InvocationSha256,
            Now,Now.AddMinutes(4));

    private static NativeReceiptPayload ForChallenge(NativeReceiptPayload p,NativeReceiptChallenge challenge)
    {
        var b=challenge.Binding;
        var node=JsonNode.Parse(p.FreshEvidenceJson)!;
        node["invocationSha256"]=challenge.InvocationSha256;
        if (challenge.InstallationTree is not null) node["installationTree"]=challenge.InstallationTree;
        else node.AsObject().Remove("installationTree");
        var fresh=Json(node);
        return p with { Challenge=challenge,FreshEvidenceJson=fresh,Proposal=p.Proposal with {
            QueueInstanceId=b.QueueInstanceId,ClaimId=b.ClaimId,ClaimRevision=b.ClaimRevision,
            FullDecodeEvidenceSha256=Raw(fresh) } };
    }

    private static (NativeCandidateTerminalPairing Pairing,NativeCandidateResultBinding Binding,
        NativeCandidateTerminalAuthorization Authorization,NativeReceiptPayload Payload) Prepare(
        NativeCandidateQueueStore store,NativeReceiptPayload p,ECDsa key)
    {
        var pairing=Pairing(store,p,key);
        store.ProvisionTerminalPairing(pairing,D(pairing),Now);
        var b=AdmitClaim(store,p);
        var auth=Authorization(pairing,b,p);
        var challenge=store.AuthorizeTerminalReceipt(auth,D(auth),Now);
        return (pairing,b,auth,ForChallenge(p,challenge));
    }

    [Fact]
    public void TerminalReceiptBindsPairedTreeEvenWithValidSignatureAndFreshDigests()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (pairing,b,_,p)=Prepare(db.Store,Fixture(key),key);
        Assert.Equal(pairing.InstallationTree,p.Challenge.InstallationTree);
        var wrongTree=new string('d',40);
        foreach (var tree in new string?[] {null, wrongTree, "invalid"})
        {
            var changed=ForChallenge(p,p.Challenge with {InstallationTree=tree});
            Refuse(()=>db.Store.AcceptTerminalReceipt(SignedJson(changed,key),b.ClaimRevision,Now));
            var node=JsonNode.Parse(p.FreshEvidenceJson)!;
            if(tree is null) node.AsObject().Remove("installationTree");
            else node["installationTree"]=tree;
            var fresh=Json(node);
            changed=p with {FreshEvidenceJson=fresh,Proposal=p.Proposal with {FullDecodeEvidenceSha256=Raw(fresh)}};
            Refuse(()=>db.Store.AcceptTerminalReceipt(SignedJson(changed,key),b.ClaimRevision,Now));
            Assert.Equal("running",db.Store.Get(b.Command.JobId).State.Status);
        }
        Assert.Equal("candidate-completed",db.Store.AcceptTerminalReceipt(SignedJson(p,key),b.ClaimRevision,Now).State.Status);
    }

    [Fact]
    public void OrdinaryQueueCannotProvisionTerminalOrAuthorizeSuccessAndQuarantineRemainsUnverified()
    {
        using var db=new TempDb(false);using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p=Fixture(key);var pairing=Pairing(db.Store,p,key);
        Refuse(()=>db.Store.ProvisionTerminalPairing(pairing,D(pairing),Now));
        var b=AdmitClaim(db.Store,p);var auth=Authorization(pairing,b,p);
        Refuse(()=>db.Store.AuthorizeTerminalReceipt(auth,D(auth),Now));
        var fake=ForChallenge(p,p.Challenge with {Binding=b,IssuedUtc=Now,ExpiresUtc=Now.AddMinutes(2)});
        Refuse(()=>db.Store.AcceptTerminalReceipt(SignedJson(fake,key),b.ClaimRevision,Now));
        var result=db.Store.QuarantineResult(b.Command.JobId,b.ClaimRevision,b.Capability.WorkerId,fake.Proposal,Now);
        Assert.Equal("review-required",result.State.Status);
        Assert.NotNull(result.QuarantinedResult);
        Assert.Null(result.CompletedCandidate);
        var ordinary=NativeCandidateQueueStore.Open(db.Pathname,db.Store.InstanceId).Get(b.Command.JobId);
        Assert.Null(ordinary.CompletedCandidate);
    }

    [Fact]
    public void ExactAdminPairingAndAuthorizationBothRequiredBeforeReceiptCanBeConsidered()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var wrongCurve=ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var unapprovedKey=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p=Fixture(key);var pairing=Pairing(db.Store,p,key);
        Refuse(()=>db.Store.ProvisionTerminalPairing(pairing,H('f'),Now));
        Refuse(()=>db.Store.ProvisionTerminalPairing(pairing with {
            PublicKeySpki=Convert.ToBase64String(unapprovedKey.ExportSubjectPublicKeyInfo()) },D(pairing),Now));
        foreach(var bad in new[]
        {
            pairing with {QueueInstanceId=Id()},pairing with {Version=2},pairing with {PairingId=I('0')},
            pairing with {InstallationTree="bad"},pairing with {SourceRootId="other"},
            pairing with {TargetRootId=pairing.SourceRootId},
            pairing with {PublicKeySpki=Convert.ToBase64String(wrongCurve.ExportSubjectPublicKeyInfo())},
            pairing with {Capability=pairing.Capability with {FfmpegSha256=H('f')}},
            pairing with {ExpiresUtc=Now},pairing with {IssuedUtc=Now.AddSeconds(1)}
        }) Refuse(()=>db.Store.ProvisionTerminalPairing(bad,D(bad),Now));
        db.Store.ProvisionTerminalPairing(pairing,D(pairing),Now);
        var b=AdmitClaim(db.Store,p);var job=b.Command.JobId;
        var auth=Authorization(pairing,b,p);
        Refuse(()=>db.Store.AuthorizeTerminalReceipt(auth,H('f'),Now));
        foreach(var bad in new[]
        {
            auth with {Version=2},auth with {AuthorizationId=I('0')},auth with {PairingSha256=H('f')},
            auth with {Binding=b with {ClaimId=Id()}},auth with {Binding=b with {ClaimRevision=b.ClaimRevision+1}},
            auth with {Binding=b with {QueueInstanceId=Id()}},auth with {InvocationSha256=H('0')},
            auth with {ExpiresUtc=Now},auth with {ExpiresUtc=Now.AddHours(2)}
        }) Refuse(()=>db.Store.AuthorizeTerminalReceipt(bad,D(bad),Now));
        var challenge=db.Store.AuthorizeTerminalReceipt(auth,D(auth),Now);
        Refuse(()=>db.Store.AuthorizeTerminalReceipt(auth,D(auth),Now));
        var duplicateAuth=auth with {AuthorizationId=Id()};
        Refuse(()=>db.Store.AuthorizeTerminalReceipt(duplicateAuth,D(duplicateAuth),Now));
        var receipt=ForChallenge(p,challenge);
        using var wrong=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Refuse(()=>db.Store.AcceptTerminalReceipt(SignedJson(receipt,wrong),b.ClaimRevision,Now));
        Refuse(()=>db.Store.AcceptTerminalReceipt(SignedJson(receipt with {Challenge=challenge with {Nonce=H('f')}},key),b.ClaimRevision,Now));
        Refuse(()=>db.Store.AcceptTerminalReceipt(SignedJson(receipt with {Challenge=challenge with {SessionId=Id()}},key),b.ClaimRevision,Now));
        Assert.Null(db.Store.Get(job).CompletedCandidate);
        Assert.Null(db.Store.Get(job).QuarantinedResult);
    }

    [Fact]
    public void AdminPairedReceiptCommitsCandidateOnlyAndReleasesOnlyActiveSlotAcrossRestart()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p=Fixture(key);var prepared=Prepare(db.Store,p,key);var b=prepared.Binding;
        var job=b.Command.JobId;var signed=SignedJson(prepared.Payload,key);
        var reopened=db.Open();
        // Durable authorization alone is insufficient after process restart;
        // only the exact live authorizing store holds the ephemeral session.
        Refuse(()=>reopened.AcceptTerminalReceipt(signed,b.ClaimRevision,Now));
        var result=db.Store.AcceptTerminalReceipt(signed,b.ClaimRevision,Now);
        Assert.Equal("candidate-completed",result.State.Status);
        Assert.Equal(b.ClaimRevision+1,result.State.Revision);
        var completed=Assert.IsType<NativeCandidateCompletedEvidence>(result.CompletedCandidate);
        Assert.Equal(1,completed.Version);
        Assert.Equal(D(prepared.Pairing),completed.PairingSha256);
        Assert.Equal(D(prepared.Authorization),completed.AuthorizationSha256);
        Assert.Equal(prepared.Payload.Challenge.SessionId,completed.SessionId);
        Assert.Equal(Raw(signed),completed.SignedReceiptSha256);
        Assert.Equal(D(prepared.Payload.Proposal),completed.ProposalSha256);
        Assert.Equal(prepared.Payload.Proposal.NativeResultSha256,completed.NativeResultSha256);
        Assert.Equal(prepared.Payload.Proposal.Candidate,completed.Candidate);
        Assert.Equal(Now,completed.AcceptedUtc);
        Assert.False(completed.ArchiveEligible);Assert.False(completed.Executable);
        Assert.Null(result.QuarantinedResult);
        Assert.Equal(Json(result),Json(db.Open().Get(job)));
        Refuse(()=>NativeCandidateQueueStore.Open(db.Pathname,db.Store.InstanceId));
        Refuse(()=>NativeCandidateQueueStore.OpenTerminalQualification(db.Pathname,Id(),db.Witness));
        Refuse(()=>reopened.AcceptTerminalReceipt(signed,result.State.Revision,Now));
        // Source reservation is permanent, even though a distinct file may run.
        var duplicate=b.Command with {JobId=Id()};
        var duplicateApproval=b.Approval with {ApprovalId=Id(),CommandSha256=D(duplicate)};
        Refuse(()=>reopened.Admit(duplicate,b.Capability,b.Grant,duplicateApproval,Now));
        // Independently retain asset, copy and physical identity reservation keys.
        var fresh=Fixture(key,3).Challenge.Binding;
        var priorReview=b.Command.SourceReview.Review;var newReview=fresh.Command.SourceReview.Review;
        foreach(var collision in new[]
        {
            newReview with {SourceAssetId=priorReview.SourceAssetId},
            newReview with {SourceCopyId=priorReview.SourceCopyId},
            newReview with {Source=newReview.Source with {Observation=newReview.Source.Observation with {
                Identity=priorReview.Source.Observation.Identity}}}
        })
        {
            var collisionCommand=fresh.Command with {JobId=Id(),SourceReview=fresh.Command.SourceReview with {Review=collision}};
            var collisionApproval=fresh.Approval with {ApprovalId=Id(),CommandSha256=D(collisionCommand)};
            Refuse(()=>reopened.Admit(collisionCommand,fresh.Capability,fresh.Grant,collisionApproval,Now));
        }
        var next=Fixture(key,2);var second=AdmitClaim(reopened,next);
        Assert.Equal("running",db.Open().Get(second.Command.JobId).State.Status);
        Assert.Equal("candidate-completed",db.Open().Get(job).State.Status);
        var secondAuth=Authorization(prepared.Pairing,second,next);
        var secondChallenge=reopened.AuthorizeTerminalReceipt(secondAuth,D(secondAuth),Now);
        var secondResult=reopened.AcceptTerminalReceipt(SignedJson(ForChallenge(next,secondChallenge),key),second.ClaimRevision,Now);
        Assert.Equal("candidate-completed",secondResult.State.Status);
        Assert.Equal(Json(result),Json(db.Open().Get(job)));
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("expired")]
    [InlineData("stale")]
    [InlineData("cancel")]
    [InlineData("retained-partial")]
    [InlineData("disconnected")]
    public void ValidSignedReceiptStillBlockedAfterClaimBecomesIneligible(string disposition)
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p=Fixture(key);var prepared=Prepare(db.Store,p,key);var b=prepared.Binding;
        var job=b.Command.JobId;var revision=b.ClaimRevision;var now=Now;
        switch(disposition)
        {
            case "revoked": db.Store.RevokeApproval(b.Approval.ApprovalId,Now);break;
            case "expired": now=prepared.Payload.Challenge.ExpiresUtc;break;
            case "stale": revision--;break;
            case "cancel": revision=db.Store.Control(job,revision,"cancel",Now).State.Revision;break;
            case "retained-partial":case "disconnected":
                revision=db.Store.ReportReview(job,b.ClaimId,b.Capability.WorkerId,disposition,Now).State.Revision;break;
            default:throw new Exception("Unknown test disposition.");
        }
        var signed=SignedJson(prepared.Payload,key);
        Refuse(()=>db.Store.AcceptTerminalReceipt(signed,revision,now));
        if(disposition=="stale")Refuse(()=>db.Store.AcceptTerminalReceipt(signed,b.ClaimRevision,Now));
        var after=db.Open().Get(job);
        Assert.NotEqual("candidate-completed",after.State.Status);
        Assert.Null(after.CompletedCandidate);
        // Unresolved slot remains occupied; never assume receipt delivery
        // cancelled, deleted, or verified any real candidate.
        var next=Fixture(key,2);var nb=next.Challenge.Binding;
        db.Store.Admit(nb.Command,nb.Capability,nb.Grant,nb.Approval,Now);
        Refuse(()=>db.Store.Claim(nb.Command.JobId,0,nb.Capability.WorkerId,Now));
    }

    [Fact]
    public async Task ConcurrentExactReceiptAttemptsHaveOnlyOneDurableWinner()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var prepared=Prepare(db.Store,Fixture(key),key);var b=prepared.Binding;
        var signed=SignedJson(prepared.Payload,key);var a=db.Store;
        bool Try(NativeCandidateQueueStore store)
        {
            try{return store.AcceptTerminalReceipt(signed,b.ClaimRevision,Now).State.Status=="candidate-completed";}
            catch(Exception e) when(IsRefusal(e)){return false;}
        }
        var results=await Task.WhenAll(Task.Run(()=>Try(a)),Task.Run(()=>Try(a)));
        Assert.Single(results,x=>x);
        Assert.NotNull(db.Open().Get(b.Command.JobId).CompletedCandidate);
    }

    [Fact]
    public async Task DistinctPendingJobsCompeteForOnlyOneSlotAfterTerminalRelease()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var prepared=Prepare(db.Store,Fixture(key),key);var b=prepared.Binding;
        db.Store.AcceptTerminalReceipt(SignedJson(prepared.Payload,key),b.ClaimRevision,Now);
        var first=Fixture(key,2).Challenge.Binding;var second=Fixture(key,3).Challenge.Binding;
        db.Store.Admit(first.Command,first.Capability,first.Grant,first.Approval,Now);
        db.Store.Admit(second.Command,second.Capability,second.Grant,second.Approval,Now);
        var one=db.Open();var two=db.Open();
        var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> Try(NativeCandidateQueueStore store,NativeCandidateResultBinding pending)
        {
            await gate.Task;
            try{store.Claim(pending.Command.JobId,0,pending.Capability.WorkerId,Now);return true;}
            catch(Exception e) when(IsRefusal(e)){return false;}
        }
        var a=Task.Run(()=>Try(one,first));var c=Task.Run(()=>Try(two,second));gate.SetResult();
        Assert.Single(await Task.WhenAll(a,c),x=>x);
        var reopened=db.Open();
        Assert.Equal("candidate-completed",reopened.Get(b.Command.JobId).State.Status);
        var statuses=new[]{reopened.Get(first.Command.JobId).State.Status,reopened.Get(second.Command.JobId).State.Status};
        Assert.Single(statuses,s=>s=="running");Assert.Single(statuses,s=>s=="queued");
    }

    [Fact]
    public async Task SameLiveStoreSerializesProgressCommitAndAuditedPolling()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var binding=AdmitClaim(db.Store,Fixture(key));
        var store=db.Store;var job=binding.Command.JobId;var maximum=binding.Command.SourceReview.Review.Source.Observation.Bytes;
        const int samples=20;
        using var barrier=new Barrier(3);
        Task Read()=>Task.Factory.StartNew(()=>{
            for(int i=1;i<=samples;i++)
            {
                Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(15)));
                var row=Assert.Single(store.ListReviews());
                Assert.Equal(job,row.Command.JobId);
                Assert.Equal("running",row.Snapshot.State.Status);
                Assert.InRange(row.Snapshot.Progress?.Sequence??0,i-1,i);
                Assert.Null(row.Snapshot.CompletedCandidate);
                Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(15)));
            }
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        var writer=Task.Factory.StartNew(()=>{
            for(int i=1;i<=samples;i++)
            {
                Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(15)));
                var row=store.ReportProgress(job,binding.ClaimId,binding.Capability.WorkerId,
                    i==1?new(i,"hashing-source",0,maximum,0,11):new(i,"encoding",i,maximum,4,11,i,48),Now.AddSeconds(i));
                Assert.Equal(i,row.Progress!.Sequence);
                Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(15)));
            }
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        await Task.WhenAll(writer,Read(),Read());
        var final=db.Open().Get(job);
        Assert.Equal(samples,final.Progress!.Sequence);
        Assert.Equal("running",final.State.Status);
        Assert.Null(final.CompletedCandidate);
        Assert.False(File.Exists(db.Witness+".next"));
    }

    [Fact]
    public async Task ActualCandidateStateRoutePollsWhileSameDurableStoreCommitsProgress()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var binding=AdmitClaim(db.Store,Fixture(key));var store=db.Store;
        var job=binding.Command.JobId;var maximum=binding.Command.SourceReview.Review.Source.Observation.Bytes;
        var builder=WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
        await using var app=builder.Build();
        // Use the actual candidate endpoint/read model against real witnessed
        // state. No native process, media or credentials in this test.
        app.MapCandidateQueueFixture(new CandidateQueueFixture(store));
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await app.StartAsync(timeout.Token);
        try
        {
            using var client=new HttpClient(new HttpClientHandler{UseProxy=false});
            var baseAddress=app.Urls.Single();
            client.BaseAddress=new Uri(baseAddress);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Origin",baseAddress);
            var initial=await client.GetAsync("/api/native-candidates",timeout.Token);
            Assert.Equal(HttpStatusCode.OK,initial.StatusCode);
            const int observations=16;
            using var barrier=new Barrier(2);
            var writer=Task.Factory.StartNew(()=>{
                for(int i=1;i<=observations;i++)
                {
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10)));
                    store.ReportProgress(job,binding.ClaimId,binding.Capability.WorkerId,
                        i==1?new(i,"hashing-source",0,maximum,0,11):new(i,"encoding",i,maximum,4,11,i,48),Now.AddSeconds(i));
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10)));
                }
            },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            var reader=Task.Run(async()=>{
                for(int i=1;i<=observations;i++)
                {
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10)));
                    using var response=await client.GetAsync("/api/native-candidates",timeout.Token);
                    Assert.Equal(HttpStatusCode.OK,response.StatusCode);
                    using var doc=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
                    var entry=Assert.Single(doc.RootElement.GetProperty("jobs").EnumerateArray());
                    Assert.Equal(job,entry.GetProperty("jobId").GetString());
                    var progress=entry.GetProperty("snapshot").GetProperty("progress");
                    Assert.InRange(progress.ValueKind==JsonValueKind.Null?0:progress.GetProperty("sequence").GetInt64(),i-1,i);
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10)));
                }
            },timeout.Token);
            await Task.WhenAll(writer,reader);
            File.WriteAllText(db.Witness+".next","invented torn transition");
            using var refused=await client.GetAsync("/api/native-candidates",timeout.Token);
            Assert.Equal(HttpStatusCode.Conflict,refused.StatusCode);
            Assert.Equal("{\"category\":\"terminal-witness-integrity-refused\"}",await refused.Content.ReadAsStringAsync(timeout.Token));
        }
        finally{await app.StopAsync();}
    }

    [Fact]
    public void ForeignWitnessLockAndTornNextStillRefuseWithoutRepair()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var binding=AdmitClaim(db.Store,Fixture(key));
        // An independently opened sidecar lock is not a same-store operation.
        // It still fails immediately rather than bypassing cross-process exclusion.
        using(var foreign=new FileStream(db.Witness+".lock",FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            Refuse(()=>db.Store.ListReviews());
        Assert.Equal(binding.Command.JobId,Assert.Single(db.Store.ListReviews()).Command.JobId);
        File.WriteAllText(db.Witness+".next","invented torn transition");
        Refuse(()=>db.Store.ListReviews());
        Refuse(()=>db.Open());
        Assert.Equal("invented torn transition",File.ReadAllText(db.Witness+".next"));
    }

    [Fact]
    public void SignedNormalizedDtsClaimsCannotReleaseSlotBeforeNativeFinalPathQualification()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var prepared=Prepare(db.Store,Fixture(key,dts:true),key);var b=prepared.Binding;
        Refuse(()=>db.Store.AcceptTerminalReceipt(SignedJson(prepared.Payload,key),b.ClaimRevision,Now));
        Assert.Null(db.Open().Get(b.Command.JobId).CompletedCandidate);
        var next=Fixture(key,2).Challenge.Binding;
        db.Store.Admit(next.Command,next.Capability,next.Grant,next.Approval,Now);
        Refuse(()=>db.Store.Claim(next.Command.JobId,0,next.Capability.WorkerId,Now));
    }

    [Fact]
    public void ReplacingDatabaseWithEarlierCopyWithoutAdminWitnessFailsClosed()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var prepared=Prepare(db.Store,Fixture(key),key);var b=prepared.Binding;
        File.Copy(db.Pathname,db.Rollback);
        var result=db.Store.AcceptTerminalReceipt(SignedJson(prepared.Payload,key),b.ClaimRevision,Now);
        Assert.NotNull(result.CompletedCandidate);
        var witness=File.ReadAllBytes(db.Witness);
        File.Copy(db.Rollback,db.Pathname,true);
        Refuse(()=>db.Open());
        Refuse(()=>db.Store.Get(b.Command.JobId));
        Assert.Equal(witness,File.ReadAllBytes(db.Witness));
    }

    [Fact]
    public void TamperedRawDatabaseAndMissingAdminWitnessCannotBeAdoptedOrRepaired()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var prepared=Prepare(db.Store,Fixture(key),key);var b=prepared.Binding;
        db.Store.AcceptTerminalReceipt(SignedJson(prepared.Payload,key),b.ClaimRevision,Now);
        var witness=File.ReadAllBytes(db.Witness);
        db.Corrupt("UPDATE jobs SET snapshot_json='{}';");
        Refuse(()=>db.Open());
        Refuse(()=>db.Store.Get(b.Command.JobId));
        Assert.Equal(witness,File.ReadAllBytes(db.Witness));
        File.Delete(db.Witness);
        Refuse(()=>db.Open());
        Assert.False(File.Exists(db.Witness));
    }
    [Fact]
    public void MissingWitnessOnOtherwiseValidDatabaseIsNotRecreated()
    {
        using var db=new TempDb();
        var saved=File.ReadAllBytes(db.Pathname);
        File.Delete(db.Witness);
        Refuse(()=>db.Open());
        Assert.False(File.Exists(db.Witness));
        Assert.Equal(saved,File.ReadAllBytes(db.Pathname));
        Refuse(()=>NativeCandidateQueueStore.Open(db.Pathname,db.Store.InstanceId));
    }

    // Virtual-clock only. This structural receipt demonstrates bounded
    // authorization/contact handling, not a native encode or decode.
    private static readonly string[] ReproofPhases = ["receipt-hash-before","preflight-inventory","preflight-frames",
        "preflight-packets","verify-inventory","verify-frames","verify-packets","verify-decode","verify-hashes","receipt-hash-after"];

    private static NativeReceiptPayload LongFixture(ECDsa key,bool directSource=false)
    {
        var original=Fixture(key,directSource:directSource);var b=original.Challenge.Binding;
        var grant=b.Grant with {IssuedUtc=Now,ExpiresUtc=Now.AddHours(24)};
        var approval=b.Approval with {IssuedUtc=Now,ExpiresUtc=grant.ExpiresUtc,GrantSha256=D(grant)};
        b=b with {Grant=grant,Approval=approval,ExpiresUtc=approval.ExpiresUtc,ClaimedUtc=Now};
        return original with {Challenge=original.Challenge with {Binding=b,IssuedUtc=Now,ExpiresUtc=Now.AddHours(12),
            ReceiptLifetimePolicy=NativeReceiptVerificationContract.LongLifetimePolicy,InstallationTree=new string('c',40)},Proposal=original.Proposal with {
                GrantSha256=D(grant),ApprovalSha256=D(approval)}};
    }

    private static (NativeCandidateTerminalPairing Pairing,NativeCandidateResultBinding Binding,
        NativeCandidateTerminalAuthorization Authorization,NativeReceiptPayload Payload) PrepareLong(
        NativeCandidateQueueStore store,ECDsa key,bool directSource=false)
    {
        var p=LongFixture(key,directSource);
        var pairing=Pairing(store,p,key) with {IssuedUtc=Now,ExpiresUtc=Now.AddHours(24)};
        store.ProvisionTerminalPairing(pairing,D(pairing),Now);
        var b=AdmitClaim(store,p);
        store.ReportProgress(b.Command.JobId,b.ClaimId,b.Capability.WorkerId,new(1,"hashing-source",0,10000,0,11),Now);
        store.ReportProgress(b.Command.JobId,b.ClaimId,b.Capability.WorkerId,new(2,"candidate-ready",8000,10000,11,11),Now);
        var auth=Authorization(pairing,b,p) with {ExpiresUtc=Now.AddHours(12),
            ReceiptLifetimePolicy=NativeReceiptVerificationContract.LongLifetimePolicy};
        var challenge=store.AuthorizeTerminalReceipt(auth,D(auth),Now);
        return (pairing,b,auth,ForChallenge(p,challenge));
    }

    private static DispatchHeartbeat Heartbeat(NativeReceiptChallenge challenge,long sequence,string phase)=>
        new(challenge.Binding.ClaimId,D(challenge.Binding.Command),phase,challenge.SessionId,sequence);

    [Fact]
    public void ReceiptLifetimePolicyIsExplicitCappedAndDoesNotChangeLegacyDefaultDigest()
    {
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var legacy=Fixture(key).Challenge;
        Assert.DoesNotContain("receiptLifetimePolicy",Json(legacy));
        Assert.Equal(D(legacy),D(legacy with {ReceiptLifetimePolicy=null}));
        NativeReceiptRoundtrip.ValidateChallenge(legacy,Now);
        Refuse(()=>NativeReceiptRoundtrip.ValidateChallenge(legacy with {ExpiresUtc=Now.AddMinutes(6)},Now));
        var longChallenge=LongFixture(key).Challenge;
        Assert.Equal(NativeReceiptVerificationContract.LongLifetimePolicy,longChallenge.ReceiptLifetimePolicy);
        Assert.NotEqual(D(longChallenge),D(longChallenge with {ReceiptLifetimePolicy=null}));
        NativeReceiptRoundtrip.ValidateChallenge(longChallenge,Now.AddHours(12).AddTicks(-1));
        foreach(var invalid in new[]{longChallenge with {ReceiptLifetimePolicy=null},
            longChallenge with {ReceiptLifetimePolicy="invented-unbounded-policy"},
            longChallenge with {InstallationTree=null},
            longChallenge with {ExpiresUtc=longChallenge.ExpiresUtc.AddTicks(1)},
            longChallenge with {IssuedUtc=Now.AddHours(1)}})
            Refuse(()=>NativeReceiptRoundtrip.ValidateChallenge(invalid,Now));
        Refuse(()=>NativeReceiptRoundtrip.ValidateChallenge(longChallenge,longChallenge.ExpiresUtc));
    }

    [Fact]
    public void LongAuthorityRequiresActualReadyCandidateAndExplicitExactApprovedBound()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p=LongFixture(key);
        var pairing=Pairing(db.Store,p,key) with {IssuedUtc=Now,ExpiresUtc=Now.AddHours(24)};
        db.Store.ProvisionTerminalPairing(pairing,D(pairing),Now);
        var b=AdmitClaim(db.Store,p);var job=b.Command.JobId;
        var auth=Authorization(pairing,b,p) with {ExpiresUtc=Now.AddHours(12),ReceiptLifetimePolicy=NativeReceiptVerificationContract.LongLifetimePolicy};
        var before=db.Store.Get(job);
        Refuse(()=>db.Store.AuthorizeTerminalReceipt(auth,D(auth),Now));
        Assert.Equal(Json(before),Json(db.Store.Get(job)));
        db.Store.ReportProgress(job,b.ClaimId,b.Capability.WorkerId,new(1,"hashing-source",0,10000,0,11),Now);
        var ready=db.Store.ReportProgress(job,b.ClaimId,b.Capability.WorkerId,new(2,"candidate-ready",8000,10000,11,11),Now);
        foreach(var wrong in new[]{auth with {ReceiptLifetimePolicy=null},auth with {ReceiptLifetimePolicy="invented-policy"},
            auth with {ExpiresUtc=auth.ExpiresUtc.AddTicks(1)}})
            Refuse(()=>db.Store.AuthorizeTerminalReceipt(wrong,D(wrong),Now));
        Refuse(()=>db.Store.AuthorizeTerminalReceipt(auth,H('f'),Now));
        Assert.Equal(Json(ready),Json(db.Store.Get(job)));
        var exact=db.Store.AuthorizeTerminalReceipt(auth,D(auth),Now);
        Assert.Equal(auth.ExpiresUtc,exact.ExpiresUtc);
        Assert.Equal(auth.ReceiptLifetimePolicy,exact.ReceiptLifetimePolicy);
        Assert.Null(db.Store.Get(job).CompletedCandidate);
    }

    [Fact]
    public void BoundedFullTitleReproofHeartbeatPersistsVirtualTwelveHourProgressWithoutRenewalOrCompletion()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var prepared=PrepareLong(db.Store,key);var c=prepared.Payload.Challenge;var b=prepared.Binding;
        var job=b.Command.JobId;var before=db.Store.Get(job);
        Assert.Equal("candidate-ready",before.Progress!.Phase);Assert.Null(before.ReceiptVerification);
        Assert.Equal(Now.AddHours(12),c.ExpiresUtc);
        Assert.Equal(NativeReceiptVerificationContract.LongLifetimePolicy,c.ReceiptLifetimePolicy);
        Refuse(()=>db.Store.AuthorizeTerminalReceipt(prepared.Authorization,D(prepared.Authorization),Now));
        // Existing immutable expiration remains fixed. A later authorization
        // attempt cannot issue a second nonce, even under an exact new digest.
        var renewed=prepared.Authorization with {AuthorizationId=Id(),IssuedUtc=Now.AddMinutes(1),ExpiresUtc=Now.AddHours(12).AddMinutes(1)};
        Refuse(()=>db.Store.AuthorizeTerminalReceipt(renewed,D(renewed),Now.AddMinutes(1)));
        long sequence=0;var at=Now;
        // All phases are observed in order; a long decode phase reports the
        // same truthful phase while its virtual clock advances. No wall sleeps.
        foreach(var phase in ReproofPhases.Take(8))
        {
            at=at.AddSeconds(1);
            before=db.Store.ReportReceiptVerification(c,Heartbeat(c,++sequence,phase),at);
            Assert.Equal("running",before.State.Status);Assert.Null(before.CompletedCandidate);
            Assert.Equal(at,before.LastContactUtc);
        }
        while(at.AddMinutes(4)<c.ExpiresUtc.AddMinutes(-2))
        {
            at=at.AddMinutes(4);
            before=db.Store.ReportReceiptVerification(c,Heartbeat(c,++sequence,"verify-decode"),at);
            Assert.Equal(at,before.LastContactUtc);Assert.Null(before.CompletedCandidate);
        }
        foreach(var phase in ReproofPhases.Skip(8))
        {
            at=at.AddSeconds(1);
            before=db.Store.ReportReceiptVerification(c,Heartbeat(c,++sequence,phase),at);
        }
        Assert.Equal("running",before.State.Status);Assert.Null(before.CompletedCandidate);Assert.Null(before.QuarantinedResult);
        Assert.Equal(at,before.LastContactUtc);Assert.Equal("candidate-ready",before.Progress!.Phase);
        var verification=Assert.IsType<NativeReceiptVerificationState>(before.ReceiptVerification);
        Assert.Equal(c.SessionId,verification.SessionId);Assert.Equal(sequence,verification.Sequence);
        Assert.Equal("receipt-hash-after",verification.Phase);Assert.Equal(at,verification.ObservedUtc);
        Assert.Equal(c.ExpiresUtc,verification.ExpiresUtc);
        Assert.Equal(Json(before),Json(db.Open().Get(job)));
        var signed=SignedJson(prepared.Payload,key);
        var after=db.Store.AcceptTerminalReceipt(signed,before.State.Revision,at.AddSeconds(1));
        Assert.Equal("candidate-completed",after.State.Status);Assert.NotNull(after.CompletedCandidate);
        Assert.False(after.CompletedCandidate!.ArchiveEligible);Assert.False(after.CompletedCandidate.Executable);
        Assert.Equal(Json(after),Json(db.Open().Get(job)));
        Refuse(()=>db.Store.ReportReceiptVerification(c,Heartbeat(c,sequence+1,"receipt-hash-after"),at.AddSeconds(2)));
        Refuse(()=>db.Store.AcceptTerminalReceipt(signed,after.State.Revision,at.AddSeconds(2)));
    }

    [Fact]
    public void WrongHeartbeatBindingSequenceAndPhaseRefuseWithoutChangingDurableContact()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p=PrepareLong(db.Store,key);var c=p.Payload.Challenge;var job=p.Binding.Command.JobId;
        var before=db.Store.Get(job);var valid=Heartbeat(c,1,"receipt-hash-before");
        foreach(var bad in new[]{valid with {ClaimId=Id()},valid with {CommandSha256=H('e')},
            valid with {ReceiptSessionId=Id()},valid with {ReceiptSessionId=null},valid with {Sequence=null},
            valid with {Sequence=0},valid with {Sequence=2},valid with {Phase="verify-decode"},
            valid with {Phase="invented-phase"}})
            Refuse(()=>db.Store.ReportReceiptVerification(c,bad,Now.AddSeconds(1)));
        Refuse(()=>db.Store.ReportReceiptVerification(c with {Nonce=H('e')},valid,Now.AddSeconds(1)));
        Refuse(()=>db.Store.ReportReceiptVerification(c with {ExpiresUtc=c.ExpiresUtc.AddSeconds(1)},valid,Now.AddSeconds(1)));
        Assert.Equal(Json(before),Json(db.Open().Get(job)));
        var first=db.Store.ReportReceiptVerification(c,valid,Now.AddSeconds(1));
        Assert.Equal("running",first.State.Status);Assert.Equal(before.State.Revision+1,first.State.Revision);
        Assert.Equal(Now.AddSeconds(1),first.LastContactUtc);
        var next=Heartbeat(c,2,"preflight-inventory");
        Refuse(()=>db.Store.ReportReceiptVerification(c,valid,Now.AddSeconds(2))); // replay
        Refuse(()=>db.Store.ReportReceiptVerification(c,next with {Sequence=3},Now.AddSeconds(2)));
        Refuse(()=>db.Store.ReportReceiptVerification(c,next with {Phase="preflight-packets"},Now.AddSeconds(2)));
        Refuse(()=>db.Store.ReportReceiptVerification(c,next,Now)); // contact clock regression
        Assert.Equal(Json(first),Json(db.Open().Get(job)));
        var second=db.Store.ReportReceiptVerification(c,next,Now.AddSeconds(3));
        Refuse(()=>db.Store.ReportReceiptVerification(c,Heartbeat(c,3,"receipt-hash-before"),Now.AddSeconds(4)));
        Assert.Equal(Json(second),Json(db.Open().Get(job)));
    }

    [Theory]
    [InlineData("no-final-phase")]
    [InlineData("stale-final-contact")]
    public void ValidSignedLongReceiptAloneCannotReplaceRequiredFreshFinalReproofHeartbeat(string reason)
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p=PrepareLong(db.Store,key);var c=p.Payload.Challenge;var job=p.Binding.Command.JobId;
        var at=Now;long sequence=0;
        var phases=reason=="no-final-phase"?ReproofPhases[..^1]:ReproofPhases;
        foreach(var phase in phases)
        {
            at=at.AddSeconds(1);db.Store.ReportReceiptVerification(c,Heartbeat(c,++sequence,phase),at);
        }
        var before=db.Store.Get(job);var signed=SignedJson(p.Payload,key);
        Refuse(()=>db.Store.AcceptTerminalReceipt(signed,before.State.Revision,
            reason=="stale-final-contact"?at.AddMinutes(5):at.AddSeconds(1)));
        var after=db.Open().Get(job);
        Assert.Equal("running",after.State.Status);Assert.Null(after.CompletedCandidate);Assert.Null(after.QuarantinedResult);
        Assert.Equal(Json(before),Json(after));
        // A refused authenticated receipt is never a retry/renewal authority.
        Refuse(()=>db.Store.AcceptTerminalReceipt(signed,after.State.Revision,at.AddSeconds(1)));
        // Even though refusal rolls back the durable nonce consumption, the
        // valid signed attempt consumed the live session. A subsequent
        // otherwise-valid heartbeat must not refresh contact or revision.
        Refuse(()=>db.Store.ReportReceiptVerification(c,Heartbeat(c,sequence+1,"receipt-hash-after"),at.AddSeconds(1)));
        Assert.Equal(Json(after),Json(db.Open().Get(job)));
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("expired")]
    [InlineData("cancel")]
    [InlineData("restart")]
    public void LongReproofHeartbeatCannotResurrectIneligibleOrRestartedClaim(string reason)
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p=PrepareLong(db.Store,key);var c=p.Payload.Challenge;var b=p.Binding;var job=b.Command.JobId;
        var at=Now.AddSeconds(1);var first=db.Store.ReportReceiptVerification(c,Heartbeat(c,1,"receipt-hash-before"),at);
        var target=db.Store;var now=at.AddSeconds(1);
        switch(reason)
        {
            case "revoked": db.Store.RevokeApproval(b.Approval.ApprovalId,now);break;
            case "expired": now=c.ExpiresUtc;break;
            case "cancel": db.Store.Control(job,first.State.Revision,"cancel",now);break;
            case "restart": target=db.Open();break;
            default:throw new Exception("Unknown invented test disposition.");
        }
        var before=db.Open().Get(job);
        Refuse(()=>target.ReportReceiptVerification(c,Heartbeat(c,2,"preflight-inventory"),now));
        Refuse(()=>target.AcceptTerminalReceipt(SignedJson(p.Payload,key),before.State.Revision,now));
        var after=db.Open().Get(job);Assert.Equal(Json(before),Json(after));
        Assert.Null(after.CompletedCandidate);Assert.Null(after.QuarantinedResult);
    }

    [Fact]
    public void ReceiptHeartbeatProtocolBoundsThirtySecondCadenceAndExactSequenceWithoutAnyStoreWrites()
    {
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var challenge=LongFixture(key).Challenge;
        DispatchHeartbeat? prior=null;long sequence=0;
        // Twelve hours at a virtual 30-second cadence, plus actual phase
        // transitions, fits the explicit hard report bound.
        foreach(var phase in ReproofPhases.Take(8))
        {
            var current=Heartbeat(challenge,++sequence,phase);
            NativeReceiptVerificationContract.Validate(current,prior,challenge);prior=current;
        }
        for(int i=0;i<1440;i++)
        {
            var current=Heartbeat(challenge,++sequence,"verify-decode");
            NativeReceiptVerificationContract.Validate(current,prior,challenge);prior=current;
        }
        foreach(var phase in ReproofPhases.Skip(8))
        {
            var current=Heartbeat(challenge,++sequence,phase);
            NativeReceiptVerificationContract.Validate(current,prior,challenge);prior=current;
        }
        Assert.True(sequence<NativeReceiptVerificationContract.MaximumReports);
        var last=Heartbeat(challenge,NativeReceiptVerificationContract.MaximumReports,"receipt-hash-after");
        NativeReceiptVerificationContract.Validate(last,last with {Sequence=last.Sequence-1},challenge);
        Refuse(()=>NativeReceiptVerificationContract.Validate(last with {Sequence=last.Sequence+1},last,challenge));
        Refuse(()=>NativeReceiptVerificationContract.Validate(last with {Sequence=last.Sequence-1},last,challenge));
    }

    [Fact]
    public void DefaultChallengeDoesNotAcceptHeartbeatBeforeCandidateReadyAndIncompleteObservedPhaseStillRefusesReceipt()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p=Prepare(db.Store,Fixture(key),key);var c=p.Payload.Challenge;var b=p.Binding;var job=b.Command.JobId;
        Assert.Null(c.ReceiptLifetimePolicy);Assert.DoesNotContain("receiptLifetimePolicy",Json(p.Authorization));
        var first=Heartbeat(c,1,"receipt-hash-before");
        Refuse(()=>db.Store.ReportReceiptVerification(c,first,Now));
        Assert.Null(db.Store.Get(job).ReceiptVerification);
        db.Store.ReportProgress(job,b.ClaimId,b.Capability.WorkerId,new(1,"hashing-source",0,10000,0,11),Now);
        db.Store.ReportProgress(job,b.ClaimId,b.Capability.WorkerId,new(2,"candidate-ready",8000,10000,11,11),Now);
        var observed=db.Store.ReportReceiptVerification(c,first,Now.AddSeconds(1));
        Assert.NotNull(observed.ReceiptVerification);
        Refuse(()=>db.Store.AcceptTerminalReceipt(SignedJson(p.Payload,key),observed.State.Revision,Now.AddSeconds(2)));
        Assert.Equal("running",db.Store.Get(job).State.Status);Assert.Null(db.Store.Get(job).CompletedCandidate);
    }

    [Fact]
    public void HeartbeatCannotRenewStaleContactAtExactFiveMinuteBoundary()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p=PrepareLong(db.Store,key);var c=p.Payload.Challenge;var job=p.Binding.Command.JobId;
        var first=db.Store.ReportReceiptVerification(c,Heartbeat(c,1,"receipt-hash-before"),Now.AddSeconds(1));
        var second=Heartbeat(c,2,"preflight-inventory");
        Refuse(()=>db.Store.ReportReceiptVerification(c,second,Now.AddSeconds(1).AddMinutes(5)));
        Assert.Equal(Json(first),Json(db.Open().Get(job)));
    }

    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle ControllerPinProbe(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);

    // Not an encode qualification: a real SQLite queue, witness atomic
    // replacements, authenticated synthetic terminal receipt and physical
    // NTFS pins are exercised through exact production store entry points.
    // A/B captures what Windows actually does; strict baseline success is
    // valid evidence, not a manufactured regression.
    [Fact]
    public void WindowsMutableControllerPinPermitsDurableWitnessTransitionsButDeniesLeafRenames()
    {
        string? Run(bool? mutable)
        {
            string parent=Path.Combine(Path.GetTempPath(),ManagedCandidateAppPlanContract.FullTitleParentPrefix+Id());
            Directory.CreateDirectory(parent);
            Directory.CreateDirectory(Path.Combine(parent,"controller-state"));
            Directory.CreateDirectory(Path.Combine(parent,"admin-witness"));
            string path=Path.Combine(parent,"controller-state","queue.sqlite"),witness=Path.Combine(parent,"admin-witness","witness.json");
            string phase="create-and-admit";
            try
            {
                using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var store=NativeCandidateQueueStore.CreateTerminalQualification(path,witness);
                var p=LongFixture(key);var b=p.Challenge.Binding;var command=b.Command;
                var queued=store.Admit(command,b.Capability,b.Grant,b.Approval,Now);
                Assert.Equal("queued",queued.State.Status);
                using var pins=mutable is null?null:new RecoveryPinnedNamespace();
                RecoveryPinnedNamespace.DirectoryPin[] leaves=[];
                if(pins is not null)
                {
                    var parentPin=pins.PinDirectory(parent);
                    var controller=mutable==true?pins.PinMutableControllerLeaf(parentPin,"controller-state"):pins.PinDirectory(Path.Combine(parent,"controller-state"));
                    var admin=mutable==true?pins.PinMutableControllerLeaf(parentPin,"admin-witness"):pins.PinDirectory(Path.Combine(parent,"admin-witness"));
                    leaves=[controller,admin];
                    Assert.NotEqual(controller.Id,admin.Id);
                    Assert.Equal(parentPin.Physical.TrimEnd('\\')+"\\controller-state",controller.Physical);
                    Assert.Equal(parentPin.Physical.TrimEnd('\\')+"\\admin-witness",admin.Physical);
                    // The diagnostic isolates the actual directory sharing mode
                    // (not a claim that child SQLite I/O must fail in strict mode).
                    foreach(var leaf in leaves)
                    {
                        using var directoryWriter=ControllerPinProbe(leaf.Lexical,2,3,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
                        int error=directoryWriter.IsInvalid?Marshal.GetLastWin32Error():0;
                        output.WriteLine($"{(mutable==true?"mutable":"strict")} direct leaf FILE_ADD_FILE open: Win32={error}");
                        if(mutable==true)
                        {
                            Assert.False(directoryWriter.IsInvalid);
                            pins?.AssertAll(); // periodic revalidation must use the same share policy while the writer is open
                        }
                        // Strict baseline is diagnostic, not an assertion of
                        // undocumented filesystem behavior; proceed to actual
                        // witnessed writes even if this direct probe succeeds.
                    }
                    // Verify leaf names cannot be removed or replaced and no
                    // normal PinDirectory consumer can traverse mutable storage.
                    foreach(var leaf in leaves)
                    {
                        var moved=leaf.Lexical+"-substitution";
                        var error=Record.Exception(()=>Directory.Move(leaf.Lexical,moved));
                        Assert.True(error is IOException or UnauthorizedAccessException,"Pinned leaf directory rename was not refused.");
                        Assert.True(Directory.Exists(leaf.Lexical));Assert.False(Directory.Exists(moved));
                        if(mutable==true)Assert.Throws<IOException>(()=>pins!.PinDirectory(leaf.Lexical));
                    }
                    if(mutable==true)
                    {
                        Assert.Throws<IOException>(()=>pins!.PinMutableControllerLeaf(parentPin,"invocation"));
                        Assert.Throws<IOException>(()=>pins!.PinMutableControllerLeaf(parentPin,"controller-state"));
                    }
                    pins?.AssertAll();
                }
                phase="claim";
                var claim=store.Claim(command.JobId,queued.State.Revision,b.Capability.WorkerId,Now);
                b=b with{QueueInstanceId=store.InstanceId,ClaimId=claim.ClaimId,ClaimRevision=claim.Revision,ClaimedUtc=claim.ClaimedUtc,ExpiresUtc=claim.ExpiresUtc};
                pins?.AssertAll();
                phase="pairing";
                var pairing=Pairing(store,p,key) with{IssuedUtc=Now,ExpiresUtc=Now.AddHours(24)};
                store.ProvisionTerminalPairing(pairing,D(pairing),Now);
                phase="progress";
                store.ReportProgress(command.JobId,claim.ClaimId,claim.WorkerId,new(1,"hashing-source",0,10000,0,11),Now);
                store.ReportProgress(command.JobId,claim.ClaimId,claim.WorkerId,new(2,"encoding",1000,10000,4,11,24,48,24,1),Now);
                store.ReportProgress(command.JobId,claim.ClaimId,claim.WorkerId,new(3,"candidate-ready",8000,10000,11,11),Now);
                pins?.AssertAll();
                phase="challenge";
                var auth=Authorization(pairing,b,p) with{ExpiresUtc=Now.AddHours(12),ReceiptLifetimePolicy=NativeReceiptVerificationContract.LongLifetimePolicy};
                var challenge=store.AuthorizeTerminalReceipt(auth,D(auth),Now);
                var payload=ForChallenge(p,challenge);long seq=0;var at=Now;long revision=0;
                phase="receipt-reproof";
                foreach(var current in ReproofPhases)
                {
                    at=at.AddSeconds(1);revision=store.ReportReceiptVerification(challenge,Heartbeat(challenge,++seq,current),at).State.Revision;
                    pins?.AssertAll();
                }
                phase="terminal-acceptance";
                var accepted=store.AcceptTerminalReceipt(SignedJson(payload,key),revision,at.AddSeconds(1));
                Assert.Equal("candidate-completed",accepted.State.Status);Assert.NotNull(accepted.CompletedCandidate);
                phase="durable-reopen";
                var reopened=NativeCandidateQueueStore.OpenTerminalQualification(path,store.InstanceId,witness);
                Assert.Equal(Json(accepted),Json(reopened.Get(command.JobId)));
                Assert.False(File.Exists(witness+".next"));Assert.False(File.Exists(path+"-journal"));
                foreach(var leaf in leaves)
                {
                    var error=Record.Exception(()=>Directory.Move(leaf.Lexical,leaf.Lexical+"-substitution"));
                    Assert.True(error is IOException or UnauthorizedAccessException,"Terminal-state leaf directory rename was not refused.");
                }
                pins?.AssertAll(rehash:true);
                output.WriteLine($"{(mutable is null?"no native pin":mutable==true?"mutable":"strict")} real witnessed queue claim, progress, receipt acceptance and reopen passed");
                return null;
            }
            catch(Exception error)when(mutable==false&&error is IOException or UnauthorizedAccessException or SqliteException)
            {
                string evidence=$"strict baseline {phase} refused: {error.GetType().Name}, HResult={error.HResult}, {error.Message}";
                output.WriteLine(evidence);
                return evidence;
            }
            finally{Directory.Delete(parent,true);}
        }
        if(!OperatingSystem.IsWindows())
        {
            // Validate exactly the same store/receipt sequence without NTFS
            // handles on Linux. This is not Windows sharing evidence.
            Assert.Null(Run(null));
            output.WriteLine("Cross-platform witnessed fixture validated; native Windows A/B not executed.");
            return;
        }
        string? baseline=Run(false);
        Assert.Null(Run(true));
        output.WriteLine(baseline is null?"A/B: strict directory sharing did not prevent these actual witnessed writes.":"A/B: strict baseline refused; mutable exact leaves passed.");
    }

    // These structural receipts exercise real persisted cryptographic history,
    // not actual native media verification or permission to promote files.
    [Fact]
    public void StoppedEvidenceReaderReturnsExactHistoricalReceiptWithoutChangingAnyBytes()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var prepared=Prepare(db.Store,Fixture(key),key);var b=prepared.Binding;
        var signed=SignedJson(prepared.Payload,key);
        var completed=db.Store.AcceptTerminalReceipt(signed,b.ClaimRevision,Now).CompletedCandidate!;
        var request=new NativeCandidateTerminalEvidenceReview(db.Store.InstanceId,b.Command.JobId,D(b.Command),Raw(signed));
        var paths=new[]{db.Pathname,db.Witness,db.Witness+".lock"};
        var before=paths.Select(File.ReadAllBytes).ToArray();
        var beforeNames=paths.SelectMany(p=>Directory.GetFiles(Path.GetDirectoryName(p)!)).Distinct().Order().ToArray();
        var proof=NativeCandidateQueueStore.ReadCompletedTerminalEvidence(db.Pathname,db.Witness,request);
        Assert.Equal("native-candidate-terminal-readonly-evidence-v1",proof.Algorithm);
        Assert.Equal(request.QueueInstanceId,proof.QueueInstanceId);Assert.True(proof.WitnessGeneration>0);
        Assert.Equal(D(b.Command),D(proof.Command));Assert.Equal(completed,proof.Completed);
        Assert.Equal(signed,proof.SignedReceiptJson);Assert.False(proof.PromotionAuthorized);
        Assert.False(proof.Completed.ArchiveEligible);Assert.False(proof.Completed.Executable);
        Assert.Equal(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),proof.PairedPublicKeySpki);
        var receipt=JsonSerializer.Deserialize<NativeSignedReceipt>(proof.SignedReceiptJson,ExecutionContract.Json)!;
        NativeReceiptRoundtrip.Verify(receipt,prepared.Payload.Challenge,Convert.FromBase64String(proof.PairedPublicKeySpki),completed.AcceptedUtc);
        var repeated=NativeCandidateQueueStore.ReadCompletedTerminalEvidence(db.Pathname,db.Witness,request);
        Assert.Equal(Json(proof),Json(repeated));
        foreach(var wrong in new[]{request with {QueueInstanceId=Id()},request with {JobId=Id()},
            request with {CommandSha256=H('e')},request with {SignedReceiptSha256=H('e')},request with {SignedReceiptSha256=H('0')}})
            Refuse(()=>NativeCandidateQueueStore.ReadCompletedTerminalEvidence(db.Pathname,db.Witness,wrong));
        for(int i=0;i<paths.Length;i++)Assert.Equal(before[i],File.ReadAllBytes(paths[i]));
        Assert.Equal(beforeNames,paths.SelectMany(p=>Directory.GetFiles(Path.GetDirectoryName(p)!)).Distinct().Order().ToArray());
        Refuse(()=>db.Open().AcceptTerminalReceipt(signed,b.ClaimRevision,Now));
    }

    [Theory]
    [InlineData("active-lock")]
    [InlineData("missing-witness")]
    [InlineData("missing-lock")]
    [InlineData("pending-witness")]
    [InlineData("journal")]
    [InlineData("wal")]
    [InlineData("shm")]
    [InlineData("changed-receipt")]
    [InlineData("active-job")]
    [InlineData("queued-job")]
    [InlineData("witness-corrupt")]
    [InlineData("stale-db")]
    [InlineData("wal-mode")]
    public void StoppedEvidenceReaderFailsClosedWithoutRepairingIncompleteOrChangedHistory(string reason)
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var prepared=Prepare(db.Store,Fixture(key),key);var b=prepared.Binding;
        var signed=SignedJson(prepared.Payload,key);
        if(reason=="stale-db")File.Copy(db.Pathname,db.Rollback);
        db.Store.AcceptTerminalReceipt(signed,b.ClaimRevision,Now);
        var request=new NativeCandidateTerminalEvidenceReview(db.Store.InstanceId,b.Command.JobId,D(b.Command),Raw(signed));
        FileStream? held=null;
        try
        {
            switch(reason)
            {
                case "active-lock":held=new FileStream(db.Witness+".lock",FileMode.Open,FileAccess.ReadWrite,FileShare.None);break;
                case "missing-witness":File.Delete(db.Witness);break;
                case "missing-lock":File.Delete(db.Witness+".lock");break;
                case "pending-witness":File.WriteAllText(db.Witness+".next","invented-torn");break;
                case "journal":File.WriteAllText(db.Pathname+"-journal","invented-torn");break;
                case "wal":File.WriteAllText(db.Pathname+"-wal","invented-torn");break;
                case "shm":File.WriteAllText(db.Pathname+"-shm","invented-torn");break;
                case "changed-receipt":db.Corrupt("UPDATE terminal_receipts SET receipt_json='{}'");break;
                case "witness-corrupt":File.WriteAllText(db.Witness,"{}");break;
                case "stale-db":File.Copy(db.Rollback,db.Pathname,true);break;
                case "wal-mode":db.Corrupt("PRAGMA journal_mode=WAL;");break;
                case "queued-job":
                case "active-job":
                    var next=Fixture(key,2).Challenge.Binding;
                    db.Store.Admit(next.Command,next.Capability,next.Grant,next.Approval,Now);
                    if(reason=="active-job")db.Store.Claim(next.Command.JobId,0,next.Capability.WorkerId,Now);
                    break;
            }
            var names=new[]{Path.GetDirectoryName(db.Pathname)!,Path.GetDirectoryName(db.Witness)!}.SelectMany(Directory.GetFiles).Order().ToArray();
            var before=names.Where(p=>held is null||p!=db.Witness+".lock").ToDictionary(p=>p,File.ReadAllBytes);
            Refuse(()=>NativeCandidateQueueStore.ReadCompletedTerminalEvidence(db.Pathname,db.Witness,request));
            Assert.Equal(names,new[]{Path.GetDirectoryName(db.Pathname)!,Path.GetDirectoryName(db.Witness)!}.SelectMany(Directory.GetFiles).Order().ToArray());
            foreach(var pair in before)Assert.Equal(pair.Value,File.ReadAllBytes(pair.Key));
        }
        finally{held?.Dispose();}
    }

    [Fact]
    public void ReadOnlyEvidenceReaderAcceptsReadOnlyFileAttributesWithoutOpeningWriteHandles()
    {
        using var db=new TempDb();using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var prepared=Prepare(db.Store,Fixture(key),key);var b=prepared.Binding;
        var signed=SignedJson(prepared.Payload,key);
        db.Store.AcceptTerminalReceipt(signed,b.ClaimRevision,Now);
        var request=new NativeCandidateTerminalEvidenceReview(db.Store.InstanceId,b.Command.JobId,D(b.Command),Raw(signed));
        var paths=new[]{db.Pathname,db.Witness,db.Witness+".lock"};
        var original=paths.Select(File.GetAttributes).ToArray();
        try
        {
            for(int i=0;i<paths.Length;i++)File.SetAttributes(paths[i],original[i]|FileAttributes.ReadOnly);
            var bytes=paths.Select(File.ReadAllBytes).ToArray();
            var proof=NativeCandidateQueueStore.ReadCompletedTerminalEvidence(db.Pathname,db.Witness,request);
            Assert.Equal(signed,proof.SignedReceiptJson);
            for(int i=0;i<paths.Length;i++)
            {
                Assert.True(File.GetAttributes(paths[i]).HasFlag(FileAttributes.ReadOnly));
                Assert.Equal(bytes[i],File.ReadAllBytes(paths[i]));
            }
        }
        finally{for(int i=0;i<paths.Length;i++)File.SetAttributes(paths[i],original[i]);}
    }

    [Fact]
    public void CatalogPromotionRequiresExactHistoricalSignedStrictPlanAndSeparatePinnedPublisher()
    {
        using var db=new TempDb();using var worker=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var publisher=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var foreign=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var prepared=PrepareLong(db.Store,worker,directSource:true);
        var challenge=prepared.Payload.Challenge;var command=prepared.Binding.Command;
        long sequence=0;var at=Now;long revision=0;
        foreach(string phase in ReproofPhases)
        {
            at=at.AddSeconds(1);
            revision=db.Store.ReportReceiptVerification(challenge,Heartbeat(challenge,++sequence,phase),at).State.Revision;
        }
        var signed=SignedJson(prepared.Payload,worker);
        at=at.AddSeconds(1);
        var accepted=db.Store.AcceptTerminalReceipt(signed,revision,at).CompletedCandidate!;
        var evidence=NativeCandidateQueueStore.ReadCompletedTerminalEvidence(db.Pathname,db.Witness,
            new(db.Store.InstanceId,command.JobId,D(command),Raw(signed)));
        var source=command.SourceReview.Review.Source;
        var mappingPath=@"C:\Invented-Source";
        var root="review-"+DerivedMedia.Digest(mappingPath.ToUpperInvariant())[..24];
        var selection=new CatalogCandidateSelection(1,command.SourceReview.Review.SourceCopyId,
            command.SourceReview.Review.SourceAssetId,1,2,3,root,source.RelativePath,"source","observed",
            CatalogCandidateObservation.From(source.Observation),null,null,Id(),
            CatalogCandidateSelectionContract.RootMappingIdentity(root,"source",mappingPath),command.Profile,
            command.SourceReview.Review.OriginalLanguages,command.SourceReview.Review.Tracks,true,
            CatalogCandidateSelectionContract.ProofRequired,[]);
        var history=new CatalogPromotionHistory(1,evidence.QueueInstanceId,evidence.WitnessGeneration,
            evidence.WitnessStateSha256,H('a'),challenge.InvocationSha256,selection,D(selection),accepted.SignedReceiptSha256,
            evidence.SignedReceiptJson,evidence.PairedPublicKeySpki,accepted.AcceptedUtc);
        // Browser review identifiers are not authority. Only the signed
        // history already read from this settled witnessed queue may match.
        var reviewExport=new CatalogStagingReview(1,evidence.QueueInstanceId,command.JobId,D(command),
            accepted.SignedReceiptSha256,history.ApprovedCandidatePlanSha256,history.SelectionSha256);
        CatalogStagingReviewContract.MatchHistory(reviewExport,history);
        foreach(var wrong in new[]{reviewExport with{QueueInstanceId=Id()},reviewExport with{JobId=Id()},
            reviewExport with{CommandSha256=H('e')},reviewExport with{SignedReceiptSha256=H('e')},
            reviewExport with{ApprovedCandidatePlanSha256=H('e')},reviewExport with{CatalogSelectionSha256=H('e')}})
            Refuse(()=>CatalogStagingReviewContract.MatchHistory(wrong,history));
        string historySha=D(history),publisherKey=Convert.ToBase64String(publisher.ExportSubjectPublicKeyInfo());
        var rootMapping=CatalogCandidatePromotionContract.LibraryRootMapping("library-a",@"D:\Invented-Library");
        var plan=CatalogCandidatePromotionContract.Prepare(history,historySha,Id(),"library-a",rootMapping,publisherKey,at,at.AddHours(1));
        Assert.False(plan.ArchiveEligible);Assert.False(plan.Executable);Assert.True(plan.PreserveOriginal);Assert.True(plan.PreserveStaged);
        Assert.Equal(accepted.Candidate,plan.Staged);
        foreach(var bad in new[]{
            history with {WitnessGeneration=history.WitnessGeneration+1},
            history with {ApprovedCandidatePlanSha256=H('e')},
            history with {SignedReceiptJson=history.SignedReceiptJson+" "},
            history with {Selection=selection with {TitleRevision=25}},
            history with {PairedPublicKeySpki=Convert.ToBase64String(foreign.ExportSubjectPublicKeyInfo())}})
            Refuse(()=>CatalogCandidatePromotionContract.ValidateHistory(bad,historySha));
        // A fresh self-computed digest cannot replace the independently pinned
        // history; wrong key still fails actual cryptographic verification.
        var rekeyed=history with {PairedPublicKeySpki=Convert.ToBase64String(foreign.ExportSubjectPublicKeyInfo())};
        Refuse(()=>CatalogCandidatePromotionContract.ValidateHistory(rekeyed,D(rekeyed)));
        foreach(var bad in new[]{
            plan with {Destination="source-1.mkv"},plan with {LibraryRootId="source"},plan with {Staged=plan.Original},
            plan with {ExpiresUtc=at.AddHours(13)},plan with {PublisherKeySha256=H('d')},
            plan with {Original=plan.Original with {Sha256=H('f')}},plan with {ArchiveEligible=true}})
            Refuse(()=>CatalogCandidatePromotionContract.ValidatePlan(bad,history,historySha,publisherKey,at));
        var result=new CatalogPromotionPublication(1,D(plan),historySha,history.SelectionSha256,
            history.SignedReceiptSha256,H('b'),plan.Original,plan.Staged,
            new(plan.LibraryRootId,plan.Destination,new(plan.Staged.Observation.Bytes,9,"999:2:3"),plan.Staged.Sha256),
            H('c'),H('d'),H('e'),at,true,true,true);
        CatalogPromotionSignedPublication SignResult(CatalogPromotionPublication publication,ECDsa key)=>
            new(publication,Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(Json(publication)),
                HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
        CatalogCandidatePromotionContract.VerifyPublication(SignResult(result,publisher),plan,D(plan),publisherKey,at);
        foreach(var bad in new[]{result with {IndependentReadback=false},result with {OriginalRetained=false},
            result with {StagedRetained=false},result with {Published=result.Published with {Sha256=H('f')}},
            result with {Published=result.Published with {Observation=plan.Staged.Observation}},
            result with {VerifiedSha256=result.IntentSha256},result with {ArchiveEligible=true}})
            Refuse(()=>CatalogCandidatePromotionContract.VerifyPublication(SignResult(bad,publisher),plan,D(plan),publisherKey,at));
        Refuse(()=>CatalogCandidatePromotionContract.VerifyPublication(SignResult(result,foreign),plan,D(plan),publisherKey,at));
        Refuse(()=>CatalogCandidatePromotionContract.VerifyPublication(SignResult(result,publisher),plan,H('e'),publisherKey,at));
        Refuse(()=>CatalogCandidatePromotionContract.VerifyPublication(SignResult(result,publisher),plan,D(plan),publisherKey,plan.ExpiresUtc));
        // All observations above remain historical: no promotion operation or
        // catalog mutation was invoked in this structural signature test.
        Assert.Equal("candidate-completed",db.Open().Get(command.JobId).State.Status);
    }

}
