using System.Security.Cryptography;
using Library.Execution;

namespace Library.Companion;

// Isolated qualification key custody. Private P-256 key never leaves this
// native re-verification object; no generic data-signing operation exists.
// Actual installed-worker key provisioning/OS protection is a later gate.
public sealed class NativeReceiptQualificationSigner : IDisposable
{
    private readonly ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly SemaphoreSlim gate = new(1,1);
    private bool disposed;
    public byte[] PublicKeySpki
    {
        get
        {
            gate.Wait();
            try { ObjectDisposedException.ThrowIf(disposed,this);return signingKey.ExportSubjectPublicKeyInfo(); }
            finally { gate.Release(); }
        }
    }

    public async Task<NativeSignedReceipt> ExportAsync(string invocationPath,string expectedInstallationCommit,
        string expectedInstallationTree,string approvedInvocationSha256,string approvedCommandSha256,
        NativeReceiptChallenge challenge,CancellationToken cancellation,Action<string>? phase=null)
    {
        await gate.WaitAsync(cancellation);
        try
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            return await WindowsHevcUnspecifiedOutputInspector.ExportCompletedReceiptAsync(invocationPath,
                expectedInstallationCommit,expectedInstallationTree,approvedInvocationSha256,approvedCommandSha256,
                challenge,signingKey,cancellation,phase);
        }
        finally { gate.Release(); }
    }

    public void Dispose()
    {
        gate.Wait();
        try { if(!disposed){disposed=true;signingKey.Dispose();} }
        finally { gate.Release(); }
    }
}
