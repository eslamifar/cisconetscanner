namespace CiscoTopology.WinForms;

internal sealed class TextPromptDialog : BrandedForm
{
    private readonly TextBox _input = new() { Dock = DockStyle.Fill };
    public string Value => _input.Text.Trim();

    public TextPromptDialog(string title, string label, string initialValue = "")
    {
        Text = title; StartPosition = FormStartPosition.CenterParent; Size = new Size(440, 175);
        MinimumSize = Size; MaximumSize = Size; ShowInTaskbar = false;
        _input.Text = initialValue;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), RowCount = 3 };
        root.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.None });
        root.Controls.Add(_input);
        var ok = new Button { Text = LocalizationManager.B("تأیید", "OK"), AutoSize = true };
        var cancel = new Button { Text = LocalizationManager.B("لغو", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        actions.Controls.Add(ok); actions.Controls.Add(cancel); root.Controls.Add(actions);
        ok.Click += (_, _) => { if (Value.Length > 0) DialogResult = DialogResult.OK; };
        Controls.Add(root); AcceptButton = ok; CancelButton = cancel;
    }
}

internal sealed class BulkRemediationOptionsDialog : BrandedForm
{
    private readonly CheckBox _portFast = new() { Checked = true, AutoSize = true, Anchor = AnchorStyles.None };
    private readonly CheckBox _bpduGuard = new() { Checked = true, AutoSize = true, Anchor = AnchorStyles.None };
    private readonly CheckBox _recovery = new() { Checked = true, AutoSize = true, Anchor = AnchorStyles.None };
    private readonly CheckBox _save = new() { Checked = true, AutoSize = true, Anchor = AnchorStyles.None };
    private readonly CheckBox _rollback = new() { Checked = true, AutoSize = true, Anchor = AnchorStyles.None };
    public BulkRemediationOptions Options => new(_portFast.Checked, _bpduGuard.Checked, _recovery.Checked,
        _save.Checked, _rollback.Checked);

    public BulkRemediationOptionsDialog(int portCount)
    {
        Text = LocalizationManager.B("تنظیم اصلاح گروهی", "Configure bulk remediation");
        StartPosition = FormStartPosition.CenterParent; Size = new Size(520, 360); ShowInTaskbar = false;
        _portFast.Text = LocalizationManager.B("فعال‌سازی PortFast", "Enable PortFast");
        _bpduGuard.Text = LocalizationManager.B("فعال‌سازی BPDU Guard", "Enable BPDU Guard");
        _recovery.Text = LocalizationManager.B("فعال‌سازی ErrDisable Recovery", "Enable ErrDisable Recovery");
        _save.Text = LocalizationManager.B("ذخیره تنظیمات پس از موفقیت هر سوئیچ", "Save after each switch succeeds");
        _rollback.Text = LocalizationManager.B("Rollback تغییرات همان سوئیچ در صورت خطا", "Rollback that switch on failure");
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22), RowCount = 8 };
        root.Controls.Add(new Label { Text = string.Format(LocalizationManager.B("{0} پورت انتخاب شده است.",
            "{0} port(s) selected."), portCount), AutoSize = true, Font = new Font(Font, FontStyle.Bold), Anchor = AnchorStyles.None });
        foreach (var item in new Control[] { _portFast, _bpduGuard, _recovery, _save, _rollback }) root.Controls.Add(item);
        var ok = new Button { Text = LocalizationManager.B("ادامه و پیش‌نمایش", "Continue to preview"), AutoSize = true };
        var cancel = new Button { Text = LocalizationManager.B("لغو", "Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        actions.Controls.Add(ok); actions.Controls.Add(cancel); root.Controls.Add(actions);
        ok.Click += (_, _) =>
        {
            if (!_portFast.Checked && !_bpduGuard.Checked && !_recovery.Checked) return;
            DialogResult = DialogResult.OK;
        };
        Controls.Add(root); AcceptButton = ok; CancelButton = cancel;
    }
}
