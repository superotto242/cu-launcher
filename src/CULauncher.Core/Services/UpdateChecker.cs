using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

public sealed class UpdateInfo
{
    public string RelPath { get; set; } = "";
    public string Name { get; set; } = "";
    public string? CurrentVersion { get; set; }
    public string? LatestVersion { get; set; }
    public string? PageUrl { get; set; }
    public string? DirectDownloadUrl { get; set; }
    public string? AssetName { get; set; }
    public string? Note { get; set; }
    public bool IsNewer { get; set; }
    public bool CheckFailed { get; set; }
}

public sealed class UpdateCheckResult
{
    public List<UpdateInfo> Updates { get; } = new();
    public List<UpdateInfo> All { get; } = new();
    public int Failed => All.Count(a => a.CheckFailed);
    public int Newer => Updates.Count;
    public DateTime CheckedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// 更新检测：Nexus 走 mods/{id}.json 的 version 字段，GitHub 走 releases/latest 的 tag。
/// 版本比较是"宽松版号比较"：忽略 v 前缀、忽略后缀 beta/rc 标记，1.2.10 &gt; 1.2.9。
/// </summary>
public sealed class UpdateChecker
{
    private readonly NexusClient? _nexus;
    private readonly GitHubClient _github;

    public UpdateChecker(NexusClient? nexus, GitHubClient github)
    {
        _nexus = nexus;
        _github = github;
    }

    public async Task<UpdateCheckResult> CheckAsync(IEnumerable<ModEntry> mods, IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var result = new UpdateCheckResult();
        foreach (var mod in mods)
        {
            ct.ThrowIfCancellationRequested();
            if (mod.Source is null) continue;
            progress?.Report("检查 " + mod.DisplayName + " …");

            UpdateInfo info;
            try
            {
                info = mod.Source.Type switch
                {
                    ModSourceType.Nexus when mod.Source.NexusModId is not null => await CheckNexusAsync(mod, ct),
                    ModSourceType.GitHub when !string.IsNullOrWhiteSpace(mod.Source.GitHubRepo) => await CheckGitHubAsync(mod, ct),
                    _ => new UpdateInfo { Note = "没有可用的更新源" }
                };
            }
            catch (Exception ex)
            {
                info = new UpdateInfo { CheckFailed = true, Note = ex.Message };
            }
            info.RelPath = mod.RelPath;
            info.Name = mod.DisplayName;
            info.CurrentVersion ??= mod.Version ?? mod.AssemblyVersion;
            result.All.Add(info);
            if (info.IsNewer) result.Updates.Add(info);
        }
        return result;
    }

    /// <summary>尽力给出这个模组的来源页面（Nexus 模组页 / GitHub 仓库页 / 记录里的 URL）。</summary>
    private static string? ModPageUrl(ModEntry mod)
    {
        var s = mod.Source;
        if (s is null) return null;
        if (!string.IsNullOrWhiteSpace(s.Url)) return s.Url;
        if (s.Type == ModSourceType.Nexus && s.NexusModId is not null)
            return $"https://www.nexusmods.com/{NexusClient.GameDomain}/mods/{s.NexusModId}";
        if (s.Type == ModSourceType.GitHub && !string.IsNullOrWhiteSpace(s.GitHubRepo))
            return $"https://github.com/{s.GitHubRepo}";
        return null;
    }

    private async Task<UpdateInfo> CheckNexusAsync(ModEntry mod, CancellationToken ct)
    {
        if (_nexus is null || !_nexus.HasKey)
            return new UpdateInfo { Note = "未配置 Nexus API Key，跳过", PageUrl = ModPageUrl(mod) };
        var online = await _nexus.GetModAsync(mod.Source!.NexusModId!.Value.ToString(), ct);
        if (online is null) return new UpdateInfo { CheckFailed = true, Note = "Nexus 上没有这个模组" };
        var cur = mod.Version ?? mod.AssemblyVersion;
        return new UpdateInfo
        {
            LatestVersion = online.Version,
            PageUrl = online.PageUrl,
            Note = online.Summary,
            IsNewer = VersionCompare.IsNewer(online.Version, cur)
        };
    }

    private async Task<UpdateInfo> CheckGitHubAsync(ModEntry mod, CancellationToken ct)
    {
        var p = GitHubClient.ParseSlug(mod.Source!.GitHubRepo);
        if (p is null) return new UpdateInfo { CheckFailed = true, Note = "GitHub 仓库地址格式不对" };
        var rel = await _github.GetLatestReleaseAsync(p.Value.owner, p.Value.repo, ct);
        if (rel is null) return new UpdateInfo { Note = "该仓库没有 Release（可能只发源码）", CheckFailed = false };
        var cur = mod.Version ?? mod.AssemblyVersion;
        var asset = rel.BestAsset;
        return new UpdateInfo
        {
            LatestVersion = rel.Version,
            PageUrl = rel.Url,
            DirectDownloadUrl = asset?.Url,
            AssetName = asset?.Name,
            Note = string.IsNullOrWhiteSpace(rel.Name) ? null : rel.Name,
            IsNewer = VersionCompare.IsNewer(rel.Version, cur)
        };
    }
}

/// <summary>宽松版本比较：支持 1.2.3 / 1.2.3.4 / v1.2.3 / 1.2.3-beta.1。</summary>
public static class VersionCompare
{
    public static bool IsNewer(string? latest, string? current)
    {
        if (string.IsNullOrWhiteSpace(latest)) return false;
        if (string.IsNullOrWhiteSpace(current)) return true;
        var a = Parse(latest);
        var b = Parse(current);
        int n = Math.Max(a.Count, b.Count);
        for (int i = 0; i < n; i++)
        {
            var x = i < a.Count ? a[i] : 0;
            var y = i < b.Count ? b[i] : 0;
            if (x != y) return x > y;
        }
        return false;
    }

    private static List<int> Parse(string v)
    {
        var s = v.Trim().TrimStart('v', 'V');
        var cut = s.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut > 0) s = s[..cut];
        var parts = s.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var list = new List<int>();
        foreach (var p in parts)
        {
            var digits = new string(p.TakeWhile(char.IsDigit).ToArray());
            if (digits.Length == 0) break;
            list.Add(int.TryParse(digits, out var n) ? n : 0);
        }
        return list;
    }
}
