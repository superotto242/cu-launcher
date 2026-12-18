using System.Text;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

/// <summary>本地某个已安装模组的关键信息（给"在线列表标已安装"用）。</summary>
public sealed class InstalledInfo
{
    public string RelPath { get; init; } = "";
    public string? Name { get; init; }
    public string? Version { get; init; }
    public string? Guid { get; init; }
    public string? NexusModId { get; init; }
    public string? GitHubRepo { get; init; }
    public bool Enabled { get; init; }
}

/// <summary>一次匹配的结果：Exact=能确认同一个模组；否则只是名字像。</summary>
public sealed class LocalMatch
{
    public InstalledInfo? Info { get; init; }
    public bool Exact { get; init; }
    public bool HasUpdate { get; init; }
    public string? LatestVersion { get; init; }
}

/// <summary>
/// 本地已装模组的索引。用来把「在线列表里的模组」对上「本地装了什么」。
/// 匹配优先级：Nexus mod id（最可靠）→ 插件 GUID → 归一化名称（只当提示）。
/// </summary>
public sealed class LocalIndex
{
    private readonly Dictionary<string, InstalledInfo> _byNexus = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, InstalledInfo> _byGuid = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, InstalledInfo> _byName = new(StringComparer.OrdinalIgnoreCase);

    public List<InstalledInfo> All { get; } = new();

    public int Count => All.Count;

    public static LocalIndex Empty => new();

    public static LocalIndex Build(GameInstance instance, ModStateStore store)
    {
        var index = new LocalIndex();
        ModScanResult scan;
        try { scan = ModScanner.Scan(instance, store); }
        catch { return index; }

        foreach (var mod in scan.Mods)
        {
            var rec = store.GetRecord(mod.RelPath);
            var info = new InstalledInfo
            {
                RelPath = mod.RelPath,
                Name = string.IsNullOrWhiteSpace(mod.DisplayName) ? mod.RelPath : mod.DisplayName,
                Version = string.IsNullOrWhiteSpace(mod.DisplayVersion) ? rec?.InstalledVersion : mod.DisplayVersion,
                Guid = mod.PluginGuid,
                NexusModId = rec?.Source?.NexusModId?.ToString(),
                GitHubRepo = rec?.Source?.GitHubRepo,
                Enabled = mod.Enabled,
            };
            index.All.Add(info);
            if (!string.IsNullOrWhiteSpace(info.NexusModId)) index._byNexus[info.NexusModId!] = info;
            if (!string.IsNullOrWhiteSpace(info.Guid)) index._byGuid[info.Guid!] = info;
            var nk = Normalize(info.Name);
            if (nk.Length > 0) index._byName.TryAdd(nk, info);
        }
        return index;
    }

    public InstalledInfo? ByNexusId(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : (_byNexus.TryGetValue(id, out var v) ? v : null);

    public InstalledInfo? ByGuid(string? guid) =>
        string.IsNullOrWhiteSpace(guid) ? null : (_byGuid.TryGetValue(guid, out var v) ? v : null);

    public InstalledInfo? ByName(string? name)
    {
        var key = Normalize(name);
        return key.Length == 0 ? null : (_byName.TryGetValue(key, out var v) ? v : null);
    }

    /// <summary>在线条目 → 本地条目。Exact=false 表示只是名字对得上，别据此改按钮。</summary>
    public LocalMatch Match(OnlineMod mod)
    {
        if (mod.NexusModId is { } id && ByNexusId(id) is { } byId)
            return Make(byId, exact: true, mod.Version);

        if (!string.IsNullOrWhiteSpace(mod.GitHubRepo) && All.FirstOrDefault(i =>
                string.Equals(i.GitHubRepo, mod.GitHubRepo, StringComparison.OrdinalIgnoreCase)) is { } byRepo)
            return Make(byRepo, exact: true, mod.Version);

        // 名字是最弱的一档：容易误报，所以只给「可能已安装」的提示
        if (ByName(mod.Name) is { } byName)
            return Make(byName, exact: false, mod.Version);

        return new LocalMatch();
    }

    private static LocalMatch Make(InstalledInfo info, bool exact, string? onlineVersion) => new()
    {
        Info = info,
        Exact = exact,
        HasUpdate = IsNewer(onlineVersion, info.Version),
        LatestVersion = onlineVersion,
    };

    /// <summary>把名字归一化（去掉空格标点、全小写），用来做容错比较。</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>版本比较（宽松）：返回 true 表示 latest 比 current 新。</summary>
    public static bool IsNewer(string? latest, string? current) => VersionCompare.IsNewer(latest, current);
}
