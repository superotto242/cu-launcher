using System.Windows;
using System.Windows.Controls;
using CULauncher.Core.Services;
using Microsoft.Win32;

namespace CULauncher.Views;

public partial class OverviewView : UserControl
{
    public OverviewView()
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
        if (inst is null)
        {
            TxtTitle.Text = "概览";
            TxtPath.Text = "还没有添加游戏实例 —— 点右上角「添加实例」选择 CasualtiesUnknown.exe。";
            TxtBep.Text = "-";
            return;
        }

        TxtTitle.Text = inst.Name;
        TxtPath.Text = inst.Root + (inst.IsDemo ? "  ·  Demo（只读样本）" : "");

        var st = LauncherState.Manager?.Status();
        if (st is not null)
        {
            TxtBep.Text = st.Summary;
            TxtBepSub.Text = st.Issues.Count > 0
                ? string.Join("；", st.Issues)
                : $"plugins 下 {st.PluginFileCount} 个文件";
            TxtBep.Foreground = st.Installed && st.DoorstopEnabled
                ? (System.Windows.Media.Brush)FindResource("SuccessBrush")
                : (System.Windows.Media.Brush)FindResource("WarnBrush");
        }

        TxtProc.Text = LauncherState.Manager?.IsGameRunning() == true ? "运行中" : "未运行";
        TxtLogTime.Text = File.Exists(inst.LogFile)
            ? File.GetLastWriteTime(inst.LogFile).ToString("MM-dd HH:mm")
            : "无日志";
        TxtLogSub.Text = File.Exists(inst.LogFile)
            ? $"从上次启动已过 {Ago(File.GetLastWriteTime(inst.LogFile))}"
            : "还没有在装了 BepInEx 的情况下启动过";

        BtnInstallBep.Content = st?.Installed == true ? "修复 BepInEx 框架" : "安装 BepInEx 框架";

        _ = Task.Run(() =>
        {
            var scan = LauncherState.Manager?.Scan();
            if (scan is null) return;
            Dispatcher.Invoke(() =>
            {
                TxtMods.Text = scan.EnabledCount.ToString();
                TxtModsSub.Text = scan.DisabledCount > 0 ? $"另有 {scan.DisabledCount} 个已禁用" : "全部已启用";
            });
        });

        Diagnose();
    }

    private static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "刚刚";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} 分钟";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} 小时";
        return $"{(int)d.TotalDays} 天";
    }

    private void Diagnose()
    {
        var inst = LauncherState.Instance;
        ListHints.Items.Clear();
        if (inst is null) return;
        try
        {
            var d = LogAnalyzer.Analyze(inst.LogFile);
            TxtDiagEmpty.Visibility = d.Hints.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var h in d.Hints) ListHints.Items.Add("• " + h);
            if (d.Loaded.Count > 0)
                ListHints.Items.Add("• 日志里成功加载的插件：" + string.Join("、", d.Loaded.Select(p => p.Name).Distinct()));
            if (d.MissingDependencies.Count > 0)
                foreach (var m in d.MissingDependencies.Take(3)) ListHints.Items.Add("• 依赖相关：" + m);
        }
        catch (Exception ex)
        {
            ListHints.Items.Add("• 分析日志失败：" + ex.Message);
        }
    }

    private void BtnDiagnose_Click(object sender, RoutedEventArgs e)
    {
        Diagnose();
        Refresh();
    }

    private void BtnOpenGame_Click(object sender, RoutedEventArgs e)
    {
        if (LauncherState.Instance is not null) ModManager.OpenFolder(LauncherState.Instance.Root);
    }

    private void BtnOpenPlugins_Click(object sender, RoutedEventArgs e)
    {
        if (LauncherState.Instance is null) return;
        BepInExProbe.EnsureFolders(LauncherState.Instance);
        ModManager.OpenFolder(LauncherState.Instance.PluginsDir);
    }

    private void BtnOpenConfig_Click(object sender, RoutedEventArgs e)
    {
        if (LauncherState.Instance is null) return;
        BepInExProbe.EnsureFolders(LauncherState.Instance);
        ModManager.OpenFolder(LauncherState.Instance.ConfigDir);
    }

    private void BtnAddInstance_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择 CasualtiesUnknown.exe",
            Filter = "Casualties Unknown|CasualtiesUnknown.exe|可执行文件|*.exe",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() != true) return;
        var root = Path.GetDirectoryName(dlg.FileName)!;
        var probe = SteamLocator.TryLoadFromRoot(root);
        if (probe is null)
        {
            var r = MessageBox.Show(
                "这个目录看起来不是《未知伤亡》（找不到 CasualtiesUnknown_Data 或游戏 exe）。\n仍然添加吗？",
                "添加实例", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
        }
        LauncherState.AddInstance(root);
    }

    private void BtnRescan_Click(object sender, RoutedEventArgs e)
    {
        var added = LauncherState.Registry.DetectAndMerge(includeDemo: false);
        if (added.Count == 0)
            MessageBox.Show("没有发现新的 Steam 安装。\n如果游戏装在非 Steam 目录，请用「添加实例」手动选 exe。",
                "重新探测", MessageBoxButton.OK, MessageBoxImage.Information);
        else
            LauncherState.NotifyDataChanged();
        Refresh();
    }

    private async void BtnInstallBep_Click(object sender, RoutedEventArgs e)
    {
        var inst = LauncherState.Instance;
        if (inst is null) return;

        var st = BepInExProbe.Inspect(inst);
        var question = st.Installed
            ? $"检测到 BepInEx {st.Version}。\n\n要重新安装/修复框架吗？会覆盖 core 里的文件，模组配置不受影响。"
            : "将下载 BepInEx 5.4.23.5（x64，Unity Mono 版）并解压到游戏根目录。\n\n继续吗？";
        if (MessageBox.Show(question, "BepInEx 框架", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        Bar.Visibility = Visibility.Visible;
        TxtAction.Text = "正在下载 BepInEx…";
        var progress = new Progress<(long got, long total)>(p =>
        {
            TxtAction.Text = p.total > 0
                ? $"正在下载 BepInEx… {p.got * 100.0 / p.total:0}%"
                : $"正在下载 BepInEx… {p.got / 1024.0 / 1024.0:0.0} MB";
        });

        var installer = new BepInExInstaller(inst);
        var (ok, msg, issues) = await Task.Run(async () => await installer.InstallOnlineAsync(progress: progress));
        Bar.Visibility = Visibility.Collapsed;
        TxtAction.Text = msg;
        MessageBox.Show(msg + (issues.Count > 0 ? "\n\n" + string.Join("\n", issues) : ""),
            "BepInEx 框架", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Error);
        LauncherState.NotifyDataChanged();
        Refresh();
    }

    private async void BtnLaunchGame_Click(object sender, RoutedEventArgs e)
    {
        if (LauncherState.Manager is null) return;
        var viaSteam = LauncherState.Settings.LaunchViaSteam;
        var (ok, msg) = await Task.Run(() => LauncherState.Manager.Launch(null, viaSteam));
        TxtAction.Text = msg;
        if (!ok) MessageBox.Show(msg, "启动游戏", MessageBoxButton.OK, MessageBoxImage.Warning);
        Refresh();
    }

    private async void BtnDisableAll_Click(object sender, RoutedEventArgs e) => await SetAll(false);
    private async void BtnEnableAll_Click(object sender, RoutedEventArgs e) => await SetAll(true);

    private async Task SetAll(bool enabled)
    {
        var mgr = LauncherState.Manager;
        if (mgr is null) return;
        if (mgr.IsGameRunning())
        {
            MessageBox.Show("游戏正在运行，先关掉游戏再改模组。", "模组管理", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var action = enabled ? "启用" : "禁用";
        if (MessageBox.Show($"确定要{action}全部模组吗？", action + "全部", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        Bar.Visibility = Visibility.Visible;
        var (ok, errors) = await Task.Run(() => mgr.SetManyEnabled(mgr.Scan().Mods, enabled, null));
        Bar.Visibility = Visibility.Collapsed;
        TxtAction.Text = $"已{action} {ok} 个模组" + (errors.Count > 0 ? $"，{errors.Count} 个失败" : "");
        if (errors.Count > 0) MessageBox.Show(string.Join("\n", errors.Take(8)), action + "失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        LauncherState.NotifyDataChanged();
        Refresh();
    }
}
