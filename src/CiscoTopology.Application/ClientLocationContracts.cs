namespace CiscoTopology.Application;

public sealed record SshCredential(string Username, string Password, string? EnablePassword = null);

public sealed record DiscoverNetworkCommand(
    string SeedIpAddress,
    int SshPort,
    SshCredential Credential,
    int MaxDevices = 64);

public sealed record DiscoveredCiscoDevice(
    string Name,
    string IpAddress,
    bool IsAccessible,
    string Status,
    string? ErrorMessage,
    string? DeviceDetails = null);

public sealed record DiscoveredCiscoLink(
    string SourceIpAddress,
    string SourceInterface,
    string TargetIpAddress,
    string? TargetInterface = null,
    string? SourceAggregateInterface = null,
    string? TargetAggregateInterface = null);

public sealed record NetworkDiscoveryResult(
    IReadOnlyCollection<DiscoveredCiscoDevice> Devices,
    IReadOnlyCollection<DiscoveredCiscoLink> Links)
{
    public IReadOnlyCollection<string> AccessibleIpAddresses =>
        Devices.Where(x => x.IsAccessible).Select(x => x.IpAddress).ToList();
}

public interface IDeviceCredentialStore
{
    SshCredential? Get(string ipAddress);
    void Save(string ipAddress, SshCredential credential);
    void Remove(string ipAddress);
}

public sealed record SavedConnectionProfile(string SeedIpAddress, int SshPort, SshCredential Credential);

public interface IConnectionProfileStore
{
    SavedConnectionProfile? GetLast();
    void SaveLast(SavedConnectionProfile profile);
}

public sealed record CachedClientLocation(
    string Query,
    string? IpAddress,
    string MacAddress,
    IReadOnlyCollection<ClientLocationResult> Locations,
    DateTimeOffset VerifiedAt);

public interface IClientLocationCache
{
    CachedClientLocation? Get(string query);
    void Save(CachedClientLocation location);
}

public sealed record RefreshMacInventoryCommand(
    int SshPort,
    SshCredential Credential,
    IReadOnlyCollection<string> DeviceIpAddresses);

public sealed record MacInventoryEntry(
    string DeviceName,
    string DeviceIpAddress,
    string InterfaceName,
    string Vlan,
    string MacAddress,
    DateTimeOffset CapturedAt,
    string? Description = null,
    string? PortDetails = null);

public sealed record MacInventoryRefreshResult(int DeviceCount, int EntryCount, int FailedDeviceCount);

public interface IMacInventoryRepository
{
    IReadOnlyCollection<MacInventoryEntry> GetAll();
    IReadOnlyCollection<MacInventoryEntry> Find(string macAddress);
    void Replace(IReadOnlyCollection<MacInventoryEntry> entries);
    void Clear();
}

public sealed record NetworkScanCommand(
    string Cidr,
    string? DomainName,
    int SshPort,
    SshCredential Credential,
    IReadOnlyCollection<string> DeviceIpAddresses,
    IReadOnlyCollection<DiscoveredCiscoLink> Links);

public sealed record NetworkScanEntry(
    string DeviceName,
    string IpAddress,
    string? MacAddress,
    string? Vlan,
    string? InterfaceMode,
    string? InterfaceName,
    string? SwitchIpAddress,
    string? SwitchName,
    string ConfidenceLevel,
    string Evidence,
    string Status,
    DateTimeOffset ScannedAt,
    string? Description = null,
    string? PortDetails = null,
    bool IsPortSummary = false);

public sealed record NetworkScanResult(
    IReadOnlyCollection<NetworkScanEntry> Entries,
    int AddressCount,
    string WorkbookPath);

public interface INetworkScanService
{
    Task<NetworkScanResult> ScanAsync(
        NetworkScanCommand command,
        IProgress<ClientLocationProgress>? progress = null,
        CancellationToken cancellationToken = default);
    void ClearStoredData();
}

public sealed record PortManagementRequest(string SwitchIpAddress, string SwitchName, string InterfaceName,
    int SshPort, SshCredential Credential, bool IsKnownUplink = false,
    string? ClientIpAddress = null, string? ClientMacAddress = null);

public sealed record PortSnapshot(string SwitchIpAddress, string SwitchName, string InterfaceName,
    string Hostname, string ModelAndIos, string Manufacturer, string InterfaceStatus, string RunningConfig,
    string Switchport, string MacTable, string Cdp, string Lldp, string PowerInline, string CounterErrors,
    string SpanningTree, string PortSecurity, string Logs, string EtherChannel, int ConnectedMacCount,
    bool SupportsSwitchport, bool SupportsPoe, bool SupportsCableDiagnostics, bool IsTrunk,
    bool IsEtherChannelMember, bool IsManagementSensitive, IReadOnlyCollection<int>? DefinedVlans = null);

public sealed record PortApplyRequest(PortManagementRequest Port, IReadOnlyCollection<string> Commands,
    bool SaveConfiguration = false);

public sealed record PortApplyResult(bool Succeeded, IReadOnlyCollection<string> ExecutedCommands,
    string Output, PortSnapshot VerifiedSnapshot);

public sealed record ErrdisableRecoverySnapshot(bool Enabled, string Output, int MinimumIntervalSeconds,
    int ConfiguredIntervalSeconds);

public interface IPortManagementService
{
    Task<PortSnapshot> LoadAsync(PortManagementRequest request, CancellationToken cancellationToken = default);
    Task<PortApplyResult> ApplyAsync(PortApplyRequest request, CancellationToken cancellationToken = default);
    Task<string> RunDiagnosticAsync(PortManagementRequest request, string diagnostic,
        CancellationToken cancellationToken = default);
    Task SaveConfigurationAsync(PortManagementRequest request, CancellationToken cancellationToken = default);
    Task<ErrdisableRecoverySnapshot> LoadErrdisableRecoveryAsync(PortManagementRequest request,
        CancellationToken cancellationToken = default);
    Task<ErrdisableRecoverySnapshot> ConfigureErrdisableRecoveryAsync(PortManagementRequest request, bool enabled,
        CancellationToken cancellationToken = default);
    Task<string> ExecuteCliAsync(PortManagementRequest request, IReadOnlyCollection<string> commands,
        CancellationToken cancellationToken = default);
}

public sealed record LocateClientCommand(
    string SeedIpAddress,
    int SshPort,
    SshCredential Credential,
    string Target,
    bool DiscoverNeighbors,
    int MaxDevices = 64,
    IReadOnlyCollection<string>? KnownDeviceIpAddresses = null,
    IReadOnlyCollection<DiscoveredCiscoLink>? KnownLinks = null);

public sealed record ClientLocationResult(
    string DeviceName,
    string DeviceIpAddress,
    string InterfaceName,
    string Vlan,
    string MacAddress,
    string? IpAddress,
    string InterfaceMode,
    bool IsLikelyAttachment,
    int AttachmentConfidence,
    string ConfidenceLevel,
    string Evidence);

public sealed record ClientLocationProgress(
    string Message,
    int CheckedDevices,
    int DiscoveredDevices,
    string? DiagnosticDetail = null);

public interface IClientLocator
{
    Task<MacInventoryRefreshResult> RefreshMacInventoryAsync(
        RefreshMacInventoryCommand command,
        IProgress<ClientLocationProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<NetworkDiscoveryResult> DiscoverAsync(
        DiscoverNetworkCommand command,
        IProgress<ClientLocationProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<ClientLocationResult>> LocateAsync(
        LocateClientCommand command,
        IProgress<ClientLocationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
