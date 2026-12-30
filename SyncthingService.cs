using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LeiWang;

/// <summary>
/// 内置 Syncthing 的进程管理与 REST 客户端：负责启动本地实例、读写共享文件夹、设备配对与目录浏览。
/// 程序目录下的 syncthing\syncthing.exe 随安装包一起分发，用户无需单独安装。
/// </summary>
public sealed class SyncthingService : IDisposable
{
    private const string DefaultFolderId = "leiwang-sync";
    private readonly HttpClient _http;
    private Process? _process;
    private string? _apiKey;
    private int _port;
    private string? _home;

    public SyncthingService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
    }

    public bool IsRunning => _process is not null && !_process.HasExited;
    public string? MyDeviceId { get; private set; }
    public int ApiPort => _port;

    /// <summary>Syncthing 可执行文件路径：优先使用程序目录下自带的版本。</summary>
    public static string ResolveExecutable()
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "syncthing", "syncthing.exe"),
            Path.Combine(AppContext.BaseDirectory, "vendor", "syncthing", "syncthing.exe"),
        ];
        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        // 回退：搜索 syncthing 子目录里的任意可执行文件，兼容压缩包多一层目录的情况。
        string root = Path.Combine(AppContext.BaseDirectory, "syncthing");
        if (Directory.Exists(root))
        {
            string? found = Directory
                .EnumerateFiles(root, "syncthing.exe", SearchOption.AllDirectories)
                .FirstOrDefault();
            if (found is not null)
            {
                return found;
            }
        }
        return string.Empty;
    }

    public async Task StartAsync(IProgress<string>? log = null)
    {
        if (IsRunning)
        {
            return;
        }
        string exe = ResolveExecutable();
        if (string.IsNullOrEmpty(exe))
        {
            throw new FileNotFoundException("未找到内置的 syncthing.exe，请重新安装完整版。");
        }

        _home = ChooseHomeDirectory();
        Directory.CreateDirectory(_home);
        _port = GetFreePort();

        var startInfo = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        startInfo.ArgumentList.Add($"--home={_home}");
        startInfo.ArgumentList.Add("--no-browser");
        startInfo.ArgumentList.Add("--no-restart");
        startInfo.ArgumentList.Add($"--gui-address=127.0.0.1:{_port}");

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var tail = new Queue<string>();
        void Record(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }
            lock (tail)
            {
                tail.Enqueue(line);
                while (tail.Count > 12)
                {
                    tail.Dequeue();
                }
            }
            log?.Report(line);
        }
        process.OutputDataReceived += (_, e) => Record(e.Data);
        process.ErrorDataReceived += (_, e) => Record(e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _process = process;

        string configPath = Path.Combine(_home, "config.xml");
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(500);
            if (process.HasExited)
            {
                string detail;
                lock (tail)
                {
                    detail = string.Join(" | ", tail);
                }
                throw new InvalidOperationException(
                    $"Syncthing 进程启动后立即退出（代码 {process.ExitCode}）：{detail}");
            }
            _apiKey = TryReadApiKey(configPath);
            if (_apiKey is not null)
            {
                try
                {
                    JsonElement status = await GetAsync("/rest/system/status");
                    MyDeviceId = status.TryGetProperty("myID", out JsonElement id) ? id.GetString() : null;
                    if (MyDeviceId is not null)
                    {
                        return;
                    }
                }
                catch (Exception)
                {
                    // 接口尚未就绪，继续等待。
                }
            }
        }
        throw new TimeoutException("Syncthing 启动超时，请检查防火墙或安全软件是否拦截。");
    }

    public Task StopAsync()
    {
        try
        {
            if (IsRunning)
            {
                _process!.Kill(entireProcessTree: true);
                _process!.WaitForExit(3000);
            }
        }
        catch (Exception)
        {
            // 进程已退出时忽略。
        }
        finally
        {
            _process?.Dispose();
            _process = null;
            MyDeviceId = null;
            _apiKey = null;
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// 选择可写的配置目录：优先 LocalAppData，若该目录权限受限（例如被安全软件接管）则回退到临时目录。
    /// </summary>
    private static string ChooseHomeDirectory()
    {
        // 允许通过环境变量指定配置目录（便于便携使用与自动化测试），但必须确实可写。
        string? overridePath = Environment.GetEnvironmentVariable("LEIWANG_SYNCTHING_HOME");
        if (!string.IsNullOrWhiteSpace(overridePath) && TryPrepareDirectory(overridePath, out _))
        {
            return overridePath;
        }

        // 设备 ID 存在配置目录里，必须稳定可写：逐个尝试，任一可用即可。
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        List<string> candidates =
        [
            Path.Combine(localAppData, "LeiWang", "syncthing"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LeiWang", "syncthing"),
            Path.Combine(localAppData, "LeiWang", "syncthing-2"),
            Path.Combine(Path.GetTempPath(), "LeiWangSyncHome"),
            // 便携兜底：程序目录旁边，避免系统策略把 AppData 整个拦掉。
            Path.Combine(AppContext.BaseDirectory, "syncthing-home")
        ];

        string? firstError = null;
        foreach (string candidate in candidates)
        {
            if (TryPrepareDirectory(candidate, out string? error))
            {
                return candidate;
            }
            firstError ??= $"{candidate}（{error}）";
        }

        throw new IOException("同步配置目录都不可写，首个错误：" + firstError);
    }

    /// <summary>建目录并写入探针文件，确认真的可写；失败不抛出。</summary>
    private static bool TryPrepareDirectory(string path, out string? error)
    {
        error = null;
        try
        {
            Directory.CreateDirectory(path);
            string probe = Path.Combine(path, ".write-probe");
            File.WriteAllText(probe, "1");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string? TryReadApiKey(string configPath)
    {
        try
        {
            if (!File.Exists(configPath))
            {
                return null;
            }
            string xml = File.ReadAllText(configPath);
            Match match = Regex.Match(xml, "<apikey>([^<]+)</apikey>");
            return match.Success ? match.Groups[1].Value : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path, string? json)
    {
        var request = new HttpRequestMessage(method, $"http://127.0.0.1:{_port}{path}");
        request.Headers.Add("X-API-Key", _apiKey);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        return request;
    }

    private async Task<JsonElement> GetAsync(string path)
    {
        using HttpResponseMessage response = await _http.SendAsync(CreateRequest(HttpMethod.Get, path, null));
        response.EnsureSuccessStatusCode();
        string text = await response.Content.ReadAsStringAsync();
        return string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task SendAsync(HttpMethod method, string path, string? json = null)
    {
        using HttpResponseMessage response = await _http.SendAsync(CreateRequest(method, path, json));
        if (!response.IsSuccessStatusCode)
        {
            string detail = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"Syncthing 接口 {path} 失败：{(int)response.StatusCode} {detail}".Trim());
        }
    }

    /// <summary>确保共享文件夹存在，并开启回收站式版本保留，删除的文件可恢复。</summary>
    public async Task EnsureFolderAsync(string localPath, string label)
    {
        Directory.CreateDirectory(localPath);
        Directory.CreateDirectory(Path.Combine(localPath, ".stfolder"));

        // 共享设备列表必须包含本机与所有已配对设备，否则「先配对、后选文件夹」时对方收不到任何内容。
        var deviceIds = new List<string>();
        if (!string.IsNullOrEmpty(MyDeviceId))
        {
            deviceIds.Add(MyDeviceId);
        }
        foreach ((string id, string name, bool paused) in await GetDevicesAsync())
        {
            if (!string.IsNullOrEmpty(id) && !deviceIds.Contains(id))
            {
                deviceIds.Add(id);
            }
        }

        JsonElement folders = await GetAsync("/rest/config/folders");
        bool exists = folders.ValueKind == JsonValueKind.Array
            && folders.EnumerateArray().Any(f => f.TryGetProperty("id", out JsonElement id)
                && id.GetString() == DefaultFolderId);

        if (!exists)
        {
            var payload = new
            {
                id = DefaultFolderId,
                label,
                path = localPath,
                type = "sendreceive",
                devices = deviceIds.Select(id => new { deviceID = id }).ToArray(),
                versioning = new
                {
                    type = "trashcan",
                    @params = new Dictionary<string, string> { ["cleanoutDays"] = "30" },
                    cleanupIntervalS = 3600,
                    fsPath = "",
                    fsType = "basic",
                },
            };
            await SendAsync(HttpMethod.Put, $"/rest/config/folders/{DefaultFolderId}",
                JsonSerializer.Serialize(payload));
        }
        else
        {
            JsonElement folder = await GetAsync($"/rest/config/folders/{DefaultFolderId}");
            using JsonDocument document = JsonDocument.Parse(folder.GetRawText());
            Dictionary<string, object?> map = JsonSerializer.Deserialize<Dictionary<string, object?>>(
                document.RootElement.GetRawText())!;
            map["path"] = localPath;
            map["label"] = label;
            map["devices"] = deviceIds
                .Select(id => (object)new Dictionary<string, object?> { ["deviceID"] = id })
                .ToList();
            await SendAsync(HttpMethod.Put, $"/rest/config/folders/{DefaultFolderId}",
                JsonSerializer.Serialize(map));
        }

        await SendAsync(HttpMethod.Post, $"/rest/db/scan?folder={DefaultFolderId}");
    }

    public async Task<string?> GetFolderPathAsync()
    {
        try
        {
            JsonElement folder = await GetAsync($"/rest/config/folders/{DefaultFolderId}");
            return folder.TryGetProperty("path", out JsonElement path) ? path.GetString() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>添加对方电脑：输入对方显示的设备 ID 即可自动接受并开始同步。</summary>
    public async Task AddDeviceAsync(string deviceId, string name)
    {
        string normalized = deviceId.Trim().Replace(" ", string.Empty);
        var payload = new
        {
            deviceID = normalized,
            name,
            addresses = new[] { "dynamic" },
            compression = "metadata",
        };
        await SendAsync(HttpMethod.Put, $"/rest/config/devices/{Uri.EscapeDataString(normalized)}",
            JsonSerializer.Serialize(payload));

        // 把共享文件夹同时开放给该设备，否则对方收不到任何内容。
        JsonElement folders = await GetAsync("/rest/config/folders");
        foreach (JsonElement folder in folders.EnumerateArray())
        {
            if (folder.TryGetProperty("id", out JsonElement id) && id.GetString() == DefaultFolderId)
            {
                using JsonDocument document = JsonDocument.Parse(folder.GetRawText());
                Dictionary<string, object?> map = JsonSerializer.Deserialize<Dictionary<string, object?>>(
                    document.RootElement.GetRawText())!;
                var devices = new List<Dictionary<string, object?>>
                {
                    new() { ["deviceID"] = MyDeviceId },
                    new() { ["deviceID"] = normalized, ["encryptionPassword"] = "" },
                };
                map["devices"] = devices;
                await SendAsync(HttpMethod.Put, $"/rest/config/folders/{DefaultFolderId}",
                    JsonSerializer.Serialize(map));
            }
        }
    }

    public async Task<List<(string Id, string Name, bool Paused)>> GetDevicesAsync()
    {
        var result = new List<(string, string, bool)>();
        JsonElement devices = await GetAsync("/rest/config/devices");
        foreach (JsonElement device in devices.EnumerateArray())
        {
            string id = device.TryGetProperty("deviceID", out JsonElement d) ? d.GetString() ?? "" : "";
            string name = device.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? "" : "";
            bool paused = device.TryGetProperty("paused", out JsonElement p) && p.GetBoolean();
            result.Add((id, name, paused));
        }
        return result;
    }

    public async Task<JsonElement> BrowseAsync(string prefix)
    {
        string query = string.IsNullOrEmpty(prefix)
            ? $"/rest/db/browse?folder={DefaultFolderId}"
            : $"/rest/db/browse?folder={DefaultFolderId}&prefix={Uri.EscapeDataString(prefix)}";
        return await GetAsync(query);
    }

    public async Task<JsonElement> GetFolderStatusAsync()
    {
        return await GetAsync($"/rest/db/status?folder={DefaultFolderId}");
    }

    public async Task<JsonElement> GetConnectionsAsync()
    {
        return await GetAsync("/rest/system/connections");
    }

    /// <summary>当前真正在线的其他设备数量（已配对但离线的不计入）。</summary>
    public async Task<int> GetOnlineDeviceCountAsync()
    {
        JsonElement connections = await GetAsync("/rest/system/connections");
        if (!connections.TryGetProperty("connections", out JsonElement map)
            || map.ValueKind != JsonValueKind.Object)
        {
            return 0;
        }
        int count = 0;
        foreach (JsonProperty entry in map.EnumerateObject())
        {
            if (entry.Name == MyDeviceId)
            {
                continue;
            }
            if (entry.Value.TryGetProperty("connected", out JsonElement connected) && connected.GetBoolean())
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>
    /// 查询某个已配对设备对本文件夹的同步状态；对方还没有这个文件夹时 remoteState 为 unknown。
    /// 查询失败返回 null。
    /// </summary>
    public async Task<string?> GetRemoteFolderStateAsync(string deviceId)
    {
        try
        {
            JsonElement completion = await GetAsync(
                $"/rest/db/completion?folder={DefaultFolderId}&device={Uri.EscapeDataString(deviceId)}");
            return completion.TryGetProperty("remoteState", out JsonElement state)
                ? state.GetString()
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public Task RescanAsync()
    {
        return SendAsync(HttpMethod.Post, $"/rest/db/scan?folder={DefaultFolderId}");
    }

    public void Dispose()
    {
        _ = StopAsync();
        _http.Dispose();
    }
}
