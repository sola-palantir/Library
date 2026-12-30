using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Library.Execution;

public sealed record ReleaseAsset(string Name, long Size, string Sha256);
public sealed record OnlineRelease(string Version, string Tag, string Notes, DateTimeOffset? PublishedAt, bool Immutable,
    ReleaseAsset? Archive, ReleaseAsset? Checksum, ReleaseAsset? ManifestChecksum, bool CanInstall, string? BlockReason, string Url);

public sealed record ReleaseCheck(string CurrentVersion, string Channel, OnlineRelease? Available, string? Message);

public readonly record struct OnlineVersion(int Major, int Minor, int Patch, int Stage, int Iteration) : IComparable<OnlineVersion>
{
    // Deliberate release-channel grammar, not lexical or floating-point ordering.
    static readonly Regex Pattern = new(@"^(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})(?:-(dev|preview)\.(0|[1-9][0-9]{0,8}))?$", RegexOptions.CultureInvariant);
    public static bool TryParse(string? text, out OnlineVersion version)
    {
        version = default;
        if (text == null) return false;
        var m = Pattern.Match(text);
        if (!m.Success || m.Value != text) return false;
        version = new(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value),
            m.Groups[4].Value switch { "dev" => 0, "preview" => 1, _ => 2 }, m.Groups[5].Success ? int.Parse(m.Groups[5].Value) : 0);
        return true;
    }
    public int CompareTo(OnlineVersion other) => (Major, Minor, Patch, Stage, Iteration).CompareTo((other.Major, other.Minor, other.Patch, other.Stage, other.Iteration));
}

// Public metadata only. Fixed owner/repository; no user-defined URL, token, machine ID or installation paths.
public sealed class GitHubReleases(HttpClient http)
{
    public const string Repository = "sola-palantir/Library";
    const string Api = "https://api.github.com/repos/" + Repository + "/releases";
    const string Web = "https://github.com/" + Repository + "/releases/";
    public const long ArchiveLimit = 8L * 1024 * 1024 * 1024;
    const long MetadataLimit = 16 * 1024 * 1024;
    public static HttpClient CreateClient() => new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(45) };
    public static bool ValidDigest(string? digest) => digest is { Length: 64 } && digest.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    public static void ValidateChannel(string channel)
    {
        if (channel is not ("preview" or "stable")) throw new ArgumentException("Update channel must be preview or stable.");
    }

    public async Task<ReleaseCheck> Check(string current, string channel, CancellationToken ct = default)
    {
        ValidateChannel(channel);
        if (!OnlineVersion.TryParse(current, out var installed)) return new(current, channel, null, "This local/unrecognized version is not eligible for automatic release updates. Use the documented preview migration procedure.");
        OnlineRelease? latest = null; OnlineVersion best = installed;
        for (var page = 1; page <= 10; page++)
        {
            using var doc = await Metadata($"{Api}?per_page=100&page={page}", ct);
            var releases = doc.RootElement;
            if (releases.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Invalid GitHub release index.");
            foreach (var element in releases.EnumerateArray())
            {
                var candidate = Parse(element);
                if (candidate == null || !OnlineVersion.TryParse(candidate.Version, out var version) || version.CompareTo(best) <= 0 ||
                    (channel == "stable" ? version.Stage != 2 : version.Stage != 1)) continue;
                latest = candidate; best = version;
            }
            if (releases.GetArrayLength() < 100)
                return new(current, channel, latest, latest == null ? "No newer published releases in this channel." : latest.BlockReason);
        }
        throw new InvalidDataException("Release index exceeds the bounded search; check GitHub manually.");
    }

    public async Task<OnlineRelease> Exact(string current, string channel, string approvedVersion, string approvedArchiveSha256, CancellationToken ct = default)
    {
        ValidateChannel(channel);
        if (!OnlineVersion.TryParse(current, out var installed) || !OnlineVersion.TryParse(approvedVersion, out var next) ||
            next.CompareTo(installed) <= 0 || channel != "preview" || next.Stage != 1 || !ValidDigest(approvedArchiveSha256))
            throw new InvalidDataException("Only a strictly newer preview and its exact approved SHA-256 can be installed. Local, development, stable and downgrade updates are not qualified.");
        using var doc = await Metadata($"{Api}/tags/v{approvedVersion}", ct);
        var release = Parse(doc.RootElement);
        if (release == null || release.Version != approvedVersion || !release.CanInstall || release.Archive?.Sha256 != approvedArchiveSha256)
            throw new InvalidDataException("Approved release is unavailable, mutable, incompatible or differs from the approved digest. Refresh and review again.");
        return release;
    }

    static string? Str(JsonElement item, string property) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    static bool Flag(JsonElement item, string property, bool value) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(property, out var element) && element.ValueKind == (value ? JsonValueKind.True : JsonValueKind.False);

    static OnlineRelease? Parse(JsonElement release)
    {
        var tag = Str(release, "tag_name");
        if (tag == null || !tag.StartsWith('v') || !OnlineVersion.TryParse(tag[1..], out var v) || !Flag(release, "draft", false) ||
            !Flag(release, "prerelease", v.Stage != 2)) return null;
        var publishedText = Str(release, "published_at");
        if (!DateTimeOffset.TryParse(publishedText, out var published)) return null;
        var version = tag[1..];
        var file = $"library-{version}.zip";
        var archive = Asset(release, file, ArchiveLimit, tag);
        var checksum = Asset(release, file + ".sha256", 1024, tag);
        var manifestChecksum = Asset(release, $"library-{version}.manifest.sha256", 1024, tag);
        var immutable = Flag(release, "immutable", true);
        var block = v.Stage != 1 ? "Only preview bundles are currently qualified for installation." :
            !immutable ? "GitHub does not report an immutable release. Installation is blocked." :
            archive == null || checksum == null || manifestChecksum == null ? "Required ZIP, checksum sidecars or GitHub SHA-256 metadata is missing or invalid." : null;
        return new(version, tag, (Str(release, "body") ?? "")[..Math.Min((Str(release, "body") ?? "").Length, 16000)], published, immutable,
            archive, checksum, manifestChecksum, block == null, block, Web + "tag/" + tag);
    }

    static ReleaseAsset? Asset(JsonElement release, string name, long limit, string tag)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        var found = assets.EnumerateArray().Where(a => Str(a, "name") == name).ToArray();
        if (found.Length != 1) return null;
        var asset = found[0]; var digest = Str(asset, "digest");
        if (Str(asset, "state") != "uploaded" || Str(asset, "browser_download_url") != Web + "download/" + tag + "/" + name ||
            digest == null || !digest.StartsWith("sha256:", StringComparison.Ordinal) || !ValidDigest(digest[7..]) ||
            !asset.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number || !size.TryGetInt64(out var bytes) || bytes <= 0 || bytes > limit) return null;
        return new(name, bytes, digest[7..]);
    }

    static HttpRequestMessage Request(Uri uri, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("Library-Release-Checker/1.0");
        request.Headers.Accept.ParseAdd(accept);
        if (uri.Host == "api.github.com") request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        return request;
    }

    async Task<JsonDocument> Metadata(string url, CancellationToken ct)
    {
        using var request = Request(new Uri(url), "application/vnd.github+json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        using var output = new MemoryStream();
        await CopyBounded(response, output, MetadataLimit, null, ct);
        output.Position = 0;
        return await JsonDocument.ParseAsync(output, cancellationToken: ct);
    }

    public async Task Download(OnlineRelease release, ReleaseAsset asset, Stream destination, CancellationToken ct = default)
    {
        // Never follow arbitrary API-provided URLs. Redirects are constrained to GitHub-owned asset delivery hosts.
        if (!release.CanInstall || (asset != release.Archive && asset != release.Checksum && asset != release.ManifestChecksum) ||
            !OnlineVersion.TryParse(release.Version, out var v) || v.Stage != 1 || release.Tag != "v" + release.Version ||
            (asset.Name != $"library-{release.Version}.zip" && asset.Name != $"library-{release.Version}.zip.sha256" && asset.Name != $"library-{release.Version}.manifest.sha256") ||
            asset.Size <= 0 || asset.Size > ArchiveLimit || !ValidDigest(asset.Sha256))
            throw new InvalidDataException("Unapproved release asset.");
        var uri = new Uri(Web + "download/" + release.Tag + "/" + asset.Name);
        for (var redirect = 0; redirect <= 5; redirect++)
        {
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                uri.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com"))
                throw new InvalidDataException("Untrusted release asset redirect.");
            using var request = Request(uri, "application/octet-stream");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Redirect or HttpStatusCode.RedirectMethod or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var location = response.Headers.Location ?? throw new InvalidDataException("Missing release asset redirect.");
                uri = new Uri(uri, location); continue;
            }
            response.EnsureSuccessStatusCode();
            await CopyBounded(response, destination, asset.Size, asset.Size, ct); return;
        }
        throw new InvalidDataException("Release asset redirect limit exceeded.");
    }

    static async Task CopyBounded(HttpResponseMessage response, Stream output, long maxBytes, long? exact, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is long length && (length > maxBytes || (exact.HasValue && length != exact.Value)))
            throw new InvalidDataException("Unexpected response size.");
        using var stream = await response.Content.ReadAsStreamAsync(ct); byte[] buffer = new byte[128 * 1024]; long total = 0; int read;
        while ((read = await stream.ReadAsync(buffer, ct)) != 0)
        {
            total += read; if (total > maxBytes) throw new InvalidDataException("Response exceeded its approved size.");
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        if (exact.HasValue && total != exact.Value) throw new InvalidDataException("Incomplete release download.");
    }
}
