using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LeiWang.Installer;

public sealed class InstallerForm : Form
{
    private readonly TextBox _pathBox;
    private readonly Button _browseButton;
    private readonly CheckBox _desktopShortcut;
    private readonly CheckBox _startMenuShortcut;
    private readonly CheckBox _launchAfterInstall;
    private readonly Button _mainButton;
    private readonly ProgressBar _progress;
    private readonly Label _status;
    private CancellationTokenSource _cancellation;
    private bool _installing;
    private bool _failed;

    public InstallerForm()
    {
        Text = "雷网文件传输 安装器";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(560, 226);
        Font = new Font("Microsoft YaHei UI", 9.5f);
        try
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch
        {
            // 图标缺失不影响安装功能。
        }

        var pathLabel = new Label { Text = "安装位置：", Location = new Point(16, 20), AutoSize = true };
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _pathBox = new TextBox
        {
            Location = new Point(16, 42),
            Width = 430,
            Text = Path.Combine(localAppData, "LeiWang")
        };
        _browseButton = new Button { Text = "浏览…", Location = new Point(454, 40), Size = new Size(90, 25) };
        _browseButton.Click += OnBrowseClick;

        _desktopShortcut = new CheckBox { Text = "创建桌面快捷方式", Location = new Point(16, 76), AutoSize = true, Checked = true };
        _startMenuShortcut = new CheckBox { Text = "创建开始菜单快捷方式", Location = new Point(16, 100), AutoSize = true, Checked = true };
        _launchAfterInstall = new CheckBox { Text = "安装完成后立即运行程序", Location = new Point(16, 124), AutoSize = true, Checked = true };

        _mainButton = new Button { Text = "开始安装", Location = new Point(16, 160), Size = new Size(140, 30) };
        _mainButton.Click += OnMainButtonClick;

        _progress = new ProgressBar { Location = new Point(170, 163), Size = new Size(374, 22) };
        _status = new Label { Text = "就绪", Location = new Point(16, 196), AutoSize = true };

        Controls.Add(pathLabel);
        Controls.Add(_pathBox);
        Controls.Add(_browseButton);
        Controls.Add(_desktopShortcut);
        Controls.Add(_startMenuShortcut);
        Controls.Add(_launchAfterInstall);
        Controls.Add(_mainButton);
        Controls.Add(_progress);
        Controls.Add(_status);

        AcceptButton = _mainButton;
        Load += async (sender, args) => await RunInstallAsync();
    }

    private void OnBrowseClick(object sender, EventArgs e)
    {
        using (var dialog = new FolderBrowserDialog())
        {
            dialog.Description = "选择安装位置";
            dialog.SelectedPath = _pathBox.Text;
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                _pathBox.Text = dialog.SelectedPath;
            }
        }
    }

    private async void OnMainButtonClick(object sender, EventArgs e)
    {
        if (_installing)
        {
            _status.Text = "正在取消…";
            _cancellation?.Cancel();
            return;
        }
        await RunInstallAsync();
    }

    private async Task RunInstallAsync()
    {
        if (_installing)
        {
            return;
        }

        string installRoot = _pathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(installRoot))
        {
            MessageBox.Show(this, "请填写安装位置。", "雷网文件传输 安装器",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _installing = true;
        _failed = false;
        SetUiEnabled(false);
        _mainButton.Text = "取消";
        _mainButton.Enabled = true;
        _progress.Style = ProgressBarStyle.Blocks;
        _progress.Value = 0;
        _status.Text = "正在准备下载…";
        _cancellation = new CancellationTokenSource();

        try
        {
            var log = new Progress<string>(message => _status.Text = message);
            var percent = new Progress<int>(value =>
            {
                _progress.Style = ProgressBarStyle.Blocks;
                _progress.Value = Math.Min(100, Math.Max(0, value));
            });

            await InstallEngine.InstallAsync(
                installRoot,
                _desktopShortcut.Checked,
                _startMenuShortcut.Checked,
                _launchAfterInstall.Checked,
                log,
                percent,
                _cancellation.Token);

            _status.Text = "安装完成！";
            MessageBox.Show(this, "安装完成。", "雷网文件传输 安装器",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }
        catch (OperationCanceledException)
        {
            _failed = true;
            _status.Text = "已取消。";
        }
        catch (Exception ex)
        {
            _failed = true;
            _status.Text = "安装失败：" + ex.Message;
            MessageBox.Show(this,
                "安装失败：\n" + ex.Message + "\n\n也可以直接在浏览器打开 Releases 页面手动下载压缩包。",
                "安装失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _installing = false;
            _cancellation?.Dispose();
            _cancellation = null;
            SetUiEnabled(true);
            _progress.Value = 0;
        }
    }

    private void SetUiEnabled(bool enabled)
    {
        _pathBox.Enabled = enabled;
        _browseButton.Enabled = enabled;
        _desktopShortcut.Enabled = enabled;
        _startMenuShortcut.Enabled = enabled;
        _launchAfterInstall.Enabled = enabled;
        _mainButton.Text = enabled ? (_failed ? "重试" : "开始安装") : _mainButton.Text;
        _mainButton.Enabled = enabled;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_installing)
        {
            _cancellation?.Cancel();
        }
        base.OnFormClosing(e);
    }
}
