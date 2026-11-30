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

    public static NexusClient? CreateNexus() =>
        string.IsNullOrWhiteSpace(Settings.NexusApiKey) ? null : new NexusClient(Settings.NexusApiKey);

    public static GitHubClient CreateGitHub() => new(Settings.GitHubToken);
}
