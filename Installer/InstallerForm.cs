using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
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
    private readonly GlassCheckBox _desktopShortcut;
    private readonly GlassCheckBox _startMenuShortcut;
    private readonly GlassCheckBox _launchAfterInstall;
    private readonly Label _optionsStatus;
    private readonly Label _summary;
    private readonly GlassProgress _progress;
    private readonly Label _status;
    private readonly GlassButton _backButton;
    private readonly GlassButton _nextButton;
    private readonly GlassButton _cancelButton;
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
        DoubleBuffered = true;
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        BackColor = GlassTheme.BgTop;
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
        _pageTitle = new Label
        {
            Text = "欢迎使用雷网文件传输",
            Location = new Point(72, 15),
            AutoSize = true,
            BackColor = Color.Transparent,
            ForeColor = GlassTheme.Text,
            Font = new Font(Font.FontFamily, 15f, FontStyle.Bold)
        };
        _pageSubtitle = new Label
        {
            Text = _offline ? "离线安装，无需联网" : "在线下载并安装最新版本",
            Location = new Point(74, 49),
            AutoSize = true,
            BackColor = Color.Transparent,
            ForeColor = GlassTheme.Muted
        };
        Controls.Add(_pageTitle);
        Controls.Add(_pageSubtitle);

        var content = new GlassCard
        {
            Location = new Point(16, 86),
            Size = new Size(568, 256)
        };
        Controls.Add(content);

        var welcomePage = new GlassPage();
        welcomePage.Controls.Add(new Label
        {
            Text = "雷网文件传输让你在两台 Windows 电脑之间直接传输文件。\r\n\r\n" +
                   (_offline
                       ? "本安装包已内置完整程序，安装全程不需要网络。\r\n"
                       : "本向导将从 GitHub 下载最新版程序并安装到这台电脑。\r\n安装过程中需要保持网络连接。\r\n") +
                   "\r\n单击“下一步”继续。",
            Location = new Point(18, 24),
            Size = new Size(532, 208),
            BackColor = Color.Transparent,
            ForeColor = GlassTheme.TextSecondary
        });

        var optionsPage = new GlassPage();
        optionsPage.Controls.Add(new Label
        {
            Text = "安装位置：",
            Location = new Point(14, 14),
            AutoSize = true,
            BackColor = Color.Transparent,
            ForeColor = GlassTheme.TextSecondary
        });
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _pathBox = new TextBox
        {
            Text = Path.Combine(localAppData, "LeiWang")
        };
        var pathField = new GlassField(_pathBox)
        {
            Location = new Point(14, 38),
            Size = new Size(452, 34)
        };
        var browseButton = new GlassButton
        {
            Text = "浏览…",
            Location = new Point(476, 38),
            Size = new Size(78, 34)
        };
        browseButton.Click += OnBrowseClick;
        _desktopShortcut = new GlassCheckBox
        {
            Text = "创建桌面快捷方式",
            Location = new Point(14, 90),
            AutoSize = true,
            Checked = true
        };
        _startMenuShortcut = new GlassCheckBox
        {
            Text = "创建开始菜单快捷方式",
            Location = new Point(14, 122),
            AutoSize = true,
            Checked = true
        };
        _launchAfterInstall = new GlassCheckBox
        {
            Text = "安装完成后立即运行程序",
            Location = new Point(14, 154),
            AutoSize = true,
            Checked = true
        };
        _optionsStatus = new Label
        {
            Location = new Point(14, 196),
            Size = new Size(540, 46),
            BackColor = Color.Transparent,
            ForeColor = GlassTheme.Danger
        };
        optionsPage.Controls.Add(pathField);
        optionsPage.Controls.Add(browseButton);
        optionsPage.Controls.Add(_desktopShortcut);
        optionsPage.Controls.Add(_startMenuShortcut);
        optionsPage.Controls.Add(_launchAfterInstall);
        optionsPage.Controls.Add(_optionsStatus);

        var confirmPage = new GlassPage();
        _summary = new Label
        {
            Location = new Point(18, 18),
            Size = new Size(532, 212),
            BackColor = Color.Transparent,
            ForeColor = GlassTheme.TextSecondary
        };
        confirmPage.Controls.Add(_summary);

        var progressPage = new GlassPage();
        _status = new Label
        {
            Text = _offline ? "正在准备安装…" : "正在准备下载…",
            Location = new Point(18, 44),
            Size = new Size(532, 54),
            BackColor = Color.Transparent,
            ForeColor = GlassTheme.Text
        };
        _progress = new GlassProgress
        {
            Location = new Point(18, 112),
            Size = new Size(532, 14)
        };
        progressPage.Controls.Add(new Label
        {
            Text = _offline ? "正在解压并安装，请稍候。" : "正在下载并安装最新版本，请稍候。",
            Location = new Point(18, 142),
            AutoSize = true,
            BackColor = Color.Transparent,
            ForeColor = GlassTheme.Muted
        });
        progressPage.Controls.Add(_status);
        progressPage.Controls.Add(_progress);

        var finishPage = new GlassPage();
        finishPage.Controls.Add(new Label
        {
            Text = "雷网文件传输已安装完成。\r\n\r\n" +
                   "如果选择了“安装完成后立即运行程序”，程序将会自动打开。\r\n" +
                   "以后可通过桌面或开始菜单快捷方式启动。\r\n\r\n单击“完成”退出安装向导。",
            Location = new Point(18, 26),
            Size = new Size(532, 204),
            BackColor = Color.Transparent,
            ForeColor = GlassTheme.TextSecondary
        });

        _pages = new[] { welcomePage, optionsPage, confirmPage, progressPage, finishPage };
        foreach (Panel page in _pages)
        {
            page.Visible = false;
            content.Controls.Add(page);
        }

        _backButton = new GlassButton
        {
            Text = "< 上一步",
            Location = new Point(312, 356),
            Size = new Size(88, 32)
        };
        _backButton.Click += OnBackClick;
        _nextButton = new GlassButton
        {
            Text = "下一步 >",
            Primary = true,
            Location = new Point(408, 356),
            Size = new Size(88, 32)
        };
        _nextButton.Click += OnNextClick;
        _cancelButton = new GlassButton
        {
            Text = "取消",
            Location = new Point(504, 356),
            Size = new Size(80, 32)
        };
        _cancelButton.Click += OnCancelClick;
        Controls.Add(_backButton);
        Controls.Add(_nextButton);
        Controls.Add(_cancelButton);

        AcceptButton = _nextButton;
        CancelButton = _cancelButton;
        ShowPage(0);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            // 让系统标题栏使用深色模式，与液态玻璃风格统一（Win10 2004+ / Win11）。
            int enabled = 1;
            if (DwmSetWindowAttribute(Handle, 20, ref enabled, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(Handle, 19, ref enabled, sizeof(int));
            }
        }
        catch
        {
            // 旧系统不支持深色标题栏时忽略，不影响功能。
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        GlassTheme.PaintBackdrop(e.Graphics, ClientSize);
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
        _progress.Value = 0;
        _status.Text = _offline ? "正在准备安装…" : "正在准备下载…";
        _cancellation = new CancellationTokenSource();

        try
        {
            var log = new Progress<string>(message => _status.Text = message);
            var percent = new Progress<int>(value =>
            {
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
