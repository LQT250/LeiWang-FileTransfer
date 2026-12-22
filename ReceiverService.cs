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

public sealed record RemoteItem(string Name, string Url, bool IsDirectory)
{
    public string Type => IsDirectory ? "文件夹" : "文件";
}

public sealed record DownloadUpdate(string Text, long Done, long Total);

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

    public async Task<int> DownloadItemsAsync(
        IReadOnlyCollection<RemoteItem> items, string saveDirectory,
        IProgress<string> log, IProgress<DownloadUpdate> progress,
        CancellationToken cancellationToken)
    {
        int completedFiles = 0;
        int itemIndex = 0;

        foreach (RemoteItem item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            itemIndex++;

            if (item.IsDirectory)
            {
                completedFiles += await DownloadDirectoryAsync(
                    item.Url, saveDirectory, 0, log, progress, cancellationToken
                );
            }
            else
            {
                string name = GetItemName(item);
                string destination = UniquePath(saveDirectory, name);
                progress.Report(new DownloadUpdate($"[{itemIndex}/{items.Count}] {name}", 0, 0));
                await DownloadFileAsync(item.Url, destination, progress, cancellationToken);
                log.Report($"[保存] {destination}");
                completedFiles++;
            }
        }

        return completedFiles;
    }

    private async Task<int> DownloadDirectoryAsync(
        string directoryUrl, string saveParent, int depth,
        IProgress<string> log, IProgress<DownloadUpdate> progress,
        CancellationToken cancellationToken)
    {
        if (depth > 20)
        {
            log.Report("[警告] 目录层级过深，已停止递归");
            return 0;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var uri = new Uri(directoryUrl);
        string folderName = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath.TrimEnd('/')));
        if (string.IsNullOrWhiteSpace(folderName))
        {
            folderName = "未命名文件夹";
        }

        string destinationDirectory = UniqueDirectory(saveParent, folderName);
        Directory.CreateDirectory(destinationDirectory);
        log.Report($"[创建目录] {destinationDirectory}");

        List<RemoteItem> items = await GetDirectoryAsync(directoryUrl, cancellationToken);
        int completedFiles = 0;

        foreach (RemoteItem item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.IsDirectory)
            {
                completedFiles += await DownloadDirectoryAsync(
                    item.Url, destinationDirectory, depth + 1, log, progress, cancellationToken
                );
            }
            else
            {
                string destination = UniquePath(destinationDirectory, GetItemName(item));
                progress.Report(new DownloadUpdate($"[目录] {item.Name}", 0, 0));
                await DownloadFileAsync(item.Url, destination, progress, cancellationToken);
                log.Report($"[保存] {destination}");
                completedFiles++;
            }
        }

        return completedFiles;
    }

    private async Task DownloadFileAsync(
        string url, string destination, IProgress<DownloadUpdate> progress,
        CancellationToken cancellationToken)
    {
        PrepareUrl(ref url);
        using HttpResponseMessage response = await _client.GetAsync(
            url, HttpCompletionOption.ResponseHeadersRead, cancellationToken
        );
        response.EnsureSuccessStatusCode();

        long total = response.Content.Headers.ContentLength ?? 0;
        await using Stream input = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var output = new FileStream(
            destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true
        );

        byte[] buffer = new byte[65536];
        long completed = 0;
        long lastUpdate = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            completed += read;
            long now = Environment.TickCount64;
            if (now - lastUpdate >= 80 || (total > 0 && completed == total))
            {
                progress.Report(new DownloadUpdate(Path.GetFileName(destination), completed, total));
                lastUpdate = now;
            }
        }

        progress.Report(new DownloadUpdate(Path.GetFileName(destination), completed, total == 0 ? completed : total));
    }

    private static string GetItemName(RemoteItem item)
    {
        string name = Path.GetFileName(Uri.UnescapeDataString(new Uri(item.Url).AbsolutePath));
        return string.IsNullOrWhiteSpace(name) ? item.Name : name;
    }

    private static string UniquePath(string directory, string fileName)
    {
        string name = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);
        string candidate = Path.Combine(directory, fileName);
        int index = 1;

        while (File.Exists(candidate))
        {
            candidate = Path.Combine(directory, $"{name} ({index}){extension}");
            index++;
        }

        return candidate;
    }

    private static string UniqueDirectory(string parent, string name)
    {
        string candidate = Path.Combine(parent, name);
        int index = 1;
        while (Directory.Exists(candidate))
        {
            candidate = Path.Combine(parent, $"{name} ({index})");
            index++;
        }
        return candidate;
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

            string url = new Uri(new Uri(normalizedBase), rawHref).ToString();
            if (seen.Add((name, url, isDirectory)))
            {
                items.Add(new RemoteItem(name, url, isDirectory));
            }
        }

        return items
            .OrderByDescending(item => item.IsDirectory)
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public void Dispose()
    {
        _client.Dispose();
        _certificatePins.Clear();
    }
}
