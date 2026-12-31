// SPDX-License-Identifier: GPL-3.0-only
using System.Net.Http;
using System.Text.Json;
using CurveAlign.Core;

namespace CurveAlign.App.Startup;

internal sealed record ReleaseInfo(string Tag, string Page, string Summary);

internal static class GitHubUpdateService
{
    private const string Latest = "https://api.github.com/repos/DRXiaoXi/AMD-Ryzen-CurveTamer/releases/latest";
    internal const string Releases = "https://github.com/DRXiaoXi/AMD-Ryzen-CurveTamer/releases";
    internal const string Quark = "https://pan.quark.cn/s/edcd7579a26a";
    internal const string Code = "Fhmq";

    internal static async Task<ReleaseInfo?> CheckAsync()
    {
        try
        {
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            {
                Timeout = TimeSpan.FromSeconds(6),
                MaxResponseContentBufferSize = 512 * 1024,
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CurveTamer/" + ProductInfo.Version);
            using var response = await client.GetAsync(Latest).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            return Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
            JsonException or InvalidOperationException or FormatException or System.IO.IOException)
        {
            return null;
        }
    }

    private static Version? StableVersion(string? tag)
    {
        if (string.IsNullOrEmpty(tag) || tag.Length > 40)
            return null;
        var number = tag[0] is 'v' or 'V' ? tag[1..] : tag;
        if (number.Any(c => !char.IsAsciiDigit(c) && c != '.') ||
            !Version.TryParse(number, out var value) || value.Revision >= 0)
            return null;
        return new Version(value.Major, value.Minor, Math.Max(0, value.Build));
    }

    internal static bool ShouldOffer(string current, string latest, string? skipped) =>
        StableVersion(current) is { } installed && StableVersion(latest) is { } available &&
        available > installed && available != StableVersion(skipped);

    internal static string ReleasePage(string? url)
    {
        const string prefix = Releases + "/tag/";
        return url != null && url.StartsWith(prefix, StringComparison.Ordinal) &&
            StableVersion(url[prefix.Length..]) != null ? url : Releases;
    }

    internal static ReleaseInfo? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string Field(string name) => root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
                ? field.GetString() ?? "" : "";
        var tag = Field("tag_name");
        if (StableVersion(tag) == null)
            return null;
        var body = Field("body").Trim();
        return new(tag, ReleasePage(Field("html_url")), body.Length > 600 ? body[..600] + "…" : body);
    }
}
