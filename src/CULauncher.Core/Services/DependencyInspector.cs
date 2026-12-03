using System.Text.RegularExpressions;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

public enum DepIssueKind
{
    /// <summary>没有任何已装模组提供这个 GUID。</summary>
    Missing,
    /// <summary>提供者装着，但是被禁用了。</summary>
    ProviderDisabled,
    /// <summary>提供者版本低于要求的下限。</summary>
    VersionLow,
    /// <summary>元数据没写，但 BepInEx 日志里报了这个名字找不到。</summary>
    LogHint,
}

public sealed class DepIssue
{
    public string ModName { get; set; } = "";
    public string ModRelPath { get; set; } = "";
    public bool ModEnabled { get; set; } = true;
    public string Guid { get; set; } = "";
    public string? MinVersion { get; set; }
    public bool Soft { get; set; }
    public DepIssueKind Kind { get; set; }

    public string? ProviderRelPath { get; set; }
    public string? ProviderName { get; set; }
    public string? ProviderVersion { get; set; }

    /// <summary>由 GUID 推出来的可读名字，用来去 Nexus 搜。</summary>
    public string SuggestedName { get; set; } = "";

    public string KindText => Kind switch
    {
        DepIssueKind.ProviderDisabled => "前置被禁用",
        DepIssueKind.VersionLow => "前置版本过低",
        DepIssueKind.LogHint => "日志里报缺失",
        _ => Soft ? "可选依赖缺失" : "缺少前置",
    };

    public string Detail => Kind switch
    {
        DepIssueKind.ProviderDisabled => $"「{ProviderName}」装着但没启用（{ProviderVersion}）",
        DepIssueKind.VersionLow => $"「{ProviderName}」是 {ProviderVersion}，需要 ≥ {MinVersion}",
        DepIssueKind.LogHint => $"BepInEx 日志：{LogLine}（也可能只是游戏本体类型变了）",
        _ => MinVersion is null ? "找不到提供这个 GUID 的模组" : $"找不到，且需要 ≥ {MinVersion}",
    };

    /// <summary>日志线索用的原始行。</summary>
    public string? LogLine { get; set; }
}

public sealed class DepReport
{
    public List<DepIssue> Issues { get; } = new();
    public int ScannedMods { get; set; }
    public int ModsWithDeps { get; set; }
    public int HardMissing => Issues.Count(i => !i.Soft && i.Kind is DepIssueKind.Missing or DepIssueKind.VersionLow);
    public int LogHints => Issues.Count(i => i.Kind == DepIssueKind.LogHint);
    public int FixableByEnable => Issues.Count(i => i.Kind == DepIssueKind.ProviderDisabled && i.ModEnabled);
    public bool Clean => Issues.Count == 0;
}

/// <summary>依赖体检：把「谁缺谁、缺的那个是不是只是被关掉了」算清楚。</summary>
public static class DependencyInspector
{
    public static DepReport Inspect(GameInstance instance, ModStateStore store)
    {
        var report = new DepReport();
        var scan = ModScanner.Scan(instance, store);
        report.ScannedMods = scan.Mods.Count;

        var byGuid = new Dictionary<string, ModEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in scan.Mods)
        {
            if (string.IsNullOrWhiteSpace(mod.PluginGuid)) continue;
            // 同名 GUID 优先记「已启用」的那个
            if (!byGuid.TryGetValue(mod.PluginGuid!, out var prev) || (!prev.Enabled && mod.Enabled))
                byGuid[mod.PluginGuid!] = mod;
        }

        foreach (var mod in scan.Mods)
        {
            if (mod.Dependencies.Count == 0) continue;
            report.ModsWithDeps++;
            foreach (var dep in mod.Dependencies)
            {
                if (string.IsNullOrWhiteSpace(dep.Guid)) continue;
                if (byGuid.TryGetValue(dep.Guid, out var provider) && provider.Enabled &&
                    (dep.MinVersion is null || !VersionCompare.IsNewer(dep.MinVersion, provider.Version ?? provider.AssemblyVersion)))
                    continue; // 已满足

                var issue = new DepIssue
                {
                    ModName = mod.DisplayName,
                    ModRelPath = mod.RelPath,
                    ModEnabled = mod.Enabled,
                    Guid = dep.Guid,
                    MinVersion = dep.MinVersion,
                    Soft = dep.Soft,
                    SuggestedName = SuggestName(dep.Guid),
                };

                if (provider is null)
                {
                    issue.Kind = DepIssueKind.Missing;
                }
                else if (!provider.Enabled)
                {
                    issue.Kind = DepIssueKind.ProviderDisabled;
                    issue.ProviderRelPath = provider.RelPath;
                    issue.ProviderName = provider.DisplayName;
                    issue.ProviderVersion = provider.Version ?? provider.AssemblyVersion ?? "未知版本";
                }
                else
                {
                    issue.Kind = DepIssueKind.VersionLow;
                    issue.ProviderRelPath = provider.RelPath;
                    issue.ProviderName = provider.DisplayName;
                    issue.ProviderVersion = provider.Version ?? provider.AssemblyVersion ?? "未知版本";
                }

                report.Issues.Add(issue);
            }
        }

        AddLogHints(report, scan.Mods, instance.LogFile);

        report.Issues.Sort((a, b) =>
        {
            var k = a.Kind.CompareTo(b.Kind);
            return k != 0 ? k : string.Compare(a.ModName, b.ModName, StringComparison.OrdinalIgnoreCase);
        });
        return report;
    }

    /// <summary>
    /// 很多模组不写 BepInDependency，只在日志里喊一句「CUCoreLib not found yet」。
    /// 这里把这类行捞出来当线索（标注「日志里报缺失」，不当作确定的依赖）。
    /// </summary>
    private static void AddLogHints(DepReport report, List<ModEntry> mods, string? logPath)
    {
        if (string.IsNullOrWhiteSpace(logPath) || !File.Exists(logPath)) return;

        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mods)
        {
            if (!string.IsNullOrWhiteSpace(m.DisplayName)) known.Add(Norm(m.DisplayName));
            if (!string.IsNullOrWhiteSpace(m.PluginName)) known.Add(Norm(m.PluginName));
            if (!string.IsNullOrWhiteSpace(m.PluginGuid))
            {
                known.Add(Norm(m.PluginGuid));
                foreach (var seg in m.PluginGuid.Split('.', StringSplitOptions.RemoveEmptyEntries))
                    known.Add(Norm(seg));
            }
        }
        foreach (var issue in report.Issues) known.Add(Norm(issue.Guid));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<DepIssue>();
        try
        {
            using var reader = new StreamReader(logPath, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string? line;
            while ((line = reader.ReadLine()) is not null && found.Count < 12)
            {
                if (line.Contains("not found yet", StringComparison.OrdinalIgnoreCase))
                {
                    var m = Regex.Match(line, @"(?<n>[A-Za-z][A-Za-z0-9_]{2,})\s+not found yet", RegexOptions.IgnoreCase);
                    if (!m.Success) continue;
                    AddHint(found, seen, known, m.Groups["n"].Value, line);
                }

            }
        }
        catch { return; }

        report.Issues.AddRange(found);
    }

    private static void AddHint(List<DepIssue> found, HashSet<string> seen, HashSet<string> known, string name, string line)
    {
        if (name.Length < 4) return;
        var norm = Norm(name);
        if (known.Contains(norm)) return;   // 已经装着，不算缺
        if (!seen.Add(norm)) return;        // 去重

        found.Add(new DepIssue
        {
            Kind = DepIssueKind.LogHint,
            ModName = "游戏日志",
            Guid = name,
            SuggestedName = name,
            LogLine = Trim(line, 160),
        });
    }

    private static string Trim(string s, int max)
    {
        var t = Regex.Replace(s, @"^\[[^\]]*\]\s*", "");
        return t.Length <= max ? t : t[..max] + "…";
    }

    private static string Norm(string s) =>
        new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>把 <c>com.foo.krokmpchinesesupplement</c> 变成 <c>Krokmp Chinese Supplement</c>，用作搜索词。</summary>
    public static string SuggestName(string guid)
    {
        if (string.IsNullOrWhiteSpace(guid)) return "";
        var tail = guid.Split('.', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? guid;
        tail = Regex.Replace(tail, "([a-z0-9])([A-Z])", "$1 $2");
        tail = tail.Replace('_', ' ').Replace('-', ' ').Trim();
        if (tail.Length <= 3 || tail.All(char.IsDigit)) return guid;
        return string.Join(' ', tail.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }
}
