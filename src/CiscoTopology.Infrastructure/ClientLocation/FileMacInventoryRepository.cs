using System.Text.Json;
using CiscoTopology.Application;
using Microsoft.Extensions.Logging;

namespace CiscoTopology.Infrastructure.ClientLocation;

public sealed class FileMacInventoryRepository : IMacInventoryRepository
{
    private readonly string _filePath;
    private readonly ILogger<FileMacInventoryRepository> _logger;
    private readonly object _sync = new();

    public FileMacInventoryRepository(ILogger<FileMacInventoryRepository> logger)
    {
        _logger = logger;
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CiscoTopology");
        Directory.CreateDirectory(directory);
        _filePath = Path.Combine(directory, "mac-inventory.json");
    }

    public IReadOnlyCollection<MacInventoryEntry> Find(string macAddress)
    {
        lock (_sync)
        {
            var normalized = NormalizeMac(macAddress);
            return Load().Where(x => NormalizeMac(x.MacAddress) == normalized).ToList();
        }
    }

    public IReadOnlyCollection<MacInventoryEntry> GetAll()
    {
        lock (_sync) return Load();
    }

    public void Replace(IReadOnlyCollection<MacInventoryEntry> entries)
    {
        lock (_sync)
        {
            var temporaryPath = _filePath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(entries));
            File.Move(temporaryPath, _filePath, true);
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            if (File.Exists(_filePath)) File.Delete(_filePath);
        }
    }

    private List<MacInventoryEntry> Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return [];
            return JsonSerializer.Deserialize<List<MacInventoryEntry>>(File.ReadAllText(_filePath)) ?? [];
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "MAC inventory could not be read");
            return [];
        }
    }

    private static string NormalizeMac(string value) =>
        new(value.Where(Uri.IsHexDigit).Select(char.ToUpperInvariant).ToArray());
}
