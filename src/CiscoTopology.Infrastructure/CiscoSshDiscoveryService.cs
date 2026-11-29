using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using CiscoTopology.Application;
using CiscoTopology.Domain;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace CiscoTopology.Infrastructure;

public sealed class CiscoSshDiscoveryService(ILogger<CiscoSshDiscoveryService> logger, IDbContextFactory<NetworkDbContext> dbFactory, IDataProtectionProvider dataProtectionProvider) : IDiscoveryJobService
{
    private readonly ConcurrentDictionary<Guid, JobState> _jobs = new();
    private readonly IDataProtector _protector = dataProtectionProvider.CreateProtector("CiscoTopology.DiscoveryCredentials.v1");

    public DiscoveryJobResult Start(StartDiscoveryCommand command) => StartInternal(command, null, 1);

    private DiscoveryJobResult StartInternal(StartDiscoveryCommand command, Guid? operationId, int revision)
    {
        var name = string.IsNullOrWhiteSpace(command.Name) ? $"Discovery {DateTime.Now:yyyy-MM-dd HH:mm}" : command.Name.Trim();
        var id = Guid.NewGuid();
        var job = new JobState(id, operationId ?? id, revision, name, command.IpAddress);
        _jobs[job.Id] = job;
        Persist(job.Snapshot(), command);
        _ = Task.Run(() => Execute(job, command));
        return job.Snapshot();
    }

    public DiscoveryJobResult? Get(Guid jobId)
    {
        if (_jobs.TryGetValue(jobId, out var job)) return job.Snapshot();
        using var db = dbFactory.CreateDbContext();
        var entity = db.DiscoveryRuns.AsNoTracking().SingleOrDefault(x => x.Id == jobId);
        return Deserialize(entity?.ResultJson);
    }

    public IReadOnlyCollection<DiscoveryJobSummary> List()
    {
        using var db = dbFactory.CreateDbContext();
        return db.DiscoveryRuns.AsNoTracking().OrderByDescending(x => x.CreatedAt).AsEnumerable()
            .GroupBy(x => x.OperationId == Guid.Empty ? x.Id : x.OperationId)
            .Select(group => ToSummary(group.OrderByDescending(x => x.Revision).First(), group.Count()))
            .OrderByDescending(x => x.CreatedAt).Take(200).ToList();
    }

    public IReadOnlyCollection<DiscoveryJobSummary> Revisions(Guid jobId)
    {
        using var db = dbFactory.CreateDbContext();
        var source = db.DiscoveryRuns.AsNoTracking().SingleOrDefault(x => x.Id == jobId);
        if (source is null) return [];
        var operationId = source.OperationId == Guid.Empty ? source.Id : source.OperationId;
        return db.DiscoveryRuns.AsNoTracking().Where(x => x.OperationId == operationId || x.Id == operationId)
            .OrderByDescending(x => x.Revision).AsEnumerable().Select(x => ToSummary(x, 0)).ToList();
    }

    public DiscoveryJobResult? Rename(Guid jobId, string name)
    {
        var cleanName = name.Trim();
        using var db = dbFactory.CreateDbContext();
        var source = db.DiscoveryRuns.SingleOrDefault(x => x.Id == jobId);
        if (source is null) return null;
        var operationId = source.OperationId == Guid.Empty ? source.Id : source.OperationId;
        var entities = db.DiscoveryRuns.Where(x => x.OperationId == operationId || x.Id == operationId).ToList();
        foreach (var entity in entities) { entity.Name = cleanName; var result = Deserialize(entity.ResultJson); if (result is not null) entity.ResultJson = JsonSerializer.Serialize(result with { Name = cleanName }, JsonOptions); }
        foreach (var active in _jobs.Values.Where(x => x.OperationId == operationId)) active.Rename(cleanName);
        db.SaveChanges();
        return Get(jobId) is { } current ? current with { Name = cleanName } : null;
    }

    public bool Delete(Guid jobId)
    {
        using var db = dbFactory.CreateDbContext();
        var source = db.DiscoveryRuns.SingleOrDefault(x => x.Id == jobId);
        if (source is null) return false;
        var operationId = source.OperationId == Guid.Empty ? source.Id : source.OperationId;
        if (_jobs.Values.Any(x => x.OperationId == operationId && !x.IsTerminal)) return false;
        foreach (var key in _jobs.Where(x => x.Value.OperationId == operationId).Select(x => x.Key).ToList()) _jobs.TryRemove(key, out _);
        db.DiscoveryRuns.RemoveRange(db.DiscoveryRuns.Where(x => x.OperationId == operationId || x.Id == operationId));
        db.SaveChanges();
        return true;
    }

    public DiscoveryJobResult? Rerun(Guid jobId)
    {
        using var db = dbFactory.CreateDbContext();
        var source = db.DiscoveryRuns.AsNoTracking().SingleOrDefault(x => x.Id == jobId);
        if (source is null || (source.ProtectedCredentialProfiles is null && (source.ProtectedUsername is null || source.ProtectedPassword is null))) return null;
        try
        {
            var operationId = source.OperationId == Guid.Empty ? source.Id : source.OperationId;
            var revision = db.DiscoveryRuns.Where(x => x.OperationId == operationId || x.Id == operationId).Max(x => x.Revision) + 1;
            var credentials = source.ProtectedCredentialProfiles is not null
                ? JsonSerializer.Deserialize<List<DiscoveryCredential>>(_protector.Unprotect(source.ProtectedCredentialProfiles), JsonOptions) ?? []
                : [new(_protector.Unprotect(source.ProtectedUsername!), _protector.Unprotect(source.ProtectedPassword!), source.ProtectedEnablePassword is null ? null : _protector.Unprotect(source.ProtectedEnablePassword))];
            if (credentials.Count == 0) return null;
            var primary = credentials[0];
            var command = new StartDiscoveryCommand(source.Name, source.IpAddress, source.Port, primary.Username, primary.Password, primary.EnablePassword, source.MaxDepth, source.DiscoveryProtocol, credentials.Skip(1).ToList());
            return StartInternal(command, operationId, revision);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Stored credentials could not be unprotected for operation {OperationId}", source.OperationId);
            return null;
        }
    }

    private static DiscoveryJobSummary ToSummary(DiscoveryRun entity, int revisionCount)
    {
        var result = Deserialize(entity.ResultJson);
        return new(entity.Id, entity.OperationId == Guid.Empty ? entity.Id : entity.OperationId, entity.Revision, revisionCount, entity.Name, entity.Status, entity.Stage, entity.IpAddress, entity.CreatedAt, entity.CompletedAt, result?.Network?.DiscoveredCount ?? 0, result?.Network?.FailedCount ?? 0);
    }

    private void Execute(JobState job, StartDiscoveryCommand command)
    {
        var devices = new List<CiscoDeviceResult>();
        var links = new List<CiscoLinkResult>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queued = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { command.IpAddress };
        var queue = new Queue<QueueItem>();
        queue.Enqueue(new(command.IpAddress, 0, command.IpAddress));

        try
        {
            while (queue.Count > 0)
            {
                var item = queue.Dequeue();
                if (!visited.Add(item.IpAddress)) continue;
                UpdateJob(job, "discovering", $"در حال بررسی {item.IpAddress} — دستگاه {visited.Count}", devices, links);

                try
                {
                    var result = DiscoverSingle(item.IpAddress, command);
                    devices.Add(result.Device);
                    foreach (var neighbor in result.Neighbors)
                    {
                        if (!links.Any(x => SameLink(x, result.Device, neighbor)))
                            links.Add(new(result.Device.Hostname, result.Device.ManagementIp, neighbor.LocalPort, neighbor.DeviceName, neighbor.IpAddress, neighbor.RemotePort, neighbor.Protocol));

                        if (neighbor.IsCisco && item.Depth < command.MaxDepth && !string.IsNullOrWhiteSpace(neighbor.IpAddress) && queued.Add(neighbor.IpAddress))
                            queue.Enqueue(new(neighbor.IpAddress, item.Depth + 1, neighbor.DeviceName));
                    }
                    UpdateJob(job, "discovering", $"{devices.Count} دستگاه کشف شد؛ {queue.Count} دستگاه در صف", devices, links);
                }
                catch (Exception ex) when (item.Depth > 0)
                {
                    var friendly = FriendlyError(ex);
                    devices.Add(new(item.ExpectedName, item.IpAddress, null, null, null, null, 0, 0, [], [], "failed", friendly.Message));
                    UpdateJob(job, "discovering", $"اتصال به {item.ExpectedName} ناموفق بود؛ ادامه کشف شبکه", devices, links);
                }
            }

            var network = new CiscoNetworkResult(devices, links, devices.Count(x => x.Status == "online"), devices.Count(x => x.Status == "failed"));
            job.Complete(devices.First(), network);
            Persist(job.Snapshot());
        }
        catch (Exception ex)
        {
            var friendly = FriendlyError(ex);
            if (ex is not SshAuthenticationException and not PrivilegeException and not UnsupportedDeviceException and not SshOperationTimeoutException and not SshConnectionException and not SocketException and not TimeoutException and not SshException)
                logger.LogError(ex, "Unexpected discovery failure for {IpAddress}", command.IpAddress);
            job.Fail(friendly.Code, friendly.Message);
            Persist(job.Snapshot());
        }
    }

    private void UpdateJob(JobState job, string status, string stage, IReadOnlyCollection<CiscoDeviceResult> devices, IReadOnlyCollection<CiscoLinkResult> links)
    {
        job.Update(status, stage, devices, links);
        Persist(job.Snapshot());
    }

    private void Persist(DiscoveryJobResult snapshot, StartDiscoveryCommand? command = null)
    {
        using var db = dbFactory.CreateDbContext();
        var entity = db.DiscoveryRuns.SingleOrDefault(x => x.Id == snapshot.JobId);
        if (entity is null)
        {
            entity = new DiscoveryRun { Id = snapshot.JobId, OperationId = snapshot.OperationId, Revision = snapshot.Revision, Name = snapshot.Name, IpAddress = snapshot.IpAddress, Status = snapshot.Status, Stage = snapshot.Stage, CreatedAt = snapshot.CreatedAt };
            db.DiscoveryRuns.Add(entity);
        }
        if (command is not null)
        {
            entity.Port = command.Port; entity.MaxDepth = command.MaxDepth; entity.DiscoveryProtocol = command.DiscoveryProtocol;
            entity.ProtectedUsername = _protector.Protect(command.Username); entity.ProtectedPassword = _protector.Protect(command.Password);
            entity.ProtectedEnablePassword = string.IsNullOrEmpty(command.EnablePassword) ? null : _protector.Protect(command.EnablePassword);
            entity.ProtectedCredentialProfiles = _protector.Protect(JsonSerializer.Serialize(command.Credentials, JsonOptions));
        }
        entity.Name = snapshot.Name;
        entity.Status = snapshot.Status;
        entity.Stage = snapshot.Stage;
        entity.CompletedAt = snapshot.CompletedAt;
        entity.ErrorCode = snapshot.ErrorCode;
        entity.ErrorMessage = snapshot.ErrorMessage;
        entity.ResultJson = JsonSerializer.Serialize(snapshot, JsonOptions);
        db.SaveChanges();
    }

    private static DiscoveryJobResult? Deserialize(string? json) => string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<DiscoveryJobResult>(json, JsonOptions);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private DiscoveryResult DiscoverSingle(string ipAddress, StartDiscoveryCommand command)
    {
        SshAuthenticationException? lastAuthenticationError = null;
        foreach (var credential in command.Credentials)
        {
            try { return DiscoverSingle(ipAddress, command, credential); }
            catch (SshAuthenticationException ex) { lastAuthenticationError = ex; }
        }
        throw lastAuthenticationError ?? new SshAuthenticationException("None of the supplied SSH credentials were accepted.");
    }

    private DiscoveryResult DiscoverSingle(string ipAddress, StartDiscoveryCommand command, DiscoveryCredential credential)
    {
        var connection = new ConnectionInfo(ipAddress, command.Port, credential.Username,
            new PasswordAuthenticationMethod(credential.Username, credential.Password)) { Timeout = TimeSpan.FromSeconds(12) };
        using var client = new SshClient(connection) { KeepAliveInterval = TimeSpan.FromSeconds(10) };
        client.Connect();
        if (!client.IsConnected) throw new SshConnectionException("SSH connection was not established.");

        using var shell = client.CreateShellStream("xterm", 160, 50, 1600, 1000, 8192);
        shell.WriteLine(string.Empty);
        var prompt = ReadUntilPrompt(shell, TimeSpan.FromSeconds(10));
        if (prompt.TrimEnd().EndsWith('>') && !string.IsNullOrWhiteSpace(credential.EnablePassword))
        {
            shell.WriteLine("enable");
            ReadUntil(shell, "Password:", TimeSpan.FromSeconds(5));
            shell.WriteLine(credential.EnablePassword);
            prompt = ReadUntilPrompt(shell, TimeSpan.FromSeconds(8));
            if (!prompt.TrimEnd().EndsWith('#')) throw new PrivilegeException("Enable authentication failed.");
        }

        RunCommand(shell, "terminal length 0", TimeSpan.FromSeconds(8));
        var version = RunCommand(shell, "show version", TimeSpan.FromSeconds(30));
        if (!LooksLikeCisco(version)) throw new UnsupportedDeviceException("Not a recognized Cisco device.");

        var hostnameOutput = RunCommand(shell, "show running-config | include ^hostname", TimeSpan.FromSeconds(15));
        var ipBrief = RunCommand(shell, "show ip interface brief", TimeSpan.FromSeconds(25));
        var inventory = RunCommand(shell, "show inventory", TimeSpan.FromSeconds(25));
        var interfaceStatus = RunCommand(shell, "show interfaces status", TimeSpan.FromSeconds(30));
        var switchport = RunCommand(shell, "show interfaces switchport", TimeSpan.FromSeconds(45));
        var vlanBrief = RunCommand(shell, "show vlan brief", TimeSpan.FromSeconds(25));
        var cdp = command.DiscoveryProtocol is "both" or "cdp" ? RunCommand(shell, "show cdp neighbors detail", TimeSpan.FromSeconds(35)) : string.Empty;
        var lldp = command.DiscoveryProtocol is "both" or "lldp" ? RunCommand(shell, "show lldp neighbors detail", TimeSpan.FromSeconds(35)) : string.Empty;

        var device = ParseDevice(ipAddress, prompt, version, hostnameOutput, ipBrief, inventory, interfaceStatus, switchport, vlanBrief);
        var neighbors = ParseCdp(cdp).Concat(ParseLldp(lldp))
            .GroupBy(x => $"{InterfaceKey(x.LocalPort)}|{x.DeviceName}|{InterfaceKey(x.RemotePort)}", StringComparer.OrdinalIgnoreCase)
            .Select(x => x.First()).ToList();
        client.Disconnect();
        return new(device, neighbors);
    }

    private static CiscoDeviceResult ParseDevice(string managementIp, string prompt, string version, string hostnameOutput, string ipBrief, string inventory, string interfaceStatus, string switchport, string vlanBrief)
    {
        var hostname = Match(hostnameOutput, @"(?mi)^hostname\s+(\S+)") ?? Match(prompt, @"(?m)^([^\r\n]+?)[>#]\s*$")?.Trim() ?? managementIp;
        var model = Match(inventory, @"(?mi)^PID:\s*([^,\s]+)") ?? Match(version, @"(?mi)^cisco\s+(\S+)\s+.*processor");
        var serial = Match(version, @"(?mi)Processor board ID\s+(\S+)") ?? Match(inventory, @"(?mi)SN:\s*([^,\s]+)");
        var osVersion = Match(version, @"(?mi)Cisco IOS XE Software, Version\s+([^,\r\n]+)") ?? Match(version, @"(?mi)Cisco IOS Software.*?Version\s+([^,\s]+)");
        var uptime = Match(version, @"(?mi)^\S+ uptime is\s+(.+)$")?.Trim();
        var statusMap = ParseInterfaceStatus(interfaceStatus);
        var switchportMap = ParseSwitchports(switchport);
        var interfaces = ParseInterfaces(ipBrief, statusMap, switchportMap);
        var vlans = ParseVlans(vlanBrief);
        return new(hostname, managementIp, model, serial, osVersion, uptime, interfaces.Count,
            interfaces.Count(x => x.Status.Equals("up", StringComparison.OrdinalIgnoreCase) && x.Protocol.Equals("up", StringComparison.OrdinalIgnoreCase)), interfaces, vlans, "online", null);
    }

    private static List<CiscoInterfaceResult> ParseInterfaces(string output, Dictionary<string, InterfaceStatusInfo> statuses, Dictionary<string, SwitchportInfo> switchports)
    {
        var result = new List<CiscoInterfaceResult>();
        foreach (var rawLine in output.Replace("\r", string.Empty).Split('\n'))
        {
            var parts = Regex.Split(rawLine.Trim(), @"\s+");
            if (parts.Length < 6 || parts[0].Equals("Interface", StringComparison.OrdinalIgnoreCase)) continue;
            var key = InterfaceKey(parts[0]);
            statuses.TryGetValue(key, out var statusInfo);
            switchports.TryGetValue(key, out var switchInfo);
            var protocol = parts[^1];
            var status = string.Join(' ', parts.Skip(4).Take(parts.Length - 5));
            var mode = switchInfo?.Mode ?? statusInfo?.Mode ?? (key.StartsWith("Vl", StringComparison.OrdinalIgnoreCase) ? "svi" : "unknown");
            result.Add(new(parts[0], parts[1], status, protocol, statusInfo?.Description, mode, switchInfo?.AccessVlan ?? statusInfo?.AccessVlan, switchInfo?.NativeVlan, switchInfo?.AllowedVlans));
        }
        return result;
    }

    private static Dictionary<string, InterfaceStatusInfo> ParseInterfaceStatus(string output)
    {
        var result = new Dictionary<string, InterfaceStatusInfo>(StringComparer.OrdinalIgnoreCase);
        var states = new HashSet<string>(["connected", "notconnect", "disabled", "err-disabled", "inactive", "monitoring", "sfpAbsent", "noOperMem"], StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Replace("\r", string.Empty).Split('\n'))
        {
            var parts = Regex.Split(line.Trim(), @"\s+");
            if (parts.Length < 4 || parts[0].Equals("Port", StringComparison.OrdinalIgnoreCase)) continue;
            var statusIndex = Array.FindIndex(parts, 1, x => states.Contains(x));
            if (statusIndex < 1 || statusIndex + 1 >= parts.Length) continue;
            var vlanToken = parts[statusIndex + 1];
            var mode = vlanToken.Equals("trunk", StringComparison.OrdinalIgnoreCase) ? "trunk" : vlanToken.Equals("routed", StringComparison.OrdinalIgnoreCase) ? "routed" : int.TryParse(vlanToken, out _) ? "access" : "unknown";
            result[InterfaceKey(parts[0])] = new(string.Join(' ', parts.Skip(1).Take(statusIndex - 1)), mode, int.TryParse(vlanToken, out var vlan) ? vlan : null);
        }
        return result;
    }

    private static Dictionary<string, SwitchportInfo> ParseSwitchports(string output)
    {
        var result = new Dictionary<string, SwitchportInfo>(StringComparer.OrdinalIgnoreCase);
        var matches = Regex.Matches(output, @"(?ms)^Name:\s*(\S+)\s*(.*?)(?=^Name:|\z)");
        foreach (Match block in matches)
        {
            var name = block.Groups[1].Value;
            var body = block.Groups[2].Value;
            var enabled = Match(body, @"(?mi)^Switchport:\s*(\S+)");
            var operational = Match(body, @"(?mi)^Operational Mode:\s*(.+)$")?.Trim().ToLowerInvariant();
            var administrative = Match(body, @"(?mi)^Administrative Mode:\s*(.+)$")?.Trim().ToLowerInvariant();
            var mode = enabled?.Equals("Disabled", StringComparison.OrdinalIgnoreCase) == true ? "routed" : operational?.Contains("trunk") == true ? "trunk" : operational?.Contains("access") == true ? "access" : administrative?.Contains("trunk") == true ? "trunk" : administrative?.Contains("access") == true ? "access" : "unknown";
            result[InterfaceKey(name)] = new(mode, ParseLeadingInt(Match(body, @"(?mi)^Access Mode VLAN:\s*(\d+)")), ParseLeadingInt(Match(body, @"(?mi)^Trunking Native Mode VLAN:\s*(\d+)")), Match(body, @"(?mi)^Trunking VLANs Enabled:\s*(.+)$")?.Trim());
        }
        return result;
    }

    private static List<CiscoVlanResult> ParseVlans(string output)
    {
        var result = new List<CiscoVlanResult>();
        foreach (var line in output.Replace("\r", string.Empty).Split('\n'))
        {
            var match = Regex.Match(line, @"^\s*(\d+)\s+(\S+)\s+(active|act/unsup|suspend|shutdown)", RegexOptions.IgnoreCase);
            if (match.Success && int.TryParse(match.Groups[1].Value, out var id)) result.Add(new(id, match.Groups[2].Value, match.Groups[3].Value));
        }
        return result;
    }

    private static IEnumerable<NeighborInfo> ParseCdp(string output)
    {
        foreach (var block in Regex.Split(output, @"(?m)^-+\s*$"))
        {
            var device = Match(block, @"(?mi)^Device ID:\s*(\S+)");
            var local = Match(block, @"(?mi)^Interface:\s*([^,]+)");
            var remote = Match(block, @"(?mi)Port ID \(outgoing port\):\s*(\S+)");
            if (device is null || local is null || remote is null) continue;
            var platform = Match(block, @"(?mi)^Platform:\s*([^,\r\n]+)") ?? string.Empty;
            yield return new(device, Match(block, @"(?mi)IP(?:v4)? address:\s*(\d{1,3}(?:\.\d{1,3}){3})"), local.Trim(), remote.Trim(), "CDP", IsCiscoText(platform));
        }
    }

    private static IEnumerable<NeighborInfo> ParseLldp(string output)
    {
        foreach (var block in Regex.Split(output, @"(?m)^-+\s*$"))
        {
            var device = Match(block, @"(?mi)^System Name:\s*(\S+)");
            var local = Match(block, @"(?mi)^Local Intf:\s*(\S+)");
            var remote = Match(block, @"(?mi)^Port id:\s*(\S+)");
            if (device is null || local is null || remote is null) continue;
            var ip = Match(block, @"(?mi)(?:Management Address|IP):\s*(\d{1,3}(?:\.\d{1,3}){3})");
            var description = Match(block, @"(?mis)^System Description:\s*(.+?)(?=^Time remaining:|^System Capabilities:|^Management Addresses:|\z)") ?? string.Empty;
            yield return new(device, ip, local, remote, "LLDP", IsCiscoText(description));
        }
    }

    private static bool SameLink(CiscoLinkResult link, CiscoDeviceResult source, NeighborInfo neighbor) =>
        (link.SourceIp.Equals(source.ManagementIp, StringComparison.OrdinalIgnoreCase) && InterfaceKey(link.SourcePort) == InterfaceKey(neighbor.LocalPort)) ||
        (!string.IsNullOrWhiteSpace(neighbor.IpAddress) && link.SourceIp.Equals(neighbor.IpAddress, StringComparison.OrdinalIgnoreCase) && link.TargetIp?.Equals(source.ManagementIp, StringComparison.OrdinalIgnoreCase) == true);

    private static string ReadUntilPrompt(ShellStream shell, TimeSpan timeout) { var output = ReadUntil(shell, null, timeout); if (!PromptRegex.IsMatch(output)) throw new TimeoutException(); return output; }
    private static string ReadUntil(ShellStream shell, string? expected, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout; var output = string.Empty;
        while (DateTime.UtcNow < deadline) { if (shell.DataAvailable) { output += shell.Read(); var clean = StripAnsi(output); if (expected is not null && clean.Contains(expected, StringComparison.OrdinalIgnoreCase)) return clean; if (expected is null && PromptRegex.IsMatch(clean)) return clean; } Thread.Sleep(40); }
        throw new TimeoutException();
    }
    private static string RunCommand(ShellStream shell, string command, TimeSpan timeout) { while (shell.DataAvailable) shell.Read(); shell.WriteLine(command); return StripCommandAndPrompt(ReadUntilPrompt(shell, timeout), command); }
    private static string StripCommandAndPrompt(string output, string command) { var lines = StripAnsi(output).Replace("\r", string.Empty).Split('\n').ToList(); if (lines.Count > 0 && lines[0].Trim().Equals(command, StringComparison.OrdinalIgnoreCase)) lines.RemoveAt(0); if (lines.Count > 0 && Regex.IsMatch(lines[^1].Trim(), @"^[^\r\n]+[>#]$")) lines.RemoveAt(lines.Count - 1); return string.Join('\n', lines).Trim(); }
    private static bool LooksLikeCisco(string output) => output.Contains("Cisco IOS", StringComparison.OrdinalIgnoreCase) || output.Contains("Cisco IOS XE", StringComparison.OrdinalIgnoreCase) || output.Contains("Cisco Adaptive Security", StringComparison.OrdinalIgnoreCase);
    private static string? Match(string input, string pattern) { var match = Regex.Match(input, pattern); return match.Success ? match.Groups[1].Value : null; }
    private static int? ParseLeadingInt(string? value) => int.TryParse(value, out var parsed) ? parsed : null;
    private static string StripAnsi(string value) => AnsiRegex.Replace(value, string.Empty);
    private static string InterfaceKey(string value) => value.Trim().Replace("GigabitEthernet", "Gi", StringComparison.OrdinalIgnoreCase).Replace("TenGigabitEthernet", "Te", StringComparison.OrdinalIgnoreCase).Replace("FastEthernet", "Fa", StringComparison.OrdinalIgnoreCase).Replace("Port-channel", "Po", StringComparison.OrdinalIgnoreCase).Replace("Vlan", "Vl", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();
    private static bool IsCiscoText(string value) => value.Contains("cisco", StringComparison.OrdinalIgnoreCase) || value.Contains("ios", StringComparison.OrdinalIgnoreCase);

    private static FriendlyFailure FriendlyError(Exception ex) => ex switch
    {
        SshAuthenticationException => new("credentials_required", "نام کاربری یا رمز عبور SSH صحیح نیست."),
        PrivilegeException => new("enable_required", "دسترسی Enable لازم است یا رمز Enable صحیح نیست."),
        UnsupportedDeviceException => new("unsupported_device", "پاسخ دریافت شد، اما دستگاه Cisco IOS/IOS-XE شناسایی نشد."),
        SshOperationTimeoutException => new("ssh_timeout", "مهلت عملیات SSH به پایان رسید."),
        SocketException => new("host_unreachable", "تجهیز یا پورت SSH از سرور برنامه قابل دسترسی نیست."),
        TimeoutException => new("command_timeout", "تجهیز در زمان تعیین‌شده پاسخ کامل ارسال نکرد."),
        SshConnectionException => new("ssh_connection_failed", "اتصال SSH برقرار نشد. IP، پورت و تنظیمات SSH را بررسی کنید."),
        SshException => new("ssh_protocol_error", "مذاکره SSH ناموفق بود؛ الگوریتم‌های SSH تجهیز را بررسی کنید."),
        _ => new("unexpected_error", "خطای غیرمنتظره‌ای هنگام کشف دستگاه رخ داد.")
    };

    private static readonly Regex PromptRegex = new(@"(?m)[^\r\n]+[>#]\s*$", RegexOptions.Compiled);
    private static readonly Regex AnsiRegex = new(@"\x1B(?:[@-Z\\-_]|\[[0-?]*[ -/]*[@-~])", RegexOptions.Compiled);
    private sealed record QueueItem(string IpAddress, int Depth, string ExpectedName);
    private sealed record DiscoveryResult(CiscoDeviceResult Device, IReadOnlyCollection<NeighborInfo> Neighbors);
    private sealed record NeighborInfo(string DeviceName, string? IpAddress, string LocalPort, string RemotePort, string Protocol, bool IsCisco);
    private sealed record InterfaceStatusInfo(string? Description, string Mode, int? AccessVlan);
    private sealed record SwitchportInfo(string Mode, int? AccessVlan, int? NativeVlan, string? AllowedVlans);
    private sealed record FriendlyFailure(string Code, string Message);

    private sealed class JobState(Guid id, Guid operationId, int revision, string name, string ipAddress)
    {
        private readonly object _sync = new(); private string _status = "queued"; private string _stage = "در صف شروع"; private DateTimeOffset? _completedAt; private CiscoDeviceResult? _device; private CiscoNetworkResult? _network; private string? _errorCode; private string? _errorMessage;
        private string _name = name;
        public Guid Id { get; } = id; public Guid OperationId { get; } = operationId; public int Revision { get; } = revision; public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;
        public bool IsTerminal { get { lock (_sync) return _status is "completed" or "failed" or "credentials_required"; } }
        public void Rename(string value) { lock (_sync) _name = value; }
        public void Update(string status, string stage, IReadOnlyCollection<CiscoDeviceResult>? devices = null, IReadOnlyCollection<CiscoLinkResult>? links = null) { lock (_sync) { _status = status; _stage = stage; if (devices is not null && links is not null) _network = new(devices.ToList(), links.ToList(), devices.Count(x => x.Status == "online"), devices.Count(x => x.Status == "failed")); } }
        public void Complete(CiscoDeviceResult device, CiscoNetworkResult network) { lock (_sync) { _status = "completed"; _stage = $"کشف شبکه تکمیل شد — {network.DiscoveredCount} دستگاه"; _device = device; _network = network; _completedAt = DateTimeOffset.UtcNow; } }
        public void Fail(string code, string message) { lock (_sync) { _status = code is "credentials_required" or "enable_required" ? "credentials_required" : "failed"; _stage = "عملیات ناموفق بود"; _errorCode = code; _errorMessage = message; _completedAt = DateTimeOffset.UtcNow; } }
        public DiscoveryJobResult Snapshot() { lock (_sync) return new(Id, OperationId, Revision, _name, _status, _stage, ipAddress, CreatedAt, _completedAt, _device, _network, _errorCode, _errorMessage); }
    }
    private sealed class PrivilegeException(string message) : Exception(message);
    private sealed class UnsupportedDeviceException(string message) : Exception(message);
}
