using System.Diagnostics;
using System.Text.Json;
using CiscoTopology.Application;

namespace CiscoTopology.WinForms;

public sealed class NetworkScanControl : UserControl
{
    private readonly INetworkScanService _scanService;
    private readonly ConnectionOptions _connection;
    private readonly TextBox _cidrTextBox = new() { Text = "192.168.1.0/24", PlaceholderText = "192.168.1.0/24", RightToLeft = RightToLeft.No, Width = 150 };
    private readonly TextBox _domainTextBox = new() { Text = "domain.local", PlaceholderText = "domain.local (اختیاری)", RightToLeft = RightToLeft.No, Width = 150 };
    private readonly Button _scanButton = new() { Text = "اسکن و به‌روزرسانی Excel", AutoSize = true, Height = 32 };
    private readonly Button _cancelButton = new() { Text = "لغو", AutoSize = true, Height = 32, Enabled = false };
    private readonly Button _openButton = new() { Text = "باز کردن فایل", AutoSize = true, Height = 32, Enabled = false };
    private readonly Button _saveButton = new() { Text = "ذخیره نسخه", AutoSize = true, Height = 32, Enabled = false };
    private readonly Label _statusLabel = new() { Text = "CIDR شبکه را وارد کنید.", AutoSize = true, ForeColor = Color.DimGray };
    private readonly DataGridView _grid = new();
    private CancellationTokenSource? _cancellation;
    private string? _workbookPath;
    private readonly string _settingsPath;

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
        BuildLayout();
        ConfigureGrid();
        RestoreSettings();
        _openButton.Enabled = File.Exists(_workbookPath);
        _saveButton.Enabled = File.Exists(_workbookPath);
        _scanButton.Click += async (_, _) => await ScanAsync();
        _cancelButton.Click += (_, _) => _cancellation?.Cancel();
        _openButton.Click += (_, _) => OpenWorkbook();
        _saveButton.Click += (_, _) => SaveWorkbookCopy();
    }

    public async Task StartSavedScanAsync()
    {
        if (!string.IsNullOrWhiteSpace(_cidrTextBox.Text)) await ScanAsync();
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var inputs = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, WrapContents = true,
            FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 4, 0, 4)
        };
        var controls = new Control[]
        {
            new Label { Text = "CIDR:", AutoSize = true }, _cidrTextBox,
            new Label { Text = "دامنه:", AutoSize = true }, _domainTextBox,
            _scanButton, _cancelButton, _openButton, _saveButton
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
    }

    private async Task ScanAsync()
    {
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
        SetBusy(true);
        _grid.Rows.Clear();
        SaveSettings(cidr, _domainTextBox.Text.Trim());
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
            _workbookPath = result.WorkbookPath;
            _openButton.Enabled = true;
            _saveButton.Enabled = true;
            _statusLabel.Text = LocalizationManager.Current.Code == "fa"
                ? $"{result.Entries.Count} دستگاه ثبت شد. فایل Excel به‌روزرسانی شد."
                : $"{result.Entries.Count} devices were saved and the Excel workbook was updated.";
        }
        catch (OperationCanceledException) { _statusLabel.Text = LocalizationManager.B("اسکن شبکه لغو شد.", "Network scan was cancelled."); }
        catch (Exception ex)
        {
            _statusLabel.Text = LocalizationManager.B("اسکن شبکه ناموفق بود.", "Network scan failed.");
            MessageBox.Show(ex.Message, LocalizationManager.B("خطا در اسکن", "Scan error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool busy)
    {
        _scanButton.Enabled = !busy;
        _cancelButton.Enabled = busy;
        _cidrTextBox.Enabled = !busy;
        _domainTextBox.Enabled = !busy;
        UseWaitCursor = busy;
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
            _cidrTextBox.Text = settings.Cidr;
            _domainTextBox.Text = settings.DomainName ?? string.Empty;
        }
        catch { }
    }

    private void SaveSettings(string cidr, string? domainName) =>
        File.WriteAllText(_settingsPath, JsonSerializer.Serialize(new ScanSettings(cidr, domainName)));

    private static string TranslateValue(string value) => value switch
    {
        "بالا" or "High" => LocalizationManager.B("بالا", "High"),
        "متوسط" or "Medium" => LocalizationManager.B("متوسط", "Medium"),
        "پایین" or "Low" => LocalizationManager.B("پایین", "Low"),
        "فعال" or "Active" => LocalizationManager.B("فعال", "Active"),
        "غیرفعال" or "Inactive" => LocalizationManager.B("غیرفعال", "Inactive"),
        _ => value
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing) _cancellation?.Cancel();
        base.Dispose(disposing);
    }

    private sealed record ScanSettings(string Cidr, string? DomainName);
}
