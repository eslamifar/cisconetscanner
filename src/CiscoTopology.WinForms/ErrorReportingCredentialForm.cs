namespace CiscoTopology.WinForms;

internal sealed class ErrorReportingCredentialForm : BrandedForm
{
    private readonly TextBox _clientId = new() { Dock = DockStyle.Fill, RightToLeft = RightToLeft.No };
    private readonly TextBox _clientSecret = new()
    {
        Dock = DockStyle.Fill, RightToLeft = RightToLeft.No, UseSystemPasswordChar = true
    };

    public string ClientId => _clientId.Text.Trim();
    public string ClientSecret => _clientSecret.Text.Trim();

    public ErrorReportingCredentialForm()
    {
        Text = LocalizationManager.B("تنظیم گزارش خطا", "Configure error reporting");
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(560, 190);
        RightToLeft = LocalizationManager.Current.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No;
        RightToLeftLayout = LocalizationManager.Current.IsRightToLeft;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 2, RowCount = 4
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.Controls.Add(new Label { Text = "Client ID:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        layout.Controls.Add(_clientId, 1, 0);
        layout.Controls.Add(new Label { Text = "Client secret:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        layout.Controls.Add(_clientSecret, 1, 1);
        layout.Controls.Add(new Label
        {
            Text = LocalizationManager.B(
                "این اطلاعات فقط برای کاربر فعلی و با Windows DPAPI رمزگذاری می‌شود.",
                "These credentials are encrypted for the current user with Windows DPAPI."),
            AutoSize = true, ForeColor = Color.DimGray, Anchor = AnchorStyles.Left
        }, 1, 2);
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft
        };
        var save = new Button
        {
            Text = LocalizationManager.B("ذخیره و آزمایش", "Save and test"), DialogResult = DialogResult.OK,
            AutoSize = true, MinimumSize = new Size(120, 32)
        };
        var cancel = new Button
        {
            Text = LocalizationManager.B("لغو", "Cancel"), DialogResult = DialogResult.Cancel,
            AutoSize = true, MinimumSize = new Size(90, 32)
        };
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        layout.Controls.Add(buttons, 1, 3);
        Controls.Add(layout);
        AcceptButton = save;
        CancelButton = cancel;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (DialogResult == DialogResult.OK && (ClientId.Length == 0 || ClientSecret.Length == 0))
        {
            e.Cancel = true;
            MessageBox.Show(LocalizationManager.B("Client ID و Client secret را وارد کنید.",
                    "Enter the Client ID and client secret."), Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        base.OnFormClosing(e);
    }
}
