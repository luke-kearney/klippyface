using Klippyface.Server.Services.Updates;

namespace Klippyface.Server.Tests;

/// <summary>Version comparison for the firmware and release update notices.</summary>
public class ReleaseVersionTests
{
    [Theory]
    [InlineData("0.9.0", "0.9.0")]
    [InlineData("v0.9.0", "0.9.0")]
    [InlineData("0.9.0+g1a2b3c4.dirty", "0.9.0")]
    [InlineData("0.9.0-dev.1a2b3c4", "0.9.0")]
    [InlineData(" 1.12.3 ", "1.12.3")]
    [InlineData("dev", null)]
    [InlineData("0.9", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_the_release_part_is_read(string? text, string? expected) =>
        Assert.Equal(expected, ReleaseVersion.Core(text));

    [Theory]
    [InlineData("0.9.0", "0.8.0", true)]
    [InlineData("0.10.0", "0.9.0", true)]     // numeric, not alphabetical
    [InlineData("1.0.0", "0.99.9", true)]
    [InlineData("0.9.0", "0.9.0", false)]
    [InlineData("0.9.0", "0.9.0+g1a2b3c4", false)]  // a dev build of the same release is not older
    [InlineData("0.8.0", "0.9.0", false)]
    [InlineData("0.9.0", "", false)]          // unknown firmware: say nothing
    [InlineData("nonsense", "0.9.0", false)]
    public void Newer_means_a_later_release(string candidate, string than, bool newer) =>
        Assert.Equal(newer, ReleaseVersion.IsNewer(candidate, than));

    [Fact]
    public void This_servers_version_is_readable() =>
        Assert.NotNull(ReleaseVersion.Core(ReleaseVersion.Current));

    [Fact]
    public void Latest_release_comes_from_the_tag_and_links_to_the_project()
    {
        var latest = UpdateChecker.ParseLatest(
            """{"tag_name": "v0.10.0", "prerelease": false, "draft": false, "html_url": "https://example.com/elsewhere"}""",
            DateTime.UnixEpoch);

        Assert.Equal("0.10.0", latest!.Version);
        // Built from the tag, never taken from the reply
        Assert.Equal("https://github.com/luke-kearney/klippyface/releases/tag/v0.10.0", latest.Url);
    }

    [Theory]
    [InlineData("""{"tag_name": "dev", "prerelease": true}""")]
    [InlineData("""{"tag_name": "v0.10.0", "prerelease": true}""")]
    [InlineData("""{"tag_name": "v0.10.0", "draft": true}""")]
    [InlineData("""{"tag_name": "latest"}""")]
    [InlineData("""{"message": "API rate limit exceeded"}""")]
    [InlineData("""[]""")]
    [InlineData("not json")]
    public void Replies_without_a_published_release_are_ignored(string json) =>
        Assert.Null(UpdateChecker.ParseLatest(json, DateTime.UnixEpoch));
}
