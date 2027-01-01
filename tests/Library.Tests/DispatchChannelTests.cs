using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Library.Tests;

public sealed class DispatchChannelTests
{
    private const string Session = "11111111111111111111111111111111";
    private const string WrongSession = "22222222222222222222222222222222";
    private static string Commit => new('a', 40);
    private static string Tree => new('b', 40);
    private static ECDsa Key() => ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private sealed record TestPayload(string Message, int Number);
    private static DispatchHello Hello(ECDsa transport, ECDsa receipt) => new(
        Convert.ToBase64String(transport.ExportSubjectPublicKeyInfo()),
        Convert.ToBase64String(receipt.ExportSubjectPublicKeyInfo()), Commit, Tree);
    private static CancellationToken Cancellation => CancellationToken.None;

    private static async Task<byte[]> WorkerHello(ECDsa worker, ECDsa receipt, string session = Session)
    {
        using var idle = new MemoryStream();
        using var frame = new MemoryStream();
        using var controller = Key();
        using var sender = new DispatchChannel(idle, frame, session, "worker", worker, controller.ExportSubjectPublicKeyInfo());
        await sender.SendAsync("hello", Hello(worker, receipt), Cancellation);
        return frame.ToArray();
    }

    private static async Task Refuse(Func<Task> action)
    {
        var error = await Record.ExceptionAsync(action);
        Assert.True(error is InvalidDataException or IOException or CryptographicException or ArgumentException
            or InvalidOperationException or JsonException,
            "Expected malformed or unauthorized qualification frame to be refused: " + error?.GetType().Name);
    }

    [Fact]
    public async Task FramedRoundTripPinsWorkerAndPreservesMessageOrder()
    {
        using var controller = Key(); using var worker = Key(); using var receipt = Key();
        using var workerToController = new MemoryStream();
        using var controllerToWorker = new MemoryStream();
        using var w = new DispatchChannel(controllerToWorker, workerToController, Session, "worker", worker,
            controller.ExportSubjectPublicKeyInfo());
        using var c = new DispatchChannel(workerToController, controllerToWorker, Session, "controller", controller, null);
        Assert.Null(c.PeerSpki);
        var hello = Hello(worker, receipt);
        await w.SendAsync("hello", hello, Cancellation);
        var raw = workerToController.ToArray();
        Assert.Equal(raw.Length - 4, BinaryPrimitives.ReadInt32BigEndian(raw));
        workerToController.Position = 0;
        var receivedHello = await c.ReceiveAsync(Cancellation);
        Assert.Equal("hello", receivedHello.Kind);
        Assert.Equal(1, receivedHello.Sequence);
        Assert.Equal(hello, receivedHello.Read<DispatchHello>());
        Assert.Equal(worker.ExportSubjectPublicKeyInfo(), c.PeerSpki);
        var exposed = Assert.IsType<byte[]>(c.PeerSpki);
        exposed[0] ^= 0xff;
        Assert.Equal(worker.ExportSubjectPublicKeyInfo(), c.PeerSpki);
        var request = new TestPayload("invented request", 1);
        await c.SendAsync("start", request, Cancellation);
        controllerToWorker.Position = 0;
        var start = await w.ReceiveAsync(Cancellation);
        Assert.Equal("start", start.Kind);
        Assert.Equal(1, start.Sequence);
        Assert.Equal(request, start.Read<TestPayload>());
        var progress = new TestPayload("invented progress", 2);
        var offset = workerToController.Position;
        await w.SendAsync("progress", progress, Cancellation);
        workerToController.Position = offset;
        var status = await c.ReceiveAsync(Cancellation);
        Assert.Equal("progress", status.Kind);
        Assert.Equal(2, status.Sequence);
        Assert.Equal(progress, status.Read<TestPayload>());
    }

    [Fact]
    public async Task WrongPinnedSignerAndSessionRefused()
    {
        using var controller = Key(); using var worker = Key(); using var receipt = Key(); using var other = Key();
        var bytes = await WorkerHello(worker, receipt);
        using var wrongSigner = new MemoryStream(bytes);
        using var idle = new MemoryStream();
        using var c = new DispatchChannel(wrongSigner, idle, Session, "controller", controller, other.ExportSubjectPublicKeyInfo());
        await Refuse(async () => { await c.ReceiveAsync(Cancellation); });
        using var wrongSession = new MemoryStream(bytes);
        using var c2 = new DispatchChannel(wrongSession, idle, WrongSession, "controller", controller, null);
        await Refuse(async () => { await c2.ReceiveAsync(Cancellation); });
        Assert.Null(c2.PeerSpki);
    }

    [Fact]
    public async Task ReplayRefusedAndChannelCannotResumeAfterFault()
    {
        using var controller = Key(); using var worker = Key(); using var receipt = Key();
        var bytes = await WorkerHello(worker, receipt);
        using var repeated = new MemoryStream(bytes.Concat(bytes).Concat(bytes).ToArray());
        using var idle = new MemoryStream();
        using var c = new DispatchChannel(repeated, idle, Session, "controller", controller, null);
        Assert.Equal("hello", (await c.ReceiveAsync(Cancellation)).Kind);
        await Refuse(async () => { await c.ReceiveAsync(Cancellation); });
        var readOffset = repeated.Position;
        await Refuse(async () => { await c.ReceiveAsync(Cancellation); });
        Assert.Equal(readOffset, repeated.Position);
    }

    [Fact]
    public async Task WrongDirectionAndPrematureControllerSendRefused()
    {
        using var controller = Key(); using var worker = Key(); using var receipt = Key();
        var bytes = await WorkerHello(worker, receipt);
        using var incoming = new MemoryStream(bytes);
        using var idle = new MemoryStream();
        using var c = new DispatchChannel(incoming, idle, Session, "controller", controller, null);
        await Refuse(async () => await c.SendAsync("start", new TestPayload("early", 1), Cancellation));
        using var incoming2 = new MemoryStream(bytes);
        using var w = new DispatchChannel(incoming2, idle, Session, "worker", worker, controller.ExportSubjectPublicKeyInfo());
        await w.SendAsync("hello", Hello(worker, receipt), Cancellation);
        await Refuse(async () => { await w.ReceiveAsync(Cancellation); });
    }

    [Fact]
    public async Task NoncanonicalJsonAndTamperedSignedDataRefused()
    {
        using var controller = Key(); using var worker = Key(); using var receipt = Key();
        var valid = await WorkerHello(worker, receipt);
        var body = Encoding.UTF8.GetString(valid.AsSpan(4));
        var noncanonical = Frame(Encoding.UTF8.GetBytes(" " + body));
        // Change one character of the signed commit but preserve exact framing and JSON syntax.
        var changed = body.Replace(Commit, new string('c', 40), StringComparison.Ordinal);
        Assert.NotEqual(body, changed);
        var tampered = Frame(Encoding.UTF8.GetBytes(changed));
        foreach (var frame in new[] { noncanonical, tampered })
        {
            using var input = new MemoryStream(frame); using var idle = new MemoryStream();
            using var c = new DispatchChannel(input, idle, Session, "controller", controller, null);
            await Refuse(async () => { await c.ReceiveAsync(Cancellation); });
            Assert.Null(c.PeerSpki);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public async Task InvalidLengthRejectedBeforeReadingPayload(int length)
    {
        using var controller = Key();
        var bytes = new byte[5];
        BinaryPrimitives.WriteInt32BigEndian(bytes, length);
        using var input = new MemoryStream(bytes); using var idle = new MemoryStream();
        using var c = new DispatchChannel(input, idle, Session, "controller", controller, null);
        await Refuse(async () => { await c.ReceiveAsync(Cancellation); });
        Assert.Equal(4, input.Position);
    }

    [Fact]
    public async Task TruncatedHeaderAndPayloadRefused()
    {
        using var controller = Key(); using var worker = Key(); using var receipt = Key();
        var valid = await WorkerHello(worker, receipt);
        foreach (var bytes in new[] { valid[..3], valid[..^1] })
        {
            using var input = new MemoryStream(bytes); using var idle = new MemoryStream();
            using var c = new DispatchChannel(input, idle, Session, "controller", controller, null);
            await Refuse(async () => { await c.ReceiveAsync(Cancellation); });
        }
    }

    [Fact]
    public async Task WrongKindDuplicateHelloAndOversizedPayloadRefusedBeforeWrite()
    {
        using var controller = Key(); using var worker = Key(); using var receipt = Key();
        foreach (var kind in new[] { "start", "progress" })
        {
            using var input = new MemoryStream(); using var output = new MemoryStream();
            using var w = new DispatchChannel(input, output, Session, "worker", worker, controller.ExportSubjectPublicKeyInfo());
            await Refuse(async () => await w.SendAsync(kind, new TestPayload("early or wrong direction", 1), Cancellation));
            Assert.Empty(output.ToArray());
        }
        foreach (var oversized in new[] { false, true })
        {
            using var input = new MemoryStream(); using var output = new MemoryStream();
            using var w = new DispatchChannel(input, output, Session, "worker", worker, controller.ExportSubjectPublicKeyInfo());
            await w.SendAsync("hello", Hello(worker, receipt), Cancellation);
            var initialLength = output.Length;
            if (oversized)
                await Refuse(async () => await w.SendAsync("progress", new TestPayload(new string('x', DispatchChannel.MaximumFrameBytes), 1), Cancellation));
            else
                await Refuse(async () => await w.SendAsync("hello", Hello(worker, receipt), Cancellation));
            Assert.Equal(initialLength, output.Length);
        }
    }

    [Fact]
    public async Task WrongTypedPayloadRefusesAndFaultsChannel()
    {
        using var controller = Key(); using var worker = Key(); using var receipt = Key();
        var bytes = await WorkerHello(worker, receipt);
        using var input = new MemoryStream(bytes.Concat(bytes).ToArray()); using var idle = new MemoryStream();
        using var c = new DispatchChannel(input, idle, Session, "controller", controller, null);
        var frame = await c.ReceiveAsync(Cancellation);
        Assert.Throws<InvalidDataException>(() => frame.Read<TestPayload>());
        var offset = input.Position;
        await Refuse(async () => { await c.ReceiveAsync(Cancellation); });
        Assert.Equal(offset, input.Position);
    }

    // Same DTO shape as the actual test-only ManagedDispatchWorker.DispatchStart.
    private sealed record StartEnvelope(NativeCandidateResultBinding Binding, string CommandSha256, string InvocationSha256);
    private static string H(char value) => new(value, 64);
    private static string I(char value) => new(value, 32);
    private static string Digest<T>(T value) => NativeReceiptRoundtrip.Digest(value);
    private static NativeCandidateResultBinding InventedBinding()
    {
        var now = new DateTimeOffset(2026, 12, 31, 18, 0, 0, TimeSpan.Zero).AddTicks(1234567);
        var source = new WorkerSource("source", "invented/source.mkv", new(10000, 1, "123:4:5"), H('1'));
        var review = new AvcUnspecifiedSourceReview(source, 11, 22, ["eng"], [new(1,"eng","main")], true);
        var sourceReview = new AvcReviewedPpsSourceReview(review, ReviewedPpsCandidateContract.SourceAlgorithm);
        var command = new ReviewedPpsCandidateCommand(sourceReview, H('2'), I('e'), "stage", ReviewedPpsCandidateContract.Gpu, true, null);
        var capability = new NativeCandidateCapability(1, I('a'), Commit,
            NativeCandidateSupervision.FfmpegSha256, NativeCandidateSupervision.FfprobeSha256,
            [ReviewedPpsCandidateContract.Gpu], [new("source", NativeCandidateSupervision.SourceRole), new("stage", NativeCandidateSupervision.StageRole)]);
        var grant = new NativeCandidateGrant(1, I('c'), capability.WorkerId, Digest(capability), "source", "stage", now.AddHours(-2), now.AddHours(2));
        var approval = new NativeCandidateApproval(1, I('d'), grant.GrantId, Digest(command), command.SourceProofSha256,
            NativeCandidateSupervision.HdrAbsent, NativeCandidateSupervision.NativeEvidence, now.AddHours(-1), now.AddHours(1), Digest(grant));
        return new NativeCandidateResultBinding(I('9'), I('8'), 1, now, approval.ExpiresUtc, command, capability, grant, approval);
    }

    [Fact]
    public async Task ActualNestedBindingChallengeAndRawReceiptStringsRoundTripWithoutLexicalDateMismatch()
    {
        using var controller = Key(); using var worker = Key(); using var receiptKey = Key();
        using var fromWorker = new MemoryStream(); using var fromController = new MemoryStream();
        using var w = new DispatchChannel(fromController, fromWorker, Session, "worker", worker, controller.ExportSubjectPublicKeyInfo());
        using var c = new DispatchChannel(fromWorker, fromController, Session, "controller", controller, null);
        await w.SendAsync("hello", Hello(worker, receiptKey), Cancellation);
        fromWorker.Position = 0;
        _ = (await c.ReceiveAsync(Cancellation)).Read<DispatchHello>();
        var binding = InventedBinding();
        var request = new StartEnvelope(binding, Digest(binding.Command), H('3'));
        await c.SendAsync("start", request, Cancellation);
        // The typed DateTimeOffset writer and nested JsonElement wire writer formerly
        // represented the same UTC offset differently (+00:00 versus escaped +).
        Assert.Contains("+00:00", ExecutionContract.Serialize(request), StringComparison.Ordinal);
        fromController.Position = 0;
        var actualStart = (await w.ReceiveAsync(Cancellation)).Read<StartEnvelope>();
        Assert.Equal(ExecutionContract.Serialize(request), ExecutionContract.Serialize(actualStart));
        Assert.Equal(binding.ClaimedUtc, actualStart.Binding.ClaimedUtc);
        Assert.Equal(binding.Approval.IssuedUtc, actualStart.Binding.Approval.IssuedUtc);
        Assert.Equal(Digest(request), Digest(actualStart));

        var challenge = new NativeReceiptChallenge(1, I('7'), H('4'), request.InvocationSha256,
            NativeReceiptRoundtrip.PublicKeyDigest(receiptKey.ExportSubjectPublicKeyInfo()), binding,
            binding.ClaimedUtc.AddMinutes(1), binding.ClaimedUtc.AddMinutes(3), Tree);
        var offset = fromController.Position;
        await c.SendAsync("challenge", challenge, Cancellation);
        fromController.Position = offset;
        var actualChallenge = (await w.ReceiveAsync(Cancellation)).Read<NativeReceiptChallenge>();
        Assert.Equal(ExecutionContract.Serialize(challenge), ExecutionContract.Serialize(actualChallenge));
        Assert.Equal(Digest(challenge), Digest(actualChallenge));

        // Structural invented receipt only: exact raw strings are separately hashed
        // by native receipt verification, so normalizing their contents is forbidden.
        var command = binding.Command;
        var candidate = new WorkerSource("stage", ReviewedPpsCandidateContract.Destination(command), new(8000,2,"123:4:6"), H('5'));
        var nativeJson = ExecutionContract.Serialize(new { binding.ClaimedUtc, Text = "invented + evidence <tag> \"quote\"" });
        var freshJson = ExecutionContract.Serialize(new { challenge.ExpiresUtc, Note = "line one\nline two +00:00" });
        var proposal = new NativeCandidateResultProposal(1, I('6'), NativeCandidateResultContract.Kind,
            binding.QueueInstanceId, command.JobId, binding.ClaimId, binding.ClaimRevision, request.CommandSha256,
            binding.Capability.WorkerId, Digest(binding.Capability), Digest(binding.Grant), Digest(binding.Approval),
            binding.Capability.InstallationCommit, binding.Capability.FfmpegSha256, binding.Capability.FfprobeSha256,
            command.Profile, 11, 22, command.SourceReview.Review.Source, command.SourceProofSha256, candidate,
            NativeCandidateResultContract.OutputProofAlgorithm, H('6'), H('7'), H('8'), H('9'), H('a'), true, H('b'));
        var payload = new NativeReceiptPayload(1, challenge, proposal, nativeJson, freshJson);
        var signed = new NativeSignedReceipt(payload, Convert.ToBase64String(receiptKey.SignData(
            Encoding.UTF8.GetBytes(ExecutionContract.Serialize(payload)), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
        offset = fromWorker.Position;
        await w.SendAsync("receipt", signed, Cancellation);
        fromWorker.Position = offset;
        var actualReceipt = (await c.ReceiveAsync(Cancellation)).Read<NativeSignedReceipt>();
        Assert.Equal(nativeJson, actualReceipt.Payload.NativeResultJson);
        Assert.Equal(freshJson, actualReceipt.Payload.FreshEvidenceJson);
        Assert.Equal(ExecutionContract.Serialize(signed), ExecutionContract.Serialize(actualReceipt));
        Assert.True(receiptKey.VerifyData(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(actualReceipt.Payload)),
            Convert.FromBase64String(actualReceipt.Signature), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("unknown")]
    [InlineData("changed-type")]
    [InlineData("noncanonical-date")]
    public async Task AuthenticatedNestedBindingWithInvalidExactSchemaFaultsChannel(string mutation)
    {
        using var controller = Key(); using var worker = Key(); using var receipt = Key();
        using var fromWorker = new MemoryStream(); using var fromController = new MemoryStream();
        using var w = new DispatchChannel(fromController, fromWorker, Session, "worker", worker, controller.ExportSubjectPublicKeyInfo());
        using var c = new DispatchChannel(fromWorker, fromController, Session, "controller", controller, null);
        await w.SendAsync("hello", Hello(worker, receipt), Cancellation);
        fromWorker.Position = 0;
        _ = (await c.ReceiveAsync(Cancellation)).Read<DispatchHello>();
        var binding = InventedBinding();
        var request = new StartEnvelope(binding, Digest(binding.Command), H('3'));
        var json = JsonNode.Parse(ExecutionContract.Serialize(request))!.AsObject();
        var nested = json["binding"]!.AsObject();
        switch (mutation)
        {
            case "missing": Assert.True(nested.Remove("claimedUtc")); break;
            case "unknown": nested["approval"]!.AsObject()["inventedUnknown"] = true; break;
            case "changed-type": nested["claimRevision"] = "1"; break;
            case "noncanonical-date": nested["claimedUtc"] = nested["claimedUtc"]!.GetValue<string>().Replace("+00:00", "Z", StringComparison.Ordinal); break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }
        await c.SendAsync("start", json, Cancellation);
        fromController.Position = 0;
        var received = await w.ReceiveAsync(Cancellation);
        Assert.Throws<InvalidDataException>(() => received.Read<StartEnvelope>());
        var offset = fromController.Position;
        await Refuse(async () => { await w.ReceiveAsync(Cancellation); });
        Assert.Equal(offset, fromController.Position);
    }

    private static byte[] Frame(byte[] body)
    {
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        return frame;
    }
}
