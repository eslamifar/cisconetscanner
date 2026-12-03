using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using CiscoTopology.Application;

namespace CiscoTopology.WinForms;

public sealed class NetworkScanControl : UserControl
{
    private readonly INetworkScanService _scanService;
    private readonly IPortManagementService _portManagementService;
    private readonly ConnectionOptions _connection;
    private readonly TextBox _cidrTextBox = new() { Text = "192.168.1.0/24", PlaceholderText = "برای مثال 192.168.0.0/22, 192.168.100.0/24", RightToLeft = RightToLeft.No, Dock = DockStyle.Fill };
    private readonly TextBox _domainTextBox = new() { Text = "domain.local", PlaceholderText = "domain.local (اختیاری)", RightToLeft = RightToLeft.No, Width = 150 };
    private readonly Button _scanButton = new() { Text = "اسکن و به‌روزرسانی Excel", AutoSize = true, Height = 32 };
    private readonly Button _cancelButton = new() { Text = "لغو", AutoSize = true, Height = 32, Enabled = false };
    private readonly Button _openButton = new() { Text = "باز کردن فایل", AutoSize = true, Height = 32, Enabled = false };
    private readonly Button _saveButton = new() { Text = "ذخیره نسخه", AutoSize = true, Height = 32, Enabled = false };
    private readonly Button _clearContentButton = new() { AutoSize = true, Height = 32 };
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
    private readonly Button _writeMemoryButton = new()
    {
        Text = LocalizationManager.B("Write Memory", "Write Memory"), AutoSize = true, Height = 30,
        Enabled = false, Margin = new Padding(5)
    };
    private readonly Label _portEditHint = new() { AutoSize = true, ForeColor = Color.DimGray, Padding = new Padding(8, 6, 0, 0) };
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
    private readonly TabControl _viewTabs = new() { Dock = DockStyle.Fill };
    private readonly TabPage _networkTab = new();
    private readonly TabPage _scanTab = new();
    private readonly Button _accessPortAuditButton = new() { AutoSize = true, Height = 30, Margin = new Padding(5) };
    private readonly Label _scanQueryStatusLabel = new() { AutoSize = true, ForeColor = Color.DimGray, Padding = new Padding(8, 6, 0, 0) };
    private readonly System.Windows.Forms.Timer _autoRefreshTimer = new() { Interval = 30_000 };
    private CancellationTokenSource? _cancellation;
    private string? _workbookPath;
    private readonly string _settingsPath;
    private DateTimeOffset? _nextAutoRefreshAt;
    private bool _isScanning;
    private bool _restoringSettings;
    private bool _accessPortAuditActive;

    public NetworkScanControl(INetworkScanService scanService, IPortManagementService portManagementService,
        ConnectionOptions connection)
    {
        _scanService = scanService;
        _portManagementService = portManagementService;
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
        _clearContentButton.Click += (_, _) => ClearContent();
        _filterTextBox.TextChanged += (_, _) => ApplyTableFilter();
        _clearFilterButton.Click += (_, _) => ClearScanFilters();
        _ciscoFilterCombo.SelectedIndexChanged += (_, _) => ApplyTableFilter();
        _accessPortAuditButton.Click += (_, _) => ActivateAccessPortAudit();
        _writeMemoryButton.Click += async (_, _) => await WriteMemoryAsync();
        _autoRefreshCheckBox.CheckedChanged += RefreshScheduleChanged;
        _refreshIntervalInput.ValueChanged += RefreshScheduleChanged;
        _refreshUnitCombo.SelectedIndexChanged += RefreshScheduleChanged;
        _autoRefreshTimer.Tick += async (_, _) => await AutoRefreshTimerTickAsync();
        _grid.CellDoubleClick += GridCellDoubleClick;
        _autoRefreshTimer.Start();
        LocalizationManager.LanguageChanged += LanguageChanged;
    }

    public async Task StartSavedScanAsync()
    {
        if (!string.IsNullOrWhiteSpace(_cidrTextBox.Text)) await ScanAsync();
    }

    private void BuildLayout()
    {
        _clearContentButton.Text = LocalizationManager.B("پاک‌سازی اطلاعات", "Clear content");
        SetInternalTabTexts();
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 152));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var networkLayout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8), ColumnCount = 1, RowCount = 2 };
        networkLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        networkLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var cidrRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Padding = new Padding(0, 4, 0, 4) };
        cidrRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        cidrRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var cidrLabel = new Label { Text = "CIDR شبکه‌ها:", AutoSize = true, Anchor = AnchorStyles.None, Margin = new Padding(5) };
        cidrRow.Controls.Add(cidrLabel, 0, 0);
        cidrRow.Controls.Add(_cidrTextBox, 1, 0);
        networkLayout.Controls.Add(cidrRow);
        var inputs = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, WrapContents = true,
            FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 4, 0, 4)
        };
        var controls = new Control[]
        {
            new Label { Text = "دامنه:", AutoSize = true }, _domainTextBox,
            _scanButton, _cancelButton, _openButton, _saveButton, _clearContentButton,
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
        networkLayout.Controls.Add(inputs);
        _networkTab.Controls.Add(networkLayout);

        var scanLayout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8), ColumnCount = 1, RowCount = 2 };
        scanLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        scanLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var filterPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 1, 0, 1)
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
        filterPanel.Controls.Add(_writeMemoryButton);
        _portEditHint.Text = LocalizationManager.B("برای مدیریت پورت روی ردیف دوبار کلیک کنید.",
            "Double-click a port row to manage it.");
        filterPanel.Controls.Add(_portEditHint);
        foreach (Control control in filterPanel.Controls)
        {
            control.Anchor = AnchorStyles.None;
            if (control is Label label) label.Padding = new Padding(0);
        }
        scanLayout.Controls.Add(filterPanel);
        var auditPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 2, 0, 0)
        };
        auditPanel.Controls.Add(_accessPortAuditButton);
        auditPanel.Controls.Add(new Label
        {
            Name = "AccessPortAuditDescription", AutoSize = true, Anchor = AnchorStyles.None,
            Padding = new Padding(0, 7, 0, 0)
        });
        auditPanel.Controls.Add(_scanQueryStatusLabel);
        scanLayout.Controls.Add(auditPanel);
        _scanTab.Controls.Add(scanLayout);
        _viewTabs.TabPages.Add(_networkTab);
        _viewTabs.TabPages.Add(_scanTab);
        UpdateScanTexts();
        root.Controls.Add(_viewTabs);
        root.Controls.Add(_statusLabel);
        root.Controls.Add(_grid);
        Controls.Add(root);
    }

    private void SetInternalTabTexts()
    {
        _networkTab.Text = LocalizationManager.B("شبکه", "Network");
        _scanTab.Text = LocalizationManager.B("جستجو", "Scan");
    }

    private void UpdateScanTexts()
    {
        _accessPortAuditButton.Text = LocalizationManager.B("نمایش نتایج", "Show results");
        var description = _scanTab.Controls.Find("AccessPortAuditDescription", true).FirstOrDefault();
        if (description is not null)
            description.Text = LocalizationManager.B(
                "پورت‌های Access که PortFast یا ErrDisable Recovery آن‌ها فعال نیست",
                "Access ports where PortFast or ErrDisable Recovery is not enabled");
        if (!_accessPortAuditActive) _scanQueryStatusLabel.Text = string.Empty;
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
        _grid.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        foreach (var header in new[] { "نام دستگاه", "IP", "MAC", "VLAN", "نوع پورت", "پورت", "IP سیسکو", "سیسکو", "اطمینان", "وضعیت", "شرح پورت", "جزئیات پورت" })
            _grid.Columns.Add(header, header);
        _grid.SortCompare += GridSortCompare;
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
            var devicePortKeys = result.Entries.Where(x => !x.IsPortSummary && !string.IsNullOrWhiteSpace(x.SwitchIpAddress) &&
                                                           !string.IsNullOrWhiteSpace(x.InterfaceName))
                .Select(x => $"{x.SwitchIpAddress}|{InterfaceKey(x.InterfaceName!)}")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var visibleEntries = result.Entries.Where(x => !x.IsPortSummary ||
                !devicePortKeys.Contains($"{x.SwitchIpAddress}|{InterfaceKey(x.InterfaceName ?? string.Empty)}")).ToList();
            foreach (var item in visibleEntries)
            {
                var rowIndex = _grid.Rows.Add(item.DeviceName, item.IpAddress, item.MacAddress, item.Vlan,
                    TranslateValue(item.InterfaceMode ?? string.Empty),
                    item.InterfaceName, item.SwitchIpAddress, item.SwitchName,
                    TranslateValue(item.ConfidenceLevel), TranslateValue(item.Status), item.Description,
                    item.PortDetails);
                if (item.Status is "قطع" or "Disconnected")
                {
                    _grid.Rows[rowIndex].DefaultCellStyle.BackColor = Color.FromArgb(238, 238, 238);
                    _grid.Rows[rowIndex].DefaultCellStyle.ForeColor = Color.DimGray;
                }
                _grid.Rows[rowIndex].Tag = item;
            }
            RefreshCiscoFilterOptions();
            ApplyTableFilter();
            _workbookPath = result.WorkbookPath;
            _openButton.Enabled = true;
            _saveButton.Enabled = true;
            _statusLabel.Text = LocalizationManager.Current.Code == "fa"
                ? $"{visibleEntries.Count} ردیف نمایش داده شد. فایل Excel به‌روزرسانی شد."
                : $"{visibleEntries.Count} rows are displayed and the Excel workbook was updated.";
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
            RemoteErrorReporter.Capture(ex, "NetworkScan", "Error");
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
        _writeMemoryButton.Enabled = !busy && _ciscoFilterCombo.Items.Count > 1;
        UseWaitCursor = busy;
    }

    private void ApplyTableFilter()
    {
        var filter = _filterTextBox.Text.Trim();
        var selectedCiscoIp = (_ciscoFilterCombo.SelectedItem as CiscoFilterOption)?.IpAddress;
        _clearFilterButton.Enabled = filter.Length > 0 || selectedCiscoIp is not null || _accessPortAuditActive;
        _grid.CurrentCell = null;
        _grid.ClearSelection();
        var visibleCount = 0;
        foreach (DataGridViewRow row in _grid.Rows)
        {
            var matchesText = filter.Length == 0 || row.Cells.Cast<DataGridViewCell>()
                .Any(cell => (cell.FormattedValue?.ToString() ?? string.Empty)
                    .Contains(filter, StringComparison.CurrentCultureIgnoreCase));
            var matchesCisco = selectedCiscoIp is null || string.Equals(
                row.Cells[6].FormattedValue?.ToString(), selectedCiscoIp, StringComparison.OrdinalIgnoreCase);
            var matchesScanQuery = !_accessPortAuditActive || IsAccessPortMissingProtection(row);
            row.Visible = matchesText && matchesCisco && matchesScanQuery;
            if (row.Visible) visibleCount++;
        }
        _scanQueryStatusLabel.Text = _accessPortAuditActive
            ? string.Format(LocalizationManager.B("{0} ردیف پیدا شد", "{0} row(s) found"), visibleCount)
            : string.Empty;
    }

    private static bool IsAccessPortMissingProtection(DataGridViewRow row)
    {
        if (row.Tag is not NetworkScanEntry entry ||
            !string.Equals(entry.InterfaceMode, "Access", StringComparison.OrdinalIgnoreCase)) return false;
        var details = entry.PortDetails ?? string.Empty;
        var portFastEnabled = Regex.IsMatch(details, @"(?:^|;\s*)PortFast=Enabled(?:;|$)", RegexOptions.IgnoreCase);
        var errdisableEnabled = Regex.IsMatch(details, @"(?:^|;\s*)ErrDisableRecovery=Enabled(?:;|$)", RegexOptions.IgnoreCase);
        return !portFastEnabled || !errdisableEnabled;
    }

    private void ActivateAccessPortAudit()
    {
        _accessPortAuditActive = true;
        _viewTabs.SelectedTab = _scanTab;
        ApplyTableFilter();
    }

    private void ClearScanFilters()
    {
        _accessPortAuditActive = false;
        _filterTextBox.Clear();
        if (_ciscoFilterCombo.Items.Count > 0) _ciscoFilterCombo.SelectedIndex = 0;
        ApplyTableFilter();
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
        _writeMemoryButton.Enabled = options.Count > 0 && !_isScanning;
    }

    private async Task WriteMemoryAsync()
    {
        if (_isScanning) return;
        var selected = _ciscoFilterCombo.SelectedItem as CiscoFilterOption;
        var targets = _ciscoFilterCombo.Items.Cast<CiscoFilterOption>()
            .Where(option => option.IpAddress is not null &&
                             (selected?.IpAddress is null || string.Equals(option.IpAddress, selected.IpAddress,
                                 StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (targets.Count == 0) return;

        var confirmation = selected?.IpAddress is null
            ? LocalizationManager.B("Write Memory روی همه سیسکوها اجرا شود؟", "Run Write Memory on all Cisco devices?")
            : LocalizationManager.B("Write Memory روی سیسکوی انتخاب‌شده اجرا شود؟", "Run Write Memory on the selected Cisco device?");
        if (MessageBox.Show(this, confirmation, LocalizationManager.B("Write Memory", "Write Memory"), MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes) return;

        _writeMemoryButton.Enabled = false;
        _ciscoFilterCombo.Enabled = false;
        UseWaitCursor = true;
        var succeeded = 0;
        var failed = new List<(CiscoFilterOption Target, Exception Error)>();
        var progressDialog = new WriteMemoryProgressDialog(targets);
        progressDialog.Show(this);
        progressDialog.BringToFront();
        try
        {
            for (var index = 0; index < targets.Count; index++)
            {
                var target = targets[index];
                var progressText = string.Format(LocalizationManager.B(
                        "در حال اجرای Write Memory روی {0} ({1})؛ {2} از {3}...",
                        "Running Write Memory on {0} ({1}); {2} of {3}..."),
                    target.DeviceName, target.IpAddress, index + 1, targets.Count);
                _statusLabel.Text = progressText;
                _statusLabel.Refresh();
                progressDialog.MarkRunning(index, progressText);
                try
                {
                    await _portManagementService.SaveConfigurationAsync(new PortManagementRequest(
                        target.IpAddress!, target.DeviceName ?? target.IpAddress!, "Fa0",
                        _connection.SshPort, _connection.Credential));
                    succeeded++;
                    progressDialog.MarkSucceeded(index);
                }
                catch (Exception ex)
                {
                    failed.Add((target, ex));
                    progressDialog.MarkFailed(index, ex.Message);
                    ApplicationLog.Write("ERROR", "WriteMemory",
                        $"Write Memory failed on {target.DeviceName} ({target.IpAddress}).", ex);
                }
            }

            _statusLabel.Text = failed.Count == 0
                ? string.Format(LocalizationManager.B("Write Memory با موفقیت روی {0} سیسکو اجرا شد.",
                    "Write Memory succeeded on {0} Cisco device(s)."), succeeded)
                : string.Format(LocalizationManager.B("Write Memory روی {0} سیسکو موفق و روی {1} سیسکو ناموفق بود.",
                    "Write Memory succeeded on {0} and failed on {1} Cisco device(s)."), succeeded, failed.Count);
            progressDialog.Complete(_statusLabel.Text, failed.Count > 0);
        }
        finally
        {
            UseWaitCursor = false;
            _ciscoFilterCombo.Enabled = true;
            _writeMemoryButton.Enabled = targets.Count > 0;
        }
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

    private void ClearContent()
    {
        if (MessageBox.Show(this, LocalizationManager.B("جدول، پایگاه MAC و فایل Excel پاک شوند؟ اسکن بعدی همه اطلاعات را از ابتدا می‌سازد.",
                "Clear the table, MAC cache and Excel file? The next scan rebuilds everything from scratch."),
                LocalizationManager.B("پاک‌سازی کامل", "Clear content"), MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes) return;
        _scanService.ClearStoredData();
        _grid.Rows.Clear();
        if (!string.IsNullOrWhiteSpace(_workbookPath) && File.Exists(_workbookPath)) File.Delete(_workbookPath);
        _openButton.Enabled = _saveButton.Enabled = false;
        RefreshCiscoFilterOptions();
        _statusLabel.Text = LocalizationManager.B("اطلاعات قبلی پاک شد؛ برای ساخت مجدد اسکن را اجرا کنید.",
            "Previous data was cleared. Run a scan to rebuild it.");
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
        _clearContentButton.Text = LocalizationManager.B("پاک‌سازی اطلاعات", "Clear content");
        SetInternalTabTexts();
        UpdateScanTexts();
        RefreshUnitItems();
        _portEditHint.Text = LocalizationManager.B("برای مدیریت پورت روی ردیف دوبار کلیک کنید.",
            "Double-click a port row to manage it.");
        foreach (DataGridViewRow row in _grid.Rows)
            row.Cells[4].Value = TranslateValue(row.Cells[4].Value?.ToString() ?? string.Empty);
        RefreshCiscoFilterOptions();
    }

    private static void GridSortCompare(object? sender, DataGridViewSortCompareEventArgs e)
    {
        if (e.Column.Index != 5) return;
        e.SortResult = NaturalCompare(e.CellValue1?.ToString(), e.CellValue2?.ToString());
        e.Handled = true;
    }

    private void GridCellDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || _isScanning || _grid.Rows[e.RowIndex].Tag is not NetworkScanEntry entry ||
            string.IsNullOrWhiteSpace(entry.SwitchIpAddress) || string.IsNullOrWhiteSpace(entry.InterfaceName)) return;
        var knownUplink = _connection.Links.Any(link =>
            link.SourceIpAddress.Equals(entry.SwitchIpAddress, StringComparison.OrdinalIgnoreCase) &&
            InterfaceKey(link.SourceInterface) == InterfaceKey(entry.InterfaceName));
        var request = new PortManagementRequest(entry.SwitchIpAddress!, entry.SwitchName ?? entry.SwitchIpAddress!,
            entry.InterfaceName!, _connection.SshPort, _connection.Credential, knownUplink,
            entry.IpAddress, entry.MacAddress);
        using var dialog = new PortManagementForm(_portManagementService, request);
        dialog.SnapshotChanged += snapshot => UpdatePortRows(snapshot);
        dialog.ShowDialog(this);
    }

    private void UpdatePortRows(PortSnapshot snapshot)
    {
        var description = Regex.Match(snapshot.RunningConfig, @"(?m)^\s*description\s+(.+)$") is { Success: true } match
            ? match.Groups[1].Value.Trim()
            : string.Empty;
        var mode = snapshot.IsTrunk ? "Trunk" : snapshot.SupportsSwitchport ? "Access" : "Routed";
        var switchportDetails = snapshot.Switchport.Replace("\r", string.Empty).Split('\n')
            .Select(line => line.Trim())
            .Where(line => new[]
            {
                "Operational Mode:", "Access Mode VLAN:", "Trunking Native Mode VLAN:",
                "Trunking VLANs Enabled:", "Voice VLAN:"
            }.Any(label => line.StartsWith(label, StringComparison.OrdinalIgnoreCase)));
        var baseDetails = string.Join("; ", switchportDetails);
        var portFastEnabled = snapshot.RunningConfig.Contains("spanning-tree portfast", StringComparison.OrdinalIgnoreCase) &&
                              !snapshot.RunningConfig.Contains("no spanning-tree portfast", StringComparison.OrdinalIgnoreCase);

        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.Tag is not NetworkScanEntry item ||
                !string.Equals(item.SwitchIpAddress, snapshot.SwitchIpAddress, StringComparison.OrdinalIgnoreCase) ||
                InterfaceKey(item.InterfaceName ?? string.Empty) != InterfaceKey(snapshot.InterfaceName)) continue;

            var errdisableMarker = Regex.Match(item.PortDetails ?? string.Empty,
                @"ErrDisableRecovery=(?:Enabled|Disabled)", RegexOptions.IgnoreCase).Value;
            var details = string.Join("; ", new[]
            {
                baseDetails, $"PortFast={(portFastEnabled ? "Enabled" : "Disabled")}", errdisableMarker
            }.Where(value => !string.IsNullOrWhiteSpace(value)));
            var updated = item with
            {
                InterfaceMode = mode,
                Description = description,
                PortDetails = details
            };
            row.Cells[4].Value = TranslateValue(mode);
            row.Cells[10].Value = description;
            row.Cells[11].Value = details;
            row.Tag = updated;
        }
        ApplyTableFilter();
    }

    private static string InterfaceKey(string value) => value.Trim()
        .Replace("TenGigabitEthernet", "Te", StringComparison.OrdinalIgnoreCase)
        .Replace("GigabitEthernet", "Gi", StringComparison.OrdinalIgnoreCase)
        .Replace("FastEthernet", "Fa", StringComparison.OrdinalIgnoreCase)
        .Replace("Port-channel", "Po", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();

    private static int NaturalCompare(string? left, string? right)
    {
        var leftParts = Regex.Split(left ?? string.Empty, @"(\d+)");
        var rightParts = Regex.Split(right ?? string.Empty, @"(\d+)");
        for (var index = 0; index < Math.Min(leftParts.Length, rightParts.Length); index++)
        {
            int comparison;
            if (long.TryParse(leftParts[index], out var leftNumber) &&
                long.TryParse(rightParts[index], out var rightNumber))
                comparison = leftNumber.CompareTo(rightNumber);
            else
                comparison = string.Compare(leftParts[index], rightParts[index],
                    StringComparison.OrdinalIgnoreCase);
            if (comparison != 0) return comparison;
        }
        return leftParts.Length.CompareTo(rightParts.Length);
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
        "قطع" or "Disconnected" => LocalizationManager.B("قطع", "Disconnected"),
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

    private sealed class WriteMemoryProgressDialog : BrandedForm
    {
        private readonly Label _message = new()
        {
            Dock = DockStyle.Top, Height = 52, Padding = new Padding(12), AutoEllipsis = true
        };
        private readonly ProgressBar _progress = new() { Dock = DockStyle.Top, Height = 24 };
        private readonly ListBox _devices = new() { Dock = DockStyle.Fill, HorizontalScrollbar = true };
        private readonly Button _close = new() { Dock = DockStyle.Bottom, Height = 36, Enabled = false };
        private readonly IReadOnlyList<CiscoFilterOption> _targets;

        public WriteMemoryProgressDialog(IReadOnlyList<CiscoFilterOption> targets)
        {
            _targets = targets;
            Text = LocalizationManager.B("Write Memory", "Write Memory");
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(620, Math.Min(500, 190 + targets.Count * 28));
            MinimumSize = new Size(520, 240);
            ShowInTaskbar = false;
            ControlBox = false;
            _progress.Maximum = targets.Count;
            _close.Text = LocalizationManager.B("بستن", "Close");
            _close.Click += (_, _) => Close();
            foreach (var target in targets)
                _devices.Items.Add($"○ {target.DeviceName} ({target.IpAddress}) — " +
                                   LocalizationManager.B("در انتظار", "Waiting"));
            Controls.Add(_devices);
            Controls.Add(_progress);
            Controls.Add(_message);
            Controls.Add(_close);
            LocalizationManager.Apply(this);
        }

        public void MarkRunning(int index, string message)
        {
            _message.Text = message;
            _devices.Items[index] = $"▶ {Target(index)} — " + LocalizationManager.B("در حال اجرا", "Running");
            _devices.SelectedIndex = index;
            Refresh();
        }

        public void MarkSucceeded(int index)
        {
            _devices.Items[index] = $"✓ {Target(index)} — " + LocalizationManager.B("ذخیره شد", "Saved");
            _progress.Value = index + 1;
            Refresh();
        }

        public void MarkFailed(int index, string error)
        {
            _devices.Items[index] = $"✗ {Target(index)} — " + LocalizationManager.B("ناموفق", "Failed") + $": {error}";
            _progress.Value = index + 1;
            Refresh();
        }

        public void Complete(string message, bool hasFailures)
        {
            _message.Text = message;
            _message.ForeColor = hasFailures ? Color.DarkRed : Color.DarkGreen;
            _progress.Value = _progress.Maximum;
            _close.Enabled = true;
            ControlBox = true;
            Activate();
        }

        private string Target(int index) => $"{_targets[index].DeviceName} ({_targets[index].IpAddress})";
    }
    private sealed record ScanSettings(string Cidr, string? DomainName, bool AutoRefreshEnabled = false,
        int RefreshInterval = 30, string RefreshUnit = "Minutes");
}
