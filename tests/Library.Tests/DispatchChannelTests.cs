using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

    private static byte[] Frame(byte[] body)
    {
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        return frame;
    }
}
