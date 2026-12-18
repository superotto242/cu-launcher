using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CULauncher.Core.Models;
using CULauncher.Core.Services;
using Microsoft.Win32;
using ModEntry = CULauncher.Core.Models.ModEntry;

namespace CULauncher.Views;

/// <summary>模组列表里的一行。</summary>
public class ModRow : INotifyPropertyChanged
{
    private bool _enabled;
    private string _state = "";
    private Brush _stateBrush = Brushes.Gray;

    public ModEntry Mod { get; }

    public ModRow(ModEntry mod)
    {
        Mod = mod;
        _enabled = mod.Enabled;
        Name = mod.DisplayName;
        Sub = string.IsNullOrWhiteSpace(mod.PluginGuid) ? mod.RelPath : mod.PluginGuid;
        SourceLabel = mod.Source?.Label ?? "本地";
        SizeText = FmtSize(mod.SizeBytes);
        RefreshState();
    }

    public string Name { get; }
    public string Sub { get; }
    /// <summary>显示用的是「手动版本 → DLL 版本 → 程序集版本」；手动设过的会带个 ✎ 标记。</summary>
    public string Version => (string.IsNullOrWhiteSpace(Mod.DisplayVersion) ? "-" : Mod.DisplayVersion) + (Mod.HasManualVersion ? " ✎" : "");
    public Brush VersionBrush
    {
        get
        {
            var win = Application.Current?.MainWindow ?? Application.Current?.Windows.OfType<Window>().FirstOrDefault();
            return Mod.HasManualVersion
                ? (win?.TryFindResource("AccentBrush") as Brush) ?? Brushes.OrangeRed
                : (win?.TryFindResource("TextBrush") as Brush) ?? Brushes.WhiteSmoke;
        }
    }
    public string VersionTip => Mod.HasManualVersion
        ? $"手动设定的版本号：{Mod.ManualVersion}（DLL 里写的是 {Mod.Version ?? "-"}）。\n点这里可以修改或清除。"
        : $"DLL 里读到的版本：{Mod.Version ?? "-"}。\n点这里可以手动改版本号（只改启动器里的记录，不动模组文件）。";
    public void RefreshVersion() { OnPropertyChanged(nameof(Version)); OnPropertyChanged(nameof(VersionBrush)); OnPropertyChanged(nameof(VersionTip)); }
    public string SourceLabel { get; }
    public string SizeText { get; }
    public string RelPath => Mod.RelPath;

    /// <summary>能直达 Nexus 页面就显示「N 网」，否则按名字给个搜索入口。</summary>
    public string NexusLabel => HasNexus ? "N 网页面" : "查找 N 网条目";

    public bool HasNexus => Mod.Source?.NexusModId is > 0;

    public string? NexusUrl => Mod.Source?.NexusModId is > 0
        ? $"https://www.nexusmods.com/{NexusClient.GameDomain}/mods/{Mod.Source!.NexusModId}"
        : Mod.Source?.Url;

    public string SearchUrl =>
        $"https://www.nexusmods.com/{NexusClient.GameDomain}/search/?gsearch=" +
        Uri.EscapeDataString(Mod.DisplayName) + "&gsearchtype=mods";

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            OnPropertyChanged();
        }
    }

    public string State
    {
        get => _state;
        private set { _state = value; OnPropertyChanged(); }
    }

    public Brush StateBrush
    {
        get => _stateBrush;
        private set { _stateBrush = value; OnPropertyChanged(); }
    }

    public void RefreshState()
    {
        var win = Application.Current?.MainWindow ?? Application.Current?.Windows.OfType<Window>().FirstOrDefault();
        Brush Pick(string key) => (win?.TryFindResource(key) as Brush) ?? Brushes.Gray;
        var ok = Pick("SuccessBrush");
        var warn = Pick("WarnBrush");
        var danger = Pick("DangerBrush");
        var dim = Pick("SubTextBrush");

        if (Mod.HasUpdateAvailable)
        {
            State = "有更新";
            StateBrush = warn;
        }
        else if (Mod.Dependencies.Any(d => !d.Satisfied))
        {
            State = "缺少依赖";
            StateBrush = danger;
        }
        else if (Mod.Warnings.Any(w => w.Contains("重复")))
        {
            State = "重复冲突";
            StateBrush = danger;
        }
        else if (Mod.Enabled)
        {
            State = "已启用";
            StateBrush = ok;
        }
        else
        {
            State = "已禁用";
            StateBrush = dim;
        }
    }

    private static string FmtSize(long b) => b switch
    {
        <= 0 => "-",
        < 1024 => b + " B",
        < 1024 * 1024 => (b / 1024.0).ToString("0.#") + " KB",
        _ => (b / 1024.0 / 1024.0).ToString("0.#") + " MB"
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? n = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public partial class ModsView : UserControl
{
    private readonly ObservableCollection<ModRow> _all = new();
    private ModScanResult? _scan;
    private bool _busy;

    public ModsView()
    {
        InitializeComponent();
        Grid.ItemsSource = _all;
        // 页面被缓存、来回切换时会反复 Unloaded/Loaded：Loaded 里重新订阅，Refresh 也能拿到最新磁盘状态
        Loaded += (_, _) => { LauncherState.InstanceChanged -= OnInstanceChanged; LauncherState.InstanceChanged += OnInstanceChanged; Refresh(); };
        Unloaded += (_, _) => LauncherState.InstanceChanged -= OnInstanceChanged;
    }

    private void OnInstanceChanged() => Dispatcher.Invoke(() => { _scan = null; Refresh(); });

    /// <summary>外部（比如改完手动版本后）请求重新扫盘刷新这个页面。</summary>
    public void RefreshFromDisk() => Refresh();

    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private async void Refresh()
    {
        if (_busy) return;
        var mgr = LauncherState.Manager;
        if (mgr is null) { TxtStatus.Text = "没有游戏实例"; return; }
        _busy = true;
        Bar.Visibility = Visibility.Visible;
        TxtStatus.Text = "正在扫描模组…";
        try
        {
            var scan = await Task.Run(() => mgr.Scan());
            _scan = scan;
            Rebuild();
            TxtSub.Text = $"共 {_scan.Mods.Count} 个模组：启用 {_scan.EnabledCount}，禁用 {_scan.DisabledCount}。勾选即启用，拖入压缩包直接安装；版本号带 ✎ 的点一下可以改。";
            TxtStatus.Text = _scan.Notes.Count > 0 ? string.Join("；", _scan.Notes.Take(3)) : "扫描完成";
        }
        catch (Exception ex)
        {
            TxtStatus.Text = "扫描失败：" + ex.Message;
        }
        finally
        {
            Bar.Visibility = Visibility.Collapsed;
            _busy = false;
        }
    }

    /// <summary>按当前扫描结果 + 过滤条件重建列表（勾选状态从 ModEntry 来，不会丢）。</summary>
    private void Rebuild()
    {
        var q = TxtFilter.Text?.Trim() ?? "";
        var showDisabled = ChkShowDisabled.IsChecked == true;
        _all.Clear();
        if (_scan is null) { UpdateEmptyHint(); return; }
        var items = _scan.Mods.AsEnumerable();
        if (!showDisabled) items = items.Where(m => m.Enabled);
        if (q.Length > 0)
            items = items.Where(m =>
                (m.DisplayName ?? "").Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                (m.PluginGuid ?? "").Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                (m.PluginName ?? "").Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                m.RelPath.Contains(q, StringComparison.CurrentCultureIgnoreCase));
        foreach (var m in items.OrderByDescending(m => m.Enabled)
                               .ThenBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase))
            _all.Add(new ModRow(m));

        // 空状态：区分"真没有模组"和"过滤后没结果"
        UpdateEmptyHint();
    }

    private void UpdateEmptyHint()
    {
        if (TxtEmpty is null) return;
        TxtEmpty.Visibility = _all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (TxtEmpty.Children.Count > 1 && TxtEmpty.Children[1] is TextBlock detail)
            detail.Text = _scan is not null && _scan.Mods.Count > 0
                ? "没有匹配的模组。换个关键词，或勾上「显示已禁用」。"
                : "把 .dll 或压缩包拖进这个窗口，或点右上角「安装模组…」；也可以先去「模组仓库」找。";
    }

    private void TxtFilter_TextChanged(object sender, TextChangedEventArgs e) => Rebuild();

    /// <summary>点版本号：弹窗手动设定/清除这个模组的版本号。</summary>
    private async void RowVersion_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ModRow row }) return;
        e.Handled = true;
        var dlg = new ModVersionWindow(row.Mod) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;
        row.RefreshVersion();
        LauncherState.NotifyDataChanged();
        // 重新扫盘，让扫描器把新旧 DLL 的情况同步进记录（比如本地覆盖更新后自动失效旧的手动版本）
        await Task.Delay(60);
        Refresh();
    }

    private void ChkShowDisabled_Changed(object sender, RoutedEventArgs e) => Rebuild();

    private async void RowCheck_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: ModRow row } chk) return;
        if (LauncherState.Manager is null) return;
        if (LauncherState.Manager.IsGameRunning())
        {
            MessageBox.Show("游戏正在运行，先关掉游戏再改模组。", "模组管理", MessageBoxButton.OK, MessageBoxImage.Warning);
            chk.IsChecked = row.Mod.Enabled;
            return;
        }
        var want = chk.IsChecked == true;
        var (ok, msg) = await Task.Run(() => LauncherState.Manager.SetEnabled(row.Mod, want));
        if (!ok)
        {
            chk.IsChecked = row.Mod.Enabled;
            MessageBox.Show(msg, "修改模组状态失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        row.Mod.Enabled = want;
        row.Enabled = want;
        row.RefreshState();
        LauncherState.NotifyDataChanged();
        TxtStatus.Text = msg;
    }

    private List<ModRow> SelectedRows =>
        Grid.SelectedItems.Cast<ModRow>().ToList();

    private async void BtnEnableSel_Click(object sender, RoutedEventArgs e) => await SetSelected(true);
    private async void BtnDisableSel_Click(object sender, RoutedEventArgs e) => await SetSelected(false);

    private async Task SetSelected(bool enabled)
    {
        var rows = SelectedRows;
        if (rows.Count == 0) { TxtStatus.Text = "先选中模组"; return; }
        if (LauncherState.Manager is null) return;
        if (LauncherState.Manager.IsGameRunning())
        {
            MessageBox.Show("游戏正在运行，先关掉游戏再改模组。", "模组管理", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Bar.Visibility = Visibility.Visible;
        var (ok, errors) = await Task.Run(() => LauncherState.Manager.SetManyEnabled(rows.Select(r => r.Mod), enabled, null));
        Bar.Visibility = Visibility.Collapsed;
        foreach (var r in rows) { r.Mod.Enabled = enabled; r.Enabled = enabled; r.RefreshState(); }
        TxtStatus.Text = $"已{(enabled ? "启用" : "禁用")} {ok} 个" + (errors.Count > 0 ? $"，{errors.Count} 个失败" : "");
        if (errors.Count > 0) MessageBox.Show(string.Join("\n", errors.Take(8)), "部分失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        LauncherState.NotifyDataChanged();
    }

    private void BtnOpenSel_Click(object sender, RoutedEventArgs e)
    {
        var inst = LauncherState.Instance;
        if (inst is null) return;
        var row = SelectedRows.FirstOrDefault();
        if (row is null)
        {
            ModManager.OpenFolder(inst.PluginsDir);
            return;
        }
        var root = row.Mod.Enabled ? inst.PluginsDir : inst.DisabledDir;
        var target = row.Mod.IsDirectory
            ? Path.Combine(root, row.Mod.RelPath)
            : Path.GetDirectoryName(Path.Combine(root, row.Mod.RelPath))!;
        if (Directory.Exists(target)) ModManager.OpenFolder(target);
        else ModManager.OpenFolder(root);
    }

    private void BtnUninstallSel_Click(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows;
        if (rows.Count == 0) { TxtStatus.Text = "先选中模组"; return; }
        if (LauncherState.Manager is null) return;
        if (LauncherState.Manager.IsGameRunning())
        {
            MessageBox.Show("游戏正在运行，先关掉游戏再卸载模组。", "卸载模组", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var names = string.Join("\n", rows.Select(r => "· " + r.Name));
        if (!LauncherState.Settings.ConfirmBeforeUninstall ||
            MessageBox.Show($"确定要卸载以下模组吗？\n\n{names}\n\n它们会被移到 data\\trash，可手动恢复。",
                "卸载模组", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var lines = new List<string>();
        foreach (var r in rows)
        {
            var (ok, msg) = LauncherState.Manager.Uninstall(r.Mod);
            lines.Add((ok ? "✓ " : "✗ ") + r.Name + "：" + msg);
        }
        MessageBox.Show(string.Join("\n", lines), "卸载结果", MessageBoxButton.OK, MessageBoxImage.Information);
        LauncherState.NotifyDataChanged();
        Refresh();
    }

    private async void BtnInstall_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择模组压缩包或 dll",
            Filter = "模组文件|*.zip;*.7z;*.rar;*.dll;*.tar|压缩包|*.zip;*.7z;*.rar;*.tar|插件 dll|*.dll|所有文件|*.*",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dlg.ShowDialog() != true) return;
        await InstallPaths(dlg.FileNames);
    }

    private async void BtnInstallFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选中要安装的模组文件夹（在文件夹里点「打开」，再点此处文件名输入框回车）",
            CheckFileExists = false,
            ValidateNames = false,
            FileName = "选择此文件夹"
        };
        if (dlg.ShowDialog() != true) return;
        var dir = Path.GetDirectoryName(dlg.FileName)!;
        await InstallPaths(new[] { dir });
    }

    private async Task InstallPaths(IEnumerable<string> paths)
    {
        var mgr = LauncherState.Manager;
        var inst = LauncherState.Instance;
        if (mgr is null || inst is null) return;
        if (mgr.IsGameRunning())
        {
            MessageBox.Show("游戏正在运行，先关掉游戏再装模组。", "安装模组", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Bar.Visibility = Visibility.Visible;
        TxtStatus.Text = "正在安装…";
        var lines = new List<string>();
        var installedRel = new List<string>();
        foreach (var p in paths)
        {
            try
            {
                var result = await Task.Run(() => new ModInstaller(inst, mgr.Store).Install(p));
                foreach (var it in result.Items)
                {
                    lines.Add("✓ " + it.Name + (!string.IsNullOrEmpty(it.Version) ? " " + it.Version : "") + (it.Replaced ? "（已替换旧版本）" : ""));
                    if (!string.IsNullOrEmpty(it.RelPath)) installedRel.Add(it.RelPath);
                }
                foreach (var w in result.Warnings) lines.Add("! " + w);
                foreach (var m in result.Messages) lines.Add(m);
                if (!result.Success && result.Messages.Count == 0) lines.Add("✗ " + Path.GetFileName(p) + "：" + result.Summary);
            }
            catch (Exception ex)
            {
                lines.Add("✗ " + Path.GetFileName(p) + "：" + ex.Message);
            }
        }

        // 用户关掉了「自动启用新模组」时，把刚装的模组移到 plugins_disabled
        if (!LauncherState.Settings.AutoEnableNewMods && installedRel.Count > 0)
        {
            var toDisable = mgr.Scan().Mods.Where(m => installedRel.Contains(m.RelPath) && m.Enabled).ToList();
            if (toDisable.Count > 0)
            {
                var (_, errs) = mgr.SetManyEnabled(toDisable, false, null);
                lines.Add($"已按设置把 {toDisable.Count - errs.Count} 个新模组放进 plugins_disabled。");
            }
        }

        Bar.Visibility = Visibility.Collapsed;
        TxtStatus.Text = "安装结束";
        // 选错目录时可能一次冒出几十条同名提示，只留前面几条 + 总数
        if (lines.Count > 12)
        {
            var rest = lines.Count - 12;
            lines = lines.Take(12).ToList();
            lines.Add($"……还有 {rest} 条类似的提示（多半是选错了目录，里面全是别的 dll）。");
        }
        MessageBox.Show(string.Join("\n", lines), "安装模组", MessageBoxButton.OK, MessageBoxImage.Information);
        LauncherState.NotifyDataChanged();
        Refresh();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var paths = (string[])e.Data.GetData(DataFormats.FileDrop)!;
        if (paths.Length > 0) await InstallPaths(paths);
    }

    private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        var rows = _all.ToList();
        if (rows.Count == 0) { TxtStatus.Text = "没有可检查的模组"; return; }
        var sourceMods = rows.Where(r => r.Mod.Source?.Type is ModSourceType.Nexus or ModSourceType.GitHub).Select(r => r.Mod).ToList();
        if (sourceMods.Count == 0)
        {
            MessageBox.Show("这些模组没有记录来源信息（Nexus/GitHub），无法自动查更新。\n\n在线安装的模组会自动记下来源；手动装的模组可以在「模组仓库」里重新装一次来关联来源。",
                "检查更新", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Bar.Visibility = Visibility.Visible;
        TxtStatus.Text = "正在检查更新…";
        try
        {
            var checker = new UpdateChecker(LauncherState.CreateNexus(), LauncherState.CreateGitHub());
            var progress = new Progress<string>(s => TxtStatus.Text = "正在检查更新… " + s);
            var result = await Task.Run(async () => await checker.CheckAsync(sourceMods, progress));
            foreach (var row in rows)
            {
                var hit = result.Updates.FirstOrDefault(u => u.RelPath == row.RelPath);
                if (hit is null) continue;
                row.Mod.HasUpdateAvailable = hit.IsNewer;
                row.Mod.LatestVersion = hit.LatestVersion;
                row.RefreshState();
            }
            TxtStatus.Text = result.Newer > 0
                ? $"发现 {result.Newer} 个有更新的模组"
                : "全部都是最新版本";
            var newer = result.Updates.Where(u => u.IsNewer).ToList();
            if (newer.Count > 0)
                MessageBox.Show(string.Join("\n", newer.Select(u => $"· {u.Name}：{u.CurrentVersion} → {u.LatestVersion}")),
                    "有可用更新", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            TxtStatus.Text = "检查更新失败：" + ex.Message;
        }
        finally { Bar.Visibility = Visibility.Collapsed; }
    }

    // ───────────── 依赖检查 ─────────────

    private DepReport? _depReport;

    private async void BtnDepCheck_Click(object sender, RoutedEventArgs e) => await OpenDepPanelAsync();

    private async void BtnDepRecheck_Click(object sender, RoutedEventArgs e) => await OpenDepPanelAsync();

    private void BtnDepClose_Click(object sender, RoutedEventArgs e) => DepPanel.Visibility = Visibility.Collapsed;

    private async Task OpenDepPanelAsync()
    {
        var mgr = LauncherState.Manager;
        if (mgr is null) { TxtStatus.Text = "没有游戏实例"; return; }

        DepPanel.Visibility = Visibility.Visible;
        ListDep.ItemsSource = null;
        TxtDepEmpty.Visibility = Visibility.Collapsed;
        BarDep.Visibility = Visibility.Visible;
        TxtDepStatus.Text = "正在检查依赖…";
        TxtDepSummary.Text = "正在读每个模组的 BepInDependency…";

        try
        {
            var report = await Task.Run(() => DependencyInspector.Inspect(mgr.Instance, mgr.Store));
            _depReport = report;
            var rows = report.Issues.Select(i => new DepRow(i)).ToList();
            ListDep.ItemsSource = rows;
            TxtDepEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            var missing = report.Issues.Count(i => i.Kind == DepIssueKind.Missing && !i.Soft);
            var disabled = report.FixableByEnable;
            var soft = report.Issues.Count(i => i.Soft);
            var logHints = report.LogHints;
            TxtDepSummary.Text = report.Clean
                ? $"扫了 {report.ScannedMods} 个模组，{report.ModsWithDeps} 个声明了前置，全部满足。"
                : $"扫了 {report.ScannedMods} 个模组，{report.ModsWithDeps} 个声明了前置：缺少 {missing} 个，前置被禁用 {disabled} 个，可选依赖缺 {soft} 个" +
                  (logHints > 0 ? $"，另有 {logHints} 条日志线索。" : "。");
            TxtDepStatus.Text = report.Clean ? "没有依赖问题" : "点「全部修复」：能启用的先启用，缺的去 Nexus 找";
            BtnDepFixAll.IsEnabled = !report.Clean;
            BtnDepCheck.Content = report.Clean ? "依赖检查" : $"依赖检查 ({report.Issues.Count})";
        }
        catch (Exception ex)
        {
            TxtDepStatus.Text = "检查失败：" + ex.Message;
        }
        finally
        {
            BarDep.Visibility = Visibility.Collapsed;
        }
    }

    private async void RowDepFix_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DepRow row }) return;
        await FixIssueAsync(row.Issue);
        await OpenDepPanelAsync();
    }

    private async void BtnDepFixAll_Click(object sender, RoutedEventArgs e)
    {
        if (_depReport is null || LauncherState.Manager is null) return;
        var issues = _depReport.Issues.ToList();
        if (issues.Count == 0) return;

        BtnDepFixAll.IsEnabled = false;
        BarDep.Visibility = Visibility.Visible;
        var done = 0;
        var failed = 0;
        try
        {
            for (var i = 0; i < issues.Count; i++)
            {
                TxtDepStatus.Text = $"修复中 {i + 1}/{issues.Count}：{issues[i].ModName} → {issues[i].SuggestedName}";
                var ok = await FixIssueAsync(issues[i]);
                if (ok) done++; else failed++;
            }
            TxtDepStatus.Text = $"修复完成：成功 {done} 个" + (failed > 0 ? $"，{failed} 个需要手动处理" : "");
        }
        finally
        {
            BarDep.Visibility = Visibility.Collapsed;
            BtnDepFixAll.IsEnabled = true;
        }
        await OpenDepPanelAsync();
    }

    /// <summary>修一条：前置只是被关掉就直接开；真缺就去 Nexus 找，能下就下，下不了就把页面打开。</summary>
    private async Task<bool> FixIssueAsync(DepIssue issue)
    {
        var mgr = LauncherState.Manager;
        if (mgr is null) return false;

        if (issue.Kind == DepIssueKind.ProviderDisabled && !string.IsNullOrWhiteSpace(issue.ProviderRelPath))
        {
            var provider = _scan?.Mods.FirstOrDefault(m => m.RelPath == issue.ProviderRelPath);
            if (provider is null) return false;
            var (ok, msg) = await Task.Run(() => mgr.SetEnabled(provider, true));
            TxtStatus.Text = msg;
            if (ok)
            {
                provider.Enabled = true;
                LauncherState.NotifyDataChanged();
            }
            return ok;
        }

        var key = LauncherState.Settings.NexusApiKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            LauncherState.OpenInBrowser(BuildSearchUrl(issue.SuggestedName));
            TxtDepStatus.Text = "没有配 Nexus API Key，已打开搜索页，自己挑一个装。";
            return false;
        }

        using var fetcher = new NexusDepFetcher(key);
        TxtDepStatus.Text = $"在 Nexus 搜「{issue.SuggestedName}」…";
        List<DepCandidate> cands;
        try
        {
            cands = await fetcher.SearchAsync(issue.SuggestedName);
        }
        catch (Exception ex)
        {
            LauncherState.OpenInBrowser(BuildSearchUrl(issue.SuggestedName));
            TxtDepStatus.Text = "搜索失败（" + ex.Message + "），已打开搜索页。";
            return false;
        }

        if (cands.Count == 0)
        {
            LauncherState.OpenInBrowser(BuildSearchUrl(issue.SuggestedName));
            TxtDepStatus.Text = "Nexus 上没搜到，已打开搜索页。";
            return false;
        }

        var best = PickBest(issue, cands);
        var progress = new Progress<string>(s => TxtDepStatus.Text = s);
        var res = await fetcher.TryDownloadAsync(best, progress);
        if (!res.Ok || res.FilePath is null)
        {
            LauncherState.OpenInBrowser(res.FallbackUrl ?? best.PageUrl);
            TxtDepStatus.Text = res.Message;
            return false;
        }

        var source = new ModSource
        {
            Type = ModSourceType.Nexus,
            NexusModId = best.ModId,
            Url = best.PageUrl,
        };
        var install = await Task.Run(() => new ModInstaller(mgr.Instance, mgr.Store).Install(res.FilePath, source));
        TxtDepStatus.Text = install.Success
            ? $"已装好前置：{best.Name}（{install.Items.Count} 项）"
            : "下载到了但装失败：" + install.Summary;
        if (install.Success) LauncherState.NotifyDataChanged();
        return install.Success;
    }

    /// <summary>名字越像越优先：完全同名 &gt; 互相包含 &gt; 下载量高的。</summary>
    private static DepCandidate PickBest(DepIssue issue, List<DepCandidate> cands)
    {
        var want = Norm(issue.SuggestedName);
        DepCandidate best = cands[0];
        var bestScore = -1;
        foreach (var c in cands)
        {
            var n = Norm(c.Name);
            var score = 0;
            if (n == want) score += 100;
            else if (n.Contains(want) || want.Contains(n)) score += 60;
            if (n.Contains(Norm(issue.Guid.Split('.').Last()))) score += 20;
            score += (int)Math.Min(9, (c.Downloads ?? 0) / 5000);
            if (score > bestScore) { bestScore = score; best = c; }
        }
        return best;
    }

    private static string Norm(string s) =>
        new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static string BuildSearchUrl(string keyword) =>
        $"https://www.nexusmods.com/{NexusClient.GameDomain}/search/?gsearch=" +
        Uri.EscapeDataString(keyword) + "&gsearchtype=mods";

    private void RowNexus_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ModRow row }) return;
        if (row.HasNexus)
        {
            LauncherState.OpenInBrowser(row.NexusUrl!);
            TxtStatus.Text = "已在内置浏览器打开 N 网页面";
            return;
        }

        // 本地模组：在应用内搜索候选并允许绑定，避免打开一个搜不到的网页
        var inst = LauncherState.Instance;
        if (inst is null) return;
        var win = new ModBindWindow(inst, row.Mod) { Owner = Window.GetWindow(this) };
        win.ShowDialog();
        if (win.Bound)
        {
            TxtStatus.Text = $"已把「{row.Mod.DisplayName}」绑定到 Nexus #{win.BoundModId}";
            Refresh();
        }
    }
}

/// <summary>依赖检查列表里的一行。</summary>
public class DepRow
{
    public DepRow(DepIssue issue) => Issue = issue;

    public DepIssue Issue { get; }
    public string ModName => Issue.ModName;
    public string KindText => Issue.KindText;
    public string DepName => string.IsNullOrWhiteSpace(Issue.SuggestedName) ? Issue.Guid : Issue.SuggestedName;
    public string Guid => Issue.MinVersion is null ? Issue.Guid : $"{Issue.Guid} · 需 ≥ {Issue.MinVersion}";
    public string Detail => Issue.Detail;
    public string ActionText => Issue.Kind == DepIssueKind.ProviderDisabled ? "启用前置" : "去 Nexus 找";

    public Brush KindBrush
    {
        get
        {
            var app = Application.Current;
            var key = Issue.Kind == DepIssueKind.ProviderDisabled ? "WarnBrush"
                : Issue.Soft ? "SubTextBrush" : "DangerBrush";
            return (app?.TryFindResource(key) as Brush) ?? Brushes.Gray;
        }
    }
}
