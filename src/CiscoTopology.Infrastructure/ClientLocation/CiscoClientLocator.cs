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

        var usedCachedResolution = false;
        if (targetMac is null)
        {
            var cachedResolution = locationCache.Get(target);
            if (cachedResolution is not null &&
                CiscoOutputParser.TryNormalizeTarget(cachedResolution.MacAddress, out _, out var resolvedCachedMac) &&
                resolvedCachedMac is not null)
            {
                targetMac = resolvedCachedMac;
                targetIp ??= cachedResolution.IpAddress;
                usedCachedResolution = true;
                Report(progress, $"نگاشت قبلی ورودی به MAC از cache خوانده شد: {cachedResolution.MacAddress}", 0, devices.Count,
                    $"QUERY_TO_MAC_CACHE_HIT query='{target}'; ip={targetIp}; mac={cachedResolution.MacAddress}; verifiedAt={cachedResolution.VerifiedAt:O}");
            }
        }

        if (targetMac is null && targetIp is null)
        {
            targetIp = ResolveHostName(target);
            Report(progress, $"نام {target} به IP {targetIp} تبدیل شد.", 0, devices.Count,
                $"DNS success; Host='{target}'; IPv4='{targetIp}'");
        }

        if (targetMac is null && targetIp is not null)
        {
            targetMac = LocalNetworkMacResolver.Resolve(targetIp);
            if (targetMac is not null)
                Report(progress, $"IP {targetIp} بدون نیاز به Cisco به MAC {CiscoOutputParser.FormatMac(targetMac)} تبدیل شد.", 0, devices.Count,
                    $"Local resolver success; IP={targetIp}; MAC={CiscoOutputParser.FormatMac(targetMac)}");
            else
            {
                Report(progress, "Resolver محلی نتیجه‌ای نداشت؛ شروع بررسی Cisco", 0, devices.Count,
                    $"Local resolver miss; IP={targetIp}");
                targetMac = ResolveMac(devices, targetIp, command, progress, cancellationToken);
            }
        }
        if (targetMac is null)
        {
            Report(progress, $"برای IP {targetIp} هیچ MAC در جدول‌های ARP پیدا نشد.", devices.Count, devices.Count,
                $"FINAL_FAILURE stage=IP_TO_MAC; IP={targetIp}; ForcePasses=3; Devices={string.Join(',', devices)}");
            return [];
        }

        Report(progress, $"MAC مبنا: {CiscoOutputParser.FormatMac(targetMac)}؛ شروع جست‌وجو در جدول‌های MAC", 0, devices.Count);

        var inventoryMatches = macInventory.Find(targetMac);
        var availableInventoryMatches = inventoryMatches
            .Where(entry => devices.Contains(entry.DeviceIpAddress, StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(entry => InventoryCandidateScore(entry, command.KnownLinks))
            .ToList();
        var inventoryDevices = availableInventoryMatches.Select(x => x.DeviceIpAddress)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Report(progress, $"پایگاه MAC بررسی شد؛ {inventoryMatches.Count} رکورد پیدا شد.", 0, devices.Count,
            $"MAC_INVENTORY_LOOKUP mac={CiscoOutputParser.FormatMac(targetMac)}; records={inventoryMatches.Count}; devices={string.Join(',', inventoryDevices)}");
        if (inventoryDevices.Count > 0)
        {
            var verifiedInventoryLocations = FinalizeLocations(
                VerifyInventoryCandidate(availableInventoryMatches, targetIp, targetMac, command, progress, cancellationToken),
                inventoryDevices.Count, progress);
            if (verifiedInventoryLocations.Count > 0)
            {
                Report(progress, "نتیجه‌ی پایگاه MAC روی Cisco تأیید شد.", verifiedInventoryLocations.Count, devices.Count,
                    $"MAC_INVENTORY_VERIFIED locations={verifiedInventoryLocations.Count}");
                locationCache.Save(new(target, targetIp, CiscoOutputParser.FormatMac(targetMac), verifiedInventoryLocations, DateTimeOffset.UtcNow));
                return verifiedInventoryLocations;
            }
            Report(progress, "رکورد پایگاه MAC معتبر نبود؛ جست‌وجوی کامل آغاز می‌شود.", 0, devices.Count,
                "MAC_INVENTORY_VERIFICATION_FAILED; fallback=FULL_SEARCH");
        }

        if (usedCachedResolution)
        {
            Report(progress, "نگاشت قبلی نام/IP به MAC تأیید نشد؛ MAC دوباره محاسبه می‌شود.", 0, devices.Count,
                $"QUERY_TO_MAC_CACHE_INVALID query='{target}'; fallback=RESOLVE_AGAIN");
            targetMac = null;
            if (targetIp is null) targetIp = ResolveHostName(target);
            targetMac = targetIp is null ? null : LocalNetworkMacResolver.Resolve(targetIp);
            if (targetMac is null && targetIp is not null)
                targetMac = ResolveMac(devices, targetIp, command, progress, cancellationToken);
            if (targetMac is null) return [];
            Report(progress, $"MAC جدید پس از fallback: {CiscoOutputParser.FormatMac(targetMac)}", 0, devices.Count);
        }

        var locations = FinalizeLocations(
            FindMac(devices, targetIp, targetMac, command, progress, cancellationToken).ToList(),
            devices.Count, progress);
        if (locations.Count > 0)
        {
            locationCache.Save(new(target, targetIp, CiscoOutputParser.FormatMac(targetMac), locations, DateTimeOffset.UtcNow));
            Report(progress, "نتیجه‌ی جدید در cache ذخیره شد.", locations.Count, devices.Count,
                $"CACHE_SAVED query='{target}'; ip={targetIp}; mac={CiscoOutputParser.FormatMac(targetMac)}; locations={locations.Count}");
        }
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

    private static IReadOnlyCollection<ClientLocationResult> FinalizeLocations(
        List<ClientLocationResult> locations,
        int deviceCount,
        IProgress<ClientLocationProgress>? progress)
    {
        var bestLocation = locations.OrderByDescending(x => x.AttachmentConfidence).FirstOrDefault();
        if (bestLocation is not null && bestLocation.AttachmentConfidence >= 80)
        {
            locations = locations.Select(location => location with
            {
                IsLikelyAttachment = SameLocation(location, bestLocation)
            }).ToList();
        }
        else
        {
            locations = locations.Select(location => location with { IsLikelyAttachment = false }).ToList();
        }

        foreach (var location in locations)
        {
            Report(progress, $"ارزیابی {location.DeviceName} / {location.InterfaceName}", locations.Count, deviceCount,
                $"CANDIDATE device={location.DeviceName}({location.DeviceIpAddress}); port={location.InterfaceName}; mode={location.InterfaceMode}; vlan={location.Vlan}; score={location.AttachmentConfidence}; selected={location.IsLikelyAttachment}");
        }

        return locations.OrderByDescending(x => x.IsLikelyAttachment)
            .ThenByDescending(x => x.AttachmentConfidence)
            .ThenBy(x => x.DeviceName).ToList();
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
        IReadOnlyCollection<string> devices,
        string targetIp,
        LocateClientCommand command,
        IProgress<ClientLocationProgress>? progress,
        CancellationToken cancellationToken)
    {
        const int forcePasses = 3;
        for (var pass = 1; pass <= forcePasses; pass++)
        {
            var checkedCount = 0;
            Report(progress, $"مرحله Force ARP، دور {pass} از {forcePasses}", 0, devices.Count,
                $"ARP pass {pass}/{forcePasses} started");
            foreach (var deviceIp in devices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Report(progress, $"در حال یافتن MAC مربوط به {targetIp} روی {deviceIp} — دور {pass}", ++checkedCount, devices.Count);
                try
                {
                    using var session = OpenSession(deviceIp, command);
                    TryRun(session, $"ping {targetIp} repeat 5 timeout 1");
                    WaitForNetworkRefresh(cancellationToken, 500);
                    var arpCommands = new[]
                    {
                        $"show ip arp {targetIp}",
                        $"show ip arp | include {targetIp}",
                        $"show ip arp | i {targetIp}",
                        $"show ip arp vrf all | include {targetIp}",
                        $"show arp | include {targetIp}",
                        "show ip arp",
                        $"show device-tracking database | include {targetIp}",
                        $"show ip device tracking all | include {targetIp}",
                        $"show ip dhcp snooping binding | include {targetIp}",
                        $"show ip source binding | include {targetIp}"
                    };
                    foreach (var arpCommand in arpCommands)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var output = TryRun(session, arpCommand);
                        var mac = CiscoOutputParser.ParseArpMac(output, targetIp);
                        Report(progress, $"بررسی {ShortCommand(arpCommand)} روی {deviceIp}", checkedCount, devices.Count,
                            CommandDiagnostic(deviceIp, arpCommand, output, mac is not null ? "MAC_MATCH" : "NO_MATCH", targetIp));
                        if (mac is null) continue;
                        Report(progress, $"IP {targetIp} روی {deviceIp} به MAC {CiscoOutputParser.FormatMac(mac)} تبدیل شد.", checkedCount, devices.Count);
                        return mac;
                    }
                    Report(progress, $"روی {deviceIp} رکورد ARP/Tracking برای {targetIp} وجود ندارد — دور {pass}.", checkedCount, devices.Count);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Could not read ARP table from {DeviceIp}", deviceIp);
                    Report(progress, $"خواندن ARP از {deviceIp} ناموفق بود: {FriendlyMessage(ex)}", checkedCount, devices.Count);
                }
            }
            if (pass < forcePasses) WaitForNetworkRefresh(cancellationToken, 1200);
        }
        return null;
    }

    private List<ClientLocationResult> VerifyInventoryCandidate(
        IReadOnlyCollection<MacInventoryEntry> inventoryMatches,
        string? targetIp,
        string targetMac,
        LocateClientCommand command,
        IProgress<ClientLocationProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (inventoryMatches.Count == 0) return [];
        var bestScore = inventoryMatches.Max(entry => InventoryCandidateScore(entry, command.KnownLinks));
        var candidates = inventoryMatches
            .Where(entry => InventoryCandidateScore(entry, command.KnownLinks) == bestScore)
            .GroupBy(entry => entry.DeviceIpAddress, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Take(2).ToList();
        var results = new List<ClientLocationResult>();
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Report(progress, $"تأیید سریع رکورد پایگاه روی {candidate.DeviceIpAddress}", 0, candidates.Count,
                $"MAC_INVENTORY_FAST_VERIFY device={candidate.DeviceIpAddress}; cachedPort={candidate.InterfaceName}; cachedVlan={candidate.Vlan}; score={bestScore}");
            try
            {
                using var session = OpenSession(candidate.DeviceIpAddress, command);
                var ciscoMac = CiscoOutputParser.ToCiscoMac(targetMac);
                var output = TryRun(session, $"show mac address-table address {ciscoMac}");
                var entries = CiscoOutputParser.ParseMacTable(output, targetMac);
                if (entries.Count == 0 && IsInvalidCommand(output))
                {
                    output = TryRun(session, $"show mac-address-table address {ciscoMac}");
                    entries = CiscoOutputParser.ParseMacTable(output, targetMac);
                }
                foreach (var entry in entries)
                {
                    var mode = CiscoOutputParser.ParseInterfaceMode(
                        TryRun(session, $"show interfaces {entry.InterfaceName} switchport"));
                    var notInfrastructure = !IsDiscoveredInfrastructurePort(
                        command.KnownLinks, candidate.DeviceIpAddress, entry.InterfaceName);
                    var location = new ClientLocationResult(candidate.DeviceName, candidate.DeviceIpAddress,
                        entry.InterfaceName, entry.Vlan, CiscoOutputParser.FormatMac(targetMac), targetIp,
                        mode, notInfrastructure, 0, "", "");
                    results.Add(EnrichWithEndpointEvidence(session, location, progress));
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Fast inventory verification failed on {DeviceIp}", candidate.DeviceIpAddress);
                Report(progress, $"تأیید سریع روی {candidate.DeviceIpAddress} ناموفق بود.", 0, candidates.Count,
                    $"MAC_INVENTORY_FAST_VERIFY_FAILED device={candidate.DeviceIpAddress}; reason={FriendlyMessage(ex)}");
            }
        }
        return results.DistinctBy(x => $"{x.DeviceIpAddress}|{x.InterfaceName}|{x.MacAddress}").ToList();
    }

    private static int InventoryCandidateScore(
        MacInventoryEntry entry,
        IReadOnlyCollection<DiscoveredCiscoLink>? links)
    {
        var score = IsDiscoveredInfrastructurePort(links, entry.DeviceIpAddress, entry.InterfaceName) ? -100 : 60;
        var interfaceKey = InterfaceKey(entry.InterfaceName);
        if (interfaceKey.StartsWith("po", StringComparison.OrdinalIgnoreCase) ||
            entry.InterfaceName.Contains("port-channel", StringComparison.OrdinalIgnoreCase)) score -= 70;
        else score += 20;
        return score;
    }

    private IEnumerable<ClientLocationResult> FindMac(
        IReadOnlyCollection<string> devices,
        string? targetIp,
        string targetMac,
        LocateClientCommand command,
        IProgress<ClientLocationProgress>? progress,
        CancellationToken cancellationToken)
    {
        const int forcePasses = 2;
        var allResults = new List<ClientLocationResult>();
        for (var pass = 1; pass <= forcePasses; pass++)
        {
            var checkedCount = 0;
            Report(progress, $"مرحله Force MAC، دور {pass} از {forcePasses}", 0, devices.Count);
            foreach (var deviceIp in devices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Report(progress, $"در حال جست‌وجوی MAC روی {deviceIp} — دور {pass}", ++checkedCount, devices.Count);
                try
                {
                    using var session = OpenSession(deviceIp, command);
                    var hostname = CiscoOutputParser.ParseHostname(session.Run("show running-config | include ^hostname"), deviceIp);
                    var ciscoMac = CiscoOutputParser.ToCiscoMac(targetMac);
                    var outputs = new[]
                    {
                        TryRun(session, $"show mac address-table address {ciscoMac}"),
                        TryRun(session, $"show mac-address-table address {ciscoMac}"),
                        TryRun(session, $"show mac address-table | include {ciscoMac}"),
                        TryRun(session, "show mac address-table")
                    };
                    var entries = outputs.SelectMany(x => CiscoOutputParser.ParseMacTable(x, targetMac)).Distinct().ToList();
                    Report(progress, $"{entries.Count} رکورد MAC روی {deviceIp}", checkedCount, devices.Count,
                        $"MAC_TABLE device={deviceIp}; target={ciscoMac}; parsedEntries={entries.Count}; outputLengths={string.Join(',', outputs.Select(x => x.Length))}; invalidCommands={outputs.Count(IsInvalidCommand)}");
                    foreach (var entry in entries)
                    {
                        var mode = CiscoOutputParser.ParseInterfaceMode(TryRun(session, $"show interfaces {entry.InterfaceName} switchport"));
                        var likelyAttachment = !IsDiscoveredInfrastructurePort(command.KnownLinks, deviceIp, entry.InterfaceName);
                        var location = new ClientLocationResult(hostname, deviceIp, entry.InterfaceName, entry.Vlan,
                            CiscoOutputParser.FormatMac(targetMac), targetIp, mode, likelyAttachment, 0, "", "");
                        allResults.Add(likelyAttachment
                            ? EnrichWithEndpointEvidence(session, location, progress)
                            : WithConfidence(location, CalculateAttachmentScore(location), ["پورت زیرساختی CDP"]));
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Could not search MAC table on {DeviceIp}", deviceIp);
                    Report(progress, $"خواندن جدول MAC از {deviceIp} ناموفق بود: {FriendlyMessage(ex)}", checkedCount, devices.Count);
                }
            }
            if (allResults.Count > 0) break;
            if (pass < forcePasses) WaitForNetworkRefresh(cancellationToken, 1200);
        }
        return allResults.DistinctBy(x => $"{x.DeviceIpAddress}|{x.InterfaceName}|{x.MacAddress}").ToList();
    }

    private CiscoCommandSession OpenSession(string deviceIp, LocateClientCommand command) =>
        new(deviceIp, command.SshPort, credentialStore.Get(deviceIp) ?? command.Credential);

    private static string TryRun(CiscoCommandSession session, string command)
    {
        try { return session.Run(command); }
        catch (TimeoutException) { return string.Empty; }
    }

    private static void WaitForNetworkRefresh(CancellationToken cancellationToken, int milliseconds)
    {
        if (cancellationToken.WaitHandle.WaitOne(milliseconds))
            cancellationToken.ThrowIfCancellationRequested();
    }

    private static bool IsDiscoveredInfrastructurePort(
        IReadOnlyCollection<DiscoveredCiscoLink>? links,
        string deviceIp,
        string interfaceName) => links?.Any(link =>
            link.SourceIpAddress.Equals(deviceIp, StringComparison.OrdinalIgnoreCase) &&
            InterfaceKey(link.SourceInterface).Equals(InterfaceKey(interfaceName), StringComparison.OrdinalIgnoreCase)) == true;

    private static int CalculateAttachmentScore(ClientLocationResult location)
    {
        var score = location.IsLikelyAttachment ? 35 : -100;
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
            if (tracking.Contains("REACHABLE", StringComparison.OrdinalIgnoreCase))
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

        var cdp = TryRun(session, $"show cdp neighbors interface {location.InterfaceName} detail");
        var lldp = TryRun(session, $"show lldp neighbors interface {location.InterfaceName} detail");
        if (HasNetworkNeighbor(cdp) || HasNetworkNeighbor(lldp))
        {
            score -= 250;
            evidence.Add("همسایه CDP/LLDP روی پورت");
        }

        if (evidence.Count == 0)
            evidence.Add(location.InterfaceMode.Contains("access", StringComparison.OrdinalIgnoreCase)
                ? "MAC روی پورت Access بدون همسایه شبکه"
                : "فقط مشاهده در جدول MAC");

        Report(progress, $"جمع‌آوری شواهد {location.DeviceName} / {location.InterfaceName}", 0, 0,
            $"ENDPOINT_EVIDENCE device={location.DeviceIpAddress}; port={location.InterfaceName}; score={score}; evidence={string.Join('|', evidence)}; authChars={authentication.Length}; trackingChars={tracking.Length}; dhcpChars={dhcp.Length}; cdpNeighbor={HasNetworkNeighbor(cdp)}; lldpNeighbor={HasNetworkNeighbor(lldp)}");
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
        (output.Contains("Device ID:", StringComparison.OrdinalIgnoreCase) ||
         output.Contains("System Name:", StringComparison.OrdinalIgnoreCase));

    private static bool SameLocation(ClientLocationResult left, ClientLocationResult right) =>
        left.DeviceIpAddress.Equals(right.DeviceIpAddress, StringComparison.OrdinalIgnoreCase) &&
        InterfaceKey(left.InterfaceName).Equals(InterfaceKey(right.InterfaceName), StringComparison.OrdinalIgnoreCase);

    private static string InterfaceKey(string value) => value.Trim()
        .Replace("TenGigabitEthernet", "Te", StringComparison.OrdinalIgnoreCase)
        .Replace("GigabitEthernet", "Gi", StringComparison.OrdinalIgnoreCase)
        .Replace("FastEthernet", "Fa", StringComparison.OrdinalIgnoreCase)
        .Replace("Port-channel", "Po", StringComparison.OrdinalIgnoreCase)
        .Replace("Ethernet", "Eth", StringComparison.OrdinalIgnoreCase)
        .ToLowerInvariant();

    private static string ResolveHostName(string hostName)
    {
        try
        {
            var address = Dns.GetHostAddresses(hostName)
                .FirstOrDefault(x => x.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            return address?.ToString() ?? throw new ArgumentException($"برای نام {hostName} هیچ IPv4 پیدا نشد.");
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

    private static string CommandDiagnostic(string deviceIp, string command, string output, string result, string target)
    {
        var relevantLines = output.Replace("\r", string.Empty).Split('\n')
            .Where(line => line.Contains(target, StringComparison.OrdinalIgnoreCase) || line.Contains('%'))
            .Take(5).Select(line => line.Trim()).Where(line => line.Length > 0);
        return $"COMMAND device={deviceIp}; command='{command}'; result={result}; chars={output.Length}; invalid={IsInvalidCommand(output)}; relevant=[{string.Join(" | ", relevantLines)}]";
    }

    private static bool IsInvalidCommand(string output) =>
        output.Contains("Invalid input", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("Unknown command", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("Incomplete command", StringComparison.OrdinalIgnoreCase);

    private static string ShortCommand(string command) => command.Length <= 42 ? command : command[..39] + "...";

    private static void Report(
        IProgress<ClientLocationProgress>? progress,
        string message,
        int checkedDevices,
        int discoveredDevices,
        string? diagnosticDetail = null) =>
        progress?.Report(new(message, checkedDevices, discoveredDevices, diagnosticDetail));
}
