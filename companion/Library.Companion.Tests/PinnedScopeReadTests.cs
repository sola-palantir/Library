using Xunit;

namespace Library.Companion.Tests;

public sealed class PinnedScopeReadTests
{
    [Fact]
    public void OnlyExactLiveReadFromSameScopeAndRelativeNameHasProvenance()
    {
        string root = Path.Combine(Path.GetTempPath(), "library-pinned-scope-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllBytes(Path.Combine(root, "invented.bin"), [1,2,3]);
            File.WriteAllBytes(Path.Combine(root, "other.bin"), [1,2,3]);
            using var scope = new Scope(root);
            using var differentScope = new Scope(root);
            using var source = scope.Read("invented.bin");
            using var other = scope.Read("other.bin");
            using var independent = new FileStream(Path.Combine(root, "invented.bin"), FileMode.Open, FileAccess.Read, FileShare.Read);
            scope.AssertPinnedRead("invented.bin", source);
            Assert.Throws<IOException>(() => differentScope.AssertPinnedRead("invented.bin", source));
            Assert.Throws<IOException>(() => scope.AssertPinnedRead("invented.bin", other));
            Assert.Throws<IOException>(() => scope.AssertPinnedRead("invented.bin", independent));
            Assert.Throws<InvalidDataException>(() => scope.AssertPinnedRead("../invented.bin", source));
            other.Dispose();
            Assert.Throws<IOException>(() => scope.AssertPinnedRead("other.bin", other));
            scope.Dispose();
            Assert.Throws<ObjectDisposedException>(() => scope.AssertPinnedRead("invented.bin", source));
            Assert.Throws<ObjectDisposedException>(() => scope.AssertLive());
            Assert.Throws<ObjectDisposedException>(() => scope.Resolve("invented.bin"));
            // Scope does not own/dispose caller streams; the handle remains active until its owner disposes.
            Assert.Equal(1, source.ReadByte());
        }
        finally { Directory.Delete(root, true); }
    }
}
