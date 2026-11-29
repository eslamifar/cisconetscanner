using System.Text.Json;
using CiscoTopology.Application;
using Microsoft.Extensions.Logging;

namespace CiscoTopology.Infrastructure.ClientLocation;

public sealed class FileClientLocationCache : IClientLocationCache
{
    private readonly string _filePath;
    private readonly ILogger<FileClientLocationCache> _logger;
    private readonly object _sync = new();

    public FileClientLocationCache(ILogger<FileClientLocationCache> logger)
    {
        _logger = logger;
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CiscoTopology");
        Directory.CreateDirectory(directory);
        _filePath = Path.Combine(directory, "client-location-cache.json");
    }

    public CachedClientLocation? Get(string query)
    {
        lock (_sync)
        {
            var key = NormalizeKey(query);
            return Load().TryGetValue(key, out var value) ? value : null;
        }
    }

    public void Save(CachedClientLocation location)
    {
        lock (_sync)
        {
            var entries = Load();
            entries[NormalizeKey(location.Query)] = location;
            entries[NormalizeKey(location.MacAddress)] = location;
            if (!string.IsNullOrWhiteSpace(location.IpAddress)) entries[NormalizeKey(location.IpAddress)] = location;
            var temporaryPath = _filePath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(entries));
            File.Move(temporaryPath, _filePath, true);
        }
    }

    private Dictionary<string, CachedClientLocation> Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return new(StringComparer.OrdinalIgnoreCase);
            return JsonSerializer.Deserialize<Dictionary<string, CachedClientLocation>>(File.ReadAllText(_filePath))
                   ?? new(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Client location cache could not be read");
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static string NormalizeKey(string value)
    {
        var trimmed = value.Trim().ToUpperInvariant();
        var macCharacters = new string(trimmed.Where(Uri.IsHexDigit).ToArray());
        return macCharacters.Length == 12 ? macCharacters : trimmed;
    }
}
