using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LeiWang.Installer;

public sealed class InstallerForm : Form
{
    private readonly Panel[] _pages;
    private readonly Label _pageTitle;
    private readonly Label _pageSubtitle;
    private readonly TextBox _pathBox;
    private readonly CheckBox _desktopShortcut;
    private readonly CheckBox _startMenuShortcut;
    private readonly CheckBox _launchAfterInstall;
    private readonly Label _optionsStatus;
    private readonly Label _summary;
    private readonly ProgressBar _progress;
    private readonly Label _status;
    private readonly Button _backButton;
    private readonly Button _nextButton;
    private readonly Button _cancelButton;
    private readonly bool _offline;
    private CancellationTokenSource _cancellation;
    private int _pageIndex;
    private bool _installing;
    private bool _closeWhenCancelled;

    public InstallerForm()
    {
        Text = "雷网文件传输 安装向导";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(600, 396);
        Font = new Font("Microsoft YaHei UI", 9.5f);
        try
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch
        {
            // 图标缺失不影响安装功能。
        }

        _pageTitle = new Label
        {
            Text = "欢迎使用雷网文件传输",
            Location = new Point(22, 14),
            AutoSize = true,
            Font = new Font(Font.FontFamily, 15f, FontStyle.Bold)
        };
        _pageSubtitle = new Label
        {
            Text = InstallEngine.HasEmbeddedPayload ? "离线安装，无需联网" : "在线下载并安装最新版本",
            Location = new Point(24, 50),
            AutoSize = true,
            ForeColor = Color.DimGray
        };
        _offline = InstallEngine.HasEmbeddedPayload;
        Controls.Add(_pageTitle);
        Controls.Add(_pageSubtitle);

        var content = new Panel
        {
            Location = new Point(0, 82),
            Size = new Size(600, 264)
        };
        Controls.Add(content);

        var welcomePage = new Panel { Dock = DockStyle.Fill };
        welcomePage.Controls.Add(new Label
        {
            Text = "雷网文件传输让你在两台 Windows 电脑之间直接传输文件。\r\n\r\n" +
                   (_offline
                       ? "本安装包已内置完整程序，安装全程不需要网络。\r\n"
                       : "本向导将从 GitHub 下载最新版程序并安装到这台电脑。\r\n安装过程中需要保持网络连接。\r\n") +
                   "\r\n单击“下一步”继续。",
            Location = new Point(34, 28),
            Size = new Size(530, 180)
        });

        var optionsPage = new Panel { Dock = DockStyle.Fill };
        optionsPage.Controls.Add(new Label
        {
            Text = "安装位置：",
            Location = new Point(24, 15),
            AutoSize = true
        });
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _pathBox = new TextBox
        {
            Location = new Point(24, 42),
            Width = 448,
            Text = Path.Combine(localAppData, "LeiWang")
        };
        var browseButton = new Button
        {
            Text = "浏览…",
            Location = new Point(482, 40),
            Size = new Size(90, 27)
        };
        browseButton.Click += OnBrowseClick;
        _desktopShortcut = new CheckBox
        {
            Text = "创建桌面快捷方式",
            Location = new Point(24, 90),
            AutoSize = true,
            Checked = true
        };
        _startMenuShortcut = new CheckBox
        {
            Text = "创建开始菜单快捷方式",
            Location = new Point(24, 121),
            AutoSize = true,
            Checked = true
        };
        _launchAfterInstall = new CheckBox
        {
            Text = "安装完成后立即运行程序",
            Location = new Point(24, 152),
            AutoSize = true,
            Checked = true
        };
        _optionsStatus = new Label
        {
            Location = new Point(24, 196),
            Size = new Size(548, 48),
            ForeColor = Color.Firebrick
        };
        optionsPage.Controls.Add(_pathBox);
        optionsPage.Controls.Add(browseButton);
        optionsPage.Controls.Add(_desktopShortcut);
        optionsPage.Controls.Add(_startMenuShortcut);
        optionsPage.Controls.Add(_launchAfterInstall);
        optionsPage.Controls.Add(_optionsStatus);

        var confirmPage = new Panel { Dock = DockStyle.Fill };
        _summary = new Label
        {
            Location = new Point(28, 24),
            Size = new Size(540, 200)
        };
        confirmPage.Controls.Add(_summary);

        var progressPage = new Panel { Dock = DockStyle.Fill };
        _status = new Label
        {
            Text = _offline ? "正在准备安装…" : "正在准备下载…",
            Location = new Point(28, 38),
            Size = new Size(540, 54)
        };
        _progress = new ProgressBar
        {
            Location = new Point(28, 105),
            Size = new Size(540, 24)
        };
        progressPage.Controls.Add(new Label
        {
            Text = _offline ? "正在解压并安装，请稍候。" : "正在下载并安装最新版本，请稍候。",
            Location = new Point(28, 143),
            AutoSize = true,
            ForeColor = Color.DimGray
        });
        progressPage.Controls.Add(_status);
        progressPage.Controls.Add(_progress);

        var finishPage = new Panel { Dock = DockStyle.Fill };
        finishPage.Controls.Add(new Label
        {
            Text = "雷网文件传输已安装完成。\r\n\r\n" +
                   "如果选择了“安装完成后立即运行程序”，程序将会自动打开。\r\n" +
                   "以后可通过桌面或开始菜单快捷方式启动。\r\n\r\n单击“完成”退出安装向导。",
            Location = new Point(32, 34),
            Size = new Size(532, 180)
        });

        _pages = new[] { welcomePage, optionsPage, confirmPage, progressPage, finishPage };
        foreach (Panel page in _pages)
        {
            page.Visible = false;
            content.Controls.Add(page);
        }

        _backButton = new Button
        {
            Text = "< 上一步",
            Location = new Point(304, 350),
            Size = new Size(88, 31)
        };
        _backButton.Click += OnBackClick;
        _nextButton = new Button
        {
            Text = "下一步 >",
            Location = new Point(402, 350),
            Size = new Size(88, 31)
        };
        _nextButton.Click += OnNextClick;
        _cancelButton = new Button
        {
            Text = "取消",
            Location = new Point(500, 350),
            Size = new Size(78, 31)
        };
        _cancelButton.Click += OnCancelClick;
        Controls.Add(_backButton);
        Controls.Add(_nextButton);
        Controls.Add(_cancelButton);

        AcceptButton = _nextButton;
        CancelButton = _cancelButton;
        ShowPage(0);
    }

    private void ShowPage(int index)
    {
        _pageIndex = index;
        for (int i = 0; i < _pages.Length; i++)
        {
            _pages[i].Visible = i == index;
        }

        switch (index)
        {
            case 0:
                SetPageText("欢迎使用雷网文件传输",
                    _offline ? "离线安装，无需联网" : "在线下载并安装最新版本");
                _backButton.Enabled = false;
                _nextButton.Text = "下一步 >";
                _nextButton.Enabled = true;
                _cancelButton.Enabled = true;
                break;
            case 1:
                SetPageText("选择安装选项", "设置安装位置和需要创建的快捷方式");
                _backButton.Enabled = true;
                _nextButton.Text = "下一步 >";
                _nextButton.Enabled = true;
                _cancelButton.Enabled = true;
                break;
            case 2:
                SetPageText("准备安装",
                    _offline ? "确认以下设置，然后单击“安装”开始安装" : "确认以下设置，然后单击“安装”开始下载");
                _summary.Text =
                    "安装位置：\r\n" + InstallEngine.GetInstallDirectory(_pathBox.Text.Trim()) + "\r\n\r\n" +
                    "桌面快捷方式：" + YesNo(_desktopShortcut.Checked) + "\r\n" +
                    "开始菜单快捷方式：" + YesNo(_startMenuShortcut.Checked) + "\r\n" +
                    "完成后运行程序：" + YesNo(_launchAfterInstall.Checked) + "\r\n\r\n" +
                    (_offline
                        ? "程序已内置在本安装包中，安装过程无需网络。"
                        : "程序将从 GitHub Releases 下载最新版本。");
                _backButton.Enabled = true;
                _nextButton.Text = "安装";
                _nextButton.Enabled = true;
                _cancelButton.Enabled = true;
                break;
            case 3:
                SetPageText("正在安装",
                    _offline ? "解压和安装均由向导自动完成，全程无需联网" : "下载、解压和安装均由向导自动完成");
                _backButton.Enabled = false;
                _nextButton.Enabled = false;
                _cancelButton.Enabled = true;
                break;
            case 4:
                SetPageText("安装完成", "雷网文件传输已经可以使用了");
                _backButton.Enabled = false;
                _nextButton.Text = "完成";
                _nextButton.Enabled = true;
                _cancelButton.Enabled = false;
                _nextButton.Focus();
                break;
        }
    }

    private void SetPageText(string title, string subtitle)
    {
        _pageTitle.Text = title;
        _pageSubtitle.Text = subtitle;
    }

    private static string YesNo(bool value)
    {
        return value ? "是" : "否";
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

    private async void OnNextClick(object sender, EventArgs e)
    {
        if (_installing)
        {
            return;
        }

        switch (_pageIndex)
        {
            case 0:
                ShowPage(1);
                break;
            case 1:
                if (string.IsNullOrWhiteSpace(_pathBox.Text))
                {
                    MessageBox.Show(this, "请填写安装位置。", "雷网文件传输 安装向导",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                ShowPage(2);
                break;
            case 2:
                ShowPage(3);
                await RunInstallAsync();
                break;
            case 4:
                Close();
                break;
        }
    }

    private void OnBackClick(object sender, EventArgs e)
    {
        if (!_installing && _pageIndex is 1 or 2)
        {
            ShowPage(_pageIndex - 1);
        }
    }

    private void OnCancelClick(object sender, EventArgs e)
    {
        if (_installing)
        {
            _status.Text = "正在取消…";
            _cancelButton.Enabled = false;
            _cancellation?.Cancel();
            return;
        }
        Close();
    }

    private async Task RunInstallAsync()
    {
        _installing = true;
        _optionsStatus.Text = string.Empty;
        _progress.Style = ProgressBarStyle.Blocks;
        _progress.Value = 0;
        _status.Text = _offline ? "正在准备安装…" : "正在准备下载…";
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
                _pathBox.Text.Trim(),
                _desktopShortcut.Checked,
                _startMenuShortcut.Checked,
                _launchAfterInstall.Checked,
                log,
                percent,
                _cancellation.Token);

            _progress.Value = 100;
            _status.Text = "安装完成！";
            ShowPage(4);
        }
        catch (OperationCanceledException)
        {
            _optionsStatus.Text = "安装已取消，可调整选项后重新安装。";
            if (!_closeWhenCancelled)
            {
                ShowPage(1);
            }
        }
        catch (Exception ex)
        {
            _optionsStatus.Text = "上次安装失败：" + ex.Message;
            MessageBox.Show(this,
                "安装失败：\n" + ex.Message +
                (_offline
                    ? "\n\n请确认安装位置可写，然后重新运行本安装包。"
                    : "\n\n也可以直接在浏览器打开 Releases 页面手动下载压缩包。"),
                "安装失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            if (!_closeWhenCancelled)
            {
                ShowPage(1);
            }
        }
        finally
        {
            _installing = false;
            _cancellation?.Dispose();
            _cancellation = null;
            if (_closeWhenCancelled)
            {
                _closeWhenCancelled = false;
                Close();
            }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_installing)
        {
            e.Cancel = true;
            _closeWhenCancelled = true;
            _status.Text = "正在取消，完成后将关闭向导…";
            _cancelButton.Enabled = false;
            _cancellation?.Cancel();
            return;
        }
        base.OnFormClosing(e);
    }
}
