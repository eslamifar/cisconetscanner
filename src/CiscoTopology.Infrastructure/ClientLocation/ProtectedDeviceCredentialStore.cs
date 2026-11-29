using System.Text.Json;
using CiscoTopology.Application;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;

namespace CiscoTopology.Infrastructure.ClientLocation;

public sealed class ProtectedDeviceCredentialStore : IDeviceCredentialStore, IConnectionProfileStore
{
    private readonly IDataProtector _protector;
    private readonly ILogger<ProtectedDeviceCredentialStore> _logger;
    private readonly string _filePath;
    private readonly string _lastConnectionFilePath;
    private readonly object _sync = new();

    public ProtectedDeviceCredentialStore(ILogger<ProtectedDeviceCredentialStore> logger)
    {
        _logger = logger;
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CiscoTopology");
        Directory.CreateDirectory(directory);
        var keysDirectory = Path.Combine(directory, "keys");
        Directory.CreateDirectory(keysDirectory);
        var provider = DataProtectionProvider.Create(new DirectoryInfo(keysDirectory), builder =>
        {
            builder.SetApplicationName("CiscoTopology.WinForms");
            if (OperatingSystem.IsWindows()) builder.ProtectKeysWithDpapi();
        });
        _protector = provider.CreateProtector("CiscoTopology.DeviceCredentials.v1");
        _filePath = Path.Combine(directory, "device-credentials.json");
        _lastConnectionFilePath = Path.Combine(directory, "last-connection.dat");
    }

    public SshCredential? Get(string ipAddress)
    {
        lock (_sync)
        {
            try
            {
                var entries = Load();
                if (!entries.TryGetValue(ipAddress, out var protectedValue)) return null;
                return JsonSerializer.Deserialize<SshCredential>(_protector.Unprotect(protectedValue));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Stored credentials for {IpAddress} could not be read", ipAddress);
                return null;
            }
        }
    }

    public void Save(string ipAddress, SshCredential credential)
    {
        lock (_sync)
        {
            var entries = Load();
            entries[ipAddress] = _protector.Protect(JsonSerializer.Serialize(credential));
            Save(entries);
        }
    }

    public void Remove(string ipAddress)
    {
        lock (_sync)
        {
            var entries = Load();
            if (entries.Remove(ipAddress)) Save(entries);
        }
    }

    public SavedConnectionProfile? GetLast()
    {
        lock (_sync)
        {
            try
            {
                if (!File.Exists(_lastConnectionFilePath)) return null;
                var json = _protector.Unprotect(File.ReadAllText(_lastConnectionFilePath));
                return JsonSerializer.Deserialize<SavedConnectionProfile>(json);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "The last connection profile could not be read");
                return null;
            }
        }
    }

    public void SaveLast(SavedConnectionProfile profile)
    {
        lock (_sync)
        {
            var protectedValue = _protector.Protect(JsonSerializer.Serialize(profile));
            var temporaryPath = _lastConnectionFilePath + ".tmp";
            File.WriteAllText(temporaryPath, protectedValue);
            File.Move(temporaryPath, _lastConnectionFilePath, true);
        }
    }

    private Dictionary<string, string> Load()
    {
        if (!File.Exists(_filePath)) return new(StringComparer.OrdinalIgnoreCase);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_filePath))
               ?? new(StringComparer.OrdinalIgnoreCase);
    }

    private void Save(Dictionary<string, string> entries)
    {
        var temporaryPath = _filePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(entries));
        File.Move(temporaryPath, _filePath, true);
    }
}
