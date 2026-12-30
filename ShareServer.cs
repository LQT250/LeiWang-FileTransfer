using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace LeiWang;

/// <summary>发送端正在被对方下载的文件进度。</summary>
public sealed record OutgoingUpdate(
    string Id, string FileName, string Remote, long Sent, long Total, bool Finished);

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

    /// <summary>对方下载文件时的实时进度，用于界面上的传输队列。</summary>
    public event Action<OutgoingUpdate>? OutgoingProgress;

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
        int queryIndex = target.IndexOf('?', StringComparison.Ordinal);
        string query = queryIndex >= 0
            ? target[(queryIndex + 1)..].Split('#')[0]
            : string.Empty;
        bool hashOnly = query
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Any(part => part is "sha256" or "hash=sha256");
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
            if (hashOnly)
            {
                await SendSha256Async(stream, localPath, method == "HEAD", cancellationToken);
                return;
            }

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
        * { box-sizing: border-box; }
        html, body { margin: 0; min-height: 100%; }
        body {
            font-family: -apple-system, BlinkMacSystemFont, "SF Pro Text", "PingFang SC", "Microsoft YaHei UI", "Segoe UI", sans-serif;
            color: var(--text, #f4f7ff);
            background: linear-gradient(158deg, var(--bg-1, #040a16) 0%, var(--bg-2, #081228) 52%, var(--bg-3, #0e0722) 100%);
            background-attachment: fixed;
            -webkit-font-smoothing: antialiased;
            padding: clamp(16px, 4vw, 46px) clamp(12px, 3vw, 34px);
            min-height: 100vh;
            position: relative;
            overflow-x: hidden;
        }
        /* ===== 流动极光：五团色光，速度与强度由外观设置同步 ===== */
        .aurora { position: fixed; inset: -18%; z-index: -2; pointer-events: none; filter: blur(10px) saturate(1.12); }
        .aurora i {
            position: absolute; display: block; border-radius: 50%; will-change: transform;
            animation: drift-a var(--drift, 26s) ease-in-out infinite alternate;
            animation-play-state: var(--play, running);
        }
        .aurora i:nth-child(1) {
            width: 66vmax; height: 66vmax; left: -10%; top: -18%;
            background: radial-gradient(circle at 50% 50%, var(--blob-1) 0%, var(--blob-1-soft) 40%, transparent 72%);
            animation-name: drift-a;
        }
        .aurora i:nth-child(2) {
            width: 58vmax; height: 58vmax; right: -12%; top: -14%;
            background: radial-gradient(circle at 50% 50%, var(--blob-2) 0%, var(--blob-2-soft) 42%, transparent 72%);
            animation-name: drift-b; animation-duration: var(--drift-fast, 17s);
        }
        .aurora i:nth-child(3) {
            width: 56vmax; height: 56vmax; right: -8%; bottom: -24%;
            background: radial-gradient(circle at 50% 50%, var(--blob-3) 0%, var(--blob-3-soft) 42%, transparent 72%);
            animation-name: drift-c; animation-duration: var(--drift-slow, 38s);
        }
        .aurora i:nth-child(4) {
            width: 60vmax; height: 60vmax; left: -14%; bottom: -26%;
            background: radial-gradient(circle at 50% 50%, var(--blob-4) 0%, var(--blob-4-soft) 42%, transparent 72%);
            animation-name: drift-d; animation-duration: var(--drift-fast, 17s);
        }
        .aurora i:nth-child(5) {
            width: 44vmax; height: 44vmax; left: 32%; top: 26%;
            background: radial-gradient(circle at 50% 50%, var(--blob-5) 0%, var(--blob-5-soft) 44%, transparent 72%);
            animation-name: drift-e; animation-duration: var(--drift-slow, 38s);
        }
        @keyframes drift-a {
            0% { transform: translate3d(-5%, -4%, 0) scale(1.02) rotate(0deg); }
            50% { transform: translate3d(5%, 3%, 0) scale(1.12) rotate(14deg); }
            100% { transform: translate3d(-2%, 6%, 0) scale(1.06) rotate(-10deg); }
        }
        @keyframes drift-b {
            0% { transform: translate3d(4%, -3%, 0) scale(1.04) rotate(0deg); }
            50% { transform: translate3d(-6%, 5%, 0) scale(1.14) rotate(-16deg); }
            100% { transform: translate3d(3%, 7%, 0) scale(1.07) rotate(9deg); }
        }
        @keyframes drift-c {
            0% { transform: translate3d(3%, 5%, 0) scale(1.05) rotate(0deg); }
            50% { transform: translate3d(-5%, -6%, 0) scale(1.13) rotate(12deg); }
            100% { transform: translate3d(6%, -2%, 0) scale(1.04) rotate(-11deg); }
        }
        @keyframes drift-d {
            0% { transform: translate3d(-4%, 6%, 0) scale(1.06) rotate(0deg); }
            50% { transform: translate3d(6%, -3%, 0) scale(1.12) rotate(-13deg); }
            100% { transform: translate3d(-3%, -7%, 0) scale(1.03) rotate(10deg); }
        }
        @keyframes drift-e {
            0% { transform: translate3d(0, 0, 0) scale(0.96) rotate(0deg); }
            50% { transform: translate3d(8%, 6%, 0) scale(1.1) rotate(18deg); }
            100% { transform: translate3d(-7%, -5%, 0) scale(1.02) rotate(-14deg); }
        }
        .grain {
            position: fixed; inset: 0; z-index: -1; pointer-events: none; opacity: .06;
            background-image: url("data:image/svg+xml;utf8,<svg xmlns='http://www.w3.org/2000/svg' width='160' height='160'><filter id='n'><feTurbulence type='fractalNoise' baseFrequency='.9' numOctaves='2' stitchTiles='stitch'/></filter><rect width='160' height='160' filter='url(%23n)'/></svg>");
            background-size: 160px 160px;
        }
        /* ===== 液态玻璃主容器 ===== */
        .glass {
            position: relative; z-index: 0;
            max-width: 1040px; margin: 0 auto;
            padding: clamp(20px, 2.8vw, 34px);
            border-radius: 34px;
            border: 1px solid transparent;
            background:
                linear-gradient(180deg, var(--glass-1, rgba(16, 26, 56, .6)), var(--glass-2, rgba(7, 11, 28, .5))) padding-box,
                linear-gradient(180deg, var(--glass-border-1, rgba(255, 255, 255, .44)), var(--glass-border-2, rgba(255, 255, 255, .08))) border-box;
            -webkit-backdrop-filter: blur(30px) saturate(180%);
            backdrop-filter: blur(30px) saturate(180%);
            box-shadow: 0 32px 80px var(--shadow, rgba(0, 0, 0, .55)), 0 2px 6px var(--shadow-soft, rgba(0, 0, 0, .35));
            overflow: hidden;
        }
        .glass::before {
            content: ""; position: absolute; inset: 0; border-radius: inherit; pointer-events: none;
            background: linear-gradient(180deg, var(--gloss-1, rgba(255, 255, 255, .15)), var(--gloss-2, rgba(255, 255, 255, .02)) 44%, transparent 72%);
        }
        .glass::after {
            content: ""; position: absolute; top: -20%; left: -70%; width: 55%; height: 140%;
            pointer-events: none; transform: rotate(14deg);
            background: linear-gradient(90deg, transparent, var(--sheen, rgba(255, 255, 255, .14)), transparent);
            animation: sheen var(--drift-fast, 17s) ease-in-out infinite;
            animation-play-state: var(--play, running);
        }
        @keyframes sheen {
            0% { left: -70%; opacity: 0; }
            16% { opacity: 1; }
            52% { left: 112%; opacity: 0; }
            100% { left: 112%; opacity: 0; }
        }
        .glass > * { position: relative; z-index: 1; }
        header { display: flex; align-items: center; gap: 14px; flex-wrap: wrap; }
        .logo {
            width: 50px; height: 50px; border-radius: 16px; flex: none;
            display: grid; place-items: center;
            color: var(--on-accent, #fff); font-size: 23px; font-weight: 700;
            background: linear-gradient(135deg, var(--logo-1, #6fd8ff), var(--logo-2, #3fc8ff) 52%, var(--logo-3, #8b6cff));
            box-shadow: 0 12px 26px var(--accent-glow, rgba(63, 200, 255, .5)), inset 0 1px 0 rgba(255, 255, 255, .55);
        }
        .titles { min-width: 0; flex: 1 1 240px; }
        h1 { margin: 0; font-size: clamp(20px, 2.4vw, 24px); font-weight: 650; letter-spacing: .2px; }
        .path { margin: 5px 0 0; font-size: 13px; color: var(--muted, #93a1bf); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .chips { display: flex; gap: 8px; flex-wrap: wrap; }
        .chip {
            padding: 7px 13px; border-radius: 999px; font-size: 12px; color: var(--text-2, #c7d2ea);
            background: var(--chip-bg, rgba(255, 255, 255, .07)); border: 1px solid var(--chip-border, rgba(255, 255, 255, .16));
            box-shadow: inset 0 1px 0 var(--item-gloss, rgba(255, 255, 255, .14));
            -webkit-backdrop-filter: blur(14px); backdrop-filter: blur(14px);
            white-space: nowrap;
        }
        .chip.tls { color: var(--accent, #3fc8ff); font-weight: 600; background: var(--accent-soft, rgba(63, 200, 255, .2)); border-color: transparent; }
        .toolbar { display: flex; justify-content: flex-end; margin-top: 22px; }
        .filter {
            width: min(280px, 100%); padding: 9px 15px; border-radius: 999px;
            font: inherit; font-size: 13px; color: var(--text, #f4f7ff);
            background: var(--inset-bg, rgba(255, 255, 255, .045));
            border: 1px solid var(--item-border, rgba(255, 255, 255, .14));
            outline: none; -webkit-appearance: none; appearance: none;
            transition: border-color .2s ease, box-shadow .2s ease, background .2s ease;
        }
        .filter::placeholder { color: var(--muted, #93a1bf); }
        .filter::-webkit-search-cancel-button { -webkit-appearance: none; }
        .filter:focus {
            border-color: var(--accent, #3fc8ff);
            background: var(--item-bg, rgba(255, 255, 255, .065));
            box-shadow: 0 0 0 3px var(--accent-soft, rgba(63, 200, 255, .2));
        }
        .list { display: flex; flex-direction: column; gap: 9px; margin-top: 24px; }
        .toolbar + .list { margin-top: 12px; }
        .item {
            position: relative; overflow: hidden;
            display: flex; align-items: center; gap: 13px;
            padding: 12px 15px; border-radius: 18px;
            color: var(--text, #f4f7ff); text-decoration: none;
            background: var(--item-bg, rgba(255, 255, 255, .065));
            border: 1px solid var(--item-border, rgba(255, 255, 255, .14));
            box-shadow: inset 0 1px 0 var(--item-gloss, rgba(255, 255, 255, .14)), 0 6px 18px var(--shadow-soft, rgba(0, 0, 0, .35));
            transition: background .22s ease, transform .22s ease, box-shadow .22s ease, border-color .22s ease;
            -webkit-tap-highlight-color: transparent;
        }
        .item::after {
            content: ""; position: absolute; inset: 0; border-radius: inherit; pointer-events: none;
            background: linear-gradient(118deg, var(--sheen, rgba(255, 255, 255, .14)), transparent 46%);
            opacity: 0; transition: opacity .24s ease;
        }
        .item > * { position: relative; z-index: 1; }
        .item:hover {
            background: var(--item-hover, rgba(255, 255, 255, .15));
            border-color: var(--glass-border-1, rgba(255, 255, 255, .44));
            transform: translateY(-2px);
            box-shadow: 0 16px 34px var(--shadow, rgba(0, 0, 0, .55)), inset 0 1px 0 var(--item-gloss, rgba(255, 255, 255, .14));
        }
        .item:hover::after { opacity: .9; }
        .item:active { transform: translateY(0) scale(.996); }
        .item:focus-visible { outline: 2px solid var(--accent, #3fc8ff); outline-offset: 3px; }
        .icon {
            width: 40px; height: 40px; border-radius: 13px; flex: none;
            display: grid; place-items: center; color: #fff;
            box-shadow: inset 0 1px 0 rgba(255, 255, 255, .5), 0 8px 18px var(--shadow-soft, rgba(0, 0, 0, .35));
        }
        .icon svg { width: 21px; height: 21px; display: block; }
        .icon.folder { background: linear-gradient(140deg, var(--icon-folder-1, #7ad4ff), var(--icon-folder-2, #3fc8ff)); }
        .icon.file { background: linear-gradient(140deg, var(--icon-file-1, #9aa8c8), var(--icon-file-2, #5b6b8c)); }
        .icon.back { background: linear-gradient(140deg, var(--icon-back-1, #c4b5ff), var(--icon-back-2, #6a5cf6)); }
        .name { flex: 1 1 auto; min-width: 0; font-size: 14px; font-weight: 550; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .meta { flex: none; font-size: 12px; color: var(--muted, #93a1bf); white-space: nowrap; }
        .meta.download {
            color: var(--accent, #3fc8ff); font-weight: 600; padding: 4px 10px; border-radius: 999px;
            background: var(--meta-download-bg, rgba(63, 200, 255, .16));
            box-shadow: inset 0 1px 0 var(--item-gloss, rgba(255, 255, 255, .14));
        }
        .empty {
            text-align: center; color: var(--muted, #93a1bf); font-size: 13px; padding: 36px 12px; border-radius: 18px;
            background: var(--inset-bg, rgba(255, 255, 255, .045)); border: 1px dashed var(--inset-border, rgba(255, 255, 255, .11));
        }
        footer { margin-top: 22px; text-align: center; font-size: 12px; color: var(--muted, #93a1bf); }
        @media (max-width: 640px) {
            body { padding: 14px 10px; }
            .glass { border-radius: 26px; padding: 18px 14px; }
            .logo { width: 42px; height: 42px; border-radius: 14px; font-size: 20px; }
            .filter { width: 100%; }
            .item { padding: 11px 12px; gap: 10px; border-radius: 16px; }
            .icon { width: 36px; height: 36px; border-radius: 12px; }
            .meta { display: none; }
            .meta.download { display: inline-flex; }
        }
        .no-motion .aurora i, .no-motion .glass::after { animation: none !important; }
        @media (prefers-reduced-motion: reduce) {
            .aurora i, .glass::after { animation: none !important; }
        }
        """;

    private const string DirectoryPageFilterScript = """
        <script>
        (function () {
            var input = document.getElementById("file-filter");
            var list = document.querySelector("nav.list");
            if (!input || !list) { return; }
            var items = Array.prototype.slice.call(list.querySelectorAll("a.item"));
            var empty = document.createElement("div");
            empty.className = "empty";
            empty.style.display = "none";
            empty.textContent = "没有匹配的文件或文件夹";
            list.appendChild(empty);
            input.addEventListener("input", function () {
                var query = input.value.trim().toLowerCase();
                var visible = 0;
                items.forEach(function (item) {
                    if (item.getAttribute("data-keep") === "1") { return; }
                    var nameNode = item.querySelector(".name");
                    var name = (nameNode ? nameNode.textContent : item.textContent).toLowerCase();
                    var match = !query || name.indexOf(query) !== -1;
                    item.style.display = match ? "" : "none";
                    if (match) { visible++; }
                });
                empty.style.display = query && visible === 0 ? "" : "none";
            });
        })();
        </script>
        """;

    /// <summary>
    /// 生成带液态玻璃主题的目录页 HTML（公开静态方法便于验证脚本复用；锚点结构保持与 ReceiverService.LinkRegex 兼容）。
    /// </summary>
    public static string BuildDirectoryPageHtml(string directory, string decodedPath)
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

        AppearanceSettings appearance = AppearanceManager.Current;
        PaletteDefinition palette = PaletteCatalog.Get(appearance.PaletteId);
        string bodyClass = appearance.ReduceMotion ? " class=\"no-motion\"" : string.Empty;
        bool showFilter = directories.Count + files.Count > 8;
        string colorSchemeMeta = appearance.Theme switch
        {
            AppearanceTheme.Light => "light",
            AppearanceTheme.Dark => "dark",
            _ => "dark light"
        };

        string displayPath = decodedPath == "/" ? "共享根目录" : decodedPath;
        var html = new StringBuilder();
        html.Append("<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        html.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        html.Append("<meta name=\"color-scheme\" content=\"").Append(colorSchemeMeta).Append("\">");
        if (appearance.Theme == AppearanceTheme.System)
        {
            html.Append("<meta name=\"theme-color\" media=\"(prefers-color-scheme: light)\" content=\"")
                .Append(palette.LightBackground[1]).Append("\">");
            html.Append("<meta name=\"theme-color\" content=\"").Append(palette.Background[1]).Append("\">");
        }
        else
        {
            string metaThemeColor = appearance.Theme == AppearanceTheme.Light
                ? palette.LightBackground[1]
                : palette.Background[1];
            html.Append("<meta name=\"theme-color\" content=\"").Append(metaThemeColor).Append("\">");
        }
        html.Append("<title>雷网文件传输 - ").Append(WebUtility.HtmlEncode(decodedPath)).Append("</title>");
        html.Append("<style>").Append(WebAppearanceCss.Build(appearance)).Append(DirectoryPageCss).Append("</style></head><body").Append(bodyClass).Append('>');
        html.Append("<div class=\"aurora\" aria-hidden=\"true\"><i></i><i></i><i></i><i></i><i></i></div>");
        html.Append("<div class=\"grain\" aria-hidden=\"true\"></div>");
        html.Append("<main class=\"glass\"><header>");
        html.Append("<div class=\"logo\" aria-hidden=\"true\">雷</div>");
        html.Append("<div class=\"titles\"><h1>共享文件</h1>");
        html.Append("<p class=\"path\">当前路径：").Append(WebUtility.HtmlEncode(displayPath)).Append("</p></div>");
        html.Append("<div class=\"chips\">");
        html.Append("<span class=\"chip\">").Append(directories.Count).Append(" 个文件夹</span>");
        html.Append("<span class=\"chip\">").Append(files.Count).Append(" 个文件 · ")
            .Append(NetworkService.HumanSize(totalBytes)).Append("</span>");
        html.Append("<span class=\"chip tls\">HTTPS 加密</span>");
        html.Append("</div></header>");
        if (showFilter)
        {
            html.Append("<div class=\"toolbar\"><input id=\"file-filter\" class=\"filter\" type=\"search\" ")
                .Append("placeholder=\"筛选文件或文件夹…\" autocomplete=\"off\" spellcheck=\"false\" ")
                .Append("aria-label=\"筛选文件或文件夹\"></div>");
        }
        html.Append("<nav class=\"list\">");

        if (decodedPath != "/")
        {
            html.Append("<a class=\"item\" href=\"../\" data-keep=\"1\">");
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
            long length = 0;
            DateTime modified = default;
            try
            {
                length = item.Length;
                modified = item.LastWriteTimeUtc;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            long modifiedSeconds = modified == default
                ? 0
                : new DateTimeOffset(modified).ToUnixTimeSeconds();

            html.Append("<a class=\"item\" href=\"").Append(href)
                .Append("\" data-size=\"").Append(length)
                .Append("\" data-mtime=\"").Append(modifiedSeconds).Append("\">");
            html.Append("<span class=\"icon file\" aria-hidden=\"true\">").Append(FileIconSvg).Append("</span>");
            html.Append("<span class=\"name\">").Append(WebUtility.HtmlEncode(item.Name)).Append("</span>");
            html.Append("<span class=\"meta\">").Append(NetworkService.HumanSize(length)).Append("</span>");
            html.Append("<span class=\"meta download\">下载</span>");
            html.Append("</a>");
        }

        if (directories.Count == 0 && files.Count == 0)
        {
            html.Append("<div class=\"empty\">这个文件夹是空的</div>");
        }

        html.Append("</nav><footer>雷网文件传输 · 局域网直连 · 传输全程强制 HTTPS</footer></main>");
        if (showFilter)
        {
            html.Append(DirectoryPageFilterScript);
        }
        html.Append("</body></html>");
        return html.ToString();
    }

    private async Task SendDirectoryAsync(
        Stream stream, string directory, string decodedPath,
        bool headOnly, CancellationToken cancellationToken)
    {
        string html = BuildDirectoryPageHtml(directory, decodedPath);
        byte[] body = Encoding.UTF8.GetBytes(html);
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
        long total = input.Length;
        await WriteHeadersAsync(
            stream, 200, GetContentType(path), total, disposition, cancellationToken);

        if (headOnly)
        {
            return;
        }

        string transferId = Guid.NewGuid().ToString("N");
        byte[] buffer = new byte[65536];
        long sent = 0;
        long lastReport = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            sent += read;
            long now = Environment.TickCount64;
            if (now - lastReport >= 200)
            {
                lastReport = now;
                OutgoingProgress?.Invoke(
                    new OutgoingUpdate(transferId, fileName, remote, sent, total, false));
            }
        }

        OutgoingProgress?.Invoke(
            new OutgoingUpdate(transferId, fileName, remote, sent, total, true));
        _log.Report($"[下载完成] {fileName} -> {remote}");
    }

    /// <summary>返回文件的 SHA-256 摘要，接收端用它校验传输完整性。</summary>
    private static async Task SendSha256Async(
        Stream stream, string path, bool headOnly, CancellationToken cancellationToken)
    {
        string hex;
        await using (var input = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true))
        {
            byte[] hash = await SHA256.HashDataAsync(input, cancellationToken);
            hex = Convert.ToHexString(hash);
        }

        byte[] body = Encoding.UTF8.GetBytes(hex);
        await WriteHeadersAsync(stream, 200, "text/plain; charset=utf-8", body.Length, null, cancellationToken);
        if (!headOnly)
        {
            await stream.WriteAsync(body, cancellationToken);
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
