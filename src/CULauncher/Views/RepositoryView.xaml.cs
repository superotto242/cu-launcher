using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CULauncher.Core.Models;
using CULauncher.Core.Services;
using Microsoft.Web.WebView2.Core;

namespace CULauncher.Views;

public partial class RepositoryView : UserControl
{
    private const int PageSize = 26;
    private const int PageSizeCompact = 32;

    private readonly ObservableCollection<ModCard> _rows = new();
    /// <summary>当前查询拉回来的全部条目（_rows 是它经过过滤后的投影）。</summary>
    private readonly List<OnlineMod> _all = new();
    private readonly Dictionary<string, BitmapImage?> _thumbs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HttpClient ImgHttp = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly string ThumbCacheDir = Path.Combine(AppPaths.DataDir, "cache", "thumbs");

    private readonly FavoritesStore _fav = FavoritesStore.Current;
    private readonly Queue<string> _installQueue = new();

    private LocalIndex _local = LocalIndex.Empty;
    private bool _favOnly;
    private bool _updatableOnly;
    private bool _compactRows;
    private string _author = "";
    private bool _queueRunning;

    private GitHubAsset? _ghAsset;
    private string? _ghSlug;
    private bool _webReady;
    private Task? _webInitTask;
    private string? _pendingUrl;
    private int _downloadSeq;
    private bool _loading;
    private int _translateRun;

    // 在线列表的分页与查询状态
    private int _offset;
    private int _total;
    private bool _hasMore;
    private string _keyword = "";
    private ModSort _sort = ModSort.Downloads;
    private ModWindow _window = ModWindow.All;

    public RepositoryView()
    {
        InitializeComponent();
        CmbNexusSort.SelectedIndex = 0;
        CmbNexusWindow.SelectedIndex = 0;
        ChkTranslate.IsChecked = LauncherState.Settings.TranslateOnlineMods;
        ChkAdult.IsChecked = LauncherState.Settings.ShowNsfwMods;

        _favOnly = LauncherState.Settings.ShowFavoritesOnly;
        _compactRows = LauncherState.Settings.CompactRows;
        ChkFav.IsChecked = _favOnly;
        BtnDensity.Content = _compactRows ? "舒适" : "紧凑";
        UpdateFavUi();

        ListNexus.ItemsSource = _rows;
        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
        LauncherState.InstanceChanged += OnInstanceChanged;
        LauncherState.DataChanged += OnDataChanged;
        Unloaded += (_, _) =>
        {
            LauncherState.InstanceChanged -= OnInstanceChanged;
            LauncherState.DataChanged -= OnDataChanged;
        };
    }

    /// <summary>别处（模组管理页）装了/卸了模组后，这边也把徽标刷新一下。</summary>
    private void OnDataChanged() => Dispatcher.BeginInvoke(new Action(() =>
    {
        _ = RefreshLocalAsync().ContinueWith(_ => Dispatcher.Invoke(() =>
        {
            ApplyBadges();
            UpdateCount();
        }));
    }));

    private void OnInstanceChanged() => Dispatcher.Invoke(RefreshNexusKeyState);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        LauncherState.BrowserHost = NavigateTo;
        RefreshNexusKeyState();
        UpdateFavUi();
        // 先建立「本地装了什么」的索引，列表一出来就能带徽标
        try { await RefreshLocalAsync(); } catch { }
        // 先拉列表，再初始化浏览器——WebView2 第一次初始化要几秒，别让它挡住数据
        if (_rows.Count == 0 && LauncherState.Settings.NexusApiKey?.Length > 0)
        {
            try { await LoadAsync(append: false); }
            catch (Exception ex) { TxtStatus.Text = "加载失败：" + ex.Message; }
        }
        else UpdateEmptyHint();
        try { await EnsureWebAsync(); } catch { }
    }

    private void RefreshNexusKeyState()
    {
        var hasKey = LauncherState.Settings.NexusApiKey?.Length > 0;
        TxtNexusKeyState.Text = hasKey
            ? "已配置 Nexus API Key：可以直接搜索、排序、翻页。"
            : "还没配置 Nexus API Key。去「设置」粘一个免费 Key（nexusmods.com → 头像 → Settings → API）。";
        TxtNexusKeyState.Foreground = (Brush)FindResource(hasKey ? "SuccessBrush" : "WarnBrush");
    }

    // ---------- 列表 ----------

    private sealed class ModCard : INotifyPropertyChanged
    {
        public required OnlineMod Mod { get; init; }
        public string? NameZh { get; set; }
        public string? SummaryZh { get; set; }
        public BitmapImage? Thumb { get; set; }

        // ---- 已安装 / 收藏 状态 ----
        public LocalMatch Match { get; set; } = new();
        public bool IsFavorite { get; set; }
        public bool Compact { get; set; }

        public string Title => string.IsNullOrWhiteSpace(NameZh) ? Mod.Name : NameZh!;
        public string Sub => TextCleanup.OneLine(string.IsNullOrWhiteSpace(SummaryZh) ? Mod.Summary : SummaryZh);
        public string Stats => Mod.StatsText;

        public double RowHeight => Compact ? 48 : 66;
        public Visibility SubVisibility => Compact ? Visibility.Collapsed : Visibility.Visible;

        public string StarGlyph => IsFavorite ? "★" : "☆";
        public Brush StarBrush => IsFavorite
            ? new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x45))
            : new SolidColorBrush(Color.FromRgb(0x98, 0xA1, 0xB2));

        /// <summary>徽标文案：已安装 / 已安装 · → v1.5 / 可能已安装。</summary>
        public string BadgeText
        {
            get
            {
                if (Match.Info is null) return "";
                if (Match.HasUpdate) return $"已安装 · → {Match.LatestVersion}";
                return Match.Exact ? "已安装" : "可能已安装";
            }
        }

        public Visibility BadgeVisibility =>
            Match.Info is null ? Visibility.Collapsed : Visibility.Visible;

        public Brush BadgeDot => Match.HasUpdate
            ? new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x45))
            : Match.Exact
                ? new SolidColorBrush(Color.FromRgb(0x45, 0xB9, 0x7C))
                : new SolidColorBrush(Color.FromRgb(0x6C, 0x74, 0x84));

        public Brush BadgeFg => Match.HasUpdate
            ? new SolidColorBrush(Color.FromRgb(0xFF, 0x95, 0x69))
            : Match.Exact
                ? new SolidColorBrush(Color.FromRgb(0x6E, 0xD3, 0xA0))
                : new SolidColorBrush(Color.FromRgb(0x98, 0xA1, 0xB2));

        public Brush BadgeBg => Match.HasUpdate
            ? new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0x7A, 0x45))
            : Match.Exact
                ? new SolidColorBrush(Color.FromArgb(0x22, 0x45, 0xB9, 0x7C))
                : new SolidColorBrush(Color.FromArgb(0x22, 0x98, 0xA1, 0xB2));

        public event PropertyChangedEventHandler? PropertyChanged;

        public void Raise()
        {
            foreach (var name in new[]
                     {
                         nameof(Title), nameof(Sub), nameof(Stats), nameof(Thumb), nameof(RowHeight),
                         nameof(SubVisibility), nameof(StarGlyph), nameof(StarBrush), nameof(BadgeText),
                         nameof(BadgeVisibility), nameof(BadgeDot), nameof(BadgeFg), nameof(BadgeBg),
                     })
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            }
        }
    }

    /// <summary>拉一页；append=false 时从第一页重来。</summary>
    private async Task LoadAsync(bool append)
    {
        if (_loading) return;

        var key = LauncherState.Settings.NexusApiKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            MessageBox.Show("先去「设置」里填 Nexus API Key（免费申请：nexusmods.com → 头像 → Settings → API）。\n\n没有 Key 也可以切到「内置浏览器」自己逛 Nexus。",
                "需要 API Key", MessageBoxButton.OK, MessageBoxImage.Information);
            Tabs.SelectedIndex = 2;
            return;
        }

        _loading = true;
        BarList.Visibility = Visibility.Visible;
        BtnNexusLoad.IsEnabled = false;
        BtnMore.IsEnabled = false;
        BtnNexusLoad.Content = append ? "刷新" : "加载中…";
        var from = append ? _offset : 0;
        var pageSize = _compactRows ? PageSizeCompact : PageSize;
        TxtStatus.Text = append ? "正在加载更多…" : "正在向 Nexus 查询…";

        try
        {
            using var gql = new NexusGqlClient(key);
            var progress = new Progress<string>(s => TxtStatus.Text = s);
            var page = await gql.GetModsAsync(_keyword, _sort, _window, ChkAdult.IsChecked == true, from, pageSize,
                progress, author: _author);

            if (!append)
            {
                _all.Clear();
                _offset = 0;
                _total = 0;
                ListNexus.SelectedItem = null;
            }

            _total = page.TotalCount;
            _all.AddRange(page.Mods);
            _offset = from + page.Mods.Count;
            _hasMore = page.Mods.Count > 0 && _offset < _total;

            await RefreshLocalAsync();
            RebuildRows();
            UpdateCount();
            UpdateMore();
            UpdateEmptyHint();

            TxtStatus.Text = _rows.Count == 0
                ? "没有结果"
                : append
                    ? $"再加载 {page.Mods.Count} 个，已显示 {_rows.Count}/{_total}"
                    : $"找到 {_total} 个模组，已显示 {_rows.Count} 个";

            _ = LoadThumbsAsync();
            if (ChkTranslate.IsChecked == true) _ = TranslateAllAsync();
        }
        catch (NexusApiException ex)
        {
            MessageBox.Show(ex.Message, "Nexus 请求失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            TxtStatus.Text = "Nexus 请求失败：" + ex.Message;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Nexus 请求失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            TxtStatus.Text = "Nexus 请求失败：" + ex.Message;
        }
        finally
        {
            _loading = false;
            BarList.Visibility = Visibility.Collapsed;
            BtnNexusLoad.IsEnabled = true;
            BtnNexusLoad.Content = "刷新";
            UpdateMore();
            UpdateEmptyHint();
        }
    }

    private void UpdateCount()
    {
        var sortText = _sort switch
        {
            ModSort.Downloads => "按下载量",
            ModSort.Endorsements => "按点赞数",
            ModSort.Updated => "按最后更新",
            ModSort.Created => "按发布时间",
            ModSort.Name => "按名称",
            _ => "",
        };
        var winText = _window switch
        {
            ModWindow.Days7 => "，只看最近 7 天更新过的",
            ModWindow.Days30 => "，只看最近 30 天更新过的",
            ModWindow.Months6 => "，只看最近 6 个月更新过的",
            _ => "",
        };
        var kwText = _keyword.Length > 0 ? $"，关键词「{_keyword}」" : "";
        var authorText = _author.Length > 0 ? $"，作者含「{_author}」" : "";
        var installed = CountInstalled();
        var installedText = installed > 0 ? $"，其中 {installed} 个已装" : "";
        var favText = _fav.Count > 0 ? $"，收藏 {_fav.Count} 个" : "";
        TxtNexusCount.Text = _total == 0
            ? $"没有匹配的模组{kwText}{authorText}。换个关键词，或把时间范围放宽 / 勾上「显示 NSFW」。"
            : $"共 {_total} 个模组{kwText}{authorText}（{sortText}{winText}），已显示 {_rows.Count} 个{installedText}{favText}。";
    }

    private void UpdateMore() => BtnMore.Visibility = _hasMore ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateEmptyHint()
    {
        if (_rows.Count > 0) { TxtNexusEmpty.Visibility = Visibility.Collapsed; return; }
        TxtNexusEmpty.Visibility = Visibility.Visible;
        if (_favOnly && _fav.Count > 0)
        {
            TxtNexusEmpty.Text = "这一页里没有你收藏的模组。取消「只看收藏」，或者往下翻更多页。";
            return;
        }
        if (_updatableOnly)
        {
            TxtNexusEmpty.Text = "没有可更新的模组。全部是最新的，或者本地还没装过它们。";
            return;
        }
        TxtNexusEmpty.Text = LauncherState.Settings.NexusApiKey?.Length > 0
            ? "还没有数据。点「刷新」拉一次 Nexus 列表。"
            : "还没有 API Key。可以在「设置」里填一个（免费），或者用「内置浏览器」自己逛。";
    }

    private async Task LoadThumbsAsync()
    {
        foreach (var card in _rows.ToList())
        {
            var url = card.Mod.ImageUrl;
            if (string.IsNullOrWhiteSpace(url)) continue;
            if (_thumbs.TryGetValue(url, out var known)) { card.Thumb = known; card.Raise(); continue; }
            try
            {
                var cacheFile = Path.Combine(ThumbCacheDir, ThumbKey(url) + ".img");
                byte[] bytes;
                if (File.Exists(cacheFile))
                {
                    bytes = await File.ReadAllBytesAsync(cacheFile);
                }
                else
                {
                    bytes = await ImgHttp.GetByteArrayAsync(url);
                    try
                    {
                        Directory.CreateDirectory(ThumbCacheDir);
                        await File.WriteAllBytesAsync(cacheFile, bytes);
                    }
                    catch { }
                }
                var bmp = MakeBitmap(bytes, 128);
                _thumbs[url] = bmp;
                card.Thumb = bmp;
                card.Raise();
            }
            catch { _thumbs[url] = null; }
        }
    }

    private static string ThumbKey(string url)
    {
        var hash = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(url));
        return Convert.ToHexString(hash)[..20].ToLowerInvariant();
    }

    private static BitmapImage? MakeBitmap(byte[] bytes, int decodeWidth)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    // ---------- 过滤 / 本地索引 ----------

    /// <summary>重建 _rows：套用「只看收藏 / 只看可更新」并刷新已安装徽标。</summary>
    private void RebuildRows()
    {
        var selectedKey = SelectedCard?.Mod.Key;
        _rows.Clear();
        foreach (var m in _all)
        {
            var isFav = _fav.Contains(m.Key);
            if (_favOnly && !isFav) continue;
            var match = _local.Match(m);
            if (_updatableOnly && !(match.Exact && match.HasUpdate)) continue;

            var card = new ModCard
            {
                Mod = m,
                Match = match,
                IsFavorite = isFav,
                Compact = _compactRows,
            };
            if (!string.IsNullOrWhiteSpace(m.ImageUrl) && _thumbs.TryGetValue(m.ImageUrl!, out var t)) card.Thumb = t;
            _rows.Add(card);
        }

        if (selectedKey is not null)
            ListNexus.SelectedItem = _rows.FirstOrDefault(r => r.Mod.Key == selectedKey);
        if (ListNexus.SelectedItem is null && _rows.Count > 0) ListNexus.SelectedIndex = 0;
    }

    /// <summary>重建本地已装索引（扫描 + 读安装记录）。游戏里装了/卸了之后调一次。</summary>
    private async Task RefreshLocalAsync()
    {
        var inst = LauncherState.Instance;
        var mgr = LauncherState.Manager;
        if (inst is null || mgr is null) { _local = LocalIndex.Empty; return; }
        _local = await Task.Run(() => LocalIndex.Build(inst, mgr.Store));
    }

    /// <summary>只重画徽标与星标（不用重新拉列表）。</summary>
    private void ApplyBadges()
    {
        foreach (var card in _rows)
        {
            card.Match = _local.Match(card.Mod);
            card.IsFavorite = _fav.Contains(card.Mod.Key);
            card.Compact = _compactRows;
            card.Raise();
        }
    }

    private int CountInstalled() => _all.Count(m => _local.Match(m).Exact);

    private void UpdateFavUi()
    {
        ChkFav.Content = _fav.Count > 0 ? $"只看收藏（{_fav.Count}）" : "只看收藏";
        if (SelectedCard is not null && BtnFav is not null)
            BtnFav.Content = _fav.Contains(SelectedCard.Mod.Key) ? "★ 已收藏" : "☆ 收藏";
    }

    private void RebuildAll() => RebuildRows();


    private void BtnNexusLoad_Click(object sender, RoutedEventArgs e) => _ = LoadAsync(append: false);

    private void BtnMore_Click(object sender, RoutedEventArgs e) => _ = LoadAsync(append: true);

    private void BtnNexusSearch_Click(object sender, RoutedEventArgs e) => DoSearch();

    private void TxtNexusFilter_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) DoSearch();
        else if (e.Key == Key.Escape) { TxtNexusFilter.Text = ""; DoSearch(); }
    }

    private void DoSearch()
    {
        var kw = (TxtNexusFilter.Text ?? "").Trim();
        if (kw.Length > 0)
        {
            LauncherState.Settings.PushSearchHistory(kw);
            LauncherState.Settings.Save();
        }
        if (kw == _keyword) { _ = LoadAsync(append: false); return; }
        _keyword = kw;
        _ = LoadAsync(append: false);
    }

    private void CmbNexusSort_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _sort = ((CmbNexusSort.SelectedItem as ComboBoxItem)?.Tag as string) switch
        {
            "endorsements" => ModSort.Endorsements,
            "updated" => ModSort.Updated,
            "created" => ModSort.Created,
            "name" => ModSort.Name,
            _ => ModSort.Downloads,
        };
        _ = LoadAsync(append: false);
    }

    private void CmbNexusWindow_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _window = int.TryParse((CmbNexusWindow.SelectedItem as ComboBoxItem)?.Tag as string, out var d)
            ? d switch
            {
                7 => ModWindow.Days7,
                30 => ModWindow.Days30,
                180 => ModWindow.Months6,
                _ => ModWindow.All,
            }
            : ModWindow.All;
        _ = LoadAsync(append: false);
    }

    private void ChkAdult_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _ = LoadAsync(append: false);
    }

    private void ListNexus_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // 快到底部时自动续页。必须要求「用户真的滚下去了」（VerticalOffset > 0），
        // 否则列表刚填充时布局事件会连发好几次，一次把几百条全拉下来。
        if (!_hasMore || _loading) return;
        if (e.VerticalOffset <= 0) return;
        if (e.ExtentHeight <= e.ViewportHeight) return;
        if (e.VerticalOffset + e.ViewportHeight < e.ExtentHeight - 32) return;
        _ = LoadAsync(append: true);
    }

    private async void ChkTranslate_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        LauncherState.Settings.TranslateOnlineMods = ChkTranslate.IsChecked == true;
        if (ChkTranslate.IsChecked == true) await TranslateAllAsync();
        else
        {
            _translateRun++;
            foreach (var c in _rows) { c.NameZh = null; c.SummaryZh = null; c.Raise(); }
        }
    }

    /// <summary>把当前列表里英文的名字和一句话简介翻成中文。</summary>
    private async Task TranslateAllAsync()
    {
        var run = ++_translateRun;
        var todo = _rows.Where(c => !Translator.HasCjk(c.Mod.Name) || !Translator.HasCjk(c.Mod.Summary)).ToList();
        if (todo.Count == 0) return;
        TxtStatus.Text = $"正在翻译 {todo.Count} 条…";
        var done = 0;
        foreach (var card in todo)
        {
            if (run != _translateRun) return;
            try
            {
                if (!Translator.HasCjk(card.Mod.Name))
                    card.NameZh = await Translator.TranslateAsync(card.Mod.Name);
                var srcSummary = TextCleanup.OneLine(card.Mod.Summary);
                if (!Translator.HasCjk(srcSummary) && srcSummary.Length > 0)
                    card.SummaryZh = await Translator.TranslateAsync(srcSummary);
                card.Raise();
            }
            catch { }
            if (++done % 4 == 0) TxtStatus.Text = $"翻译中 {done}/{todo.Count}…";
        }
        if (run == _translateRun) TxtStatus.Text = $"翻译完成（{todo.Count} 条，以后命中缓存）";
    }

    // ---------- 收藏 / 过滤 / 快捷键 ----------

    private void ChkFav_Changed(object sender, RoutedEventArgs e)
    {
        _favOnly = ChkFav.IsChecked == true;
        LauncherState.Settings.ShowFavoritesOnly = _favOnly;
        LauncherState.Settings.Save();
        RebuildRows();
        UpdateCount();
        UpdateEmptyHint();
    }

    private void ChkUpdatable_Changed(object sender, RoutedEventArgs e)
    {
        _updatableOnly = ChkUpdatable.IsChecked == true;
        RebuildRows();
        UpdateCount();
        UpdateEmptyHint();
        TxtStatus.Text = _updatableOnly
            ? $"只看可更新：{_rows.Count} 个（已经是新版本的不列出来）"
            : "已关闭「只看可更新」";
    }

    private void BtnDensity_Click(object sender, RoutedEventArgs e)
    {
        _compactRows = !_compactRows;
        LauncherState.Settings.CompactRows = _compactRows;
        LauncherState.Settings.Save();
        BtnDensity.Content = _compactRows ? "舒适" : "紧凑";
        foreach (var card in _rows) { card.Compact = _compactRows; card.Raise(); }
    }

    private void BtnHistory_Click(object sender, RoutedEventArgs e)
    {
        var history = LauncherState.Settings.SearchHistory;
        if (history.Count == 0)
        {
            TxtStatus.Text = "还没有搜索历史。";
            return;
        }
        var menu = new ContextMenu { Style = (Style)FindResource("DarkMenu") };
        foreach (var kw in history)
        {
            var item = new MenuItem { Header = kw };
            item.Click += (_, _) =>
            {
                TxtNexusFilter.Text = kw;
                DoSearch();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var clear = new MenuItem { Header = "清空历史" };
        clear.Click += (_, _) =>
        {
            history.Clear();
            LauncherState.Settings.Save();
            TxtStatus.Text = "搜索历史已清空。";
        };
        menu.Items.Add(clear);
        menu.PlacementTarget = BtnHistory;
        menu.IsOpen = true;
    }

    private void TxtAuthor_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _author = (TxtAuthor.Text ?? "").Trim();
            _ = LoadAsync(append: false);
        }
        else if (e.Key == Key.Escape)
        {
            TxtAuthor.Text = "";
            if (_author.Length > 0) { _author = ""; _ = LoadAsync(append: false); }
        }
    }

    private void BtnAuthorClear_Click(object sender, RoutedEventArgs e)
    {
        TxtAuthor.Text = "";
        if (_author.Length == 0) return;
        _author = "";
        _ = LoadAsync(append: false);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 输入框里打字时不要抢键
        if (Keyboard.FocusedElement is TextBox && e.Key != Key.Escape) return;

        switch (e.Key)
        {
            case Key.F when Keyboard.Modifiers == ModifierKeys.Control:
                TxtNexusFilter.Focus();
                TxtNexusFilter.SelectAll();
                e.Handled = true;
                break;
            case Key.Escape when Keyboard.FocusedElement is TextBox:
                TxtNexusFilter.Text = "";
                if (_keyword.Length > 0) DoSearch();
                e.Handled = true;
                break;
            case Key.Enter when SelectedCard is not null:
                if (SelectedCard.Mod.PageUrl is { Length: > 0 } url) NavigateTo(url);
                e.Handled = true;
                break;
            case Key.Space when SelectedCard is not null:
                ToggleFavorite(SelectedCard);
                e.Handled = true;
                break;
        }
    }

    private void ToggleFavorite(ModCard? card)
    {
        if (card is null) return;
        var added = _fav.Toggle(card.Mod);
        card.IsFavorite = added;
        card.Raise();
        UpdateFavUi();
        if (_favOnly) RebuildRows();
        TxtStatus.Text = added ? $"已收藏：{card.Mod.Name}" : $"已取消收藏：{card.Mod.Name}";
    }

    private void RowStar_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ModCard card)
        {
            ToggleFavorite(card);
            e.Handled = true;
        }
    }

    private void BtnFav_Click(object sender, RoutedEventArgs e) => ToggleFavorite(SelectedCard);

    private void BtnOpenLocal_Click(object sender, RoutedEventArgs e)
    {
        var info = SelectedCard?.Match.Info;
        if (info is null) { TxtStatus.Text = "这个模组还没装。"; return; }
        var inst = LauncherState.Instance;
        if (inst is null) return;
        var full = Path.Combine(info.Enabled ? inst.PluginsDir : inst.DisabledDir, info.RelPath);
        var target = File.Exists(full) ? Path.GetDirectoryName(full) : full;
        if (!string.IsNullOrWhiteSpace(target) && Directory.Exists(target)) ModManager.OpenFolder(target!);
        else TxtStatus.Text = "本地路径找不到了：" + full;
    }

    /// <summary>把本地那个「可能已安装」的条目手动绑到这个 Nexus 模组上，以后就认得住了。</summary>
    private void BtnLinkNexus_Click(object sender, RoutedEventArgs e)
    {
        var card = SelectedCard;
        var info = card?.Match.Info;
        if (card is null || info is null) { TxtStatus.Text = "先选中一个本地已装的模组。"; return; }
        var mgr = LauncherState.Manager;
        if (mgr is null) return;

        var input = PromptWindow.Ask("关联到 Nexus 模组",
            $"把本地的「{info.Name}」关联到在线条目「{card.Mod.Name}」？\n\n" +
            $"将写入 Nexus mod id：{card.Mod.NexusModId ?? "（无）"}\n以后更新检测就能对上号了。",
            card.Mod.NexusModId ?? "", Window.GetWindow(this));
        if (input is null) return;

        var rec = mgr.Store.GetRecord(info.RelPath) ?? new ModRecord();
        rec.Source = new ModSource
        {
            Type = ModSourceType.Nexus,
            NexusModId = long.TryParse(input.Trim(), out var id) ? id : null,
            Url = card.Mod.PageUrl,
            Note = "手动关联",
        };
        rec.DisplayName = info.Name;
        mgr.Store.SetRecord(info.RelPath, rec);
        mgr.Store.Save();
        _ = RefreshLocalAsync().ContinueWith(_ => Dispatcher.Invoke(() =>
        {
            ApplyBadges();
            UpdateCount();
            TxtStatus.Text = $"已关联：{info.Name} → {card.Mod.Name}";
        }));
    }

    // ---------- 右键菜单 ----------

    private void MenuOpen_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedNexus?.PageUrl is { Length: > 0 } url) NavigateTo(url);
    }

    private void MenuExternal_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedNexus?.PageUrl is { Length: > 0 } url) ModManager.OpenUrl(url);
    }

    private void MenuCopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedNexus?.PageUrl is { Length: > 0 } url)
        {
            Clipboard.SetText(url);
            TxtStatus.Text = "链接已复制：" + url;
        }
    }

    private void MenuFav_Click(object sender, RoutedEventArgs e) => ToggleFavorite(SelectedCard);

    private void MenuLocal_Click(object sender, RoutedEventArgs e) => BtnOpenLocal_Click(sender, e);

    private void MenuLink_Click(object sender, RoutedEventArgs e) => BtnLinkNexus_Click(sender, e);

    // ---------- 收藏夹批量体检 ----------

    private async void BtnFavBatch_Click(object sender, RoutedEventArgs e)
    {
        if (_fav.Count == 0) { TxtStatus.Text = "收藏夹是空的，先收藏几个再来。"; return; }
        if (LauncherState.Settings.NexusApiKey?.Length is not > 0)
        {
            MessageBox.Show("批量检查要走 Nexus API，先去「设置」里填 Key。", "需要 API Key",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await RefreshLocalAsync();
        var stubs = new List<ModEntry>();
        var favByKey = new Dictionary<string, FavoriteItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var fav in _fav.Items)
        {
            if (fav.NexusModId is not { } id) continue;
            var info = _local.ByNexusId(id.ToString());
            if (info is null) continue; // 没装的不用检查更新
            stubs.Add(new ModEntry
            {
                RelPath = fav.Key,
                DisplayName = fav.Name,
                Version = info.Version,
                Source = new ModSource { Type = ModSourceType.Nexus, NexusModId = id, Url = fav.Url },
            });
            favByKey[fav.Key] = fav;
        }

        if (stubs.Count == 0)
        {
            TxtStatus.Text = "收藏夹里没有「已安装的 Nexus 模组」，没什么可查的。";
            return;
        }

        BarNexus.Visibility = Visibility.Visible;
        try
        {
            TxtStatus.Text = $"正在体检 {stubs.Count} 个已装的收藏…";
            var checker = new UpdateChecker(LauncherState.CreateNexus(), LauncherState.CreateGitHub());
            var result = await checker.CheckAsync(stubs, new Progress<string>(s => TxtStatus.Text = s));

            var upd = result.Updates.Where(u => u.IsNewer).ToList();
            if (upd.Count == 0)
            {
                TxtStatus.Text = $"体检完成：{stubs.Count} 个收藏都是最新版本。";
                MessageBox.Show($"收藏夹里 {stubs.Count} 个已安装的模组都是最新版本。", "收藏夹体检",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                var lines = upd.Select(u => $"· {u.Name}：{u.CurrentVersion} → {u.LatestVersion}").ToList();
                TxtStatus.Text = $"体检完成：{upd.Count} 个可以更新。";
                MessageBox.Show($"有 {upd.Count} 个能更新：\n\n{string.Join("\n", lines)}\n\n" +
                                "点「只看可更新」就能把它们筛出来。",
                    "收藏夹体检", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            ApplyBadges();
            UpdateCount();
        }
        catch (Exception ex)
        {
            MessageBox.Show("检查失败：" + ex.Message, "收藏夹体检", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { BarNexus.Visibility = Visibility.Collapsed; }
    }

    private ModCard? SelectedCard => ListNexus.SelectedItem as ModCard;
    private OnlineMod? SelectedNexus => SelectedCard?.Mod;

    private async void ListNexus_SelectionChanged(object sender, SelectionChangedEventArgs e) => await ShowDetailAsync();

    private async Task ShowDetailAsync()
    {
        var card = SelectedCard;
        if (card is null)
        {
            TxtDetailName.Text = "选中左边一个模组";
            TxtDetailNameZh.Text = "";
            TxtDetailStats.Text = "";
            TxtDetailLocal.Text = "";
            TxtDetailSummary.Text = "";
            TxtDetailSummaryZh.Text = "";
            ImgDetail.Source = null;
            BtnOpenLocal.Visibility = Visibility.Collapsed;
            BtnLinkNexus.Visibility = Visibility.Collapsed;
            BtnNexusOpen.Content = "在内置浏览器打开";
            return;
        }
        var m = card.Mod;
        TxtDetailName.Text = m.Name;
        TxtDetailNameZh.Text = card.NameZh ?? "";
        TxtDetailStats.Text = $"{m.SourceLabel}　{m.StatsText}" + (m.Adult ? "　　NSFW" : "");
        TxtDetailSummary.Text = TextCleanup.StripBbCode(m.Summary);
        TxtDetailSummaryZh.Text = card.SummaryZh ?? "";
        ImgDetail.Source = card.Thumb ?? await LoadBigImageAsync(m.ImageUrl);

        // 本地状态：已装哪个版本 / 线上哪个版本
        var match = card.Match;
        if (match.Info is null)
        {
            TxtDetailLocal.Text = "本地：未安装";
            TxtDetailLocal.Foreground = (Brush)FindResource("DimTextBrush");
            BtnNexusOpen.Content = "在内置浏览器打开";
            BtnOpenLocal.Visibility = Visibility.Collapsed;
            BtnLinkNexus.Visibility = Visibility.Collapsed;
        }
        else
        {
            var localV = string.IsNullOrWhiteSpace(match.Info.Version) ? "版本未知" : "v" + match.Info.Version;
            if (match.HasUpdate)
            {
                TxtDetailLocal.Text = $"本地：{localV}（{match.Info.Name}）　→　线上：v{m.Version}，可以更新";
                TxtDetailLocal.Foreground = (Brush)FindResource("AccentBrush");
            }
            else if (match.Exact)
            {
                TxtDetailLocal.Text = $"本地：{localV}（{match.Info.Name}）　·　已是最新";
                TxtDetailLocal.Foreground = (Brush)FindResource("SuccessBrush");
            }
            else
            {
                TxtDetailLocal.Text = $"可能已安装：{match.Info.Name}（{localV}，名字对得上，没绑定 Nexus id）";
                TxtDetailLocal.Foreground = (Brush)FindResource("WarnBrush");
            }
            BtnNexusOpen.Content = match.Exact ? "已安装 · 查看详情" : "在内置浏览器打开";
            BtnOpenLocal.Visibility = Visibility.Visible;
            BtnLinkNexus.Visibility = match.Exact ? Visibility.Collapsed : Visibility.Visible;
        }
        UpdateFavUi();

        if (ChkTranslate.IsChecked == true) await TranslateDetailAsync();
    }

    private async Task<BitmapImage?> LoadBigImageAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        try
        {
            var bytes = await ImgHttp.GetByteArrayAsync(url);
            return MakeBitmap(bytes, 480);
        }
        catch { return null; }
    }

    private async Task TranslateDetailAsync()
    {
        var card = SelectedCard;
        if (card is null) return;
        var m = card.Mod;
        if (string.IsNullOrWhiteSpace(m.Summary) && string.IsNullOrWhiteSpace(m.Description)) return;
        if (card.SummaryZh is null && !Translator.HasCjk(m.Summary))
        {
            card.SummaryZh = await Translator.TranslateAsync(m.Summary);
            card.Raise();
            if (SelectedCard == card) TxtDetailSummaryZh.Text = card.SummaryZh;
        }
        if (!string.IsNullOrWhiteSpace(m.Description) && !Translator.HasCjk(m.Description))
        {
            var clean = TextCleanup.StripBbCode(m.Description);
            var body = clean.Length > 900 ? clean[..900] : clean;
            var zh = await Translator.TranslateAsync(body);
            if (SelectedCard == card) TxtDetailSummaryZh.Text = (card.SummaryZh ?? "") + "\n\n" + zh;
        }
        if (SelectedCard == card && !string.IsNullOrWhiteSpace(card.NameZh)) TxtDetailNameZh.Text = card.NameZh!;
    }

    private async void BtnTranslateDetail_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCard is null) { TxtStatus.Text = "先选中一个模组"; return; }
        TxtStatus.Text = "正在翻译…";
        try
        {
            if (!Translator.HasCjk(SelectedCard.Mod.Name) && SelectedCard.NameZh is null)
            {
                SelectedCard.NameZh = await Translator.TranslateAsync(SelectedCard.Mod.Name);
                TxtDetailNameZh.Text = SelectedCard.NameZh ?? "";
            }
            await TranslateDetailAsync();
            TxtStatus.Text = "翻译完成";
        }
        catch (Exception ex) { TxtStatus.Text = "翻译失败：" + ex.Message; }
    }

    private void ListNexus_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedNexus?.PageUrl is { Length: > 0 } url) NavigateTo(url);
    }

    private void BtnNexusOpen_Click(object sender, RoutedEventArgs e)
    {
        var mod = SelectedNexus;
        if (mod?.PageUrl is not { Length: > 0 } url) { TxtStatus.Text = "先选中一个模组"; return; }
        NavigateTo(url);
    }

    private void BtnNexusExternal_Click(object sender, RoutedEventArgs e)
    {
        var mod = SelectedNexus;
        if (mod?.PageUrl is not { Length: > 0 } url) { TxtStatus.Text = "先选中一个模组"; return; }
        ModManager.OpenUrl(url);
    }

    private void BtnNexusGamePage_Click(object sender, RoutedEventArgs e)
        => NavigateTo($"https://www.nexusmods.com/{NexusGqlClient.GameDomain}");

    private void BtnOpenDownloads_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(AppPaths.DataDir, "downloads");
        Directory.CreateDirectory(dir);
        ModManager.OpenFolder(dir);
    }

    // ---------- 内置浏览器 ----------

    private Task EnsureWebAsync()
    {
        if (_webReady) return Task.CompletedTask;
        // 只初始化一次，且返回同一个任务：先到的调用者负责初始化，后到的直接等它
        return _webInitTask ??= InitWebAsync();
    }

    private async Task InitWebAsync()
    {
        Bar.Visibility = Visibility.Visible;
        try
        {
            var dataDir = Path.Combine(AppPaths.DataDir, "webview2");
            Directory.CreateDirectory(dataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
            await Web.EnsureCoreWebView2Async(env);
            var core = Web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.DownloadStarting += OnDownloadStarting;
            core.NewWindowRequested += (_, ev) =>
            {
                ev.Handled = true;
                core.Navigate(ev.Uri);
            };
            core.NavigationCompleted += (_, ev) => Dispatcher.Invoke(() =>
            {
                Bar.Visibility = Visibility.Collapsed;
                // about:blank 之类的空地址不要盖掉地址栏
                var shown = core.Source;
                if (!string.IsNullOrWhiteSpace(shown)) TxtUrl.Text = shown;
                if (ev.IsSuccess) TxtStatus.Text = "网页已加载";
                else TxtStatus.Text = "网页加载失败：" + (ev.WebErrorStatus.ToString());
            });
            core.DocumentTitleChanged += (_, _) => Dispatcher.Invoke(() =>
            {
                var shown = core.Source;
                if (!string.IsNullOrWhiteSpace(shown)) TxtUrl.Text = shown;
            });
            _webReady = true;
            TxtWebHint.Visibility = Visibility.Collapsed;

            // 有排队的目标地址就先去那里，否则进游戏主页
            var start = _pendingUrl;
            _pendingUrl = null;
            core.Navigate(string.IsNullOrWhiteSpace(start)
                ? $"https://www.nexusmods.com/{NexusGqlClient.GameDomain}"
                : start);
        }
        catch (Exception ex)
        {
            TxtWebHint.Visibility = Visibility.Visible;
            TxtWebHint.Text = "内置浏览器初始化失败：" + ex.Message +
                              "\n\n如果缺少 WebView2 运行时，可以从微软官网安装 Evergreen 运行时；也可以先点「系统浏览器」。";
        }
        finally { Bar.Visibility = Visibility.Collapsed; }
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        try
        {
            var name = Path.GetFileName(e.ResultFilePath);
            if (string.IsNullOrWhiteSpace(name)) name = $"download_{DateTime.Now:yyyyMMdd_HHmmss}";
            var dir = Path.Combine(AppPaths.DataDir, "downloads");
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, name);
            if (File.Exists(target))
            {
                var stem = Path.GetFileNameWithoutExtension(target);
                var ext = Path.GetExtension(target);
                target = Path.Combine(dir, $"{stem}_{++_downloadSeq}{ext}");
            }
            e.ResultFilePath = target;

            // 记下"这一下是从哪个模组页点的下载"，装完就能把来源写上，之后列表才认得出是已安装
            var source = DescribeCurrentPage();
            var op = e.DownloadOperation;
            op.StateChanged += (_, _) =>
            {
                if (op.State != CoreWebView2DownloadState.Completed) return;
                Dispatcher.BeginInvoke(new Action(() => PromptInstallDownloaded(target, source)));
            };
            Dispatcher.BeginInvoke(new Action(() => TxtStatus.Text = "开始下载 → " + target));
        }
        catch (Exception ex)
        {
            Dispatcher.BeginInvoke(new Action(() => TxtStatus.Text = "处理下载失败：" + ex.Message));
        }
    }

    /// <summary>从当前网页地址认出 Nexus 模组（/scavprototype/mods/1234… → 1234）。</summary>
    private ModSource? DescribeCurrentPage()
    {
        try
        {
            var url = Web.CoreWebView2?.Source;
            if (string.IsNullOrWhiteSpace(url)) return null;
            var m = System.Text.RegularExpressions.Regex.Match(url,
                @"nexusmods\.com/([^/]+)/mods/(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success && long.TryParse(m.Groups[2].Value, out var id))
            {
                return new ModSource
                {
                    Type = ModSourceType.Nexus,
                    NexusModId = id,
                    Url = $"https://www.nexusmods.com/{m.Groups[1].Value}/mods/{id}",
                };
            }
        }
        catch { }
        return null;
    }

    private async void PromptInstallDownloaded(string path, ModSource? source)
    {
        var name = Path.GetFileName(path);
        TxtStatus.Text = "下载完成：" + name;
        if (!File.Exists(path)) return;

        var queueHint = _installQueue.Count > 0 ? $"\n\n（队列里还有 {_installQueue.Count} 个排着）" : "";
        var r = MessageBox.Show($"下载完成：{name}\n\n要现在安装到游戏里吗？{queueHint}", "安装下载的模组",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;

        _installQueue.Enqueue(path);
        _pendingSources[path] = source;
        if (_queueRunning) { TxtStatus.Text = $"已加入安装队列（还有 {_installQueue.Count} 个）"; return; }
        await RunInstallQueueAsync();
    }

    private readonly Dictionary<string, ModSource?> _pendingSources = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>串行处理安装队列：一次只装一个，装完再下一个，避免同时改 plugins 目录。</summary>
    private async Task RunInstallQueueAsync()
    {
        _queueRunning = true;
        try
        {
            while (_installQueue.Count > 0)
            {
                var path = _installQueue.Dequeue();
                _pendingSources.TryGetValue(path, out var source);
                var left = _installQueue.Count;
                TxtStatus.Text = left > 0 ? $"正在安装 {Path.GetFileName(path)}（后面还有 {left} 个）" : $"正在安装 {Path.GetFileName(path)}";
                await InstallFileAsync(path, source);
            }
        }
        finally
        {
            _queueRunning = false;
            _pendingSources.Clear();
        }
    }

    private async Task InstallFileAsync(string path, ModSource? source = null)
    {
        var inst = LauncherState.Instance;
        var mgr = LauncherState.Manager;
        if (inst is null || mgr is null)
        {
            MessageBox.Show("还没有添加游戏实例。", "安装模组", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (mgr.IsGameRunning())
        {
            MessageBox.Show("游戏正在运行，先关掉游戏再装模组。", "安装模组", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        BarNexus.Visibility = Visibility.Visible;
        try
        {
            var result = await Task.Run(() => new ModInstaller(inst, mgr.Store).Install(path, source));
            var lines = new List<string>();
            lines.AddRange(result.Items.Select(i => "✓ " + i.Name + (!string.IsNullOrEmpty(i.Version) ? " " + i.Version : "")));
            lines.AddRange(result.Warnings.Select(w => "! " + w));
            lines.AddRange(result.Messages);
            if (lines.Count == 0) lines.Add(result.Summary);
            MessageBox.Show(string.Join("\n", lines), "安装模组", MessageBoxButton.OK, MessageBoxImage.Information);
            LauncherState.NotifyDataChanged();

            // 装完立刻刷新徽标：不用重新拉列表就能看到「已安装」
            await RefreshLocalAsync();
            ApplyBadges();
            UpdateCount();
        }
        catch (Exception ex)
        {
            MessageBox.Show("安装失败：" + ex.Message, "安装模组", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { BarNexus.Visibility = Visibility.Collapsed; }
    }

    private void NavigateTo(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;
        Tabs.SelectedIndex = 2;
        TxtUrl.Text = url;
        if (_webReady && Web.CoreWebView2 is not null)
        {
            Web.CoreWebView2.Navigate(url);
            return;
        }
        // 浏览器还没就绪：先记下要去的地址，初始化完成后再导航（否则会被初始化的首页覆盖）
        _pendingUrl = url;
        _ = EnsureWebAsync();
    }

    private void BtnGo_Click(object sender, RoutedEventArgs e) => NavigateTo(TxtUrl.Text.Trim());

    private void TxtUrl_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) NavigateTo(TxtUrl.Text.Trim());
    }

    private void BtnBack_Click(object sender, RoutedEventArgs e)
    {
        if (_webReady && Web.CoreWebView2.CanGoBack) Web.CoreWebView2.GoBack();
    }

    private void BtnForward_Click(object sender, RoutedEventArgs e)
    {
        if (_webReady && Web.CoreWebView2.CanGoForward) Web.CoreWebView2.GoForward();
    }

    private void BtnReload_Click(object sender, RoutedEventArgs e)
    {
        if (_webReady) Web.CoreWebView2.Reload();
    }

    // ---------- GitHub ----------

    private async void BtnGhQuery_Click(object sender, RoutedEventArgs e)
    {
        var slug = TxtGhSlug.Text.Trim();
        if (slug.Length == 0) { TxtStatus.Text = "先填 owner/repo"; return; }
        var parsed = GitHubClient.ParseSlug(slug);
        if (parsed is null) { MessageBox.Show("看不懂这个地址，写成 owner/repo 或完整的 GitHub 链接。", "GitHub"); return; }
        var (owner, repo) = parsed.Value;

        Bar.Visibility = Visibility.Visible;
        TxtGhTitle.Text = "正在查询…";
        TxtGhInfo.Text = "";
        ListGhAssets.ItemsSource = null;
        TxtStatus.Text = "正在查询 GitHub Release…";
        try
        {
            var gh = LauncherState.CreateGitHub();
            var mod = await gh.GetRepoAsModAsync($"{owner}/{repo}");
            var release = await gh.GetLatestReleaseAsync(owner, repo);
            _ghSlug = $"{owner}/{repo}";
            if (mod is null && release is null)
            {
                TxtGhTitle.Text = $"{owner}/{repo}";
                TxtGhInfo.Text = "查询失败：仓库不存在、无权限，或这个仓库没有 Release。";
                return;
            }
            var name = mod?.Name ?? $"{owner}/{repo}";
            TxtGhTitle.Text = name;
            if (release is null)
            {
                TxtGhInfo.Text = "这个仓库没有 Release（可能只放源码，需要用 git 拉或者自己编译）。";
                TxtGhBody.Text = mod?.Summary ?? "";
            }
            else
            {
                _ghAsset = release.BestAsset;
                TxtGhInfo.Text = $"最新 Release：{release.Tag}　发布 {(release.PublishedAt?.ToLocalTime().ToString("yyyy-MM-dd") ?? "-")}" +
                                 (release.Prerelease ? "　（预发布）" : "");
                var assets = release.Assets;
                ListGhAssets.ItemsSource = assets;
                TxtGhBody.Text = release.Body ?? "";
                TxtGhBody.Visibility = (release.Body?.Length ?? 0) > 0 ? Visibility.Visible : Visibility.Collapsed;
                TxtStatus.Text = $"找到 {assets.Count} 个文件";
            }
        }
        catch (Exception ex)
        {
            TxtGhTitle.Text = owner + "/" + repo;
            TxtGhInfo.Text = "查询失败：" + ex.Message;
            TxtStatus.Text = "GitHub 查询失败";
        }
        finally { Bar.Visibility = Visibility.Collapsed; }
    }

    private void BtnGhWatch_Click(object sender, RoutedEventArgs e)
    {
        var slug = (TxtGhSlug.Text ?? "").Trim();
        if (slug.Length == 0) return;
        if (!LauncherState.Settings.WatchedGitHubRepos.Contains(slug, StringComparer.OrdinalIgnoreCase))
        {
            LauncherState.Settings.WatchedGitHubRepos.Add(slug);
            LauncherState.Settings.Save();
            TxtStatus.Text = "已加入监听列表：" + slug;
        }
        else TxtStatus.Text = "已经在监听列表里了";
    }

    private void BtnGhUnwatch_Click(object sender, RoutedEventArgs e)
    {
        var slug = (TxtGhSlug.Text ?? "").Trim();
        var removed = LauncherState.Settings.WatchedGitHubRepos.RemoveAll(
            s => string.Equals(s, slug, StringComparison.OrdinalIgnoreCase));
        LauncherState.Settings.Save();
        TxtStatus.Text = removed > 0 ? "已从监听列表移除" : "监听列表里没有这一项";
    }

    private async void BtnGhInstallAsset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: GitHubAsset asset })
        {
            TxtStatus.Text = "先选中一个文件";
            return;
        }
        var dir = Path.Combine(AppPaths.DataDir, "downloads");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, asset.Name);
        BarNexus.Visibility = Visibility.Visible;
        TxtStatus.Text = "正在下载 " + asset.Name + " …";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            var bytes = await http.GetByteArrayAsync(asset.Url);
            await File.WriteAllBytesAsync(target, bytes);
            // 从 GitHub 仓库页装的资产也要记下来源，否则「检查更新」永远认不出它是 GitHub 模组
            await InstallFileAsync(target, GhSourceFromBox());
        }
        catch (Exception ex)
        {
            MessageBox.Show("下载失败：" + ex.Message, "GitHub 下载", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { BarNexus.Visibility = Visibility.Collapsed; }
    }

    private ModSource? GhSourceFromBox()
    {
        var parsed = GitHubClient.ParseSlug((TxtGhSlug.Text ?? "").Trim());
        var slug = parsed is null ? _ghSlug : $"{parsed.Value.owner}/{parsed.Value.repo}";
        if (string.IsNullOrWhiteSpace(slug)) return null;
        return new ModSource { Type = ModSourceType.GitHub, GitHubRepo = slug, Url = $"https://github.com/{slug}" };
    }
}
