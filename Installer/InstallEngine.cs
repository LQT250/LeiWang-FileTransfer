using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace LeiWang.Installer;

/// <summary>下载最新发布版并完成本地安装的核心逻辑。</summary>
public static class InstallEngine
{
    public const string RepoUrl = "https://github.com/LQT250/LeiWang-FileTransfer";
    private const string AppExeName = "雷网文件传输.exe";
    private const string AppFolderName = "雷网文件传输";
    private const string EmbeddedPayloadName = "LeiWang.Payload.zip";

    /// <summary>离线安装包内嵌了完整程序，安装过程不需要网络。</summary>
    public static bool HasEmbeddedPayload
    {
        get { return typeof(InstallEngine).Assembly.GetManifestResourceStream(EmbeddedPayloadName) != null; }
    }

    public static string GetInstallDirectory(string installRoot)
    {
        return Path.Combine(installRoot, AppFolderName);
    }

    public static string GetAppExePath(string installRoot)
    {
        return Path.Combine(GetInstallDirectory(installRoot), AppExeName);
    }

    // GitHub 会剥离资产文件名里的非 ASCII 字符，历史资产的实际下载名是 "-Windows64-.zip"。
    // 未来版本在 Actions 中改用纯英文名 LeiWang-Windows64.zip。
    public static string[] GetDownloadUrls()
    {
        return new[]
        {
            RepoUrl + "/releases/latest/download/LeiWang-Windows64.zip",
            RepoUrl + "/releases/latest/download/-Windows64-.zip"
        };
    }

    public static async Task InstallAsync(
        string installRoot,
        bool desktopShortcut,
        bool startMenuShortcut,
        bool launchAfterInstall,
        IProgress<string> log,
        IProgress<int> percent,
        CancellationToken cancellationToken)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

        string installDirectory = GetInstallDirectory(installRoot);
        string appExePath = GetAppExePath(installRoot);
        if (File.Exists(appExePath))
        {
            throw new InvalidOperationException("安装目录中已存在程序，请先删除或选择其他安装位置。");
        }

        string tempZip = Path.Combine(Path.GetTempPath(), "LeiWangSetup_" + Guid.NewGuid().ToString("N") + ".zip");
        string tempExtract = Path.Combine(Path.GetTempPath(), "LeiWangSetup_" + Guid.NewGuid().ToString("N"));
        bool embedded = HasEmbeddedPayload;
        int extractStart = embedded ? 18 : 70;
        const int ExtractEnd = 90;
        const int MoveEnd = 99;

        object percentLock = new object();
        int lastPercent = -1;
        Action<int> reportPercent = value =>
        {
            int toReport;
            lock (percentLock)
            {
                int clamped = Math.Max(0, Math.Min(100, value));
                if (clamped <= lastPercent)
                {
                    return;
                }
                lastPercent = clamped;
                toReport = clamped;
            }
            percent?.Report(toReport);
        };

        try
        {
            reportPercent(0);
            if (embedded)
            {
                Emit(log, "正在读取内置安装包（无需联网）…");
                await ExtractEmbeddedPayloadAsync(tempZip, reportPercent, extractStart, cancellationToken);
                Emit(log, "安装包读取完成。");
            }
            else
            {
                Emit(log, "正在从 GitHub 下载最新版本…");
                await DownloadAsync(tempZip, log, reportPercent, extractStart, cancellationToken);
            }

            Emit(log, "正在解压安装文件…");
            reportPercent(extractStart);
            await Task.Run(
                () => ExtractZipWithProgress(tempZip, tempExtract, reportPercent, extractStart, ExtractEnd, cancellationToken),
                cancellationToken);

            string exePath = LocateAppExe(tempExtract);
            string sourceDirectory = Path.GetDirectoryName(exePath);
            Emit(log, "正在写入安装目录…");
            reportPercent(ExtractEnd);
            await Task.Run(
                () => MoveDirectory(sourceDirectory, installDirectory, reportPercent, ExtractEnd, MoveEnd, cancellationToken),
                cancellationToken);

            if (desktopShortcut || startMenuShortcut)
            {
                Emit(log, "正在创建快捷方式…");
                await Task.Run(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (desktopShortcut)
                    {
                        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                        CreateShortcut(Path.Combine(desktop, "雷网文件传输.lnk"), appExePath, installDirectory, log);
                    }
                    if (startMenuShortcut)
                    {
                        string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                        CreateShortcut(Path.Combine(programs, "雷网文件传输.lnk"), appExePath, installDirectory, log);
                    }
                }, cancellationToken);
            }

            Emit(log, "安装完成：" + appExePath);
            reportPercent(100);

            if (launchAfterInstall)
            {
                Process.Start(new ProcessStartInfo(appExePath)
                {
                    UseShellExecute = true,
                    WorkingDirectory = installDirectory
                });
            }
        }
        finally
        {
            TryDeleteFile(tempZip);
            TryDeleteDirectory(tempExtract);
        }
    }

    public static void CreateShortcut(string linkPath, string targetPath, string workingDirectory, IProgress<string> log)
    {
        string script =
            "$ws=New-Object -ComObject WScript.Shell;" +
            " $s=$ws.CreateShortcut('" + EscapePowerShell(linkPath) + "');" +
            " $s.TargetPath='" + EscapePowerShell(targetPath) + "';" +
            " $s.WorkingDirectory='" + EscapePowerShell(workingDirectory) + "';" +
            " $s.IconLocation='" + EscapePowerShell(targetPath) + ",0';" +
            " $s.Save()";

        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -Command \"" + script + "\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using (Process process = Process.Start(startInfo))
        {
            if (!process.WaitForExit(20000))
            {
                throw new TimeoutException("创建快捷方式超时。");
            }
        }

        if (!File.Exists(linkPath))
        {
            throw new InvalidOperationException("快捷方式创建失败：" + linkPath);
        }
        Emit(log, "已创建快捷方式：" + linkPath);
    }

    private static async Task ExtractEmbeddedPayloadAsync(
        string destination, Action<int> reportPercent, int endPercent, CancellationToken cancellationToken)
    {
        using (Stream source = typeof(InstallEngine).Assembly.GetManifestResourceStream(EmbeddedPayloadName))
        {
            if (source == null)
            {
                throw new InvalidOperationException("安装包内容缺失，请重新下载安装程序。");
            }

            long total = source.Length;
            using (var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                byte[] buffer = new byte[81920];
                long copied = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
                {
                    await target.WriteAsync(buffer, 0, read, cancellationToken);
                    copied += read;
                    if (total > 0)
                    {
                        reportPercent((int)(copied * endPercent / total));
                    }
                }
            }
        }
        reportPercent(endPercent);
    }

    private static async Task DownloadAsync(
        string destination, IProgress<string> log, Action<int> reportPercent, int endPercent, CancellationToken cancellationToken)
    {
        Exception lastError = null;
        foreach (string url in GetDownloadUrls())
        {
            Emit(log, "正在下载：" + url);
            try
            {
                using (var client = new WebClient())
                {
                    client.DownloadProgressChanged += (s, e) =>
                        reportPercent(e.ProgressPercentage * endPercent / 100);
                    using (cancellationToken.Register(client.CancelAsync))
                    {
                        await client.DownloadFileTaskAsync(new Uri(url), destination);
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();
                reportPercent(endPercent);
                Emit(log, "下载完成。");
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
                Emit(log, "该地址下载失败：" + ex.Message);
            }
        }

        throw new InvalidOperationException(
            "所有下载地址都失败了。请检查网络后重试，或直接在浏览器打开 " + RepoUrl + "/releases 手动下载压缩包。",
            lastError);
    }

    private static void ExtractZipWithProgress(
        string zipPath,
        string destination,
        Action<int> reportPercent,
        int startPercent,
        int endPercent,
        CancellationToken cancellationToken)
    {
        string destinationRoot = Path.GetFullPath(destination);
        if (!destinationRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
        {
            destinationRoot += Path.DirectorySeparatorChar;
        }
        Directory.CreateDirectory(destinationRoot);
        reportPercent(startPercent);

        using (ZipArchive archive = ZipFile.OpenRead(zipPath))
        {
            long totalBytes = 0;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                totalBytes += Math.Max(0, entry.Length);
            }
            if (totalBytes <= 0)
            {
                totalBytes = 1;
            }

            long completedBytes = 0;
            byte[] buffer = new byte[81920];
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string fullPath = Path.GetFullPath(Path.Combine(destinationRoot, entry.FullName));
                if (!fullPath.StartsWith(destinationRoot, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("安装包中包含非法路径：" + entry.FullName);
                }

                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(fullPath);
                    continue;
                }

                string parent = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                using (Stream input = entry.Open())
                using (var output = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
                {
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, read);
                        completedBytes += read;
                        int mapped = startPercent + (int)((long)(endPercent - startPercent) * Math.Min(completedBytes, totalBytes) / totalBytes);
                        reportPercent(mapped);
                    }
                }
            }
        }
        reportPercent(endPercent);
    }

    private static string LocateAppExe(string root)
    {
        string[] matches = Directory.GetFiles(root, AppExeName, SearchOption.AllDirectories);
        if (matches.Length > 0)
        {
            return matches[0];
        }

        string best = null;
        long bestSize = -1;
        foreach (string exe in Directory.GetFiles(root, "*.exe", SearchOption.AllDirectories))
        {
            if (string.Equals(Path.GetFileName(exe), "createdump.exe", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            long size = new FileInfo(exe).Length;
            if (size > bestSize)
            {
                bestSize = size;
                best = exe;
            }
        }

        if (best == null)
        {
            throw new FileNotFoundException("压缩包中未找到主程序。");
        }
        return best;
    }

    private static void MoveDirectory(
        string source,
        string target,
        Action<int> reportPercent,
        int startPercent,
        int endPercent,
        CancellationToken cancellationToken)
    {
        if (Directory.Exists(target))
        {
            Directory.Delete(target, true);
        }
        reportPercent(startPercent);
        try
        {
            Directory.Move(source, target);
        }
        catch (IOException)
        {
            CopyDirectory(source, target, reportPercent, startPercent, endPercent, cancellationToken);
            Directory.Delete(source, true);
        }
        reportPercent(endPercent);
    }

    private static void CopyDirectory(
        string source,
        string target,
        Action<int> reportPercent,
        int startPercent,
        int endPercent,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(target);
        foreach (string directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.Combine(target, directory.Substring(source.Length + 1)));
        }

        string[] files = Directory.GetFiles(source, "*", SearchOption.AllDirectories);
        long totalBytes = 0;
        foreach (string file in files)
        {
            totalBytes += new FileInfo(file).Length;
        }
        if (totalBytes <= 0)
        {
            totalBytes = 1;
        }

        long completedBytes = 0;
        byte[] buffer = new byte[81920];
        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string targetFile = Path.Combine(target, file.Substring(source.Length + 1));
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(targetFile, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
            {
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    completedBytes += read;
                    int mapped = startPercent + (int)((long)(endPercent - startPercent) * Math.Min(completedBytes, totalBytes) / totalBytes);
                    reportPercent(mapped);
                }
            }
        }
    }

    private static void Emit(IProgress<string> log, string message)
    {
        log?.Report(message);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 临时文件由系统临时目录清理机制兜底。
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch
        {
            // 临时目录由系统临时目录清理机制兜底。
        }
    }

    private static string EscapePowerShell(string value)
    {
        return value.Replace("'", "''");
    }
}
