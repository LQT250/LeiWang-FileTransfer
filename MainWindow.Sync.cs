using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LeiWang;

/// <summary>同步页里的文件条目，供列表与预览使用。</summary>
public sealed class SyncEntry
{
    public required string Name { get; init; }
    public required bool IsDirectory { get; init; }
    public long Size { get; init; }

    public string Display => IsDirectory ? Name + " /" : Name;
    public string Detail => IsDirectory ? "文件夹" : NetworkService.HumanSize(Size);
}

/// <summary>主窗口的「文件夹同步 · 预览」部分：内置 Syncthing 的启停、配对、浏览与预览。</summary>
public partial class MainWindow
{
    private readonly ObservableCollection<SyncEntry> _syncEntries = [];
    /// <summary>同步页可见时定时刷新状态，避免界面上的「已连接 / 已同步」停留在旧结果。</summary>
    private readonly DispatcherTimer _syncStatusTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private SyncthingService? _syncthing;
    private string _syncPrefix = string.Empty;
    private string? _syncFolder;
    private bool _syncStarting;

    private static string SyncSettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LeiWang", "sync.json");

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        // 后台先把同步引擎拉起来，这样即使用户停留在传输页，文件夹也会保持同步。
        _ = EnsureSyncEngineAsync();
    }

    private async Task EnsureSyncEngineAsync()
    {
        if (_syncStarting || _syncthing is { IsRunning: true })
        {
            return;
        }
        _syncStarting = true;
        try
        {
            _syncthing ??= new SyncthingService();
            if (!_syncthing.IsRunning)
            {
                await _syncthing.StartAsync();
            }
            if (!string.IsNullOrEmpty(_syncthing.MyDeviceId))
            {
                LocalDeviceIdTextBox.Text = _syncthing.MyDeviceId;
            }
            if (_syncFolder is null)
            {
                _syncFolder = LoadSyncFolder();
                if (_syncFolder is not null && Directory.Exists(_syncFolder))
                {
                    SyncFolderTextBox.Text = _syncFolder;
                    await _syncthing.EnsureFolderAsync(_syncFolder, "雷网同步");
                    SyncFolderStatusText.Text = "同步中：" + _syncFolder;
                }
            }
            await RefreshSyncStatusAsync();
        }
        catch (Exception ex)
        {
            SyncDeviceStatusText.Text = "同步引擎启动失败：" + ex.Message;
        }
        finally
        {
            _syncStarting = false;
        }
    }

    private static string? LoadSyncFolder()
    {
        try
        {
            if (!File.Exists(SyncSettingsPath))
            {
                return null;
            }
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(SyncSettingsPath));
            return document.RootElement.TryGetProperty("folder", out JsonElement folder)
                ? folder.GetString()
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void SaveSyncFolder(string? folder)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SyncSettingsPath)!);
            File.WriteAllText(SyncSettingsPath, JsonSerializer.Serialize(new { folder }));
        }
        catch (IOException)
        {
            // 配置保存失败不影响本次同步。
        }
    }

    // ------------------------------------------------------------------
    // 导航
    // ------------------------------------------------------------------
    private void OpenTransfer_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => ShowTransfer();

    private void OpenSync_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => ShowSync();

    private void BackHome_Click(object sender, RoutedEventArgs e)
    {
        HomePage.Visibility = Visibility.Visible;
        MainTabs.Visibility = Visibility.Collapsed;
        SyncPage.Visibility = Visibility.Collapsed;
        HomeButton.Visibility = Visibility.Collapsed;
        HeaderSubtitle.Text = "局域网 / 网线 / 雷电线直连";
        _syncStatusTimer.Stop();
    }

    private void ShowTransfer()
    {
        HomePage.Visibility = Visibility.Collapsed;
        SyncPage.Visibility = Visibility.Collapsed;
        MainTabs.Visibility = Visibility.Visible;
        HomeButton.Visibility = Visibility.Visible;
        HeaderSubtitle.Text = "文件传输";
        _syncStatusTimer.Stop();
    }

    private void ShowSync()
    {
        HomePage.Visibility = Visibility.Collapsed;
        MainTabs.Visibility = Visibility.Collapsed;
        SyncPage.Visibility = Visibility.Visible;
        HomeButton.Visibility = Visibility.Visible;
        HeaderSubtitle.Text = "文件夹同步 · 预览";
        _syncStatusTimer.Tick -= SyncStatusTimer_Tick;
        _syncStatusTimer.Tick += SyncStatusTimer_Tick;
        _syncStatusTimer.Start();
        _ = EnsureSyncEngineAsync();
        _ = RefreshSyncBrowseAsync();
        _ = RefreshTrashAsync();
    }

    private void SyncStatusTimer_Tick(object? sender, EventArgs e)
    {
        if (SyncPage.Visibility != Visibility.Visible || _syncStarting)
        {
            return;
        }
        _ = RefreshSyncStatusAsync();
    }

    // ------------------------------------------------------------------
    // 配对与文件夹
    // ------------------------------------------------------------------
    private void CopyDeviceId_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(LocalDeviceIdTextBox.Text))
        {
            return;
        }
        try
        {
            Clipboard.SetText(LocalDeviceIdTextBox.Text.Trim());
            SyncDeviceStatusText.Text = "本机设备 ID 已复制，发给另一台电脑。";
        }
        catch (Exception)
        {
            SyncDeviceStatusText.Text = "复制失败，请手动选中文本复制。";
        }
    }

    private async void ConnectDevice_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await EnsureSyncEngineAsync();
            if (_syncthing is not { IsRunning: true })
            {
                SyncDeviceStatusText.Text = "同步引擎未运行。";
                return;
            }
            string deviceId = RemoteDeviceIdTextBox.Text.Trim();
            if (deviceId.Length < 20)
            {
                SyncDeviceStatusText.Text = "请输入对方电脑显示的完整设备 ID。";
                return;
            }
            SyncDeviceStatusText.Text = "正在添加设备…";
            await _syncthing.AddDeviceAsync(deviceId, "另一台电脑");
            RemoteDeviceIdTextBox.Text = string.Empty;
            SyncDeviceStatusText.Text = "已添加。请在对方电脑上也添加本机设备 ID，随后自动开始同步。";
            await RefreshSyncStatusAsync();
        }
        catch (Exception ex)
        {
            SyncDeviceStatusText.Text = "添加失败：" + ex.Message;
        }
    }

    private async void ChooseSyncFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择要同步的文件夹" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        SyncFolderTextBox.Text = dialog.FolderName;
        await StartSyncFolderCoreAsync(dialog.FolderName);
    }

    private async void StartSyncFolder_Click(object sender, RoutedEventArgs e)
    {
        string folder = SyncFolderTextBox.Text.Trim();
        if (string.IsNullOrEmpty(folder))
        {
            SyncFolderStatusText.Text = "请先选择要同步的文件夹。";
            return;
        }
        await StartSyncFolderCoreAsync(folder);
    }

    private async Task StartSyncFolderCoreAsync(string folder)
    {
        try
        {
            _syncFolder = folder;
            SaveSyncFolder(folder);
            SyncFolderStatusText.Text = "正在准备同步…";
            await EnsureSyncEngineAsync();
            if (_syncthing is not { IsRunning: true })
            {
                SyncFolderStatusText.Text = "同步引擎未运行，无法开始同步。";
                return;
            }
            await _syncthing.EnsureFolderAsync(folder, "雷网同步");
            SyncFolderStatusText.Text = "同步中：" + folder;
            _syncPrefix = string.Empty;
            await RefreshSyncBrowseAsync();
        }
        catch (Exception ex)
        {
            SyncFolderStatusText.Text = "同步失败：" + ex.Message;
        }
    }

    private async Task RefreshSyncStatusAsync()
    {
        if (_syncthing is not { IsRunning: true })
        {
            return;
        }
        try
        {
            JsonElement status = await _syncthing.GetFolderStatusAsync();
            long needBytes = status.TryGetProperty("needBytes", out JsonElement need) ? need.GetInt64() : 0;
            long localBytes = status.TryGetProperty("localBytes", out JsonElement local) ? local.GetInt64() : 0;
            int needItems = status.TryGetProperty("needTotalItems", out JsonElement items) ? items.GetInt32() : 0;

            List<(string Id, string Name, bool Paused)> devices = await _syncthing.GetDevicesAsync();
            var peers = devices
                .Where(d => d.Id != _syncthing.MyDeviceId)
                .Select(d => d.Id)
                .ToList();

            if (peers.Count == 0)
            {
                SyncDeviceStatusText.Text = "还没有添加另一台电脑：把卡片 01 的设备 ID 发给对方，两端互相添加";
                SyncFolderStatusText.Text = $"本机已扫描 {NetworkService.HumanSize(localBytes)}，等待对方连接";
                return;
            }

            int online = await _syncthing.GetOnlineDeviceCountAsync();
            if (online == 0)
            {
                SyncDeviceStatusText.Text = $"已配对 {peers.Count} 台电脑，但对方不在线：确认两台电脑在同一网络、防火墙已放行 22000";
                SyncFolderStatusText.Text = $"本机已扫描 {NetworkService.HumanSize(localBytes)}，等待对方上线";
                return;
            }

            // 设备连上还不够：对方也必须建立同一个共享文件夹，否则永远不会传文件。
            string? remoteState = await _syncthing.GetRemoteFolderStateAsync(peers[0]);
            bool remoteHasFolder = !string.Equals(remoteState, "unknown", StringComparison.OrdinalIgnoreCase);

            SyncDeviceStatusText.Text = remoteHasFolder
                ? $"已连接 {online} 台电脑" + (needItems > 0 ? "，正在后台传输…" : "，内容已保持一致")
                : $"已连接 {online} 台电脑，但对方还没有选择同步文件夹（两端都要选一次）";

            SyncFolderStatusText.Text = !remoteHasFolder
                ? $"本机共 {NetworkService.HumanSize(localBytes)}，等待对方选择同一个文件夹"
                : needItems > 0
                    ? $"同步中：还有 {needItems} 项待传输（{NetworkService.HumanSize(needBytes)}）"
                    : $"已同步完成，本机共 {NetworkService.HumanSize(localBytes)}";
        }
        catch (Exception)
        {
            // 状态查询失败时保留上次文本。
        }
    }

    // ------------------------------------------------------------------
    // 浏览与预览
    // ------------------------------------------------------------------
    private async void SyncBackFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_syncPrefix))
        {
            return;
        }
        int index = _syncPrefix.TrimEnd('/').LastIndexOf('/');
        _syncPrefix = index < 0 ? string.Empty : _syncPrefix[..index];
        await RefreshSyncBrowseAsync();
    }

    private async void RefreshSyncBrowse_Click(object sender, RoutedEventArgs e) => await RefreshSyncBrowseAsync();

    private async Task RefreshSyncBrowseAsync()
    {
        SyncthingService? engine = _syncthing;
        _syncEntries.Clear();
        if (engine is not { IsRunning: true })
        {
            SyncBrowsePathText.Text = "同步引擎未运行";
            return;
        }
        try
        {
            _syncFolder ??= await engine.GetFolderPathAsync();
            JsonElement items = await engine.BrowseAsync(_syncPrefix);
            if (items.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in items.EnumerateArray())
                {
                    string name = item.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? "" : "";
                    string type = item.TryGetProperty("type", out JsonElement t) ? t.GetString() ?? "" : "";
                    long size = item.TryGetProperty("size", out JsonElement s) ? s.GetInt64() : 0;
                    _syncEntries.Add(new SyncEntry
                    {
                        Name = name,
                        IsDirectory = type.Contains("DIRECTORY", StringComparison.Ordinal),
                        Size = size,
                    });
                }
            }
            SyncFileListBox.ItemsSource = _syncEntries;
            SyncBrowsePathText.Text = string.IsNullOrEmpty(_syncPrefix)
                ? (_syncFolder is null ? "未选择文件夹" : "根目录")
                : "/" + _syncPrefix;
        }
        catch (Exception ex)
        {
            SyncBrowsePathText.Text = "读取目录失败：" + ex.Message;
        }
    }

    private async void SyncFileListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SyncFileListBox.SelectedItem is not SyncEntry entry)
        {
            return;
        }
        ShowPreviewHint("正在加载预览…");
        try
        {
            if (entry.IsDirectory)
            {
                ShowPreviewHint("文件夹：" + entry.Name + "（双击进入）");
                return;
            }
            if (_syncFolder is null)
            {
                ShowPreviewHint("尚未选择同步文件夹");
                return;
            }
            string fullPath = _syncPrefix.Length == 0
                ? Path.Combine(_syncFolder, entry.Name)
                : Path.Combine(_syncFolder, _syncPrefix.Replace('/', Path.DirectorySeparatorChar), entry.Name);
            await PreviewFileAsync(fullPath, entry);
        }
        catch (Exception ex)
        {
            ShowPreviewHint("预览失败：" + ex.Message);
        }
    }

    private void ShowPreviewHint(string text)
    {
        PreviewImage.Visibility = Visibility.Collapsed;
        PreviewTextBox.Visibility = Visibility.Collapsed;
        PreviewHintText.Visibility = Visibility.Visible;
        PreviewHintText.Text = text;
        PreviewTitleText.Text = "预览";
    }

    private async Task PreviewFileAsync(string path, SyncEntry entry)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        string[] imageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".ico"];
        string[] textExtensions =
        [
            ".txt", ".md", ".log", ".json", ".xml", ".csv", ".ini", ".yml", ".yaml", ".config",
            ".cs", ".py", ".js", ".ts", ".html", ".css", ".bat", ".ps1", ".java", ".c", ".h", ".cpp",
        ];

        if (imageExtensions.Contains(extension))
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 1000;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            PreviewImage.Source = image;
            PreviewImage.Visibility = Visibility.Visible;
            PreviewTextBox.Visibility = Visibility.Collapsed;
            PreviewHintText.Visibility = Visibility.Collapsed;
            PreviewTitleText.Text = $"预览 · {entry.Name}（{entry.Detail}）";
            return;
        }

        if (textExtensions.Contains(extension) || entry.Size < 4096)
        {
            const int limit = 64 * 1024;
            await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] buffer = new byte[Math.Min(limit, (int)Math.Min(stream.Length, limit))];
            int read = await stream.ReadAsync(buffer);
            string text = Encoding.UTF8.GetString(buffer, 0, read);
            PreviewTextBox.Text = text;
            PreviewTextBox.Visibility = Visibility.Visible;
            PreviewImage.Visibility = Visibility.Collapsed;
            PreviewHintText.Visibility = Visibility.Collapsed;
            PreviewTitleText.Text = $"预览 · {entry.Name}（{entry.Detail}）";
            return;
        }

        ShowPreviewHint($"暂不支持预览 {extension} 文件，可右键用系统程序打开。" + Environment.NewLine + path);
    }

    // ------------------------------------------------------------------
    // 回收站
    // ------------------------------------------------------------------
    private void RefreshTrash_Click(object sender, RoutedEventArgs e) => _ = RefreshTrashAsync();

    private Task RefreshTrashAsync()
    {
        TrashListBox.Items.Clear();
        if (_syncFolder is null || !Directory.Exists(_syncFolder))
        {
            return Task.CompletedTask;
        }
        string versions = Path.Combine(_syncFolder, ".stversions");
        if (!Directory.Exists(versions))
        {
            TrashListBox.Items.Add("暂无已删除文件");
            return Task.CompletedTask;
        }
        try
        {
            foreach (string file in Directory.EnumerateFiles(versions, "*", SearchOption.AllDirectories)
                         .OrderByDescending(File.GetLastWriteTimeUtc)
                         .Take(200))
            {
                TrashListBox.Items.Add(file[(versions.Length + 1)..]);
            }
            if (TrashListBox.Items.Count == 0)
            {
                TrashListBox.Items.Add("暂无已删除文件");
            }
        }
        catch (Exception ex)
        {
            TrashListBox.Items.Add("读取回收站失败：" + ex.Message);
        }
        return Task.CompletedTask;
    }

    private void RestoreTrash_Click(object sender, RoutedEventArgs e)
    {
        if (_syncFolder is null || TrashListBox.SelectedItem is not string relative
            || relative.StartsWith("暂", StringComparison.Ordinal))
        {
            MessageBox.Show(this, "请先在列表中选择要恢复的文件。", "恢复文件",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string versions = Path.Combine(_syncFolder, ".stversions");
        string source = Path.Combine(versions, relative);
        // Syncthing 会在被删文件名后追加 ~时间戳，恢复时去掉该后缀。
        string nameOnly = Path.GetFileName(relative);
        int marker = nameOnly.LastIndexOf('~');
        if (marker > 0)
        {
            string extension = Path.GetExtension(nameOnly);
            string baseName = nameOnly[..marker] + extension;
            relative = Path.Combine(Path.GetDirectoryName(relative) ?? "", baseName);
        }
        string target = Path.Combine(_syncFolder, relative);
        if (!File.Exists(source))
        {
            MessageBox.Show(this, "该文件已不在回收站中。", "恢复文件",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (File.Exists(target))
        {
            MessageBox.Show(this, "目标位置已存在同名文件，请先处理后再恢复。", "恢复文件",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        MessageBoxResult confirm = MessageBox.Show(this,
            $"确定要把以下文件恢复到同步文件夹吗？\n\n{relative}", "恢复文件",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
            MessageBox.Show(this, "已恢复：" + relative, "恢复文件",
                MessageBoxButton.OK, MessageBoxImage.Information);
            _ = RefreshTrashAsync();
            _ = RefreshSyncBrowseAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "恢复失败：" + ex.Message, "恢复文件",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void SyncDelete_Click(object sender, RoutedEventArgs e)
    {
        if (SyncFileListBox.SelectedItem is not SyncEntry entry || _syncFolder is null)
        {
            MessageBox.Show(this, "请先选择要删除的文件。", "删除文件",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        MessageBoxResult confirm = MessageBox.Show(this,
            $"删除后这两台电脑上都会移除该文件，并在回收站保留 30 天。\n\n确定删除「{entry.Name}」吗？",
            "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }
        try
        {
            string path = _syncPrefix.Length == 0
                ? Path.Combine(_syncFolder, entry.Name)
                : Path.Combine(_syncFolder, _syncPrefix.Replace('/', Path.DirectorySeparatorChar), entry.Name);
            if (entry.IsDirectory)
            {
                Directory.Delete(path, true);
            }
            else
            {
                File.Delete(path);
            }
            await RefreshSyncBrowseAsync();
            await RefreshTrashAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "删除失败：" + ex.Message, "删除文件",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void SyncFileListBox_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (SyncFileListBox.SelectedItem is not SyncEntry entry || !entry.IsDirectory)
        {
            return;
        }
        _syncPrefix = _syncPrefix.Length == 0 ? entry.Name : _syncPrefix.TrimEnd('/') + "/" + entry.Name;
        await RefreshSyncBrowseAsync();
    }

    private async void SyncOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_syncFolder is not null && Directory.Exists(_syncFolder))
        {
            System.Diagnostics.Process.Start("explorer.exe", _syncFolder);
        }
        await RefreshSyncBrowseAsync();
    }
}
