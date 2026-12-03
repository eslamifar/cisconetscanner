using CiscoTopology.Application;

namespace CiscoTopology.WinForms;

public sealed class DeviceCredentialDialog : BrandedForm
{
    private readonly TextBox _usernameTextBox = new();
    private readonly TextBox _passwordTextBox = new() { UseSystemPasswordChar = true };
    private readonly TextBox _enablePasswordTextBox = new() { UseSystemPasswordChar = true };
    private readonly Button _confirmButton = new() { Text = "بررسی اطلاعات", DialogResult = DialogResult.None, Height = 38, Dock = DockStyle.Fill };
    private readonly Button _cancelButton = new() { Text = "لغو", DialogResult = DialogResult.Cancel, Height = 38, Dock = DockStyle.Fill };

    public SshCredential Credential => new(
        _usernameTextBox.Text.Trim(), _passwordTextBox.Text,
        string.IsNullOrWhiteSpace(_enablePasswordTextBox.Text) ? null : _enablePasswordTextBox.Text);

    public DeviceCredentialDialog(string ipAddress, SshCredential defaultCredential)
    {
        Text = LocalizationManager.B($"اطلاعات ورود دستگاه {ipAddress}", $"Credentials for device {ipAddress}");
        Font = new Font("Segoe UI", 10F);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(500, 300);
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;
        _usernameTextBox.Text = defaultCredential.Username;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 2, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 125));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label
        {
            Text = LocalizationManager.B($"ورود با اطلاعات اولیه به {ipAddress} ناموفق بود.",
                $"Login to {ipAddress} with the initial credentials failed."),
            AutoSize = true, ForeColor = Color.Firebrick
        }, 0, 0);
        layout.SetColumnSpan(layout.GetControlFromPosition(0, 0)!, 2);
        AddField(layout, 1, "نام کاربری", _usernameTextBox);
        AddField(layout, 2, "رمز عبور", _passwordTextBox);
        AddField(layout, 3, "رمز Enable", _enablePasswordTextBox);
        var buttons = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        buttons.Controls.Add(_confirmButton, 0, 0);
        buttons.Controls.Add(_cancelButton, 1, 0);
        layout.Controls.Add(buttons, 0, 4);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        LocalizationManager.Apply(this);

        AcceptButton = _confirmButton;
        CancelButton = _cancelButton;
        _confirmButton.Click += ConfirmButtonClick;
    }

    private static void AddField(TableLayoutPanel layout, int row, string title, Control input)
    {
        layout.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Right }, 0, row);
        input.Dock = DockStyle.Fill;
        layout.Controls.Add(input, 1, row);
    }

    private void ConfirmButtonClick(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_usernameTextBox.Text) || string.IsNullOrEmpty(_passwordTextBox.Text))
        {
            MessageBox.Show(LocalizationManager.B("نام کاربری و رمز عبور الزامی است.", "Username and password are required."),
                LocalizationManager.B("اطلاعات ناقص", "Incomplete information"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        DialogResult = DialogResult.OK;
        Close();
    }
}
