using System.Text.Json;
using Xunit;

namespace CiscoTopology.WinForms.Tests;

public sealed class LocalizationValidationTests
{
    [Fact]
    public void LocalizationManager_LoadsEnglishAndPersian()
    {
        Assert.Contains(LocalizationManager.Languages, x => x.Code == "en" && !x.IsRightToLeft);
        Assert.Contains(LocalizationManager.Languages, x => x.Code == "fa" && x.IsRightToLeft);
    }

    [Fact]
    public void LanguageFiles_AreValidUniqueAndContainEnglishAndPersian()
    {
        var root = FindRepositoryRoot();
        var directory = Path.Combine(root, "src", "CiscoTopology.WinForms", "Languages");
        var languages = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var language = document.RootElement;
            var code = language.GetProperty("code").GetString();
            var displayName = language.GetProperty("displayName").GetString();
            var rightToLeft = language.GetProperty("rightToLeft").GetBoolean();
            var keys = language.GetProperty("strings").EnumerateObject().Select(x => x.Name).ToList();

            Assert.False(string.IsNullOrWhiteSpace(code), $"{file} has no language code.");
            Assert.False(string.IsNullOrWhiteSpace(displayName), $"{file} has no display name.");
            Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
            Assert.True(languages.TryAdd(code!, rightToLeft), $"Duplicate language code '{code}'.");
        }

        Assert.True(languages.TryGetValue("en", out var englishRtl));
        Assert.False(englishRtl);
        Assert.True(languages.TryGetValue("fa", out var persianRtl));
        Assert.True(persianRtl);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
