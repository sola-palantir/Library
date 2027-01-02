using System.Buffers.Binary;
using System.Text;
using Library.Execution;
using Xunit;

namespace Library.Tests;

public sealed class CandidateSupervisorStartupTests
{
    static CandidateSupervisorStartup Frame()
    {
        string home=Path.Combine(Path.GetTempPath(),"invented-supervisor-"+Guid.NewGuid().ToString("N"));
        return CandidateSupervisorStartup.Create(home,Guid.NewGuid().ToString("N"),"releases/"+Guid.NewGuid().ToString("N"),
            new string('a',64),Path.Combine(home,"managed-candidate-plan.json"),new string('b',64),5080,5090,"1:2:3","{}",new string('c',64))
            with{LeaseHandle=128,ParentLeaseHandle=256};
    }
    [Fact]
    public void StartupFrameIsBoundedCanonicalAndDoesNotItselfGrantAuthority()
    {
        var f=Frame();byte[] wire=f.EncodeFrame();
        Assert.Equal(wire.Length-4,BinaryPrimitives.ReadInt32LittleEndian(wire));
        Assert.Equal(f,CandidateSupervisorStartup.Decode(wire.AsSpan(4)));
        Assert.Throws<InvalidDataException>(()=>CandidateSupervisorStartup.Decode(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(f)+" ")));
        Assert.ThrowsAny<Exception>(()=>CandidateSupervisorStartup.Decode(Encoding.UTF8.GetBytes(ExecutionContract.Serialize(f).Replace("{\"version\":1","{\"version\":1,\"version\":1"))));
        Assert.Throws<InvalidDataException>(()=>CandidateSupervisorStartup.Decode(new byte[CandidateSupervisorStartup.MaximumBytes+1]));
        Assert.Throws<InvalidDataException>(()=>(f with{LeaseHandle=0}).EncodeFrame());
        Assert.Throws<InvalidDataException>(()=>(f with{Nonce=new string('0',32)}).EncodeFrame());
        Assert.Throws<InvalidDataException>(()=>(f with{WorkspacePort=f.CatalogPort}).EncodeFrame());
        Assert.Throws<InvalidDataException>(()=>(f with{ReleaseDirectory="releases/../outside"}).EncodeFrame());
        Assert.Throws<InvalidDataException>(()=>(f with{CatalogAuthorityJson=new string('x',17000)}).EncodeFrame());
    }
}
