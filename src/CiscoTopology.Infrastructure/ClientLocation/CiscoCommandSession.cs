using System.Text.RegularExpressions;
using CiscoTopology.Application;
using Renci.SshNet;

namespace CiscoTopology.Infrastructure.ClientLocation;

internal sealed partial class CiscoCommandSession : IDisposable
{
    private readonly SshClient _client;
    private readonly ShellStream _shell;

    public CiscoCommandSession(string host, int port, SshCredential credential)
    {
        var connection = new ConnectionInfo(host, port, credential.Username,
            new PasswordAuthenticationMethod(credential.Username, credential.Password))
        {
            Timeout = TimeSpan.FromSeconds(12)
        };

        _client = new SshClient(connection) { KeepAliveInterval = TimeSpan.FromSeconds(10) };
        _client.Connect();
        _shell = _client.CreateShellStream("xterm", 160, 50, 1600, 1000, 8192);
        EnterPrivilegedMode(credential.EnablePassword);
        Run("terminal length 0", TimeSpan.FromSeconds(8));
    }

    public string Run(string command, TimeSpan? timeout = null)
    {
        while (_shell.DataAvailable) _shell.Read();
        _shell.WriteLine(command);
        return StripCommandAndPrompt(ReadUntilPrompt(timeout ?? TimeSpan.FromSeconds(20)), command);
    }

    public string RunConfirmed(string command, TimeSpan? timeout = null)
    {
        while (_shell.DataAvailable) _shell.Read();
        _shell.WriteLine(command);
        var first = ReadUntilConfirmOrPrompt(timeout ?? TimeSpan.FromSeconds(20));
        if (PromptRegex().IsMatch(first)) return StripCommandAndPrompt(first, command);
        _shell.WriteLine(string.Empty);
        return StripCommandAndPrompt(first + ReadUntilPrompt(timeout ?? TimeSpan.FromSeconds(20)), command);
    }

    private string ReadUntilConfirmOrPrompt(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        var output = string.Empty;
        while (DateTime.UtcNow < deadline)
        {
            if (_shell.DataAvailable)
            {
                output += _shell.Read();
                var clean = StripAnsi(output);
                if (clean.Contains("[confirm]", StringComparison.OrdinalIgnoreCase) || PromptRegex().IsMatch(clean))
                    return clean;
            }
            Thread.Sleep(40);
        }
        throw new TimeoutException("مهلت دریافت پاسخ از Cisco CLI پایان یافت.");
    }

    private void EnterPrivilegedMode(string? enablePassword)
    {
        _shell.WriteLine(string.Empty);
        var prompt = ReadUntilPrompt(TimeSpan.FromSeconds(10));
        if (!prompt.TrimEnd().EndsWith('>')) return;
        if (string.IsNullOrWhiteSpace(enablePassword))
            throw new InvalidOperationException("برای اجرای فرمان‌ها رمز Enable لازم است.");

        _shell.WriteLine("enable");
        ReadUntil("Password:", TimeSpan.FromSeconds(5));
        _shell.WriteLine(enablePassword);
        if (!ReadUntilPrompt(TimeSpan.FromSeconds(8)).TrimEnd().EndsWith('#'))
            throw new InvalidOperationException("رمز Enable پذیرفته نشد.");
    }

    private string ReadUntilPrompt(TimeSpan timeout)
    {
        var output = ReadUntil(null, timeout);
        if (!PromptRegex().IsMatch(output)) throw new TimeoutException("پاسخ کامل از Cisco CLI دریافت نشد.");
        return output;
    }

    private string ReadUntil(string? expected, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        var output = string.Empty;
        while (DateTime.UtcNow < deadline)
        {
            if (_shell.DataAvailable)
            {
                output += _shell.Read();
                var clean = StripAnsi(output);
                if (expected is not null && clean.Contains(expected, StringComparison.OrdinalIgnoreCase)) return clean;
                if (expected is null && PromptRegex().IsMatch(clean)) return clean;
            }
            Thread.Sleep(40);
        }
        throw new TimeoutException("مهلت دریافت پاسخ از Cisco CLI پایان یافت.");
    }

    private static string StripCommandAndPrompt(string output, string command)
    {
        var lines = StripAnsi(output).Replace("\r", string.Empty).Split('\n').ToList();
        if (lines.Count > 0 && lines[0].Trim().Equals(command, StringComparison.OrdinalIgnoreCase)) lines.RemoveAt(0);
        if (lines.Count > 0 && PromptLineRegex().IsMatch(lines[^1].Trim())) lines.RemoveAt(lines.Count - 1);
        return string.Join('\n', lines).Trim();
    }

    private static string StripAnsi(string value) => AnsiRegex().Replace(value, string.Empty);

    public void Dispose()
    {
        _shell.Dispose();
        if (_client.IsConnected) _client.Disconnect();
        _client.Dispose();
    }

    [GeneratedRegex(@"(?m)[^\r\n]+[>#]\s*$")]
    private static partial Regex PromptRegex();
    [GeneratedRegex(@"^[^\r\n]+[>#]$")]
    private static partial Regex PromptLineRegex();
    [GeneratedRegex(@"\x1B(?:[@-Z\\-_]|\[[0-?]*[ -/]*[@-~])")]
    private static partial Regex AnsiRegex();
}
