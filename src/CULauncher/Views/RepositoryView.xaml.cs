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

    private readonly ObservableCollection<ModCard> _rows = new();
    private readonly Dictionary<string, BitmapImage?> _thumbs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HttpClient ImgHttp = new() { Timeout = TimeSpan.FromSeconds(20) };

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
        ListNexus.ItemsSource = _rows;
        Loaded += OnLoaded;
        LauncherState.InstanceChanged += OnInstanceChanged;
        Unloaded += (_, _) => LauncherState.InstanceChanged -= OnInstanceChanged;
    }

    private void OnInstanceChanged() => Dispatcher.Invoke(RefreshNexusKeyState);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        RefreshNexusKeyState();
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

        public string Title => string.IsNullOrWhiteSpace(NameZh) ? Mod.Name : NameZh!;
        public string Sub => TextCleanup.OneLine(string.IsNullOrWhiteSpace(SummaryZh) ? Mod.Summary : SummaryZh);
        public string Stats => Mod.StatsText;

        public event PropertyChangedEventHandler? PropertyChanged;
        public void Raise()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Sub)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Stats)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumb)));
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
        TxtStatus.Text = append ? "正在加载更多…" : "正在向 Nexus 查询…";

        try
        {
            using var gql = new NexusGqlClient(key);
            var progress = new Progress<string>(s => TxtStatus.Text = s);
            var page = await gql.GetModsAsync(_keyword, _sort, _window, ChkAdult.IsChecked == true, from, PageSize, progress);

            if (!append)
            {
                _rows.Clear();
                _offset = 0;
                _total = 0;
                ListNexus.SelectedItem = null;
            }

            _total = page.TotalCount;
            foreach (var m in page.Mods)
            {
                var card = new ModCard { Mod = m };
                if (_thumbs.TryGetValue(m.ImageUrl ?? "", out var t)) card.Thumb = t;
                _rows.Add(card);
            }
            _offset = from + page.Mods.Count;
            _hasMore = page.Mods.Count > 0 && _offset < _total;

            UpdateCount();
            UpdateMore();
            UpdateEmptyHint();

            if (_rows.Count > 0 && ListNexus.SelectedItem is null) ListNexus.SelectedIndex = 0;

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
        TxtNexusCount.Text = _total == 0
            ? $"没有匹配的模组{kwText}。换个关键词，或把时间范围放宽 / 勾上「显示 NSFW」。"
            : $"共 {_total} 个模组{kwText}（{sortText}{winText}），已显示 {_rows.Count} 个。";
    }

    private void UpdateMore() => BtnMore.Visibility = _hasMore ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateEmptyHint()
    {
        if (_rows.Count > 0) { TxtNexusEmpty.Visibility = Visibility.Collapsed; return; }
        TxtNexusEmpty.Visibility = Visibility.Visible;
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
            if (_thumbs.ContainsKey(url)) { card.Thumb = _thumbs[url]; card.Raise(); continue; }
            try
            {
                var bytes = await ImgHttp.GetByteArrayAsync(url);
                var bmp = MakeBitmap(bytes, 128);
                _thumbs[url] = bmp;
                card.Thumb = bmp;
                card.Raise();
            }
            catch { _thumbs[url] = null; }
        }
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

    // ---------- 工具栏 ----------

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
            TxtDetailSummary.Text = "";
            TxtDetailSummaryZh.Text = "";
            ImgDetail.Source = null;
            return;
        }
        var m = card.Mod;
        TxtDetailName.Text = m.Name;
        TxtDetailNameZh.Text = card.NameZh ?? "";
        TxtDetailStats.Text = $"{m.SourceLabel}　{m.StatsText}" + (m.Adult ? "　　NSFW" : "");
        TxtDetailSummary.Text = TextCleanup.StripBbCode(m.Summary);
        TxtDetailSummaryZh.Text = card.SummaryZh ?? "";
        ImgDetail.Source = card.Thumb ?? await LoadBigImageAsync(m.ImageUrl);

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
                TxtUrl.Text = core.Source;
                if (ev.IsSuccess) TxtStatus.Text = "网页已加载";
                else TxtStatus.Text = "网页加载失败：" + (ev.WebErrorStatus.ToString());
            });
            core.DocumentTitleChanged += (_, _) => Dispatcher.Invoke(() => TxtUrl.Text = core.Source);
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
            var op = e.DownloadOperation;
            op.StateChanged += (_, _) =>
            {
                if (op.State != CoreWebView2DownloadState.Completed) return;
                Dispatcher.BeginInvoke(new Action(() => PromptInstallDownloaded(target)));
            };
            Dispatcher.BeginInvoke(new Action(() => TxtStatus.Text = "开始下载 → " + target));
        }
        catch (Exception ex)
        {
            Dispatcher.BeginInvoke(new Action(() => TxtStatus.Text = "处理下载失败：" + ex.Message));
        }
    }

    private async void PromptInstallDownloaded(string path)
    {
        var name = Path.GetFileName(path);
        TxtStatus.Text = "下载完成：" + name;
        if (!File.Exists(path)) return;
        var r = MessageBox.Show($"下载完成：{name}\n\n要现在安装到游戏里吗？", "安装下载的模组",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;
        await InstallFileAsync(path);
    }

    private async Task InstallFileAsync(string path)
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
            var result = await Task.Run(() => new ModInstaller(inst, mgr.Store).Install(path));
            var lines = new List<string>();
            lines.AddRange(result.Items.Select(i => "✓ " + i.Name + (!string.IsNullOrEmpty(i.Version) ? " " + i.Version : "")));
            lines.AddRange(result.Warnings.Select(w => "! " + w));
            lines.AddRange(result.Messages);
            if (lines.Count == 0) lines.Add(result.Summary);
            MessageBox.Show(string.Join("\n", lines), "安装模组", MessageBoxButton.OK, MessageBoxImage.Information);
            LauncherState.NotifyDataChanged();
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
            await InstallFileAsync(target);
        }
        catch (Exception ex)
        {
            MessageBox.Show("下载失败：" + ex.Message, "GitHub 下载", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { BarNexus.Visibility = Visibility.Collapsed; }
    }
}
