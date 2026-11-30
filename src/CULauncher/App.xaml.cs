using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using CULauncher.Core;

namespace CULauncher;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // 便携模式：data 目录始终在 exe 旁边
        AppPaths.BaseDir = AppContext.BaseDirectory;
        AppPaths.Ensure();

        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            WriteCrash(ex);
        };

        // 有些异常会被 WPF 自动化的边界吞掉（例如从 UI Automation 里触发的导航），
        // 记一份 first-chance 日志，排查这类"点了没反应"的问题时才有据可查。
        AppDomain.CurrentDomain.FirstChanceException += (_, args) =>
        {
            var ex = args.Exception;
            if (ex is not NullReferenceException and not InvalidOperationException and not XamlParseException) return;
            try
            {
                var path = Path.Combine(AppPaths.LogDir, "errors.log");
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                File.AppendAllText(path, $"[{DateTime.Now:HH:mm:ss}] {ex}\n\n");
            }
            catch { }
        };

        base.OnStartup(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteCrash(e.Exception);
        MessageBox.Show("启动器遇到一个未处理的错误：\n\n" + e.Exception.Message +
                        "\n\n详细信息已写入 data\\logs\\crash.log。", "未知伤亡启动器",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    private static void WriteCrash(Exception? ex)
    {
        try
        {
            var path = Path.Combine(AppPaths.LogDir, "crash.log");
            Directory.CreateDirectory(AppPaths.LogDir);
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch { }
    }
}
