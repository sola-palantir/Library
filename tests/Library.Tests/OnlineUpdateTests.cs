using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Execution;
using Library.Manager;
using Xunit;

namespace Library.Tests;

public sealed class OnlineUpdateTests
{
    static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
    static string Temp()
    {
        var path = Path.Combine(Path.GetTempPath(), "library-online-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path); return path;
    }
    static string Name(string v) => $"library-{v}.zip";
    static string DownloadUrl(string v, string asset) => $"https://github.com/sola-palantir/Library/releases/download/v{v}/{asset}";
    static object Asset(string v, string name, byte[] data, string? digest = null, string? url = null) => new
    {
        name, state = "uploaded", size = data.Length, digest = digest ?? "sha256:" + Digest(data),
        browser_download_url = url ?? DownloadUrl(v, name)
    };
    static object Release(string v, bool immutable = true, bool draft = false, object[]? assets = null) => new
    {
        tag_name = "v" + v, immutable, draft, prerelease = v.Contains('-'), body = "Notes <script>plain text</script>",
        published_at = "2026-12-30T18:00:00Z",
        assets = assets ?? [Asset(v, Name(v), Bytes("zip")), Asset(v, Name(v) + ".sha256", Bytes("checksum")), Asset(v, $"library-{v}.manifest.sha256", Bytes("manifest checksum"))]
    };
    sealed class Handler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public readonly List<Uri> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        { Requests.Add(request.RequestUri!); return Task.FromResult(respond(request.RequestUri!)); }
    }
    static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    static HttpResponseMessage Binary(byte[] value) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(value) };

    [Fact]
    public async Task ChecksSemanticVersionsAndChannelsWithoutDevOrDrafts()
    {
        var h = new Handler(_ => Json(new[]
        {
            Release("0.3.0-preview.2"), Release("0.3.0-preview.10"), Release("9.0.0-preview.1", draft: true), Release("9.0.0-dev.1")
        }));
        using var client = new HttpClient(h);
        var service = new GitHubReleases(client);
        var preview = await service.Check("0.2.0-preview.1", "preview");
        Assert.Equal("0.3.0-preview.10", preview.Available!.Version);
        Assert.True(preview.Available.CanInstall);
        Assert.Contains("<script>", preview.Available.Notes);
        Assert.Null((await service.Check("0.2.0-preview.1", "stable")).Available);
        Assert.Null((await service.Check("0.3.0", "preview")).Available);
        Assert.All(h.Requests, uri => Assert.Equal("api.github.com", uri.Host));
    }

    [Fact]
    public async Task StableAndMalformedMetadataNeverBecomeInstallable()
    {
        const string v = "0.3.0-preview.1";
        var h = new Handler(_ => Json(new[] { Release(v, immutable: false), Release("0.3.0") }));
        using var client = new HttpClient(h);
        var service = new GitHubReleases(client);
        var stable = await service.Check("0.2.0-preview.1", "stable");
        Assert.False(stable.Available!.CanInstall);
        Assert.Contains("qualified", stable.Available.BlockReason);
        Assert.Equal(v, (await service.Check("0.2.0-preview.1", "preview")).Available!.Version);
        Assert.False((await service.Check("0.2.0-preview.1", "preview")).Available!.CanInstall);
        Assert.Null((await service.Check("0.2.0-preview.10-local", "preview")).Available);
        await Assert.ThrowsAsync<ArgumentException>(() => service.Check("0.2.0", "anything"));
    }

    [Theory]
    [InlineData("mutable")]
    [InlineData("wrong-url")]
    [InlineData("wrong-digest")]
    [InlineData("duplicate-asset")]
    [InlineData("wrong-version")]
    public async Task ExactReleaseRequiresImmutableMatchingDigestAndAssets(string failure)
    {
        const string v = "0.3.0-preview.1";
        var zip = Bytes("archive");
        var sum = Bytes("checksum");
        var assets = new[] { Asset(v, Name(v), zip, url: failure == "wrong-url" ? "https://example.com/payload" : null),
            Asset(v, Name(v) + ".sha256", sum), Asset(v, $"library-{v}.manifest.sha256", sum) };
        if (failure == "duplicate-asset") assets = [.. assets, assets[0]];
        var h = new Handler(_ => Json(Release(failure == "wrong-version" ? "0.3.0-preview.2" : v, immutable: failure != "mutable", assets: assets)));
        using var client = new HttpClient(h);
        var service = new GitHubReleases(client);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.Exact("0.2.0-preview.1", "preview", v, failure == "wrong-digest" ? new string('0', 64) : Digest(zip)));
        Assert.Single(h.Requests);
    }

    [Fact]
    public async Task ExactDoesNotContactGitHubForDowngradeOrStable()
    {
        var h = new Handler(_ => throw new InvalidOperationException("network not expected"));
        using var client = new HttpClient(h); var service = new GitHubReleases(client);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.Exact("0.3.0-preview.2", "preview", "0.3.0-preview.1", new string('a', 64)));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.Exact("0.3.0-preview.2", "stable", "0.3.0", new string('a', 64)));
        Assert.Empty(h.Requests);
    }

    [Fact]
    public async Task AssetRedirectCannotLeaveGitHubDeliveryHosts()
    {
        const string v = "0.3.0-preview.1";
        byte[] bytes = Bytes("zip"); var h = new Handler(uri =>
        {
            if (uri.Host == "api.github.com") return Json(Release(v));
            var r = new HttpResponseMessage(HttpStatusCode.Redirect);
            r.Headers.Location = new Uri("https://example.com/forged"); return r;
        });
        using var client = new HttpClient(h); var service = new GitHubReleases(client);
        var release = await service.Exact("0.2.0-preview.1", "preview", v, Digest(bytes));
        using var destination = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() => service.Download(release, release.Archive!, destination));
        Assert.Equal(2, h.Requests.Count);
        Assert.Equal(0, destination.Length);
    }

    static (byte[] Archive, string Hash, string Path) Fixture(string version, string fault = "")
    {
        var root = Temp();
        var files = new List<Artifact>();
        foreach (var path in new[] { "api-image.tar", "companion/Library.Companion.exe", "manager/Library.Manager.exe" })
        {
            var content = Bytes("synthetic " + path);
            var full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.WriteAllBytes(full, content);
            files.Add(new(path, content.Length, Digest(content)));
        }
        File.WriteAllText(Path.Combine(root, "release.json"), JsonSerializer.Serialize(new Manifest(1, version, 1, 1,
            fault == "schema" ? 7 : 6, "catalog-only", "sha256:" + new string('b', 64), "api-image.tar", false, files.ToArray()), Bundle.Json));
        using var result = new MemoryStream();
        using (var zip = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var path in files.Select(x => x.Path).Append("release.json"))
            {
                using var stream = zip.CreateEntry(path).Open();
                stream.Write(File.ReadAllBytes(Path.Combine(root, path)));
            }
            if (fault is "traversal" or "duplicate" or "extra" or "symlink" or "prefix-case")
            {
                var e = zip.CreateEntry(fault switch { "traversal" => "../outside", "duplicate" => "API-IMAGE.TAR", "prefix-case" => "Manager/extra.exe", _ => "unexpected" });
                if (fault == "symlink") e.ExternalAttributes = unchecked((int)0xa1ff0000);
                using var stream = e.Open(); stream.Write(Bytes("untrusted"));
            }
        }
        return (result.ToArray(), Bundle.HashFile(Path.Combine(root, "release.json")), root);
    }

    [Fact]
    public void VerifiedZipExtractsOnlyManifestArtifacts()
    {
        var fixture = Fixture("0.3.0-preview.1"); var target = Path.Combine(Temp(), "bundle");
        using var zip = new MemoryStream(fixture.Archive);
        var hash = OnlineUpdate.ExtractVerified(zip, target, "0.3.0-preview.1");
        Assert.Equal(fixture.Hash, hash); Assert.Equal("0.3.0-preview.1", Bundle.Verify(target, hash).Version);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("prefix-case")]
    [InlineData("extra")]
    [InlineData("traversal")]
    [InlineData("symlink")]
    [InlineData("schema")]
    [InlineData("version")]
    public void InvalidZipNeverBecomesVerifiedBundle(string fault)
    {
        var fixture = Fixture(fault == "version" ? "0.3.0-preview.2" : "0.3.0-preview.1", fault);
        var root = Temp(); var target = Path.Combine(root, "bundle"); using var zip = new MemoryStream(fixture.Archive);
        Assert.Throws<InvalidDataException>(() => OnlineUpdate.ExtractVerified(zip, target, "0.3.0-preview.1"));
        Assert.False(File.Exists(Path.Combine(root, "outside")));
    }

    sealed class Runtime : IRuntime
    {
        public bool Paused = true; public int Snapshots, LoadCount, ResumeCount; public Release? Current;
        public void Load(string bundle, Manifest m) { LoadCount++; }
        public void CreateVolume(string name) { }
        public void Start(Release r) { Current = r; Paused = true; }
        public void Stop(Release r) { }
        public SnapshotReceipt Snapshot(Release source, Release target, string? expectedHash = null, string? sourceOwner = null)
        { Snapshots++; return new(6, new string('d', 64), 100); }
        public Ready Status() => new(true, Current!.Version, 1, 1, 6, "catalog-only", Paused, 0, false, false, "windows-worker");
        public void Pause() => Paused = true;
        public void Resume() { Paused = false; ResumeCount++; }
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("wrong-checksum")]
    [InlineData("wrong-manifest")]
    [InlineData("tampered-zip")]
    [InlineData("short-zip")]
    public async Task OnlineUpdateOnlyActivatesVerifiedExactReleaseThroughCoordinator(string fault)
    {
        var initial = Fixture("0.2.0-preview.1"); var next = Fixture("0.3.0-preview.1"); const string v = "0.3.0-preview.1";
        using var store = new StateStore(Path.Combine(Temp(), "install"), true); var runtime = new Runtime();
        new Coordinator(store, runtime, TimeSpan.Zero).Apply(initial.Path, initial.Hash);
        var digest = Digest(next.Archive);
        var checksum = Bytes((fault == "wrong-checksum" ? new string('0', 64) : digest) + "  " + Name(v) + "\n");
        var manifestChecksum = Bytes((fault == "wrong-manifest" ? new string('0', 64) : next.Hash) + "  release.json\n");
        var actual = next.Archive.ToArray(); if (fault == "tampered-zip") actual[0] ^= 1; if (fault == "short-zip") actual = actual[1..];
        var h = new Handler(uri => uri.Host == "api.github.com" ? Json(Release(v, assets: [Asset(v, Name(v), next.Archive), Asset(v, Name(v) + ".sha256", checksum), Asset(v, $"library-{v}.manifest.sha256", manifestChecksum)])) :
            Binary(uri.AbsolutePath.EndsWith(".manifest.sha256") ? manifestChecksum : uri.AbsolutePath.EndsWith(".sha256") ? checksum : actual));
        using var client = new HttpClient(h); var service = new GitHubReleases(client);
        if (fault == "valid")
        {
            await OnlineUpdate.Apply(store, runtime, service, "preview", v, digest);
            Assert.Equal(v, store.Read()!.Candidate.Version); Assert.Equal("Ready", store.Read()!.Phase);
            Assert.Equal(2, runtime.LoadCount); Assert.Equal(2, runtime.Snapshots);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => OnlineUpdate.Apply(store, runtime, service, "preview", v, digest));
            Assert.Equal("0.2.0-preview.1", store.Read()!.Candidate.Version);
            Assert.Equal("Ready", store.Read()!.Phase);
            Assert.Equal(1, runtime.LoadCount); Assert.Equal(0, runtime.Snapshots);
        }
    }
}
