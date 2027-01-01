using Library.Companion;
using Xunit;

namespace Library.Companion.Tests;

public sealed class PinnedReservationTests
{
    [Fact]
    public void ExclusiveReservationMustBelongToExactLiveScopeAndPartialName()
    {
        if (!OperatingSystem.IsWindows()) return;
        var temporary = Directory.CreateTempSubdirectory("library-pinned-reservation-");
        try
        {
            using var stage = new Scope(temporary.FullName);
            using var otherScope = new Scope(temporary.FullName);
            using var reserved = WindowsPublication.Open(stage, "invented.partial");
            reserved.WriteByte(42); reserved.Flush(true);
            WindowsPublication.AssertReserved(stage, "invented.partial", reserved);
            Assert.Throws<IOException>(() => WindowsPublication.AssertReserved(otherScope, "invented.partial", reserved));
            Assert.Throws<IOException>(() => WindowsPublication.AssertReserved(stage, "other.partial", reserved));
            Assert.ThrowsAny<Exception>(() => stage.Read("invented.partial")); // lock still exclusive
            WindowsPublication.Publish(stage, reserved, "invented.mkv");
            // A renamed handle cannot masquerade as the prepublication path;
            // nor does the original reservation grant verification by another name.
            Assert.Throws<IOException>(() => WindowsPublication.AssertReserved(stage, "invented.partial", reserved));
            Assert.Throws<IOException>(() => WindowsPublication.AssertReserved(stage, "invented.mkv", reserved));
        }
        finally { temporary.Delete(true); }
    }

    [Fact]
    public void OrdinaryReadWriteFileAndDisposedScopeDoNotQualifyAsReservation()
    {
        if (!OperatingSystem.IsWindows()) return;
        var temporary = Directory.CreateTempSubdirectory("library-pinned-reservation-");
        try
        {
            using var stage = new Scope(temporary.FullName);
            using var unrelated = new FileStream(stage.Resolve("invented.partial"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            Assert.Throws<IOException>(() => WindowsPublication.AssertReserved(stage, "invented.partial", unrelated));
            using var reserved = WindowsPublication.Open(stage, "reserved.partial");
            stage.Dispose();
            Assert.Throws<ObjectDisposedException>(() => WindowsPublication.AssertReserved(stage, "reserved.partial", reserved));
        }
        finally { temporary.Delete(true); }
    }
}
