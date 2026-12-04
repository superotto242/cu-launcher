using System.Text.RegularExpressions;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

public sealed class BindCandidate
{
    public long ModId { get; set; }
    public string Name { get; set; } = "";
    public string? Author { get; set; }
    public string? Version { get; set; }
    public long? Downloads { get; set; }
    public string? ImageUrl { get; set; }
    public double Score { get; set; }
    public string Reason { get; set; } = "";

    public string PageUrl => $"https://www.nexusmods.com/{NexusGqlClient.GameDomain}/mods/{ModId}";
    public string ScoreText => Score >= 90 ? "很可能" : Score >= 65 ? "可能" : "存疑";
    public string InfoText => $"{Author ?? "?"}　·　v{Version ?? "?"}" +
                              (Downloads is > 0 ? $"　·　↓ {Downloads:N0}" : "");
}

/// <summary>把本地模组和 Nexus 上的条目对上号（用于更新检测、收藏、详情）。</summary>
public static class ModBinder
{
    /// <summary>用本地模组的名字 / GUID 尾段 / 作者去 Nexus 找候选，按相似度排序。</summary>
    public static async Task<List<BindCandidate>> SuggestAsync(
        string? apiKey, ModEntry mod, CancellationToken ct = default)
    {
        var result = new List<BindCandidate>();
        if (string.IsNullOrWhiteSpace(apiKey)) return result;

        var client = new NexusGqlClient(apiKey);
        var queries = new List<string>();
        var clean = StripNoise(mod.DisplayName);
        if (!string.IsNullOrWhiteSpace(clean)) queries.Add(clean);

        var tail = GuidTail(mod.PluginGuid);
        if (!string.IsNullOrWhiteSpace(tail) && !queries.Contains(tail, StringComparer.OrdinalIgnoreCase))
            queries.Add(tail);

        if (!string.IsNullOrWhiteSpace(mod.Author) && mod.Author!.Length >= 3)
            queries.Add(mod.Author!);

        var seen = new HashSet<long>();
        foreach (var q in queries.Take(3))
        {
            try
            {
                var page = await client.GetModsAsync(q, ModSort.Downloads, ModWindow.All, true, 0, 12, null, ct);
                foreach (var om in page.Mods)
                {
                    if (!long.TryParse(om.NexusModId, out var id) || !seen.Add(id)) continue;
                    var score = Score(mod, om, q);
                    result.Add(new BindCandidate
                    {
                        ModId = id,
                        Name = om.Name,
                        Author = om.Author,
                        Version = om.Version,
                        Downloads = om.Downloads,
                        ImageUrl = om.ImageUrl,
                        Score = score,
                        Reason = BuildReason(mod, om, score)
                    });
                }
            }
            catch { /* 单个关键词失败不影响其它 */ }
        }

        return result.OrderByDescending(c => c.Score).ThenByDescending(c => c.Downloads).Take(15).ToList();
    }

    private static double Score(ModEntry mod, OnlineMod om, string query)
    {
        var a = Norm(mod.DisplayName);
        var b = Norm(om.Name);
        double score = 0;

        if (a.Length > 0 && a == b) score += 70;
        else if (a.Length > 3 && b.Contains(a, StringComparison.Ordinal)) score += 55;
        else if (b.Length > 3 && a.Contains(b, StringComparison.Ordinal)) score += 45;
        else
        {
            var ta = Tokens(mod.DisplayName);
            var tb = Tokens(om.Name);
            var inter = ta.Intersect(tb).Count();
            var union = ta.Union(tb).Count();
            if (union > 0) score += 40.0 * inter / union;
        }

        if (!string.IsNullOrWhiteSpace(mod.Author) && !string.IsNullOrWhiteSpace(om.Author) &&
            string.Equals(mod.Author!.Trim(), om.Author!.Trim(), StringComparison.OrdinalIgnoreCase))
            score += 25;

        var tail = Norm(GuidTail(mod.PluginGuid));
        if (tail.Length >= 4 && Norm(om.Name).Contains(tail, StringComparison.Ordinal))
            score += 15;

        if (Norm(om.Name).Contains(Norm(query), StringComparison.Ordinal) && Norm(query).Length >= 4)
            score += 5;

        if (om.Downloads is > 5000) score += 3;

        return Math.Round(Math.Min(score, 100), 1);
    }

    private static string BuildReason(ModEntry mod, OnlineMod om, double score)
    {
        var bits = new List<string>();
        if (Norm(mod.DisplayName) == Norm(om.Name)) bits.Add("名字完全一致");
        else if (score >= 40) bits.Add("名字相近");
        if (!string.IsNullOrWhiteSpace(mod.Author) &&
            string.Equals(mod.Author!.Trim(), om.Author?.Trim(), StringComparison.OrdinalIgnoreCase))
            bits.Add("作者一致");
        if (!string.IsNullOrWhiteSpace(mod.Version) && !string.IsNullOrWhiteSpace(om.Version))
            bits.Add($"版本 本地 {mod.Version} / 线上 {om.Version}");
        return bits.Count == 0 ? "靠关键词命中" : string.Join("，", bits);
    }

    private static string StripNoise(string s) =>
        Regex.Replace(s, @"\s*[\(\[（【].*?[\)\]）】]\s*", " ")
             .Replace("v1", " ", StringComparison.OrdinalIgnoreCase).Trim();

    private static string? GuidTail(string? guid)
    {
        if (string.IsNullOrWhiteSpace(guid)) return null;
        var parts = guid.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? null : parts[^1];
    }

    private static readonly Regex NonWord = new(@"[^a-z0-9]+", RegexOptions.Compiled);

    private static string Norm(string? s) => string.IsNullOrWhiteSpace(s)
        ? ""
        : NonWord.Replace(s.ToLowerInvariant(), "");

    private static HashSet<string> Tokens(string? s)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(s)) return set;
        foreach (var t in Regex.Split(s.ToLowerInvariant(), @"[^a-z0-9]+"))
            if (t.Length >= 2) set.Add(t);
        return set;
    }
}
