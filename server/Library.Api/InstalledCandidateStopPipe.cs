using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Library.Api;

// The inherited anonymous stdin has a synchronous Windows file object.
// Never leave a blocking read outstanding while authenticating its peer:
// GetNamedPipeClientProcessId serializes behind that read. Startup consumes
// exactly one framed message before this channel starts. Any subsequent
// byte (including the bounded "stop\n" line), broken pipe, or EOF is a stop,
// never another command. No asynchronous or competing reader is permitted.
internal sealed class InstalledCandidateStopPipe(SafeFileHandle handle,Stream input)
{
    readonly object gate=new();
    bool stopObserved;
    internal static int ReadPeer(SafeFileHandle h)
    {
        if(GetFileType(h)!=3||!GetNamedPipeClientProcessId(h,out uint pid)||pid==0||pid>int.MaxValue)
            throw new IOException("Installed candidate supervisor refused: actual private pipe peer unavailable.");
        return (int)pid;
    }
    internal int Peer()
    {
        lock(gate)
        {
            // A stop already received or waiting in the pipe must not admit
            // a new claim while the observer is between polling iterations.
            if(stopObserved||!PeekNamedPipe(handle,IntPtr.Zero,0,IntPtr.Zero,out uint available,IntPtr.Zero)||available!=0)
            {
                stopObserved=true;
                throw new IOException("Installed candidate supervisor refused: private stop or closure observed.");
            }
            return ReadPeer(handle);
        }
    }
    internal async Task WaitForStopAsync(Action stop,CancellationToken ct)
    {
        try
        {
            while(!ct.IsCancellationRequested)
            {
                lock(gate)
                {
                    // A positive peek permits one synchronous byte read
                    // without waiting for more; this is the only consumer.
                    // Any post-startup bytes, even a partial/malformed stop
                    // line, conservatively stop. Never read beyond one byte.
                    if(stopObserved||!PeekNamedPipe(handle,IntPtr.Zero,0,IntPtr.Zero,out uint available,IntPtr.Zero))
                    {stopObserved=true;break;}
                    if(available>0){stopObserved=true;_ = input.ReadByte();break;}
                }
                await Task.Delay(50,ct).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){return;}
        catch(IOException){/* unavailable/closed private transport is a stop */}
        catch(ObjectDisposedException){/* fail closed if ownership ended */}
        finally
        {
            lock(gate)stopObserved=true;
            if(!ct.IsCancellationRequested)stop();
        }
    }
    [DllImport("kernel32.dll",SetLastError=true)]static extern uint GetFileType(SafeFileHandle h);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetNamedPipeClientProcessId(SafeFileHandle h,out uint pid);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool PeekNamedPipe(SafeFileHandle h,IntPtr buffer,uint bytes,IntPtr read,out uint available,IntPtr left);
}
