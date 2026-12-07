using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using CiscoTopology.Application;

namespace CiscoTopology.WinForms;

internal sealed class PortManagementForm : BrandedForm
{
    private static readonly HttpClient RegistryClient = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly IPortManagementService _service;
    private readonly PortManagementRequest _request;
    private readonly Label _header = new() { Dock = DockStyle.Top, Height = 58, TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _summary = new() { Dock = DockStyle.Top, Height = 40, TextAlign = ContentAlignment.MiddleCenter };
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly TextBox _information = RawBox();
    private readonly TextBox _diagnosticOutput = RawBox();
    private readonly TextBox _securityOutput = RawBox();
    private readonly TextBox _cliPreview = RawBox();
    private readonly TextBox _cliInput = new() { Dock = DockStyle.Top, Multiline = true, Height = 90, Font = new Font("Consolas", 9F), RightToLeft = RightToLeft.No };
    private readonly TextBox _cliOutput = RawBox();
    private readonly DataGridView _portsGrid = new();
    private readonly Label _portsTarget = new() { AutoSize = true, Padding = new Padding(6, 8, 6, 0) };
    private readonly Label _manufacturer = new() { AutoSize = true, Padding = new Padding(6, 8, 6, 0) };
    private readonly ProgressBar _portsProgress = new() { Width = 180, Height = 24, Maximum = 65535 };
    private readonly Button _scanPorts = new() { AutoSize = true, MinimumSize = new Size(110, 32) };
    private readonly Button _cancelPorts = new() { AutoSize = true, MinimumSize = new Size(90, 32), Enabled = false };
    private CancellationTokenSource? _portScanCancellation;
    private readonly TextBox _description = new() { Dock = DockStyle.Fill };
    private readonly CheckBox _enabled = new() { AutoSize = true };
    private readonly ComboBox _mode = Choice("Access", "Trunk", "Routed");
    private readonly ComboBox _accessVlan = VlanChoice();
    private readonly ComboBox _voiceVlan = VlanChoice();
    private readonly ComboBox _nativeVlan = VlanChoice();
    private readonly TextBox _allowedVlans = new() { Dock = DockStyle.Fill };
    private readonly ComboBox _speed = Choice("auto", "10", "100", "1000", "10000");
    private readonly ComboBox _duplex = Choice("auto", "full", "half");
    private readonly ComboBox _poe = Choice("Auto / Enabled", "Never / Disabled");
    private readonly CheckBox _portFast = new() { AutoSize = true };
    private readonly CheckBox _bpduGuard = new() { AutoSize = true };
    private readonly CheckBox _autoRecovery = new() { AutoSize = true };
    private readonly Button _apply = new() { AutoSize = true, MinimumSize = new Size(120, 34) };
    private readonly Button _rollback = new() { AutoSize = true, MinimumSize = new Size(110, 34), Enabled = false };
    private readonly Button _save = new() { AutoSize = true, MinimumSize = new Size(150, 34) };
    private readonly Button _cableTest = new() { AutoSize = true, MinimumSize = new Size(120, 34) };
    private readonly Button _restartPoe = new() { AutoSize = true, MinimumSize = new Size(120, 34) };
    private PortSnapshot? _snapshot;
    private Dictionary<string, string> _original = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyCollection<string> _rollbackCommands = [];
    private bool _runningConfigChanged;
    private bool _closingConfirmed;
    private bool _originalAutoRecoveryEnabled;
    private int _autoRecoveryIntervalSeconds = 30;
    private bool? _rollbackAutoRecoveryState;
    private bool _populatingConfiguration;
    private bool _configurationEditedByUser;
    private bool _skipApplyPromptUntilEdited;

    public event Action<PortSnapshot>? SnapshotChanged;

    public PortManagementForm(IPortManagementService service, PortManagementRequest request)
    {
        _service = service;
        _request = request;
        Text = LocalizationManager.B("مدیریت پورت", "Port management");
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(940, 700);
        MinimumSize = new Size(780, 620);
        ShowInTaskbar = false;
        RightToLeft = LocalizationManager.Current.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No;
        RightToLeftLayout = LocalizationManager.Current.IsRightToLeft;
        BuildUi();
        _tabs.SelectedIndex = 0;
        _mode.SelectedIndexChanged += (_, _) => UpdateConfigurationDependencies();
        TrackConfigurationEdits();
        Shown += async (_, _) => await LoadSnapshotAsync();
        FormClosing += PortManagementFormClosing;
    }

    private void BuildUi()
    {
        _header.Font = new Font(Font, FontStyle.Bold);
        _header.Text = $"{_request.SwitchName} ({_request.SwitchIpAddress}) — {_request.InterfaceName}";
        Controls.Add(_tabs);
        Controls.Add(_summary);
        Controls.Add(_header);
        _tabs.TabPages.Add(BuildConfigurationTab());
        _tabs.TabPages.Add(BuildInformationTab());
        _tabs.TabPages.Add(BuildDiagnosticsTab());
        _tabs.TabPages.Add(BuildPortsTab());
        _tabs.TabPages.Add(BuildSecurityTab());
        _tabs.TabPages.Add(BuildCliTab());
    }

    private TabPage BuildInformationTab()
    {
        var tab = new TabPage(LocalizationManager.B("اطلاعات", "Information"));
        var copy = CopyButton(_information);
        copy.Dock = DockStyle.Bottom;
        tab.Controls.Add(_information);
        tab.Controls.Add(copy);
        return tab;
    }

    private TabPage BuildConfigurationTab()
    {
        var tab = new TabPage(LocalizationManager.B("تنظیمات", "Configuration"));
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 4, RowCount = 7 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        Add(root, 0, LocalizationManager.B("شرح", "Description"), _description, true);
        _enabled.Text = LocalizationManager.B("فعال", "Enabled");
        Add(root, 1, LocalizationManager.B("وضعیت مدیریتی", "Administrative status"), _enabled, true);
        Add(root, 2, LocalizationManager.B("حالت پورت", "Port mode"), _mode,
            LocalizationManager.B("Access VLAN", "Access VLAN"), _accessVlan);
        Add(root, 3, LocalizationManager.B("Voice VLAN", "Voice VLAN"), _voiceVlan,
            LocalizationManager.B("Native VLAN", "Native VLAN"), _nativeVlan);
        Add(root, 4, LocalizationManager.B("VLANهای مجاز", "Allowed VLANs"), _allowedVlans, true);
        Add(root, 5, LocalizationManager.B("سرعت", "Speed"), _speed,
            LocalizationManager.B("Duplex", "Duplex"), _duplex);
        var extras = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = false, Height = 34, WrapContents = false,
            FlowDirection = LocalizationManager.Current.IsRightToLeft
                ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Padding = new Padding(0, 3, 0, 0)
        };
        _portFast.Text = "PortFast";
        _bpduGuard.Text = "BPDU Guard";
        UpdateAutoRecoveryLabel();
        var poeLabel = new Label
        {
            Text = LocalizationManager.B("PoE:", "PoE:"), AutoSize = true, Margin = new Padding(3, 7, 3, 3)
        };
        extras.Controls.AddRange([poeLabel, _poe, _portFast, _bpduGuard, _autoRecovery]);
        foreach (Control control in extras.Controls)
            if (control != poeLabel) control.Margin = new Padding(3, 3, 3, 3);
        root.Controls.Add(extras, 1, 6);
        root.SetColumnSpan(extras, 3);
        var actions = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 88, ColumnCount = 4, RowCount = 2, Padding = new Padding(4) };
        for (var index = 0; index < 4; index++) actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        actions.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        actions.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        var preview = Button(LocalizationManager.B("بازبینی تغییرات", "Review changes"), (_, _) => PreviewChanges());
        var restart = Button(LocalizationManager.B("راه‌اندازی مجدد پورت", "Restart port"), async (_, _) => await RestartPortAsync());
        var shut = Button("Shutdown", async (_, _) => await SetAdministrativeStateAsync(false));
        var noShut = Button("No shutdown", async (_, _) => await SetAdministrativeStateAsync(true));
        _restartPoe.Text = LocalizationManager.B("راه‌اندازی مجدد PoE", "Restart PoE");
        _restartPoe.Click += async (_, _) => await RestartPoeAsync();
        _apply.Text = LocalizationManager.B("اعمال تغییرات", "Apply changes");
        _apply.Click += async (_, _) => await ApplyChangesAsync();
        _rollback.Text = LocalizationManager.B("بازگردانی", "Rollback");
        _rollback.Click += async (_, _) => await RollbackAsync();
        _save.Text = LocalizationManager.B("ذخیره در Startup Config", "Save to Startup Config");
        _save.Click += async (_, _) => await SaveAsync();
        var operationButtons = new Control[] { shut, noShut, restart, _restartPoe, preview, _apply, _rollback, _save };
        for (var index = 0; index < operationButtons.Length; index++)
        {
            var control = operationButtons[index];
            control.Dock = DockStyle.Fill;
            control.Margin = new Padding(4, 2, 4, 2);
            actions.Controls.Add(control, index % 4, index / 4);
        }
        tab.Controls.Add(root);
        tab.Controls.Add(actions);
        return tab;
    }

    private TabPage BuildDiagnosticsTab()
    {
        var tab = new TabPage(LocalizationManager.B("عیب‌یابی", "Diagnostics"));
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 82, AutoScroll = true };
        _cableTest.Text = LocalizationManager.B("تست کابل (TDR)", "Cable test (TDR)");
        _cableTest.Click += async (_, _) => await RunDiagnosticAsync("CableTest", true);
        buttons.Controls.AddRange([
            DiagnosticButton(LocalizationManager.B("جزئیات Interface", "Interface details"), "InterfaceDetails", false),
            DiagnosticButton(LocalizationManager.B("دستگاه‌های متصل", "Connected devices"), "ConnectedDevices", false),
            _cableTest,
            DiagnosticButton(LocalizationManager.B("صفر کردن Counters", "Clear counters"), "ClearCounters", true),
            DiagnosticButton(LocalizationManager.B("رخدادهای پورت", "Port logs"), "PortLogs", false)]);
        buttons.Controls.Add(DiagnosticButton(LocalizationManager.B("Errdisable recovery", "Errdisable recovery"),
            "ErrdisableRecovery", false));
        tab.Controls.Add(_diagnosticOutput);
        tab.Controls.Add(buttons);
        var copy = CopyButton(_diagnosticOutput); copy.Dock = DockStyle.Bottom; tab.Controls.Add(copy);
        return tab;
    }

    private TabPage BuildSecurityTab()
    {
        var tab = new TabPage(LocalizationManager.B("امنیت", "Security"));
        var run = Button(LocalizationManager.B("بازخوانی امنیت پورت", "Review port security"),
            async (_, _) => await RunDiagnosticAsync("Security", false));
        run.Dock = DockStyle.Top;
        tab.Controls.Add(_securityOutput);
        tab.Controls.Add(run);
        var copy = CopyButton(_securityOutput); copy.Dock = DockStyle.Bottom; tab.Controls.Add(copy);
        return tab;
    }

    private TabPage BuildPortsTab()
    {
        var tab = new TabPage(LocalizationManager.B("پورت‌ها", "Ports"));
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, WrapContents = false };
        _portsTarget.Text = string.IsNullOrWhiteSpace(_request.ClientIpAddress)
            ? LocalizationManager.B("IP دستگاه متصل مشخص نیست.", "The connected device IP is unknown.")
            : $"IP: {_request.ClientIpAddress}";
        _manufacturer.Text = LocalizationManager.B("سازنده: نامشخص", "Manufacturer: Unknown");
        _scanPorts.Text = LocalizationManager.B("اسکن همه پورت‌ها", "Scan all ports");
        _cancelPorts.Text = LocalizationManager.B("لغو", "Cancel");
        _scanPorts.Enabled = IPAddress.TryParse(_request.ClientIpAddress, out _);
        _scanPorts.Click += async (_, _) => await ScanClientPortsAsync();
        _cancelPorts.Click += (_, _) => _portScanCancellation?.Cancel();
        toolbar.Controls.AddRange([_portsTarget, _manufacturer, _scanPorts, _cancelPorts, _portsProgress]);
        foreach (Control control in toolbar.Controls) control.Margin = new Padding(5);
        _portsGrid.Dock = DockStyle.Fill;
        _portsGrid.ReadOnly = true;
        _portsGrid.AllowUserToAddRows = false;
        _portsGrid.AllowUserToDeleteRows = false;
        _portsGrid.RowHeadersVisible = false;
        _portsGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _portsGrid.Columns.Add("Port", LocalizationManager.B("پورت", "Port"));
        _portsGrid.Columns.Add("Service", LocalizationManager.B("سرویس", "Service"));
        _portsGrid.Columns.Add("Description", LocalizationManager.B("کاربرد", "Purpose"));
        _portsGrid.Columns.Add("Details", LocalizationManager.B("جزئیات", "Details"));
        tab.Controls.Add(_portsGrid);
        tab.Controls.Add(toolbar);
        return tab;
    }

    private TabPage BuildCliTab()
    {
        var tab = new TabPage("CLI");
        var inner = new TabControl { Dock = DockStyle.Fill };
        var previewTab = new TabPage(LocalizationManager.B("پیش‌نمایش تغییرات", "Changes preview"));
        var copy = CopyButton(_cliPreview); copy.Dock = DockStyle.Bottom;
        previewTab.Controls.Add(_cliPreview); previewTab.Controls.Add(copy);
        var consoleTab = new TabPage(LocalizationManager.B("کنسول مستقیم", "Direct console"));
        _cliInput.PlaceholderText = LocalizationManager.B("هر فرمان را در یک خط وارد کنید...", "Enter one command per line...");
        var run = Button(LocalizationManager.B("اجرای فرمان‌ها", "Run commands"), async (_, _) => await RunCliAsync());
        var consoleActions = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 45 };
        consoleActions.Controls.Add(run); consoleActions.Controls.Add(CopyButton(_cliOutput));
        consoleTab.Controls.Add(_cliOutput); consoleTab.Controls.Add(consoleActions); consoleTab.Controls.Add(_cliInput);
        inner.TabPages.Add(previewTab); inner.TabPages.Add(consoleTab); tab.Controls.Add(inner);
        return tab;
    }

    private async Task LoadSnapshotAsync()
    {
        SetBusy(true, LocalizationManager.B("در حال خواندن کامل اطلاعات پورت...", "Loading complete port information..."));
        try
        {
            _snapshot = await _service.LoadAsync(_request);
            Populate(_snapshot);
            var recovery = await _service.LoadErrdisableRecoveryAsync(_request);
            _autoRecoveryIntervalSeconds = recovery.MinimumIntervalSeconds;
            UpdateAutoRecoveryLabel();
            SetAutoRecoveryState(recovery.Enabled);
            _configurationEditedByUser = false;
        }
        catch (Exception ex)
        {
            RemoteErrorReporter.Capture(ex, "PortManagement", "Error");
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
        finally { SetBusy(false, string.Empty); }
    }

    private void Populate(PortSnapshot value)
    {
        _summary.Text = $"{value.Hostname} | {value.ModelAndIos} | MACs: {value.ConnectedMacCount} | " +
                        (value.IsEtherChannelMember ? "EtherChannel" : value.IsTrunk ? "Trunk" : "Access");
        _information.Text = Sections(("Interface", value.InterfaceStatus), ("Running config", value.RunningConfig),
            ("Switchport", value.Switchport), ("MAC table", value.MacTable), ("CDP", value.Cdp), ("LLDP", value.Lldp),
            ("PoE", value.PowerInline), ("Errors", value.CounterErrors), ("STP", value.SpanningTree),
            ("Port security", value.PortSecurity), ("Logs", value.Logs), ("EtherChannel", value.EtherChannel));
        _securityOutput.Text = Sections(("Port security", value.PortSecurity), ("STP", value.SpanningTree));
        _original = ParseSettings(value);
        PopulateVlanChoices(value.DefinedVlans ?? [], _original);
        SetControls(_original);
        _mode.Enabled = _accessVlan.Enabled = _voiceVlan.Enabled = _nativeVlan.Enabled =
            _allowedVlans.Enabled = value.SupportsSwitchport;
        _poe.Enabled = value.SupportsPoe;
        _restartPoe.Enabled = value.SupportsPoe;
        _cableTest.Enabled = value.SupportsCableDiagnostics;
        _autoRecovery.Enabled = true;
        UpdateConfigurationDependencies();
        UpdatePreview();
    }

    private void UpdateConfigurationDependencies()
    {
        var switchport = _snapshot?.SupportsSwitchport == true;
        var access = switchport && _mode.Text.Equals("Access", StringComparison.OrdinalIgnoreCase);
        var trunk = switchport && _mode.Text.Equals("Trunk", StringComparison.OrdinalIgnoreCase);
        _accessVlan.Enabled = access;
        _voiceVlan.Enabled = access;
        _nativeVlan.Enabled = trunk;
        _allowedVlans.Enabled = trunk;
        _portFast.Enabled = access;
        _bpduGuard.Enabled = access;
    }

    private Dictionary<string, string> ParseSettings(PortSnapshot value)
    {
        string Match(string input, string pattern, string fallback = "") =>
            Regex.Match(input, pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline) is { Success: true } match
                ? match.Groups[1].Value.Trim() : fallback;
        var mode = Match(value.Switchport, @"^Operational Mode:\s*(.+)$", value.IsTrunk ? "trunk" : "access");
        if (mode.Contains("access", StringComparison.OrdinalIgnoreCase)) mode = "access";
        else if (mode.Contains("trunk", StringComparison.OrdinalIgnoreCase)) mode = "trunk";
        return new(StringComparer.OrdinalIgnoreCase)
        {
            ["description"] = Match(value.RunningConfig, @"^\s*description\s+(.+)$"),
            ["enabled"] = Regex.IsMatch(value.RunningConfig, @"(?m)^\s*shutdown\s*$") ? "false" : "true",
            ["mode"] = mode,
            ["access"] = Match(value.Switchport, @"^Access Mode VLAN:\s*(\d+)", "1"),
            ["voice"] = Match(value.Switchport, @"^Voice VLAN:\s*([^\s(]+)", "none"),
            ["native"] = Match(value.Switchport, @"^Trunking Native Mode VLAN:\s*(\d+)", "1"),
            ["allowed"] = Match(value.Switchport, @"^Trunking VLANs Enabled:\s*(.+)$", "ALL"),
            ["speed"] = "auto", ["duplex"] = "auto",
            ["poe"] = value.PowerInline.Contains(" never ", StringComparison.OrdinalIgnoreCase) ? "never" : "auto",
            ["portfast"] = value.RunningConfig.Contains("spanning-tree portfast", StringComparison.OrdinalIgnoreCase) ? "true" : "false",
            ["bpdu"] = value.RunningConfig.Contains("spanning-tree bpduguard enable", StringComparison.OrdinalIgnoreCase) ? "true" : "false"
        };
    }

    private void SetControls(IReadOnlyDictionary<string, string> values)
    {
        _populatingConfiguration = true;
        try
        {
            _description.Text = values["description"];
            _enabled.Checked = values["enabled"] == "true";
            Select(_mode, values["mode"]);
            SelectExact(_accessVlan, values["access"]);
            SelectExact(_voiceVlan, values["voice"]);
            SelectExact(_nativeVlan, values["native"]);
            _allowedVlans.Text = values["allowed"];
            Select(_speed, values["speed"]);
            Select(_duplex, values["duplex"]);
            Select(_poe, values["poe"] == "never" ? "Never / Disabled" : "Auto / Enabled");
            _portFast.Checked = values["portfast"] == "true";
            _bpduGuard.Checked = values["bpdu"] == "true";
            _configurationEditedByUser = false;
        }
        finally { _populatingConfiguration = false; }
    }

    private void TrackConfigurationEdits()
    {
        foreach (var textBox in new[] { _description, _allowedVlans })
            textBox.TextChanged += ConfigurationEdited;
        foreach (var comboBox in new[] { _mode, _accessVlan, _voiceVlan, _nativeVlan, _speed, _duplex, _poe })
            comboBox.SelectedIndexChanged += ConfigurationEdited;
        foreach (var checkBox in new[] { _enabled, _portFast, _bpduGuard, _autoRecovery })
            checkBox.CheckedChanged += ConfigurationEdited;
    }

    private void ConfigurationEdited(object? sender, EventArgs e)
    {
        if (_populatingConfiguration) return;
        _configurationEditedByUser = true;
        _skipApplyPromptUntilEdited = false;
    }

    private void SetAutoRecoveryState(bool enabled)
    {
        _populatingConfiguration = true;
        try
        {
            _originalAutoRecoveryEnabled = enabled;
            _autoRecovery.Checked = enabled;
        }
        finally { _populatingConfiguration = false; }
    }

    private IReadOnlyList<string> BuildChanges(IReadOnlyDictionary<string, string> baseline)
    {
        ValidateInputs();
        var result = new List<string>();
        Add("description", _description.Text.Trim(), value => value.Length == 0 ? "no description" : $"description {value}");
        Add("enabled", _enabled.Checked ? "true" : "false", value => value == "true" ? "no shutdown" : "shutdown");
        if (_snapshot?.SupportsSwitchport == true)
        {
            var mode = _mode.Text.ToLowerInvariant();
            Add("mode", mode, value => value == "routed" ? "no switchport" : $"switchport mode {value}");
            if (mode == "access")
            {
                Add("access", _accessVlan.Text.Trim(), value => $"switchport access vlan {value}");
                Add("voice", _voiceVlan.Text.Trim().ToLowerInvariant(), value => value is "" or "none" ? "no switchport voice vlan" : $"switchport voice vlan {value}");
            }
            else if (mode == "trunk")
            {
                Add("native", _nativeVlan.Text.Trim(), value => $"switchport trunk native vlan {value}");
                Add("allowed", _allowedVlans.Text.Trim(), value => $"switchport trunk allowed vlan {value}");
            }
        }
        Add("speed", _speed.Text, value => $"speed {value}");
        Add("duplex", _duplex.Text, value => $"duplex {value}");
        if (_snapshot?.SupportsPoe == true)
            Add("poe", _poe.Text.StartsWith("Never", StringComparison.OrdinalIgnoreCase) ? "never" : "auto", value => $"power inline {value}");
        Add("portfast", _portFast.Checked ? "true" : "false", value => value == "true" ? "spanning-tree portfast" : "no spanning-tree portfast");
        Add("bpdu", _bpduGuard.Checked ? "true" : "false", value => value == "true" ? "spanning-tree bpduguard enable" : "no spanning-tree bpduguard enable");
        return result;

        void Add(string key, string value, Func<string, string> command)
        {
            if (!string.Equals(baseline[key].Trim(), value.Trim(), StringComparison.OrdinalIgnoreCase)) result.Add(command(value));
        }
    }

    private void ValidateInputs()
    {
        if (_description.Text.ContainsAny('\r', '\n', ';')) throw new ArgumentException(LocalizationManager.B("Description نامعتبر است.", "The description is invalid."));
        if (_snapshot?.SupportsSwitchport != true) return;
        foreach (var value in new[] { _accessVlan.Text, _nativeVlan.Text })
            if (!int.TryParse(value, out var vlan) || vlan is < 1 or > 4094) throw new ArgumentException(LocalizationManager.B("VLAN باید بین 1 و 4094 باشد.", "VLAN must be between 1 and 4094."));
        if (_voiceVlan.Text.Trim() is not ("" or "none") && (!int.TryParse(_voiceVlan.Text, out var voice) || voice is < 1 or > 4094))
            throw new ArgumentException(LocalizationManager.B("Voice VLAN نامعتبر است.", "Voice VLAN is invalid."));
        if (!Regex.IsMatch(_allowedVlans.Text.Trim(), @"^(?:ALL|none|[0-9,-]+)$", RegexOptions.IgnoreCase))
            throw new ArgumentException(LocalizationManager.B("فهرست VLANهای مجاز نامعتبر است.", "The allowed VLAN list is invalid."));
    }

    private void PreviewChanges()
    {
        try { UpdatePreview(); _tabs.SelectedIndex = 5; }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void UpdatePreview()
    {
        var commands = BuildChanges(_original);
        var globalCommands = BuildErrdisableRecoveryCommands();
        var sections = new List<string>();
        if (commands.Count > 0)
            sections.Add($"configure terminal\r\ninterface {_request.InterfaceName}\r\n  {string.Join("\r\n  ", commands)}\r\nend");
        if (globalCommands.Count > 0)
            sections.Add($"configure terminal\r\n  {string.Join("\r\n  ", globalCommands)}\r\nend");
        _cliPreview.Text = sections.Count == 0 ? LocalizationManager.B("تغییری وجود ندارد.", "No changes.") :
            string.Join("\r\n\r\n", sections);
    }

    private IReadOnlyList<string> BuildErrdisableRecoveryCommands()
    {
        if (_autoRecovery.Checked == _originalAutoRecoveryEnabled) return [];
        return _autoRecovery.Checked
            ? ["errdisable recovery cause link-flap", "errdisable recovery cause udld",
                "errdisable recovery cause storm-control", $"errdisable recovery interval {_autoRecoveryIntervalSeconds}"]
            : ["no errdisable recovery cause link-flap", "no errdisable recovery cause udld",
                "no errdisable recovery cause storm-control", "no errdisable recovery interval"];
    }

    private async Task ApplyChangesAsync()
    {
        try
        {
            var commands = BuildChanges(_original);
            var globalCommands = BuildErrdisableRecoveryCommands();
            if (commands.Count == 0 && globalCommands.Count == 0) { MessageBox.Show(this, LocalizationManager.B("تغییری وجود ندارد.", "No changes.")); return; }
            if (_snapshot?.IsManagementSensitive == true && commands.Any(IsDisruptive))
            {
                MessageBox.Show(this, LocalizationManager.B("این پورت برای مدیریت حساس تشخیص داده شد؛ تغییر قطع‌کننده مسدود شد.",
                    "This port is management-sensitive; disruptive changes were blocked."), Text, MessageBoxButtons.OK, MessageBoxIcon.Stop);
                return;
            }
            var risk = _snapshot is null
                ? (LocalizationManager.B("نامشخص", "Unknown"), (IReadOnlyList<string>)[], false)
                : PortRiskAssessment.Evaluate(_snapshot, _request.IsKnownUplink);
            var riskSummary = string.Format(LocalizationManager.B("سطح ریسک: {0}", "Risk level: {0}"), risk.Item1) +
                (risk.Item2.Count == 0 ? string.Empty : Environment.NewLine + "• " + string.Join(Environment.NewLine + "• ", risk.Item2)) +
                Environment.NewLine + Environment.NewLine;
            var warning = (_snapshot?.IsTrunk == true || _snapshot?.IsEtherChannelMember == true || _request.IsKnownUplink)
                ? LocalizationManager.B("هشدار: این پورت Trunk/Uplink/EtherChannel است و تغییر آن ممکن است ارتباط شبکه یا SSH را قطع کند.\n\n",
                    "Warning: this is a Trunk/Uplink/EtherChannel port. Changes may interrupt network or SSH connectivity.\n\n") : string.Empty;
            var oldCommands = BuildRollback(commands, _original).ToList();
            var diff = string.Join(Environment.NewLine + Environment.NewLine,
                commands.Select((command, index) => $"- {(index < oldCommands.Count ? oldCommands[index] : "(not configured)")}\n+ {command}")
                    .Concat(globalCommands.Select(command => $"+ {command}")));
            if (MessageBox.Show(this, riskSummary + warning + diff + "\n\n" + LocalizationManager.B("تغییرات اعمال شوند؟", "Apply these changes?"),
                    LocalizationManager.B("تأیید تغییرات", "Confirm changes"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            _rollbackCommands = BuildRollback(commands, _original);
            _rollbackAutoRecoveryState = globalCommands.Count > 0 ? _originalAutoRecoveryEnabled : null;
            SetBusy(true, LocalizationManager.B("در حال اعمال و بررسی مجدد...", "Applying and verifying..."));
            if (commands.Count > 0)
            {
                var result = await _service.ApplyAsync(new(_request, commands));
                _snapshot = result.VerifiedSnapshot;
                Populate(_snapshot);
                SnapshotChanged?.Invoke(_snapshot);
            }
            if (globalCommands.Count > 0)
            {
                var recovery = await _service.ConfigureErrdisableRecoveryAsync(_request, _autoRecovery.Checked);
                _autoRecoveryIntervalSeconds = recovery.MinimumIntervalSeconds;
                UpdateAutoRecoveryLabel();
                SetAutoRecoveryState(recovery.Enabled);
            }
            _rollback.Enabled = _rollbackCommands.Count > 0 || _rollbackAutoRecoveryState is not null;
            _runningConfigChanged = true;
            MessageBox.Show(this, LocalizationManager.B("تغییرات اعمال و وضعیت پورت دوباره بررسی شد.",
                "Changes were applied and the port was verified again."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) { HandleError(ex); }
        finally { SetBusy(false, string.Empty); }
    }

    private async Task RollbackAsync()
    {
        if (_rollbackCommands.Count == 0 && _rollbackAutoRecoveryState is null) return;
        var rollbackPreview = string.Join(Environment.NewLine, _rollbackCommands.Concat(
            _rollbackAutoRecoveryState is null ? [] : [$"errdisable recovery = {_rollbackAutoRecoveryState}"]));
        if (MessageBox.Show(this, rollbackPreview, LocalizationManager.B("بازگردانی تنظیمات قبلی؟", "Restore previous settings?"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        try
        {
            SetBusy(true, LocalizationManager.B("در حال بازگردانی...", "Rolling back..."));
            if (_rollbackCommands.Count > 0)
            {
                var result = await _service.ApplyAsync(new(_request, _rollbackCommands));
                _snapshot = result.VerifiedSnapshot;
                Populate(_snapshot);
                SnapshotChanged?.Invoke(_snapshot);
            }
            if (_rollbackAutoRecoveryState is bool recoveryState)
            {
                var recovery = await _service.ConfigureErrdisableRecoveryAsync(_request, recoveryState);
                _autoRecoveryIntervalSeconds = recovery.MinimumIntervalSeconds;
                UpdateAutoRecoveryLabel();
                SetAutoRecoveryState(recovery.Enabled);
            }
            _rollbackCommands = [];
            _rollbackAutoRecoveryState = null;
            _rollback.Enabled = false;
        }
        catch (Exception ex) { HandleError(ex); }
        finally { SetBusy(false, string.Empty); }
    }

    private async Task RestartPortAsync()
    {
        if (_snapshot?.IsManagementSensitive == true)
        {
            MessageBox.Show(this, LocalizationManager.B("Restart این پورت به‌دلیل حساسیت مدیریتی مسدود است.",
                "Restart is blocked because this port is management-sensitive."), Text, MessageBoxButtons.OK, MessageBoxIcon.Stop);
            return;
        }
        if (!ConfirmPortOperation(LocalizationManager.B("راه‌اندازی مجدد پورت", "Restart port"),
                LocalizationManager.B("پورت قطع و دوباره وصل می‌شود.", "The port will be shut down and enabled again."))) return;
        try
        {
            SetBusy(true, LocalizationManager.B("در حال اعمال و بررسی...", "Applying and verifying..."));
            var disabled = await _service.ApplyAsync(new(_request, ["shutdown"]));
            SnapshotChanged?.Invoke(disabled.VerifiedSnapshot);
            await Task.Delay(1500);
            var restored = await _service.ApplyAsync(new(_request, ["no shutdown"]));
            _snapshot = restored.VerifiedSnapshot;
            Populate(_snapshot);
            SnapshotChanged?.Invoke(_snapshot);
        }
        catch (Exception ex) { HandleError(ex); }
        finally { SetBusy(false, string.Empty); }
    }

    private async Task SetAdministrativeStateAsync(bool enabled)
    {
        if (!enabled && _snapshot?.IsManagementSensitive == true)
        {
            MessageBox.Show(this, LocalizationManager.B("Shutdown این پورت به‌دلیل حساسیت مدیریتی مسدود است.",
                "Shutdown is blocked because this port is management-sensitive."), Text,
                MessageBoxButtons.OK, MessageBoxIcon.Stop);
            return;
        }
        var command = enabled ? "no shutdown" : "shutdown";
        if (!ConfirmPortOperation(enabled ? "No shutdown" : "Shutdown", enabled
                ? LocalizationManager.B("پورت فعال می‌شود.", "The port will be enabled.")
                : LocalizationManager.B("پورت و دستگاه متصل قطع می‌شوند.", "The port and connected device will be disconnected."))) return;
        try
        {
            SetBusy(true, LocalizationManager.B("در حال اعمال و بررسی...", "Applying and verifying..."));
            var result = await _service.ApplyAsync(new(_request, [command]));
            _snapshot = result.VerifiedSnapshot;
            Populate(_snapshot);
            SnapshotChanged?.Invoke(_snapshot);
            _runningConfigChanged = true;
        }
        catch (Exception ex) { HandleError(ex); }
        finally { SetBusy(false, string.Empty); }
    }

    private async Task RestartPoeAsync()
    {
        if (_snapshot?.SupportsPoe != true || !ConfirmPortOperation(
                LocalizationManager.B("راه‌اندازی مجدد PoE", "Restart PoE"),
                LocalizationManager.B("برق PoE دستگاه متصل موقتاً قطع می‌شود.",
                    "PoE power to the connected device will be interrupted."))) return;
        try
        {
            SetBusy(true, LocalizationManager.B("در حال اعمال و بررسی...", "Applying and verifying..."));
            var disabled = await _service.ApplyAsync(new(_request, ["power inline never"]));
            SnapshotChanged?.Invoke(disabled.VerifiedSnapshot);
            await Task.Delay(1500);
            var restored = await _service.ApplyAsync(new(_request, ["power inline auto"]));
            _snapshot = restored.VerifiedSnapshot;
            Populate(_snapshot);
            SnapshotChanged?.Invoke(_snapshot);
        }
        catch (Exception ex) { HandleError(ex); }
        finally { SetBusy(false, string.Empty); }
    }

    private async Task ScanClientPortsAsync()
    {
        if (!IPAddress.TryParse(_request.ClientIpAddress, out var address)) return;
        _portScanCancellation?.Cancel();
        _portScanCancellation?.Dispose();
        _portScanCancellation = new CancellationTokenSource();
        var token = _portScanCancellation.Token;
        _scanPorts.Enabled = false;
        _cancelPorts.Enabled = true;
        _portsGrid.Rows.Clear();
        _portsProgress.Value = 0;
        try
        {
            var serviceTask = LoadServiceRegistryAsync(token);
            var manufacturerTask = ResolveManufacturerAsync(_request.ClientMacAddress, token);
            var openPorts = new ConcurrentBag<int>();
            var completed = 0;
            IProgress<int> progress = new Progress<int>(value => _portsProgress.Value = Math.Min(65535, value));
            await Parallel.ForEachAsync(Enumerable.Range(1, 65535), new ParallelOptions
            {
                MaxDegreeOfParallelism = 384, CancellationToken = token
            }, async (port, cancellation) =>
            {
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    timeout.CancelAfter(TimeSpan.FromMilliseconds(250));
                    await socket.ConnectAsync(address, port, timeout.Token);
                    if (socket.Connected) openPorts.Add(port);
                }
                catch (Exception ex) when (ex is SocketException or OperationCanceledException) { }
                var current = Interlocked.Increment(ref completed);
                if (current % 256 == 0 || current == 65535) progress.Report(current);
            });
            var services = await serviceTask;
            var manufacturer = await manufacturerTask;
            _manufacturer.Text = LocalizationManager.B("سازنده: ", "Manufacturer: ") +
                                 (manufacturer == "Unknown"
                                     ? LocalizationManager.B("نامشخص", "Unknown")
                                     : manufacturer);
            var ordered = openPorts.OrderBy(port => port).ToList();
            foreach (var port in ordered)
            {
                token.ThrowIfCancellationRequested();
                services.TryGetValue(port, out var service);
                var details = await ReadServiceDetailsAsync(address, port, token);
                _portsGrid.Rows.Add(port, service.Name ?? LocalizationManager.B("نامشخص", "Unknown"),
                    service.Description ?? string.Empty, details);
            }
            _portsTarget.Text = string.Format(LocalizationManager.B(
                "IP: {0} — {1} پورت TCP باز", "IP: {0} — {1} open TCP port(s)"), address, ordered.Count);
        }
        catch (OperationCanceledException)
        {
            _portsTarget.Text = LocalizationManager.B("اسکن پورت لغو شد.", "Port scan was cancelled.");
        }
        catch (Exception ex) { HandleError(ex); }
        finally
        {
            _scanPorts.Enabled = true;
            _cancelPorts.Enabled = false;
        }
    }

    private static async Task<Dictionary<int, (string? Name, string? Description)>> LoadServiceRegistryAsync(
        CancellationToken token)
    {
        var path = await GetCachedRegistryAsync("iana-services.csv",
            "https://www.iana.org/assignments/service-names-port-numbers/service-names-port-numbers.csv", token);
        var result = new Dictionary<int, (string?, string?)>();
        if (path is not null)
            foreach (var line in File.ReadLines(path).Skip(1))
            {
                var fields = ParseCsvLine(line);
                if (fields.Count < 4 || !fields[2].Equals("tcp", StringComparison.OrdinalIgnoreCase) ||
                    !int.TryParse(fields[1], out var port) || result.ContainsKey(port)) continue;
                result[port] = (fields[0], fields[3]);
            }
        foreach (var item in new[]
                 {
                     (80, "http", "World Wide Web HTTP"), (443, "https", "HTTP over TLS"),
                     (22, "ssh", "Secure Shell"), (3389, "ms-wbt-server", "Remote Desktop"),
                     (515, "printer", "Line Printer Daemon"), (631, "ipp", "Internet Printing Protocol"),
                     (902, "vmware-auth", "VMware authentication service")
                 })
            result.TryAdd(item.Item1, (item.Item2, item.Item3));
        return result;
    }

    private static async Task<string> ResolveManufacturerAsync(string? macAddress, CancellationToken token)
    {
        var prefix = new string((macAddress ?? string.Empty).Where(Uri.IsHexDigit).Take(6)
            .Select(char.ToUpperInvariant).ToArray());
        if (prefix.Length != 6) return "Unknown";
        var path = await GetCachedRegistryAsync("ieee-oui.csv", "https://standards-oui.ieee.org/oui/oui.csv", token);
        if (path is null) return "Unknown";
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            var fields = ParseCsvLine(line);
            if (fields.Count >= 3 && fields[1].Replace("-", string.Empty).Equals(prefix,
                    StringComparison.OrdinalIgnoreCase)) return fields[2];
        }
        return "Unknown";
    }

    private static async Task<string?> GetCachedRegistryAsync(string fileName, string url, CancellationToken token)
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CiscoTopology", "Registries");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        if (!File.Exists(path))
        {
            var seedPath = Path.Combine(AppContext.BaseDirectory, "Registries", fileName);
            if (File.Exists(seedPath)) File.Copy(seedPath, path, overwrite: false);
        }
        if (File.Exists(path) && File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddDays(-30)) return path;
        try
        {
            var content = await RegistryClient.GetByteArrayAsync(url, token);
            await File.WriteAllBytesAsync(path, content, token);
            return path;
        }
        catch when (File.Exists(path)) { return path; }
        catch { return null; }
    }

    private static List<string> ParseCsvLine(string line)
    {
        var fields = new List<string>();
        var value = new StringBuilder();
        var quoted = false;
        for (var index = 0; index < line.Length; index++)
        {
            var character = line[index];
            if (character == '"' && quoted && index + 1 < line.Length && line[index + 1] == '"')
            { value.Append('"'); index++; }
            else if (character == '"') quoted = !quoted;
            else if (character == ',' && !quoted) { fields.Add(value.ToString()); value.Clear(); }
            else value.Append(character);
        }
        fields.Add(value.ToString());
        return fields;
    }

    private static async Task<string> ReadServiceDetailsAsync(IPAddress address, int port, CancellationToken token)
    {
        if (port is 80 or 8080 or 8000 or 443 or 8443)
        {
            try
            {
                var scheme = port is 443 or 8443 ? "https" : "http";
                using var handler = new HttpClientHandler
                { ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator };
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) };
                using var response = await client.GetAsync($"{scheme}://{address}:{port}/", token);
                var server = response.Headers.Server.ToString();
                var body = await response.Content.ReadAsStringAsync(token);
                var title = Regex.Match(body, @"(?is)<title[^>]*>(.*?)</title>").Groups[1].Value.Trim();
                return string.Join(" | ", new[] { server, WebUtility.HtmlDecode(title) }.Where(x => !string.IsNullOrWhiteSpace(x)));
            }
            catch { }
        }
        try
        {
            using var client = new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(700));
            await client.ConnectAsync(address, port, timeout.Token);
            var buffer = new byte[512];
            var count = await client.GetStream().ReadAsync(buffer, timeout.Token);
            return Regex.Replace(Encoding.ASCII.GetString(buffer, 0, count), @"\s+", " ").Trim();
        }
        catch { return string.Empty; }
    }

    private async Task SaveAsync()
    {
        if (MessageBox.Show(this, LocalizationManager.B("تنظیمات جاری در Startup Config ذخیره شود؟", "Save running configuration to Startup Config?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            await _service.SaveConfigurationAsync(_request);
            _runningConfigChanged = false;
            _skipApplyPromptUntilEdited = !_configurationEditedByUser;
            MessageBox.Show(this, LocalizationManager.B("تنظیمات ذخیره شد.", "Configuration was saved."));
        }
        catch (Exception ex) { HandleError(ex); }
    }

    private Button DiagnosticButton(string text, string action, bool disruptive) =>
        Button(text, async (_, _) => await RunDiagnosticAsync(action, disruptive));

    private async Task RunDiagnosticAsync(string action, bool disruptive)
    {
        if (disruptive && !ConfirmDisruption(LocalizationManager.B("این عملیات ممکن است ارتباط دستگاه را موقتاً مختل کند.", "This operation may temporarily disrupt the connected device."))) return;
        try
        {
            SetBusy(true, LocalizationManager.B("در حال اجرای عیب‌یابی...", "Running diagnostics..."));
            _diagnosticOutput.Text = await _service.RunDiagnosticAsync(_request, action);
            _tabs.SelectedIndex = 2;
        }
        catch (Exception ex) { HandleError(ex); }
        finally { SetBusy(false, string.Empty); }
    }

    private async Task RunCliAsync()
    {
        var commands = _cliInput.Lines.Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        if (commands.Count == 0) return;
        if (MessageBox.Show(this, LocalizationManager.B("فرمان‌ها مستقیماً با سطح Enable اجرا می‌شوند. ادامه می‌دهید؟",
                "Commands run directly with enable privileges. Continue?"), Text, MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes) return;
        try
        {
            SetBusy(true, LocalizationManager.B("در حال اجرای CLI...", "Running CLI..."));
            _cliOutput.Text = await _service.ExecuteCliAsync(_request, commands);
            if (commands.Any(x => x.Contains("config", StringComparison.OrdinalIgnoreCase) ||
                                  x is "shutdown" or "no shutdown" or "write memory" or "wr"))
                _runningConfigChanged = !commands.Any(x => x is "write memory" or "wr");
        }
        catch (Exception ex) { HandleError(ex); }
        finally { SetBusy(false, string.Empty); }
    }

    private void PortManagementFormClosing(object? sender, FormClosingEventArgs e)
    {
        _portScanCancellation?.Cancel();
        if (_closingConfirmed) return;
        IReadOnlyList<string> pending;
        if (_skipApplyPromptUntilEdited) pending = [];
        else try { pending = BuildChanges(_original); }
        catch { pending = []; }
        var pendingRecovery = !_skipApplyPromptUntilEdited && _autoRecovery.Checked != _originalAutoRecoveryEnabled;
        if (pending.Count > 0 || pendingRecovery)
        {
            var answer = MessageBox.Show(this, LocalizationManager.B("تغییرات فرم اعمال نشده‌اند. برای اعمال آن‌ها Yes و برای خروج بدون اعمال No را بزنید.",
                "Form changes have not been applied. Choose Yes to apply or No to close without applying."),
                Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (answer == DialogResult.Cancel) { e.Cancel = true; return; }
            if (answer == DialogResult.Yes)
            {
                try
                {
                    if (pending.Count > 0)
                    {
                        var result = _service.ApplyAsync(new(_request, pending)).GetAwaiter().GetResult();
                        SnapshotChanged?.Invoke(result.VerifiedSnapshot);
                    }
                    if (pendingRecovery) _service.ConfigureErrdisableRecoveryAsync(_request, _autoRecovery.Checked).GetAwaiter().GetResult();
                    _runningConfigChanged = true;
                }
                catch (Exception ex) { HandleError(ex); e.Cancel = true; return; }
            }
        }
        if (_runningConfigChanged && MessageBox.Show(this, LocalizationManager.B("تغییرات Running Config در Startup Config ذخیره شوند؟",
                "Save the Running Config changes to Startup Config?"), Text, MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) == DialogResult.Yes)
        {
            try { _service.SaveConfigurationAsync(_request).GetAwaiter().GetResult(); }
            catch (Exception ex) { HandleError(ex); e.Cancel = true; return; }
        }
        _closingConfirmed = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _portScanCancellation?.Cancel();
            _portScanCancellation?.Dispose();
        }
        base.Dispose(disposing);
    }

    private static IReadOnlyCollection<string> BuildRollback(IEnumerable<string> commands, IReadOnlyDictionary<string, string> old)
    {
        var result = new List<string>();
        foreach (var command in commands)
        {
            if (command.StartsWith("description ") || command == "no description") result.Add(old["description"].Length == 0 ? "no description" : "description " + old["description"]);
            else if (command is "shutdown" or "no shutdown") result.Add(old["enabled"] == "true" ? "no shutdown" : "shutdown");
            else if (command.StartsWith("switchport mode ") || command == "no switchport")
                result.Add(old["mode"] == "routed" ? "no switchport" : "switchport mode " + old["mode"]);
            else if (command.StartsWith("switchport access vlan ")) result.Add("switchport access vlan " + old["access"]);
            else if (command.StartsWith("switchport voice vlan ") || command == "no switchport voice vlan") result.Add(old["voice"] is "" or "none" ? "no switchport voice vlan" : "switchport voice vlan " + old["voice"]);
            else if (command.StartsWith("switchport trunk native vlan ")) result.Add("switchport trunk native vlan " + old["native"]);
            else if (command.StartsWith("switchport trunk allowed vlan ")) result.Add("switchport trunk allowed vlan " + old["allowed"]);
            else if (command.StartsWith("speed ")) result.Add("speed " + old["speed"]);
            else if (command.StartsWith("duplex ")) result.Add("duplex " + old["duplex"]);
            else if (command.StartsWith("power inline ")) result.Add("power inline " + old["poe"]);
            else if (command.Contains("portfast")) result.Add(old["portfast"] == "true" ? "spanning-tree portfast" : "no spanning-tree portfast");
            else if (command.Contains("bpduguard")) result.Add(old["bpdu"] == "true" ? "spanning-tree bpduguard enable" : "no spanning-tree bpduguard enable");
        }
        return result;
    }

    private static bool IsDisruptive(string command) => command == "shutdown" || command.StartsWith("switchport ") || command.StartsWith("power inline never");
    private void UpdateAutoRecoveryLabel() => _autoRecovery.Text = string.Format(
        LocalizationManager.B("Cisco errdisable recovery ({0} ثانیه)", "Cisco errdisable recovery ({0} seconds)"),
        _autoRecoveryIntervalSeconds);
    private bool ConfirmPortOperation(string operation, string message) => MessageBox.Show(this,
        $"{operation}\n\n{message}\n\n" + LocalizationManager.B("آیا مطمئن هستید؟", "Are you sure?"),
        LocalizationManager.B("تأیید عملیات", "Confirm operation"), MessageBoxButtons.YesNo,
        MessageBoxIcon.Warning) == DialogResult.Yes;
    private bool ConfirmDisruption(string message) => MessageBox.Show(this, message + "\n\n" + LocalizationManager.B("ادامه می‌دهید؟", "Continue?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
    private void HandleError(Exception ex) { RemoteErrorReporter.Capture(ex, "PortManagement", "Error"); MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    private void SetBusy(bool busy, string status) { UseWaitCursor = busy; _tabs.Enabled = !busy; _summary.Text = status.Length == 0 && _snapshot is not null ? _summary.Text : status; }
    private static string Sections(params (string Name, string Value)[] values) => string.Join("\r\n\r\n", values.Select(x => $"===== {x.Name} =====\r\n{x.Value}"));
    private static TextBox RawBox() => new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, Font = new Font("Consolas", 9F), RightToLeft = RightToLeft.No };
    private static Button CopyButton(TextBox source) => Button(LocalizationManager.B("کپی خروجی", "Copy output"), (_, _) =>
    {
        if (source.TextLength > 0) Clipboard.SetText(source.Text);
    });
    private static ComboBox Choice(params string[] values) { var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill }; box.Items.AddRange(values); box.SelectedIndex = 0; return box; }
    private static ComboBox VlanChoice() => new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill,
        IntegralHeight = false, DropDownHeight = 240
    };
    private void PopulateVlanChoices(IReadOnlyCollection<int> definedVlans,
        IReadOnlyDictionary<string, string> current)
    {
        var vlans = definedVlans.Where(vlan => vlan is >= 1 and <= 4094).ToHashSet();
        foreach (var key in new[] { "access", "voice", "native" })
            if (int.TryParse(current[key], out var configuredVlan) && configuredVlan is >= 1 and <= 4094)
                vlans.Add(configuredVlan);
        var values = vlans.OrderBy(vlan => vlan).Select(vlan => vlan.ToString()).Cast<object>().ToArray();
        foreach (var combo in new[] { _accessVlan, _nativeVlan })
        {
            combo.BeginUpdate();
            combo.Items.Clear();
            combo.Items.AddRange(values);
            combo.EndUpdate();
        }
        _voiceVlan.BeginUpdate();
        _voiceVlan.Items.Clear();
        _voiceVlan.Items.Add("none");
        _voiceVlan.Items.AddRange(values);
        _voiceVlan.EndUpdate();
    }
    private static Button Button(string text, EventHandler click) { var button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(120, 34), Margin = new Padding(5) }; button.Click += click; return button; }
    private static void Select(ComboBox box, string value) { var index = box.Items.Cast<object>().Select(x => x.ToString()).ToList().FindIndex(x => x?.Contains(value, StringComparison.OrdinalIgnoreCase) == true); box.SelectedIndex = index < 0 ? 0 : index; }
    private static void SelectExact(ComboBox box, string value)
    {
        var index = box.Items.Cast<object>().Select(item => item.ToString()).ToList()
            .FindIndex(item => string.Equals(item, value, StringComparison.OrdinalIgnoreCase));
        box.SelectedIndex = index;
    }
    private static void Add(TableLayoutPanel panel, int row, string label, Control control, bool span)
    {
        panel.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        panel.Controls.Add(control, 1, row);
        if (span) panel.SetColumnSpan(control, 3);
    }
    private static void Add(TableLayoutPanel panel, int row, string label1, Control control1, string label2, Control control2)
    {
        Add(panel, row, label1, control1, false);
        panel.Controls.Add(new Label { Text = label2, AutoSize = true, Anchor = AnchorStyles.Left }, 2, row);
        panel.Controls.Add(control2, 3, row);
    }
}

internal static class StringExtensions
{
    public static bool ContainsAny(this string value, params char[] characters) => value.IndexOfAny(characters) >= 0;
}
