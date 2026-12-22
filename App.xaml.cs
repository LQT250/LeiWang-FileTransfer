using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace LeiWang;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        string errorLogPath = WriteErrorLog(e.Exception, "界面线程异常");
        e.Handled = true;
        MessageBox.Show(
            $"程序遇到错误，详细信息已保存到：\n{errorLogPath}",
            "雷网文件传输",
            MessageBoxButton.OK,
            MessageBoxImage.Error
        );
        Current.Shutdown(-1);
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Exception exception = e.ExceptionObject as Exception
            ?? new Exception(e.ExceptionObject?.ToString() ?? "未知错误");
        WriteErrorLog(exception, "应用程序异常");
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteErrorLog(e.Exception, "后台任务异常");
        e.SetObserved();
    }

    private static string WriteErrorLog(Exception exception, string source)
    {
        string errorLogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LeiWang",
            "error.log"
        );

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(errorLogPath)!);
            File.AppendAllText(
                errorLogPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}",
                Encoding.UTF8
            );
        }
        catch
        {
            // 日志写入失败时仍保留系统默认错误处理。
        }

        return errorLogPath;
    }
}
