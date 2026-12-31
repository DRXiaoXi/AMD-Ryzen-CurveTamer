// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using CurveAlign.App.Startup;
using CurveAlign.Core.Configuration;
using Xunit;

namespace CurveAlign.Tests;

public sealed class UpdateTests
{
    [Theory]
    [InlineData("v1.0", "", false)]
    [InlineData("1.0.0", "", false)]
    [InlineData("1.0.1", "", true)]
    [InlineData("v1.1.0", "", true)]
    [InlineData("v1.1.0", "v1.1", false)]
    [InlineData("v1.1.1", "v1.1.0", true)]
    [InlineData("v0.99", "", false)]
    [InlineData("v1.1.0-rc", "", false)]
    [InlineData("garbage", "", false)]
    public void OffersOnlyNewStableVersions(string latest, string skipped, bool expected) =>
        Assert.Equal(expected, GitHubUpdateService.ShouldOffer("1.0", latest, skipped));

    [Theory]
    [InlineData("https://github.com.evil.example/DRXiaoXi/AMD-Ryzen-CurveTamer/releases/tag/v2.0")]
    [InlineData("https://github.com/other/repo/releases/tag/v1.2")]
    [InlineData("https://github.com/DRXiaoXi/AMD-Ryzen-CurveTamer/releases-fake")]
    [InlineData("https://github.com/DRXiaoXi/AMD-Ryzen-CurveTamer/releases/tag/../../other")]
    [InlineData("https://github.com/DRXiaoXi/AMD-Ryzen-CurveTamer/releases/download/v1.1/setup.exe")]
    [InlineData("file:///C:/temp/test.exe")]
    [InlineData(null)]
    public void RejectsUntrustedAndDirectDownloadLinks(string? url) =>
        Assert.Equal(GitHubUpdateService.Releases, GitHubUpdateService.ReleasePage(url));

    [Fact]
    public void ReadsOnlyTagReleasePageAndShortPlainText()
    {
        const string url = GitHubUpdateService.Releases + "/tag/v1.0.1";
        var json = JsonSerializer.Serialize(new { tag_name = "v1.0.1", html_url = url, body = new string('a', 900) });
        var info = Assert.IsType<ReleaseInfo>(GitHubUpdateService.Parse(json));
        Assert.Equal(url, info.Page);
        Assert.Equal("v1.0.1", info.Tag);
        Assert.Equal(601, info.Summary.Length);
        Assert.Null(GitHubUpdateService.Parse("{}"));
    }

    [Fact]
    public void ExistingSettingsDefaultToCheckingAndCanPersistOptOut()
    {
        var original = JsonSerializer.Deserialize<ProductSettings>("{}")!;
        Assert.True(original.CheckUpdatesAtStartup);
        var saved = original with { CheckUpdatesAtStartup = false, SkippedUpdateTag = "v1.2" };
        var loaded = JsonSerializer.Deserialize<ProductSettings>(JsonSerializer.Serialize(saved))!;
        Assert.False(loaded.CheckUpdatesAtStartup);
        Assert.False(GitHubUpdateService.ShouldOffer("1.0", "v1.2", loaded.SkippedUpdateTag));
        Assert.True(GitHubUpdateService.ShouldOffer("1.0", "v1.2", null));
    }
}
