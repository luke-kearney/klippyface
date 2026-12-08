using Klippyface.Server.Services.Updates;

namespace Klippyface.Server.Api;

public static class VersionApi
{
    public static WebApplication MapVersionApi(this WebApplication app)
    {
        app.MapGet("/api/version", (UpdateChecker updates) =>
        {
            var latest = updates.Latest;
            return new
            {
                Version = ReleaseVersion.Current,
                Release = ReleaseVersion.Core(ReleaseVersion.Current),
                UpdateCheck = updates.Enabled,
                Latest = latest?.Version,
                LatestUrl = latest?.Url,
                UpdateAvailable = latest is not null && ReleaseVersion.IsNewer(latest.Version, ReleaseVersion.Current),
            };
        });
        return app;
    }
}
