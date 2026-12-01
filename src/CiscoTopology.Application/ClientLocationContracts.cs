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
    string? TargetInterface = null);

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
    DateTimeOffset CapturedAt);

public sealed record MacInventoryRefreshResult(int DeviceCount, int EntryCount, int FailedDeviceCount);

public interface IMacInventoryRepository
{
    IReadOnlyCollection<MacInventoryEntry> GetAll();
    IReadOnlyCollection<MacInventoryEntry> Find(string macAddress);
    void Replace(IReadOnlyCollection<MacInventoryEntry> entries);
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
    DateTimeOffset ScannedAt);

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
