using System.Windows;
using System.Windows.Input;
using CULauncher.Core.Models;
using CULauncher.Core.Services;

namespace CULauncher.Views;

public partial class ModBindWindow : Window
{
    private readonly GameInstance _inst;
    private readonly ModEntry _mod;
    private List<BindCandidate> _candidates = new();

    public bool Bound { get; private set; }
    public long BoundModId { get; private set; }

    public ModBindWindow(GameInstance inst, ModEntry mod)
    {
        InitializeComponent();
        _inst = inst;
        _mod = mod;
        TxtLocal.Text = $"{mod.DisplayName}　·　{(string.IsNullOrWhiteSpace(mod.PluginGuid) ? "无 GUID" : mod.PluginGuid)}　·　v{mod.Version ?? mod.AssemblyVersion ?? "?"}";
        TxtKeyword.Text = mod.DisplayName;
        Loaded += async (_, _) => await SearchAsync();
    }

    private async Task SearchAsync()
    {
        var key = LauncherState.Settings.NexusApiKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            TxtState.Text = "没有配置 Nexus API Key，无法在应用内搜索。可以点「浏览器搜索」，或手动填 mod id 绑定。";
            TxtState.Foreground = (System.Windows.Media.Brush)FindResource("WarnBrush");
            return;
        }

        BtnSearch.IsEnabled = false;
        TxtState.Text = "正在搜索候选…";
        try
        {
            var keyword = TxtKeyword.Text.Trim();
            var mod = _mod;
            if (!string.IsNullOrWhiteSpace(keyword) && !string.Equals(keyword, _mod.DisplayName, StringComparison.Ordinal))
            {
                // 用户改了关键词：用关键词建一个临时条目，只借用名字参与打分
                mod = new ModEntry
                {
                    DisplayName = keyword,
                    PluginGuid = _mod.PluginGuid,
                    Author = _mod.Author,
                    Version = _mod.Version,
                    RelPath = _mod.RelPath
                };
            }

            _candidates = await ModBinder.SuggestAsync(key, mod);
            ListCandidates.ItemsSource = _candidates;
            TxtEmpty.Visibility = _candidates.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtEmpty.Text = _candidates.Count == 0
                ? "Nexus 上没搜到相近的条目 —— 这个模组可能不是从 N 网来的（QQ 群 / Discord），可以手动填 id。"
                : "";
            TxtState.Text = _candidates.Count == 0
                ? "没有候选。"
                : $"找到 {_candidates.Count} 个候选，按相似度排序；双击或点「绑定」即可。";
            TxtState.Foreground = (System.Windows.Media.Brush)FindResource("SubTextBrush");
        }
        catch (Exception ex)
        {
            TxtState.Text = "搜索失败：" + ex.Message;
            TxtState.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
        }
        finally
        {
            BtnSearch.IsEnabled = true;
        }
    }

    private async void BtnSearch_Click(object sender, RoutedEventArgs e) => await SearchAsync();

    private void BtnBrowser_Click(object sender, RoutedEventArgs e)
    {
        var url = $"https://www.nexusmods.com/{NexusGqlClient.GameDomain}/search/?gsearch=" +
                  Uri.EscapeDataString(TxtKeyword.Text.Trim()) + "&gsearchtype=mods";
        ModManager.OpenUrl(url);
    }

    private void TxtKeyword_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) _ = SearchAsync();
    }

    private void RowBind_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: BindCandidate c }) return;
        Bind(c.ModId, c.Name);
    }

    private void ListCandidates_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ListCandidates.SelectedItem is BindCandidate c) Bind(c.ModId, c.Name);
    }

    private void BtnBindById_Click(object sender, RoutedEventArgs e)
    {
        if (!long.TryParse(TxtModId.Text.Trim(), out var id) || id <= 0)
        {
            TxtState.Text = "mod id 要是数字，例如 952。";
            TxtState.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            return;
        }
        Bind(id, null);
    }

    private void Bind(long modId, string? name)
    {
        var ok = MessageBox.Show(
            $"把「{_mod.DisplayName}」绑定到 Nexus #{modId}{(string.IsNullOrWhiteSpace(name) ? "" : "（" + name + "）")}？\n\n" +
            "如果线上版本号和本地不一致，之后「检查更新」会把它标出来。",
            "确认绑定", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok != MessageBoxResult.OK) return;

        var mgr = new ModManager(_inst);
        var rec = mgr.Store.GetRecord(_mod.RelPath) ?? new ModRecord();
        rec.Source = new ModSource
        {
            Type = ModSourceType.Nexus,
            NexusModId = modId,
            Url = $"https://www.nexusmods.com/{NexusGqlClient.GameDomain}/mods/{modId}",
            Note = "手动绑定（" + DateTime.Now.ToString("yyyy-MM-dd") + "）"
        };
        if (string.IsNullOrWhiteSpace(rec.DisplayName)) rec.DisplayName = _mod.DisplayName;
        rec.InstalledVersion ??= _mod.Version ?? _mod.AssemblyVersion;
        mgr.Store.SetRecord(_mod.RelPath, rec);
        mgr.Store.Save();

        Bound = true;
        BoundModId = modId;
        LauncherState.NotifyDataChanged();
        Close();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
