using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using CiscoTopology.Application;

namespace CiscoTopology.WinForms;

public sealed class ClientSearchForm : BrandedForm
{
    private readonly IClientLocator _clientLocator;
    private readonly IPortManagementService _portManagementService;
    private ConnectionOptions _connection;
    private readonly PortObservationState _portObservations;
    private readonly TextBox _targetTextBox = new()
    {
        PlaceholderText = "نام، IP یا MAC؛ مثال: PC-01 یا 192.168.1.25 یا 0011.2233.4455",
        RightToLeft = RightToLeft.No,
        TextAlign = HorizontalAlignment.Left
    };
    private readonly Button _searchButton = new() { Text = "جست‌وجو", Width = 105, Height = 30, Anchor = AnchorStyles.None, Margin = new Padding(5), AutoSize = true };
    private readonly Button _cancelButton = new() { Text = "لغو", Width = 75, Height = 30, Anchor = AnchorStyles.None, Margin = new Padding(5), AutoSize = true, Enabled = false };
    private readonly Button _backButton = new() { Text = "بازگشت", Width = 85, Height = 42, Dock = DockStyle.Fill, Margin = new Padding(5) };
    private readonly Button _rediscoverButton = new() { Text = "بررسی مجدد تجهیزات", Width = 190, Height = 38 };
    private readonly Button _copyDiagnosticsButton = new() { Text = "کپی گزارش تشخیصی", Width = 175, Height = 32, Dock = DockStyle.Right };
    private readonly Label _statusLabel = new() { Text = "آماده‌ی جست‌وجو", AutoSize = true, ForeColor = Color.DimGray };
    private readonly Label _resolvedMacLabel = new() { Text = "MAC مبنا: —", AutoSize = true, Font = new Font("Segoe UI", 10F, FontStyle.Bold) };
    private readonly DataGridView _resultsGrid = new();
    private readonly DataGridView _devicesGrid = new();
    private readonly ListBox _operationLog = new() { Dock = DockStyle.Fill, HorizontalScrollbar = true };
    private readonly List<string> _diagnosticLines = [];
    private CancellationTokenSource? _operationCancellation;

    internal ClientSearchForm(IClientLocator clientLocator, IPortManagementService portManagementService,
        ConnectionOptions connection, PortObservationState portObservations)
    {
        _clientLocator = clientLocator;
        _portManagementService = portManagementService;
        _connection = connection;
        _portObservations = portObservations;
        InitializeForm();
        BuildLayout();
        ConfigureResultsGrid();
        ConfigureDevicesGrid();
        RefreshDevicesGrid();
        _searchButton.Click += SearchButtonClick;
        _cancelButton.Click += (_, _) => _operationCancellation?.Cancel();
        _rediscoverButton.Click += RediscoverButtonClick;
        _copyDiagnosticsButton.Click += CopyDiagnosticsButtonClick;
        _resultsGrid.CellClick += ResultsGridCellClick;
        _resultsGrid.CellDoubleClick += ResultsGridCellDoubleClick;
        _portObservations.Changed += UpdateResultRows;
    }

    private void InitializeForm()
    {
        Text = "Cisco Topology - مکان‌یابی کلاینت";
        Font = new Font("Segoe UI", 10F);
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1100, 700);
        MinimumSize = new Size(820, 540);
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        AcceptButton = _searchButton;
    }

    private void BuildLayout()
    {
        var searchRoot = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        searchRoot.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        searchRoot.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        searchRoot.RowStyles.Add(new RowStyle(SizeType.Percent, 68));
        searchRoot.RowStyles.Add(new RowStyle(SizeType.Percent, 32));
        var searchBar = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 4 };
        searchBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        searchBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
        searchBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82));
        searchBar.Controls.Add(new Label
        {
            Text = "نام / IP / MAC:",
            AutoSize = true,
            AutoEllipsis = false,
            Anchor = AnchorStyles.Right,
            MaximumSize = new Size(125, 0)
        }, 0, 0);
        _targetTextBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _targetTextBox.Margin = new Padding(5);
        searchBar.Controls.Add(_targetTextBox, 1, 0);
        searchBar.Controls.Add(_searchButton, 2, 0);
        searchBar.Controls.Add(_cancelButton, 3, 0);
        searchRoot.Controls.Add(searchBar);

        var summary = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 10, 0), ColumnCount = 2 };
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        summary.Controls.Add(_resolvedMacLabel, 0, 0);
        summary.Controls.Add(_statusLabel, 1, 0);
        searchRoot.Controls.Add(summary);
        searchRoot.Controls.Add(_resultsGrid);
        var logGroup = new GroupBox { Text = "جزئیات مراحل جست‌وجو", Dock = DockStyle.Fill, Padding = new Padding(8) };
        var logLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        logLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        logLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var logActions = new Panel { Dock = DockStyle.Fill };
        logActions.Controls.Add(_copyDiagnosticsButton);
        logLayout.Controls.Add(logActions);
        logLayout.Controls.Add(_operationLog);
        logGroup.Controls.Add(logLayout);
        searchRoot.Controls.Add(logGroup);
        Controls.Add(searchRoot);
    }

    private void ConfigureResultsGrid()
    {
        ConfigureGrid(_resultsGrid);
        _resultsGrid.Columns.Add("DeviceName", "نام دستگاه");
        _resultsGrid.Columns.Add("DeviceIp", "IP دستگاه");
        _resultsGrid.Columns.Add("Interface", "پورت");
        _resultsGrid.Columns.Add("Mode", "نوع پورت");
        _resultsGrid.Columns.Add("Vlan", "VLAN");
        _resultsGrid.Columns.Add("Mac", "MAC");
        _resultsGrid.Columns.Add("Ip", "IP کلاینت");
        _resultsGrid.Columns.Add("Detection", "تشخیص");
        _resultsGrid.Columns.Add("Confidence", "سطح اطمینان");
        _resultsGrid.Columns.Add("Evidence", "شواهد");
        _resultsGrid.Columns.Add("PortState", "وضعیت لینک پورت");
    }

    private void ConfigureDevicesGrid()
    {
        ConfigureGrid(_devicesGrid);
        _devicesGrid.Columns.Add("Name", "نام دستگاه");
        _devicesGrid.Columns.Add("Ip", "IP دستگاه");
        _devicesGrid.Columns.Add("Status", "وضعیت ورود");
        _devicesGrid.Columns.Add("Error", "توضیحات");
    }

    private static void ConfigureGrid(DataGridView grid)
    {
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersHeight = 32;
        grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        grid.RowTemplate.Height = 27;
        grid.RowHeadersVisible = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
    }

    private async void SearchButtonClick(object? sender, EventArgs e)
    {
        ResetSearchResults();
        if (string.IsNullOrWhiteSpace(_targetTextBox.Text))
        {
            MessageBox.Show(LocalizationManager.B("یک IP یا MAC وارد کنید.", "Enter a device name, IP address, or MAC address."),
                LocalizationManager.B("ورودی لازم است", "Input required"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        StartOperation();
        BeginDiagnosticReport();
        _resolvedMacLabel.Text = LocalizationManager.B("MAC مبنا: در حال محاسبه...", "Reference MAC: resolving...");
        var progress = CreateProgress();
        var portRevision = _portObservations.Revision;
        var command = new LocateClientCommand(_connection.SeedIpAddress, _connection.SshPort,
            _connection.Credential, _targetTextBox.Text.Trim(), false,
            KnownDeviceIpAddresses: _connection.AccessibleIpAddresses);
        command = command with { KnownLinks = _connection.Links };

        try
        {
            var results = await _clientLocator.LocateAsync(command, progress, _operationCancellation!.Token);
            var firstLikelyRow = -1;
            var resultsRequiringVerification = 0;
            foreach (var result in results)
            {
                var refreshed = _portObservations.ChangedSince(result.DeviceIpAddress, result.InterfaceName, portRevision);
                var rowIndex = _resultsGrid.Rows.Add(result.DeviceName, result.DeviceIpAddress, result.InterfaceName,
                    TranslateMode(result.InterfaceMode), result.Vlan, result.MacAddress, result.IpAddress ?? string.Empty,
                    result.IsLikelyAttachment ? LocalizationManager.B("محل احتمالی اتصال", "Likely attachment point") :
                    result.Evidence.Contains("زیرساختی", StringComparison.OrdinalIgnoreCase)
                        ? LocalizationManager.B("مسیر بین تجهیزات", "Inter-switch path")
                        : LocalizationManager.B("کاندید تأییدنشده", "Unverified candidate"),
                    TranslateConfidence(result.ConfidenceLevel), TranslateEvidence(result.Evidence));
                _resultsGrid.Rows[rowIndex].Tag = result;
                if (refreshed is not null)
                {
                    ApplyObservation(_resultsGrid.Rows[rowIndex], result, refreshed);
                    resultsRequiringVerification++;
                }
                else if (result.IsLikelyAttachment)
                {
                    _resultsGrid.Rows[rowIndex].DefaultCellStyle.BackColor = Color.LightGreen;
                    if (firstLikelyRow < 0) firstLikelyRow = rowIndex;
                }
                _resolvedMacLabel.Text = LocalizationManager.B($"MAC مبنا: {result.MacAddress}", $"Reference MAC: {result.MacAddress}");
            }
            _resultsGrid.ClearSelection();
            if (firstLikelyRow >= 0)
            {
                _resultsGrid.Rows[firstLikelyRow].Selected = true;
                _resultsGrid.CurrentCell = _resultsGrid.Rows[firstLikelyRow].Cells[0];
            }
            _statusLabel.Text = results.Count == 0
                ? LocalizationManager.B("مکان MAC روی هیچ‌کدام از تجهیزات پیدا نشد؛ جزئیات مراحل را بررسی کنید.",
                    "The MAC was not found on any device; review the search details.")
                : resultsRequiringVerification > 0 ? LocalizationManager.T(PortObservation.RecheckEvidence)
                : LocalizationManager.B($"{results.Count} نتیجه پیدا شد؛ بیشترین سطح اطمینان: {results.First().ConfidenceLevel}.",
                    $"{results.Count} results found; highest confidence: {TranslateConfidence(results.First().ConfidenceLevel)}.");
            if (results.Count == 0 && _resolvedMacLabel.Text.Contains("در حال محاسبه", StringComparison.Ordinal))
                _resolvedMacLabel.Text = LocalizationManager.B("MAC مبنا: پیدا نشد", "Reference MAC: not found");
        }
        catch (OperationCanceledException) { _statusLabel.Text = LocalizationManager.B("جست‌وجو لغو شد.", "Search was cancelled."); }
        catch (Exception ex)
        {
                _statusLabel.Text = LocalizationManager.B("جست‌وجو ناموفق بود.", "Search failed.");
            MessageBox.Show(LocalizationManager.T(ex.Message), LocalizationManager.B("خطا", "Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { EndOperation(); }
    }

    private void ResetSearchResults()
    {
        _resultsGrid.ClearSelection();
        _resultsGrid.Rows.Clear();
        _operationLog.Items.Clear();
        _diagnosticLines.Clear();
        _resolvedMacLabel.Text = LocalizationManager.B("MAC مبنا: —", "Reference MAC: —");
        _statusLabel.Text = LocalizationManager.B("آماده‌ی جست‌وجوی جدید", "Ready for a new search");
    }

    private async void RediscoverButtonClick(object? sender, EventArgs e)
    {
        StartOperation();
        _operationLog.Items.Clear();
        try
        {
            var result = await _clientLocator.DiscoverAsync(
                new DiscoverNetworkCommand(_connection.SeedIpAddress, _connection.SshPort, _connection.Credential),
                CreateProgress(), _operationCancellation!.Token);
            _connection = _connection with { Devices = result.Devices, Links = result.Links };
            RefreshDevicesGrid();
            _statusLabel.Text = LocalizationManager.B($"بررسی مجدد تمام شد؛ {result.AccessibleIpAddresses.Count} دستگاه قابل دسترسی است.",
                $"Rediscovery completed; {result.AccessibleIpAddresses.Count} devices are accessible.");
        }
        catch (OperationCanceledException) { _statusLabel.Text = LocalizationManager.B("بررسی مجدد لغو شد.", "Rediscovery was cancelled."); }
        catch (Exception ex) { MessageBox.Show(ex.Message, LocalizationManager.B("خطا در کشف", "Discovery error"), MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { EndOperation(); }
    }

    private Progress<ClientLocationProgress> CreateProgress() => new(update =>
    {
        var rawMessage = update.Message;
        var localizedMessage = LocalizationManager.T(rawMessage);
        _statusLabel.Text = localizedMessage;
        _operationLog.Items.Add($"{DateTime.Now:HH:mm:ss}  {localizedMessage}");
        _diagnosticLines.Add($"[{DateTimeOffset.Now:O}] {update.DiagnosticDetail ?? update.Message}");
        _operationLog.TopIndex = Math.Max(0, _operationLog.Items.Count - 1);
        var marker = "MAC مبنا: ";
        var position = rawMessage.IndexOf(marker, StringComparison.Ordinal);
        if (position >= 0)
        {
            var mac = rawMessage[(position + marker.Length)..].Split('؛')[0];
            _resolvedMacLabel.Text = LocalizationManager.B($"MAC مبنا: {mac}", $"Reference MAC: {mac}");
        }
        else
        {
            var macMatch = Regex.Match(rawMessage,
                @"\sبه MAC\s(?<mac>(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}|[0-9A-Fa-f]{4}(?:\.[0-9A-Fa-f]{4}){2})(?:\s|\.|$)");
            if (macMatch.Success)
            {
                var mac = macMatch.Groups["mac"].Value;
                _resolvedMacLabel.Text = LocalizationManager.B($"MAC مبنا: {mac}", $"Reference MAC: {mac}");
            }
        }
    });

    private void BeginDiagnosticReport()
    {
        _diagnosticLines.Clear();
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown";
        _diagnosticLines.Add("CiscoTopology diagnostic report");
        _diagnosticLines.Add($"GeneratedAt={DateTimeOffset.Now:O}");
        _diagnosticLines.Add($"AppVersion={version}");
        _diagnosticLines.Add($"OS={Environment.OSVersion}; Is64Bit={Environment.Is64BitProcess}");
        _diagnosticLines.Add($"Target='{_targetTextBox.Text.Trim()}'");
        _diagnosticLines.Add($"Seed={_connection.SeedIpAddress}:{_connection.SshPort}");
        _diagnosticLines.Add($"AccessibleDevices={string.Join(',', _connection.AccessibleIpAddresses)}");
        _diagnosticLines.Add($"TopologyLinks={_connection.Links.Count}");
        foreach (var link in _connection.Links)
            _diagnosticLines.Add($"LINK {link.SourceIpAddress}:{link.SourceInterface} -> {link.TargetIpAddress}");
        _diagnosticLines.Add("Credentials=REDACTED");
        _diagnosticLines.Add("--- events ---");
    }

    private void CopyDiagnosticsButtonClick(object? sender, EventArgs e)
    {
        if (_diagnosticLines.Count == 0)
        {
            MessageBox.Show(LocalizationManager.B("هنوز گزارش تشخیصی ایجاد نشده است.", "No diagnostic report has been created yet."),
                LocalizationManager.B("گزارش", "Report"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var report = new StringBuilder();
        foreach (var line in _diagnosticLines) report.AppendLine(line);
        report.AppendLine("--- visible results ---");
        foreach (DataGridViewRow row in _resultsGrid.Rows)
        {
            var values = row.Cells.Cast<DataGridViewCell>().Select(cell => cell.Value?.ToString() ?? string.Empty);
            report.AppendLine(string.Join(" | ", values));
        }
        Clipboard.SetText(report.ToString());
        _statusLabel.Text = LocalizationManager.B("گزارش تشخیصی بدون اطلاعات ورود در Clipboard کپی شد.", "The diagnostic report was copied without credentials.");
    }

    private void ResultsGridCellClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _resultsGrid.Rows.Count) return;
        var row = _resultsGrid.Rows[e.RowIndex];
        var text = string.Join('\t', row.Cells.Cast<DataGridViewCell>()
            .OrderByDescending(cell => cell.OwningColumn?.DisplayIndex ?? -1)
            .Select(cell => cell.Value?.ToString()?.Trim() ?? string.Empty));
        Clipboard.SetText(text);
        _statusLabel.Text = LocalizationManager.B("اطلاعات ردیف با جداکننده Tab در Clipboard کپی شد.", "The row was copied as tab-separated text.");
    }

    private void ResultsGridCellDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || _cancelButton.Enabled ||
            _resultsGrid.Rows[e.RowIndex].Tag is not ClientLocationResult result) return;

        var knownUplink = _connection.Links.Any(link =>
            link.SourceIpAddress.Equals(result.DeviceIpAddress, StringComparison.OrdinalIgnoreCase) &&
            InterfaceKey(link.SourceInterface) == InterfaceKey(result.InterfaceName));
        var verified = result.IsLikelyAttachment && result.ConfidenceLevel == "تأییدشده";
        var request = new PortManagementRequest(result.DeviceIpAddress, result.DeviceName, result.InterfaceName,
            _connection.SshPort, _connection.Credential, knownUplink, verified ? result.IpAddress : null,
            verified ? result.MacAddress : null);
        using var dialog = new PortManagementForm(_portManagementService, request);
        dialog.SnapshotChanged += _portObservations.Publish;
        dialog.ShowDialog(this);
    }

    private void UpdateResultRows(PortObservation observation)
    {
        var changed = false;
        foreach (DataGridViewRow row in _resultsGrid.Rows)
        {
            if (row.Tag is not ClientLocationResult result || !observation.Matches(result.DeviceIpAddress, result.InterfaceName))
                continue;
            ApplyObservation(row, result, observation);
            changed = true;
        }
        if (changed) _statusLabel.Text = LocalizationManager.T(PortObservation.RecheckEvidence);
    }

    private static void ApplyObservation(DataGridViewRow row, ClientLocationResult result, PortObservation observation)
    {
        var updated = observation.Apply(result);
        row.Tag = updated;
        row.Cells["Mode"].Value = LocalizationManager.T(updated.InterfaceMode);
        row.Cells["Vlan"].Value = string.Empty;
        row.Cells["Detection"].Value = LocalizationManager.T(PortObservation.Unverified);
        row.Cells["Confidence"].Value = TranslateConfidence(updated.ConfidenceLevel);
        row.Cells["Evidence"].Value = TranslateEvidence(updated.Evidence);
        var state = LocalizationManager.T(observation.LinkLabel);
        row.Cells["PortState"].Value = observation.AccessVlan is { } vlan
            ? $"{state}; {string.Format(LocalizationManager.T("VLAN دسترسی: {0}"), vlan)}"
            : state;
        row.DefaultCellStyle.BackColor = Color.Empty;
    }

    private void RefreshDevicesGrid()
    {
        _devicesGrid.Rows.Clear();
        foreach (var device in _connection.Devices
                     .OrderByDescending(x => x.IsAccessible)
                     .ThenBy(x => IpSortKey(x.IpAddress), StringComparer.Ordinal))
        {
            var row = _devicesGrid.Rows.Add(device.Name, device.IpAddress, TranslateDeviceStatus(device.Status),
                device.IsAccessible ? LocalizeDeviceDetails(device.DeviceDetails) : LocalizationManager.T(device.ErrorMessage ?? string.Empty));
            if (!device.IsAccessible) _devicesGrid.Rows[row].DefaultCellStyle.ForeColor = Color.Firebrick;
        }
    }

    private static string LocalizeDeviceDetails(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || LocalizationManager.Current.Code != "fa") return value ?? string.Empty;
        return value.Replace("Model:", "مدل:", StringComparison.Ordinal)
            .Replace("Serial:", "سریال:", StringComparison.Ordinal);
    }

    private static string IpSortKey(string ipAddress) => IPAddress.TryParse(ipAddress, out var parsed)
        ? string.Join('.', parsed.GetAddressBytes().Select(x => x.ToString("D3")))
        : ipAddress;

    private void StartOperation()
    {
        _operationCancellation?.Cancel();
        _operationCancellation?.Dispose();
        _operationCancellation = new CancellationTokenSource();
        SetBusy(true);
    }

    private void EndOperation() => SetBusy(false);
    private static string TranslateMode(string mode) => mode.Contains("access", StringComparison.OrdinalIgnoreCase) ? "Access" :
        mode.Contains("trunk", StringComparison.OrdinalIgnoreCase) ? "Trunk" : mode;

    private static string TranslateConfidence(string value) => value switch
    {
        "بسیار بالا" or "Very high" => LocalizationManager.B("بسیار بالا", "Very high"),
        "بالا" or "High" => LocalizationManager.B("بالا", "High"),
        "متوسط" or "Medium" => LocalizationManager.B("متوسط", "Medium"),
        "پایین" or "Low" => LocalizationManager.B("پایین", "Low"),
        _ => LocalizationManager.T(value)
    };

    private static string TranslateEvidence(string value) => string.Join(LocalizationManager.B("؛ ", "; "), value
        .Split('؛', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(LocalizationManager.T));

    private static string InterfaceKey(string value) => value.Trim()
        .Replace("TenGigabitEthernet", "Te", StringComparison.OrdinalIgnoreCase)
        .Replace("GigabitEthernet", "Gi", StringComparison.OrdinalIgnoreCase)
        .Replace("FastEthernet", "Fa", StringComparison.OrdinalIgnoreCase)
        .Replace("Port-channel", "Po", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();

    private static string TranslateDeviceStatus(string value) => value switch
    {
        "قابل دسترسی" or "Accessible" => LocalizationManager.B("قابل دسترسی", "Accessible"),
        "خطای اتصال" or "Connection error" => LocalizationManager.B("خطای اتصال", "Connection error"),
        _ => value
    };

    private void SetBusy(bool busy)
    {
        _targetTextBox.Enabled = !busy;
        _searchButton.Enabled = !busy;
        _rediscoverButton.Enabled = !busy;
        _backButton.Enabled = !busy;
        _cancelButton.Enabled = busy;
        UseWaitCursor = busy;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _portObservations.Changed -= UpdateResultRows;
            _operationCancellation?.Cancel();
            _operationCancellation?.Dispose();
            _operationCancellation = null;
        }
        base.Dispose(disposing);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _operationCancellation?.Cancel();
        base.OnFormClosing(e);
    }
}
