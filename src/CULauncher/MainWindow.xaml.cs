using System.Windows;
using System.Windows.Controls;
using CULauncher.Core.Models;
using CULauncher.Services;
using CULauncher.Views;

namespace CULauncher;

public partial class MainWindow : Window
{
    private readonly Dictionary<Type, UserControl> _pages = new();
    private bool _ready;
    private bool _syncingCombo;
    private TrayIcon? _tray;

    public MainWindow()
    {
        InitializeComponent();
        try
        {
            var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            if (ver != null) TxtVersion.Text = $"v{ver.Major}.{ver.Minor}.{ver.Build}";
        }
        catch { }
        Loaded += OnLoaded;
        LauncherState.InstanceChanged += OnInstanceChanged;
        LauncherState.DataChanged += OnDataChanged;
        StateChanged += OnStateChanged;
        Closing += OnClosing;
        Closed += (_, _) => { _tray?.Dispose(); _tray = null; };
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized) return;
        // 缩到托盘（设置里可以关）
        Dispatcher.BeginInvoke(new Action(() =>
        {
            EnsureTray();
            _tray?.NotifyMinimized();
        }));
    }

    private void EnsureTray() => _tray ??= new TrayIcon(this);

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        try { LauncherState.Settings.Save(); } catch { }
        _tray?.Dispose();
        _tray = null;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        SetStatus("正在探测 Steam 安装…");
        try
        {
            await Task.Run(() => LauncherState.Init());
        }
        catch (Exception ex)
        {
            MessageBox.Show("初始化失败：" + ex.Message, "CUL启动器", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        LauncherState.ShowPageHost = ShowPage;
        RefreshInstances();
        ChkViaSteam.IsChecked = LauncherState.Settings.LaunchViaSteam;
        _ready = true;
        NavOverview.IsChecked = true;
        ShowPage(typeof(OverviewView));
        SetStatus("就绪");
        UpdateLaunchHint();
    }

    private void OnInstanceChanged()
    {
        Dispatcher.Invoke(() =>
        {
            _pages.Clear();
            RefreshInstances();
            UpdateLaunchHint();
            if (_ready) ShowPage(CurrentPageType());
        });
    }

    private void OnDataChanged() => Dispatcher.Invoke(() => UpdateLaunchHint());

    private void RefreshInstances()
    {
        _syncingCombo = true;
        CmbInstances.Items.Clear();
        foreach (var inst in LauncherState.Registry.Instances)
            CmbInstances.Items.Add(new ComboBoxItem
            {
                Content = inst.IsDemo ? inst.Name + "（Demo）" : inst.Name,
                Tag = inst
            });
        if (LauncherState.Instance is not null)
        {
            foreach (ComboBoxItem item in CmbInstances.Items)
                if (item.Tag is GameInstance gi && gi.Id == LauncherState.Instance.Id)
                    CmbInstances.SelectedItem = item;
        }
        if (CmbInstances.SelectedItem is null && CmbInstances.Items.Count > 0)
            CmbInstances.SelectedIndex = 0;
        TxtInstancePath.Text = LauncherState.Instance?.Root ?? "没有找到游戏";
        _syncingCombo = false;
    }

    private void CmbInstances_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingCombo) return;
        if (CmbInstances.SelectedItem is ComboBoxItem { Tag: GameInstance inst } && inst.Id != LauncherState.Instance?.Id)
            LauncherState.SetInstance(inst);
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || Host is null) return;
        var type = ReferenceEquals(sender, NavOverview) ? typeof(OverviewView)
            : ReferenceEquals(sender, NavMods) ? typeof(ModsView)
            : ReferenceEquals(sender, NavRepo) ? typeof(RepositoryView)
            : ReferenceEquals(sender, NavConfig) ? typeof(ConfigView)
            : ReferenceEquals(sender, NavProfiles) ? typeof(ProfilesView)
            : ReferenceEquals(sender, NavTools) ? typeof(ToolsView)
            : ReferenceEquals(sender, NavAi) ? typeof(AiToolsView)
            : ReferenceEquals(sender, NavSponsor) ? typeof(SponsorView)
            : typeof(SettingsView);
        ShowPage(type);
    }

    private Type CurrentPageType()
    {
        if (NavOverview.IsChecked == true) return typeof(OverviewView);
        if (NavMods.IsChecked == true) return typeof(ModsView);
        if (NavRepo.IsChecked == true) return typeof(RepositoryView);
        if (NavConfig.IsChecked == true) return typeof(ConfigView);
        if (NavProfiles.IsChecked == true) return typeof(ProfilesView);
        if (NavTools.IsChecked == true) return typeof(ToolsView);
        if (NavAi.IsChecked == true) return typeof(AiToolsView);
        return typeof(SettingsView);
    }

    private void ShowPage(Type type)
    {
        try
        {
            // 从别的入口（比如依赖检查里「去 Nexus 找」）跳过来时，左侧导航也要跟着选中
            if (_ready && type == typeof(RepositoryView) && NavRepo.IsChecked != true) NavRepo.IsChecked = true;
            if (!_pages.TryGetValue(type, out var page))
            {
                page = (UserControl)Activator.CreateInstance(type)!;
                _pages[type] = page;
            }
            Host.Content = page;
            // 模组管理页会被缓存复用：每次切回来都重新扫盘，别拿旧列表（版本号/来源可能在别的页面里刚改过）
            if (type == typeof(ModsView) && page.IsLoaded) ((ModsView)page).RefreshFromDisk();
            SetStatus("就绪");
        }
        catch (Exception ex)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.LogDir);
                File.AppendAllText(Path.Combine(AppPaths.LogDir, "page-error.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {type.FullName}\n{ex}\n\n");
            }
            catch { }
            SetStatus($"页面加载失败：{ex.GetType().Name} · {ex.Message}");
        }
    }

    public void SetStatus(string text) => TxtStatus.Text = text;

    /// <summary>左下角「通过 Steam 启动」勾选框：改了就立刻存盘。</summary>
    private void ChkViaSteam_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        LauncherState.Settings.LaunchViaSteam = ChkViaSteam.IsChecked == true;
        try { LauncherState.Settings.Save(); } catch { }
        UpdateLaunchHint();
    }

    private void UpdateLaunchHint()
    {
        var inst = LauncherState.Instance;
        if (inst is null)
        {
            TxtLaunchHint.Text = "没有游戏实例";
            BtnLaunch.IsEnabled = false;
            return;
        }
        BtnLaunch.IsEnabled = inst.IsValid;
        var st = LauncherState.Manager?.Status();
        TxtLaunchHint.Text = st is null ? "" : st.Summary;
    }

    private async void BtnLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (LauncherState.Manager is null) return;
        BtnLaunch.IsEnabled = false;
        var viaSteam = LauncherState.Settings.LaunchViaSteam;
        SetStatus(viaSteam ? "正在通过 Steam 启动…" : "正在启动…");
        var (ok, msg) = await Task.Run(() => LauncherState.Manager.Launch(null, viaSteam));
        SetStatus(msg);
        if (!ok) MessageBox.Show(msg, "启动游戏", MessageBoxButton.OK, MessageBoxImage.Warning);
        await Task.Delay(1200);
        BtnLaunch.IsEnabled = true;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) ToggleMaximize();
        else if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed) DragMove();
    }

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void BtnMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnMax_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
