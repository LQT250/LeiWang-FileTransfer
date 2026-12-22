using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LeiWang;

public sealed record AdapterItem(string Name, string Description, string IpAddress)
{
    public string Display
    {
        get
        {
            string description = Description.Length > 38 ? Description[..38] + "..." : Description;
            return $"{IpAddress}  |  {Name}  ({description})";
        }
    }
}

public static class NetworkService
{
    public static List<AdapterItem> GetSortedAdapters(string preferredIp)
    {
        var adapters = new List<AdapterItem>();

        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                IPInterfaceProperties properties = adapter.GetIPProperties();
                foreach (UnicastIPAddressInformation address in properties.UnicastAddresses)
                {
                    if (address.Address.AddressFamily != AddressFamily.InterNetwork ||
                        IPAddress.IsLoopback(address.Address))
                    {
                        continue;
                    }

                    string ip = address.Address.ToString();
                    if (ip == "127.0.0.1")
                    {
                        continue;
                    }

                    adapters.Add(new AdapterItem(adapter.Name, adapter.Description, ip));
                }
            }
            catch (NetworkInformationException)
            {
                // 单个网卡状态异常不影响其他网卡的检测。
            }
        }

        return adapters
            .DistinctBy(item => (item.Name, item.IpAddress))
            .OrderByDescending(item => Score(item, preferredIp))
            .ToList();
    }

    private static int Score(AdapterItem adapter, string preferredIp)
    {
        int score = 0;
        string combined = $"{adapter.Name} {adapter.Description}".ToLowerInvariant();
        string ip = adapter.IpAddress;

        if (ip == preferredIp)
        {
            score += 1000;
        }
        else if (ip is "192.168.10.1" or "192.168.10.2")
        {
            score += 500;
        }

        string[] preferredKeywords = ["usb4", "thunderbolt", "p2p", "雷雳", "以太网", "ethernet"];
        if (preferredKeywords.Any(combined.Contains))
        {
            score += 200;
        }

        string[] avoidedKeywords =
        [
            "vmware", "virtual", "vethernet", "hyper-v", "wsl", "bluetooth", "蓝牙",
            "vpn", "tap", "tun", "wi-fi", "wlan", "无线"
        ];
        if (avoidedKeywords.Any(combined.Contains))
        {
            score -= 500;
        }

        if (ip.StartsWith("192.168.", StringComparison.Ordinal))
        {
            score += 100;
        }
        else if (ip.StartsWith("10.", StringComparison.Ordinal))
        {
            score += 80;
        }
        else if (ip.StartsWith("169.254.", StringComparison.Ordinal))
        {
            score += 50;
        }

        return score;
    }

    public static void SetStaticIp(string interfaceName, string ip, string mask = "255.255.255.0")
    {
        RunElevated($"interface ip set address name=\"{interfaceName}\" static {ip} {mask}");
    }

    public static void AddFirewallRule(int port)
    {
        string ruleName = $"LanFileShare_TCP_{port}";
        RunElevated(
            $"advfirewall firewall add rule name=\"{ruleName}\" dir=in action=allow protocol=TCP localport={port}"
        );
    }

    private static void RunElevated(string arguments)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "netsh.exe",
            Arguments = arguments,
            Verb = "runas",
            UseShellExecute = true,
            CreateNoWindow = true
        });
    }

    public static string HumanSize(long bytes)
    {
        double size = bytes;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int unitIndex = 0;

        while (size >= 1024 && unitIndex < units.Length - 1)
        {
            size /= 1024;
            unitIndex++;
        }

        return unitIndex == 0 ? $"{bytes} B" : $"{size:F1} {units[unitIndex]}";
    }
}
