using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace CiscoTopology.WinForms;

public sealed record UpdateInfo(Version CurrentVersion, Version LatestVersion, string ReleaseUrl,
    string InstallerName, Uri InstallerUrl, long? InstallerSize, string? Sha256Digest);

public sealed record UpdateDownloadProgress(long BytesReceived, long? TotalBytes)
{
    public int? Percentage => TotalBytes is > 0
        ? (int)Math.Clamp(BytesReceived * 100 / TotalBytes.Value, 0, 100)
        : null;
}

public static class GitHubUpdateChecker
{
    private const string LatestReleaseApi = "https://api.github.com/repos/eslamifar/cisconetscanner/releases/latest";
    private const string InstallerSuffix = "-win-x64-setup.exe";

    public static async Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken = default)
    {
        using var client = CreateClient();
        using var response = await client.GetAsync(LatestReleaseApi, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitHub release check failed ({(int)response.StatusCode}). No public release may exist yet.");

        using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        var root = json.RootElement;
        var tag = root.GetProperty("tag_name").GetString()?.TrimStart('v', 'V');
        var releaseUrl = root.GetProperty("html_url").GetString();
        if (!Version.TryParse(tag?.Split('-')[0], out var latest) || string.IsNullOrWhiteSpace(releaseUrl)) return null;
        var current = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0);
        if (latest <= current) return null;

        var asset = root.GetProperty("assets").EnumerateArray().FirstOrDefault(x =>
            (x.GetProperty("name").GetString() ?? string.Empty).EndsWith(InstallerSuffix, StringComparison.OrdinalIgnoreCase));
        if (asset.ValueKind == JsonValueKind.Undefined)
            throw new InvalidOperationException("The latest release does not contain a Windows Setup asset.");
        var name = asset.GetProperty("name").GetString();
        var downloadUrl = asset.GetProperty("browser_download_url").GetString();
        if (string.IsNullOrWhiteSpace(name) || !Uri.TryCreate(downloadUrl, UriKind.Absolute, out var installerUrl))
            throw new InvalidOperationException("The Windows Setup asset has invalid download metadata.");
        long? size = asset.TryGetProperty("size", out var sizeElement) ? sizeElement.GetInt64() : null;
        var digest = asset.TryGetProperty("digest", out var digestElement) ? digestElement.GetString() : null;
        return new(current, latest, releaseUrl, name, installerUrl, size, NormalizeSha256(digest));
    }

    public static async Task<string> DownloadInstallerAsync(UpdateInfo update,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(Path.GetTempPath(), "CiscoNetworkScanner", "Updates");
        Directory.CreateDirectory(directory);
        var destination = Path.Combine(directory, Path.GetFileName(update.InstallerName));
        var partial = destination + ".download";
        TryDelete(partial);
        try
        {
            using var client = CreateClient();
            using var response = await client.GetAsync(update.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? update.InstallerSize;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using (var target = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[81920];
                long received = 0;
                while (true)
                {
                    var count = await source.ReadAsync(buffer, cancellationToken);
                    if (count == 0) break;
                    await target.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                    received += count;
                    progress?.Report(new(received, total));
                }
                await target.FlushAsync(cancellationToken);
                if (total is > 0 && received != total.Value)
                    throw new InvalidDataException("The downloaded Setup file is incomplete.");
            }
            if (update.Sha256Digest is not null)
                await VerifySha256Async(partial, update.Sha256Digest, cancellationToken);
            File.Move(partial, destination, true);
            return destination;
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CiscoNetworkScanner/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static string? NormalizeSha256(string? digest) =>
        digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true
            ? digest[7..].Trim().ToUpperInvariant() : null;

    private static async Task VerifySha256Async(string path, string expected, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Setup SHA-256 verification failed.");
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
