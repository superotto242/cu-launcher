using System.Text.Json;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

/// <summary>启动器自己的全局设置（不含游戏实例状态）。</summary>
public sealed class LauncherSettings
{
    public string? NexusApiKey { get; set; }
    public string? GitHubToken { get; set; }
    public bool CheckUpdatesOnStartup { get; set; } = true;
    public bool AutoBackupBeforeLaunch { get; set; } = true;
    public bool ConfirmBeforeUninstall { get; set; } = true;
    public bool AutoEnableNewMods { get; set; } = true;
    public bool ShowDisabledInList { get; set; } = true;
    /// <summary>用 steam://rungameid/&lt;appid&gt; 启动游戏，让 Steam 记录时长/成就。</summary>
    public bool LaunchViaSteam { get; set; }
    /// <summary>最小化时缩到系统托盘，而不是留在任务栏。</summary>
    public bool MinimizeToTray { get; set; } = true;
    /// <summary>在线模组列表默认把英文名/简介翻成中文。</summary>
    public bool TranslateOnlineMods { get; set; } = true;
    public bool ShowNsfwMods { get; set; }
    public string Theme { get; set; } = "Dark";
    public string? LastInstanceId { get; set; }
    /// <summary>用户额外关注的 GitHub 仓库（owner/repo），用于"更新检测"和"仓库"页。</summary>
    public List<string> WatchedGitHubRepos { get; set; } = new();
    /// <summary>在线模组搜索框的历史关键词（最近的在前，最多 8 条）。</summary>
    public List<string> SearchHistory { get; set; } = new();
    /// <summary>在线列表只看收藏。</summary>
    public bool ShowFavoritesOnly { get; set; }
    /// <summary>在线列表紧凑行高（48px）；关掉是舒适模式（66px）。</summary>
    public bool CompactRows { get; set; }
    public int CacheMinutes { get; set; } = 30;

    /// <summary>记一条搜索历史（去重、最近优先、最多 8 条）。</summary>
    public void PushSearchHistory(string? keyword)
    {
        var kw = keyword?.Trim();
        if (string.IsNullOrWhiteSpace(kw)) return;
        SearchHistory.RemoveAll(x => string.Equals(x, kw, StringComparison.OrdinalIgnoreCase));
        SearchHistory.Insert(0, kw);
        if (SearchHistory.Count > 8) SearchHistory.RemoveRange(8, SearchHistory.Count - 8);
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private static LauncherSettings? _current;

    public static LauncherSettings Current
    {
        get
        {
            if (_current is not null) return _current;
            AppPaths.Ensure();
            try
            {
                if (File.Exists(AppPaths.SettingsFile))
                {
                    var s = JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(AppPaths.SettingsFile), JsonOpts);
                    if (s is not null) { _current = s; return s; }
                }
            }
            catch { }
            _current = new LauncherSettings();
            return _current;
        }
        set => _current = value;
    }

    public void Save()
    {
        AppPaths.Ensure();
        File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(this, JsonOpts));
    }
}

/// <summary>instances.json：所有被管理的游戏实例。</summary>
public sealed class InstanceRegistry
{
    public sealed class RegistryFile
    {
        public List<GameInstance> Instances { get; set; } = new();
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public List<GameInstance> Instances { get; } = new();

    public static InstanceRegistry Load()
    {
        var reg = new InstanceRegistry();
        AppPaths.Ensure();
        try
        {
            if (System.IO.File.Exists(AppPaths.InstancesFile))
            {
                var f = JsonSerializer.Deserialize<RegistryFile>(System.IO.File.ReadAllText(AppPaths.InstancesFile), JsonOpts);
                if (f?.Instances is not null)
                {
                    foreach (var i in f.Instances.Where(i => !string.IsNullOrWhiteSpace(i.Root)))
                    {
                        if (string.IsNullOrEmpty(i.Id)) i.Id = AppPaths.MakeId(i.Root);
                        reg.Instances.Add(i);
                    }
                }
            }
        }
        catch { }
        return reg;
    }

    public void Save()
    {
        AppPaths.Ensure();
        System.IO.File.WriteAllText(AppPaths.InstancesFile, JsonSerializer.Serialize(new RegistryFile { Instances = Instances }, JsonOpts));
    }

    public GameInstance? Get(string id) => Instances.FirstOrDefault(i => i.Id == id);

    /// <summary>添加实例；同一路径不会重复添加，返回既有条目。</summary>
    public GameInstance Add(string root, string? name = null, bool fromSteam = false)
    {
        var full = Path.GetFullPath(root).TrimEnd('\\', '/');
        var id = AppPaths.MakeId(full);
        var exist = Instances.FirstOrDefault(i => i.Id == id);
        if (exist is not null) return exist;

        var inst = new GameInstance
        {
            Id = id,
            Name = name ?? Path.GetFileName(full),
            Root = full,
            FromSteam = fromSteam
        };
        Instances.Add(inst);
        Save();
        return inst;
    }

    public bool Remove(string id)
    {
        var inst = Get(id);
        if (inst is null) return false;
        Instances.Remove(inst);
        Save();
        return true;
    }

    /// <summary>自动探测：扫所有 Steam 库里的本体与 Demo，已经有条目就跳过。</summary>
    public List<GameInstance> DetectAndMerge(bool includeDemo = true)
    {
        var found = Services.SteamLocator.DetectInstances();
        var added = new List<GameInstance>();
        foreach (var inst in found)
        {
            if (!includeDemo && inst.IsDemo) continue;
            var full = Path.GetFullPath(inst.Root).TrimEnd('\\', '/');
            var id = AppPaths.MakeId(full);
            if (Instances.Any(i => i.Id == id)) continue;
            inst.Id = id;
            inst.FromSteam = true;
            Instances.Add(inst);
            added.Add(inst);
        }
        if (added.Count > 0) Save();
        return added;
    }
}
