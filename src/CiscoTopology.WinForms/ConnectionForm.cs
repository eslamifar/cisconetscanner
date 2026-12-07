using System.Net;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using CiscoTopology.Application;

namespace CiscoTopology.WinForms;

public sealed class ConnectionForm : BrandedForm
{
    private readonly TabControl _mainTabs = new()
    {
        Dock = DockStyle.Fill,
        RightToLeft = RightToLeft.Yes,
        RightToLeftLayout = true
    };
    private readonly TabPage _loginTab = new("اطلاعات ورود");
    private readonly TabPage _devicesTab = new("تجهیزات کشف‌شده");
    private readonly TabControl _devicesSubTabs = new() { Dock = DockStyle.Fill, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true };
    private readonly TabPage _deviceInformationTab = new("اطلاعات");
    private readonly TabPage _topologyTab = new("توپولوژی");
    private readonly TopologyMapControl _topologyMap = new();
    private readonly TabPage _searchTab = new("جست‌وجوی نام / IP / MAC");
    private readonly TabPage _networkScanTab = new("اسکن شبکه");
    private readonly TabPage _aboutTab = new("درباره برنامه");
    private readonly ToolStrip _toolbar = new() { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top };
    private readonly ToolStripLabel _languageLabel = new("زبان");
    private readonly ToolStripComboBox _languageCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 115 };
    private readonly ToolStripButton _lockButton = new();
    private readonly ToolStripButton _trayButton = new();
    private readonly ToolStripButton _quitButton = new();
    private readonly ToolStripLabel _lockTraySeparator = new("|");
    private readonly ToolStripLabel _trayQuitSeparator = new("|");
    private readonly NotifyIcon _trayIcon = new();
    private readonly ContextMenuStrip _trayMenu = new();
    private readonly ToolStripMenuItem _trayShowItem = new();
    private readonly ToolStripMenuItem _trayLockItem = new();
    private readonly ToolStripMenuItem _trayExitItem = new();
    private readonly Button _passcodeButton = new() { AutoSize = true, MinimumSize = new Size(180, 36), Anchor = AnchorStyles.None };
    private readonly Button _aboutUpdateButton = new()
    {
        Text = "بررسی بروزرسانی", AutoSize = true, MinimumSize = new Size(180, 36), Anchor = AnchorStyles.None
    };
    private readonly Button _openLogsButton = new()
    {
        Text = "باز کردن پوشه لاگ‌ها", AutoSize = true, MinimumSize = new Size(180, 36), Anchor = AnchorStyles.None
    };
    private readonly CheckBox _remoteErrorReportingCheckBox = new()
    {
        Text = "ارسال خودکار گزارش خطای محافظت‌شده", AutoSize = true, Anchor = AnchorStyles.None
    };
    private readonly Button _configureErrorReportingButton = new()
    {
        Text = "تنظیم اتصال گزارش خطا", AutoSize = true, MinimumSize = new Size(180, 36),
        Anchor = AnchorStyles.None
    };
    private readonly Label _remoteErrorReportingStatusLabel = new()
    {
        AutoSize = true, ForeColor = Color.DimGray, Anchor = AnchorStyles.None
    };
    private readonly IClientLocator _clientLocator;
    private readonly INetworkScanService _networkScanService;
    private readonly IPortManagementService _portManagementService;
    private readonly IDeviceCredentialStore _credentialStore;
    private readonly IConnectionProfileStore _connectionProfileStore;
    private readonly TextBox _ipAddressTextBox = new() { PlaceholderText = "برای مثال 192.168.1.10" };
    private readonly NumericUpDown _portInput = new() { Minimum = 1, Maximum = 65535, Value = 22 };
    private readonly TextBox _usernameTextBox = new();
    private readonly TextBox _passwordTextBox = new() { UseSystemPasswordChar = true };
    private readonly TextBox _enablePasswordTextBox = new() { UseSystemPasswordChar = true };
    private readonly CheckBox _discoverNeighborsCheckBox = new()
    {
        Text = "کشف همه تجهیزات Cisco با CDP (اجباری)", Checked = true,
        AutoCheck = false, TabStop = false, AutoSize = true
    };
    private readonly CheckBox _skipAlternativeCredentialsCheckBox = new()
    {
        Text = "پیمایش تجهیزات با همین نام کاربری و رمز عبور",
        Checked = false,
        AutoSize = true
    };
    private readonly Button _discoverButton = new() { Text = "کشف و بررسی ورود", AutoSize = true, MinimumSize = new Size(200, 34) };
    private readonly Button _continueButton = new() { Text = "ادامه به جست‌وجوی نام / IP / MAC", AutoSize = true, MinimumSize = new Size(270, 34), Enabled = false };
    private readonly Button _rediscoverButton = new() { Text = "بررسی مجدد تجهیزات", Height = 32, Width = 190, AutoSize = true, Margin = new Padding(3, 4, 3, 3) };
    private readonly Label _statusLabel = new() { Text = "اطلاعات اتصال را وارد کنید.", AutoSize = true, ForeColor = Color.DimGray };
    private readonly ProgressBar _discoveryProgress = new()
    {
        Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 28, Visible = false,
        Height = 8, Margin = new Padding(3, 5, 3, 3)
    };
    private readonly DataGridView _devicesGrid = new();
    private CancellationTokenSource? _discoveryCancellation;
    private ConnectionOptions? _validatedConnection;
    private ClientSearchForm? _searchView;
    private NetworkScanControl? _networkScanView;
    private bool _suppressErrorReportingToggle;
    private bool _allowExit;

    public ConnectionForm(
        IClientLocator clientLocator,
        INetworkScanService networkScanService,
        IPortManagementService portManagementService,
        IDeviceCredentialStore credentialStore,
        IConnectionProfileStore connectionProfileStore)
    {
        _clientLocator = clientLocator;
        _networkScanService = networkScanService;
        _portManagementService = portManagementService;
        _credentialStore = credentialStore;
        _connectionProfileStore = connectionProfileStore;
        InitializeForm();
        ConfigureTrayIcon();
        BuildLayout();
        ConfigureGrid();
        ConfigureToolbar();
        RestoreLastConnection();
        RestoreTraversePreference();
        _discoverButton.Click += DiscoverButtonClick;
        _skipAlternativeCredentialsCheckBox.CheckedChanged += (_, _) => SaveTraversePreference();
        _continueButton.Click += ContinueButtonClick;
        _rediscoverButton.Click += (_, _) =>
        {
            _mainTabs.SelectedTab = _loginTab;
            _discoverButton.PerformClick();
        };
        LocalizationManager.LanguageChanged += LanguageChanged;
        LanguageChanged(null, EventArgs.Empty);
        Shown += async (_, _) =>
        {
            await InitializeErrorReportingAsync();
            await CheckForUpdatesAsync(false);
        };
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) HideToTray(); };
        FormClosing += ConnectionFormClosing;
    }

    private void InitializeForm()
    {
        Text = "Cisco Network Scanner";
        Font = new Font("Segoe UI", 10F);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(760, 680);
        Size = new Size(900, 760);
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        AcceptButton = _discoverButton;
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 5 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 335));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(new Label
        {
            Text = "کشف و اعتبارسنجی تجهیزات Cisco",
            Font = new Font(Font.FontFamily, 15F, FontStyle.Bold), AutoSize = true,
            Margin = new Padding(3, 3, 3, 14)
        });

        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 7, Padding = new Padding(120, 0, 120, 0) };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddField(fields, 0, "IP دستگاه اولیه", _ipAddressTextBox);
        AddField(fields, 1, "پورت SSH", _portInput);
        AddField(fields, 2, "نام کاربری", _usernameTextBox);
        AddField(fields, 3, "رمز عبور", _passwordTextBox);
        AddField(fields, 4, "رمز Enable", _enablePasswordTextBox);
        fields.Controls.Add(_discoverNeighborsCheckBox, 1, 5);
        fields.Controls.Add(_skipAlternativeCredentialsCheckBox, 1, 6);
        root.Controls.Add(fields);

        var actionPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = false, WrapContents = false,
            FlowDirection = LocalizationManager.Current.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Padding = new Padding(0, 3, 0, 3)
        };
        _discoverButton.Margin = _continueButton.Margin = new Padding(5, 2, 5, 2);
        actionPanel.Controls.Add(_discoverButton);
        actionPanel.Controls.Add(_continueButton);
        root.Controls.Add(actionPanel);
        var progressPanel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        progressPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        progressPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 12));
        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.TextAlign = ContentAlignment.MiddleCenter;
        progressPanel.Controls.Add(_statusLabel);
        progressPanel.Controls.Add(_discoveryProgress);
        root.Controls.Add(progressPanel);
        _loginTab.Controls.Add(root);
        _mainTabs.TabPages.Add(_loginTab);
        BuildAboutTab();
        _mainTabs.TabPages.Add(_aboutTab);
        Controls.Add(_mainTabs);
        Controls.Add(_toolbar);

        var devicesLayout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 2 };
        devicesLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        devicesLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.Add(_rediscoverButton);
        devicesLayout.Controls.Add(actions);
        devicesLayout.Controls.Add(_devicesGrid);
        _deviceInformationTab.Controls.Add(devicesLayout);
        var topologyLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        topologyLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        topologyLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var topologyActions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var showUnavailable = new CheckBox
        {
            Text = LocalizationManager.B("نمایش دستگاه‌های غیرقابل دسترس", "Show inaccessible devices"),
            Checked = true, AutoSize = true, Anchor = AnchorStyles.None, Margin = new Padding(8, 10, 8, 3)
        };
        showUnavailable.CheckedChanged += (_, _) =>
        {
            _topologyMap.ShowInaccessibleDevices = showUnavailable.Checked;
            _topologyMap.Invalidate();
        };
        var rearrange = new Button { Text = LocalizationManager.B("بازچینی نقشه", "Rearrange"), AutoSize = true, Height = 30 };
        rearrange.Click += (_, _) => _topologyMap.Rearrange();
        topologyActions.Controls.Add(showUnavailable); topologyActions.Controls.Add(rearrange);
        topologyLayout.Controls.Add(topologyActions); topologyLayout.Controls.Add(_topologyMap);
        _topologyTab.Controls.Add(topologyLayout);
        _devicesSubTabs.TabPages.Add(_deviceInformationTab);
        _devicesSubTabs.TabPages.Add(_topologyTab);
        _devicesTab.Controls.Add(_devicesSubTabs);
    }

    private void BuildAboutTab()
    {
        var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "1.0.0";
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(48), ColumnCount = 1, RowCount = 11
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var logoPath = Path.Combine(AppContext.BaseDirectory, "Branding", "about-logo.png");
        if (File.Exists(logoPath))
            layout.Controls.Add(new PictureBox
            {
                Image = new Bitmap(logoPath), SizeMode = PictureBoxSizeMode.Zoom,
                Size = new Size(160, 160), Anchor = AnchorStyles.None, Margin = new Padding(3, 3, 3, 18)
            });
        layout.Controls.Add(new Label
        {
            Text = "Cisco Network Scanner", AutoSize = true,
            Font = new Font(Font.FontFamily, 18F, FontStyle.Bold), Margin = new Padding(3, 3, 3, 16)
        });
        layout.Controls.Add(new Label { Text = $"نسخه {version}", AutoSize = true, Margin = new Padding(3, 3, 3, 14) });
        layout.Controls.Add(new Label
        {
            Text = "ابزار کشف تجهیزات Cisco، جمع‌آوری جدول MAC، مکان‌یابی کلاینت روی پورت و تهیه گزارش اسکن شبکه.",
            AutoSize = true, MaximumSize = new Size(700, 0), Margin = new Padding(3, 3, 3, 18)
        });
        var link = new LinkLabel
        {
            Text = "https://github.com/eslamifar/cisconetscanner", AutoSize = true,
            LinkColor = Color.RoyalBlue, RightToLeft = RightToLeft.No
        };
        link.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo(link.Text) { UseShellExecute = true });
        layout.Controls.Add(link);
        _aboutUpdateButton.Click += async (_, _) => await CheckForUpdatesAsync(true);
        layout.Controls.Add(_aboutUpdateButton);
        _openLogsButton.Click += (_, _) =>
        {
            Directory.CreateDirectory(ApplicationLog.LogDirectory);
            Process.Start(new ProcessStartInfo(ApplicationLog.LogDirectory) { UseShellExecute = true });
        };
        layout.Controls.Add(_openLogsButton);
        _passcodeButton.Click += (_, _) => ConfigurePasscode();
        layout.Controls.Add(_passcodeButton);
        _remoteErrorReportingCheckBox.Checked = RemoteErrorReporter.IsEnabled;
        _remoteErrorReportingStatusLabel.Text = _remoteErrorReportingCheckBox.Checked && RemoteErrorReporter.HasCredentials
            ? LocalizationManager.B("ارسال گزارش خطا فعال است.", "Error reporting is enabled.")
            : _remoteErrorReportingCheckBox.Checked
                ? LocalizationManager.B("اعتبارنامه Receiver تنظیم نشده است.", "Receiver credentials are not configured.")
            : LocalizationManager.B("ارسال گزارش خطا غیرفعال است.", "Error reporting is disabled.");
        _remoteErrorReportingCheckBox.CheckedChanged += async (_, _) =>
        {
            if (_suppressErrorReportingToggle) return;
            RemoteErrorReporter.SetEnabled(_remoteErrorReportingCheckBox.Checked);
            if (!_remoteErrorReportingCheckBox.Checked)
            {
                _remoteErrorReportingStatusLabel.Text = LocalizationManager.B(
                    "ارسال گزارش خطا غیرفعال است.", "Error reporting is disabled.");
                return;
            }
            await VerifyErrorReportingAsync();
        };
        layout.Controls.Add(_remoteErrorReportingCheckBox);
        layout.Controls.Add(_remoteErrorReportingStatusLabel);
        _aboutTab.Controls.Add(layout);
    }

    private async Task VerifyErrorReportingAsync()
    {
        if (!RemoteErrorReporter.HasCredentials)
        {
            _remoteErrorReportingStatusLabel.Text = LocalizationManager.B("در حال ثبت خودکار این نصب...",
                "Automatically enrolling this installation...");
            if (!await RemoteErrorReporter.EnsureEnrollmentAsync())
            {
                _remoteErrorReportingStatusLabel.Text = LocalizationManager.B(
                    "ثبت خودکار در Receiver ناموفق بود؛ پس از بروزرسانی سرور دوباره تلاش می‌شود.",
                    "Automatic Receiver enrollment failed; it will retry after the server is updated.");
                return;
            }
        }
        _remoteErrorReportingStatusLabel.Text = LocalizationManager.B(
            "در حال آزمایش اتصال به سرویس گزارش خطا...",
            "Testing the connection to the error-reporting service...");
        var sent = await RemoteErrorReporter.RegisterApplicationAsync();
        _remoteErrorReportingStatusLabel.Text = sent
            ? LocalizationManager.B("گزارش خطا فعال و اتصال با سرویس تأیید شد.",
                "Error reporting is enabled and the receiver connection was verified.")
            : LocalizationManager.B("گزارش خطا فعال است؛ گزارش تا زمان دسترسی به سرویس محلی نگه‌داری می‌شود.",
                "Error reporting is enabled; reports remain queued locally until the receiver is available.");
    }

    private async Task InitializeErrorReportingAsync()
    {
        if (!RemoteErrorReporter.IsEnabled) RemoteErrorReporter.SetEnabled(true);
        _suppressErrorReportingToggle = true;
        _remoteErrorReportingCheckBox.Checked = true;
        _suppressErrorReportingToggle = false;
        await VerifyErrorReportingAsync();
    }

    private void ConfigureToolbar()
    {
        _toolbar.Items.Add(_languageLabel);
        foreach (var language in LocalizationManager.Languages)
            _languageCombo.Items.Add(language);
        _languageCombo.ComboBox.DisplayMember = nameof(LanguageDefinition.DisplayName);
        _languageCombo.SelectedItem = LocalizationManager.Current;
        _languageCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_languageCombo.SelectedItem is LanguageDefinition language)
                LocalizationManager.SetLanguage(language.Code);
        };
        _toolbar.Items.Add(_languageCombo);
        _toolbar.Items.Add(new ToolStripSeparator());
        _lockButton.Click += (_, _) => LockApplication();
        _toolbar.Items.Add(_lockButton);
        _toolbar.Items.Add(_lockTraySeparator);
        _toolbar.Items.Add(_trayButton);
        _trayButton.Click += (_, _) => HideToTray();
        _toolbar.Items.Add(_trayQuitSeparator);
        _toolbar.Items.Add(_quitButton);
        _quitButton.Click += (_, _) => RequestCompleteExit();
    }

    private void LanguageChanged(object? sender, EventArgs e)
    {
        LocalizationManager.Apply(this);
        _languageLabel.Text = LocalizationManager.T("زبان");
        _aboutUpdateButton.Text = LocalizationManager.T("بررسی بروزرسانی");
        _openLogsButton.Text = LocalizationManager.T("باز کردن پوشه لاگ‌ها");
        _lockButton.Text = LocalizationManager.B("قفل برنامه", "Lock application");
        _trayButton.Text = LocalizationManager.B("انتقال به Tray", "Send to tray");
        _quitButton.Text = LocalizationManager.B("خروج", "Quit");
        _trayShowItem.Text = LocalizationManager.B("نمایش برنامه", "Show application");
        _trayLockItem.Text = LocalizationManager.B("قفل برنامه", "Lock application");
        _trayExitItem.Text = LocalizationManager.B("خروج کامل", "Exit completely");
        _lockButton.Enabled = AppPasscode.IsConfigured;
        _passcodeButton.Text = AppPasscode.IsConfigured
            ? LocalizationManager.B("تغییر یا حذف Passcode", "Change or remove passcode")
            : LocalizationManager.B("تنظیم Passcode", "Set passcode");
        _configureErrorReportingButton.Text = LocalizationManager.T("تنظیم اتصال گزارش خطا");
        _remoteErrorReportingCheckBox.Text = LocalizationManager.T("ارسال خودکار گزارش خطای محافظت‌شده");
        _remoteErrorReportingStatusLabel.Text = _remoteErrorReportingCheckBox.Checked
            ? LocalizationManager.B("ارسال گزارش خطا فعال است.", "Error reporting is enabled.")
            : LocalizationManager.B("ارسال گزارش خطا غیرفعال است.", "Error reporting is disabled.");
        _toolbar.RightToLeft = LocalizationManager.Current.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No;
        _devicesSubTabs.RightToLeft = LocalizationManager.Current.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No;
        _devicesSubTabs.RightToLeftLayout = LocalizationManager.Current.IsRightToLeft;
        _topologyMap.Invalidate();
        UpdateWindowTitle();
        RefreshDeviceRowsLanguage();
    }

    private void ConfigureTrayIcon()
    {
        _trayShowItem.Click += (_, _) => RestoreFromTray();
        _trayLockItem.Click += (_, _) =>
        {
            RestoreFromTray(requirePasscode: false);
            LockApplication();
        };
        _trayExitItem.Click += (_, _) => RequestCompleteExit();
        _trayMenu.Items.AddRange([_trayShowItem, _trayLockItem, new ToolStripSeparator(), _trayExitItem]);
        _trayIcon.ContextMenuStrip = _trayMenu;
        _trayIcon.Icon = Icon ?? SystemIcons.Application;
        _trayIcon.Text = "Cisco Network Scanner";
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
        _trayIcon.Visible = true;
    }

    private void HideToTray()
    {
        ShowInTaskbar = false;
        Hide();
    }

    private bool RestoreFromTray(bool requirePasscode = true)
    {
        if (requirePasscode && AppPasscode.IsConfigured)
        {
            using var unlock = new PasscodeDialog(false);
            if (unlock.ShowDialog() != DialogResult.OK) return false;
        }
        ShowInTaskbar = true;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
        SetForegroundWindow(Handle);
        return true;
    }

    public void ActivateFromSecondInstance()
    {
        if (!Visible || !ShowInTaskbar)
        {
            RestoreFromTray(requirePasscode: true);
            return;
        }

        WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
        SetForegroundWindow(Handle);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr windowHandle);

    private void RequestCompleteExit()
    {
        if (MessageBox.Show(this, LocalizationManager.B("برنامه به‌طور کامل بسته شود؟",
                "Exit the application completely?"), LocalizationManager.B("تأیید خروج", "Confirm exit"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _allowExit = true;
        _trayIcon.Visible = false;
        Close();
    }

    private void ConnectionFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_allowExit || e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing) return;
        e.Cancel = true;
        HideToTray();
        _trayIcon.ShowBalloonTip(2000, LocalizationManager.B("برنامه همچنان فعال است", "Application is still running"),
            LocalizationManager.B("برای خروج کامل از منوی Tray استفاده کنید.", "Use the tray menu to exit completely."),
            ToolTipIcon.Info);
    }

    private void LockApplication()
    {
        if (!AppPasscode.IsConfigured) return;
        Enabled = false;
        try
        {
            while (!_allowExit)
            {
                using var dialog = new PasscodeDialog(false);
                if (dialog.ShowDialog(this) == DialogResult.OK) break;
                if (MessageBox.Show(this, LocalizationManager.B(
                        "برنامه قفل می‌ماند. آیا می‌خواهید کاملاً خارج شوید؟",
                        "The application will remain locked. Exit completely?"),
                        LocalizationManager.B("تأیید خروج", "Confirm exit"), MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question) != DialogResult.Yes) continue;
                _allowExit = true; _trayIcon.Visible = false; Close();
            }
        }
        finally { if (!IsDisposed) Enabled = true; }
    }

    private void ConfigurePasscode()
    {
        if (AppPasscode.IsConfigured)
        {
            using var verify = new PasscodeDialog(false);
            if (verify.ShowDialog(this) != DialogResult.OK) return;
            var choice = MessageBox.Show(this, LocalizationManager.B(
                    "برای حذف Passcode گزینه Yes و برای تغییر آن No را انتخاب کنید.",
                    "Choose Yes to remove the passcode, or No to change it."),
                LocalizationManager.B("مدیریت Passcode", "Manage passcode"),
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (choice == DialogResult.Cancel) return;
            if (choice == DialogResult.Yes) AppPasscode.Remove();
            else if (!CreatePasscode()) return;
        }
        else if (!CreatePasscode()) return;
        LanguageChanged(null, EventArgs.Empty);
    }

    private bool CreatePasscode()
    {
        using var dialog = new PasscodeDialog(true);
        if (dialog.ShowDialog(this) != DialogResult.OK) return false;
        AppPasscode.Set(dialog.Passcode);
        return true;
    }

    private void UpdateWindowTitle()
    {
        var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "1.0.0";
        var applicationName = LocalizationManager.Current.Code.Equals("fa", StringComparison.OrdinalIgnoreCase)
            ? "کشف شبکه سیسکو"
            : "Cisco Network Scanner";
        Text = $"{applicationName} - {version}";
    }

    private async Task CheckForUpdatesAsync(bool showCurrentMessage)
    {
        _aboutUpdateButton.Enabled = false;
        try
        {
            var update = await GitHubUpdateChecker.CheckAsync();
            if (update is null)
            {
                if (showCurrentMessage)
                    MessageBox.Show(LocalizationManager.Current.Code == "fa" ? "آخرین نسخه نصب است." : "You already have the latest version.",
                        LocalizationManager.T("بررسی بروزرسانی"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var message = LocalizationManager.Current.Code == "fa"
                ? $"نسخه {update.LatestVersion} منتشر شده است. اکنون دانلود و نصب شود؟"
                : $"Version {update.LatestVersion} is available. Download and install it now?";
            if (MessageBox.Show(message, LocalizationManager.T("بررسی بروزرسانی"), MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information) != DialogResult.Yes)
                return;

            using var downloadDialog = new UpdateDownloadDialog(update);
            downloadDialog.ShowDialog(this);
            if (downloadDialog.InstallerStarted)
            {
                _allowExit = true;
                Close();
            }
        }
        catch when (!showCurrentMessage) { }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, LocalizationManager.T("بررسی بروزرسانی"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _aboutUpdateButton.Enabled = true; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            LocalizationManager.LanguageChanged -= LanguageChanged;
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayMenu.Dispose();
        }
        base.Dispose(disposing);
    }

    private static void AddField(TableLayoutPanel layout, int row, string title, Control input)
    {
        layout.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Right }, 0, row);
        input.Dock = DockStyle.Fill;
        input.Margin = new Padding(6);
        layout.Controls.Add(input, 1, row);
    }

    private void ConfigureGrid()
    {
        _devicesGrid.Dock = DockStyle.Fill;
        _devicesGrid.ReadOnly = true;
        _devicesGrid.AllowUserToAddRows = false;
        _devicesGrid.AllowUserToDeleteRows = false;
        _devicesGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _devicesGrid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _devicesGrid.ColumnHeadersHeight = 32;
        _devicesGrid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        _devicesGrid.RowTemplate.Height = 27;
        _devicesGrid.RowHeadersVisible = false;
        _devicesGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _devicesGrid.Columns.Add("Name", "نام دستگاه");
        _devicesGrid.Columns.Add("IpAddress", "IP دستگاه");
        _devicesGrid.Columns.Add("Status", "وضعیت ورود");
        _devicesGrid.Columns.Add("Error", "توضیحات");
    }

    private async void DiscoverButtonClick(object? sender, EventArgs e)
    {
        if (!TryCreateConnection(out var connection)) return;
        _discoveryCancellation?.Cancel();
        _discoveryCancellation?.Dispose();
        _discoveryCancellation = new CancellationTokenSource();
        _validatedConnection = null;
        HideWorkspaceTabs();
        _devicesGrid.Rows.Clear();
        _topologyMap.SetTopology([], []);
        SetBusy(true);
        _statusLabel.Text = LocalizationManager.B("در حال اتصال، کشف تجهیزات و دریافت جدول‌های MAC؛ لطفاً منتظر بمانید...",
            "Connecting, discovering devices and collecting MAC tables. Please wait...");
        var progress = new Progress<ClientLocationProgress>(x => _statusLabel.Text = LocalizationManager.T(x.Message));

        try
        {
            var result = await DiscoverWithCredentialRecoveryAsync(
                connection, progress, _skipAlternativeCredentialsCheckBox.Checked, _discoveryCancellation.Token);
            foreach (var device in result.Devices
                         .OrderByDescending(x => x.IsAccessible)
                         .ThenBy(x => IpSortKey(x.IpAddress), StringComparer.Ordinal))
            {
                var row = _devicesGrid.Rows.Add(device.Name, device.IpAddress, TranslateDeviceStatus(device.Status),
                    DeviceDetailText(device));
                if (!device.IsAccessible) _devicesGrid.Rows[row].DefaultCellStyle.ForeColor = Color.Firebrick;
            }
            _topologyMap.SetTopology(result.Devices, result.Links);

            var accessible = result.AccessibleIpAddresses;
            var failedCount = result.Devices.Count - accessible.Count;
            if (accessible.Count == 0)
            {
                _statusLabel.Text = LocalizationManager.B("ورود به دستگاه اولیه ناموفق بود؛ اطلاعات اتصال را اصلاح کنید.",
                    "Login to the seed device failed. Correct the connection information.");
                MessageBox.Show(result.Devices.FirstOrDefault()?.ErrorMessage ?? LocalizationManager.B("هیچ دستگاه قابل دسترسی پیدا نشد.", "No accessible device was found."),
                    LocalizationManager.B("خطا در ورود", "Login error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            var inventoryResult = await _clientLocator.RefreshMacInventoryAsync(
                new RefreshMacInventoryCommand(connection.SshPort, connection.Credential, accessible),
                progress, _discoveryCancellation.Token);
            if (inventoryResult.FailedDeviceCount > 0)
                throw new InvalidOperationException(
                    $"دریافت جدول کامل MAC از {inventoryResult.FailedDeviceCount} دستگاه ناموفق بود. پایگاه قبلی تغییر نکرد؛ بررسی را دوباره اجرا کنید.");

            _validatedConnection = connection with { Devices = result.Devices, Links = result.Links };
            var effectiveSeedCredential = _credentialStore.Get(connection.SeedIpAddress) ?? connection.Credential;
            _connectionProfileStore.SaveLast(new(connection.SeedIpAddress, connection.SshPort, effectiveSeedCredential));
            _continueButton.Enabled = true;
            RevealWorkspaceTabs();
            _statusLabel.Text = LocalizationManager.Current.Code == "fa"
                ? failedCount == 0
                    ? $"کشف کامل شد؛ {inventoryResult.EntryCount} رکورد MAC از {inventoryResult.DeviceCount} دستگاه ذخیره شد."
                    : $"{accessible.Count} دستگاه قابل دسترسی، {failedCount} خطای ورود و {inventoryResult.EntryCount} رکورد MAC ذخیره شد."
                : failedCount == 0
                    ? $"Discovery completed; {inventoryResult.EntryCount} MAC records from {inventoryResult.DeviceCount} devices were saved."
                    : $"{accessible.Count} accessible devices, {failedCount} login failures, and {inventoryResult.EntryCount} MAC records were saved.";
            AcceptButton = _continueButton;
        }
        catch (OperationCanceledException) { _statusLabel.Text = LocalizationManager.B("کشف تجهیزات لغو شد.", "Device discovery was cancelled."); }
        catch (Exception ex)
        {
            _statusLabel.Text = LocalizationManager.B("کشف تجهیزات ناموفق بود.", "Device discovery failed.");
            MessageBox.Show(ex.Message, LocalizationManager.B("خطا", "Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { SetBusy(false); }
    }

    private static string DeviceDetailText(DiscoveredCiscoDevice device) => device.IsAccessible
        ? LocalizeDeviceDetails(device.DeviceDetails)
        : LocalizationManager.T(device.ErrorMessage ?? string.Empty);

    private static string LocalizeDeviceDetails(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || LocalizationManager.Current.Code != "fa") return value ?? string.Empty;
        return value.Replace("Model:", "مدل:", StringComparison.Ordinal)
            .Replace("Serial:", "سریال:", StringComparison.Ordinal);
    }

    private void RevealWorkspaceTabs()
    {
        if (_validatedConnection is null) return;
        _mainTabs.TabPages.Remove(_aboutTab);
        if (!_mainTabs.TabPages.Contains(_devicesTab)) _mainTabs.TabPages.Add(_devicesTab);
        if (!_mainTabs.TabPages.Contains(_searchTab)) _mainTabs.TabPages.Add(_searchTab);
        if (!_mainTabs.TabPages.Contains(_networkScanTab)) _mainTabs.TabPages.Add(_networkScanTab);
        _mainTabs.TabPages.Add(_aboutTab);

        var portObservations = new PortObservationState();
        _searchView?.Dispose();
        _searchTab.Controls.Clear();
        _searchView = new ClientSearchForm(_clientLocator, _portManagementService, _validatedConnection, portObservations)
        {
            TopLevel = false,
            FormBorderStyle = FormBorderStyle.None,
            Dock = DockStyle.Fill
        };
        _searchTab.Controls.Add(_searchView);
        _searchView.Show();

        _networkScanView?.Dispose();
        _networkScanTab.Controls.Clear();
        _networkScanView = new NetworkScanControl(_networkScanService, _portManagementService,
            _validatedConnection, portObservations);
        _networkScanTab.Controls.Add(_networkScanView);
        LocalizationManager.Apply(this);
        _ = _networkScanView.StartSavedScanAsync();
        _mainTabs.SelectedTab = _devicesTab;
    }

    private void HideWorkspaceTabs()
    {
        _mainTabs.SelectedTab = _loginTab;
        if (_mainTabs.TabPages.Contains(_devicesTab)) _mainTabs.TabPages.Remove(_devicesTab);
        if (_mainTabs.TabPages.Contains(_searchTab)) _mainTabs.TabPages.Remove(_searchTab);
        if (_mainTabs.TabPages.Contains(_networkScanTab)) _mainTabs.TabPages.Remove(_networkScanTab);
        _searchView?.Dispose();
        _searchView = null;
        _searchTab.Controls.Clear();
        _networkScanView?.Dispose();
        _networkScanView = null;
        _networkScanTab.Controls.Clear();
    }

    private void RestoreLastConnection()
    {
        var profile = _connectionProfileStore.GetLast();
        if (profile is null) return;
        _ipAddressTextBox.Text = profile.SeedIpAddress;
        _portInput.Value = Math.Clamp(profile.SshPort, decimal.ToInt32(_portInput.Minimum), decimal.ToInt32(_portInput.Maximum));
        _usernameTextBox.Text = profile.Credential.Username;
        _passwordTextBox.Text = profile.Credential.Password;
        _enablePasswordTextBox.Text = profile.Credential.EnablePassword ?? string.Empty;
        _statusLabel.Text = LocalizationManager.B("اطلاعات آخرین اتصال موفق بازیابی شد.", "The last successful connection was restored.");
    }

    private static string TraversePreferencePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CiscoTopology", "traverse-preference.txt");

    private void RestoreTraversePreference()
    {
        try
        {
            _skipAlternativeCredentialsCheckBox.Checked = File.Exists(TraversePreferencePath) &&
                bool.TryParse(File.ReadAllText(TraversePreferencePath).Trim(), out var enabled) && enabled;
        }
        catch (Exception ex)
        {
            ApplicationLog.Write("WARNING", nameof(ConnectionForm),
                "Could not restore the Traverse preference.", ex);
            _skipAlternativeCredentialsCheckBox.Checked = false;
        }
    }

    private void SaveTraversePreference()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TraversePreferencePath)!);
            File.WriteAllText(TraversePreferencePath, _skipAlternativeCredentialsCheckBox.Checked.ToString());
        }
        catch (Exception ex)
        {
            ApplicationLog.Write("WARNING", nameof(ConnectionForm),
                "Could not save the Traverse preference.", ex);
        }
    }

    private async Task<NetworkDiscoveryResult> DiscoverWithCredentialRecoveryAsync(
        ConnectionOptions connection,
        IProgress<ClientLocationProgress> progress,
        bool skipAlternativeCredentials,
        CancellationToken cancellationToken)
    {
        var canceledDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var credentialsAwaitingValidation = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (true)
        {
            var result = await _clientLocator.DiscoverAsync(
                new DiscoverNetworkCommand(connection.SeedIpAddress, connection.SshPort, connection.Credential),
                progress, cancellationToken);

            foreach (var device in result.Devices.Where(x => x.IsAccessible))
            {
                credentialsAwaitingValidation.Remove(device.IpAddress);
                if (_credentialStore.Get(device.IpAddress) is null)
                    _credentialStore.Save(device.IpAddress, connection.Credential);
            }

            if (skipAlternativeCredentials) return result;

            foreach (var failedIp in credentialsAwaitingValidation.ToList())
            {
                if (result.Devices.Any(x => x.IpAddress.Equals(failedIp, StringComparison.OrdinalIgnoreCase) && x.IsAccessible)) continue;
                _credentialStore.Remove(failedIp);
                credentialsAwaitingValidation.Remove(failedIp);
            }

            var shouldRetry = false;
            foreach (var device in result.Devices.Where(x => !x.IsAccessible && !canceledDevices.Contains(x.IpAddress)))
            {
                using var dialog = new DeviceCredentialDialog(device.IpAddress, connection.Credential);
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    canceledDevices.Add(device.IpAddress);
                    continue;
                }

                _credentialStore.Save(device.IpAddress, dialog.Credential);
                credentialsAwaitingValidation.Add(device.IpAddress);
                shouldRetry = true;
            }

            if (!shouldRetry) return result;
        }
    }

    private static string IpSortKey(string ipAddress) => IPAddress.TryParse(ipAddress, out var parsed)
        ? string.Join('.', parsed.GetAddressBytes().Select(x => x.ToString("D3")))
        : ipAddress;

    private bool TryCreateConnection(out ConnectionOptions connection)
    {
        connection = default!;
        if (!IPAddress.TryParse(_ipAddressTextBox.Text.Trim(), out _) ||
            string.IsNullOrWhiteSpace(_usernameTextBox.Text) || string.IsNullOrEmpty(_passwordTextBox.Text))
        {
            MessageBox.Show(LocalizationManager.B("IP دستگاه، نام کاربری و رمز عبور را به‌درستی وارد کنید.", "Enter a valid device IP, username, and password."), LocalizationManager.B("اطلاعات ناقص", "Incomplete information"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        connection = new(_ipAddressTextBox.Text.Trim(), decimal.ToInt32(_portInput.Value),
            new SshCredential(_usernameTextBox.Text.Trim(), _passwordTextBox.Text,
                string.IsNullOrWhiteSpace(_enablePasswordTextBox.Text) ? null : _enablePasswordTextBox.Text), [], []);
        return true;
    }

    private void ContinueButtonClick(object? sender, EventArgs e)
    {
        if (_validatedConnection is null) return;
        _mainTabs.SelectedTab = _searchTab;
    }

    private void SetBusy(bool busy)
    {
        _discoverButton.Enabled = !busy;
        _continueButton.Enabled = !busy && _validatedConnection is not null;
        foreach (var control in new Control[] { _ipAddressTextBox, _portInput, _usernameTextBox, _passwordTextBox, _enablePasswordTextBox })
            control.Enabled = !busy;
        _discoverNeighborsCheckBox.Enabled = !busy;
        _skipAlternativeCredentialsCheckBox.Enabled = !busy;
        _discoveryProgress.Visible = busy;
        _discoveryProgress.MarqueeAnimationSpeed = busy ? 28 : 0;
        UseWaitCursor = busy;
    }

    private void RefreshDeviceRowsLanguage()
    {
        foreach (DataGridViewRow row in _devicesGrid.Rows)
        {
            if (row.Cells["Status"].Value is string status)
                row.Cells["Status"].Value = TranslateDeviceStatus(status);
            if (row.Cells["Error"].Value is string details)
                row.Cells["Error"].Value = LocalizationManager.Current.Code == "fa"
                    ? details.Replace("Model:", "مدل:", StringComparison.Ordinal)
                        .Replace("Serial:", "سریال:", StringComparison.Ordinal)
                    : details.Replace("مدل:", "Model:", StringComparison.Ordinal)
                        .Replace("سریال:", "Serial:", StringComparison.Ordinal);
        }
    }

    private static string TranslateDeviceStatus(string value)
    {
        var accessible = value is "قابل دسترسی" or "Accessible";
        var failed = value is "خطای اتصال" or "Connection error";
        return accessible ? LocalizationManager.B("قابل دسترسی", "Accessible")
            : failed ? LocalizationManager.B("خطای اتصال", "Connection error") : value;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _discoveryCancellation?.Cancel();
        base.OnFormClosing(e);
    }
}

public sealed record ConnectionOptions(
    string SeedIpAddress,
    int SshPort,
    SshCredential Credential,
    IReadOnlyCollection<DiscoveredCiscoDevice> Devices,
    IReadOnlyCollection<DiscoveredCiscoLink> Links)
{
    public IReadOnlyCollection<string> AccessibleIpAddresses =>
        Devices.Where(x => x.IsAccessible).Select(x => x.IpAddress).ToList();
}
