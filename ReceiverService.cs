using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace LeiWang;

public sealed record RemoteItem(
    string Name, string Url, bool IsDirectory, long Size = 0, DateTime Modified = default) : IFileEntry
{
    public string Type => IsDirectory ? "文件夹" : "文件";
    public string SizeText => IsDirectory ? "—" : NetworkService.HumanSize(Size);
    public string TimeText => Modified == default ? "—" : Modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}

public sealed class ReceiverService : IDisposable
{
    private static readonly Regex LinkRegex = new(
        "<a\\b[^>]*href\\s*=\\s*[\\\"'](?<href>[^\\\"']+)[\\\"'][^>]*>(?<text>.*?)</a>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled
    );

    private readonly ConcurrentDictionary<string, string> _certificatePins = new(StringComparer.OrdinalIgnoreCase);
    private readonly HttpClient _client;

    public ReceiverService()
    {
        var handler = new HttpClientHandler { UseProxy = false };
        handler.ServerCertificateCustomValidationCallback = ValidateCertificate;
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static string GetCertificateFingerprint(Uri address)
    {
        const string prefix = "#cert=";
        if (!address.Fragment.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("完整地址缺少证书指纹，请重新复制发送端的完整地址");
        }

        string fingerprint = address.Fragment[prefix.Length..].ToUpperInvariant();
        if (fingerprint.Length != 64 || fingerprint.Any(character => !Uri.IsHexDigit(character)))
        {
            throw new InvalidOperationException("证书指纹格式无效，请重新复制发送端的完整地址");
        }
        return fingerprint;
    }

    private static string AuthorityKey(Uri address)
    {
        return $"{address.Host.ToLowerInvariant()}:{address.Port}";
    }

    private void PrepareUrl(ref string url)
    {
        var address = new Uri(url);
        if (address.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException("为安全起见，当前版本仅支持 HTTPS 加密连接");
        }

        string key = AuthorityKey(address);
        if (!string.IsNullOrEmpty(address.Fragment))
        {
            _certificatePins[key] = GetCertificateFingerprint(address);
        }
        else if (!_certificatePins.ContainsKey(key))
        {
            throw new InvalidOperationException("缺少证书指纹，请使用发送端复制的完整地址首次连接");
        }

        url = new UriBuilder(address) { Fragment = string.Empty }.Uri.ToString();
    }

    private bool ValidateCertificate(
        HttpRequestMessage request, X509Certificate2? certificate,
        X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null || request.RequestUri is null ||
            request.RequestUri.Scheme != Uri.UriSchemeHttps ||
            !_certificatePins.TryGetValue(AuthorityKey(request.RequestUri), out string? expected))
        {
            return false;
        }

        string actual = certificate.GetCertHashString(HashAlgorithmName.SHA256).ToUpperInvariant();
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(actual), Encoding.ASCII.GetBytes(expected));
    }

    public async Task<List<RemoteItem>> GetDirectoryAsync(
        string url, CancellationToken cancellationToken = default)
    {
        PrepareUrl(ref url);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        string html = await _client.GetStringAsync(url, timeout.Token);
        return ParseDirectory(html, url);
    }

    public static async Task<bool> TestPortAsync(
        string host, int port, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(350));
            await client.ConnectAsync(host, port, timeout.Token);
            return true;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>
    /// 下载单个文件到本地。onProgress 报告已传输字节数，waitGate 在每次读取前调用以实现暂停，
    /// 取消通过 cancellationToken 触发。
    /// </summary>
    public async Task DownloadFileAsync(
        string url, string destination, Action<long, long> onProgress,
        Func<CancellationToken, Task>? waitGate, CancellationToken cancellationToken)
    {
        PrepareUrl(ref url);
        using HttpResponseMessage response = await _client.GetAsync(
            url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        long total = response.Content.Headers.ContentLength ?? 0;
        await using Stream input = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var output = new FileStream(
            destination, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);

        byte[] buffer = new byte[65536];
        long completed = 0;
        long lastUpdate = 0;
        while (true)
        {
            if (waitGate is not null)
            {
                await waitGate(cancellationToken);
            }

            int read = await input.ReadAsync(buffer, cancellationToken);
            if (read <= 0)
            {
                break;
            }

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            completed += read;
            long now = Environment.TickCount64;
            if (now - lastUpdate >= 120 || (total > 0 && completed >= total))
            {
                onProgress(completed, total);
                lastUpdate = now;
            }
        }

        onProgress(completed, total == 0 ? completed : total);
    }

    /// <summary>读取发送端给出的 SHA-256 摘要，用于传输完成后的完整性校验。</summary>
    public async Task<string?> GetFileSha256Async(string url, CancellationToken cancellationToken)
    {
        PrepareUrl(ref url);
        var builder = new UriBuilder(url);
        string query = builder.Query.TrimStart('?');
        builder.Query = string.IsNullOrEmpty(query) ? "sha256" : query + "&sha256";

        using HttpResponseMessage response = await _client.GetAsync(builder.Uri, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        string text = (await response.Content.ReadAsStringAsync(cancellationToken)).Trim();
        return text.Length == 64 && text.All(Uri.IsHexDigit) ? text.ToUpperInvariant() : null;
    }

    private static List<RemoteItem> ParseDirectory(string html, string baseUrl)
    {
        var items = new List<RemoteItem>();
        var seen = new HashSet<(string Name, string Url, bool IsDirectory)>();
        string normalizedBase = baseUrl.EndsWith("/", StringComparison.Ordinal) ? baseUrl : baseUrl + "/";

        foreach (Match match in LinkRegex.Matches(html))
        {
            string rawHref = WebUtility.HtmlDecode(match.Groups["href"].Value).Trim();
            if (string.IsNullOrWhiteSpace(rawHref) ||
                rawHref is "../" or ".." or "/" or "./" or "#" ||
                rawHref.StartsWith('?') || rawHref.StartsWith('#') ||
                Regex.IsMatch(rawHref, "^[a-zA-Z][a-zA-Z0-9+.-]*:"))
            {
                continue;
            }

            string cleanHref = rawHref.Split('?', '#')[0];
            if (string.IsNullOrEmpty(cleanHref) || cleanHref is "../" or "./")
            {
                continue;
            }

            string decodedHref = Uri.UnescapeDataString(cleanHref);
            bool isDirectory = cleanHref.EndsWith('/') || decodedHref.EndsWith('/');
            string text = Regex.Replace(match.Groups["text"].Value, "<[^>]+>", string.Empty);
            string name = decodedHref.TrimEnd('/').Split('/').Last();
            if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
            {
                name = WebUtility.HtmlDecode(text).Trim();
            }

            long size = ParseAttribute(match.Value, "data-size");
            long seconds = ParseAttribute(match.Value, "data-mtime");
            DateTime modified = seconds > 0
                ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime
                : default;

            string url = new Uri(new Uri(normalizedBase), rawHref).ToString();
            if (seen.Add((name, url, isDirectory)))
            {
                items.Add(new RemoteItem(name, url, isDirectory, size, modified));
            }
        }

        return items
            .OrderByDescending(item => item.IsDirectory)
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>从链接标签里读取数据属性（大小、修改时间），旧版本发送端没有这些属性时返回 0。</summary>
    private static long ParseAttribute(string html, string attribute)
    {
        Match match = Regex.Match(html, attribute + "\\s*=\\s*\"(?<value>\\d+)\"");
        return match.Success && long.TryParse(match.Groups["value"].Value, out long value) ? value : 0;
    }

    public void Dispose()
    {
        _client.Dispose();
        _certificatePins.Clear();
    }
}
