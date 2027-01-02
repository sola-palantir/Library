using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Xunit;
using Xunit.Abstractions;

namespace Library.Companion.Tests;

// Invented NTFS A/B only. No product share-mode change: isolate one leaf
// directory sharing mask while retaining all ancestors and the exact
// exclusive writable no-replace source handle in both cases.
public sealed class PromotionNativeRenameDiagnosticTests(ITestOutputHelper output)
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern SafeFileHandle CreateFileW(string name,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,IntPtr info,uint bytes);

    static (bool Ok,int Error) Rename(FileStream file,string final)
    {
        var name=Encoding.Unicode.GetBytes(final);
        int offset=IntPtr.Size==8?20:12,size=checked(offset+name.Length+2);
        var buffer=Marshal.AllocHGlobal(size);
        try
        {
            for(int i=0;i<size;i++)Marshal.WriteByte(buffer,i,0);
            Marshal.WriteInt32(buffer,IntPtr.Size==8?16:8,name.Length);
            Marshal.Copy(name,0,IntPtr.Add(buffer,offset),name.Length);
            bool ok=SetFileInformationByHandle(file.SafeFileHandle,3,buffer,(uint)size);
            int error=ok?0:Marshal.GetLastWin32Error();return(ok,error);
        }
        finally{Marshal.FreeHGlobal(buffer);}
    }

    [Theory]
    [InlineData(1u,false)]
    [InlineData(3u,true)]
    public void WindowsGeneratedRenameLeafShareMask(uint share,bool expectedSuccess)
    {
        if(!OperatingSystem.IsWindows())return;
        string home=Path.Combine(Path.GetTempPath(),"library-promotion-rename-ab-"+Guid.NewGuid().ToString("N"));
        string ancestor=Path.Combine(home,"ancestor"),leaf=Path.Combine(ancestor,"library");
        Directory.CreateDirectory(leaf);
        try
        {
            using var ancestors=new PromotionDirectory(ancestor);
            string physical=Path.Combine(ancestors.Physical,"library");
            using var leafHandle=CreateFileW(physical,0x81,share,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
            Assert.False(leafHandle.IsInvalid,"Generated leaf pin failed: "+Marshal.GetLastWin32Error());
            Assert.True(Record.Exception(()=>Directory.Move(leaf,leaf+".renamed")) is IOException or UnauthorizedAccessException);
            Assert.True(Record.Exception(()=>Directory.Move(ancestor,ancestor+".renamed")) is IOException or UnauthorizedAccessException);
            string partial=Path.Combine(leaf,"generated.partial"),final=Path.Combine(leaf,"generated.final");
            using var handle=CreateFileW(Path.Combine(physical,"generated.partial"),0xC0010000,0,IntPtr.Zero,1,0x80200000,IntPtr.Zero);
            Assert.False(handle.IsInvalid,"Generated exclusive partial failed: "+Marshal.GetLastWin32Error());
            using(var file=new FileStream(handle,FileAccess.ReadWrite))
            {
                file.Write("invented exact rename diagnostic"u8);file.Flush(true);
                var before=WindowsPublication.Observe(file,true);
                Assert.False(File.Exists(final));
                var (ok,error)=Rename(file,final);
                output.WriteLine($"Generated NTFS exact-handle rename: ancestor share=1; leaf share={share}; success={ok}; Win32 error={error}");
                Assert.Equal(before.Identity,WindowsPublication.Observe(file,true).Identity);
                Assert.True(ok==expectedSuccess,$"Generated leaf share={share}: success={ok}; Win32 error={error}; expected success={expectedSuccess}");
                Assert.Equal(expectedSuccess?0:32,error);
            }
            Assert.Equal(expectedSuccess,File.Exists(final));Assert.Equal(!expectedSuccess,File.Exists(partial));
            Assert.Equal("invented exact rename diagnostic",File.ReadAllText(expectedSuccess?final:partial));
            if(expectedSuccess)
            {
                string collision=Path.Combine(leaf,"generated-collision.partial");
                using(var collisionHandle=CreateFileW(Path.Combine(physical,"generated-collision.partial"),0xC0010000,0,IntPtr.Zero,1,0x80200000,IntPtr.Zero))
                {
                    Assert.False(collisionHandle.IsInvalid);
                    using var collisionFile=new FileStream(collisionHandle,FileAccess.ReadWrite);
                    collisionFile.Write("invented preserved collision partial"u8);collisionFile.Flush(true);
                    var before=WindowsPublication.Observe(collisionFile,true);
                    var (ok,error)=Rename(collisionFile,final);
                    output.WriteLine($"Generated NTFS occupied target: success={ok}; Win32 error={error}");
                    Assert.False(ok);Assert.Equal(183,error);Assert.Equal(before.Identity,WindowsPublication.Observe(collisionFile,true).Identity);
                }
                Assert.Equal("invented preserved collision partial",File.ReadAllText(collision));
                Assert.Equal("invented exact rename diagnostic",File.ReadAllText(final));
            }
            ancestors.AssertDirectories();
        }
        finally{Directory.Delete(home,true);}
    }
}
