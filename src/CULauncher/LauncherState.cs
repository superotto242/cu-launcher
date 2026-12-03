using CULauncher.Core;
using CULauncher.Core.Models;
using CULauncher.Core.Services;

namespace CULauncher;

/// <summary>WPF 侧的全局状态（注册表 / 当前实例 / 门面）。</summary>
public static class LauncherState
{
    public static InstanceRegistry Registry { get; private set; } = InstanceRegistry.Load();
    public static LauncherSettings Settings => LauncherSettings.Current;

    public static GameInstance? Instance { get; private set; }
    public static ModManager? Manager { get; private set; }

    public static event Action? InstanceChanged;
    public static event Action? DataChanged;

    public static void Init()
    {
        Registry = InstanceRegistry.Load();

        // 用户批准：只纳管本体（Demo 只作只读样本，不自动收录）
        Registry.DetectAndMerge(includeDemo: false);

        var last = Settings.LastInstanceId is null ? null : Registry.Get(Settings.LastInstanceId);
        var pick = last ?? Registry.Instances.FirstOrDefault(i => !i.IsDemo) ?? Registry.Instances.FirstOrDefault();
        if (pick is not null) SetInstance(pick);
    }

    public static void SetInstance(GameInstance? inst)
    {
        Instance = inst;
        Manager = inst is null ? null : new ModManager(inst);
        if (inst is not null)
        {
            Settings.LastInstanceId = inst.Id;
            Settings.Save();
        }
        InstanceChanged?.Invoke();
    }

    public static GameInstance AddInstance(string root)
    {
        var inst = Registry.Add(root);
        SetInstance(inst);
        return inst;
    }

    public static void NotifyDataChanged() => DataChanged?.Invoke();

    /// <summary>模组仓库页注册进来的「在内置浏览器打开」入口（它没加载过就用系统浏览器兜底）。</summary>
    public static Action<string>? BrowserHost { get; set; }

    /// <summary>MainWindow 注册进来的「切到某页」入口。</summary>
    public static Action<Type>? ShowPageHost { get; set; }

    public static void OpenInBrowser(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (BrowserHost is { } host)
        {
            host(url);
            return;
        }

        // 模组仓库页还没实例化：先切过去，等它 Loaded 注册好 BrowserHost 再导航
        ShowPageHost?.Invoke(typeof(CULauncher.Views.RepositoryView));
        var app = System.Windows.Application.Current;
        if (app is null) { ModManager.OpenUrl(url); return; }
        app.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (BrowserHost is { } h2) h2(url);
            else ModManager.OpenUrl(url);
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    public static NexusClient? CreateNexus() =>
        string.IsNullOrWhiteSpace(Settings.NexusApiKey) ? null : new NexusClient(Settings.NexusApiKey);

    public static GitHubClient CreateGitHub() => new(Settings.GitHubToken);
}
