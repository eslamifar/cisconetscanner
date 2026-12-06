using CiscoTopology.Application;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Text.RegularExpressions;

namespace CiscoTopology.Infrastructure.ClientLocation;

public sealed class CiscoClientLocator(
    ILogger<CiscoClientLocator> logger,
    IDeviceCredentialStore credentialStore,
    IClientLocationCache locationCache,
    IMacInventoryRepository macInventory) : IClientLocator
{
    public Task<MacInventoryRefreshResult> RefreshMacInventoryAsync(
        RefreshMacInventoryCommand command,
        IProgress<ClientLocationProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => RefreshMacInventory(command, progress, cancellationToken), cancellationToken);

    public Task<NetworkDiscoveryResult> DiscoverAsync(
        DiscoverNetworkCommand command,
        IProgress<ClientLocationProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Discover(command, progress, cancellationToken), cancellationToken);

    public Task<IReadOnlyCollection<ClientLocationResult>> LocateAsync(
        LocateClientCommand command,
        IProgress<ClientLocationProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Locate(command, progress, cancellationToken), cancellationToken);

    private IReadOnlyCollection<ClientLocationResult> Locate(
        LocateClientCommand command,
        IProgress<ClientLocationProgress>? progress,
        CancellationToken cancellationToken)
    {
        Validate(command);
        var target = command.Target.Trim();
        CiscoOutputParser.TryNormalizeTarget(target, out var targetIp, out var targetMac);
        var devices = command.KnownDeviceIpAddresses is { Count: > 0 }
            ? command.KnownDeviceIpAddresses.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : DiscoverDevices(command, progress, cancellationToken);
        Report(progress, "شروع تحلیل ورودی", 0, devices.Count,
            $"Input='{target}'; ParsedIp='{targetIp ?? "-"}'; ParsedMac='{targetMac ?? "-"}'; Devices={devices.Count}; Links={command.KnownLinks?.Count ?? 0}");

        if (targetMac is null && targetIp is null)
            targetIp = ResolveHostName(target);

        // A cached switch/port can prioritize reads, but never establishes the current identity of an IP/name.
        if (targetMac is null && targetIp is not null)
        {
            var localMac = LocalNetworkMacResolver.Resolve(targetIp);
            targetMac = ResolveMac(devices, targetIp, localMac, command, progress, cancellationToken, out var conflicting);
            if (conflicting)
            {
                Report(progress, PortLocationPolicy.ConflictingBindings, devices.Count, devices.Count);
                return [];
            }
        }
        if (targetMac is null)
        {
            Report(progress, $"برای IP {targetIp} هیچ MAC در جدول‌های ARP پیدا نشد.", devices.Count, devices.Count,
                $"FINAL_FAILURE stage=IP_TO_MAC; IP={targetIp}; Devices={string.Join(',', devices)}");
            return [];
        }

        Report(progress, $"MAC مبنا: {CiscoOutputParser.FormatMac(targetMac)}؛ شروع جست‌وجو در جدول‌های MAC", 0, devices.Count);
        var inventoryMatches = macInventory.Find(targetMac);
        var knownPorts = inventoryMatches.ToLookup(x => x.DeviceIpAddress, StringComparer.OrdinalIgnoreCase);
        var orderedDevices = devices.OrderByDescending(x => knownPorts[x].Any(entry =>
            !PortLocationPolicy.IsPath(entry.DeviceIpAddress, entry.InterfaceName, "", command.KnownLinks))).ToList();
        var observations = FindMac(orderedDevices, targetIp, targetMac, command, progress, cancellationToken, out var readDevices);
        observations.AddRange(inventoryMatches
            .Where(x => devices.Contains(x.DeviceIpAddress, StringComparer.OrdinalIgnoreCase) && !readDevices.Contains(x.DeviceIpAddress))
            .OrderByDescending(x => x.CapturedAt)
            .Select(x => new SearchObservation(new(x.DeviceName, x.DeviceIpAddress, x.InterfaceName, x.Vlan,
                    x.MacAddress, targetIp, PortLocationPolicy.InventoryMode(x.PortDetails), false, 0,
                    PortLocationPolicy.Label(PortLocationState.LastSeen), PortLocationPolicy.Label(PortLocationState.LastSeen)),
                false, false, PortLocationPolicy.IsPath(x.DeviceIpAddress, x.InterfaceName, "", command.KnownLinks))));

        var locations = FinalizeLocations(observations, readDevices.Count == devices.Count, devices.Count, progress);
        if (locations.Any(x => x.IsLikelyAttachment))
            locationCache.Save(new(target, targetIp, CiscoOutputParser.FormatMac(targetMac), locations, DateTimeOffset.UtcNow));
        return locations;
    }

    private MacInventoryRefreshResult RefreshMacInventory(
        RefreshMacInventoryCommand command,
        IProgress<ClientLocationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var capturedAt = DateTimeOffset.UtcNow;
        var entries = new List<MacInventoryEntry>();
        var failedDevices = 0;
        var checkedDevices = 0;
        foreach (var deviceIp in command.DeviceIpAddresses.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Report(progress, $"در حال ذخیره جدول کامل MAC از {deviceIp}", ++checkedDevices, command.DeviceIpAddresses.Count,
                $"MAC_INVENTORY_REFRESH device={deviceIp}; state=STARTED");
            try
            {
                using var session = new CiscoCommandSession(deviceIp, command.SshPort,
                    credentialStore.Get(deviceIp) ?? command.Credential);
                var hostname = CiscoOutputParser.ParseHostname(
                    session.Run("show running-config | include ^hostname"), deviceIp);
                var output = session.Run("show mac address-table", TimeSpan.FromSeconds(45));
                var deviceEntries = CiscoOutputParser.ParseAllMacTable(output);
                if (deviceEntries.Count == 0 || IsInvalidCommand(output))
                {
                    output = session.Run("show mac-address-table", TimeSpan.FromSeconds(45));
                    deviceEntries = CiscoOutputParser.ParseAllMacTable(output);
                }
                if (deviceEntries.Count == 0)
                    throw new InvalidOperationException("هیچ رکوردی از جدول MAC دستگاه دریافت نشد.");
                entries.AddRange(deviceEntries.Select(entry => new MacInventoryEntry(
                    hostname, deviceIp, entry.InterfaceName, entry.Vlan,
                    CiscoOutputParser.FormatMac(entry.MacAddress), capturedAt)));
                Report(progress, $"از {deviceIp} تعداد {deviceEntries.Count} رکورد MAC ذخیره شد.", checkedDevices, command.DeviceIpAddresses.Count,
                    $"MAC_INVENTORY_REFRESH device={deviceIp}; state=SUCCESS; records={deviceEntries.Count}; chars={output.Length}");
            }
            catch (Exception ex)
            {
                failedDevices++;
                logger.LogWarning(ex, "Could not capture the full MAC table from {DeviceIp}", deviceIp);
                Report(progress, $"دریافت جدول MAC از {deviceIp} ناموفق بود.", checkedDevices, command.DeviceIpAddresses.Count,
                    $"MAC_INVENTORY_REFRESH device={deviceIp}; state=FAILED; reason={FriendlyMessage(ex)}");
            }
        }

        if (failedDevices == 0)
        {
            macInventory.Replace(entries);
            Report(progress, $"پایگاه MAC به‌روزرسانی شد؛ {entries.Count} رکورد از {checkedDevices} دستگاه.", checkedDevices, checkedDevices,
                $"MAC_INVENTORY_SAVED entries={entries.Count}; devices={checkedDevices}; failed=0; capturedAt={capturedAt:O}");
        }
        else
        {
            Report(progress, "به‌روزرسانی پایگاه MAC ناقص بود و snapshot قبلی حفظ شد.", checkedDevices, checkedDevices,
                $"MAC_INVENTORY_NOT_SAVED entries={entries.Count}; devices={checkedDevices - failedDevices}; failed={failedDevices}");
        }
        return new(checkedDevices - failedDevices, entries.Count, failedDevices);
    }

    private sealed record SearchObservation(ClientLocationResult Location, bool Live, bool Connected, bool IsPath);

    private static IReadOnlyCollection<ClientLocationResult> FinalizeLocations(
        List<SearchObservation> observations, bool complete, int deviceCount, IProgress<ClientLocationProgress>? progress)
    {
        var decision = PortLocationPolicy.Decide(observations, x => new(x.Location.DeviceIpAddress,
            x.Location.InterfaceName, x.Location.Vlan, x.Location.InterfaceMode, x.Live, x.Connected, x.IsPath), complete);
        var locations = observations.Select(x =>
        {
            var verified = decision.State == PortLocationState.Verified && ReferenceEquals(x, decision.Candidate);
            var state = verified ? PortLocationState.Verified :
                x.IsPath ? PortLocationState.Unknown :
                decision.State == PortLocationState.Ambiguous ? PortLocationState.Ambiguous :
                !x.Live ? PortLocationState.LastSeen : PortLocationState.Unknown;
            var evidence = decision.State == PortLocationState.Ambiguous && !x.IsPath
                ? $"{decision.Reason}؛ {x.Location.Evidence}" : x.Location.Evidence;
            return x.Location with { IsLikelyAttachment = verified, ConfidenceLevel = PortLocationPolicy.Label(state), Evidence = evidence };
        }).ToList();
        foreach (var location in locations)
            Report(progress, $"ارزیابی {location.DeviceName} / {location.InterfaceName}", locations.Count, deviceCount,
                $"CANDIDATE device={location.DeviceName}({location.DeviceIpAddress}); port={location.InterfaceName}; mode={location.InterfaceMode}; vlan={location.Vlan}; state={location.ConfidenceLevel}; selected={location.IsLikelyAttachment}");
        return locations.OrderByDescending(x => x.IsLikelyAttachment)
            .ThenByDescending(x => x.AttachmentConfidence).ThenBy(x => x.DeviceName).ToList();
    }

    private NetworkDiscoveryResult Discover(
        DiscoverNetworkCommand command,
        IProgress<ClientLocationProgress>? progress,
        CancellationToken cancellationToken)
    {
        ValidateConnection(command.SeedIpAddress, command.SshPort, command.Credential);
        var maxDevices = Math.Clamp(command.MaxDevices, 1, 256);
        var queue = new Queue<string>();
        var queued = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { command.SeedIpAddress };
        var devices = new List<DiscoveredCiscoDevice>();
        var links = new List<DiscoveredCiscoLink>();
        var etherChannels = new Dictionary<string, IReadOnlyCollection<CiscoOutputParser.EtherChannelBundle>>(
            StringComparer.OrdinalIgnoreCase);
        queue.Enqueue(command.SeedIpAddress);

        while (queue.Count > 0 && devices.Count < maxDevices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var deviceIp = queue.Dequeue();
            Report(progress, $"در حال بررسی ورود و کشف همسایه‌های {deviceIp}", devices.Count, queued.Count);
            try
            {
                using var session = new CiscoCommandSession(deviceIp, command.SshPort,
                    credentialStore.Get(deviceIp) ?? command.Credential);
                var hostname = CiscoOutputParser.ParseHostname(
                    session.Run("show running-config | include ^hostname"), deviceIp);
                var details = CiscoOutputParser.ParseDeviceDetails(
                    session.Run("show version", TimeSpan.FromSeconds(35)));
                devices.Add(new(hostname, deviceIp, true, "قابل دسترسی", null, details));
                etherChannels[deviceIp] = CiscoOutputParser.ParseEtherChannelSummary(
                    TryRun(session, "show etherchannel summary"));

                foreach (var neighbor in CiscoOutputParser.ParseCdpNeighbors(
                             session.Run("show cdp neighbors detail", TimeSpan.FromSeconds(35))))
                {
                    links.Add(new(deviceIp, neighbor.LocalInterface, neighbor.IpAddress, neighbor.RemoteInterface));
                    if (queued.Count >= maxDevices) break;
                    if (queued.Add(neighbor.IpAddress)) queue.Enqueue(neighbor.IpAddress);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Cisco login validation failed for {DeviceIp}", deviceIp);
                devices.Add(new(deviceIp, deviceIp, false, "خطای اتصال", FriendlyMessage(ex)));
            }
        }

        Report(progress, $"کشف شبکه تمام شد؛ {devices.Count} دستگاه بررسی شد.", devices.Count, devices.Count);
        return new(devices, ResolveLinkInterfaces(ApplyEtherChannels(links, etherChannels)));
    }

    private static IReadOnlyCollection<DiscoveredCiscoLink> ApplyEtherChannels(
        IReadOnlyCollection<DiscoveredCiscoLink> links,
        IReadOnlyDictionary<string, IReadOnlyCollection<CiscoOutputParser.EtherChannelBundle>> channels)
    {
        return links.Select(link => link with
        {
            SourceAggregateInterface = DescribeAggregate(link.SourceIpAddress, link.SourceInterface, channels)
        }).ToList();
    }

    private static string? DescribeAggregate(string deviceIp, string interfaceName,
        IReadOnlyDictionary<string, IReadOnlyCollection<CiscoOutputParser.EtherChannelBundle>> channels)
    {
        if (!channels.TryGetValue(deviceIp, out var bundles)) return null;
        var key = InterfaceKey(interfaceName);
        var bundle = bundles.FirstOrDefault(candidate =>
            InterfaceKey(candidate.Name) == key || candidate.Members.Any(member => InterfaceKey(member) == key));
        return bundle is null
            ? null
            : $"{bundle.Name} [{string.Join(", ", bundle.Members)}]";
    }

    private static IReadOnlyCollection<DiscoveredCiscoLink> ResolveLinkInterfaces(
        IReadOnlyCollection<DiscoveredCiscoLink> links)
    {
        return links.Select(link =>
        {
            var reverse = links.FirstOrDefault(candidate =>
                candidate.SourceIpAddress.Equals(link.TargetIpAddress, StringComparison.OrdinalIgnoreCase) &&
                candidate.TargetIpAddress.Equals(link.SourceIpAddress, StringComparison.OrdinalIgnoreCase));
            return reverse is null
                ? link
                : link with
                {
                    TargetInterface = string.IsNullOrWhiteSpace(link.TargetInterface) || link.TargetInterface == "?"
                        ? reverse.SourceInterface
                        : link.TargetInterface,
                    TargetAggregateInterface = link.TargetAggregateInterface ?? reverse.SourceAggregateInterface
                };
        }).Distinct().ToList();
    }

    private IReadOnlyCollection<string> DiscoverDevices(
        LocateClientCommand command,
        IProgress<ClientLocationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var maxDevices = command.DiscoverNeighbors ? Math.Clamp(command.MaxDevices, 1, 256) : 1;
        var queue = new Queue<string>();
        var queued = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { command.SeedIpAddress };
        var devices = new List<string>();
        queue.Enqueue(command.SeedIpAddress);

        while (queue.Count > 0 && devices.Count < maxDevices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var deviceIp = queue.Dequeue();
            devices.Add(deviceIp);
            Report(progress, $"در حال کشف تجهیزات از {deviceIp}", devices.Count, queued.Count);
            if (!command.DiscoverNeighbors) continue;

            try
            {
                using var session = OpenSession(deviceIp, command);
                foreach (var neighborIp in CiscoOutputParser.ParseCdpNeighborIps(session.Run("show cdp neighbors detail", TimeSpan.FromSeconds(35))))
                {
                    if (queued.Count >= maxDevices) break;
                    if (queued.Add(neighborIp)) queue.Enqueue(neighborIp);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not discover neighbors from {DeviceIp}", deviceIp);
                Report(progress, $"دسترسی به {deviceIp} برای کشف همسایه‌ها ناموفق بود", devices.Count, queued.Count);
            }
        }
        return devices;
    }

    private string? ResolveMac(
        IReadOnlyCollection<string> devices, string targetIp, string? localMac, LocateClientCommand command,
        IProgress<ClientLocationProgress>? progress, CancellationToken cancellationToken, out bool conflicting)
    {
        conflicting = false;
        for (var pass = 1; pass <= 2; pass++)
        {
            var observations = new List<string>();
            if (localMac is not null) observations.Add(localMac);
            var checkedCount = 0;
            foreach (var deviceIp in devices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Report(progress, $"در حال یافتن MAC مربوط به {targetIp} روی {deviceIp}", ++checkedCount, devices.Count);
                try
                {
                    using var session = OpenSession(deviceIp, command);
                    // Probe only on a retry when existing live queries yielded no mapping anywhere.
                    if (pass > 1) TryRun(session, $"ping {targetIp} repeat 2 timeout 1");
                    var commands = new[]
                    {
                        $"show ip arp {targetIp}", $"show ip arp vrf all | include {targetIp}",
                        $"show device-tracking database | include {targetIp}",
                        $"show ip dhcp snooping binding | include {targetIp}"
                    };
                    foreach (var query in commands)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var output = TryRun(session, query);
                        if (query == commands[0] && IsInvalidCommand(output))
                            output = TryRun(session, $"show ip arp | include {targetIp}");
                        observations.AddRange(CiscoOutputParser.ParseIpMacBindings(output)
                            .Where(binding => binding.IpAddress == targetIp).Select(binding => binding.MacAddress));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not read IP/MAC evidence from {DeviceIp}", deviceIp);
                }
            }

            var mac = PortLocationPolicy.UniqueMac(observations, out conflicting);
            if (mac is not null || conflicting) return mac;
        }
        return null;
    }

    private List<SearchObservation> FindMac(
        IReadOnlyCollection<string> devices, string? targetIp, string targetMac, LocateClientCommand command,
        IProgress<ClientLocationProgress>? progress, CancellationToken cancellationToken, out HashSet<string> readDevices)
    {
        readDevices = new(StringComparer.OrdinalIgnoreCase);
        var results = new List<SearchObservation>();
        var ciscoMac = CiscoOutputParser.ToCiscoMac(targetMac);
        var checkedCount = 0;
        foreach (var deviceIp in devices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Report(progress, $"در حال جست‌وجوی MAC روی {deviceIp}", ++checkedCount, devices.Count);
            try
            {
                using var session = OpenSession(deviceIp, command);
                var hostname = CiscoOutputParser.ParseHostname(session.Run("show running-config | include ^hostname"), deviceIp);
                var output = ReadMacTable(session, ciscoMac);
                if (output is null) continue;
                foreach (var entry in CiscoOutputParser.ParseMacTable(output, targetMac))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var mode = CiscoOutputParser.ParseInterfaceMode(TryRun(session, $"show interfaces {entry.InterfaceName} switchport"));
                    var path = PortLocationPolicy.IsPath(deviceIp, entry.InterfaceName, mode, command.KnownLinks);
                    var status = TryRun(session, $"show interfaces {entry.InterfaceName}");
                    var connected = Regex.IsMatch(status, @"(?im)^\S+ is up, line protocol is up\b");
                    var location = new ClientLocationResult(hostname, deviceIp, entry.InterfaceName, entry.Vlan,
                        CiscoOutputParser.FormatMac(targetMac), targetIp, mode, false, 0, "", "");
                    if (!path)
                    {
                        var cdp = TryRun(session, $"show cdp neighbors interface {entry.InterfaceName} detail");
                        var lldp = TryRun(session, $"show lldp neighbors interface {entry.InterfaceName} detail");
                        path = HasNetworkNeighbor(cdp) || HasNetworkNeighbor(lldp);
                    }
                    location = path
                        ? WithConfidence(location, -100, ["پورت زیرساختی CDP"])
                        : EnrichWithEndpointEvidence(session, location, progress);
                    results.Add(new(location, true, connected, path));
                }
                readDevices.Add(deviceIp);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not search MAC table on {DeviceIp}", deviceIp);
                Report(progress, $"خواندن جدول MAC از {deviceIp} ناموفق بود: {FriendlyMessage(ex)}", checkedCount, devices.Count);
            }
        }
        return results;
    }

    private static string? ReadMacTable(CiscoCommandSession session, string ciscoMac)
    {
        foreach (var query in new[] { $"show mac address-table address {ciscoMac}",
                     $"show mac-address-table address {ciscoMac}", "show mac address-table", "show mac-address-table" })
        {
            var output = TryRun(session, query);
            if (CiscoOutputParser.IsMacTableOutput(output)) return output;
        }
        return null;
    }

    private CiscoCommandSession OpenSession(string deviceIp, LocateClientCommand command) =>
        new(deviceIp, command.SshPort, credentialStore.Get(deviceIp) ?? command.Credential);

    private static string TryRun(CiscoCommandSession session, string command)
    {
        try { return session.Run(command); }
        catch (TimeoutException) { return string.Empty; }
    }

    private static int CalculateAttachmentScore(ClientLocationResult location)
    {
        var score = 0;
        if (location.InterfaceMode.Contains("access", StringComparison.OrdinalIgnoreCase)) score += 100;
        if (location.InterfaceMode.Contains("trunk", StringComparison.OrdinalIgnoreCase)) score -= 20;
        var interfaceKey = InterfaceKey(location.InterfaceName);
        if (interfaceKey.StartsWith("po", StringComparison.OrdinalIgnoreCase) ||
            location.InterfaceName.Contains("port-channel", StringComparison.OrdinalIgnoreCase)) score -= 70;
        else score += 15;
        return score;
    }

    private static ClientLocationResult EnrichWithEndpointEvidence(
        CiscoCommandSession session,
        ClientLocationResult location,
        IProgress<ClientLocationProgress>? progress)
    {
        var score = CalculateAttachmentScore(location);
        var evidence = new List<string>();
        var ciscoMac = CiscoOutputParser.ToCiscoMac(
            new string(location.MacAddress.Where(Uri.IsHexDigit).ToArray()));

        var authentication = TryRun(session, $"show authentication sessions mac {ciscoMac} details");
        if (IsInvalidCommand(authentication))
            authentication = TryRun(session, $"show access-session mac {ciscoMac} details");
        if (OutputMatchesInterface(authentication, location.InterfaceName) &&
            (authentication.Contains("Authorized", StringComparison.OrdinalIgnoreCase) ||
             authentication.Contains("Authz Success", StringComparison.OrdinalIgnoreCase)))
        {
            score += 350;
            evidence.Add("جلسه فعال 802.1X/MAB");
        }

        var tracking = TryRun(session, $"show device-tracking database mac {ciscoMac} details");
        if (OutputMatchesInterface(tracking, location.InterfaceName))
        {
            if (Regex.IsMatch(tracking, @"(?i)\bREACHABLE\b"))
            {
                score += 220;
                evidence.Add("Device Tracking: REACHABLE");
            }
            else
            {
                score += 130;
                evidence.Add("Device Tracking روی همین پورت");
            }
        }

        var dhcp = TryRun(session, $"show ip dhcp snooping binding | include {ciscoMac}");
        if (OutputMatchesInterface(dhcp, location.InterfaceName))
        {
            score += 180;
            evidence.Add("DHCP Snooping Binding");
        }

        if (evidence.Count == 0)
            evidence.Add(location.InterfaceMode.Contains("access", StringComparison.OrdinalIgnoreCase)
                ? "MAC روی پورت Access بدون همسایه شبکه"
                : "فقط مشاهده در جدول MAC");

        Report(progress, $"جمع‌آوری شواهد {location.DeviceName} / {location.InterfaceName}", 0, 0,
            $"ENDPOINT_EVIDENCE device={location.DeviceIpAddress}; port={location.InterfaceName}; score={score}; evidence={string.Join('|', evidence)}; authChars={authentication.Length}; trackingChars={tracking.Length}; dhcpChars={dhcp.Length}");
        return WithConfidence(location, score, evidence);
    }

    private static ClientLocationResult WithConfidence(
        ClientLocationResult location,
        int score,
        IReadOnlyCollection<string> evidence) => location with
    {
        AttachmentConfidence = score,
        ConfidenceLevel = score switch
        {
            >= 300 => "بسیار بالا",
            >= 180 => "بالا",
            >= 80 => "متوسط",
            _ => "پایین"
        },
        Evidence = string.Join("؛ ", evidence)
    };

    private static bool OutputMatchesInterface(string output, string interfaceName) =>
        Regex.Matches(output, @"(?i)\b(?:GigabitEthernet|TenGigabitEthernet|FastEthernet|Port-channel|Ethernet|Gi|Te|Fa|Po|Eth)\S+")
            .Select(match => match.Value.TrimEnd(',', ':'))
            .Any(found => InterfaceKey(found).Equals(InterfaceKey(interfaceName), StringComparison.OrdinalIgnoreCase));

    private static bool HasNetworkNeighbor(string output) => !IsInvalidCommand(output) &&
        (Regex.IsMatch(output, @"(?im)\bCapabilities:\s*[^\r\n]*(?:\bSwitch\b|\bRouter\b|\bBridge\b)") ||
         Regex.IsMatch(output, @"(?im)^Enabled Capabilities:\s*[BRS](?:[ ,]|$)"));

    private static string InterfaceKey(string value) => PortLocationPolicy.InterfaceKey(value);

    private static string ResolveHostName(string hostName)
    {
        try
        {
            var addresses = Dns.GetHostAddresses(hostName)
                .Where(x => x.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).Distinct().Take(2).ToList();
            return addresses.Count switch
            {
                1 => addresses[0].ToString(),
                0 => throw new ArgumentException($"برای نام {hostName} هیچ IPv4 پیدا نشد."),
                _ => throw new ArgumentException("نام به چند IPv4 اشاره می‌کند؛ با IP جستجو کنید.")
            };
        }
        catch (System.Net.Sockets.SocketException)
        {
            throw new ArgumentException($"نام دستگاه «{hostName}» توسط DNS پیدا نشد.");
        }
    }

    private static void Validate(LocateClientCommand command)
    {
        ValidateConnection(command.SeedIpAddress, command.SshPort, command.Credential);
        if (string.IsNullOrWhiteSpace(command.Target)) throw new ArgumentException("نام دستگاه، IPv4 یا MAC را وارد کنید.");
    }

    private static void ValidateConnection(string seedIpAddress, int sshPort, SshCredential credential)
    {
        if (!System.Net.IPAddress.TryParse(seedIpAddress, out _)) throw new ArgumentException("IP دستگاه اولیه معتبر نیست.");
        if (sshPort is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(sshPort), "پورت SSH معتبر نیست.");
        if (string.IsNullOrWhiteSpace(credential.Username) || string.IsNullOrEmpty(credential.Password)) throw new ArgumentException("نام کاربری و رمز عبور الزامی است.");
    }

    private static string FriendlyMessage(Exception exception) => exception switch
    {
        Renci.SshNet.Common.SshAuthenticationException => "نام کاربری یا رمز عبور SSH صحیح نیست.",
        InvalidOperationException => exception.Message,
        TimeoutException => "دستگاه در زمان تعیین‌شده پاسخ نداد.",
        System.Net.Sockets.SocketException => "IP یا پورت SSH در دسترس نیست.",
        Renci.SshNet.Common.SshConnectionException => "اتصال SSH برقرار نشد.",
        Renci.SshNet.Common.SshException => "خطا در مذاکره یا اجرای دستورات SSH.",
        _ => "خطای غیرمنتظره هنگام اتصال به دستگاه."
    };

    private static bool IsInvalidCommand(string output) =>
        output.Contains("Invalid input", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("Unknown command", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("Incomplete command", StringComparison.OrdinalIgnoreCase);

    private static void Report(
        IProgress<ClientLocationProgress>? progress,
        string message,
        int checkedDevices,
        int discoveredDevices,
        string? diagnosticDetail = null) =>
        progress?.Report(new(message, checkedDevices, discoveredDevices, diagnosticDetail));
}
