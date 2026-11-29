using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace CiscoTopology.WinForms;

public sealed record UpdateInfo(Version CurrentVersion, Version LatestVersion, string ReleaseUrl);

public static class GitHubUpdateChecker
{
    private const string LatestReleaseApi = "https://api.github.com/repos/eslamifar/cisconetscanner/releases/latest";

    public static async Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken = default)
    {
        using var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CiscoNetworkScanner/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.GetAsync(LatestReleaseApi, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitHub release check failed ({(int)response.StatusCode}). No public release may exist yet.");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        var tag = json.RootElement.GetProperty("tag_name").GetString()?.TrimStart('v', 'V');
        var url = json.RootElement.GetProperty("html_url").GetString();
        if (!Version.TryParse(tag?.Split('-')[0], out var latest) || string.IsNullOrWhiteSpace(url)) return null;
        var current = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0);
        return latest > current ? new(current, latest, url) : null;
    }

    public static void OpenRelease(UpdateInfo update) =>
        Process.Start(new ProcessStartInfo(update.ReleaseUrl) { UseShellExecute = true });
}
