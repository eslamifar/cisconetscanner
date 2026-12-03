using System.Text.RegularExpressions;
using CiscoTopology.Application;
using Microsoft.Extensions.Logging;

namespace CiscoTopology.Infrastructure.ClientLocation;

public sealed partial class PortManagementService(
    IDeviceCredentialStore credentialStore,
    ILogger<PortManagementService> logger) : IPortManagementService
{
    public Task<PortSnapshot> LoadAsync(PortManagementRequest request,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Load(request, cancellationToken), cancellationToken);

    public Task<PortApplyResult> ApplyAsync(PortApplyRequest request,
        CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        ValidatePort(request.Port.InterfaceName);
        var commands = request.Commands.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        foreach (var command in commands) ValidateConfigurationCommand(command);
        try
        {
            using var session = Open(request.Port);
            var output = new List<string>();
            session.Run("configure terminal");
            session.Run($"interface {request.Port.InterfaceName}");
            foreach (var command in commands)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var response = session.Run(command, TimeSpan.FromSeconds(30));
                if (response.Contains("Invalid input", StringComparison.OrdinalIgnoreCase) ||
                    response.Contains("Ambiguous command", StringComparison.OrdinalIgnoreCase) ||
                    response.Contains("Incomplete command", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Cisco rejected '{command}': {response}");
                output.Add($"# {command}\n{response}");
            }
            session.Run("end");
            if (request.SaveConfiguration) output.Add("# write memory\n" + session.Run("write memory", TimeSpan.FromSeconds(60)));
            logger.LogWarning("PORT_AUDIT user={User}; switch={Switch}; port={Port}; commands={Commands}; result=SUCCESS",
                Environment.UserName, request.Port.SwitchIpAddress, request.Port.InterfaceName,
                string.Join(" | ", commands));
            var verified = Load(request.Port, cancellationToken);
            return new PortApplyResult(true, commands, string.Join(Environment.NewLine, output), verified);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "PORT_AUDIT user={User}; switch={Switch}; port={Port}; commands={Commands}; result=FAILED",
                Environment.UserName, request.Port.SwitchIpAddress, request.Port.InterfaceName,
                string.Join(" | ", commands));
            throw;
        }
    }, cancellationToken);

    public Task<string> RunDiagnosticAsync(PortManagementRequest request, string diagnostic,
        CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        ValidatePort(request.InterfaceName);
        using var session = Open(request);
        var port = request.InterfaceName;
        cancellationToken.ThrowIfCancellationRequested();
        return diagnostic switch
        {
            "InterfaceDetails" => session.Run($"show interfaces {port}", TimeSpan.FromSeconds(45)),
            "ConnectedDevices" => string.Join("\n\n", session.Run($"show mac address-table interface {port}"),
                session.Run($"show cdp neighbors {port} detail"), session.Run($"show lldp neighbors {port} detail")),
            "CableTest" => RunCableTest(session, port, cancellationToken),
            "ClearCounters" => session.RunConfirmed($"clear counters {port}", TimeSpan.FromSeconds(30)),
            "PortLogs" => session.Run($"show logging | include {LogPortToken(port)}", TimeSpan.FromSeconds(45)),
            "Security" => string.Join("\n\n", session.Run($"show port-security interface {port}"),
                session.Run($"show spanning-tree interface {port} detail")),
            "ErrdisableRecovery" => string.Join("\n\n", session.Run("show errdisable recovery"),
                session.Run("show interfaces status err-disabled"),
                session.Run("show logging | include ERR|err-disable|LINK"),
                session.Run("show version", TimeSpan.FromSeconds(45))),
            _ => throw new ArgumentException("Unsupported diagnostic operation.")
        };
    }, cancellationToken);

    public Task SaveConfigurationAsync(PortManagementRequest request,
        CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var session = Open(request);
        cancellationToken.ThrowIfCancellationRequested();
        session.Run("write memory", TimeSpan.FromSeconds(60));
        logger.LogWarning("PORT_AUDIT user={User}; switch={Switch}; action=WRITE_MEMORY; result=SUCCESS",
            Environment.UserName, request.SwitchIpAddress);
    }, cancellationToken);

    public Task<ErrdisableRecoverySnapshot> LoadErrdisableRecoveryAsync(PortManagementRequest request,
        CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var session = Open(request);
        cancellationToken.ThrowIfCancellationRequested();
        var minimumInterval = ReadMinimumRecoveryInterval(session);
        return ParseErrdisableRecovery(session.Run("show errdisable recovery", TimeSpan.FromSeconds(45)), minimumInterval);
    }, cancellationToken);

    public Task<ErrdisableRecoverySnapshot> ConfigureErrdisableRecoveryAsync(PortManagementRequest request,
        bool enabled, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var session = Open(request);
        var minimumInterval = ReadMinimumRecoveryInterval(session);
        var commands = enabled
            ? new[] { "errdisable recovery cause link-flap", "errdisable recovery cause udld",
                "errdisable recovery cause storm-control", $"errdisable recovery interval {minimumInterval}" }
            : new[] { "no errdisable recovery cause link-flap", "no errdisable recovery cause udld",
                "no errdisable recovery cause storm-control", "no errdisable recovery interval" };
        session.Run("configure terminal");
        foreach (var command in commands)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = session.Run(command, TimeSpan.FromSeconds(30));
            if (IsRejected(response)) throw new InvalidOperationException($"Cisco rejected '{command}': {response}");
        }
        session.Run("end");
        var verified = ParseErrdisableRecovery(session.Run("show errdisable recovery", TimeSpan.FromSeconds(45)), minimumInterval);
        logger.LogWarning("PORT_AUDIT user={User}; switch={Switch}; action=ERRDISABLE_RECOVERY; enabled={Enabled}; result=SUCCESS",
            Environment.UserName, request.SwitchIpAddress, enabled);
        return verified;
    }, cancellationToken);

    public Task<string> ExecuteCliAsync(PortManagementRequest request, IReadOnlyCollection<string> commands,
        CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var session = Open(request);
        var output = new List<string>();
        foreach (var command in commands.Select(x => x.Trim()).Where(x => x.Length > 0))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (command.Any(char.IsControl)) throw new ArgumentException("CLI command contains invalid characters.");
            output.Add($"{request.SwitchName}# {command}\n{session.Run(command, TimeSpan.FromSeconds(90))}");
        }
        logger.LogWarning("PORT_CLI_AUDIT user={User}; switch={Switch}; port={Port}; commands={Commands}; result=SUCCESS",
            Environment.UserName, request.SwitchIpAddress, request.InterfaceName, string.Join(" | ", commands));
        return string.Join(Environment.NewLine + Environment.NewLine, output);
    }, cancellationToken);

    private PortSnapshot Load(PortManagementRequest request, CancellationToken cancellationToken)
    {
        ValidatePort(request.InterfaceName);
        using var session = Open(request);
        string Run(string command, int seconds = 35)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return session.Run(command, TimeSpan.FromSeconds(seconds)); }
            catch (Exception ex) { return $"Command unavailable: {ex.Message}"; }
        }
        var port = request.InterfaceName;
        var hostname = CiscoOutputParser.ParseHostname(Run("show running-config | include ^hostname"), request.SwitchName);
        var version = Run("show version", 45);
        var status = Run($"show interfaces {port}", 45);
        var running = Run($"show running-config interface {port}");
        var switchport = Run($"show interfaces {port} switchport");
        var mac = Run($"show mac address-table interface {port}", 45);
        var arp = Run("show ip arp", 45);
        var cdp = Run($"show cdp neighbors {port} detail");
        var lldp = Run($"show lldp neighbors {port} detail");
        var power = Run($"show power inline {port}");
        var errors = Run($"show interfaces {port} counters errors");
        var stp = Run($"show spanning-tree interface {port} detail");
        var security = Run($"show port-security interface {port}");
        var logs = Run($"show logging | include {LogPortToken(port)}", 45);
        var etherChannel = Run("show etherchannel summary");
        var definedVlans = ParseDefinedVlans(Run("show vlan brief"));
        var normalized = InterfaceKey(port);
        var member = CiscoOutputParser.ParseEtherChannelSummary(etherChannel)
            .Any(bundle => bundle.Members.Any(x => InterfaceKey(x) == normalized) || InterfaceKey(bundle.Name) == normalized);
        var macCount = CiscoOutputParser.ParseAllMacTable(mac).Select(x => x.MacAddress)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var portMacs = CiscoOutputParser.ParseAllMacTable(mac).Select(x => x.MacAddress)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ipMappings = CiscoOutputParser.ParseIpMacBindings(arp)
            .Where(x => portMacs.Contains(x.MacAddress))
            .Select(x => $"{x.IpAddress} = {CiscoOutputParser.FormatMac(x.MacAddress)}").ToList();
        var macAndIp = ipMappings.Count == 0 ? mac : mac + "\n\nIP mappings from ARP:\n" + string.Join("\n", ipMappings);
        var invalidSwitchport = IsInvalid(switchport);
        var invalidPower = IsInvalid(power);
        var capabilities = Run($"show interfaces {port} capabilities");
        return new(request.SwitchIpAddress, request.SwitchName, port, hostname,
            CiscoOutputParser.ParseDeviceDetails(version), "Cisco", status, running, switchport, macAndIp, cdp, lldp,
            power, errors, stp, security, logs, etherChannel, macCount, !invalidSwitchport, !invalidPower,
            capabilities.Contains("TDR", StringComparison.OrdinalIgnoreCase) ||
            capabilities.Contains("10/100/1000BaseTX", StringComparison.OrdinalIgnoreCase),
            switchport.Contains("Operational Mode: trunk", StringComparison.OrdinalIgnoreCase), member,
            request.IsKnownUplink || port.StartsWith("Vl", StringComparison.OrdinalIgnoreCase) ||
            running.Contains("management", StringComparison.OrdinalIgnoreCase), definedVlans);
    }

    private CiscoCommandSession Open(PortManagementRequest request) => new(request.SwitchIpAddress,
        request.SshPort, credentialStore.Get(request.SwitchIpAddress) ?? request.Credential);

    private static string RunCableTest(CiscoCommandSession session, string port, CancellationToken token)
    {
        var start = session.Run($"test cable-diagnostics tdr interface {port}", TimeSpan.FromSeconds(30));
        if (token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5))) token.ThrowIfCancellationRequested();
        return start + "\n\n" + session.Run($"show cable-diagnostics tdr interface {port}", TimeSpan.FromSeconds(45));
    }

    private static void ValidatePort(string port)
    {
        if (!PortRegex().IsMatch(port)) throw new ArgumentException("Invalid interface name.");
    }

    private static void ValidateConfigurationCommand(string command)
    {
        if (command.Contains('\n') || command.Contains('\r') || command.Contains(';'))
            throw new ArgumentException("Invalid configuration command.");
        if (!AllowedCommandRegex().IsMatch(command))
            throw new ArgumentException($"Configuration command is not allowed: {command}");
    }

    private static bool IsInvalid(string output) => output.Contains("Invalid input", StringComparison.OrdinalIgnoreCase) ||
                                                     output.Contains("Command unavailable", StringComparison.OrdinalIgnoreCase);
    private static bool IsRejected(string output) => IsInvalid(output) ||
        output.Contains("Ambiguous command", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("Incomplete command", StringComparison.OrdinalIgnoreCase);
    private static int ReadMinimumRecoveryInterval(CiscoCommandSession session)
    {
        try
        {
            session.Run("configure terminal");
            var help = session.Run("errdisable recovery interval ?", TimeSpan.FromSeconds(30));
            session.Run("end");
            var match = Regex.Match(help, @"<\s*(\d+)\s*-\s*\d+\s*>");
            if (match.Success && int.TryParse(match.Groups[1].Value, out var minimum)) return minimum;
        }
        catch { try { session.Run("end"); } catch { } }
        return 30;
    }

    private static ErrdisableRecoverySnapshot ParseErrdisableRecovery(string output, int minimumInterval)
    {
        var causesEnabled = new[] { "link-flap", "udld", "storm-control" }.All(cause => Regex.IsMatch(output,
            $@"(?im)^\s*{Regex.Escape(cause)}\s+.*\bEnabled\b"));
        var intervalMatch = Regex.Match(output,
            @"(?im)(?:Timer\s+interval|Recovery\s+interval|Interval)\s*:?\s*(\d+)\s*(?:seconds?)?");
        var configuredInterval = intervalMatch.Success && int.TryParse(intervalMatch.Groups[1].Value, out var seconds)
            ? seconds : 300;
        return new(causesEnabled && configuredInterval == minimumInterval, output, minimumInterval, configuredInterval);
    }
    private static string LogPortToken(string port) => Regex.Replace(port, "^(?:GigabitEthernet|FastEthernet|TenGigabitEthernet)", string.Empty,
        RegexOptions.IgnoreCase);
    private static string InterfaceKey(string value) => value.Trim()
        .Replace("TenGigabitEthernet", "Te", StringComparison.OrdinalIgnoreCase)
        .Replace("GigabitEthernet", "Gi", StringComparison.OrdinalIgnoreCase)
        .Replace("FastEthernet", "Fa", StringComparison.OrdinalIgnoreCase)
        .Replace("Port-channel", "Po", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();

    private static IReadOnlyCollection<int> ParseDefinedVlans(string output) => output
        .Replace("\r", string.Empty).Split('\n')
        .Select(line => Regex.Match(line, @"^\s*(\d{1,4})\s+\S+"))
        .Where(match => match.Success && int.TryParse(match.Groups[1].Value, out var vlan) && vlan is >= 1 and <= 4094)
        .Select(match => int.Parse(match.Groups[1].Value))
        .Distinct().OrderBy(vlan => vlan).ToList();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z-]*\d+(?:/\d+){0,3}$")]
    private static partial Regex PortRegex();
    [GeneratedRegex(@"^(?:description [ -~]{1,200}|no description|shutdown|no shutdown|no switchport|switchport mode (?:access|trunk)|switchport access vlan \d{1,4}|(?:no )?switchport voice vlan(?: \d{1,4})?|switchport trunk native vlan \d{1,4}|switchport trunk allowed vlan (?:[0-9,-]+|ALL|none)|speed (?:auto|10|100|1000|10000)|duplex (?:auto|full|half)|power inline (?:auto|never)|spanning-tree portfast|no spanning-tree portfast|spanning-tree bpduguard enable|no spanning-tree bpduguard enable)$", RegexOptions.IgnoreCase)]
    private static partial Regex AllowedCommandRegex();
}
