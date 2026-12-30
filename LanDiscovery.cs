using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace LeiWang;

/// <summary>广播中发现的发送端设备（同一局域网、同一网段）。</summary>
public sealed record DiscoveredDevice(
    string Id, string Name, string Address, int Port, string Fingerprint, string? Token, DateTime SeenAt)
{
    public string Display => Name;

    public string Detail => Port > 0 ? $"{Address}  ·  端口 {Port}" : "未在共享";

    /// <summary>发送端开启了「自动配对」时，广播里会带上凭证，可一键连接。</summary>
    public bool CanAutoConnect =>
        Port > 0 && Fingerprint.Length == 64 && !string.IsNullOrEmpty(Token);
}

/// <summary>发送端周期性广播的内容。</summary>
public sealed record AdvertisePayload(
    string Magic, string Id, string Name, int Port, string Fingerprint, string? Token);

/// <summary>
/// 局域网自动发现：共享服务运行时周期性 UDP 广播自己的地址与端口，
/// 接收端监听广播，列出可用的发送端，省去手动输入 IP、端口与指纹。
/// 只在共享服务运行期间广播，停止共享立即停止广播；广播不经过外网。
/// </summary>
public sealed class LanDiscovery : IDisposable
{
    private const int DiscoveryPort = 41337;
    private const string Magic = "leiwang/1";
    private const int StaleSeconds = 8;

    private readonly SynchronizationContext? _uiContext = SynchronizationContext.Current;
    private readonly object _gate = new();
    private readonly Dictionary<string, DiscoveredDevice> _devices = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _lifetime = new();

    private UdpClient? _listener;
    private Task? _receiveTask;
    private CancellationTokenSource? _advertiseCancellation;

    public string LocalId { get; } = LoadDeviceId();

    /// <summary>设备列表发生变化（新增、更新、过期），始终在界面线程触发。</summary>
    public event Action? DevicesChanged;

    public IReadOnlyList<DiscoveredDevice> Devices
    {
        get
        {
            lock (_gate)
            {
                return _devices.Values
                    .OrderBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }
        }
    }

    public void StartListening()
    {
        if (_receiveTask is not null)
        {
            return;
        }
        _receiveTask = Task.Run(() => ListenAsync(_lifetime.Token));
        _ = Task.Run(() => PruneAsync(_lifetime.Token));
    }

    /// <summary>开始广播；回调返回 null 表示当前不广播（例如共享服务未启动）。</summary>
    public void StartAdvertising(Func<AdvertisePayload?> payloadFactory)
    {
        StopAdvertising();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _advertiseCancellation = cancellation;
        _ = Task.Run(() => AdvertiseAsync(payloadFactory, cancellation.Token));
    }

    public void StopAdvertising()
    {
        _advertiseCancellation?.Cancel();
        _advertiseCancellation?.Dispose();
        _advertiseCancellation = null;
    }

    private async Task ListenAsync(CancellationToken token)
    {
        UdpClient? client = null;
        try
        {
            client = new UdpClient();
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            client.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            client.EnableBroadcast = true;
            _listener = client;

            while (!token.IsCancellationRequested)
            {
                UdpReceiveResult result;
                try
                {
                    result = await client.ReceiveAsync(token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (SocketException)
                {
                    continue;
                }
                HandleDatagram(result);
            }
        }
        catch (Exception)
        {
            // 端口被占用或没有可用网卡时自动发现不可用，不影响手动连接。
        }
        finally
        {
            client?.Dispose();
            _listener = null;
        }
    }

    private void HandleDatagram(UdpReceiveResult result)
    {
        try
        {
            AdvertisePayload? payload = JsonSerializer.Deserialize<AdvertisePayload>(result.Buffer);
            if (payload is null ||
                payload.Magic != Magic ||
                payload.Id == LocalId ||
                payload.Port <= 0)
            {
                return;
            }

            string name = string.IsNullOrWhiteSpace(payload.Name)
                ? result.RemoteEndPoint.Address.ToString()
                : payload.Name.Trim();

            var device = new DiscoveredDevice(
                payload.Id, name, result.RemoteEndPoint.Address.ToString(), payload.Port,
                payload.Fingerprint ?? string.Empty, payload.Token, DateTime.UtcNow);

            bool changed;
            lock (_gate)
            {
                changed = !_devices.TryGetValue(device.Id, out DiscoveredDevice? previous) ||
                          previous.Address != device.Address ||
                          previous.Port != device.Port ||
                          previous.Token != device.Token ||
                          previous.Fingerprint != device.Fingerprint ||
                          (device.SeenAt - previous.SeenAt).TotalSeconds > 3;
                _devices[device.Id] = device;
            }

            if (changed)
            {
                RaiseDevicesChanged();
            }
        }
        catch (JsonException)
        {
            // 广播端口上可能有其他程序的报文，忽略即可。
        }
    }

    private async Task PruneAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(2000, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            bool removed = false;
            lock (_gate)
            {
                DateTime limit = DateTime.UtcNow.AddSeconds(-StaleSeconds);
                foreach (string id in _devices.Where(pair => pair.Value.SeenAt < limit)
                             .Select(pair => pair.Key).ToList())
                {
                    _devices.Remove(id);
                    removed = true;
                }
            }

            if (removed)
            {
                RaiseDevicesChanged();
            }
        }
    }

    private async Task AdvertiseAsync(Func<AdvertisePayload?> payloadFactory, CancellationToken token)
    {
        try
        {
            using var client = new UdpClient { EnableBroadcast = true };
            var endpoint = new IPEndPoint(IPAddress.Broadcast, DiscoveryPort);
            while (!token.IsCancellationRequested)
            {
                AdvertisePayload? payload = payloadFactory();
                if (payload is not null)
                {
                    try
                    {
                        byte[] data = JsonSerializer.SerializeToUtf8Bytes(payload);
                        await client.SendAsync(data, endpoint, token);
                    }
                    catch (Exception) when (!token.IsCancellationRequested)
                    {
                        // 网卡切换瞬间可能发送失败，下一轮继续。
                    }
                }

                try
                {
                    await Task.Delay(2500, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
        catch (Exception)
        {
            // 广播失败不影响共享本身。
        }
    }

    private void RaiseDevicesChanged()
    {
        if (_uiContext is null)
        {
            DevicesChanged?.Invoke();
            return;
        }
        _uiContext.Post(_ => DevicesChanged?.Invoke(), null);
    }

    /// <summary>每台电脑一个固定标识，用于忽略自己发出的广播。</summary>
    private static string LoadDeviceId()
    {
        string folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeiWang");
        string path = Path.Combine(folder, "device.id");
        try
        {
            if (File.Exists(path))
            {
                string existing = File.ReadAllText(path).Trim();
                if (existing.Length >= 8)
                {
                    return existing;
                }
            }

            string created = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(folder);
            File.WriteAllText(path, created);
            return created;
        }
        catch (Exception)
        {
            return Environment.MachineName + "-" + Guid.NewGuid().ToString("N")[..8];
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        StopAdvertising();
        try
        {
            _listener?.Dispose();
        }
        catch (Exception)
        {
            // 关闭监听失败无需处理。
        }
        _receiveTask = null;
    }
}
