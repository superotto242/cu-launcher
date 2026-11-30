using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using CULauncher.Core.Models;
using CULauncher.Core.Services;
using Microsoft.Win32;

namespace CULauncher.Views;

public sealed class InstanceRow
{
    public string Name { get; init; } = "";
    public string AppIdText { get; init; } = "";
    public string Root { get; init; } = "";
    public GameInstance Instance { get; init; } = null!;
}

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => LoadValues();
        LauncherState.InstanceChanged += OnInstanceChanged;
        Unloaded += (_, _) => LauncherState.InstanceChanged -= OnInstanceChanged;
    }

    private void OnInstanceChanged() => Dispatcher.Invoke(LoadValues);

    private void LoadValues()
    {
        var s = LauncherState.Settings;
        TxtNexusKey.Text = s.NexusApiKey ?? "";
        TxtGhToken.Text = s.GitHubToken ?? "";
        ChkCheckUpdates.IsChecked = s.CheckUpdatesOnStartup;
        ChkAutoBackup.IsChecked = s.AutoBackupBeforeLaunch;
        ChkConfirmUninstall.IsChecked = s.ConfirmBeforeUninstall;
        ChkAutoEnable.IsChecked = s.AutoEnableNewMods;
        ChkShowDisabled.IsChecked = s.ShowDisabledInList;
        ChkMinimizeToTray.IsChecked = s.MinimizeToTray;
        ChkTranslateList.IsChecked = s.TranslateOnlineMods;
        ChkNsfwList.IsChecked = s.ShowNsfwMods;
        TxtCacheMinutes.Text = s.CacheMinutes.ToString();

        TxtKeyState.Text = string.IsNullOrWhiteSpace(s.NexusApiKey)
            ? "未配置 Nexus Key：仓库页只能用内置浏览器逛。"
            : "已配置。点「验证」确认 Key 是否有效。";
        TxtKeyState.Foreground = (System.Windows.Media.Brush)FindResource(
            string.IsNullOrWhiteSpace(s.NexusApiKey) ? "WarnBrush" : "SuccessBrush");

        ListInstances.ItemsSource = LauncherState.Registry.Instances.Select(i => new InstanceRow
        {
            Name = i.Name,
            AppIdText = i.AppId == 0 ? "-" : i.AppId.ToString(),
            Root = i.Root,
            Instance = i
        }).ToList();

        var ver = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
        TxtAbout.Text =
            $"未知伤亡启动器 v{ver}\n" +
            "给《未知伤亡》(Casualties: Unknown, Steam AppID 4576490) 做的 BepInEx 模组管理器。\n" +
            "数据全部放在 exe 旁边的 data 目录，绿色便携：换台电脑复制整个文件夹就能用。\n" +
            "模组来自 Nexus（scavprototype）、GitHub 或你手动下载的压缩包。本软件与游戏官方无关。";
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        var s = LauncherState.Settings;
        s.NexusApiKey = TxtNexusKey.Text.Trim();
        s.GitHubToken = TxtGhToken.Text.Trim();
        s.CheckUpdatesOnStartup = ChkCheckUpdates.IsChecked == true;
        s.AutoBackupBeforeLaunch = ChkAutoBackup.IsChecked == true;
        s.ConfirmBeforeUninstall = ChkConfirmUninstall.IsChecked == true;
        s.AutoEnableNewMods = ChkAutoEnable.IsChecked == true;
        s.ShowDisabledInList = ChkShowDisabled.IsChecked == true;
        s.MinimizeToTray = ChkMinimizeToTray.IsChecked == true;
        s.TranslateOnlineMods = ChkTranslateList.IsChecked == true;
        s.ShowNsfwMods = ChkNsfwList.IsChecked == true;
        if (int.TryParse(TxtCacheMinutes.Text.Trim(), out var min) && min >= 0) s.CacheMinutes = min;
        try
        {
            s.Save();
            TxtStatus.Text = "已保存（" + DateTime.Now.ToString("HH:mm:ss") + "）";
            LoadValues();
        }
        catch (Exception ex) { TxtStatus.Text = "保存失败：" + ex.Message; }
    }

    private async void BtnValidateKey_Click(object sender, RoutedEventArgs e)
    {
        var key = TxtNexusKey.Text.Trim();
        if (key.Length == 0) { MessageBox.Show("先粘贴 Key。", "Nexus"); return; }
        TxtKeyState.Text = "正在验证…";
        try
        {
            var client = new NexusClient(key);
            var valid = await client.ValidateKeyAsync();
            if (valid)
            {
                TxtKeyState.Text = "Key 有效，已保存。";
                TxtKeyState.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
                LauncherState.Settings.NexusApiKey = key;
                LauncherState.Settings.Save();
            }
            else
            {
                TxtKeyState.Text = "Key 无效（Nexus 返回 401）。";
                TxtKeyState.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            }
        }
        catch (Exception ex)
        {
            TxtKeyState.Text = "验证失败：" + ex.Message;
            TxtKeyState.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
        }
    }

    private void BtnGetKey_Click(object sender, RoutedEventArgs e)
        => ModManager.OpenUrl("https://www.nexusmods.com/users/myaccount?tab=api");

    private void BtnGetToken_Click(object sender, RoutedEventArgs e)
        => ModManager.OpenUrl("https://github.com/settings/tokens/new?scopes=&description=CU%20Launcher");

    private void BtnDetect_Click(object sender, RoutedEventArgs e)
    {
        var added = LauncherState.Registry.DetectAndMerge(includeDemo: false);
        LauncherState.NotifyDataChanged();
        LoadValues();
        TxtStatus.Text = added.Count > 0 ? $"发现 {added.Count} 个新安装" : "没有发现新的 Steam 安装";
    }

    private void BtnRemoveInstance_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: InstanceRow row }) return;
        if (LauncherState.Registry.Instances.Count <= 1)
        {
            MessageBox.Show("至少保留一个实例。", "移除实例", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (MessageBox.Show($"从列表里移除「{row.Name}」？\n\n不会删除游戏文件，只是启动器不再管它。",
                "移除实例", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        LauncherState.Registry.Remove(row.Instance.Id);
        LauncherState.Registry.Save();
        if (LauncherState.Instance?.Id == row.Instance.Id)
            LauncherState.SetInstance(LauncherState.Registry.Instances[0]);
        else
            LauncherState.NotifyDataChanged();
        LoadValues();
    }

    private void BtnAddManual_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择 CasualtiesUnknown.exe",
            Filter = "Casualties Unknown|CasualtiesUnknown.exe|可执行文件|*.exe",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() != true) return;
        LauncherState.AddInstance(Path.GetDirectoryName(dlg.FileName)!);
        LoadValues();
    }

    private void BtnOpenData_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        ModManager.OpenFolder(AppPaths.DataDir);
    }

    private void BtnOpenLogs_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(AppPaths.DataDir, "logs");
        Directory.CreateDirectory(dir);
        ModManager.OpenFolder(dir);
    }

    private void BtnSponsor_Click(object sender, RoutedEventArgs e) => ModManager.OpenUrl(SponsorView.SponsorUrl);
}
