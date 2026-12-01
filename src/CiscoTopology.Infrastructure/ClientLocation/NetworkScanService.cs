using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using CiscoTopology.Application;
using ClosedXML.Excel;
using Microsoft.Extensions.Logging;

namespace CiscoTopology.Infrastructure.ClientLocation;

public sealed class NetworkScanService(
    ILogger<NetworkScanService> logger,
    IDeviceCredentialStore credentialStore,
    IMacInventoryRepository macInventory) : INetworkScanService
{
    public async Task<NetworkScanResult> ScanAsync(
        NetworkScanCommand command,
        IProgress<ClientLocationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var networks = ParseNetworks(command.Cidr);
        var addresses = networks.SelectMany(x => x.HostAddresses()).Distinct().ToList();
        if (addresses.Count > 65536)
            throw new ArgumentException("برای جلوگیری از اسکن بسیار سنگین، مجموع آدرس‌های شبکه‌ها نباید بیشتر از 65536 باشد.");

        progress?.Report(new("در حال دریافت نگاشت‌های IP/MAC از Ciscoها", 0, command.DeviceIpAddresses.Count));
        var bindings = await Task.Run(() => ReadBindings(command, progress, cancellationToken), cancellationToken);
        var livePorts = await Task.Run(() => ReadLivePortInventory(command, progress, cancellationToken), cancellationToken);
        var storedInventory = macInventory.GetAll();
        var refreshedDevices = livePorts.Entries.Select(x => x.DeviceIpAddress).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var inventory = livePorts.Entries.Concat(storedInventory.Where(x => !refreshedDevices.Contains(x.DeviceIpAddress))).ToList();
        if (livePorts.FailedDeviceCount == 0 && livePorts.Entries.Count > 0) macInventory.Replace(livePorts.Entries);

        var foundAddresses = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        foreach (var binding in bindings.Where(x => networks.Any(network => network.Contains(x.Key))))
            foundAddresses.TryAdd(binding.Key, 0);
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
                if (reply.Status == IPStatus.Success) foundAddresses.TryAdd(ip.ToString(), 0);
            }
            catch (Exception ex) when (ex is PingException or SocketException) { }
            var current = Interlocked.Increment(ref completed);
            if (current % 32 == 0 || current == addresses.Count)
                progress?.Report(new($"اسکن IPها: {current} از {addresses.Count}", current, addresses.Count));
        });

        var activeEndpointMacs = livePorts.Entries
            .Where(x => livePorts.ActivePorts.Contains(PhysicalPortKey(x.DeviceIpAddress, x.InterfaceName)) &&
                        !IsInfrastructure(x, command.Links) &&
                        !x.InterfaceName.StartsWith("Po", StringComparison.OrdinalIgnoreCase))
            .Select(x => MacKey(x.MacAddress)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var binding in bindings.Where(x => activeEndpointMacs.Contains(MacKey(x.Value))))
            foundAddresses.TryAdd(binding.Key, 0);

        var names = await ResolveNames(foundAddresses.Keys, command.DomainName, cancellationToken);
        var scannedAt = DateTimeOffset.Now;
        var entries = new List<NetworkScanEntry>();
        foreach (var ip in foundAddresses.Keys.OrderBy(IpSortKey, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            bindings.TryGetValue(ip, out var mac);
            mac ??= LocalNetworkMacResolver.Resolve(ip);
            var inventoryEntries = mac is null ? [] : inventory.Where(x => MacKey(x.MacAddress) == MacKey(mac)).ToList();
            var best = inventoryEntries.OrderByDescending(x => CandidateScore(x, command.Links)).FirstOrDefault();
            var confidence = best is null ? "نامشخص" : CandidateScore(best, command.Links) >= 70 ? "متوسط" : "پایین";
            var evidence = best is null ? "رکوردی در پایگاه MAC پیدا نشد" :
                IsInfrastructure(best, command.Links) ? "MAC روی مسیر بین تجهیزات دیده شد" : "MAC روی پورت غیرزیرساختی پایگاه دیده شد";
            entries.Add(new(
                names.GetValueOrDefault(ip) ?? ip,
                ip,
                mac is null ? null : CiscoOutputParser.FormatMac(mac),
                best?.Vlan,
                best is null ? null : InterfaceMode(best, command.Links),
                best?.InterfaceName,
                best?.DeviceIpAddress,
                best?.DeviceName,
                confidence,
                evidence,
                "فعال",
                scannedAt));
        }

        var representedMacs = entries.Where(x => !string.IsNullOrWhiteSpace(x.MacAddress))
            .Select(x => MacKey(x.MacAddress!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var group in livePorts.Entries
                     .Where(x => activeEndpointMacs.Contains(MacKey(x.MacAddress)) && !representedMacs.Contains(MacKey(x.MacAddress)))
                     .GroupBy(x => MacKey(x.MacAddress), StringComparer.OrdinalIgnoreCase))
        {
            var best = group.OrderByDescending(x => CandidateScore(x, command.Links)).First();
            entries.Add(new(CiscoOutputParser.FormatMac(group.Key), string.Empty,
                CiscoOutputParser.FormatMac(group.Key), best.Vlan, InterfaceMode(best, command.Links), best.InterfaceName,
                best.DeviceIpAddress, best.DeviceName, "متوسط", "MAC روی پورت متصل دیده شد؛ IP پیدا نشد",
                "فعال روی پورت", scannedAt));
        }

        var workbookPath = SaveWorkbook(entries, networks);
        progress?.Report(new($"اسکن کامل شد؛ {entries.Count} دستگاه در فایل Excel ثبت شد.", entries.Count, addresses.Count));
        return new(entries, addresses.Count, workbookPath);
    }

    private LivePortInventory ReadLivePortInventory(NetworkScanCommand command,
        IProgress<ClientLocationProgress>? progress, CancellationToken cancellationToken)
    {
        var entries = new List<MacInventoryEntry>();
        var activePorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failed = 0;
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
                foreach (var interfaceName in ParseConnectedInterfaces(statusOutput))
                    activePorts.Add(PhysicalPortKey(deviceIp, interfaceName));
                var macOutput = session.Run("show mac address-table", TimeSpan.FromSeconds(45));
                var deviceEntries = CiscoOutputParser.ParseAllMacTable(macOutput);
                if (deviceEntries.Count == 0)
                    deviceEntries = CiscoOutputParser.ParseAllMacTable(session.Run("show mac-address-table", TimeSpan.FromSeconds(45)));
                entries.AddRange(deviceEntries.Select(x => new MacInventoryEntry(hostname, deviceIp, x.InterfaceName,
                    x.Vlan, CiscoOutputParser.FormatMac(x.MacAddress), DateTimeOffset.UtcNow)));
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogWarning(ex, "Could not inspect live ports on {DeviceIp}", deviceIp);
            }
        }
        return new(entries, activePorts, failed);
    }

    private static IReadOnlyCollection<string> ParseConnectedInterfaces(string output)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Replace("\r", string.Empty).Split('\n'))
        {
            var columns = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length < 2 || !columns.Any(x => x.Equals("connected", StringComparison.OrdinalIgnoreCase))) continue;
            if (columns[0].StartsWith("Port", StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(columns[0]);
        }
        return result;
    }

    private Dictionary<string, string> ReadBindings(
        NetworkScanCommand command,
        IProgress<ClientLocationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var deviceIp in command.DeviceIpAddresses.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new($"خواندن IP/MAC از {deviceIp}", ++index, command.DeviceIpAddresses.Count));
            try
            {
                using var session = new CiscoCommandSession(deviceIp, command.SshPort,
                    credentialStore.Get(deviceIp) ?? command.Credential);
                var outputs = new[]
                {
                    session.Run("show ip arp", TimeSpan.FromSeconds(35)),
                    TryRun(session, "show device-tracking database"),
                    TryRun(session, "show ip dhcp snooping binding")
                };
                foreach (var binding in outputs.SelectMany(CiscoOutputParser.ParseIpMacBindings))
                    result[binding.IpAddress] = binding.MacAddress;
            }
            catch (Exception ex)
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
                try
                {
                    var host = await Dns.GetHostEntryAsync(ip, token);
                    var name = host.HostName.TrimEnd('.');
                    if (!string.IsNullOrWhiteSpace(domainName))
                    {
                        var suffix = "." + domainName.Trim().Trim('.');
                        if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) name = name[..^suffix.Length];
                    }
                    if (!string.IsNullOrWhiteSpace(name)) result[ip] = name;
                }
                catch (SocketException) { }
            });
        return new(result, StringComparer.OrdinalIgnoreCase);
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
        var headers = new[] { "نام دستگاه", "آی پی فعلی", "مک", "VLAN", "نوع پورت", "پورت", "IP سیسکو", "سیسکو", "سطح اطمینان", "شواهد", "وضعیت", "آخرین اسکن" };
        for (var column = 1; column <= headers.Length; column++) sheet.Cell(1, column).Value = headers[column - 1];

        // An offline device remains in the workbook. It is removed only when a reliable current
        // observation proves that another MAC now occupies the same physical switch port.
        var currentPortOwners = scannedEntries
            .Where(x => !string.IsNullOrWhiteSpace(x.MacAddress) &&
                        !string.IsNullOrWhiteSpace(x.SwitchIpAddress) &&
                        !string.IsNullOrWhiteSpace(x.InterfaceName) &&
                        x.ConfidenceLevel is not ("پایین" or "نامشخص"))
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
        for (var row = 2; row <= Math.Max(1, sheet.LastRowUsed()?.RowNumber() ?? 1); row++)
        {
            var ip = sheet.Cell(row, 2).GetString().Trim();
            var mac = MacKey(sheet.Cell(row, 3).GetString());
            if (!string.IsNullOrWhiteSpace(ip)) existingByIp[ip] = row;
            if (mac.Length == 12) existingByMac[mac] = row;
        }
        var seenRows = new HashSet<int>();
        foreach (var entry in scannedEntries)
        {
            var macKey = MacKey(entry.MacAddress ?? string.Empty);
            var row = existingByIp.TryGetValue(entry.IpAddress, out var ipRow)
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
                entry.Evidence, entry.Status);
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
            existingByIp[entry.IpAddress] = row;
            if (macKey.Length == 12) existingByMac[macKey] = row;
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
        }
        FormatHistorySheet(history);
        var temporaryPath = path + ".tmp.xlsx";
        workbook.SaveAs(temporaryPath);
        File.Move(temporaryPath, path, true);
        return path;
    }

    private static string InterfaceMode(MacInventoryEntry entry, IReadOnlyCollection<DiscoveredCiscoLink> links) =>
        IsInfrastructure(entry, links) ? "Trunk/مسیر" : entry.InterfaceName.StartsWith("Po", StringComparison.OrdinalIgnoreCase) ? "Port-channel" : "Access/Endpoint";

    private static int CandidateScore(MacInventoryEntry entry, IReadOnlyCollection<DiscoveredCiscoLink> links) =>
        (IsInfrastructure(entry, links) ? -100 : 80) + (entry.InterfaceName.StartsWith("Po", StringComparison.OrdinalIgnoreCase) ? -60 : 20);

    private static bool IsInfrastructure(MacInventoryEntry entry, IReadOnlyCollection<DiscoveredCiscoLink> links) =>
        links.Any(link => link.SourceIpAddress.Equals(entry.DeviceIpAddress, StringComparison.OrdinalIgnoreCase) &&
                          InterfaceKey(link.SourceInterface) == InterfaceKey(entry.InterfaceName));

    private static string InterfaceKey(string value) => value.Trim()
        .Replace("TenGigabitEthernet", "Te", StringComparison.OrdinalIgnoreCase)
        .Replace("GigabitEthernet", "Gi", StringComparison.OrdinalIgnoreCase)
        .Replace("FastEthernet", "Fa", StringComparison.OrdinalIgnoreCase)
        .Replace("Port-channel", "Po", StringComparison.OrdinalIgnoreCase)
        .ToLowerInvariant();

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
            "Port type", "Port", "Cisco IP", "Cisco", "Confidence", "Evidence", "Status"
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
        sheet.Cell(row, 11).GetString().Trim());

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
    }

    private static string PreviousValues(DeviceSnapshot value, string changedFields)
    {
        if (value.IsEmpty) return string.Empty;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Device name"] = value.DeviceName, ["IP"] = value.IpAddress, ["MAC"] = value.MacAddress,
            ["VLAN"] = value.Vlan, ["Port type"] = value.PortType, ["Port"] = value.Port,
            ["Cisco IP"] = value.CiscoIp, ["Cisco"] = value.CiscoName, ["Confidence"] = value.Confidence,
            ["Evidence"] = value.Evidence, ["Status"] = value.Status
        };
        var selected = fields.Where(x => changedFields.Contains(x.Key, StringComparison.OrdinalIgnoreCase))
            .Select(x => $"{x.Key}={x.Value}").ToList();
        return selected.Count == 0 ? $"IP={value.IpAddress}; MAC={value.MacAddress}; Port={value.CiscoIp}/{value.Port}" :
            string.Join("; ", selected);
    }

    private static void FormatHistorySheet(IXLWorksheet history)
    {
        var lastRow = Math.Max(1, history.LastRowUsed()?.RowNumber() ?? 1);
        var range = history.Range(1, 1, lastRow, 15);
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        range.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        range.Style.Border.BottomBorderColor = XLColor.LightGray;
        var header = history.Range(1, 1, 1, 15);
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E78");
        header.Style.Font.FontColor = XLColor.White;
        header.Style.Font.Bold = true;
        header.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        history.SheetView.FreezeRows(1);
        range.SetAutoFilter();
        history.Columns(1, 15).AdjustToContents(1, Math.Min(500, lastRow));
        history.Column(5).Width = Math.Min(55, Math.Max(20, history.Column(5).Width));
        history.Column(14).Width = Math.Min(55, Math.Max(20, history.Column(14).Width));
    }

    private sealed record DeviceSnapshot(string DeviceName, string IpAddress, string MacAddress, string Vlan,
        string PortType, string Port, string CiscoIp, string CiscoName, string Confidence, string Evidence, string Status)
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
        IReadOnlySet<string> ActivePorts, int FailedDeviceCount);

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
