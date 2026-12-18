using System.Text.Json;
using System.Text.Json.Serialization;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

public sealed class ModRecord
{
    public ModSource? Source { get; set; }
    public DateTime? InstalledAt { get; set; }
    public string? InstalledHash { get; set; }
    public string? InstalledVersion { get; set; }
    public string? DisplayName { get; set; }
    public string? Note { get; set; }
    /// <summary>用户手动设定的版本号（覆盖 DLL 里读到的版本）。空 = 按 DLL 读取。</summary>
    public string? ManualVersion { get; set; }
    /// <summary>设定手动版本时主 DLL 的哈希；之后 DLL 被换掉（本地覆盖更新）就认为手动值失效，自动回到按 DLL 读版本。</summary>
    public string? ManualVersionHash { get; set; }
}

public sealed class InstanceState
{
    public string GameRoot { get; set; } = "";
    public Dictionary<string, ModRecord> Records { get; set; } = new();
    public Dictionary<string, List<string>> Profiles { get; set; } = new();
    public string? ActiveProfile { get; set; }
    public bool AutoBackupBeforeLaunch { get; set; } = true;
    public string DisabledMode { get; set; } = "move";
}

/// <summary>每个游戏实例一份状态文件：安装来源、档案、偏好。放在启动器自己的 data 目录，不污染游戏。</summary>
public sealed class ModStateStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public GameInstance Instance { get; }
    public InstanceState State { get; private set; }
    private readonly string _path;

    public ModStateStore(GameInstance instance)
    {
        Instance = instance;
        _path = AppPaths.InstanceStateFile(instance);
        State = Load();
    }

    private InstanceState Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var st = JsonSerializer.Deserialize<InstanceState>(File.ReadAllText(_path), JsonOpts);
                if (st is not null)
                {
                    st.Records = new Dictionary<string, ModRecord>(st.Records, StringComparer.OrdinalIgnoreCase);
                    st.Profiles = new Dictionary<string, List<string>>(st.Profiles, StringComparer.OrdinalIgnoreCase);
                    return st;
                }
            }
        }
        catch { /* 状态文件损坏时重建，不影响游戏 */ }
        return new InstanceState { GameRoot = Instance.Root };
    }

    private readonly object _saveLock = new();

    public void Save()
    {
        // 扫描（后台线程）和界面操作可能同时改记录，存盘串行化，避免两个线程抢同一个 .tmp
        lock (_saveLock)
        {
            AppPaths.Ensure();
            State.GameRoot = Instance.Root;
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(State, JsonOpts));
            File.Copy(tmp, _path, true);
            File.Delete(tmp);
        }
    }

    public ModRecord? GetRecord(string rel) =>
        State.Records.TryGetValue(rel, out var r) ? r : null;

    public void SetRecord(string rel, ModRecord rec)
    {
        State.Records[rel] = rec;
    }

    public void RemoveRecord(string rel)
    {
        State.Records.Remove(rel);
    }

    public void RenameRecord(string oldRel, string newRel)
    {
        if (State.Records.Remove(oldRel, out var r)) State.Records[newRel] = r;
        foreach (var (_, list) in State.Profiles)
        {
            for (var i = 0; i < list.Count; i++)
                if (string.Equals(list[i], oldRel, StringComparison.OrdinalIgnoreCase)) list[i] = newRel;
        }
    }

    public void SaveProfile(string name, IEnumerable<string> enabledRelPaths)
    {
        State.Profiles[name] = enabledRelPaths.ToList();
        Save();
    }

    public bool DeleteProfile(string name)
    {
        var ok = State.Profiles.Remove(name);
        if (ok) Save();
        return ok;
    }
}
