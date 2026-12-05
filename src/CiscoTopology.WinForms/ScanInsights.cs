using System.Text.Json;
using System.Text.RegularExpressions;
using CiscoTopology.Application;

namespace CiscoTopology.WinForms;

public sealed record AuditRule(string Name, string PortType, bool MissingPortFast,
    bool MissingErrDisableRecovery, bool MissingDescription, bool UseAnd);

public static class AuditRuleEngine
{
    public static bool Matches(NetworkScanEntry entry, AuditRule rule)
    {
        var mode = entry.InterfaceMode ?? string.Empty;
        if (rule.PortType != "Any" && !mode.Contains(rule.PortType, StringComparison.OrdinalIgnoreCase)) return false;
        var details = entry.PortDetails ?? string.Empty;
        var checks = new List<bool>();
        if (rule.MissingPortFast) checks.Add(!HasMarker(details, "PortFast"));
        if (rule.MissingErrDisableRecovery) checks.Add(!HasMarker(details, "ErrDisableRecovery"));
        if (rule.MissingDescription) checks.Add(string.IsNullOrWhiteSpace(entry.Description));
        return checks.Count == 0 ? rule.PortType != "Any" : rule.UseAnd ? checks.All(x => x) : checks.Any(x => x);
    }

    private static bool HasMarker(string value, string name) => Regex.IsMatch(value,
        $@"(?:^|;\s*){Regex.Escape(name)}=Enabled(?:;|$)", RegexOptions.IgnoreCase);
}

internal sealed record ScanChange(DateTimeOffset At, string Kind, string Identity, string Details);

internal sealed class ScanSnapshotStore
{
    private readonly string _path;

    public ScanSnapshotStore(string? path = null) => _path = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CiscoTopology", "scan-snapshot.json");

    public IReadOnlyList<ScanChange> CompareAndSave(IReadOnlyCollection<NetworkScanEntry> current)
    {
        List<NetworkScanEntry> previous = [];
        try { if (File.Exists(_path)) previous = JsonSerializer.Deserialize<List<NetworkScanEntry>>(File.ReadAllText(_path)) ?? []; }
        catch { }
        var oldMap = previous.Where(Usable).GroupBy(Key).ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
        var newMap = current.Where(Usable).GroupBy(Key).ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
        var changes = new List<ScanChange>();
        foreach (var (key, value) in newMap)
        {
            if (!oldMap.TryGetValue(key, out var old)) changes.Add(new(DateTimeOffset.Now, "Added", key, value.DeviceName));
            else
            {
                var fields = new List<string>();
                Add("IP", old.IpAddress, value.IpAddress); Add("VLAN", old.Vlan, value.Vlan);
                Add("Port", old.InterfaceName, value.InterfaceName); Add("Status", old.Status, value.Status);
                Add("Description", old.Description, value.Description);
                if (fields.Count > 0) changes.Add(new(DateTimeOffset.Now, "Updated", key, string.Join("; ", fields)));
                void Add(string name, string? before, string? after)
                { if (!string.Equals(before, after, StringComparison.OrdinalIgnoreCase)) fields.Add($"{name}: {before} → {after}"); }
            }
        }
        foreach (var key in oldMap.Keys.Except(newMap.Keys, StringComparer.OrdinalIgnoreCase))
            changes.Add(new(DateTimeOffset.Now, "Removed", key, oldMap[key].DeviceName));
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(current));
        return changes;
    }

    public void Clear() { if (File.Exists(_path)) File.Delete(_path); }
    private static bool Usable(NetworkScanEntry x) => !string.IsNullOrWhiteSpace(x.MacAddress) ||
        !string.IsNullOrWhiteSpace(x.IpAddress);
    private static string Key(NetworkScanEntry x) => !string.IsNullOrWhiteSpace(x.MacAddress)
        ? x.MacAddress! : x.IpAddress;
}

internal sealed record BulkRemediationOptions(bool EnablePortFast, bool EnableBpduGuard,
    bool EnableErrDisableRecovery, bool SaveConfiguration, bool RollbackOnFailure);

internal sealed record PortRemediationPlan(IReadOnlyList<string> Commands, IReadOnlyList<string> RollbackCommands);

internal static class PortRemediationPlanner
{
    public static PortRemediationPlan Create(PortSnapshot snapshot, BulkRemediationOptions options)
    {
        var commands = new List<string>();
        var rollback = new List<string>();
        var hasPortFast = HasCommand(snapshot.RunningConfig, "spanning-tree portfast");
        var hasBpduGuard = HasCommand(snapshot.RunningConfig, "spanning-tree bpduguard enable");
        if (options.EnablePortFast && !hasPortFast)
        { commands.Add("spanning-tree portfast"); rollback.Insert(0, "no spanning-tree portfast"); }
        if (options.EnableBpduGuard && !hasBpduGuard)
        { commands.Add("spanning-tree bpduguard enable"); rollback.Insert(0, "no spanning-tree bpduguard enable"); }
        return new(commands, rollback);
    }

    private static bool HasCommand(string config, string command) => Regex.IsMatch(config,
        $@"(?mi)^\s*{Regex.Escape(command)}\s*$") && !Regex.IsMatch(config,
        $@"(?mi)^\s*no\s+{Regex.Escape(command)}\s*$");
}

internal static class PortRiskAssessment
{
    public static (string Level, IReadOnlyList<string> Reasons, bool Blocked) Evaluate(
        PortSnapshot snapshot, bool knownUplink)
    {
        var reasons = new List<string>();
        if (snapshot.IsManagementSensitive) reasons.Add(LocalizationManager.B("پورت حساس مدیریتی", "Management-sensitive port"));
        if (knownUplink) reasons.Add(LocalizationManager.B("Uplink شناخته‌شده", "Known uplink"));
        if (snapshot.IsTrunk) reasons.Add(LocalizationManager.B("پورت Trunk", "Trunk port"));
        if (snapshot.IsEtherChannelMember) reasons.Add(LocalizationManager.B("عضو EtherChannel", "EtherChannel member"));
        if (snapshot.ConnectedMacCount > 1) reasons.Add(string.Format(LocalizationManager.B(
            "دارای {0} آدرس MAC", "Contains {0} MAC addresses"), snapshot.ConnectedMacCount));
        if (!string.IsNullOrWhiteSpace(snapshot.Cdp) || !string.IsNullOrWhiteSpace(snapshot.Lldp))
            reasons.Add(LocalizationManager.B("همسایه CDP/LLDP دارد", "Has a CDP/LLDP neighbor"));
        var blocked = snapshot.IsManagementSensitive || knownUplink || snapshot.IsTrunk || snapshot.IsEtherChannelMember;
        return (blocked ? LocalizationManager.B("زیاد", "High") : reasons.Count > 0
            ? LocalizationManager.B("متوسط", "Medium") : LocalizationManager.B("کم", "Low"), reasons, blocked);
    }
}
