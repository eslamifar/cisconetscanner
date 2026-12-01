using System.Diagnostics;
using System.Text.Json;
using CiscoTopology.Application;

namespace CiscoTopology.WinForms;

public sealed class NetworkScanControl : UserControl
{
    private readonly INetworkScanService _scanService;
    private readonly ConnectionOptions _connection;
    private readonly TextBox _cidrTextBox = new() { Text = "192.168.1.0/24", PlaceholderText = "برای مثال 192.168.0.0/22, 192.168.100.0/24", RightToLeft = RightToLeft.No, Dock = DockStyle.Fill };
    private readonly TextBox _domainTextBox = new() { Text = "domain.local", PlaceholderText = "domain.local (اختیاری)", RightToLeft = RightToLeft.No, Width = 150 };
    private readonly Button _scanButton = new() { Text = "اسکن و به‌روزرسانی Excel", AutoSize = true, Height = 32 };
    private readonly Button _cancelButton = new() { Text = "لغو", AutoSize = true, Height = 32, Enabled = false };
    private readonly Button _openButton = new() { Text = "باز کردن فایل", AutoSize = true, Height = 32, Enabled = false };
    private readonly Button _saveButton = new() { Text = "ذخیره نسخه", AutoSize = true, Height = 32, Enabled = false };
    private readonly Label _statusLabel = new() { Text = "CIDR شبکه را وارد کنید.", AutoSize = true, ForeColor = Color.DimGray };
    private readonly TextBox _filterTextBox = new()
    {
        PlaceholderText = "جست‌وجو در جدول فعلی...", Width = 320, Margin = new Padding(5)
    };
    private readonly Button _clearFilterButton = new()
    {
        Text = "پاک‌کردن فیلتر", AutoSize = true, Height = 30, Enabled = false, Margin = new Padding(5)
    };
    private readonly ComboBox _ciscoFilterCombo = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, Margin = new Padding(5)
    };
    private readonly CheckBox _autoRefreshCheckBox = new() { Text = "بروزرسانی خودکار", AutoSize = true };
    private readonly NumericUpDown _refreshIntervalInput = new()
    {
        Minimum = 1, Maximum = 999, Value = 30, Width = 70, TextAlign = HorizontalAlignment.Center
    };
    private readonly ComboBox _refreshUnitCombo = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 90
    };
    private readonly DataGridView _grid = new();
    private readonly System.Windows.Forms.Timer _autoRefreshTimer = new() { Interval = 30_000 };
    private CancellationTokenSource? _cancellation;
    private string? _workbookPath;
    private readonly string _settingsPath;
    private DateTimeOffset? _nextAutoRefreshAt;
    private bool _isScanning;
    private bool _restoringSettings;

    public NetworkScanControl(INetworkScanService scanService, ConnectionOptions connection)
    {
        _scanService = scanService;
        _connection = connection;
        Dock = DockStyle.Fill;
        RightToLeft = RightToLeft.Yes;
        var settingsDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CiscoTopology");
        Directory.CreateDirectory(settingsDirectory);
        _settingsPath = Path.Combine(settingsDirectory, "network-scan-settings.json");
        _workbookPath = Path.Combine(settingsDirectory, "Reports", "cisco-network.xlsx");
        RefreshUnitItems();
        BuildLayout();
        ConfigureGrid();
        RestoreSettings();
        _openButton.Enabled = File.Exists(_workbookPath);
        _saveButton.Enabled = File.Exists(_workbookPath);
        _scanButton.Click += async (_, _) => await ScanAsync();
        _cancelButton.Click += (_, _) => _cancellation?.Cancel();
        _openButton.Click += (_, _) => OpenWorkbook();
        _saveButton.Click += (_, _) => SaveWorkbookCopy();
        _filterTextBox.TextChanged += (_, _) => ApplyTableFilter();
        _clearFilterButton.Click += (_, _) => _filterTextBox.Clear();
        _ciscoFilterCombo.SelectedIndexChanged += (_, _) => ApplyTableFilter();
        _autoRefreshCheckBox.CheckedChanged += RefreshScheduleChanged;
        _refreshIntervalInput.ValueChanged += RefreshScheduleChanged;
        _refreshUnitCombo.SelectedIndexChanged += RefreshScheduleChanged;
        _autoRefreshTimer.Tick += async (_, _) => await AutoRefreshTimerTickAsync();
        _autoRefreshTimer.Start();
        LocalizationManager.LanguageChanged += LanguageChanged;
    }

    public async Task StartSavedScanAsync()
    {
        if (!string.IsNullOrWhiteSpace(_cidrTextBox.Text)) await ScanAsync();
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 5 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var cidrRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Padding = new Padding(0, 4, 0, 4) };
        cidrRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        cidrRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var cidrLabel = new Label { Text = "CIDR شبکه‌ها:", AutoSize = true, Anchor = AnchorStyles.None, Margin = new Padding(5) };
        cidrRow.Controls.Add(cidrLabel, 0, 0);
        cidrRow.Controls.Add(_cidrTextBox, 1, 0);
        root.Controls.Add(cidrRow);
        var inputs = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, WrapContents = true,
            FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 4, 0, 4)
        };
        var controls = new Control[]
        {
            new Label { Text = "دامنه:", AutoSize = true }, _domainTextBox,
            _scanButton, _cancelButton, _openButton, _saveButton,
            _autoRefreshCheckBox, new Label { Text = "هر", AutoSize = true },
            _refreshIntervalInput, _refreshUnitCombo
        };
        foreach (var control in controls)
        {
            control.Anchor = AnchorStyles.None;
            control.Margin = new Padding(5, 5, 5, 5);
            if (control is Label label) label.Padding = new Padding(0, 5, 0, 0);
            inputs.Controls.Add(control);
        }
        root.Controls.Add(inputs);
        root.Controls.Add(_statusLabel);
        var filterPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 3, 0, 3)
        };
        filterPanel.Controls.Add(new Label
        {
            Text = "فیلتر جدول:", AutoSize = true, Anchor = AnchorStyles.None, Padding = new Padding(0, 6, 0, 0)
        });
        filterPanel.Controls.Add(_filterTextBox);
        filterPanel.Controls.Add(_clearFilterButton);
        filterPanel.Controls.Add(new Label
        {
            Text = "سیسکو:", AutoSize = true, Anchor = AnchorStyles.None, Padding = new Padding(0, 6, 0, 0)
        });
        filterPanel.Controls.Add(_ciscoFilterCombo);
        root.Controls.Add(filterPanel);
        root.Controls.Add(_grid);
        Controls.Add(root);
    }

    private void ConfigureGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _grid.RowHeadersVisible = false;
        _grid.ColumnHeadersHeight = 32;
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        _grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        foreach (var header in new[] { "نام دستگاه", "IP", "MAC", "VLAN", "نوع پورت", "پورت", "IP سیسکو", "سیسکو", "اطمینان", "وضعیت" })
            _grid.Columns.Add(header, header);
        RefreshCiscoFilterOptions();
    }

    private async Task ScanAsync(bool isAutomatic = false)
    {
        if (_isScanning) return;
        var cidr = _cidrTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(cidr))
        {
            MessageBox.Show(LocalizationManager.B("CIDR شبکه را وارد کنید.", "Enter the network CIDR."),
                LocalizationManager.B("ورودی لازم است", "Input required"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = new CancellationTokenSource();
        _isScanning = true;
        ApplicationLog.Write("INFO", "NetworkScan", $"Network scan started. CIDR={cidr}; Automatic={isAutomatic}; " +
            $"AutoRefreshEnabled={_autoRefreshCheckBox.Checked}; Interval={GetRefreshInterval()}.");
        SetBusy(true);
        _grid.Rows.Clear();
        SaveCurrentSettings();
        var progress = new Progress<ClientLocationProgress>(x => _statusLabel.Text = LocalizationManager.T(x.Message));
        try
        {
            var result = await _scanService.ScanAsync(new(
                cidr, string.IsNullOrWhiteSpace(_domainTextBox.Text) ? null : _domainTextBox.Text.Trim(),
                _connection.SshPort, _connection.Credential, _connection.AccessibleIpAddresses, _connection.Links),
                progress, _cancellation.Token);
            foreach (var item in result.Entries)
                _grid.Rows.Add(item.DeviceName, item.IpAddress, item.MacAddress, item.Vlan, item.InterfaceMode,
                    item.InterfaceName, item.SwitchIpAddress, item.SwitchName,
                    TranslateValue(item.ConfidenceLevel), TranslateValue(item.Status));
            RefreshCiscoFilterOptions();
            ApplyTableFilter();
            _workbookPath = result.WorkbookPath;
            _openButton.Enabled = true;
            _saveButton.Enabled = true;
            _statusLabel.Text = LocalizationManager.Current.Code == "fa"
                ? $"{result.Entries.Count} دستگاه ثبت شد. فایل Excel به‌روزرسانی شد."
                : $"{result.Entries.Count} devices were saved and the Excel workbook was updated.";
            ApplicationLog.Write("INFO", "NetworkScan",
                $"Network scan completed. Entries={result.Entries.Count}; Workbook={result.WorkbookPath}");
        }
        catch (OperationCanceledException)
        {
            ApplicationLog.Write("WARNING", "NetworkScan", "Network scan was cancelled.");
            _statusLabel.Text = LocalizationManager.B("اسکن شبکه لغو شد.", "Network scan was cancelled.");
        }
        catch (Exception ex)
        {
            ApplicationLog.Write("ERROR", "NetworkScan", "Network scan failed.", ex);
            _statusLabel.Text = LocalizationManager.B("اسکن شبکه ناموفق بود.", "Network scan failed.");
            MessageBox.Show(LocalizationManager.T(ex.Message), LocalizationManager.B("خطا در اسکن", "Scan error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _isScanning = false;
            SetBusy(false);
            ScheduleNextAutoRefresh();
        }
    }

    private void SetBusy(bool busy)
    {
        _scanButton.Enabled = !busy;
        _cancelButton.Enabled = busy;
        _cidrTextBox.Enabled = !busy;
        _domainTextBox.Enabled = !busy;
        _ciscoFilterCombo.Enabled = !busy;
        UseWaitCursor = busy;
    }

    private void ApplyTableFilter()
    {
        var filter = _filterTextBox.Text.Trim();
        var selectedCiscoIp = (_ciscoFilterCombo.SelectedItem as CiscoFilterOption)?.IpAddress;
        _clearFilterButton.Enabled = filter.Length > 0;
        _grid.CurrentCell = null;
        _grid.ClearSelection();
        foreach (DataGridViewRow row in _grid.Rows)
        {
            var matchesText = filter.Length == 0 || row.Cells.Cast<DataGridViewCell>()
                .Any(cell => (cell.FormattedValue?.ToString() ?? string.Empty)
                    .Contains(filter, StringComparison.CurrentCultureIgnoreCase));
            var matchesCisco = selectedCiscoIp is null || string.Equals(
                row.Cells[6].FormattedValue?.ToString(), selectedCiscoIp, StringComparison.OrdinalIgnoreCase);
            row.Visible = matchesText && matchesCisco;
        }
    }

    private void RefreshCiscoFilterOptions()
    {
        var selectedIp = (_ciscoFilterCombo.SelectedItem as CiscoFilterOption)?.IpAddress;
        var options = _grid.Rows.Cast<DataGridViewRow>()
            .Select(row => new CiscoFilterOption(
                row.Cells.Count > 6 ? row.Cells[6].Value?.ToString() : null,
                row.Cells.Count > 7 ? row.Cells[7].Value?.ToString() : null))
            .Where(x => !string.IsNullOrWhiteSpace(x.IpAddress))
            .GroupBy(x => x.IpAddress, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.First())
            .OrderBy(x => x.IpAddress, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _ciscoFilterCombo.BeginUpdate();
        _ciscoFilterCombo.Items.Clear();
        _ciscoFilterCombo.Items.Add(new CiscoFilterOption(null, LocalizationManager.B("همه سیسکوها", "All Cisco devices")));
        foreach (var option in options) _ciscoFilterCombo.Items.Add(option);
        _ciscoFilterCombo.SelectedItem = _ciscoFilterCombo.Items.Cast<CiscoFilterOption>()
            .FirstOrDefault(x => string.Equals(x.IpAddress, selectedIp, StringComparison.OrdinalIgnoreCase))
            ?? _ciscoFilterCombo.Items[0];
        _ciscoFilterCombo.EndUpdate();
    }

    private void OpenWorkbook()
    {
        if (_workbookPath is null || !File.Exists(_workbookPath)) return;
        Process.Start(new ProcessStartInfo(_workbookPath) { UseShellExecute = true });
    }

    private void SaveWorkbookCopy()
    {
        if (_workbookPath is null || !File.Exists(_workbookPath)) return;
        using var dialog = new SaveFileDialog { Filter = "Excel Workbook (*.xlsx)|*.xlsx", FileName = "cisco-network.xlsx" };
        if (dialog.ShowDialog(this) == DialogResult.OK) File.Copy(_workbookPath, dialog.FileName, true);
    }

    private void RestoreSettings()
    {
        try
        {
            if (!File.Exists(_settingsPath)) return;
            var settings = JsonSerializer.Deserialize<ScanSettings>(File.ReadAllText(_settingsPath));
            if (settings is null) return;
            _restoringSettings = true;
            _cidrTextBox.Text = settings.Cidr;
            _domainTextBox.Text = settings.DomainName ?? string.Empty;
            _autoRefreshCheckBox.Checked = settings.AutoRefreshEnabled;
            _refreshIntervalInput.Value = Math.Clamp(settings.RefreshInterval <= 0 ? 30 : settings.RefreshInterval,
                _refreshIntervalInput.Minimum, _refreshIntervalInput.Maximum);
            _refreshUnitCombo.SelectedIndex = Enum.TryParse<RefreshUnit>(settings.RefreshUnit, true, out var unit)
                ? (int)unit : (int)RefreshUnit.Minutes;
        }
        catch { }
        finally
        {
            _restoringSettings = false;
            ScheduleNextAutoRefresh();
        }
    }

    private void SaveCurrentSettings() => File.WriteAllText(_settingsPath, JsonSerializer.Serialize(new ScanSettings(
        _cidrTextBox.Text.Trim(), _domainTextBox.Text.Trim(), _autoRefreshCheckBox.Checked,
        decimal.ToInt32(_refreshIntervalInput.Value), SelectedRefreshUnit.ToString())));

    private RefreshUnit SelectedRefreshUnit => _refreshUnitCombo.SelectedIndex is >= 0 and <= 2
        ? (RefreshUnit)_refreshUnitCombo.SelectedIndex : RefreshUnit.Minutes;

    private void RefreshScheduleChanged(object? sender, EventArgs e)
    {
        _refreshIntervalInput.Enabled = _autoRefreshCheckBox.Checked;
        _refreshUnitCombo.Enabled = _autoRefreshCheckBox.Checked;
        if (_restoringSettings) return;
        SaveCurrentSettings();
        ScheduleNextAutoRefresh();
    }

    private void ScheduleNextAutoRefresh()
    {
        _refreshIntervalInput.Enabled = _autoRefreshCheckBox.Checked;
        _refreshUnitCombo.Enabled = _autoRefreshCheckBox.Checked;
        _nextAutoRefreshAt = _autoRefreshCheckBox.Checked ? DateTimeOffset.Now.Add(GetRefreshInterval()) : null;
    }

    private TimeSpan GetRefreshInterval()
    {
        var value = decimal.ToInt32(_refreshIntervalInput.Value);
        return SelectedRefreshUnit switch
        {
            RefreshUnit.Hours => TimeSpan.FromHours(value),
            RefreshUnit.Days => TimeSpan.FromDays(value),
            _ => TimeSpan.FromMinutes(value)
        };
    }

    private async Task AutoRefreshTimerTickAsync()
    {
        if (!_autoRefreshCheckBox.Checked || _isScanning || _nextAutoRefreshAt is null ||
            DateTimeOffset.Now < _nextAutoRefreshAt.Value) return;
        _nextAutoRefreshAt = null;
        await ScanAsync(true);
    }

    private void LanguageChanged(object? sender, EventArgs e)
    {
        RefreshUnitItems();
        RefreshCiscoFilterOptions();
    }

    private void RefreshUnitItems()
    {
        var selected = _refreshUnitCombo.SelectedIndex < 0 ? (int)RefreshUnit.Minutes : _refreshUnitCombo.SelectedIndex;
        _refreshUnitCombo.BeginUpdate();
        _refreshUnitCombo.Items.Clear();
        _refreshUnitCombo.Items.Add(LocalizationManager.B("دقیقه", "Minutes"));
        _refreshUnitCombo.Items.Add(LocalizationManager.B("ساعت", "Hours"));
        _refreshUnitCombo.Items.Add(LocalizationManager.B("روز", "Days"));
        _refreshUnitCombo.SelectedIndex = Math.Clamp(selected, 0, 2);
        _refreshUnitCombo.EndUpdate();
    }

    private static string TranslateValue(string value) => value switch
    {
        "بالا" or "High" => LocalizationManager.B("بالا", "High"),
        "متوسط" or "Medium" => LocalizationManager.B("متوسط", "Medium"),
        "پایین" or "Low" => LocalizationManager.B("پایین", "Low"),
        "فعال" or "Active" => LocalizationManager.B("فعال", "Active"),
        "غیرفعال" or "Inactive" => LocalizationManager.B("غیرفعال", "Inactive"),
        "نامشخص" or "Unknown" => LocalizationManager.B("نامشخص", "Unknown"),
        "Trunk/مسیر" or "Trunk/Path" => LocalizationManager.B("Trunk/مسیر", "Trunk/Path"),
        "فعال روی پورت" or "Active on port" => LocalizationManager.B("فعال روی پورت", "Active on port"),
        _ => value
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            LocalizationManager.LanguageChanged -= LanguageChanged;
            _autoRefreshTimer.Stop();
            _autoRefreshTimer.Dispose();
            _cancellation?.Cancel();
        }
        base.Dispose(disposing);
    }

    private enum RefreshUnit { Minutes, Hours, Days }
    private sealed record CiscoFilterOption(string? IpAddress, string? DeviceName)
    {
        public override string ToString() => IpAddress is null ? DeviceName ?? string.Empty
            : string.IsNullOrWhiteSpace(DeviceName) ? IpAddress : $"{DeviceName} ({IpAddress})";
    }
    private sealed record ScanSettings(string Cidr, string? DomainName, bool AutoRefreshEnabled = false,
        int RefreshInterval = 30, string RefreshUnit = "Minutes");
}
