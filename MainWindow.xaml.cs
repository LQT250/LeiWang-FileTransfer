using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Microsoft.Win32;

namespace LeiWang;

public partial class MainWindow : Window
{
    private readonly ReceiverService _receiver = new();
    private readonly ObservableCollection<RemoteItem> _remoteItems = new();
    private readonly ObservableCollection<SharedFileItem> _sharedItems = [];
    private readonly ObservableCollection<OutgoingRow> _outgoingRows = [];
    private readonly Dictionary<string, OutgoingRow> _outgoingIndex = [];
    private readonly Dictionary<string, (long Sent, long Tick)> _outgoingMarks = [];
    private readonly IProgress<string> _sendLogProgress;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly List<RadioButton> _paletteSwatches = [];
    private readonly LanDiscovery _discovery;
    private readonly TransferQueue _receiveQueue;

    private ShareServer? _server;
    private string? _sharedDirectory;
    private string? _tempDirectory;
    private string _currentShareUrl = string.Empty;
    private string? _currentRemoteUrl;
    private string? _remoteRootUrl;
    private bool _isScanning;
    private bool _isClosing;
    private bool _appearanceSyncing = true;
    private bool _appearancePanelOpen;
    private bool _sendSidebarOpen = true;
    private bool _receiveSidebarOpen = true;
    private bool _allowAutoPair = true;

    public MainWindow()
    {
        // 主题资源必须先注入 Application.Resources，XAML 中的 DynamicResource 才能解析。
        AppearanceManager.Initialize();
        InitializeComponent();
        _sendLogProgress = new Progress<string>(LogSend);
        FilesDataGrid.ItemsSource = _remoteItems;
        SharedFilesGrid.ItemsSource = _sharedItems;
        SendQueueList.ItemsSource = _outgoingRows;

        _receiveQueue = new TransferQueue(_receiver, new Progress<string>(LogReceive));
        _receiveQueue.Changed += UpdateQueueUi;
        ReceiveQueueList.ItemsSource = _receiveQueue.Items;

        _discovery = new LanDiscovery();
        _discovery.DevicesChanged += UpdateDiscoveredDevices;
        _discovery.StartListening();
        UpdateDiscoveredDevices();

        (string? shareFolder, string? saveFolder) = TransferPreferences.Load();
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string defaultSaveDirectory = Path.Combine(
            string.IsNullOrWhiteSpace(desktop) ? AppContext.BaseDirectory : desktop,
            "接收文件"
        );
        SaveDirTextBox.Text = string.IsNullOrWhiteSpace(saveFolder) ? defaultSaveDirectory : saveFolder;
        if (!string.IsNullOrWhiteSpace(shareFolder) && Directory.Exists(shareFolder))
        {
            FolderTextBox.Text = shareFolder;
        }

        RefreshAdapters(SendIpComboBox, "192.168.10.1");
        RefreshAdapters(ReceiveIpComboBox, "192.168.10.2");
        LogSend($"[网络检测] 当前优先选择：{GetSelectedIp(SendIpComboBox, "192.168.10.1")}");
        LogReceive($"[网络检测] 当前优先选择：{GetSelectedIp(ReceiveIpComboBox, "192.168.10.2")}");

        BuildPaletteSwatches();
        SyncAppearanceUi();

        if (Directory.Exists(FolderTextBox.Text.Trim().Trim('"')))
        {
            UpdateSharedFiles(refreshLog: false);
        }
        UpdateQueueUi();
        UpdateSendQueueUi();
        ApplyInitialWindowSize();
    }

    /// <summary>按屏幕可用区域决定初始窗口大小，保证默认打开时内容完整可见。</summary>
    private void ApplyInitialWindowSize()
    {
        Rect workArea = SystemParameters.WorkArea;
        Width = Math.Max(MinWidth, Math.Min(Width, workArea.Width - 60));
        Height = Math.Max(MinHeight, Math.Min(Height, workArea.Height - 40));
    }

    private static string? SelectFolder(Window owner, string title, string? currentDirectory = null)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (!string.IsNullOrWhiteSpace(currentDirectory) && Directory.Exists(currentDirectory))
        {
            dialog.FolderName = currentDirectory;
        }
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }

    private void RefreshAdapters(ComboBox comboBox, string preferredIp)
    {
        List<AdapterItem> adapters;
        try
        {
            adapters = NetworkService.GetSortedAdapters(preferredIp);
        }
        catch (Exception ex)
        {
            adapters = [];
            if (comboBox == SendIpComboBox)
            {
                LogSend($"[网络检测失败] {ex.Message}");
            }
            else
            {
                LogReceive($"[网络检测失败] {ex.Message}");
            }
        }

        if (adapters.Count == 0)
        {
            adapters.Add(new AdapterItem("以太网", "手动配置 / 未检测到", preferredIp));
        }

        comboBox.ItemsSource = adapters;
        comboBox.SelectedIndex = 0;
    }

    private static string GetSelectedIp(ComboBox comboBox, string fallback)
    {
        return comboBox.SelectedItem is AdapterItem adapter ? adapter.IpAddress : fallback;
    }

    private void RefreshSendAdapters_Click(object sender, RoutedEventArgs e)
    {
        RefreshAdapters(SendIpComboBox, "192.168.10.1");
        LogSend($"[网络检测] 已刷新网卡，当前优先选择：{GetSelectedIp(SendIpComboBox, "192.168.10.1")}");
    }

    private void RefreshReceiveAdapters_Click(object sender, RoutedEventArgs e)
    {
        RefreshAdapters(ReceiveIpComboBox, "192.168.10.2");
        LogReceive($"[网络检测] 已刷新网卡，当前优先选择：{GetSelectedIp(ReceiveIpComboBox, "192.168.10.2")}");
    }

    private void SendIpComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (UrlTextBlock is null)
        {
            return;
        }
        UpdateShareUrl();
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        string? folder = SelectFolder(this, "选择要传输的文件夹", FolderTextBox.Text);
        if (folder is null)
        {
            return;
        }

        FolderTextBox.Text = folder;
        UpdateSharedFiles(refreshLog: false);
        TransferPreferences.Save(folder, SaveDirTextBox.Text.Trim());
        ReportFolderStats(folder);
        if (AutoStartCheckBox.IsChecked == true)
        {
            _ = StartServerAsync();
        }
    }

    private async void FolderTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        string folder = FolderTextBox.Text.Trim().Trim('"');
        UpdateSharedFiles(refreshLog: false);
        TransferPreferences.Save(folder, SaveDirTextBox.Text.Trim());
        ReportFolderStats(folder);
        await StartServerAsync();
    }

    private void ReportFolderStats(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        _ = Task.Run(() =>
        {
            long total = 0;
            int count = 0;
            try
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                {
                    count++;
                    try
                    {
                        total += new FileInfo(file).Length;
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
                _sendLogProgress.Report($"[目录统计] 共 {count} 个文件，总大小约 {NetworkService.HumanSize(total)}");
            }
            catch (Exception ex)
            {
                _sendLogProgress.Report($"[目录统计失败] {ex.Message}");
            }
        });
    }

    private static bool TryGetPort(TextBox textBox, out int port)
    {
        return int.TryParse(textBox.Text.Trim(), out port) && port is >= 1 and <= 65535;
    }

    private async Task StartServerAsync()
    {
        if (_server is not null)
        {
            LogSend("[提示] 文件传输服务已经在运行中");
            return;
        }

        string folder = FolderTextBox.Text.Trim().Trim('"');
        if (!Directory.Exists(folder))
        {
            MessageBox.Show(this, "请先选择或输入有效的文件夹路径。", "请选择文件夹",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!TryGetPort(SendPortTextBox, out int requestedPort))
        {
            MessageBox.Show(this, "端口必须是 1 至 65535 的数字。", "端口无效",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        StartButton.IsEnabled = false;
        SendStatusTextBlock.Text = "正在准备传输服务...";
        LogSend($"[准备] 共享目录：{folder}");
        LogSend("[准备] 若对方无法访问，请使用“放行防火墙端口（管理员）”");

        string servingDirectory = folder;
        try
        {
            if (ZipCheckBox.IsChecked == true)
            {
                SendStatusTextBlock.Text = "正在打包 ZIP，请稍候...";
                try
                {
                    servingDirectory = await Task.Run(() => CreateZipArchive(folder));
                    LogSend("[打包完成] ZIP 已生成，可通过浏览器下载");
                }
                catch (Exception ex)
                {
                    CleanupTempDirectory();
                    servingDirectory = folder;
                    LogSend($"[打包失败] {ex.Message}；将直接共享原文件夹");
                }
            }

            ShareServer? server = null;
            int actualPort = 0;
            Exception? lastError = null;
            foreach (int port in new[] { requestedPort, 8080, 8008, 9443, 18080 }.Distinct())
            {
                var candidate = new ShareServer(servingDirectory, _sendLogProgress);
                candidate.OutgoingProgress += OnOutgoingProgress;
                try
                {
                    actualPort = candidate.Start(port);
                    server = candidate;
                    if (port != requestedPort)
                    {
                        LogSend($"[端口调整] {requestedPort} 不可用，已改用 {actualPort}");
                    }
                    break;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    candidate.Stop();
                    LogSend($"[端口尝试] {port} 失败：{ex.Message}");
                }
            }

            if (server is null)
            {
                throw new IOException(lastError?.Message ?? "没有可用端口", lastError);
            }
            _server = server;
            _sharedDirectory = servingDirectory;
            SendPortTextBox.Text = actualPort.ToString();
            UpdateShareUrl();
            StartAdvertising();

            StopButton.IsEnabled = true;
            SendStatusTextBlock.Text = $"运行中  |  端口 {actualPort}  |  等待对方访问";
            LogSend($"[成功] HTTPS 服务已启动，监听 0.0.0.0:{actualPort}（支持所有本机网卡访问）");
        }
        catch (Exception ex)
        {
            _server?.Stop();
            _server = null;
            CleanupTempDirectory();
            SendStatusTextBlock.Text = "启动失败";
            TokenTextBlock.Text = "启动失败，见右侧日志";
            FingerprintTextBox.Text = "启动失败，见右侧日志";
            LogSend($"[启动失败] {ex.Message}");
            MessageBox.Show(this, $"无法启动服务：\n{ex.Message}", "启动失败",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            StartButton.IsEnabled = _server is null;
            StopButton.IsEnabled = _server is not null;
        }
    }

    private string CreateZipArchive(string sourceDirectory)
    {
        CleanupTempDirectory();
        string tempDirectory = Path.Combine(Path.GetTempPath(), "LeiWangShare_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        string baseName = new DirectoryInfo(sourceDirectory).Name;
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "shared_files";
        }
        string zipPath = Path.Combine(tempDirectory, baseName + ".zip");
        ZipFile.CreateFromDirectory(sourceDirectory, zipPath, CompressionLevel.Fastest, false);
        _tempDirectory = tempDirectory;
        return tempDirectory;
    }

    private async void StartServer_Click(object sender, RoutedEventArgs e)
    {
        await StartServerAsync();
    }

    private void StopServer_Click(object sender, RoutedEventArgs e)
    {
        StopServer();
    }

    private void StopServer()
    {
        bool wasRunning = _server is not null;
        _server?.Stop();
        _server = null;
        _discovery.StopAdvertising();
        foreach (OutgoingRow row in _outgoingRows)
        {
            if (!row.IsDone)
            {
                row.Finish();
            }
        }
        _outgoingMarks.Clear();
        UpdateSendQueueUi();
        CleanupTempDirectory();
        _currentShareUrl = string.Empty;
        UrlTextBlock.Text = wasRunning ? "已停止" : "尚未启动";
        TokenTextBlock.Text = "启动服务后生成";
        FingerprintTextBox.Text = "启动服务后生成";
        StartButton.IsEnabled = true;
        StopButton.IsEnabled = false;
        if (wasRunning)
        {
            SendStatusTextBlock.Text = "已停止";
            LogSend("[已停止] 文件传输服务已停止");
        }
    }

    private void CleanupTempDirectory()
    {
        if (string.IsNullOrWhiteSpace(_tempDirectory))
        {
            return;
        }

        try
        {
            if (Directory.Exists(_tempDirectory))
            {
                Directory.Delete(_tempDirectory, true);
            }
        }
        catch
        {
            // 临时文件仍被占用时由系统临时目录清理机制处理。
        }
        _tempDirectory = null;
    }

    private void UpdateShareUrl()
    {
        if (_server is null || UrlTextBlock is null)
        {
            return;
        }

        string ip = GetSelectedIp(SendIpComboBox, "192.168.10.1");
        _currentShareUrl = _server.BuildUrl(ip);
        UrlTextBlock.Text = _currentShareUrl;
        TokenTextBlock.Text = ShareServer.FormatToken(_server.Token);
        FingerprintTextBox.Text = _server.CertificateFingerprint;
    }

    private void RegenerateToken_Click(object sender, RoutedEventArgs e)
    {
        if (_server is null)
        {
            MessageBox.Show(this, "请先启动传输服务。", "尚未启动",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _server.RegenerateToken();
        UpdateShareUrl();
        SendStatusTextBlock.Text = "已生成新凭证，请重新复制访问地址";
        LogSend("[凭证] 已生成新凭证，旧凭证已立即失效");
    }

    private void CopyFingerprint_Click(object sender, RoutedEventArgs e)
    {
        if (_server is null || string.IsNullOrEmpty(_server.CertificateFingerprint))
        {
            MessageBox.Show(this, "请先启动传输服务。", "尚未启动",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Clipboard.SetText(_server.CertificateFingerprint);
        LogSend("[复制] 已复制 SHA-256 证书指纹");
    }

    private void CopyToken_Click(object sender, RoutedEventArgs e)
    {
        if (_server is null || string.IsNullOrEmpty(_server.Token))
        {
            MessageBox.Show(this, "请先启动传输服务。", "尚未启动",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Clipboard.SetText(ShareServer.FormatToken(_server.Token));
        LogSend("[复制] 已复制访问凭证");
    }

    private void CopyUrl_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentShareUrl))
        {
            MessageBox.Show(this, "请先启动传输服务。", "尚未启动",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Clipboard.SetText(_currentShareUrl);
        SendStatusTextBlock.Text = $"已复制访问地址：{_currentShareUrl}";
        LogSend($"[复制] {_currentShareUrl}");
    }

    private void LocalTest_Click(object sender, RoutedEventArgs e)
    {
        if (_server is null)
        {
            MessageBox.Show(this, "请先启动传输服务。", "尚未启动",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        OpenUrl(_server.BuildUrl("127.0.0.1"));
    }

    private void OpenSharedFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_sharedDirectory) && Directory.Exists(_sharedDirectory))
        {
            OpenFolder(_sharedDirectory);
        }
    }

    private void ConfigureSendIp_Click(object sender, RoutedEventArgs e)
    {
        ConfigureStaticIp(SendIpComboBox, "192.168.10.1", true);
    }

    private void ConfigureReceiveIp_Click(object sender, RoutedEventArgs e)
    {
        ConfigureStaticIp(ReceiveIpComboBox, "192.168.10.2", false);
    }

    private void ConfigureStaticIp(ComboBox comboBox, string ip, bool sending)
    {
        if (comboBox.SelectedItem is not AdapterItem adapter)
        {
            MessageBox.Show(this, "未检测到可用网卡。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string otherIp = sending ? "192.168.10.2" : "192.168.10.1";
        MessageBoxResult result = MessageBox.Show(this,
            $"即将把网卡：\n\n【{adapter.Name}】\n\n设置为：\nIP：{ip}\n掩码：255.255.255.0\n\n" +
            $"请确认选中的是网线或雷电线直连网卡，不要选错 Wi-Fi。对端建议使用 {otherIp}。\n" +
            "此操作需要管理员权限，会弹出 UAC 确认框。",
            "确认配置静态 IP", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            NetworkService.SetStaticIp(adapter.Name, ip);
            string message = $"[操作] 已请求管理员将网卡【{adapter.Name}】设为 {ip}，请稍后刷新 IP。";
            if (sending)
            {
                LogSend(message);
            }
            else
            {
                LogReceive(message);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"未能发起网卡配置：\n{ex.Message}", "操作失败",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void AddFirewallRule_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetPort(SendPortTextBox, out int port))
        {
            MessageBox.Show(this, "请输入有效端口号，例如 8000。", "端口错误",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            NetworkService.AddFirewallRule(port);
            LogSend($"[防火墙] 已请求管理员放行 TCP 端口 {port}，请在 UAC 窗口中确认。");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"未能发起防火墙配置：\n{ex.Message}", "操作失败",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string? GetBaseUrl()
    {
        string host = HostTextBox.Text.Trim();
        bool hasScheme = host.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         host.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        int port;
        string fingerprint;

        if (hasScheme)
        {
            if (!Uri.TryCreate(host, UriKind.Absolute, out Uri? address) ||
                address.Scheme != Uri.UriSchemeHttps || string.IsNullOrWhiteSpace(address.Host))
            {
                MessageBox.Show(this, "请粘贴以 https:// 开头的最新完整地址；当前版本已强制使用 HTTPS。", "地址错误",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }

            try
            {
                fingerprint = ReceiverService.GetCertificateFingerprint(address);
            }
            catch (InvalidOperationException ex)
            {
                MessageBox.Show(this, ex.Message, "缺少证书指纹",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }

            host = address.Host;
            port = address.Port;
            HostTextBox.Text = host;
            ReceivePortTextBox.Text = port.ToString();
            string[] segments = address.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            TokenTextBox.Text = segments.Length > 0 ? Uri.UnescapeDataString(segments[0]) : string.Empty;
            ReceiveFingerprintTextBox.Text = fingerprint;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                MessageBox.Show(this, "请输入发送端 IP，或粘贴发送端复制的完整地址。", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
            if (!TryGetPort(ReceivePortTextBox, out port))
            {
                MessageBox.Show(this, "端口必须是 1 至 65535 的数字。", "端口错误",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
            fingerprint = ReceiveFingerprintTextBox.Text.Trim()
                .Replace(":", string.Empty, StringComparison.Ordinal)
                .Replace("-", string.Empty, StringComparison.Ordinal)
                .Replace(" ", string.Empty, StringComparison.Ordinal)
                .ToUpperInvariant();
        }

        string token = TokenTextBox.Text.Trim().Replace("-", string.Empty, StringComparison.Ordinal);
        if (token.Length != 26)
        {
            MessageBox.Show(this, "请输入发送端的 26 位凭证，或直接粘贴最新完整地址。", "需要访问凭证",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        if (fingerprint.Length != 64 || fingerprint.Any(character => !Uri.IsHexDigit(character)))
        {
            MessageBox.Show(this, "请输入发送端的 64 位 SHA-256 证书指纹，或直接粘贴最新完整地址。", "需要证书指纹",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }

        string urlHost = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
        string url = $"https://{urlHost}:{port}/{Uri.EscapeDataString(token)}/#cert={fingerprint}";
        if (!Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            MessageBox.Show(this, "发送端地址格式无效。", "地址错误",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        return url;
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        string? baseUrl = GetBaseUrl();
        if (baseUrl is not null && await LoadDirectoryAsync(baseUrl))
        {
            _remoteRootUrl = baseUrl;
        }
    }

    private async Task<bool> LoadDirectoryAsync(string url)
    {
        ReceiveStatusTextBlock.Text = "正在连接发送端...";
        LogReceive($"[连接] 请求：{url}");

        try
        {
            List<RemoteItem> items = await _receiver.GetDirectoryAsync(url, _lifetimeCancellation.Token);
            _currentRemoteUrl = url;
            _remoteItems.Clear();
            foreach (RemoteItem item in items)
            {
                _remoteItems.Add(item);
            }

            RemotePathTextBlock.Text = $"远程路径：{url}";
            ReceiveStatusTextBlock.Text = $"已连接：{url}  |  共 {items.Count} 个项目";
            LogReceive($"[连接成功] 当前目录共 {items.Count} 个项目");
            return true;
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            if (!_isClosing)
            {
                ReceiveStatusTextBlock.Text = "连接失败";
                LogReceive($"[连接失败] {ex.Message}");
                MessageBox.Show(this,
                    $"{ex.Message}\n\n请检查：\n1. 发送端是否已启动\n2. IP、端口、凭证和证书指纹是否正确\n" +
                    "3. 两端是否处于同一网段\n4. 防火墙是否已放行\n5. 是否使用最新完整地址\n6. 是否因凭证连续错误被临时封禁",
                    "连接失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            return false;
        }
    }

    private async void ScanPorts_Click(object sender, RoutedEventArgs e)
    {
        if (_isScanning)
        {
            return;
        }

        string host = HostTextBox.Text.Trim();
        if (host.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            host.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (GetBaseUrl() is null)
            {
                return;
            }
            host = HostTextBox.Text.Trim();
        }

        if (string.IsNullOrWhiteSpace(host))
        {
            MessageBox.Show(this, "请输入发送端 IP，或粘贴完整访问地址。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _isScanning = true;
        ScanButton.IsEnabled = false;
        ConnectButton.IsEnabled = false;
        ReceiveStatusTextBlock.Text = "正在扫描端口 8000–8049...";
        LogReceive($"[扫描] 开始扫描 {host} 的 8000–8049 端口");

        try
        {
            for (int port = 8000; port <= 8049; port++)
            {
                if (await ReceiverService.TestPortAsync(host, port, _lifetimeCancellation.Token))
                {
                    ReceivePortTextBox.Text = port.ToString();
                    LogReceive($"[扫描成功] 发现发送端端口：{port}");
                    string? baseUrl = GetBaseUrl();
                    if (baseUrl is null)
                    {
                        ReceiveStatusTextBlock.Text = $"已发现端口 {port}，请输入发送端凭证后连接";
                        return;
                    }
                    if (await LoadDirectoryAsync(baseUrl))
                    {
                        _remoteRootUrl = baseUrl;
                    }
                    return;
                }
            }

            ReceiveStatusTextBlock.Text = "未发现发送端服务";
            LogReceive("[扫描失败] 8000–8049 端口未发现 HTTP/HTTPS 服务");
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
        finally
        {
            _isScanning = false;
            if (!_isClosing)
            {
                ScanButton.IsEnabled = true;
                ConnectButton.IsEnabled = true;
            }
        }
    }

    private async void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (_currentRemoteUrl is not null)
        {
            await LoadDirectoryAsync(_currentRemoteUrl);
        }
        else
        {
            string? baseUrl = GetBaseUrl();
            if (baseUrl is not null && await LoadDirectoryAsync(baseUrl))
            {
                _remoteRootUrl = baseUrl;
            }
        }
    }

    private async void GoParent_Click(object sender, RoutedEventArgs e)
    {
        if (_currentRemoteUrl is null || _remoteRootUrl is null)
        {
            return;
        }

        var current = new Uri(_currentRemoteUrl);
        string rootPath = new Uri(_remoteRootUrl).AbsolutePath;
        if (string.Equals(current.AbsolutePath.TrimEnd('/'), rootPath.TrimEnd('/'), StringComparison.Ordinal))
        {
            LogReceive("[提示] 已经是根目录");
            return;
        }
        await LoadDirectoryAsync(new Uri(current, "../").ToString());
    }

    private void OpenInBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (_currentRemoteUrl is null)
        {
            MessageBox.Show(this, "请先连接发送端。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        OpenUrl(_currentRemoteUrl);
    }

    private void ChooseSaveDir_Click(object sender, RoutedEventArgs e)
    {
        string? directory = SelectFolder(this, "选择本地保存目录", SaveDirTextBox.Text);
        if (directory is not null)
        {
            SaveDirTextBox.Text = directory;
        }
    }

    private string? GetSaveDirectory()
    {
        string directory = SaveDirTextBox.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(directory))
        {
            MessageBox.Show(this, "请先设置本地保存目录。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }

        try
        {
            Directory.CreateDirectory(directory);
            return directory;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"无法创建或访问保存目录：\n{ex.Message}", "目录错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
    }

    private void OpenSaveDir_Click(object sender, RoutedEventArgs e)
    {
        string directory = SaveDirTextBox.Text.Trim().Trim('"');
        if (Directory.Exists(directory))
        {
            OpenFolder(directory);
        }
        else
        {
            MessageBox.Show(this, $"保存目录还不存在：\n{directory}", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void FilesDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(FilesDataGrid, source) is not DataGridRow ||
            FilesDataGrid.SelectedItem is not RemoteItem item)
        {
            return;
        }

        if (item.IsDirectory)
        {
            await LoadDirectoryAsync(item.Url);
        }
        else
        {
            DownloadItems([item]);
        }
    }

    private void DownloadSelected_Click(object sender, RoutedEventArgs e)
    {
        var items = FilesDataGrid.SelectedItems.Cast<RemoteItem>().ToList();
        if (items.Count == 0)
        {
            MessageBox.Show(this, "请先在列表中选择要下载的文件或文件夹。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DownloadItems(items);
    }

    private void DownloadAll_Click(object sender, RoutedEventArgs e)
    {
        if (_remoteItems.Count == 0)
        {
            MessageBox.Show(this, "当前列表为空，请先连接发送端。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DownloadItems(_remoteItems.ToList());
    }

    /// <summary>把选中的文件与文件夹加入传输队列，队列在后台依次下载、校验，并支持暂停与取消。</summary>
    private void DownloadItems(IReadOnlyCollection<RemoteItem> items)
    {
        string? saveDirectory = GetSaveDirectory();
        if (saveDirectory is null)
        {
            return;
        }

        _receiveQueue.Verify = VerifyHashCheckBox.IsChecked == true;
        _receiveQueue.SkipDuplicates = SkipDuplicateCheckBox.IsChecked == true;
        _receiveQueue.Enqueue(items, saveDirectory);

        TransferPreferences.Save(FolderTextBox.Text.Trim(), saveDirectory);
        ReceiveStatusTextBlock.Text = $"已加入传输队列：{items.Count} 项";
        LogReceive($"[队列] 已加入 {items.Count} 项，保存到：{saveDirectory}");
    }

    private void UpdateQueueUi()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(UpdateQueueUi);
            return;
        }

        ReceiveQueueProgress.Value = _receiveQueue.OverallPercent;
        ReceiveQueueSummary.Text = _receiveQueue.Items.Count == 0
            ? "选择文件后开始下载"
            : _receiveQueue.Summary;
    }

    private void QueuePause_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TransferTask task)
        {
            _receiveQueue.Pause(task);
        }
    }

    private void QueueResume_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TransferTask task)
        {
            _receiveQueue.Resume(task);
        }
    }

    private void QueueCancel_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TransferTask task)
        {
            _receiveQueue.Cancel(task);
        }
    }

    private void QueueCancelAll_Click(object sender, RoutedEventArgs e)
    {
        _receiveQueue.CancelAll();
    }

    private void QueueClearFinished_Click(object sender, RoutedEventArgs e)
    {
        _receiveQueue.ClearFinished();
    }

    // ------------------------------------------------------------------
    // 左侧可收起设置栏
    // ------------------------------------------------------------------
    private void ToggleSendSidebar_Click(object sender, RoutedEventArgs e)
    {
        _sendSidebarOpen = !_sendSidebarOpen;
        ApplySidebarState(SendSidebar, SendSidebarColumn, SendSidebarToggleGlyph, _sendSidebarOpen);
    }

    private void ToggleReceiveSidebar_Click(object sender, RoutedEventArgs e)
    {
        _receiveSidebarOpen = !_receiveSidebarOpen;
        ApplySidebarState(ReceiveSidebar, ReceiveSidebarColumn, ReceiveSidebarToggleGlyph, _receiveSidebarOpen);
    }

    private static void ApplySidebarState(
        FrameworkElement sidebar, ColumnDefinition column, TextBlock glyph, bool open)
    {
        sidebar.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        column.Width = new GridLength(open ? 332 : 0);
        glyph.Text = open ? "\uE76B" : "\uE76C";
    }

    // ------------------------------------------------------------------
    // 共享目录列表
    // ------------------------------------------------------------------
    private void RefreshSharedFiles_Click(object sender, RoutedEventArgs e)
    {
        UpdateSharedFiles();
    }

    /// <summary>把共享目录的顶层内容读到中间列表，文件夹在前并显示大小与修改时间。</summary>
    private void UpdateSharedFiles(bool refreshLog = true)
    {
        string folder = FolderTextBox.Text.Trim().Trim('"');
        _sharedItems.Clear();

        if (!Directory.Exists(folder))
        {
            SharedSummaryText.Text = "尚未选择文件夹";
            return;
        }

        SharedSummaryText.Text = "正在读取…";
        _ = Task.Run(() =>
        {
            var items = new List<SharedFileItem>();
            long totalBytes = 0;
            int fileCount = 0;
            string? error = null;
            try
            {
                var info = new DirectoryInfo(folder);
                foreach (DirectoryInfo directory in info.EnumerateDirectories()
                             .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    items.Add(new SharedFileItem
                    {
                        Name = directory.Name,
                        FullPath = directory.FullName,
                        IsDirectory = true,
                        Modified = directory.LastWriteTimeUtc
                    });
                }

                foreach (FileInfo file in info.EnumerateFiles()
                             .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    try
                    {
                        totalBytes += file.Length;
                        fileCount++;
                        items.Add(new SharedFileItem
                        {
                            Name = file.Name,
                            FullPath = file.FullName,
                            Size = file.Length,
                            Modified = file.LastWriteTimeUtc
                        });
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            _ = Dispatcher.BeginInvoke(() =>
            {
                _sharedItems.Clear();
                foreach (SharedFileItem item in items)
                {
                    _sharedItems.Add(item);
                }
                SharedSummaryText.Text = error is null
                    ? $"{fileCount} 个文件  ·  {NetworkService.HumanSize(totalBytes)}  ·  双击可用资源管理器打开"
                    : $"读取失败：{error}";
            });
        });

        if (refreshLog)
        {
            LogSend($"[共享目录] 已刷新：{folder}");
        }
    }

    private void SharedFilesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(SharedFilesGrid, source) is not DataGridRow ||
            SharedFilesGrid.SelectedItem is not SharedFileItem item)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = item.FullPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LogSend($"[打开失败] {ex.Message}");
        }
    }

    private void SharedDrop_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>把文件夹拖进来即可切换共享目录，并可按设置自动启动服务。</summary>
    private async void SharedDrop_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
        {
            return;
        }

        string? folder = paths.FirstOrDefault(Directory.Exists);
        if (folder is null)
        {
            folder = Path.GetDirectoryName(paths[0]);
        }
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return;
        }

        FolderTextBox.Text = folder;
        UpdateSharedFiles(refreshLog: false);
        TransferPreferences.Save(folder, SaveDirTextBox.Text.Trim());
        LogSend($"[拖放] 已切换共享目录：{folder}");

        if (AutoStartCheckBox.IsChecked == true)
        {
            await StartServerAsync();
        }
    }

    // ------------------------------------------------------------------
    // 自动发现
    // ------------------------------------------------------------------
    private void UpdateDiscoveredDevices()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(UpdateDiscoveredDevices);
            return;
        }

        IReadOnlyList<DiscoveredDevice> devices = _discovery.Devices;
        DiscoveredList.ItemsSource = devices;
        DiscoveryHintText.Text = devices.Count == 0
            ? "正在监听局域网广播… 发送端启动共享后会自动出现在这里"
            : $"发现 {devices.Count} 台正在共享的电脑，点击即可填入地址";
    }

    /// <summary>点击发现到的发送端：自动填入地址、端口与指纹；对方允许自动配对时连凭证一起填好。</summary>
    private void DiscoveredDevice_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not DiscoveredDevice device)
        {
            return;
        }

        HostTextBox.Text = device.Address;
        ReceivePortTextBox.Text = device.Port.ToString();
        if (device.Fingerprint.Length == 64)
        {
            ReceiveFingerprintTextBox.Text = device.Fingerprint;
        }
        if (!string.IsNullOrEmpty(device.Token))
        {
            TokenTextBox.Text = ShareServer.FormatToken(device.Token);
        }

        ReceiveStatusTextBlock.Text = string.IsNullOrEmpty(device.Token)
            ? $"已填入 {device.Name} 的地址与指纹，粘贴凭证即可连接"
            : $"已填入 {device.Name} 的完整连接信息，可直接连接";
        LogReceive($"[自动发现] {device.Name} {device.Address}:{device.Port}");
    }

    private void StartAdvertising()
    {
        _discovery.StartAdvertising(() =>
        {
            ShareServer? server = _server;
            if (server is null || !server.IsRunning)
            {
                return null;
            }
            return new AdvertisePayload(
                "leiwang/1", _discovery.LocalId, Environment.MachineName,
                server.Port, server.CertificateFingerprint,
                _allowAutoPair ? server.Token : null);
        });
    }

    private void AutoPairSwitch_Changed(object sender, RoutedEventArgs e)
    {
        _allowAutoPair = AutoPairCheckBox.IsChecked == true;
    }

    // ------------------------------------------------------------------
    // 发送端传输队列：对方正在下载的文件
    // ------------------------------------------------------------------
    private void OnOutgoingProgress(OutgoingUpdate update)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_outgoingIndex.TryGetValue(update.Id, out OutgoingRow? row))
            {
                row = new OutgoingRow(update.FileName, update.Remote);
                _outgoingIndex[update.Id] = row;
                _outgoingRows.Insert(0, row);
            }

            if (update.Finished)
            {
                row.Finish();
                _outgoingMarks.Remove(update.Id);
            }
            else
            {
                string speedText = string.Empty;
                if (_outgoingMarks.TryGetValue(update.Id, out (long Sent, long Tick) mark))
                {
                    double seconds = Math.Max(1, Environment.TickCount64 - mark.Tick) / 1000.0;
                    double speed = (update.Sent - mark.Sent) / seconds;
                    if (speed > 0)
                    {
                        speedText = NetworkService.HumanSize((long)speed) + "/s";
                    }
                }
                _outgoingMarks[update.Id] = (update.Sent, Environment.TickCount64);
                row.Report(update.Sent, update.Total, speedText);
            }

            UpdateSendQueueUi();
        });
    }

    private void UpdateSendQueueUi()
    {
        int active = _outgoingRows.Count(row => !row.IsDone);
        SendQueueSummary.Text = _outgoingRows.Count == 0
            ? "对方下载时这里会显示实时进度"
            : active > 0
                ? $"{active} 个文件正在被下载"
                : $"{_outgoingRows.Count} 个文件已完成";
        SendQueueProgress.Value = _outgoingRows.Count == 0
            ? 0
            : _outgoingRows.Average(row => row.Progress);
    }

    private void SendQueueClear_Click(object sender, RoutedEventArgs e)
    {
        for (int index = _outgoingRows.Count - 1; index >= 0; index--)
        {
            if (_outgoingRows[index].IsDone)
            {
                _outgoingRows.RemoveAt(index);
            }
        }
        UpdateSendQueueUi();
    }

    // ------------------------------------------------------------------
    // 列表排序：文件夹优先，名称按自然排序
    // ------------------------------------------------------------------
    private void SharedFilesGrid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        ApplySort(SharedFilesGrid, e);
    }

    private void FilesDataGrid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        ApplySort(FilesDataGrid, e);
    }

    private static void ApplySort(DataGrid grid, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        string property = e.Column.SortMemberPath;
        ListSortDirection direction = e.Column.SortDirection != ListSortDirection.Ascending
            ? ListSortDirection.Ascending
            : ListSortDirection.Descending;

        foreach (DataGridColumn column in grid.Columns)
        {
            column.SortDirection = null;
        }
        e.Column.SortDirection = direction;

        if (CollectionViewSource.GetDefaultView(grid.ItemsSource) is ListCollectionView view)
        {
            view.CustomSort = new FileEntryComparer(property, direction);
        }
    }

    private static void OpenUrl(string url)
    {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private static void OpenFolder(string path)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{path}\"",
            UseShellExecute = true
        });
    }

    private void LogSend(string message)
    {
        AppendLog(SendLogTextBox, message);
    }

    private void LogReceive(string message)
    {
        AppendLog(ReceiveLogTextBox, message);
    }

    private void AppendLog(TextBox textBox, string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => AppendLog(textBox, message));
            return;
        }
        textBox.AppendText(message + Environment.NewLine);
        textBox.ScrollToEnd();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyRoundedWindowCorners();
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            source.AddHook(WindowMessageHook);
        }
    }

    /// <summary>
    /// 拖动或缩放窗口时暂停界面渲染，让窗口紧跟鼠标；松开后恢复。
    /// 只暂停画面刷新，文件传输服务、下载等后台任务继续运行。
    /// </summary>
    private IntPtr WindowMessageHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmEnterSizeMove:
                Backdrop.SuspendRendering();
                break;
            case WmExitSizeMove:
                Backdrop.ResumeRendering();
                break;
        }
        return IntPtr.Zero;
    }

    private void ApplyRoundedWindowCorners()
    {
        try
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }
            int preference = 2; // DWMWCP_ROUND：Windows 11 圆角，旧系统会忽略该属性
            _ = DwmSetWindowAttribute(handle, 33, ref preference, sizeof(int));
        }
        catch
        {
            // 圆角只影响观感，失败时保持系统默认窗口样式。
        }
    }

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MaximizeWindow_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void MainWindow_StateChanged(object sender, EventArgs e)
    {
        if (MaximizeGlyph is null)
        {
            return;
        }
        MaximizeGlyph.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    // ------------------------------------------------------------------
    // 外观设置：主题 / 配色 / 液态动效（实时生效、自动保存）
    // ------------------------------------------------------------------
    private void BuildPaletteSwatches()
    {
        Style? swatchStyle = TryFindResource("SwatchStyle") as Style;
        foreach (PaletteDefinition palette in PaletteCatalog.All)
        {
            var gradient = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1)
            };
            gradient.GradientStops.Add(new GradientStop(ThemeTokens.Parse(palette.Accent), 0.0));
            gradient.GradientStops.Add(new GradientStop(ThemeTokens.Parse(palette.Accent2), 0.55));
            gradient.GradientStops.Add(new GradientStop(ThemeTokens.Parse(palette.Accent3), 1.0));
            gradient.Freeze();

            var swatch = new RadioButton
            {
                Style = swatchStyle,
                GroupName = "Palette",
                Tag = palette.Id,
                Content = palette.Name,
                Background = gradient,
                ToolTip = palette.Description,
                Margin = new Thickness(0, 0, 8, 8),
                Height = 40
            };
            swatch.Checked += PaletteSwatch_Checked;
            _paletteSwatches.Add(swatch);
            PalettePanel.Children.Add(swatch);
        }
    }

    private void UpdatePaletteSelection(string paletteId)
    {
        string normalized = PaletteCatalog.Get(paletteId).Id;
        foreach (RadioButton swatch in _paletteSwatches)
        {
            swatch.IsChecked = string.Equals(swatch.Tag as string, normalized, StringComparison.Ordinal);
        }
    }

    /// <summary>把当前设置回填到设置面板控件（程序化修改时不会触发应用逻辑）。</summary>
    private void SyncAppearanceUi()
    {
        _appearanceSyncing = true;
        try
        {
            AppearanceSettings settings = AppearanceManager.Current;
            ThemeDarkRadio.IsChecked = settings.Theme == AppearanceTheme.Dark;
            ThemeLightRadio.IsChecked = settings.Theme == AppearanceTheme.Light;
            ThemeSystemRadio.IsChecked = settings.Theme == AppearanceTheme.System;
            BackdropAuroraRadio.IsChecked = settings.Backdrop == BackdropMode.Aurora;
            BackdropSilkRadio.IsChecked = settings.Backdrop == BackdropMode.Silk;
            BackdropNebulaRadio.IsChecked = settings.Backdrop == BackdropMode.Nebula;
            SpeedSlider.Value = Math.Round(settings.Speed * 100.0);
            IntensitySlider.Value = Math.Round(settings.Intensity * 100.0);
            GlassSlider.Value = Math.Round(settings.GlassOpacity * 100.0);
            ReduceMotionSwitch.IsChecked = settings.ReduceMotion;
            UpdatePaletteSelection(settings.PaletteId);
        }
        finally
        {
            _appearanceSyncing = false;
        }
    }

    /// <summary>从设置面板读取全部选项并应用（会立即刷新界面与浏览器目录页，并自动保存）。</summary>
    private void ApplyAppearanceFromUi()
    {
        if (_appearanceSyncing)
        {
            return;
        }
        AppearanceSettings settings = AppearanceManager.Current.Clone();
        settings.Theme = ThemeDarkRadio.IsChecked == true
            ? AppearanceTheme.Dark
            : ThemeLightRadio.IsChecked == true
                ? AppearanceTheme.Light
                : AppearanceTheme.System;
        settings.Backdrop = BackdropAuroraRadio.IsChecked == true
            ? BackdropMode.Aurora
            : BackdropSilkRadio.IsChecked == true
                ? BackdropMode.Silk
                : BackdropMode.Nebula;
        string? paletteId = _paletteSwatches
            .FirstOrDefault(swatch => swatch.IsChecked == true)?.Tag as string;
        if (!string.IsNullOrEmpty(paletteId))
        {
            settings.PaletteId = paletteId;
        }
        settings.Speed = SpeedSlider.Value / 100.0;
        settings.Intensity = IntensitySlider.Value / 100.0;
        settings.GlassOpacity = GlassSlider.Value / 100.0;
        settings.ReduceMotion = ReduceMotionSwitch.IsChecked == true;
        AppearanceManager.Apply(settings);
    }

    private void AppearanceButton_Click(object sender, RoutedEventArgs e)
    {
        SetAppearancePanelOpen(!_appearancePanelOpen);
    }

    private void CloseAppearance_Click(object sender, RoutedEventArgs e)
    {
        SetAppearancePanelOpen(false);
    }

    private void AppearanceScrim_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        SetAppearancePanelOpen(false);
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _appearancePanelOpen)
        {
            SetAppearancePanelOpen(false);
            e.Handled = true;
        }
    }

    private void ThemeRadio_Checked(object sender, RoutedEventArgs e)
    {
        ApplyAppearanceFromUi();
    }

    private void BackdropRadio_Checked(object sender, RoutedEventArgs e)
    {
        ApplyAppearanceFromUi();
    }

    private void PaletteSwatch_Checked(object sender, RoutedEventArgs e)
    {
        ApplyAppearanceFromUi();
    }

    private void SpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        ApplyAppearanceFromUi();
    }

    private void IntensitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        ApplyAppearanceFromUi();
    }

    private void GlassSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        ApplyAppearanceFromUi();
    }

    private void ReduceMotionSwitch_Changed(object sender, RoutedEventArgs e)
    {
        ApplyAppearanceFromUi();
    }

    private void ResetAppearance_Click(object sender, RoutedEventArgs e)
    {
        AppearanceManager.ResetToDefault();
        SyncAppearanceUi();
    }

    private void SetAppearancePanelOpen(bool open)
    {
        if (_appearancePanelOpen == open)
        {
            return;
        }
        _appearancePanelOpen = open;

        // 抽屉动画期间暂停液态背景逐帧重绘、并临时摘掉大半径投影：
        // 这两者都会抢占动画的渲染时间，导致开合看起来帧率很低。
        Backdrop.SuspendRendering();
        Effect? shadow = AppearancePanel.GlassShadow;
        AppearancePanel.GlassShadow = null;

        if (open)
        {
            SyncAppearanceUi();
            AppearanceOverlay.Visibility = Visibility.Visible;
            AppearanceScrim.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            AppearancePanel.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            AppearancePanelTransform.BeginAnimation(TranslateTransform.XProperty, null);
            AppearancePanelTransform.X = 34;
            AppearancePanelTransform.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(0, TimeSpan.FromMilliseconds(240))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            _ = RestorePanelChromeAsync(shadow, resumeBackdrop: false);
            return;
        }

        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fade.Completed += (_, _) =>
        {
            if (!_appearancePanelOpen)
            {
                AppearanceOverlay.Visibility = Visibility.Collapsed;
            }
        };
        AppearanceScrim.BeginAnimation(OpacityProperty, fade);
        AppearancePanel.BeginAnimation(OpacityProperty, fade);
        AppearancePanelTransform.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(36, TimeSpan.FromMilliseconds(170))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            });
        _ = RestorePanelChromeAsync(shadow, resumeBackdrop: true);
    }

    /// <summary>动画结束后把投影与背景重绘恢复，避免一直停用。</summary>
    private async Task RestorePanelChromeAsync(Effect? shadow, bool resumeBackdrop)
    {
        try
        {
            await Task.Delay(260);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        if (_isClosing)
        {
            return;
        }

        AppearancePanel.GlassShadow = shadow;
        if (resumeBackdrop && !_appearancePanelOpen)
        {
            Backdrop.ResumeRendering();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_receiveQueue.HasActiveTasks && !_isClosing)
        {
            MessageBoxResult result = MessageBox.Show(this,
                "接收端还有排队中的文件，确定要退出吗？", "确认退出",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }

        _isClosing = true;
        _lifetimeCancellation.Cancel();
        _receiveQueue.Dispose();
        _discovery.Dispose();
        StopServer();
        _syncthing?.Dispose();
        AppearanceManager.Flush();
        base.OnClosing(e);
    }
}
