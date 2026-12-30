using System.Text.Json;
using Library.Execution;

namespace Library.Api;

public sealed class UpdateDiscovery : IDisposable
{
    readonly HttpClient http = GitHubReleases.CreateClient();
    readonly SemaphoreSlim gate = new(1, 1);
    readonly Dictionary<string, (DateTimeOffset CheckedAt, ReleaseCheck Result)> cache = new();

    public async Task<ReleaseCheck> Check(string channel)
    {
        GitHubReleases.ValidateChannel(channel);
        await gate.WaitAsync();
        try
        {
            // A common, bounded cache avoids repeated GitHub requests from tabs and
            // unauthenticated localhost callers. Failure never becomes "up to date".
            if (cache.TryGetValue(channel, out var previous) && DateTimeOffset.UtcNow - previous.CheckedAt < TimeSpan.FromMinutes(5))
                return previous.Result;
            ReleaseCheck result;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { result = await new GitHubReleases(http).Check(ReleaseInfo.Version, channel, deadline.Token); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException)
            { result = new(ReleaseInfo.Version, channel, null, "Could not verify GitHub release metadata. Current update status is unknown; check again later."); }
            cache[channel] = (DateTimeOffset.UtcNow, result);
            return result;
        }
        finally { gate.Release(); }
    }

    public void Dispose() { http.Dispose(); gate.Dispose(); }
}
