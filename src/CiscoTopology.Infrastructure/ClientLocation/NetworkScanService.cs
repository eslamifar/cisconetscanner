using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using CiscoTopology.Application;
using ClosedXML.Excel;
using Microsoft.Extensions.Logging;

namespace CiscoTopology.Infrastructure.ClientLocation;

public sealed class NetworkScanService(
    ILogger<NetworkScanService> logger,
    IDeviceCredentialStore credentialStore,
    IMacInventoryRepository macInventory) : INetworkScanService
{
    private static readonly HttpClient DeviceNameHttpClient = new(new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
    }) { Timeout = TimeSpan.FromSeconds(2) };

    public void ClearStoredData() => macInventory.Clear();
    public async Task<NetworkScanResult> ScanAsync(
        NetworkScanCommand command,
        IProgress<ClientLocationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var networks = ParseNetworks(command.Cidr);
        var addresses = networks.SelectMany(x => x.HostAddresses()).Distinct().ToList();
        if (addresses.Count > 65536)
            throw new ArgumentException("برای جلوگیری از اسکن بسیار سنگین، مجموع آدرس‌های شبکه‌ها نباید بیشتر از 65536 باشد.");

        var foundAddresses = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        var pingReplies = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        var completed = 0;
        await Parallel.ForEachAsync(addresses, new ParallelOptions
        {
            MaxDegreeOfParallelism = 64,
            CancellationToken = cancellationToken
        }, async (ip, token) =>
        {
            try
            {
                using var ping = new Ping();
                token.ThrowIfCancellationRequested();
                var reply = await ping.SendPingAsync(ip, 700);
                if (reply.Status == IPStatus.Success)
                {
                    pingReplies.TryAdd(ip.ToString(), 0);
                    foundAddresses.TryAdd(ip.ToString(), 0);
                }
            }
            catch (Exception ex) when (ex is PingException or SocketException) { }
            var current = Interlocked.Increment(ref completed);
            if (current % 32 == 0 || current == addresses.Count)
                progress?.Report(new($"اسکن IPها: {current} از {addresses.Count}", current, addresses.Count));
        });

        progress?.Report(new("در حال دریافت نگاشت‌های IP/MAC از Ciscoها", 0, command.DeviceIpAddresses.Count));
        var bindings = await Task.Run(() => ReadBindings(command, progress, cancellationToken), cancellationToken);
        var livePorts = await Task.Run(() => ReadLivePortInventory(command, progress, cancellationToken), cancellationToken);
        var storedInventory = macInventory.GetAll();
        var requestedDevices = command.DeviceIpAddresses.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var complete = requestedDevices.SetEquals(livePorts.ReadDevices);
        var current = livePorts.Entries.ToLookup(x => MacKey(x.MacAddress), StringComparer.OrdinalIgnoreCase);
        var previous = storedInventory.Where(x => requestedDevices.Contains(x.DeviceIpAddress) &&
                    !livePorts.ReadDevices.Contains(x.DeviceIpAddress))
            .OrderByDescending(x => x.CapturedAt)
            .ToLookup(x => MacKey(x.MacAddress), StringComparer.OrdinalIgnoreCase);
        if (complete && requestedDevices.Count > 0) macInventory.Replace(livePorts.Entries);

        bool IsPath(MacInventoryEntry entry, string mode) =>
            PortLocationPolicy.IsPath(entry.DeviceIpAddress, entry.InterfaceName, mode, command.Links,
                livePorts.NeighborPorts.GetValueOrDefault(entry.DeviceIpAddress));

        PortDecision<MacInventoryEntry> Locate(string mac) => PortLocationPolicy.Decide(
            current[MacKey(mac)].Concat(previous[MacKey(mac)]), entry =>
            {
                var mode = InterfaceMode(entry, command.Links);
                return new(entry.DeviceIpAddress, entry.InterfaceName, entry.Vlan, mode,
                    livePorts.ReadDevices.Contains(entry.DeviceIpAddress),
                    livePorts.ActivePorts.Contains(PhysicalPortKey(entry.DeviceIpAddress, entry.InterfaceName)),
                    IsPath(entry, mode));
            }, complete);

        foreach (var binding in bindings.Where(x => networks.Any(network => network.Contains(x.Key))))
            foundAddresses.TryAdd(binding.Key, 0);

        var activeEndpointMacs = livePorts.Entries
            .Where(x => livePorts.ActivePorts.Contains(PhysicalPortKey(x.DeviceIpAddress, x.InterfaceName)) &&
                        PortLocationPolicy.IsAccess(InterfaceMode(x, command.Links)) &&
                        !IsPath(x, InterfaceMode(x, command.Links)))
            .Select(x => MacKey(x.MacAddress)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var binding in bindings.Where(x => x.Value.Any(row => activeEndpointMacs.Contains(MacKey(row.MacAddress)))))
            foundAddresses.TryAdd(binding.Key, 0);

        var names = await ResolveNames(foundAddresses.Keys, command.DomainName, cancellationToken);
        var scannedAt = DateTimeOffset.Now;
        var entries = new List<NetworkScanEntry>();
        foreach (var ip in foundAddresses.Keys.OrderBy(IpSortKey, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            bindings.TryGetValue(ip, out var fromSwitches);
            var localMac = fromSwitches is null || pingReplies.ContainsKey(ip) ? LocalNetworkMacResolver.Resolve(ip) : null;
            var identity = CiscoIpMacEvidence.Resolve(fromSwitches ?? [], localMac);
            var mac = identity.MacAddress;
            var decision = identity.Conflicting ? new PortDecision<MacInventoryEntry>(PortLocationState.Ambiguous, null,
                PortLocationPolicy.ConflictingBindings) : mac is not null ? Locate(mac) :
                new(PortLocationState.Unknown, null, PortLocationPolicy.Insufficient);
            if (decision is { State: PortLocationState.Verified, Candidate: { } candidate } &&
                !identity.Corroborates(candidate.DeviceIpAddress, candidate.InterfaceName, candidate.Vlan))
                decision = new(PortLocationState.Unknown, null, PortLocationPolicy.Insufficient);
            if (identity.StaticHints.Count > 0 && decision.State != PortLocationState.Verified)
                mac = null; // An administrative binding alone does not establish a current IP-to-MAC match.
            var status = pingReplies.ContainsKey(ip) ? "فعال" :
                decision.State == PortLocationState.Verified ? "فعال روی پورت" : "نامشخص";
            entries.Add(CreateDeviceEntry(names.GetValueOrDefault(ip) ?? ip, ip, mac, decision, status));
        }

        var representedMacs = entries.Where(x => !string.IsNullOrWhiteSpace(x.MacAddress))
            .Select(x => MacKey(x.MacAddress!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var mac in activeEndpointMacs.Where(mac => !representedMacs.Contains(mac)))
        {
            var decision = Locate(mac);
            entries.Add(CreateDeviceEntry(CiscoOutputParser.FormatMac(mac), string.Empty, mac, decision,
                decision.State == PortLocationState.Verified ? "فعال روی پورت" : "نامشخص"));
        }

        NetworkScanEntry CreateDeviceEntry(string name, string ip, string? mac,
            PortDecision<MacInventoryEntry> decision, string status)
        {
            var best = decision.Candidate;
            return new(name, ip, mac is null ? null : CiscoOutputParser.FormatMac(mac), best?.Vlan,
                best is null ? null : InterfaceMode(best, command.Links), best?.InterfaceName, best?.DeviceIpAddress,
                best?.DeviceName, PortLocationPolicy.Label(decision.State), decision.Reason, status,
                best?.CapturedAt ?? scannedAt, best?.Description, best?.PortDetails);
        }

        foreach (var port in livePorts.Ports.Where(x =>
                     x.Status.Equals("connected", StringComparison.OrdinalIgnoreCase)))
        {
            entries.Add(new(string.IsNullOrWhiteSpace(port.Description) ? port.InterfaceName : port.Description,
                string.Empty, null, port.Vlan,
                InterfaceMode(port.InterfaceName, port.DeviceIpAddress, port.Vlan, port.PortDetails, command.Links),
                port.InterfaceName, port.DeviceIpAddress,
                port.DeviceName, "نامشخص", "وضعیت لینک پورت", "فعال روی پورت",
                scannedAt, port.Description, port.PortDetails, true));
        }

        foreach (var port in livePorts.Ports.Where(x =>
                     !x.Status.Equals("connected", StringComparison.OrdinalIgnoreCase)))
        {
            entries.Add(new(string.IsNullOrWhiteSpace(port.Description) ? port.InterfaceName : port.Description,
                string.Empty, null, port.Vlan,
                InterfaceMode(port.InterfaceName, port.DeviceIpAddress, port.Vlan, port.PortDetails, command.Links),
                port.InterfaceName, port.DeviceIpAddress, port.DeviceName, "نامشخص",
                "پورت در حال حاضر متصل نیست", "قطع", scannedAt, port.Description, port.PortDetails, true));
        }

        entries = entries.GroupBy(x => x.IsPortSummary || string.IsNullOrWhiteSpace(x.MacAddress)
                ? $"summary|{x.SwitchIpAddress}|{InterfaceKey(x.InterfaceName ?? string.Empty)}|{x.DeviceName}|{x.IpAddress}"
                : $"device|{x.SwitchIpAddress}|{InterfaceKey(x.InterfaceName ?? string.Empty)}|{MacKey(x.MacAddress)}",
                StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(x => !string.IsNullOrWhiteSpace(x.IpAddress))
                .ThenByDescending(x => !string.Equals(x.DeviceName, x.IpAddress, StringComparison.OrdinalIgnoreCase))
                .First()).ToList();

        var portSummaryCount = entries.Count(x => x.IsPortSummary);
        logger.LogInformation("Network scan port coverage: parsed={ParsedPortCount}; summaries={SummaryCount}; switches={SwitchCount}.",
            livePorts.Ports.Count, portSummaryCount,
            livePorts.Ports.Select(x => x.DeviceIpAddress).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        // The live UI retains port summaries so they can reappear when an endpoint is invalidated.
        // Excel is a point-in-time export and does not duplicate verified port rows.
        var verifiedPortKeys = entries.Where(x => !x.IsPortSummary &&
                x.ConfidenceLevel == PortLocationPolicy.Label(PortLocationState.Verified) &&
                x.SwitchIpAddress is not null && x.InterfaceName is not null)
            .Select(x => PhysicalPortKey(x.SwitchIpAddress!, x.InterfaceName!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var workbookEntries = entries.Where(x => !x.IsPortSummary || x.SwitchIpAddress is null || x.InterfaceName is null ||
            !verifiedPortKeys.Contains(PhysicalPortKey(x.SwitchIpAddress, x.InterfaceName))).ToList();
        var workbookPath = SaveWorkbook(workbookEntries, networks);
        progress?.Report(new($"اسکن کامل شد؛ {entries.Count} دستگاه در فایل Excel ثبت شد.", entries.Count, addresses.Count));
        return new(entries, addresses.Count, workbookPath);
    }

    private LivePortInventory ReadLivePortInventory(NetworkScanCommand command,
        IProgress<ClientLocationProgress>? progress, CancellationToken cancellationToken)
    {
        var entries = new List<MacInventoryEntry>();
        var activePorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var portInventory = new List<PortInventory>();
        var neighborPorts = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);
        var readDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var deviceIp in command.DeviceIpAddresses.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new($"بررسی پورت‌های فعال و جدول MAC روی {deviceIp}", ++index, command.DeviceIpAddresses.Count));
            try
            {
                using var session = new CiscoCommandSession(deviceIp, command.SshPort,
                    credentialStore.Get(deviceIp) ?? command.Credential);
                var hostname = CiscoOutputParser.ParseHostname(
                    session.Run("show running-config | include ^hostname"), deviceIp);
                var statusOutput = TryRun(session, "show interfaces status");
                var descriptions = ParseInterfaceDescriptions(TryRun(session, "show interfaces description"));
                var switchportDetails = ParseSwitchportDetails(TryRun(session, "show interfaces switchport"));
                var portFastDefaultEnabled = TryRun(session,
                    "show running-config | include ^spanning-tree portfast default")
                    .Contains("spanning-tree portfast default", StringComparison.OrdinalIgnoreCase);
                var portFastStates = ParsePortFastStates(
                    TryRun(session, "show running-config | section ^interface"), portFastDefaultEnabled);
                var errdisableRecoveryEnabled = IsErrdisableRecoveryEnabled(TryRun(session, "show errdisable recovery"));
                var allPorts = ParseInterfaceStatuses(statusOutput).Select(port => port with
                {
                    Description = descriptions.GetValueOrDefault(InterfaceKey(port.InterfaceName), port.Description),
                    PortDetails = CombineDetails(
                        $"Status={port.Status}; Duplex={port.Duplex}; Speed={port.Speed}; Type={port.MediaType}",
                        switchportDetails.GetValueOrDefault(InterfaceKey(port.InterfaceName)),
                        $"PortFast={(portFastStates.GetValueOrDefault(InterfaceKey(port.InterfaceName)) ? "Enabled" : "Disabled")}",
                        $"ErrDisableRecovery={(errdisableRecoveryEnabled ? "Enabled" : "Disabled")}")
                }).ToList();
                logger.LogInformation("Port inventory read from {DeviceIp} ({DeviceName}): {PortCount} ports.",
                    deviceIp, hostname, allPorts.Count);
                var connectedPorts = allPorts.Where(port =>
                    port.Status.Equals("connected", StringComparison.OrdinalIgnoreCase)).ToList();
                foreach (var port in connectedPorts)
                    activePorts.Add(PhysicalPortKey(deviceIp, port.InterfaceName));
                var macOutput = session.Run("show mac address-table", TimeSpan.FromSeconds(45));
                if (!CiscoOutputParser.IsMacTableOutput(macOutput))
                    macOutput = session.Run("show mac-address-table", TimeSpan.FromSeconds(45));
                if (!CiscoOutputParser.IsMacTableOutput(macOutput) || allPorts.Count == 0)
                    throw new InvalidOperationException("The switch did not return recognizable MAC and interface tables.");
                var deviceEntries = CiscoOutputParser.ParseAllMacTable(macOutput);
                if (deviceEntries.Count > 0)
                    neighborPorts[deviceIp] = CiscoNeighborEvidence.Read(query =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        return TryRun(session, query);
                    });
                entries.AddRange(deviceEntries.Select(x => new MacInventoryEntry(hostname, deviceIp, x.InterfaceName,
                    x.Vlan, CiscoOutputParser.FormatMac(x.MacAddress), DateTimeOffset.UtcNow,
                    allPorts.FirstOrDefault(port => InterfaceKey(port.InterfaceName) == InterfaceKey(x.InterfaceName))?.Description,
                    allPorts.FirstOrDefault(port => InterfaceKey(port.InterfaceName) == InterfaceKey(x.InterfaceName))?.PortDetails)));
                portInventory.AddRange(allPorts.Select(port => new PortInventory(hostname, deviceIp,
                    port.InterfaceName, port.Status, port.Vlan, port.Duplex, port.Speed, port.MediaType,
                    port.Description, port.PortDetails)));
                readDevices.Add(deviceIp);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not inspect live ports on {DeviceIp}", deviceIp);
            }
        }
        return new(entries, activePorts, portInventory, readDevices, neighborPorts);
    }

    private static IReadOnlyCollection<InterfaceStatus> ParseInterfaceStatuses(string output)
    {
        var result = new List<InterfaceStatus>();
        var lines = output.Replace("\r", string.Empty).Split('\n');
        var header = lines.FirstOrDefault(line => line.TrimStart().StartsWith("Port", StringComparison.OrdinalIgnoreCase) &&
                                                 line.Contains("Status", StringComparison.OrdinalIgnoreCase) &&
                                                 line.Contains("Vlan", StringComparison.OrdinalIgnoreCase));
        if (header is null) return result;
        var portStart = header.IndexOf("Port", StringComparison.OrdinalIgnoreCase);
        var nameStart = header.IndexOf("Name", StringComparison.OrdinalIgnoreCase);
        var statusStart = header.IndexOf("Status", StringComparison.OrdinalIgnoreCase);
        var vlanStart = header.IndexOf("Vlan", StringComparison.OrdinalIgnoreCase);
        var duplexStart = header.IndexOf("Duplex", StringComparison.OrdinalIgnoreCase);
        var speedStart = header.IndexOf("Speed", StringComparison.OrdinalIgnoreCase);
        var typeStart = header.IndexOf("Type", StringComparison.OrdinalIgnoreCase);
        if (new[] { portStart, nameStart, statusStart, vlanStart, duplexStart, speedStart, typeStart }.Any(x => x < 0))
            return result;

        foreach (var line in lines.Skip(Array.IndexOf(lines, header) + 1))
        {
            var interfaceName = Slice(line, portStart, nameStart).Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(interfaceName, @"^[A-Za-z][A-Za-z-]*\d")) continue;
            result.Add(new(interfaceName, Slice(line, nameStart, statusStart).Trim(),
                Slice(line, statusStart, vlanStart).Trim(), Slice(line, vlanStart, duplexStart).Trim(),
                Slice(line, duplexStart, speedStart).Trim(), Slice(line, speedStart, typeStart).Trim(),
                typeStart < line.Length ? line[typeStart..].Trim() : string.Empty, string.Empty));
        }
        return result;
    }

    private static string Slice(string value, int start, int end)
    {
        if (start >= value.Length || end <= start) return string.Empty;
        return value.Substring(start, Math.Min(end, value.Length) - start);
    }

    private static IReadOnlyDictionary<string, string> ParseSwitchportDetails(string output)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? interfaceName = null;
        var details = new List<string>();
        foreach (var line in output.Replace("\r", string.Empty).Split('\n'))
        {
            if (line.StartsWith("Name:", StringComparison.OrdinalIgnoreCase))
            {
                Save();
                interfaceName = line[(line.IndexOf(':') + 1)..].Trim();
                continue;
            }
            foreach (var label in new[]
                     {
                         "Operational Mode:", "Access Mode VLAN:", "Trunking Native Mode VLAN:",
                         "Trunking VLANs Enabled:", "Voice VLAN:"
                     })
            {
                if (line.TrimStart().StartsWith(label, StringComparison.OrdinalIgnoreCase))
                    details.Add(line.Trim());
            }
        }
        Save();
        return result;

        void Save()
        {
            if (!string.IsNullOrWhiteSpace(interfaceName) && details.Count > 0)
                result[InterfaceKey(interfaceName)] = string.Join("; ", details);
            details.Clear();
        }
    }

    private static string CombineDetails(params string?[] values) =>
        string.Join("; ", values.Where(value => !string.IsNullOrWhiteSpace(value)));

    private static IReadOnlyDictionary<string, bool> ParsePortFastStates(string output, bool defaultEnabled)
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        string? interfaceName = null;
        foreach (var rawLine in output.Replace("\r", string.Empty).Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("interface ", StringComparison.OrdinalIgnoreCase))
            {
                interfaceName = line["interface ".Length..].Trim();
                result[InterfaceKey(interfaceName)] = defaultEnabled;
                continue;
            }
            if (interfaceName is null) continue;
            if (System.Text.RegularExpressions.Regex.IsMatch(line,
                    @"^spanning-tree portfast(?:\s+edge)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                result[InterfaceKey(interfaceName)] = true;
            else if (line.Equals("spanning-tree portfast disable", StringComparison.OrdinalIgnoreCase) ||
                     line.Equals("no spanning-tree portfast", StringComparison.OrdinalIgnoreCase))
                result[InterfaceKey(interfaceName)] = false;
        }
        return result;
    }

    private static bool IsErrdisableRecoveryEnabled(string output) =>
        new[] { "link-flap", "udld", "storm-control" }.All(cause =>
            System.Text.RegularExpressions.Regex.IsMatch(output,
                $@"(?im)^\s*{System.Text.RegularExpressions.Regex.Escape(cause)}\s+.*\bEnabled\b"));

    private static IReadOnlyDictionary<string, string> ParseInterfaceDescriptions(string output)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Replace("\r", string.Empty).Split('\n'))
        {
            var match = System.Text.RegularExpressions.Regex.Match(line,
                @"^\s*(?<port>\S+)\s+(?:admin\s+down|up|down)\s+(?:up|down)\s*(?<description>.*)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!match.Success) continue;
            var description = match.Groups["description"].Value.Trim();
            if (description.Length > 0) result[InterfaceKey(match.Groups["port"].Value)] = description;
        }
        return result;
    }

    private Dictionary<string, HashSet<CiscoIpMacObservation>> ReadBindings(
        NetworkScanCommand command,
        IProgress<ClientLocationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, HashSet<CiscoIpMacObservation>>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var deviceIp in command.DeviceIpAddresses.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new($"خواندن IP/MAC از {deviceIp}", ++index, command.DeviceIpAddresses.Count));
            try
            {
                using var session = new CiscoCommandSession(deviceIp, command.SshPort,
                    credentialStore.Get(deviceIp) ?? command.Credential);
                var observations = CiscoIpMacEvidence.Read(deviceIp, null, query =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return TryRun(session, query);
                });
                foreach (var binding in observations)
                {
                    if (!result.TryGetValue(binding.IpAddress, out var rows))
                        result[binding.IpAddress] = rows = [];
                    rows.Add(binding);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not read bulk IP/MAC bindings from {DeviceIp}", deviceIp);
            }
        }
        return result;
    }

    private static async Task<Dictionary<string, string>> ResolveNames(
        IEnumerable<string> addresses,
        string? domainName,
        CancellationToken cancellationToken)
    {
        var result = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await Parallel.ForEachAsync(addresses, new ParallelOptions { MaxDegreeOfParallelism = 32, CancellationToken = cancellationToken },
            async (ip, token) =>
            {
                string? resolvedName = null;
                try
                {
                    var host = await Dns.GetHostEntryAsync(ip, token);
                    var name = host.HostName.TrimEnd('.');
                    if (!string.IsNullOrWhiteSpace(domainName))
                    {
                        var suffix = "." + domainName.Trim().Trim('.');
                        if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) name = name[..^suffix.Length];
                    }
                    if (!string.IsNullOrWhiteSpace(name) && !IPAddress.TryParse(name, out _)) resolvedName = name;
                }
                catch (SocketException) { }
                resolvedName ??= await TryResolveSnmpNameAsync(ip, token);
                resolvedName ??= await TryResolveHttpNameAsync(ip, token);
                if (!string.IsNullOrWhiteSpace(resolvedName)) result[ip] = resolvedName;
            });
        return new(result, StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<string?> TryResolveSnmpNameAsync(string ip, CancellationToken cancellationToken)
    {
        // SNMPv1 GET for sysName.0 using the standard read-only community used by many printers.
        byte[] request =
        [
            0x30, 0x29, 0x02, 0x01, 0x00, 0x04, 0x06, 0x70, 0x75, 0x62, 0x6c, 0x69, 0x63,
            0xa0, 0x1c, 0x02, 0x04, 0x00, 0x00, 0x00, 0x01, 0x02, 0x01, 0x00, 0x02, 0x01,
            0x00, 0x30, 0x0e, 0x30, 0x0c, 0x06, 0x08, 0x2b, 0x06, 0x01, 0x02, 0x01, 0x01,
            0x05, 0x00, 0x05, 0x00
        ];
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(900));
            using var udp = new UdpClient();
            udp.Connect(ip, 161);
            await udp.SendAsync(request, timeout.Token);
            var response = await udp.ReceiveAsync(timeout.Token);
            return ParseSnmpSysName(response.Buffer);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException) { return null; }
    }

    private static string? ParseSnmpSysName(byte[] response)
    {
        byte[] oid = [0x06, 0x08, 0x2b, 0x06, 0x01, 0x02, 0x01, 0x01, 0x05, 0x00];
        var index = response.AsSpan().IndexOf(oid);
        if (index < 0) return null;
        index += oid.Length;
        if (index + 2 > response.Length || response[index++] is not (0x04 or 0x13 or 0x16)) return null;
        var length = response[index++];
        if ((length & 0x80) != 0)
        {
            var count = length & 0x7f;
            if (count is < 1 or > 2 || index + count > response.Length) return null;
            length = 0;
            for (var offset = 0; offset < count; offset++) length = (byte)((length << 8) | response[index++]);
        }
        if (length == 0 || index + length > response.Length) return null;
        return NormalizeDiscoveredName(Encoding.UTF8.GetString(response, index, length));
    }

    private static async Task<string?> TryResolveHttpNameAsync(string ip, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await DeviceNameHttpClient.GetAsync($"http://{ip}/",
                HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var buffer = new byte[65536];
            var count = await stream.ReadAsync(buffer, cancellationToken);
            var html = Encoding.UTF8.GetString(buffer, 0, count);
            var explicitName = Regex.Match(html,
                @"(?is)(?:host\s*name|hostname|device\s*name)\s*[:=</td>\""']+\s*(?<name>[A-Za-z][A-Za-z0-9._-]{2,63})");
            if (explicitName.Success) return NormalizeDiscoveredName(explicitName.Groups["name"].Value);
            var deviceName = Regex.Match(html, @"\bDEV[A-Z0-9-]{4,}\b", RegexOptions.IgnoreCase);
            return deviceName.Success ? NormalizeDiscoveredName(deviceName.Value) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException)
        {
            return null;
        }
    }

    private static string? NormalizeDiscoveredName(string value)
    {
        var name = WebUtility.HtmlDecode(value).Trim().TrimEnd('.');
        if (name.Length is < 2 or > 253 || IPAddress.TryParse(name, out _) ||
            !Regex.IsMatch(name, @"^[A-Za-z0-9](?:[A-Za-z0-9._-]*[A-Za-z0-9])?$")) return null;
        var dot = name.IndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    private static string SaveWorkbook(IReadOnlyCollection<NetworkScanEntry> scannedEntries,
        IReadOnlyCollection<Ipv4Network> networks)
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CiscoTopology", "Reports");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "cisco-network.xlsx");
        using var workbook = File.Exists(path) ? new XLWorkbook(path) : new XLWorkbook();
        var sheet = workbook.Worksheets.FirstOrDefault(x => x.Name.Equals("شبکه", StringComparison.OrdinalIgnoreCase))
                    ?? workbook.AddWorksheet("شبکه");
        var history = EnsureHistorySheet(workbook);
        sheet.RightToLeft = true;
        var headers = new[] { "نام دستگاه", "آی پی فعلی", "مک", "VLAN", "نوع پورت", "پورت", "IP سیسکو", "سیسکو", "سطح اطمینان", "شواهد", "وضعیت", "آخرین اسکن", "توضیحات پورت", "جزئیات پورت", "نوع رکورد" };
        for (var column = 1; column <= headers.Length; column++) sheet.Cell(1, column).Value = headers[column - 1];

        // An offline device remains in the workbook. It is removed only when a reliable current
        // observation proves that another MAC now occupies the same physical switch port.
        var currentPortOwners = scannedEntries
            .Where(x => !string.IsNullOrWhiteSpace(x.MacAddress) &&
                        !string.IsNullOrWhiteSpace(x.SwitchIpAddress) &&
                        !string.IsNullOrWhiteSpace(x.InterfaceName) &&
                        x.ConfidenceLevel == PortLocationPolicy.Label(PortLocationState.Verified))
            .GroupBy(x => PhysicalPortKey(x.SwitchIpAddress!, x.InterfaceName!), StringComparer.OrdinalIgnoreCase)
            .Where(x => x.Select(y => MacKey(y.MacAddress!)).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
            .ToDictionary(x => x.Key, x => MacKey(x.First().MacAddress!), StringComparer.OrdinalIgnoreCase);

        var rowsToDelete = new List<int>();
        for (var row = 2; row <= Math.Max(1, sheet.LastRowUsed()?.RowNumber() ?? 1); row++)
        {
            var oldMac = MacKey(sheet.Cell(row, 3).GetString());
            var switchIp = sheet.Cell(row, 7).GetString().Trim();
            var interfaceName = sheet.Cell(row, 6).GetString().Trim();
            if (oldMac.Length == 12 && !string.IsNullOrWhiteSpace(switchIp) && !string.IsNullOrWhiteSpace(interfaceName) &&
                currentPortOwners.TryGetValue(PhysicalPortKey(switchIp, interfaceName), out var currentMac) &&
                !oldMac.Equals(currentMac, StringComparison.OrdinalIgnoreCase))
                rowsToDelete.Add(row);
        }
        foreach (var row in rowsToDelete.OrderByDescending(x => x))
        {
            var previous = ReadSnapshot(sheet, row);
            AppendHistory(history, "Removed", "Physical port reassigned to another MAC", previous,
                previous with { Status = "حذف شد؛ پورت به MAC دیگری اختصاص یافت" }, DateTimeOffset.Now);
            sheet.Row(row).Delete();
        }

        var existingByIp = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var existingByMac = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var existingPortSummaries = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var row = 2; row <= Math.Max(1, sheet.LastRowUsed()?.RowNumber() ?? 1); row++)
        {
            var ip = sheet.Cell(row, 2).GetString().Trim();
            var mac = MacKey(sheet.Cell(row, 3).GetString());
            if (!string.IsNullOrWhiteSpace(ip)) existingByIp[ip] = row;
            if (mac.Length == 12) existingByMac[mac] = row;
            var switchIp = sheet.Cell(row, 7).GetString().Trim();
            var port = sheet.Cell(row, 6).GetString().Trim();
            var recordType = sheet.Cell(row, 15).GetString().Trim();
            var inferredPortSummary = recordType.Equals("Port", StringComparison.OrdinalIgnoreCase) ||
                                      (string.IsNullOrWhiteSpace(ip) && mac.Length != 12);
            if (inferredPortSummary && !string.IsNullOrWhiteSpace(switchIp) && !string.IsNullOrWhiteSpace(port))
                existingPortSummaries[PhysicalPortKey(switchIp, port)] = row;
        }
        var seenRows = new HashSet<int>();
        foreach (var entry in scannedEntries)
        {
            var macKey = MacKey(entry.MacAddress ?? string.Empty);
            var row = entry.IsPortSummary && !string.IsNullOrWhiteSpace(entry.SwitchIpAddress) &&
                      !string.IsNullOrWhiteSpace(entry.InterfaceName) &&
                      existingPortSummaries.TryGetValue(
                          PhysicalPortKey(entry.SwitchIpAddress, entry.InterfaceName), out var summaryRow)
                ? summaryRow
                : !string.IsNullOrWhiteSpace(entry.IpAddress) &&
                      existingByIp.TryGetValue(entry.IpAddress, out var ipRow)
                ? ipRow
                : macKey.Length == 12 && existingByMac.TryGetValue(macKey, out var macRow)
                    ? macRow
                    : (sheet.LastRowUsed()?.RowNumber() ?? 1) + 1;
            seenRows.Add(row);
            var oldName = sheet.Cell(row, 1).GetString().Trim();
            var effectiveName = entry.DeviceName == entry.IpAddress && !string.IsNullOrWhiteSpace(oldName) ? oldName : entry.DeviceName;
            var previous = ReadSnapshot(sheet, row);
            var current = new DeviceSnapshot(effectiveName, entry.IpAddress, entry.MacAddress ?? string.Empty,
                entry.Vlan ?? string.Empty, entry.InterfaceMode ?? string.Empty, entry.InterfaceName ?? string.Empty,
                entry.SwitchIpAddress ?? string.Empty, entry.SwitchName ?? string.Empty, entry.ConfidenceLevel,
                entry.Evidence, entry.Status, entry.Description ?? string.Empty, entry.PortDetails ?? string.Empty);
            var changedFields = ChangedFields(previous, current);
            if (previous.IsEmpty)
                AppendHistory(history, "Added", "New device", previous, current, entry.ScannedAt);
            else if (changedFields.Count > 0)
                AppendHistory(history, "Updated", string.Join(", ", changedFields), previous, current, entry.ScannedAt);

            sheet.Cell(row, 1).Value = effectiveName;
            sheet.Cell(row, 2).Value = entry.IpAddress;
            sheet.Cell(row, 3).Value = entry.MacAddress ?? string.Empty;
            sheet.Cell(row, 4).Value = entry.Vlan ?? string.Empty;
            sheet.Cell(row, 5).Value = entry.InterfaceMode ?? string.Empty;
            sheet.Cell(row, 6).Value = entry.InterfaceName ?? string.Empty;
            sheet.Cell(row, 7).Value = entry.SwitchIpAddress ?? string.Empty;
            sheet.Cell(row, 8).Value = entry.SwitchName ?? string.Empty;
            sheet.Cell(row, 9).Value = entry.ConfidenceLevel;
            sheet.Cell(row, 10).Value = entry.Evidence;
            sheet.Cell(row, 11).Value = entry.Status;
            sheet.Cell(row, 12).Value = entry.ScannedAt.LocalDateTime;
            sheet.Cell(row, 12).Style.DateFormat.Format = "yyyy-mm-dd hh:mm:ss";
            sheet.Cell(row, 13).Value = entry.Description ?? string.Empty;
            sheet.Cell(row, 14).Value = entry.PortDetails ?? string.Empty;
            sheet.Cell(row, 15).Value = entry.IsPortSummary ? "Port" : "Device";
            if (!string.IsNullOrWhiteSpace(entry.IpAddress)) existingByIp[entry.IpAddress] = row;
            if (macKey.Length == 12) existingByMac[macKey] = row;
            if (entry.IsPortSummary && !string.IsNullOrWhiteSpace(entry.SwitchIpAddress) &&
                !string.IsNullOrWhiteSpace(entry.InterfaceName))
                existingPortSummaries[PhysicalPortKey(entry.SwitchIpAddress, entry.InterfaceName)] = row;
        }
        for (var row = 2; row <= Math.Max(1, sheet.LastRowUsed()?.RowNumber() ?? 1); row++)
        {
            var ip = sheet.Cell(row, 2).GetString().Trim();
            if (!networks.Any(network => network.Contains(ip)) || seenRows.Contains(row)) continue;
            var previous = ReadSnapshot(sheet, row);
            if (previous.Status.Equals("پاسخ نداد", StringComparison.OrdinalIgnoreCase)) continue;
            var current = previous with { Status = "پاسخ نداد" };
            AppendHistory(history, "Updated", "Status", previous, current, DateTimeOffset.Now);
            sheet.Cell(row, 11).Value = current.Status;
        }

        var used = sheet.RangeUsed();
        if (used is not null)
        {
            used.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            used.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
            used.Style.Border.BottomBorderColor = XLColor.LightGray;
            var header = sheet.Range(1, 1, 1, headers.Length);
            header.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E78");
            header.Style.Font.FontColor = XLColor.White;
            header.Style.Font.Bold = true;
            header.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            sheet.SheetView.FreezeRows(1);
            sheet.Range(1, 1, Math.Max(1, sheet.LastRowUsed()?.RowNumber() ?? 1), headers.Length).SetAutoFilter();
            sheet.Columns(1, headers.Length).AdjustToContents(1, Math.Min(200, sheet.LastRowUsed()?.RowNumber() ?? 1));
            sheet.Column(10).Width = Math.Min(45, Math.Max(18, sheet.Column(10).Width));
            sheet.Column(13).Width = Math.Min(40, Math.Max(18, sheet.Column(13).Width));
            sheet.Column(14).Width = Math.Min(60, Math.Max(22, sheet.Column(14).Width));
            sheet.Column(15).Width = 12;
        }
        FormatHistorySheet(history);
        var temporaryPath = path + ".tmp.xlsx";
        workbook.SaveAs(temporaryPath);
        File.Move(temporaryPath, path, true);
        return path;
    }

    private static string InterfaceMode(MacInventoryEntry entry, IReadOnlyCollection<DiscoveredCiscoLink> links) =>
        InterfaceMode(entry.InterfaceName, entry.DeviceIpAddress, entry.Vlan, entry.PortDetails, links);

    private static string InterfaceMode(string interfaceName, string deviceIp, string? vlan, string? portDetails,
        IReadOnlyCollection<DiscoveredCiscoLink> links)
    {
        var mode = PortLocationPolicy.InventoryMode(portDetails);
        if (PortLocationPolicy.IsPath(deviceIp, interfaceName, mode, links))
            return mode == "Trunk" || vlan?.Equals("trunk", StringComparison.OrdinalIgnoreCase) == true
                ? "Trunk" : "Trunk/Path";
        return vlan?.Equals("trunk", StringComparison.OrdinalIgnoreCase) == true ? "Trunk" : mode;
    }

    private static string InterfaceKey(string value) => PortLocationPolicy.InterfaceKey(value);

    private static string PhysicalPortKey(string switchIp, string interfaceName) =>
        $"{switchIp.Trim().ToLowerInvariant()}|{InterfaceKey(interfaceName)}";

    private static string MacKey(string value) =>
        new(value.Where(Uri.IsHexDigit).Select(char.ToUpperInvariant).ToArray());

    private static IXLWorksheet EnsureHistorySheet(XLWorkbook workbook)
    {
        var history = workbook.Worksheets.FirstOrDefault(x => x.Name.Equals("History", StringComparison.OrdinalIgnoreCase))
                      ?? workbook.AddWorksheet("History");
        var headers = new[]
        {
            "Device name", "Change time", "Event", "Changed fields", "Previous values", "IP", "MAC", "VLAN",
            "Port type", "Port", "Cisco IP", "Cisco", "Confidence", "Evidence", "Status", "Port description",
            "Port details"
        };
        for (var column = 1; column <= headers.Length; column++) history.Cell(1, column).Value = headers[column - 1];
        return history;
    }

    private static DeviceSnapshot ReadSnapshot(IXLWorksheet sheet, int row) => new(
        sheet.Cell(row, 1).GetString().Trim(), sheet.Cell(row, 2).GetString().Trim(),
        sheet.Cell(row, 3).GetString().Trim(), sheet.Cell(row, 4).GetString().Trim(),
        sheet.Cell(row, 5).GetString().Trim(), sheet.Cell(row, 6).GetString().Trim(),
        sheet.Cell(row, 7).GetString().Trim(), sheet.Cell(row, 8).GetString().Trim(),
        sheet.Cell(row, 9).GetString().Trim(), sheet.Cell(row, 10).GetString().Trim(),
        sheet.Cell(row, 11).GetString().Trim(), sheet.Cell(row, 13).GetString().Trim(),
        sheet.Cell(row, 14).GetString().Trim());

    private static IReadOnlyList<string> ChangedFields(DeviceSnapshot previous, DeviceSnapshot current)
    {
        var fields = new List<string>();
        if (!Same(previous.DeviceName, current.DeviceName)) fields.Add("Device name");
        if (!Same(previous.IpAddress, current.IpAddress)) fields.Add("IP");
        if (!Same(MacKey(previous.MacAddress), MacKey(current.MacAddress))) fields.Add("MAC");
        if (!Same(previous.Vlan, current.Vlan)) fields.Add("VLAN");
        if (!Same(previous.PortType, current.PortType)) fields.Add("Port type");
        if (!Same(previous.Port, current.Port)) fields.Add("Port");
        if (!Same(previous.CiscoIp, current.CiscoIp)) fields.Add("Cisco IP");
        if (!Same(previous.CiscoName, current.CiscoName)) fields.Add("Cisco");
        if (!Same(previous.Confidence, current.Confidence)) fields.Add("Confidence");
        if (!Same(previous.Evidence, current.Evidence)) fields.Add("Evidence");
        if (!Same(previous.Status, current.Status)) fields.Add("Status");
        if (!Same(previous.Description, current.Description)) fields.Add("Port description");
        if (!Same(previous.PortDetails, current.PortDetails)) fields.Add("Port details");
        return fields;
    }

    private static bool Same(string left, string right) =>
        left.Trim().Equals(right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static void AppendHistory(IXLWorksheet history, string eventName, string changedFields,
        DeviceSnapshot previous, DeviceSnapshot current, DateTimeOffset changedAt)
    {
        var row = (history.LastRowUsed()?.RowNumber() ?? 1) + 1;
        history.Cell(row, 1).Value = string.IsNullOrWhiteSpace(current.DeviceName) ? previous.DeviceName : current.DeviceName;
        history.Cell(row, 2).Value = changedAt.LocalDateTime;
        history.Cell(row, 2).Style.DateFormat.Format = "yyyy-mm-dd hh:mm:ss";
        history.Cell(row, 3).Value = eventName;
        history.Cell(row, 4).Value = changedFields;
        history.Cell(row, 5).Value = PreviousValues(previous, changedFields);
        history.Cell(row, 6).Value = current.IpAddress;
        history.Cell(row, 7).Value = current.MacAddress;
        history.Cell(row, 8).Value = current.Vlan;
        history.Cell(row, 9).Value = current.PortType;
        history.Cell(row, 10).Value = current.Port;
        history.Cell(row, 11).Value = current.CiscoIp;
        history.Cell(row, 12).Value = current.CiscoName;
        history.Cell(row, 13).Value = current.Confidence;
        history.Cell(row, 14).Value = current.Evidence;
        history.Cell(row, 15).Value = current.Status;
        history.Cell(row, 16).Value = current.Description;
        history.Cell(row, 17).Value = current.PortDetails;
    }

    private static string PreviousValues(DeviceSnapshot value, string changedFields)
    {
        if (value.IsEmpty) return string.Empty;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Device name"] = value.DeviceName, ["IP"] = value.IpAddress, ["MAC"] = value.MacAddress,
            ["VLAN"] = value.Vlan, ["Port type"] = value.PortType, ["Port"] = value.Port,
            ["Cisco IP"] = value.CiscoIp, ["Cisco"] = value.CiscoName, ["Confidence"] = value.Confidence,
            ["Evidence"] = value.Evidence, ["Status"] = value.Status,
            ["Port description"] = value.Description, ["Port details"] = value.PortDetails
        };
        var selected = fields.Where(x => changedFields.Contains(x.Key, StringComparison.OrdinalIgnoreCase))
            .Select(x => $"{x.Key}={x.Value}").ToList();
        return selected.Count == 0 ? $"IP={value.IpAddress}; MAC={value.MacAddress}; Port={value.CiscoIp}/{value.Port}" :
            string.Join("; ", selected);
    }

    private static void FormatHistorySheet(IXLWorksheet history)
    {
        var lastRow = Math.Max(1, history.LastRowUsed()?.RowNumber() ?? 1);
        var range = history.Range(1, 1, lastRow, 17);
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        range.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        range.Style.Border.BottomBorderColor = XLColor.LightGray;
        var header = history.Range(1, 1, 1, 17);
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E78");
        header.Style.Font.FontColor = XLColor.White;
        header.Style.Font.Bold = true;
        header.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        history.SheetView.FreezeRows(1);
        range.SetAutoFilter();
        history.Columns(1, 17).AdjustToContents(1, Math.Min(500, lastRow));
        history.Column(5).Width = Math.Min(55, Math.Max(20, history.Column(5).Width));
        history.Column(14).Width = Math.Min(55, Math.Max(20, history.Column(14).Width));
        history.Column(16).Width = Math.Min(40, Math.Max(18, history.Column(16).Width));
        history.Column(17).Width = Math.Min(60, Math.Max(22, history.Column(17).Width));
    }

    private sealed record DeviceSnapshot(string DeviceName, string IpAddress, string MacAddress, string Vlan,
        string PortType, string Port, string CiscoIp, string CiscoName, string Confidence, string Evidence,
        string Status, string Description, string PortDetails)
    {
        public bool IsEmpty => string.IsNullOrWhiteSpace(DeviceName) && string.IsNullOrWhiteSpace(IpAddress) &&
                               string.IsNullOrWhiteSpace(MacAddress);
    }

    private static string TryRun(CiscoCommandSession session, string command)
    {
        try { return session.Run(command, TimeSpan.FromSeconds(35)); }
        catch (TimeoutException) { return string.Empty; }
    }

    private static string IpSortKey(string ip) => IPAddress.TryParse(ip, out var parsed)
        ? string.Join('.', parsed.GetAddressBytes().Select(x => x.ToString("D3"))) : ip;

    private static IReadOnlyCollection<Ipv4Network> ParseNetworks(string value)
    {
        var networks = value.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Ipv4Network.Parse).Distinct().ToList();
        if (networks.Count == 0)
            throw new ArgumentException("حداقل یک CIDR معتبر وارد کنید؛ نمونه: 192.168.0.0/22, 192.168.100.0/24");
        if (networks.Any(x => x.AddressCount > 65536))
            throw new ArgumentException("هر شبکه نباید بزرگ‌تر از /16 باشد.");
        return networks;
    }

    private sealed record LivePortInventory(IReadOnlyCollection<MacInventoryEntry> Entries,
        IReadOnlySet<string> ActivePorts, IReadOnlyCollection<PortInventory> Ports,
        IReadOnlySet<string> ReadDevices, IReadOnlyDictionary<string, IReadOnlySet<string>> NeighborPorts);
    private sealed record InterfaceStatus(string InterfaceName, string Description, string Status, string Vlan,
        string Duplex, string Speed, string MediaType, string PortDetails);
    private sealed record PortInventory(string DeviceName, string DeviceIpAddress, string InterfaceName,
        string Status, string Vlan, string Duplex, string Speed, string MediaType, string Description,
        string PortDetails);

    private sealed record Ipv4Network(uint Network, int PrefixLength)
    {
        public long AddressCount => 1L << (32 - PrefixLength);

        public static Ipv4Network Parse(string value)
        {
            var parts = value.Trim().Split('/');
            if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var address) ||
                address.AddressFamily != AddressFamily.InterNetwork || !int.TryParse(parts[1], out var prefix) || prefix is < 0 or > 32)
                throw new ArgumentException("CIDR معتبر نیست؛ نمونه صحیح: 192.168.0.0/22");
            var raw = ToUInt(address);
            var mask = prefix == 0 ? 0U : uint.MaxValue << (32 - prefix);
            return new(raw & mask, prefix);
        }

        public IEnumerable<IPAddress> HostAddresses()
        {
            var count = (uint)AddressCount;
            var start = count > 2 ? 1U : 0U;
            var end = count > 2 ? count - 1 : count;
            for (var offset = start; offset < end; offset++) yield return FromUInt(Network + offset);
        }

        public bool Contains(string ip) => IPAddress.TryParse(ip, out var parsed) && Contains(parsed);
        public bool Contains(IPAddress ip)
        {
            if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
            var mask = PrefixLength == 0 ? 0U : uint.MaxValue << (32 - PrefixLength);
            return (ToUInt(ip) & mask) == Network;
        }

        private static uint ToUInt(IPAddress ip)
        {
            var bytes = ip.GetAddressBytes();
            return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
        }

        private static IPAddress FromUInt(uint value) => new(new[]
        {
            (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value
        });
    }
}
