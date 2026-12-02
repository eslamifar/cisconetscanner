using System.Reflection;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CiscoTopology.WinForms;

public static partial class RemoteErrorReporter
{
    private const string Endpoint = "https://api.eslamifar.com/api/v1/error-reports/batch";
    private const string EnrollmentEndpoint = "https://api.eslamifar.com/api/v1/clients/auto-enroll";
    private static readonly string RootDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CiscoTopology", "ErrorReports");
    private static readonly string PendingDirectory = Path.Combine(RootDirectory, "Pending");
    private static readonly string SettingsPath = Path.Combine(RootDirectory, "settings.json");
    private static readonly string CredentialPath = Path.Combine(RootDirectory, "credentials.json");
    private static readonly string InstallationIdPath = Path.Combine(RootDirectory, "installation-id.txt");
    private static readonly SemaphoreSlim UploadLock = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static bool IsEnabled => LoadSettings().Enabled;
    public static bool HasCredentials => LoadCredentials(CredentialPath, DataProtectionScope.CurrentUser) is not null;

    public static void SaveCredentials(string clientId, string clientSecret)
    {
        clientId = clientId.Trim();
        clientSecret = clientSecret.Trim();
        if (clientId.Length == 0 || clientSecret.Length == 0)
            throw new ArgumentException("Client ID and client secret are required.");
        Directory.CreateDirectory(RootDirectory);
        var clear = Encoding.UTF8.GetBytes(clientSecret);
        try
        {
            var encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            try
            {
                File.WriteAllText(CredentialPath, JsonSerializer.Serialize(new
                {
                    ClientId = clientId,
                    EncryptedClientSecret = Convert.ToBase64String(encrypted)
                }, JsonOptions));
            }
            finally { CryptographicOperations.ZeroMemory(encrypted); }
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
        ApplicationLog.Write("INFO", "RemoteErrorReporter", "Receiver credentials were saved using Windows DPAPI.");
    }

    public static void SetEnabled(bool enabled)
    {
        Directory.CreateDirectory(RootDirectory);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new ReporterSettings(enabled), JsonOptions));
        ApplicationLog.Write("INFO", "RemoteErrorReporter", $"Privacy-protected error reporting enabled={enabled}.");
    }

    public static async Task<bool> EnsureEnrollmentAsync()
    {
        if (HasCredentials) return true;
        try
        {
            Directory.CreateDirectory(RootDirectory);
            string installationId;
            if (File.Exists(InstallationIdPath) && Guid.TryParse(File.ReadAllText(InstallationIdPath).Trim(), out var saved))
                installationId = saved.ToString("D");
            else
            {
                installationId = Guid.NewGuid().ToString("D");
                File.WriteAllText(InstallationIdPath, installationId);
            }
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            using var response = await client.PostAsJsonAsync(EnrollmentEndpoint, new
            {
                applicationName = "Cisco Network Scanner",
                installationId
            });
            if (!response.IsSuccessStatusCode)
            {
                ApplicationLog.Write("WARNING", "RemoteErrorReporter",
                    $"Automatic enrollment failed with HTTP {(int)response.StatusCode}.");
                return false;
            }
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var clientId = json.RootElement.GetProperty("clientId").GetString();
            var clientSecret = json.RootElement.GetProperty("clientSecret").GetString();
            if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret)) return false;
            SaveCredentials(clientId, clientSecret);
            SetEnabled(true);
            return true;
        }
        catch (Exception ex)
        {
            ApplicationLog.Write("WARNING", "RemoteErrorReporter", "Automatic enrollment failed.", ex);
            return false;
        }
    }

    public static void Capture(Exception? exception, string component, string severity)
    {
        if (!IsEnabled) return;
        try
        {
            Queue(CreateReport(exception, component, severity));
            RequestUpload();
        }
        catch (Exception ex)
        {
            ApplicationLog.Write("WARNING", "RemoteErrorReporter", "Could not queue a remote error report.", ex);
        }
    }

    public static async Task<bool> RegisterApplicationAsync()
    {
        if (!IsEnabled) return false;
        var credentials = LoadCredentials(CredentialPath, DataProtectionScope.CurrentUser);
        if (credentials is null) return false;
        try
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schemaVersion = 1,
                reports = Array.Empty<object>()
            }, JsonOptions);
            using var request = CreateSignedRequest(credentials, body);
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            using var response = await client.SendAsync(request);
            // A correctly authenticated empty batch reaches validation and is rejected as BadRequest.
            var authenticated = response.IsSuccessStatusCode ||
                                response.StatusCode == System.Net.HttpStatusCode.BadRequest ||
                                response.StatusCode == System.Net.HttpStatusCode.Conflict;
            ApplicationLog.Write(authenticated ? "INFO" : "WARNING", "RemoteErrorReporter",
                authenticated ? "Receiver authentication test succeeded." :
                $"Receiver authentication test failed with HTTP {(int)response.StatusCode}.");
            return authenticated;
        }
        catch (Exception ex)
        {
            ApplicationLog.Write("WARNING", "RemoteErrorReporter", "Receiver authentication test failed.", ex);
            return false;
        }
    }

    public static void RequestUpload() => _ = Task.Run(async () => await UploadPendingAsync());

    private static async Task<bool> UploadPendingAsync()
    {
        if (!IsEnabled || !Directory.Exists(PendingDirectory)) return false;
        await UploadLock.WaitAsync();
        try
        {
            var credentials = LoadCredentials(CredentialPath, DataProtectionScope.CurrentUser);
            if (credentials is null)
            {
                ApplicationLog.Write("WARNING", "RemoteErrorReporter",
                    "Receiver credentials are unavailable on this installation; reports remain queued locally.");
                return false;
            }

            var files = Directory.EnumerateFiles(PendingDirectory, "*.json").Take(50).ToArray();
            if (files.Length == 0) return true;
            var reports = files.Select(path => JsonSerializer.Deserialize<RemoteReport>(File.ReadAllText(path), JsonOptions))
                .Where(report => report is not null).Cast<RemoteReport>().ToArray();
            if (reports.Length == 0) return false;

            var body = JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 1, reports }, JsonOptions);
            using var request = CreateSignedRequest(credentials, body);
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            using var response = await client.SendAsync(request);
            if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.Conflict)
            {
                ApplicationLog.Write("WARNING", "RemoteErrorReporter",
                    $"Receiver rejected the report batch with HTTP {(int)response.StatusCode}.");
                return false;
            }
            foreach (var file in files) TryDelete(file);
            ApplicationLog.Write("INFO", "RemoteErrorReporter", $"Uploaded {reports.Length} privacy-protected report(s).");
            return true;
        }
        catch (Exception ex)
        {
            ApplicationLog.Write("WARNING", "RemoteErrorReporter", "Remote report upload failed; reports remain queued.", ex);
            return false;
        }
        finally { UploadLock.Release(); }
    }

    private static HttpRequestMessage CreateSignedRequest(ReceiverCredentials credentials, byte[] body)
    {
        var endpoint = new Uri(Endpoint);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var nonce = Guid.NewGuid().ToString("D");
        var bodyHash = Convert.ToHexString(SHA256.HashData(body));
        var canonical = string.Join('\n', "POST", endpoint.AbsolutePath, timestamp, nonce, bodyHash);
        var signature = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(credentials.Secret),
            Encoding.UTF8.GetBytes(canonical)));
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Add("X-SSA-Client-Id", credentials.ClientId);
        request.Headers.Add("X-SSA-Timestamp", timestamp);
        request.Headers.Add("X-SSA-Nonce", nonce);
        request.Headers.Add("X-SSA-Signature", signature);
        return request;
    }

    private static ReceiverCredentials? LoadCredentials(string path, DataProtectionScope scope)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var root = json.RootElement;
            var clientId = root.GetProperty("ClientId").GetString();
            var encrypted = root.GetProperty("EncryptedClientSecret").GetString();
            if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(encrypted)) return null;
            var clear = ProtectedData.Unprotect(Convert.FromBase64String(encrypted), null, scope);
            try { return new(clientId, Encoding.UTF8.GetString(clear)); }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
        catch { return null; }
    }

    private static RemoteReport CreateReport(Exception? exception, string component, string severity)
    {
        var occurredAt = DateTimeOffset.UtcNow;
        var safeComponent = SafeComponentRegex().Replace(component.Split('.').LastOrDefault() ?? "Application", string.Empty);
        if (safeComponent.Length == 0) safeComponent = "Application";
        var exceptionType = exception is null ? "ApplicationRegistration" : string.Join(" > ",
            EnumerateExceptions(exception).Select(x => x.GetType().FullName).Where(x => !string.IsNullOrWhiteSpace(x)));
        var stack = SanitizeStackTrace(exception?.StackTrace);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join('|', safeComponent, exceptionType, stack))));
        return new(1, Guid.NewGuid().ToString("N"), occurredAt, occurredAt, 1, "Cisco Network Scanner",
            Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "Unknown", safeComponent[..Math.Min(80, safeComponent.Length)],
            "Application", severity is "Fatal" ? "Fatal" : "Error", exceptionType, stack, fingerprint,
            RuntimeInformation.OSDescription, Environment.Version.ToString());
    }

    private static string SanitizeStackTrace(string? stackTrace)
    {
        if (string.IsNullOrWhiteSpace(stackTrace)) return string.Empty;
        return string.Join(Environment.NewLine, stackTrace.Replace("\r", string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Take(12).Select(x => SourcePathRegex().Replace(x.Trim(), " in <source>:line $1"))
            .Select(x => UserPathRegex().Replace(x, "<user-path>"))
            .Select(x => UncPathRegex().Replace(x, "<network-path>"))
            .Select(x => Ipv4Regex().Replace(x, "<ip-address>"))
            .Select(x => Ipv6Regex().Replace(x, "<ip-address>"))
            .Select(x => EmailRegex().Replace(x, "<email>"))
            .Select(x => MacRegex().Replace(x, "<mac-address>"))
            .Select(x => UrlRegex().Replace(x, "<url>"))
            .Select(x => AccountRegex().Replace(x, "<account>")));
    }

    private static IEnumerable<Exception> EnumerateExceptions(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException) yield return current;
    }

    private static void Queue(RemoteReport report)
    {
        Directory.CreateDirectory(PendingDirectory);
        File.WriteAllText(Path.Combine(PendingDirectory, report.EventId + ".json"),
            JsonSerializer.Serialize(report, JsonOptions), Encoding.UTF8);
        foreach (var obsolete in Directory.EnumerateFiles(PendingDirectory, "*.json")
                     .OrderByDescending(File.GetLastWriteTimeUtc).Skip(100)) TryDelete(obsolete);
    }

    private static ReporterSettings LoadSettings()
    {
        try { return File.Exists(SettingsPath) ? JsonSerializer.Deserialize<ReporterSettings>(File.ReadAllText(SettingsPath)) ?? new(false) : new(false); }
        catch { return new(false); }
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch { } }

    private sealed record ReporterSettings(bool Enabled);
    private sealed record ReceiverCredentials(string ClientId, string Secret);
    private sealed record RemoteReport(int SchemaVersion, string EventId, DateTimeOffset FirstOccurredAtUtc,
        DateTimeOffset LastOccurredAtUtc, int Occurrences, string ApplicationName, string ApplicationVersion,
        string Component, string Category, string Severity, string ExceptionType, string SanitizedStackTrace,
        string Fingerprint, string OperatingSystem, string DotNetVersion);

    [GeneratedRegex(@"\s+in\s+.*?:line\s+(\d+)$", RegexOptions.IgnoreCase)] private static partial Regex SourcePathRegex();
    [GeneratedRegex(@"(?i)(?:[A-Z]:\\Users\\|/home/|/Users/)[^\\/\s]+") ] private static partial Regex UserPathRegex();
    [GeneratedRegex(@"\\\\[^\\\s]+\\[^\s]+", RegexOptions.IgnoreCase)] private static partial Regex UncPathRegex();
    [GeneratedRegex(@"(?<![\d.])(?:\d{1,3}\.){3}\d{1,3}(?![\d.])")] private static partial Regex Ipv4Regex();
    [GeneratedRegex(@"(?i)(?<![A-F0-9:])(?:[A-F0-9]{0,4}:){2,7}[A-F0-9]{0,4}(?![A-F0-9:])")] private static partial Regex Ipv6Regex();
    [GeneratedRegex(@"(?i)\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}\b")] private static partial Regex EmailRegex();
    [GeneratedRegex(@"(?i)(?<![A-F0-9])(?:[A-F0-9]{2}[:-]){5}[A-F0-9]{2}(?![A-F0-9])")] private static partial Regex MacRegex();
    [GeneratedRegex(@"(?i)\b(?:https?|ftp)://[^\s]+")] private static partial Regex UrlRegex();
    [GeneratedRegex(@"(?i)\b[A-Z0-9._-]+\\[A-Z0-9._$-]+\b")] private static partial Regex AccountRegex();
    [GeneratedRegex(@"[^A-Za-z0-9_-]")] private static partial Regex SafeComponentRegex();
}
