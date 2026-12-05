using System.Text.Json;
using System.Text.RegularExpressions;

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
        var saved = File.Exists(SettingsPath) ? File.ReadAllText(SettingsPath).Trim() : "en";
        Current = Languages.FirstOrDefault(x => x.Code.Equals(saved, StringComparison.OrdinalIgnoreCase))
                  ?? Languages.First();
    }

    public static string T(string source)
    {
        if (Current.Strings.TryGetValue(source, out var translated)) return translated;
        return Current.Code.Equals("en", StringComparison.OrdinalIgnoreCase) ? TranslateRuntimeMessage(source) : source;
    }
    public static string B(string persian, string english) => Current.Code.Equals("fa", StringComparison.OrdinalIgnoreCase)
        ? persian
        : Current.Strings.TryGetValue(persian, out var translated) ? translated : english;

    public static void SetLanguage(string code)
    {
        var language = Languages.FirstOrDefault(x => x.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
        if (language is null || language == Current) return;
        var previousCode = Current.Code;
        ApplicationLog.Write("INFO", "Localization", $"Changing language from {previousCode} to {language.Code}.");
        Current = language;
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, code);
        try
        {
            LanguageChanged?.Invoke(null, EventArgs.Empty);
            ApplicationLog.Write("INFO", "Localization", $"Language changed successfully to {language.Code}.");
        }
        catch (Exception ex)
        {
            ApplicationLog.Write("ERROR", "Localization", $"Language change from {previousCode} to {language.Code} failed.", ex);
            throw;
        }
    }

    public static void Apply(Control root)
    {
        ApplyDirectionRecursive(root);
        TranslateControl(root);
    }

    private static void TranslateControl(Control control)
    {
        control.Text = TranslateVersion(T(control.Text));
        if (control is TextBox textBox && !string.IsNullOrWhiteSpace(textBox.PlaceholderText))
            textBox.PlaceholderText = T(textBox.PlaceholderText);
        if (control is DataGridView grid)
        {
            foreach (DataGridViewColumn column in grid.Columns) column.HeaderText = T(column.HeaderText);
            foreach (DataGridViewRow row in grid.Rows)
                foreach (DataGridViewCell cell in row.Cells)
                    if (cell.Value is string value) cell.Value = T(value);
        }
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

    private static void ApplyDirectionRecursive(Control root)
    {
        var direction = Current.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No;
        root.RightToLeft = direction;
        if (root is Form form) form.RightToLeftLayout = Current.IsRightToLeft;
        if (root is TabControl tabs) tabs.RightToLeftLayout = Current.IsRightToLeft;
        if (root is FlowLayoutPanel flow)
        {
            flow.RightToLeft = RightToLeft.No;
            flow.FlowDirection = Current.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        }
        if (root is DataGridView grid)
        {
            grid.RightToLeft = direction;
            grid.DefaultCellStyle.Alignment = Current.IsRightToLeft
                ? DataGridViewContentAlignment.MiddleRight
                : DataGridViewContentAlignment.MiddleLeft;
            grid.ColumnHeadersDefaultCellStyle.Alignment = Current.IsRightToLeft
                ? DataGridViewContentAlignment.MiddleRight
                : DataGridViewContentAlignment.MiddleLeft;
        }
        if (root is Label label)
            label.TextAlign = Current.IsRightToLeft ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft;
        foreach (Control child in root.Controls) ApplyDirectionRecursive(child);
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
                    var properties = root.GetProperty("strings").EnumerateObject().ToList();
                    var duplicate = properties.GroupBy(x => x.Name, StringComparer.Ordinal)
                        .FirstOrDefault(x => x.Count() > 1);
                    if (duplicate is not null)
                        throw new InvalidDataException($"Language file '{Path.GetFileName(file)}' contains duplicate key '{duplicate.Key}'.");
                    var strings = properties
                        .ToDictionary(x => x.Name, x => x.Value.GetString() ?? x.Name);
                    result.Add(new(root.GetProperty("code").GetString()!, root.GetProperty("displayName").GetString()!,
                        root.TryGetProperty("rightToLeft", out var rtl) && rtl.GetBoolean(), strings));
                }
                catch (Exception ex)
                {
                    ApplicationLog.Write("ERROR", "Localization", $"Failed to load language file '{file}'.", ex);
                }
        if (result.Count == 0)
            result.Add(new("en", "English", false, new Dictionary<string, string>()));
        return result.OrderBy(x => x.DisplayName).ToList();
    }

    private static string TranslateRuntimeMessage(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        var exact = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["شروع تحلیل ورودی"] = "Starting input analysis",
            ["Resolver محلی نتیجه‌ای نداشت؛ شروع بررسی Cisco"] = "The local resolver returned no result; checking Cisco devices",
            ["نتیجه‌ی پایگاه MAC روی Cisco تأیید شد."] = "The MAC inventory result was verified on Cisco.",
            ["رکورد پایگاه MAC معتبر نبود؛ جست‌وجوی کامل آغاز می‌شود."] = "The MAC inventory record was not valid; starting a full search.",
            ["نگاشت قبلی نام/IP به MAC تأیید نشد؛ MAC دوباره محاسبه می‌شود."] = "The cached name/IP-to-MAC mapping was not verified; resolving the MAC again.",
            ["نتیجه‌ی جدید در cache ذخیره شد."] = "The new result was saved in the cache.",
            ["به‌روزرسانی پایگاه MAC ناقص بود و snapshot قبلی حفظ شد."] = "The MAC inventory update was incomplete; the previous snapshot was preserved.",
            ["در حال دریافت نگاشت‌های IP/MAC از Ciscoها"] = "Retrieving IP/MAC mappings from Cisco devices",
            ["حداقل یک CIDR معتبر وارد کنید؛ نمونه: 192.168.0.0/22, 192.168.100.0/24"] = "Enter at least one valid CIDR; example: 192.168.0.0/22, 192.168.100.0/24",
            ["هر شبکه نباید بزرگ‌تر از /16 باشد."] = "Each network must not be larger than /16.",
            ["برای جلوگیری از اسکن بسیار سنگین، مجموع آدرس‌های شبکه‌ها نباید بیشتر از 65536 باشد."] = "To prevent an excessively large scan, the networks must contain no more than 65,536 addresses in total.",
            ["CIDR معتبر نیست؛ نمونه صحیح: 192.168.0.0/22"] = "The CIDR is invalid; valid example: 192.168.0.0/22",
            ["نام کاربری یا رمز عبور SSH صحیح نیست."] = "The SSH username or password is incorrect.",
            ["خطا در مذاکره یا اجرای دستورات SSH."] = "SSH negotiation or command execution failed."
        };
        if (exact.TryGetValue(value, out var translated)) return translated;

        var result = value
            .Replace("قابل دسترسی", "Accessible", StringComparison.Ordinal)
            .Replace("خطای اتصال", "Connection error", StringComparison.Ordinal)
            .Replace("نام کاربری یا رمز عبور SSH صحیح نیست", "The SSH username or password is incorrect", StringComparison.Ordinal)
            .Replace("خطا در مذاکره یا اجرای دستورات SSH", "SSH negotiation or command execution failed", StringComparison.Ordinal);
        if (!ReferenceEquals(result, value) && result != value) return result;

        foreach (var (pattern, replacement) in RuntimePatterns)
        {
            var match = Regex.Match(value, pattern, RegexOptions.CultureInvariant);
            if (match.Success) return Regex.Replace(value, pattern, replacement, RegexOptions.CultureInvariant);
        }
        return value;
    }

    private static readonly (string Pattern, string Replacement)[] RuntimePatterns =
    [
        (@"^اسکن IPها: (.+) از (.+)$", "Scanning IP addresses: $1 of $2"),
        (@"^اسکن کامل شد؛ (.+) دستگاه در فایل Excel ثبت شد\.$", "Scan completed; $1 devices were saved to Excel."),
        (@"^خواندن IP/MAC از (.+)$", "Reading IP/MAC data from $1"),
        (@"^بررسی پورت‌های فعال و جدول MAC روی (.+)$", "Checking active ports and the MAC table on $1"),
        (@"^نگاشت قبلی ورودی به MAC از cache خوانده شد: (.+)$", "Loaded the cached input-to-MAC mapping: $1"),
        (@"^نام (.+) به IP (.+) تبدیل شد\.$", "Resolved name $1 to IP $2."),
        (@"^IP (.+) بدون نیاز به Cisco به MAC (.+) تبدیل شد\.$", "Resolved IP $1 to MAC $2 without Cisco."),
        (@"^برای IP (.+) هیچ MAC در جدول‌های ARP پیدا نشد\.$", "No MAC was found in ARP tables for IP $1."),
        (@"^MAC مبنا: (.+)؛ شروع جست‌وجو در جدول‌های MAC$", "Reference MAC: $1; searching MAC tables"),
        (@"^پایگاه MAC بررسی شد؛ (.+) رکورد پیدا شد\.$", "MAC inventory checked; $1 records found."),
        (@"^MAC جدید پس از fallback: (.+)$", "New MAC after fallback: $1"),
        (@"^در حال ذخیره جدول کامل MAC از (.+)$", "Saving the complete MAC table from $1"),
        (@"^از (.+) تعداد (.+) رکورد MAC ذخیره شد\.$", "Saved $2 MAC records from $1."),
        (@"^دریافت جدول MAC از (.+) ناموفق بود\.$", "Failed to retrieve the MAC table from $1."),
        (@"^پایگاه MAC به‌روزرسانی شد؛ (.+) رکورد از (.+) دستگاه\.$", "MAC inventory updated; $1 records from $2 devices."),
        (@"^ارزیابی (.+) / (.+)$", "Evaluating $1 / $2"),
        (@"^در حال بررسی ورود و کشف همسایه‌های (.+)$", "Verifying login and discovering neighbors of $1"),
        (@"^کشف شبکه تمام شد؛ (.+) دستگاه بررسی شد\.$", "Network discovery completed; $1 devices checked."),
        (@"^در حال کشف تجهیزات از (.+)$", "Discovering devices from $1"),
        (@"^دسترسی به (.+) برای کشف همسایه‌ها ناموفق بود$", "Could not access $1 to discover neighbors"),
        (@"^مرحله Force ARP، دور (.+) از (.+)$", "Force ARP stage, pass $1 of $2"),
        (@"^در حال یافتن MAC مربوط به (.+) روی (.+) — دور (.+)$", "Finding the MAC for $1 on $2 — pass $3"),
        (@"^بررسی (.+) روی (.+)$", "Checking $1 on $2"),
        (@"^روی (.+) رکورد ARP/Tracking برای (.+) وجود ندارد — دور (.+)\.$", "No ARP/tracking record for $2 on $1 — pass $3."),
        (@"^خواندن ARP از (.+) ناموفق بود: (.+)$", "Failed to read ARP from $1: $2"),
        (@"^IP (.+) روی (.+) به MAC (.+) تبدیل شد\.$", "Resolved IP $1 on $2 to MAC $3."),
        (@"^تأیید سریع رکورد پایگاه روی (.+)$", "Quickly verifying the inventory record on $1"),
        (@"^تأیید سریع روی (.+) ناموفق بود\.$", "Quick verification failed on $1."),
        (@"^مرحله Force MAC، دور (.+) از (.+)$", "Force MAC stage, pass $1 of $2"),
        (@"^در حال جست‌وجوی MAC روی (.+) — دور (.+)$", "Searching for the MAC on $1 — pass $2"),
        (@"^(.+) رکورد MAC روی (.+)$", "$1 MAC records on $2"),
        (@"^جمع‌آوری شواهد (.+) / (.+)$", "Collecting evidence for $1 / $2")
    ];
}
