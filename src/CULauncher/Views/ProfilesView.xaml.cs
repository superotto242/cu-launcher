using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CULauncher.Core.Services;

namespace CULauncher.Views;

public sealed class ProfileRow
{
    public string Name { get; init; } = "";
    public int Count { get; init; }
    public string CountText => Count.ToString();
    public string StateText { get; init; } = "";
    public string Preview { get; init; } = "";
    public Brush StateBrush { get; init; } = Brushes.Gray;
}

public partial class ProfilesView : UserControl
{
    public ProfilesView()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
        LauncherState.InstanceChanged += OnInstanceChanged;
        Unloaded += (_, _) => LauncherState.InstanceChanged -= OnInstanceChanged;
    }

    private void OnInstanceChanged() => Dispatcher.Invoke(Refresh);

    private void Refresh()
    {
        var mgr = LauncherState.Manager;
        if (mgr is null) { TxtStatus.Text = "没有游戏实例"; return; }

        var scan = mgr.Scan();
        var enabled = scan.Mods.Where(m => m.Enabled).Select(m => m.RelPath).ToList();
        TxtCurrent.Text = $"当前：{scan.EnabledCount} 个模组启用，{scan.DisabledCount} 个禁用。";
        TxtCurrentSub.Text = enabled.Count == 0
            ? "现在什么都没启用。"
            : string.Join("、", enabled.Take(6)) + (enabled.Count > 6 ? $" 等 {enabled.Count} 个" : "");

        var profiles = mgr.Store.State.Profiles;
        var active = mgr.Store.State.ActiveProfile;
        var set = new HashSet<string>(enabled, StringComparer.OrdinalIgnoreCase);
        var rows = new List<ProfileRow>();
        Brush Pick(string key) => (TryFindResource(key) as Brush) ?? Brushes.Gray;

        foreach (var (name, list) in profiles.OrderBy(p => p.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            var same = list.Count == set.Count && list.All(set.Contains);
            var state = same ? "当前生效" : active == name ? "已改动" : "可应用";
            rows.Add(new ProfileRow
            {
                Name = name,
                Count = list.Count,
                StateText = state,
                Preview = list.Count == 0 ? "（空档案：全部禁用）" : string.Join("、", list.Take(5)) + (list.Count > 5 ? " …" : ""),
                StateBrush = same ? Pick("SuccessBrush") : active == name ? Pick("WarnBrush") : Pick("SubTextBrush")
            });
        }

        List.ItemsSource = rows;
        TxtStatus.Text = profiles.Count == 0
            ? "还没有档案。先把模组调成想要的样子，再点右上角保存成档案。"
            : $"共 {profiles.Count} 个档案" + (active is null ? "" : $"，上次应用过「{active}」");
    }

    private async void BtnCreate_Click(object sender, RoutedEventArgs e)
    {
        var mgr = LauncherState.Manager;
        if (mgr is null) return;
        var name = PromptWindow.Ask("新建档案", "给这份模组配置起个名字：", "我的配置", this);
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        if (mgr.Store.State.Profiles.ContainsKey(name) &&
            MessageBox.Show($"已经有一个叫「{name}」的档案，覆盖它吗？", "新建档案",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        mgr.SaveProfileAs(name);
        TxtStatus.Text = $"已保存档案「{name}」";
        Refresh();
        await Task.CompletedTask;
    }

    private async void BtnApply_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ProfileRow row }) return;
        var mgr = LauncherState.Manager;
        if (mgr is null) return;
        if (mgr.IsGameRunning())
        {
            MessageBox.Show("游戏正在运行，先关掉游戏再切档案。", "模组档案", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show($"应用档案「{row.Name}」？\n\n不在清单里的模组会被禁用（移到 plugins_disabled，不会删）。",
                "应用档案", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        var (ok, errors) = await Task.Run(() => mgr.ApplyProfile(mgr.Store.State.Profiles[row.Name]));
        mgr.Store.State.ActiveProfile = row.Name;
        mgr.Store.Save();
        TxtStatus.Text = $"已应用档案「{row.Name}」，调整了 {ok} 个模组" + (errors.Count > 0 ? $"，{errors.Count} 个失败" : "");
        if (errors.Count > 0) MessageBox.Show(string.Join("\n", errors.Take(8)), "部分失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        LauncherState.NotifyDataChanged();
        Refresh();
    }

    private void BtnUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ProfileRow row }) return;
        var mgr = LauncherState.Manager;
        if (mgr is null) return;
        if (MessageBox.Show($"用当前启用的模组清单覆盖档案「{row.Name}」？", "更新档案",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        mgr.SaveProfileAs(row.Name);
        TxtStatus.Text = $"已用当前状态更新档案「{row.Name}」";
        Refresh();
    }

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ProfileRow row }) return;
        var mgr = LauncherState.Manager;
        if (mgr is null) return;
        if (MessageBox.Show($"删除档案「{row.Name}」？只是删这份清单，不影响已装的模组。", "删除档案",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        mgr.Store.DeleteProfile(row.Name);
        if (mgr.Store.State.ActiveProfile == row.Name) mgr.Store.State.ActiveProfile = null;
        mgr.Store.Save();
        TxtStatus.Text = "已删除档案「" + row.Name + "」";
        Refresh();
    }
}

/// <summary>一个极简的输入框窗口（WPF 没有内置 InputBox）。</summary>
internal sealed class PromptWindow : Window
{
    private readonly TextBox _box;
    private string _result = "";

    private PromptWindow(string title, string prompt, string initial)
    {
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = (Brush)Application.Current.FindResource("BgBrush");
        Foreground = (Brush)Application.Current.FindResource("TextBrush");

        _box = new TextBox
        {
            Text = initial,
            Margin = new Thickness(0, 12, 0, 0),
            Padding = new Thickness(8, 6, 8, 6),
            Style = (Style)Application.Current.FindResource("Input")
        };
        var ok = new Button
        {
            Content = "确定",
            IsDefault = true,
            Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(18, 6, 18, 6),
            Style = (Style)Application.Current.FindResource("PrimaryBtn")
        };
        var cancel = new Button
        {
            Content = "取消",
            IsCancel = true,
            Padding = new Thickness(18, 6, 18, 6),
            Style = (Style)Application.Current.FindResource("BtnBase")
        };
        ok.Click += (_, _) => { _result = _box.Text; DialogResult = true; };
        cancel.Click += (_, _) => { DialogResult = false; };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(_box);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }

    public static string Ask(string title, string prompt, string initial, DependencyObject owner)
    {
        var win = new PromptWindow(title, prompt, initial);
        var ownerWindow = Window.GetWindow(owner);
        if (ownerWindow is not null && !ReferenceEquals(ownerWindow, win)) win.Owner = ownerWindow;
        return win.ShowDialog() == true ? win._result : "";
    }
}
