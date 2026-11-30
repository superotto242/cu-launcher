using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using CULauncher.Core.Services;

namespace CULauncher.Views;

public partial class ToolsView : UserControl
{
    public ToolsView()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
        LauncherState.InstanceChanged += OnInstanceChanged;
        Unloaded += (_, _) => LauncherState.InstanceChanged -= OnInstanceChanged;
    }

    private void OnInstanceChanged() => Dispatcher.Invoke(Refresh);

    private void Refresh()
    {
        var inst = LauncherState.Instance;
        if (inst is null) { TxtStatus.Text = "没有游戏实例"; return; }

        var st = BepInExProbe.Inspect(inst);
        TxtFrame.Text = st.Summary + (st.Version is null ? "" : $"（BepInEx {st.Version}）");
        BtnInstallFrame.Content = st.Installed ? "重新安装 / 修复" : "安装 BepInEx";

        var svc = new BackupService(inst);
        ListBackups.ItemsSource = svc.List();

        TxtSizes.Text = DescribeSizes(inst);
        AnalyzeLog();
    }

    private static string DescribeSizes(Core.Models.GameInstance inst)
    {
        string Size(string path)
        {
            try
            {
                if (!Directory.Exists(path)) return "0 B";
                var bytes = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                    .Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
                return bytes >= 1024 * 1024 ? (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB"
                    : (bytes / 1024.0).ToString("0") + " KB";
            }
            catch { return "?"; }
        }

        var data = AppPaths.DataDir;
        return $"临时文件 {Size(Path.Combine(data, "temp"))}　·　下载缓存 {Size(Path.Combine(data, "downloads"))}　·　" +
               $"自动备份 {Size(Path.Combine(data, "backups"))}　·　回收站 {Size(Path.Combine(data, "trash"))}";
    }

    private void AnalyzeLog()
    {
        var inst = LauncherState.Instance;
        if (inst is null) return;
        ListLogHints.Items.Clear();
        if (!File.Exists(inst.LogFile))
        {
            TxtLogSummary.Text = "没有找到 BepInEx/LogOutput.log —— 装好框架后启动一次游戏就会生成。";
            TxtLog.Text = "";
            return;
        }

        try
        {
            var d = LogAnalyzer.Analyze(inst.LogFile);
            TxtLogSummary.Text = $"最近写入：{d.WrittenAt:yyyy-MM-dd HH:mm}　·　共 {d.TotalLines} 行　·　" +
                                 $"声明加载 {d.PluginsToLoad} 个，实际 Loading {d.LoadedCount} 行　·　错误 {d.Errors.Count} 条";
            foreach (var h in d.Hints) ListLogHints.Items.Add("• " + h);
            if (d.Loaded.Count > 0)
                ListLogHints.Items.Add("• 已加载：" + string.Join("、", d.Loaded.Select(p => p.Name).Distinct()));
            var lines = File.ReadAllLines(inst.LogFile, Encoding.UTF8);
            var tail = lines.Length > 160 ? lines[^160..] : lines;
            TxtLog.Text = string.Join("\n", tail);
        }
        catch (Exception ex)
        {
            TxtLogSummary.Text = "分析日志失败：" + ex.Message;
            TxtLog.Text = "";
        }
    }

    private void BtnAnalyze_Click(object sender, RoutedEventArgs e) => AnalyzeLog();

    private void BtnCopyLog_Click(object sender, RoutedEventArgs e)
    {
        var inst = LauncherState.Instance;
        if (inst is null || !File.Exists(inst.LogFile)) return;
        try
        {
            Clipboard.SetText(File.ReadAllText(inst.LogFile, Encoding.UTF8));
            TxtStatus.Text = "日志已复制到剪贴板";
        }
        catch (Exception ex) { TxtStatus.Text = "复制失败：" + ex.Message; }
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        var inst = LauncherState.Instance;
        if (inst is null) return;
        if (File.Exists(inst.LogFile)) Process.Start(new ProcessStartInfo(inst.LogFile) { UseShellExecute = true });
        else ModManager.OpenFolder(inst.Root);
    }

    private async void BtnInstallFrame_Click(object sender, RoutedEventArgs e)
    {
        var inst = LauncherState.Instance;
        if (inst is null) return;
        if (MessageBox.Show("将从 GitHub 下载 BepInEx 5.4.23.5（x64）并解压到游戏根目录，已存在的话覆盖 core 文件。\n\n继续吗？",
                "BepInEx", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        TxtStatus.Text = "正在下载并安装 BepInEx…";
        var installer = new BepInExInstaller(inst);
        var (ok, msg, issues) = await Task.Run(async () => await installer.InstallOnlineAsync());
        TxtStatus.Text = msg;
        MessageBox.Show(msg + (issues.Count > 0 ? "\n\n" + string.Join("\n", issues) : ""), "BepInEx",
            MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Error);
        LauncherState.NotifyDataChanged();
        Refresh();
    }

    private void BtnToggleDoorstop_Click(object sender, RoutedEventArgs e)
    {
        var inst = LauncherState.Instance;
        if (inst is null) return;
        var st = BepInExProbe.Inspect(inst);
        if (!st.Installed)
        {
            MessageBox.Show("还没装 BepInEx。", "doorstop", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var installer = new BepInExInstaller(inst);
        var ok = installer.SetDoorstopEnabled(!st.DoorstopEnabled);
        TxtStatus.Text = ok ? (st.DoorstopEnabled ? "已关闭 doorstop（模组将不加载）" : "已启用 doorstop（模组会加载）") : "改动失败";
        Refresh();
    }

    private void BtnUninstallBep_Click(object sender, RoutedEventArgs e)
    {
        var inst = LauncherState.Instance;
        if (inst is null) return;
        if (LauncherState.Manager?.IsGameRunning() == true)
        {
            MessageBox.Show("游戏正在运行，先关掉游戏。", "卸载框架", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show("确定卸载 BepInEx 吗？\n\n会删除 winhttp.dll、doorstop_config.ini 和 BepInEx 目录（含所有模组！）。\n卸之前会自动打一份备份。",
                "卸载 BepInEx", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            new BackupService(inst).Create("卸载框架前", "pre-uninstall");
            new BepInExInstaller(inst).Uninstall();
            TxtStatus.Text = "已卸载 BepInEx，备份在 data\\backups";
        }
        catch (Exception ex)
        {
            TxtStatus.Text = "卸载失败：" + ex.Message;
            MessageBox.Show("卸载失败：" + ex.Message, "卸载框架", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        LauncherState.NotifyDataChanged();
        Refresh();
    }

    private void BtnBackup_Click(object sender, RoutedEventArgs e)
    {
        var inst = LauncherState.Instance;
        if (inst is null) return;
        try
        {
            var info = new BackupService(inst).Create("手动备份", "manual");
            TxtStatus.Text = info is null ? "没有可备份的内容" : "已备份：" + info.FileName;
        }
        catch (Exception ex) { TxtStatus.Text = "备份失败：" + ex.Message; }
        Refresh();
    }

    private void BtnRestore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BackupInfo info }) return;
        var inst = LauncherState.Instance;
        if (inst is null) return;
        if (LauncherState.Manager?.IsGameRunning() == true)
        {
            MessageBox.Show("游戏正在运行，先关掉游戏。", "还原备份", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show($"用备份「{info.FileName}」覆盖当前的 plugins / config 吗？\n\n当前状态会先自动备份一份。",
                "还原备份", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            new BackupService(inst).Restore(info.FilePath);
            TxtStatus.Text = "已还原：" + info.FileName;
            LauncherState.NotifyDataChanged();
        }
        catch (Exception ex)
        {
            TxtStatus.Text = "还原失败：" + ex.Message;
            MessageBox.Show("还原失败：" + ex.Message, "还原备份", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        Refresh();
    }

    private void BtnDeleteBackup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BackupInfo info }) return;
        if (MessageBox.Show($"删除备份「{info.FileName}」？", "删除备份",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { new BackupService(LauncherState.Instance!).Delete(info.FilePath); } catch { }
        Refresh();
    }

    private void BtnOpenBackups_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(AppPaths.DataDir, "backups");
        Directory.CreateDirectory(dir);
        ModManager.OpenFolder(dir);
    }

    private void BtnCleanTemp_Click(object sender, RoutedEventArgs e) => CleanDir(Path.Combine(AppPaths.DataDir, "temp"), "临时文件");
    private void BtnCleanCache_Click(object sender, RoutedEventArgs e) => CleanDir(Path.Combine(AppPaths.DataDir, "downloads"), "下载缓存");

    private void CleanDir(string dir, string label)
    {
        if (!Directory.Exists(dir)) { TxtStatus.Text = label + "本来就是空的"; return; }
        try
        {
            var count = 0;
            foreach (var d in Directory.GetDirectories(dir)) { Directory.Delete(d, true); count++; }
            foreach (var f in Directory.GetFiles(dir)) { File.Delete(f); count++; }
            TxtStatus.Text = $"已清理{label}：{count} 项";
        }
        catch (Exception ex) { TxtStatus.Text = "清理失败：" + ex.Message; }
        Refresh();
    }

    private void BtnOpenTrash_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(AppPaths.DataDir, "trash");
        Directory.CreateDirectory(dir);
        ModManager.OpenFolder(dir);
    }

    private void BtnOpenData_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        ModManager.OpenFolder(AppPaths.DataDir);
    }

    private void BtnOpenGame_Click(object sender, RoutedEventArgs e)
    {
        if (LauncherState.Instance is not null) ModManager.OpenFolder(LauncherState.Instance.Root);
    }

    private void BtnRebuildIndex_Click(object sender, RoutedEventArgs e)
    {
        var mgr = LauncherState.Manager;
        if (mgr is null) return;
        try
        {
            var scan = mgr.Scan();
            mgr.Store.Save();
            TxtStatus.Text = $"索引已重建：{scan.Mods.Count} 个模组（启用 {scan.EnabledCount}）";
            LauncherState.NotifyDataChanged();
        }
        catch (Exception ex) { TxtStatus.Text = "重建失败：" + ex.Message; }
        Refresh();
    }

    private void BtnEnsureFolders_Click(object sender, RoutedEventArgs e)
    {
        var inst = LauncherState.Instance;
        if (inst is null) return;
        try
        {
            BepInExProbe.EnsureFolders(inst);
            TxtStatus.Text = "目录结构已就绪";
        }
        catch (Exception ex) { TxtStatus.Text = "失败：" + ex.Message; }
        Refresh();
    }
}
