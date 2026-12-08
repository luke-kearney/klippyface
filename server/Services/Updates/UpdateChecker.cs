using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace Klippyface.Server.Services.Updates;

/// <summary>Klippyface:UpdateCheck. Turn it off to stop the server contacting GitHub.</summary>
public class UpdateCheckOptions
{
    public bool Enabled { get; set; } = true;
}

/// <summary>The newest published release, as far as the server knows.</summary>
public record LatestRelease(string Version, string Url, DateTime CheckedAt);

/// <summary>
/// Asks GitHub once a day for the project's latest release, so the Web UI can say
/// when a newer one exists. "Latest" leaves out pre-releases, so the rolling dev
/// build never counts. Failures are quiet: no internet just means no notice.
/// </summary>
public sealed class UpdateChecker(IHttpClientFactory http, IOptions<UpdateCheckOptions> options, ILogger<UpdateChecker> log)
    : BackgroundService
{
    public const string HttpClientName = "github-releases";
    public const string Repository = "luke-kearney/klippyface";
    private const string LatestUrl = $"https://api.github.com/repos/{Repository}/releases/latest";

    private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(1);

    public bool Enabled => options.Value.Enabled;

    /// <summary>Null until GitHub has answered, and always when the check is off.</summary>
    public LatestRelease? Latest { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Enabled)
        {
            log.LogInformation("Update check is off; the server won't contact GitHub");
            return;
        }

        try
        {
            await Task.Delay(StartDelay, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                var ok = await CheckAsync(stoppingToken);
                await Task.Delay(ok ? Interval : RetryAfterFailure, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down
        }
    }

    private async Task<bool> CheckAsync(CancellationToken ct)
    {
        try
        {
            var body = await http.CreateClient(HttpClientName).GetStringAsync(LatestUrl, ct);
            if (ParseLatest(body, DateTime.UtcNow) is not { } latest)
            {
                log.LogDebug("GitHub's latest release has no readable version");
                return false;
            }

            if (Latest?.Version != latest.Version && ReleaseVersion.IsNewer(latest.Version, ReleaseVersion.Current))
                log.LogInformation("Klippyface {Latest} is available (this is {Current}): {Url}",
                    latest.Version, ReleaseVersion.Current, latest.Url);
            Latest = latest;
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogDebug("Couldn't check for a newer release: {Message}", e.Message);
            return false;
        }
    }

    /// <summary>
    /// The release in GitHub's reply. Only its tag is used, and only if it reads as a
    /// version: the link is built here rather than taken from the reply.
    /// </summary>
    public static LatestRelease? ParseLatest(string json, DateTime checkedAt)
    {
        JsonNode? reply;
        try
        {
            reply = JsonNode.Parse(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }

        if (reply is not JsonObject release) return null;
        if (release["draft"]?.GetValueKind() == System.Text.Json.JsonValueKind.True) return null;
        if (release["prerelease"]?.GetValueKind() == System.Text.Json.JsonValueKind.True) return null;
        if (release["tag_name"] is not JsonValue tag || !tag.TryGetValue<string>(out var name)) return null;
        if (ReleaseVersion.Core(name) is not { } version) return null;

        return new LatestRelease(version, $"https://github.com/{Repository}/releases/tag/v{version}", checkedAt);
    }
}
