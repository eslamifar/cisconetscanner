using System.Text.Json;

namespace CiscoTopology.WinForms;

public sealed record LanguageDefinition(string Code, string DisplayName, bool IsRightToLeft,
    IReadOnlyDictionary<string, string> Strings);

public static class LocalizationManager
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CiscoTopology", "language.txt");
    private static IReadOnlyList<LanguageDefinition>? _languages;

    public static event EventHandler? LanguageChanged;
    public static IReadOnlyList<LanguageDefinition> Languages => _languages ??= LoadLanguages();
    public static LanguageDefinition Current { get; private set; } = null!;

    public static void Initialize()
    {
        var saved = File.Exists(SettingsPath) ? File.ReadAllText(SettingsPath).Trim() : "fa";
        Current = Languages.FirstOrDefault(x => x.Code.Equals(saved, StringComparison.OrdinalIgnoreCase))
                  ?? Languages.First();
    }

    public static string T(string source) => Current.Strings.TryGetValue(source, out var translated) ? translated : source;
    public static string B(string persian, string english) => Current.Code.Equals("fa", StringComparison.OrdinalIgnoreCase)
        ? persian
        : Current.Strings.TryGetValue(persian, out var translated) ? translated : english;

    public static void SetLanguage(string code)
    {
        var language = Languages.FirstOrDefault(x => x.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
        if (language is null || language == Current) return;
        Current = language;
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, code);
        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void Apply(Control root)
    {
        ApplyDirection(root);
        TranslateControl(root);
    }

    private static void TranslateControl(Control control)
    {
        control.Text = TranslateVersion(T(control.Text));
        if (control is TextBox textBox && !string.IsNullOrWhiteSpace(textBox.PlaceholderText))
            textBox.PlaceholderText = T(textBox.PlaceholderText);
        if (control is DataGridView grid)
            foreach (DataGridViewColumn column in grid.Columns) column.HeaderText = T(column.HeaderText);
        foreach (Control child in control.Controls) TranslateControl(child);
    }

    private static string TranslateVersion(string value)
    {
        if (Current.Code.Equals("en", StringComparison.OrdinalIgnoreCase) && value.StartsWith("نسخه ", StringComparison.Ordinal))
            return "Version " + value[5..];
        if (Current.Code.Equals("fa", StringComparison.OrdinalIgnoreCase) && value.StartsWith("Version ", StringComparison.OrdinalIgnoreCase))
            return "نسخه " + value[8..];
        return value;
    }

    private static void ApplyDirection(Control root)
    {
        var direction = Current.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No;
        root.RightToLeft = direction;
        if (root is Form form) form.RightToLeftLayout = Current.IsRightToLeft;
        if (root is TabControl tabs) tabs.RightToLeftLayout = Current.IsRightToLeft;
    }

    private static IReadOnlyList<LanguageDefinition> LoadLanguages()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "Languages");
        var result = new List<LanguageDefinition>();
        if (Directory.Exists(directory))
            foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
                try
                {
                    using var document = JsonDocument.Parse(File.ReadAllText(file));
                    var root = document.RootElement;
                    var strings = root.GetProperty("strings").EnumerateObject()
                        .ToDictionary(x => x.Name, x => x.Value.GetString() ?? x.Name);
                    result.Add(new(root.GetProperty("code").GetString()!, root.GetProperty("displayName").GetString()!,
                        root.TryGetProperty("rightToLeft", out var rtl) && rtl.GetBoolean(), strings));
                }
                catch { }
        if (result.Count == 0)
            result.Add(new("fa", "فارسی", true, new Dictionary<string, string>()));
        return result.OrderBy(x => x.DisplayName).ToList();
    }
}
