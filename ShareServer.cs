using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace LeiWang;

public sealed class ShareServer : IDisposable
{
    private const string TokenAlphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    private static readonly object TokenLock = new();
    private static readonly HashSet<string> IssuedTokens = new(StringComparer.Ordinal);

    private readonly IProgress<string> _log;
    private readonly RateLimiter _rateLimiter;
    private TcpListener? _listener;
    private CancellationTokenSource? _cancellation;
    private X509Certificate2? _certificate;

    public ShareServer(
        string rootDirectory, IProgress<string> log, RateLimiter? rateLimiter = null)
    {
        RootDirectory = Path.GetFullPath(rootDirectory);
        _log = log;
        _rateLimiter = rateLimiter ?? new RateLimiter(5, TimeSpan.FromMinutes(15));
        Token = CreateUniqueToken();
    }

    public string RootDirectory { get; }
    public int Port { get; private set; }
    public bool IsRunning => _listener is not null;
    public string Token { get; private set; }
    public string CertificateFingerprint =>
        _certificate?.GetCertHashString(HashAlgorithmName.SHA256) ?? string.Empty;

    public static string GenerateToken()
    {
        byte[] random = RandomNumberGenerator.GetBytes(16);
        var token = new StringBuilder(26);
        int buffer = 0;
        int bits = 0;

        foreach (byte value in random)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                token.Append(TokenAlphabet[(buffer >> bits) & 31]);
            }
            buffer &= (1 << bits) - 1;
        }

        if (bits > 0)
        {
            token.Append(TokenAlphabet[(buffer << (5 - bits)) & 31]);
        }
        return token.ToString();
    }

    public static string FormatToken(string token)
    {
        return string.Join("-", Enumerable.Range(0, (token.Length + 3) / 4).Select(index =>
            token.Substring(index * 4, Math.Min(4, token.Length - index * 4))));
    }

    private static string CreateUniqueToken()
    {
        lock (TokenLock)
        {
            string token;
            do
            {
                token = GenerateToken();
            }
            while (!IssuedTokens.Add(token));
            return token;
        }
    }

    public void RegenerateToken()
    {
        Token = CreateUniqueToken();
    }

    public string BuildUrl(string host)
    {
        if (string.IsNullOrEmpty(CertificateFingerprint))
        {
            throw new InvalidOperationException("请先启动 HTTPS 服务再生成访问地址");
        }

        string urlHost = host.Contains(':') && !host.StartsWith('[')
            ? $"[{host}]"
            : host;
        return $"https://{urlHost}:{Port}/{Token}/#cert={CertificateFingerprint}";
    }

    public int Start(int startPort)
    {
        if (IsRunning)
        {
            return Port;
        }

        _certificate?.Dispose();
        _certificate = CreateCertificate();

        for (int port = startPort; port < startPort + 50; port++)
        {
            var listener = new TcpListener(IPAddress.Any, port);
            try
            {
                listener.Start();
                _listener = listener;
                _cancellation = new CancellationTokenSource();
                Port = port;
                _ = AcceptLoopAsync(_cancellation.Token);
                return port;
            }
            catch (SocketException)
            {
                listener.Stop();
            }
        }

        _certificate?.Dispose();
        _certificate = null;
        throw new InvalidOperationException($"端口 {startPort} 至 {startPort + 49} 均不可用");
    }

    private static X509Certificate2 CreateCertificate()
    {
        using RSA rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=LeiWang File Transfer", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));

        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(5));
        return new X509Certificate2(certificate.Export(X509ContentType.Pfx));
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && _listener is not null)
        {
            try
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(cancellationToken);
                _ = HandleClientAsync(client, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Report($"[服务错误] {ex.Message}");
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            string remote = client.Client.RemoteEndPoint?.ToString() ?? "未知客户端";
            string remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? remote;
            Stream stream = client.GetStream();
            SslStream? tlsStream = null;

            try
            {
                client.ReceiveTimeout = 15000;
                client.SendTimeout = 30000;

                tlsStream = new SslStream(stream, false);
                stream = tlsStream;
                try
                {
                    await tlsStream.AuthenticateAsServerAsync(
                        _certificate!, false,
                        SslProtocols.Tls12 | SslProtocols.Tls13, false);
                }
                catch (Exception ex) when (ex is AuthenticationException or IOException)
                {
                    _log.Report($"[TLS 握手失败] {remote} {ex.Message}");
                    return;
                }

                await ProcessRequestAsync(stream, remote, remoteIp, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // 停止服务或关闭程序时直接结束当前请求。
            }
            catch (IOException)
            {
                // 对端主动断开连接属于正常网络行为。
            }
            catch (SocketException)
            {
                // 对端网络中断时无需弹出错误。
            }
            catch (Exception ex)
            {
                _log.Report($"[请求失败] {ex.Message}");
                try
                {
                    await SendErrorAsync(stream, 500, "服务器处理请求失败", false, cancellationToken);
                }
                catch
                {
                    // 响应已部分发送或连接已断开时不再重复写入。
                }
            }
            finally
            {
                if (tlsStream is not null)
                {
                    await tlsStream.DisposeAsync();
                }
            }
        }
    }

    private async Task ProcessRequestAsync(
        Stream stream, string remote, string remoteIp, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(
            stream, Encoding.ASCII, false, 1024, leaveOpen: true);

        string? requestLine = await reader.ReadLineAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(requestLine))
        {
            return;
        }

        string[] requestParts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestParts.Length < 2)
        {
            await SendErrorAsync(stream, 400, "请求格式无效", true, cancellationToken);
            return;
        }

        string method = requestParts[0].ToUpperInvariant();
        string target = requestParts[1];
        if (method is not ("GET" or "HEAD"))
        {
            await SendErrorAsync(stream, 405, "仅支持 GET 和 HEAD", true, cancellationToken);
            return;
        }

        while (!string.IsNullOrEmpty(await reader.ReadLineAsync(cancellationToken)))
        {
            // 请求头读取完毕即可，共享服务不需要保存请求头。
        }

        string rawPath = target.Split('?', '#')[0];
        if (!rawPath.StartsWith("/", StringComparison.Ordinal))
        {
            await SendErrorAsync(stream, 400, "请求路径无效", method == "HEAD", cancellationToken);
            return;
        }

        if (_rateLimiter.IsBlocked(remoteIp))
        {
            _log.Report($"[拦截] {remote} 凭证失败次数过多，连接已临时封禁");
            await SendErrorAsync(stream, 404, "Not Found", method == "HEAD", cancellationToken);
            return;
        }

        string[] segments = rawPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string suppliedToken = segments.Length > 0 ? segments[0] : string.Empty;
        if (!TokenEquals(suppliedToken, Token))
        {
            bool blocked = _rateLimiter.RegisterFailure(remoteIp);
            _log.Report(blocked
                ? $"[拦截] {remote} 凭证连续失败次数过多，已临时封禁"
                : $"[拒绝] {remote} 凭证无效或缺失");
            await SendErrorAsync(stream, 404, "Not Found", method == "HEAD", cancellationToken);
            return;
        }

        _rateLimiter.Reset(remoteIp);
        string tokenPrefix = "/" + suppliedToken;
        string rawRelativePath = rawPath[tokenPrefix.Length..];
        if (string.IsNullOrEmpty(rawRelativePath))
        {
            await SendRedirectAsync(stream, rawPath + "/", method == "HEAD", cancellationToken);
            return;
        }

        string decodedPath = Uri.UnescapeDataString(rawRelativePath);
        string displayPath = string.IsNullOrEmpty(decodedPath) ? "/" : decodedPath;
        _log.Report($"[请求] {remote}  {method} {displayPath}");

        string root = Path.GetFullPath(RootDirectory);
        string relative = decodedPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        string localPath = string.IsNullOrEmpty(relative)
            ? root
            : Path.GetFullPath(Path.Combine(root, relative));
        string rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        if (!localPath.Equals(root, StringComparison.OrdinalIgnoreCase) &&
            !localPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            await SendErrorAsync(stream, 403, "禁止访问共享目录之外的内容", method == "HEAD", cancellationToken);
            return;
        }

        if (Directory.Exists(localPath))
        {
            if (!rawPath.EndsWith("/", StringComparison.Ordinal))
            {
                await SendRedirectAsync(stream, rawPath + "/", method == "HEAD", cancellationToken);
                return;
            }

            await SendDirectoryAsync(stream, localPath, displayPath, method == "HEAD", cancellationToken);
            return;
        }

        if (File.Exists(localPath))
        {
            await SendFileAsync(stream, localPath, remote, method == "HEAD", cancellationToken);
            return;
        }

        await SendErrorAsync(stream, 404, "文件或目录不存在", method == "HEAD", cancellationToken);
    }

    private static bool TokenEquals(string suppliedToken, string expectedToken)
    {
        string normalized = suppliedToken.Replace("-", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(normalized), Encoding.ASCII.GetBytes(expectedToken));
    }

    private const string FolderIconSvg =
        "<svg viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.8\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><path d=\"M3 7.5A2.5 2.5 0 0 1 5.5 5h4l2 2h7A2.5 2.5 0 0 1 21 9.5v7A2.5 2.5 0 0 1 18.5 19h-13A2.5 2.5 0 0 1 3 16.5z\"/></svg>";
    private const string FileIconSvg =
        "<svg viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.8\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><path d=\"M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z\"/><path d=\"M14 3v5h5\"/></svg>";
    private const string BackIconSvg =
        "<svg viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.8\" stroke-linecap=\"round\" stroke-linejoin=\"round\"><path d=\"M15 5l-7 7 7 7\"/></svg>";

    private const string DirectoryPageCss = """
        :root { color-scheme: light dark; }
        * { box-sizing: border-box; }
        html, body { margin: 0; min-height: 100%; }
        body {
            font-family: -apple-system, BlinkMacSystemFont, "SF Pro Text", "PingFang SC", "Microsoft YaHei UI", "Segoe UI", sans-serif;
            color: #16233d;
            background: #edf3ff;
            -webkit-font-smoothing: antialiased;
            padding: clamp(14px, 4vw, 44px) clamp(12px, 3vw, 32px);
            min-height: 100vh;
            position: relative;
            overflow-x: hidden;
        }
        .aurora {
            position: fixed; inset: -10%; z-index: -1; pointer-events: none;
            background:
                radial-gradient(42% 50% at 12% 16%, rgba(79,169,255,.55), transparent 70%),
                radial-gradient(46% 54% at 88% 10%, rgba(142,123,255,.46), transparent 70%),
                radial-gradient(42% 46% at 80% 88%, rgba(255,138,204,.40), transparent 70%),
                radial-gradient(46% 50% at 14% 90%, rgba(69,224,190,.42), transparent 70%),
                linear-gradient(160deg, #e9f2ff 0%, #f4eeff 52%, #e9fbf4 100%);
            filter: blur(6px) saturate(1.1);
            animation: drift 22s ease-in-out infinite alternate;
        }
        @keyframes drift {
            from { transform: translate3d(-1.5%, -1%, 0) scale(1.02); }
            to { transform: translate3d(1.5%, 1.5%, 0) scale(1.06); }
        }
        @media (prefers-reduced-motion: reduce) { .aurora { animation: none; } }
        .glass {
            max-width: 1020px; margin: 0 auto; padding: clamp(18px, 2.6vw, 30px);
            border-radius: 32px;
            background: linear-gradient(180deg, rgba(255,255,255,.78), rgba(255,255,255,.56));
            -webkit-backdrop-filter: blur(28px) saturate(180%);
            backdrop-filter: blur(28px) saturate(180%);
            border: 1px solid rgba(255,255,255,.85);
            box-shadow: 0 26px 60px rgba(43,76,134,.18), inset 0 1px 0 rgba(255,255,255,.92);
        }
        header { display: flex; align-items: center; gap: 14px; flex-wrap: wrap; }
        .logo {
            width: 48px; height: 48px; border-radius: 15px; flex: none;
            display: grid; place-items: center;
            color: #fff; font-size: 22px; font-weight: 700;
            background: linear-gradient(135deg, #4fa9ff, #0a6cff 55%, #4b5cf6);
            box-shadow: 0 10px 22px rgba(10,108,255,.35), inset 0 1px 0 rgba(255,255,255,.55);
        }
        .titles { min-width: 0; flex: 1 1 240px; }
        h1 { margin: 0; font-size: clamp(19px, 2.4vw, 23px); font-weight: 650; letter-spacing: .2px; }
        .path { margin: 4px 0 0; font-size: 13px; color: #6b7890; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .chips { display: flex; gap: 8px; flex-wrap: wrap; }
        .chip {
            padding: 6px 12px; border-radius: 999px; font-size: 12px; color: #45536e;
            background: rgba(255,255,255,.55); border: 1px solid rgba(255,255,255,.8);
            box-shadow: inset 0 1px 0 rgba(255,255,255,.8);
            -webkit-backdrop-filter: blur(14px); backdrop-filter: blur(14px);
            white-space: nowrap;
        }
        .chip.tls { color: #0a6cff; font-weight: 600; }
        .list { display: flex; flex-direction: column; gap: 8px; margin-top: 22px; }
        .item {
            display: flex; align-items: center; gap: 12px;
            padding: 11px 14px; border-radius: 17px;
            color: #16233d; text-decoration: none;
            background: rgba(255,255,255,.42);
            border: 1px solid rgba(255,255,255,.66);
            box-shadow: inset 0 1px 0 rgba(255,255,255,.65), 0 4px 12px rgba(43,76,134,.05);
            transition: background .2s ease, transform .2s ease, box-shadow .2s ease;
            -webkit-tap-highlight-color: transparent;
        }
        .item:hover {
            background: rgba(255,255,255,.82);
            transform: translateY(-1px);
            box-shadow: 0 12px 26px rgba(43,76,134,.16), inset 0 1px 0 rgba(255,255,255,.9);
        }
        .item:active { transform: translateY(0) scale(.995); }
        .item:focus-visible { outline: 2px solid #0a6cff; outline-offset: 2px; }
        .icon {
            width: 38px; height: 38px; border-radius: 12px; flex: none;
            display: grid; place-items: center; color: #fff;
            box-shadow: inset 0 1px 0 rgba(255,255,255,.5), 0 6px 14px rgba(43,76,134,.18);
        }
        .icon svg { width: 20px; height: 20px; display: block; }
        .icon.folder { background: linear-gradient(140deg, #6dc4ff, #0a6cff); }
        .icon.file { background: linear-gradient(140deg, #a7b6d0, #6b7c9c); }
        .icon.back { background: linear-gradient(140deg, #b7a6ff, #6a5cf6); }
        .name { flex: 1 1 auto; min-width: 0; font-size: 14px; font-weight: 550; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .meta { flex: none; font-size: 12px; color: #6b7890; white-space: nowrap; }
        .meta.download { color: #0a6cff; font-weight: 600; padding: 3px 9px; border-radius: 999px; background: rgba(10,108,255,.10); }
        .empty { text-align: center; color: #6b7890; font-size: 13px; padding: 34px 10px; border-radius: 18px; background: rgba(255,255,255,.32); border: 1px dashed rgba(255,255,255,.85); }
        footer { margin-top: 20px; text-align: center; font-size: 12px; color: #6b7890; }
        @media (max-width: 600px) {
            .glass { border-radius: 24px; }
            .item { padding: 10px 12px; gap: 10px; }
            .icon { width: 34px; height: 34px; border-radius: 11px; }
            .meta { display: none; }
            .meta.download { display: inline-flex; }
        }
        @media (prefers-color-scheme: dark) {
            body { color: #eaf1ff; background: #0b1220; }
            .aurora { filter: blur(6px) saturate(1.1) brightness(.62); }
            .glass { background: linear-gradient(180deg, rgba(30,41,64,.74), rgba(22,31,49,.56)); border-color: rgba(255,255,255,.18); box-shadow: 0 26px 60px rgba(0,0,0,.45), inset 0 1px 0 rgba(255,255,255,.22); }
            .path, .meta, footer, .empty { color: #9aabc8; }
            .chip { color: #c7d5ee; background: rgba(255,255,255,.08); border-color: rgba(255,255,255,.16); }
            .chip.tls { color: #6fb2ff; }
            .item { color: #eaf1ff; background: rgba(255,255,255,.07); border-color: rgba(255,255,255,.14); box-shadow: inset 0 1px 0 rgba(255,255,255,.12); }
            .item:hover { background: rgba(255,255,255,.15); box-shadow: 0 12px 26px rgba(0,0,0,.4), inset 0 1px 0 rgba(255,255,255,.18); }
            .meta.download { color: #6fb2ff; background: rgba(111,178,255,.16); }
            .empty { background: rgba(255,255,255,.05); border-color: rgba(255,255,255,.18); }
        }
        """;

    private async Task SendDirectoryAsync(
        Stream stream, string directory, string decodedPath,
        bool headOnly, CancellationToken cancellationToken)
    {
        var directoryInfo = new DirectoryInfo(directory);
        List<DirectoryInfo> directories = directoryInfo
            .EnumerateDirectories()
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        List<FileInfo> files = directoryInfo
            .EnumerateFiles()
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        long totalBytes = 0;
        foreach (FileInfo file in files)
        {
            try
            {
                totalBytes += file.Length;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        string displayPath = decodedPath == "/" ? "共享根目录" : decodedPath;
        var html = new StringBuilder();
        html.Append("<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        html.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        html.Append("<meta name=\"color-scheme\" content=\"light dark\">");
        html.Append("<title>雷网文件传输 - ").Append(WebUtility.HtmlEncode(decodedPath)).Append("</title>");
        html.Append("<style>").Append(DirectoryPageCss).Append("</style></head><body>");
        html.Append("<div class=\"aurora\" aria-hidden=\"true\"></div>");
        html.Append("<main class=\"glass\"><header>");
        html.Append("<div class=\"logo\" aria-hidden=\"true\">雷</div>");
        html.Append("<div class=\"titles\"><h1>共享文件</h1>");
        html.Append("<p class=\"path\">当前路径：").Append(WebUtility.HtmlEncode(displayPath)).Append("</p></div>");
        html.Append("<div class=\"chips\">");
        html.Append("<span class=\"chip\">").Append(directories.Count).Append(" 个文件夹</span>");
        html.Append("<span class=\"chip\">").Append(files.Count).Append(" 个文件 · ")
            .Append(NetworkService.HumanSize(totalBytes)).Append("</span>");
        html.Append("<span class=\"chip tls\">HTTPS 加密</span>");
        html.Append("</div></header><nav class=\"list\">");

        if (decodedPath != "/")
        {
            html.Append("<a class=\"item\" href=\"../\">");
            html.Append("<span class=\"icon back\" aria-hidden=\"true\">").Append(BackIconSvg).Append("</span>");
            html.Append("<span class=\"name\">返回上级目录</span>");
            html.Append("<span class=\"meta\">上一级</span>");
            html.Append("</a>");
        }

        foreach (DirectoryInfo item in directories)
        {
            string href = Uri.EscapeDataString(item.Name) + "/";
            html.Append("<a class=\"item\" href=\"").Append(href).Append("\">");
            html.Append("<span class=\"icon folder\" aria-hidden=\"true\">").Append(FolderIconSvg).Append("</span>");
            html.Append("<span class=\"name\">").Append(WebUtility.HtmlEncode(item.Name)).Append("</span>");
            html.Append("<span class=\"meta\">文件夹</span>");
            html.Append("</a>");
        }

        foreach (FileInfo item in files)
        {
            string href = Uri.EscapeDataString(item.Name);
            string size;
            try
            {
                size = NetworkService.HumanSize(item.Length);
            }
            catch (IOException)
            {
                size = "大小未知";
            }
            catch (UnauthorizedAccessException)
            {
                size = "大小未知";
            }
            html.Append("<a class=\"item\" href=\"").Append(href).Append("\">");
            html.Append("<span class=\"icon file\" aria-hidden=\"true\">").Append(FileIconSvg).Append("</span>");
            html.Append("<span class=\"name\">").Append(WebUtility.HtmlEncode(item.Name)).Append("</span>");
            html.Append("<span class=\"meta\">").Append(size).Append("</span>");
            html.Append("<span class=\"meta download\">下载</span>");
            html.Append("</a>");
        }

        if (directories.Count == 0 && files.Count == 0)
        {
            html.Append("<div class=\"empty\">这个文件夹是空的</div>");
        }

        html.Append("</nav><footer>雷网文件传输 · 局域网直连 · 传输全程强制 HTTPS</footer></main></body></html>");
        byte[] body = Encoding.UTF8.GetBytes(html.ToString());
        await WriteHeadersAsync(stream, 200, "text/html; charset=utf-8", body.Length, null, cancellationToken);
        if (!headOnly)
        {
            await stream.WriteAsync(body, cancellationToken);
        }
    }

    private async Task SendFileAsync(
        Stream stream, string path, string remote,
        bool headOnly, CancellationToken cancellationToken)
    {
        await using var input = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true);
        string fileName = Path.GetFileName(path);
        string disposition = $"attachment; filename*=UTF-8''{Uri.EscapeDataString(fileName)}";
        await WriteHeadersAsync(
            stream, 200, GetContentType(path), input.Length, disposition, cancellationToken);

        if (!headOnly)
        {
            await input.CopyToAsync(stream, 65536, cancellationToken);
            _log.Report($"[下载完成] {fileName} -> {remote}");
        }
    }

    private static async Task SendRedirectAsync(
        Stream stream, string location, bool headOnly, CancellationToken cancellationToken)
    {
        byte[] body = Encoding.UTF8.GetBytes("正在跳转到目录地址...");
        string headers =
            $"HTTP/1.1 301 Moved Permanently\r\nLocation: {location}\r\nContent-Type: text/plain; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), cancellationToken);
        if (!headOnly)
        {
            await stream.WriteAsync(body, cancellationToken);
        }
    }

    private static async Task SendErrorAsync(
        Stream stream, int status, string message,
        bool headOnly, CancellationToken cancellationToken)
    {
        byte[] body = Encoding.UTF8.GetBytes(message);
        string reason = status switch
        {
            400 => "Bad Request",
            403 => "Forbidden",
            404 => "Not Found",
            405 => "Method Not Allowed",
            _ => "Internal Server Error"
        };
        string headers =
            $"HTTP/1.1 {status} {reason}\r\nContent-Type: text/plain; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), cancellationToken);
        if (!headOnly)
        {
            await stream.WriteAsync(body, cancellationToken);
        }
    }

    private static async Task WriteHeadersAsync(
        Stream stream, int status, string contentType, long contentLength,
        string? contentDisposition, CancellationToken cancellationToken)
    {
        var headers = new StringBuilder()
            .Append("HTTP/1.1 ").Append(status).Append(" OK\r\n")
            .Append("Content-Type: ").Append(contentType).Append("\r\n")
            .Append("Content-Length: ").Append(contentLength).Append("\r\n")
            .Append("Connection: close\r\nCache-Control: no-store\r\n");
        if (!string.IsNullOrEmpty(contentDisposition))
        {
            headers.Append("Content-Disposition: ").Append(contentDisposition).Append("\r\n");
        }
        headers.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers.ToString()), cancellationToken);
    }

    private static string GetContentType(string path)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" or ".htm" => "text/html; charset=utf-8",
            ".txt" or ".log" or ".csv" => "text/plain; charset=utf-8",
            ".json" or ".xml" => "application/json",
            ".pdf" => "application/pdf",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".zip" => "application/zip",
            _ => "application/octet-stream"
        };
    }

    public void Stop()
    {
        _cancellation?.Cancel();
        _listener?.Stop();
        _listener = null;
        _cancellation?.Dispose();
        _cancellation = null;
        _certificate?.Dispose();
        _certificate = null;
    }

    public void Dispose()
    {
        Stop();
    }
}
