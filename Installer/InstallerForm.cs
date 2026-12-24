using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LeiWang.Installer;

/// <summary>
/// 安装向导：使用标准 WinForms 控件，界面简单稳妥；
/// 安装过程在后台线程解压 / 复制文件，实时显示百分比与当前阶段。
/// </summary>
public sealed class InstallerForm : Form
{
    private static readonly Color PageBack = Color.FromArgb(246, 248, 252);
    private static readonly Color HeaderBack = Color.White;
    private static readonly Color TextColor = Color.FromArgb(47, 58, 79);
    private static readonly Color MutedColor = Color.FromArgb(107, 120, 144);
    private static readonly Color AccentColor = Color.FromArgb(47, 107, 255);
    private static readonly Color DangerColor = Color.FromArgb(190, 40, 40);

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
    private readonly Label _percentLabel;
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
        ClientSize = new Size(600, 400);
        BackColor = PageBack;
        ForeColor = TextColor;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        try
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch
        {
            // 图标缺失不影响安装功能。
        }

        _offline = InstallEngine.HasEmbeddedPayload;

        // 顶部标题区
        var header = new Panel
        {
            Location = new Point(0, 0),
            Size = new Size(600, 84),
            BackColor = HeaderBack
        };
        var logo = new Label
        {
            Text = "雷",
            Location = new Point(24, 16),
            Size = new Size(36, 36),
            BackColor = AccentColor,
            ForeColor = Color.White,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font(Font.FontFamily, 15f, FontStyle.Bold)
        };
        _pageTitle = new Label
        {
            Text = "欢迎使用雷网文件传输",
            Location = new Point(72, 14),
            AutoSize = true,
            BackColor = HeaderBack,
            ForeColor = TextColor,
            Font = new Font(Font.FontFamily, 15f, FontStyle.Bold)
        };
        _pageSubtitle = new Label
        {
            Text = _offline ? "离线安装，无需联网" : "在线下载并安装最新版本",
            Location = new Point(74, 48),
            AutoSize = true,
            BackColor = HeaderBack,
            ForeColor = MutedColor
        };
        var headerLine = new Panel
        {
            Location = new Point(0, 83),
            Size = new Size(600, 1),
            BackColor = Color.FromArgb(226, 232, 240)
        };
        header.Controls.Add(logo);
        header.Controls.Add(_pageTitle);
        header.Controls.Add(_pageSubtitle);
        header.Controls.Add(headerLine);
        Controls.Add(header);

        var content = new Panel
        {
            Location = new Point(0, 86),
            Size = new Size(600, 264),
            BackColor = PageBack
        };
        Controls.Add(content);

        var welcomePage = new Panel { Dock = DockStyle.Fill, BackColor = PageBack };
        welcomePage.Controls.Add(new Label
        {
            Text = "雷网文件传输让你在两台 Windows 电脑之间直接传输文件。\r\n\r\n" +
                   (_offline
                       ? "本安装包已内置完整程序，安装全程不需要网络。\r\n"
                       : "本向导将从 GitHub 下载最新版程序并安装到这台电脑。\r\n安装过程中需要保持网络连接。\r\n") +
                   "\r\n单击“下一步”继续。",
            Location = new Point(28, 26),
            Size = new Size(544, 204),
            ForeColor = TextColor
        });

        var optionsPage = new Panel { Dock = DockStyle.Fill, BackColor = PageBack };
        optionsPage.Controls.Add(new Label
        {
            Text = "安装位置：",
            Location = new Point(24, 14),
            AutoSize = true,
            ForeColor = TextColor
        });
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _pathBox = new TextBox
        {
            Location = new Point(24, 40),
            Width = 446,
            Text = Path.Combine(localAppData, "LeiWang"),
            Font = new Font(Font.FontFamily, 10.5f)
        };
        var browseButton = new Button
        {
            Text = "浏览…",
            Location = new Point(480, 38),
            Size = new Size(92, 29),
            UseVisualStyleBackColor = true
        };
        browseButton.Click += OnBrowseClick;
        _desktopShortcut = new CheckBox
        {
            Text = "创建桌面快捷方式",
            Location = new Point(24, 90),
            AutoSize = true,
            Checked = true,
            ForeColor = TextColor
        };
        _startMenuShortcut = new CheckBox
        {
            Text = "创建开始菜单快捷方式",
            Location = new Point(24, 122),
            AutoSize = true,
            Checked = true,
            ForeColor = TextColor
        };
        _launchAfterInstall = new CheckBox
        {
            Text = "安装完成后立即运行程序",
            Location = new Point(24, 154),
            AutoSize = true,
            Checked = true,
            ForeColor = TextColor
        };
        _optionsStatus = new Label
        {
            Location = new Point(24, 196),
            Size = new Size(548, 48),
            ForeColor = DangerColor
        };
        optionsPage.Controls.Add(_pathBox);
        optionsPage.Controls.Add(browseButton);
        optionsPage.Controls.Add(_desktopShortcut);
        optionsPage.Controls.Add(_startMenuShortcut);
        optionsPage.Controls.Add(_launchAfterInstall);
        optionsPage.Controls.Add(_optionsStatus);

        var confirmPage = new Panel { Dock = DockStyle.Fill, BackColor = PageBack };
        _summary = new Label
        {
            Location = new Point(28, 22),
            Size = new Size(544, 206),
            ForeColor = TextColor
        };
        confirmPage.Controls.Add(_summary);

        var progressPage = new Panel { Dock = DockStyle.Fill, BackColor = PageBack };
        _status = new Label
        {
            Text = _offline ? "正在准备安装…" : "正在准备下载…",
            Location = new Point(28, 40),
            Size = new Size(544, 46),
            ForeColor = TextColor
        };
        _progress = new ProgressBar
        {
            Location = new Point(28, 102),
            Size = new Size(500, 22),
            Minimum = 0,
            Maximum = 100
        };
        _percentLabel = new Label
        {
            Text = "0%",
            Location = new Point(532, 102),
            Size = new Size(44, 22),
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = TextColor
        };
        progressPage.Controls.Add(new Label
        {
            Text = _offline ? "正在解压并安装，请稍候。" : "正在下载并解压安装，请稍候。",
            Location = new Point(28, 140),
            AutoSize = true,
            ForeColor = MutedColor
        });
        progressPage.Controls.Add(_status);
        progressPage.Controls.Add(_progress);
        progressPage.Controls.Add(_percentLabel);

        var finishPage = new Panel { Dock = DockStyle.Fill, BackColor = PageBack };
        finishPage.Controls.Add(new Label
        {
            Text = "雷网文件传输已安装完成。\r\n\r\n" +
                   "如果选择了“安装完成后立即运行程序”，程序将会自动打开。\r\n" +
                   "以后可通过桌面或开始菜单快捷方式启动。\r\n\r\n单击“完成”退出安装向导。",
            Location = new Point(28, 30),
            Size = new Size(544, 204),
            ForeColor = TextColor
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
            Location = new Point(300, 352),
            Size = new Size(88, 31),
            UseVisualStyleBackColor = true
        };
        _backButton.Click += OnBackClick;
        _nextButton = new Button
        {
            Text = "下一步 >",
            Location = new Point(398, 352),
            Size = new Size(88, 31),
            UseVisualStyleBackColor = true
        };
        _nextButton.Click += OnNextClick;
        _cancelButton = new Button
        {
            Text = "取消",
            Location = new Point(496, 352),
            Size = new Size(80, 31),
            UseVisualStyleBackColor = true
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

    private void UpdateStatus(string message)
    {
        if (IsDisposed)
        {
            return;
        }
        if (InvokeRequired)
        {
            BeginInvoke(new Action<string>(UpdateStatus), message);
            return;
        }
        _status.Text = message;
    }

    private void UpdatePercent(int value)
    {
        if (IsDisposed)
        {
            return;
        }
        if (InvokeRequired)
        {
            BeginInvoke(new Action<int>(UpdatePercent), value);
            return;
        }
        int clamped = Math.Min(100, Math.Max(0, value));
        _progress.Value = clamped;
        _percentLabel.Text = clamped + "%";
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
        UpdatePercent(0);
        UpdateStatus(_offline ? "正在准备安装…" : "正在准备下载…");
        _cancellation = new CancellationTokenSource();

        try
        {
            var log = new Progress<string>(UpdateStatus);
            var percent = new Progress<int>(UpdatePercent);

            await InstallEngine.InstallAsync(
                _pathBox.Text.Trim(),
                _desktopShortcut.Checked,
                _startMenuShortcut.Checked,
                _launchAfterInstall.Checked,
                log,
                percent,
                _cancellation.Token);

            UpdatePercent(100);
            UpdateStatus("安装完成！");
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
