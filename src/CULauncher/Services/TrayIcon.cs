using System.Drawing;
using System.Windows;
using CULauncher.Core.Services;
using WinForms = System.Windows.Forms;

namespace CULauncher.Services;

/// <summary>
/// 系统托盘图标（WinForms NotifyIcon）。关到托盘后程序还在后台，双击图标或点菜单「打开启动器」回来。
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Window _owner;
    private readonly WinForms.NotifyIcon _icon;
    private bool _disposed;

    public TrayIcon(Window owner)
    {
        _owner = owner;

        var menu = new WinForms.ContextMenuStrip { ShowImageMargin = false };
        menu.Items.Add(MakeItem("打开启动器", (_, _) => ShowMain()));
        menu.Items.Add(MakeItem("启动游戏", (_, _) => LaunchGame()));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(MakeItem("全部启用模组", (_, _) => SetAll(true)));
        menu.Items.Add(MakeItem("全部禁用模组", (_, _) => SetAll(false)));
        menu.Items.Add(MakeItem("打开 plugins 目录", (_, _) => OpenPlugins()));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(MakeItem("退出", (_, _) => ExitApp()));

        _icon = new WinForms.NotifyIcon
        {
            Text = "CUL启动器",
            Icon = LoadIcon(),
            Visible = true,
            ContextMenuStrip = menu
        };
        _icon.DoubleClick += (_, _) => ShowMain();
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left) ShowMain();
        };
        _icon.BalloonTipTitle = "CUL启动器";
        _icon.BalloonTipText = "程序还在托盘里，双击图标可以回到主界面。";

        try
        {
            var logDir = Path.Combine(AppPaths.DataDir, "logs");
            Directory.CreateDirectory(logDir);
            File.AppendAllText(Path.Combine(logDir, "tray.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} 托盘图标已创建，icon={_icon.Icon?.Width}x{_icon.Icon?.Height}{Environment.NewLine}");
        }
        catch { }
    }

    private static WinForms.ToolStripMenuItem MakeItem(string text, EventHandler onClick)
    {
        var item = new WinForms.ToolStripMenuItem(text);
        item.Click += onClick;
        return item;
    }

    private static System.Drawing.Icon LoadIcon()
    {
        try
        {
            var res = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (res?.Stream is { } s)
            {
                using (s) return new System.Drawing.Icon(s, new System.Drawing.Size(32, 32));
            }
        }
        catch { }
        try
        {
            // 退路：用 exe 自己的图标
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe)) return System.Drawing.Icon.ExtractAssociatedIcon(exe)!;
        }
        catch { }
        return (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone();
    }

    private void ShowMain()
    {
        _owner.Dispatcher.Invoke(() =>
        {
            _owner.Show();
            if (_owner.WindowState == WindowState.Minimized) _owner.WindowState = WindowState.Normal;
            _owner.Activate();
            _owner.Topmost = true;
            _owner.Topmost = false;
            _owner.Focus();
        });
    }

    private void HideToTray()
    {
        _owner.Hide();
        _icon.ShowBalloonTip(1500);
    }

    public void ToggleVisibility()
    {
        if (_owner.Visibility == Visibility.Visible) HideToTray();
        else ShowMain();
    }

    /// <summary>窗口最小化时由 MainWindow 调用。</summary>
    public void NotifyMinimized()
    {
        if (LauncherState.Settings.MinimizeToTray) HideToTray();
    }

    private async void LaunchGame()
    {
        try
        {
            var mgr = LauncherState.Manager;
            if (mgr is null) { ShowMain(); return; }
            var (ok, message) = await Task.Run(() => mgr.Launch(null, LauncherState.Settings.LaunchViaSteam));
            _icon.BalloonTipTitle = ok ? "已启动游戏" : "启动失败";
            _icon.BalloonTipText = message;
            _icon.ShowBalloonTip(2000);
        }
        catch (Exception ex)
        {
            _icon.BalloonTipTitle = "启动失败";
            _icon.BalloonTipText = ex.Message;
            _icon.ShowBalloonTip(3000);
        }
    }

    private async void SetAll(bool enabled)
    {
        try
        {
            var mgr = LauncherState.Manager;
            if (mgr is null) return;
            var (okCount, errors) = await Task.Run(() =>
            {
                var scan = mgr.Scan();
                var target = scan.Mods.Where(m => m.Enabled != enabled).ToList();
                return mgr.SetManyEnabled(target, enabled);
            });
            _icon.BalloonTipTitle = enabled ? "已启用" : "已禁用";
            _icon.BalloonTipText = okCount + " 个模组" + (errors.Count > 0 ? $"，{errors.Count} 个失败" : "");
            _icon.ShowBalloonTip(2000);
            LauncherState.NotifyDataChanged();
        }
        catch (Exception ex)
        {
            _icon.BalloonTipTitle = "操作失败";
            _icon.BalloonTipText = ex.Message;
            _icon.ShowBalloonTip(3000);
        }
    }

    private static void OpenPlugins()
    {
        var inst = LauncherState.Instance;
        if (inst is null) return;
        Directory.CreateDirectory(inst.PluginsDir);
        ModManager.OpenFolder(inst.PluginsDir);
    }

    private void ExitApp()
    {
        try { Dispose(); } catch { }
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _icon.Visible = false;
            _icon.Dispose();
        }
        catch { }
    }
}
