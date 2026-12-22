using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LeiWang;

public sealed class ShareServer : IDisposable
{
    private readonly IProgress<string> _log;
    private TcpListener? _listener;
    private CancellationTokenSource? _cancellation;

    public ShareServer(string rootDirectory, IProgress<string> log)
    {
        RootDirectory = Path.GetFullPath(rootDirectory);
        _log = log;
    }

    public string RootDirectory { get; }
    public int Port { get; private set; }
    public bool IsRunning => _listener is not null;

    public int Start(int startPort)
    {
        if (IsRunning)
        {
            return Port;
        }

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

        throw new InvalidOperationException($"端口 {startPort} 至 {startPort + 49} 均不可用");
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
            try
            {
                client.ReceiveTimeout = 15000;
                client.SendTimeout = 30000;
                NetworkStream stream = client.GetStream();
                using var reader = new StreamReader(
                    stream, Encoding.ASCII, false, 1024, leaveOpen: true
                );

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

                string decodedPath = Uri.UnescapeDataString(rawPath);
                string remote = client.Client.RemoteEndPoint?.ToString() ?? "未知客户端";
                _log.Report($"[请求] {remote}  {method} {decodedPath}");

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

                    await SendDirectoryAsync(stream, localPath, decodedPath, method == "HEAD", cancellationToken);
                    return;
                }

                if (File.Exists(localPath))
                {
                    await SendFileAsync(stream, localPath, remote, method == "HEAD", cancellationToken);
                    return;
                }

                await SendErrorAsync(stream, 404, "文件或目录不存在", method == "HEAD", cancellationToken);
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
                    await SendErrorAsync(client.GetStream(), 500, "服务器处理请求失败", false, cancellationToken);
                }
                catch
                {
                    // 响应已部分发送或连接已断开时不再重复写入。
                }
            }
        }
    }

    private async Task SendDirectoryAsync(
        NetworkStream stream, string directory, string decodedPath,
        bool headOnly, CancellationToken cancellationToken)
    {
        var directoryInfo = new DirectoryInfo(directory);
        var html = new StringBuilder();
        html.Append("<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        html.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        html.Append($"<title>雷网文件传输 - {WebUtility.HtmlEncode(decodedPath)}</title>");
        html.Append("<style>body{font-family:'Microsoft YaHei UI',sans-serif;margin:40px;color:#344054;background:#f3f5f7}");
        html.Append("main{max-width:1000px;margin:auto;background:white;border:1px solid #e4e7ec;border-radius:8px;padding:24px}");
        html.Append("h1{font-size:22px;color:#101828}a{display:block;padding:11px 8px;color:#245bdb;text-decoration:none;border-bottom:1px solid #eef2f6}");
        html.Append("a:hover{background:#f8fafc}.muted{color:#667085;font-size:13px}</style></head><body><main>");
        html.Append($"<h1>共享文件</h1><p class=\"muted\">当前路径：{WebUtility.HtmlEncode(decodedPath)}</p>");

        if (decodedPath != "/")
        {
            html.Append("<a href=\"../\">返回上级目录</a>");
        }

        foreach (DirectoryInfo item in directoryInfo.EnumerateDirectories().OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            string href = Uri.EscapeDataString(item.Name) + "/";
            html.Append($"<a href=\"{href}\">[文件夹] {WebUtility.HtmlEncode(item.Name)}</a>");
        }

        foreach (FileInfo item in directoryInfo.EnumerateFiles().OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            string href = Uri.EscapeDataString(item.Name);
            html.Append(
                $"<a href=\"{href}\">{WebUtility.HtmlEncode(item.Name)} " +
                $"<span class=\"muted\">{NetworkService.HumanSize(item.Length)}</span></a>"
            );
        }

        html.Append("</main></body></html>");
        byte[] body = Encoding.UTF8.GetBytes(html.ToString());
        await WriteHeadersAsync(stream, 200, "text/html; charset=utf-8", body.Length, null, cancellationToken);
        if (!headOnly)
        {
            await stream.WriteAsync(body, cancellationToken);
        }
    }

    private async Task SendFileAsync(
        NetworkStream stream, string path, string remote,
        bool headOnly, CancellationToken cancellationToken)
    {
        await using var input = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true
        );
        string fileName = Path.GetFileName(path);
        string disposition = $"attachment; filename*=UTF-8''{Uri.EscapeDataString(fileName)}";
        await WriteHeadersAsync(
            stream, 200, GetContentType(path), input.Length, disposition, cancellationToken
        );

        if (!headOnly)
        {
            await input.CopyToAsync(stream, 65536, cancellationToken);
            _log.Report($"[下载完成] {fileName} -> {remote}");
        }
    }

    private static async Task SendRedirectAsync(
        NetworkStream stream, string location, bool headOnly, CancellationToken cancellationToken)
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
        NetworkStream stream, int status, string message,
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
        NetworkStream stream, int status, string contentType, long contentLength,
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
    }

    public void Dispose()
    {
        Stop();
    }
}
