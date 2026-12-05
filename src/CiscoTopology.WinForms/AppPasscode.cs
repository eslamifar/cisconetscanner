using System.Security.Cryptography;
using System.Text.Json;

namespace CiscoTopology.WinForms;

internal static class AppPasscode
{
    private static readonly string PathName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CiscoTopology", "app-passcode.json");

    public static bool IsConfigured => File.Exists(PathName);

    public static void Set(string passcode)
    {
        if (passcode.Length < 4) throw new ArgumentException(LocalizationManager.B(
            "Passcode باید حداقل ۴ نویسه باشد.", "The passcode must contain at least 4 characters."));
        var value = PasscodeHasher.Create(passcode);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathName)!);
        File.WriteAllText(PathName, JsonSerializer.Serialize(value));
    }

    public static bool Verify(string passcode)
    {
        try
        {
            var value = JsonSerializer.Deserialize<PasscodeRecord>(File.ReadAllText(PathName));
            if (value is null) return false;
            return PasscodeHasher.Verify(passcode, value);
        }
        catch { return false; }
    }

    public static void Remove() { if (File.Exists(PathName)) File.Delete(PathName); }
}

internal sealed record PasscodeRecord(string Salt, string Hash);

internal static class PasscodeHasher
{
    public static PasscodeRecord Create(string passcode)
    {
        var salt = RandomNumberGenerator.GetBytes(32);
        var hash = Rfc2898DeriveBytes.Pbkdf2(passcode, salt, 210_000, HashAlgorithmName.SHA256, 32);
        return new(Convert.ToBase64String(salt), Convert.ToBase64String(hash));
    }

    public static bool Verify(string passcode, PasscodeRecord value)
    {
        try
        {
            var salt = Convert.FromBase64String(value.Salt);
            var expected = Convert.FromBase64String(value.Hash);
            var actual = Rfc2898DeriveBytes.Pbkdf2(passcode, salt, 210_000, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch { return false; }
    }
}

internal sealed class PasscodeDialog : BrandedForm
{
    private readonly TextBox _passcode = new() { UseSystemPasswordChar = true, Dock = DockStyle.Fill };
    private readonly TextBox _confirmation = new() { UseSystemPasswordChar = true, Dock = DockStyle.Fill };
    private readonly bool _create;
    public string Passcode => _passcode.Text;

    public PasscodeDialog(bool create)
    {
        _create = create;
        Text = LocalizationManager.B(create ? "تنظیم Passcode" : "برنامه قفل است",
            create ? "Set passcode" : "Application locked");
        StartPosition = FormStartPosition.Manual;
        Size = new Size(430, create ? 235 : 180);
        MinimumSize = Size; MaximumSize = Size; ShowInTaskbar = false;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 2 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddRow(layout, 0, LocalizationManager.B("Passcode:", "Passcode:"), _passcode);
        if (create) AddRow(layout, 1, LocalizationManager.B("تکرار:", "Confirm:"), _confirmation);
        var ok = new Button { Text = LocalizationManager.B("تأیید", "OK"), DialogResult = DialogResult.None,
            AutoSize = true, Anchor = AnchorStyles.None };
        var cancel = new Button { Text = LocalizationManager.B("لغو", "Cancel"), DialogResult = DialogResult.Cancel,
            AutoSize = true, Anchor = AnchorStyles.None };
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        actions.Controls.Add(ok); actions.Controls.Add(cancel);
        layout.Controls.Add(actions, 0, create ? 2 : 1); layout.SetColumnSpan(actions, 2);
        ok.Click += (_, _) => ValidateAndClose();
        Controls.Add(layout); AcceptButton = ok; CancelButton = cancel;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var screen = Owner is null ? Screen.FromPoint(Cursor.Position) : Screen.FromControl(Owner);
        var area = screen.WorkingArea;
        Location = new Point(area.Left + Math.Max(0, (area.Width - Width) / 2),
            area.Top + Math.Max(0, (area.Height - Height) / 2));
    }

    private void ValidateAndClose()
    {
        if (_create && (_passcode.Text.Length < 4 || _passcode.Text != _confirmation.Text))
        {
            MessageBox.Show(this, LocalizationManager.B("Passcodeها یکسان نیستند یا کمتر از ۴ نویسه‌اند.",
                "Passcodes do not match or contain fewer than 4 characters."), Text,
                MessageBoxButtons.OK, MessageBoxIcon.Warning); return;
        }
        if (!_create && !AppPasscode.Verify(_passcode.Text))
        {
            _passcode.Clear();
            MessageBox.Show(this, LocalizationManager.B("Passcode صحیح نیست.", "The passcode is incorrect."),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error); return;
        }
        DialogResult = DialogResult.OK;
    }

    private static void AddRow(TableLayoutPanel panel, int row, string label, Control input)
    {
        panel.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.None,
            Margin = new Padding(6) }, 0, row);
        input.Margin = new Padding(6); input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        panel.Controls.Add(input, 1, row);
    }
}
