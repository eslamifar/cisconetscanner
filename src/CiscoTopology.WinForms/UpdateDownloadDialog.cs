using System.Diagnostics;

namespace CiscoTopology.WinForms;

public sealed class UpdateDownloadDialog : BrandedForm
{
    private readonly UpdateInfo _update;
    private readonly Label _statusLabel = new() { AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ProgressBar _progressBar = new() { Dock = DockStyle.Fill, Height = 24 };
    private readonly Button _cancelButton = new() { Text = "لغو", AutoSize = true, MinimumSize = new Size(100, 32) };
    private readonly CancellationTokenSource _cancellation = new();
    private bool _downloadFinished;

    public bool InstallerStarted { get; private set; }

    public UpdateDownloadDialog(UpdateInfo update)
    {
        _update = update;
        Text = "دانلود بروزرسانی";
        Font = new Font("Segoe UI", 10F);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(520, 150);
        BuildLayout();
        LocalizationManager.Apply(this);
        Shown += async (_, _) => await DownloadAndRunAsync();
        _cancelButton.Click += (_, _) => _cancellation.Cancel();
        FormClosing += (_, e) =>
        {
            if (!_downloadFinished && !_cancellation.IsCancellationRequested)
            {
                _cancellation.Cancel();
                e.Cancel = true;
            }
        };
    }

    private void BuildLayout()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        _statusLabel.Text = $"در حال دانلود نسخه {_update.LatestVersion}...";
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.Add(_cancelButton);
        layout.Controls.Add(_statusLabel);
        layout.Controls.Add(_progressBar);
        layout.Controls.Add(actions);
        Controls.Add(layout);
    }

    private async Task DownloadAndRunAsync()
    {
        try
        {
            var progress = new Progress<UpdateDownloadProgress>(value =>
            {
                if (value.Percentage is int percentage)
                {
                    _progressBar.Style = ProgressBarStyle.Continuous;
                    _progressBar.Value = percentage;
                    _statusLabel.Text = LocalizationManager.B($"در حال دانلود نسخه {_update.LatestVersion}... {percentage}%",
                        $"Downloading version {_update.LatestVersion}... {percentage}%");
                }
                else
                {
                    _progressBar.Style = ProgressBarStyle.Marquee;
                    _statusLabel.Text = LocalizationManager.B($"در حال دانلود نسخه {_update.LatestVersion}...",
                        $"Downloading version {_update.LatestVersion}...");
                }
            });
            var installer = await GitHubUpdateChecker.DownloadInstallerAsync(_update, progress, _cancellation.Token);
            _downloadFinished = true;
            _cancelButton.Enabled = false;
            _statusLabel.Text = LocalizationManager.T("دانلود کامل شد؛ Setup در حال اجرا است...");
            Process.Start(new ProcessStartInfo(installer) { UseShellExecute = true, Verb = "runas" });
            InstallerStarted = true;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (OperationCanceledException)
        {
            _downloadFinished = true;
            DialogResult = DialogResult.Cancel;
            Close();
        }
        catch (Exception ex)
        {
            _downloadFinished = true;
            MessageBox.Show(this, LocalizationManager.B($"دانلود بروزرسانی انجام نشد.\n{ex.Message}",
                    $"The update could not be downloaded.\n{ex.Message}"), LocalizationManager.T("دانلود بروزرسانی"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.Abort;
            Close();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _cancellation.Dispose();
        base.Dispose(disposing);
    }
}
