using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

/// <summary>在线列表的排序方式（对应 Nexus GraphQL 的 ModsSort）。</summary>
public enum ModSort
{
    Downloads,
    Endorsements,
    Updated,
    Created,
    Name,
}

/// <summary>时间窗（按最后更新时间过滤，null = 不限）。</summary>
public enum ModWindow
{
    All = 0,
    Days7 = 7,
    Days30 = 30,
    Months6 = 180,
}

public sealed class ModPage
{
    public List<OnlineMod> Mods { get; } = new();
    public int TotalCount { get; set; }
    public int Offset { get; set; }
    public bool HasMore => Offset + Mods.Count < TotalCount;
}

/// <summary>
/// Nexus 的公开 GraphQL 接口（api.nexusmods.com/v2/graphql）。
/// 比 v1 REST 强得多：能按下载/点赞/更新时间排序、能翻页、能按关键词搜索、能按时间窗过滤。
/// 实测结论（2026-11）：
///   count 一次最多给 80 条；updatedAt 过滤要传「epoch 秒」的字符串；
///   关键词搜索走 nameStemmed + EQUALS（分词匹配），description 只接受 MATCHES。
/// </summary>
public sealed class NexusGqlClient : IDisposable
{
    public const string GameDomain = "scavprototype";
    public const string Endpoint = "https://api.nexusmods.com/v2/graphql";
    public const int MaxPageSize = 80;

    private const string Query = @"query($filter: ModsFilter, $sort: [ModsSort!], $offset: Int, $count: Int) {
  mods(filter: $filter, sort: $sort, offset: $offset, count: $count) {
    totalCount
    nodes {
      modId
      name
      version
      summary
      description
      downloads
      endorsements
      updatedAt
      author
      adultContent
      pictureUrl
    }
  }
}";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly string _apiKey;

    public NexusGqlClient(string? apiKey)
    {
        _apiKey = apiKey?.Trim() ?? "";
    }

    public bool HasKey => _apiKey.Length > 0;

    /// <summary>拉一页模组。query 为空表示浏览；非空时按关键词搜索（标题优先，标题无结果再看简介）。</summary>
    public async Task<ModPage> GetModsAsync(
        string? query,
        ModSort sort,
        ModWindow window,
        bool includeAdult,
        int offset = 0,
        int count = 26,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        string? author = null)
    {
        if (!HasKey) throw new NexusApiException(401, "没有配置 Nexus API Key。");
        count = Math.Clamp(count, 1, MaxPageSize);
        if (offset < 0) offset = 0;

        var kw = (query ?? "").Trim();
        var who = (author ?? "").Trim();
        var page = await RunAsync(kw, sort, window, includeAdult, offset, count, ct, author: who).ConfigureAwait(false);

        // 标题里没有，再去简介里找一次（只在第一页、且确实有关键词时）
        if (kw.Length > 0 && page.TotalCount == 0 && offset == 0)
        {
            progress?.Report("标题里没找到，正在搜索简介…");
            var body = await RunAsync(kw, sort, window, includeAdult, offset, count, ct, searchDescription: true, author: who)
                .ConfigureAwait(false);
            if (body.TotalCount > 0) return body;
        }
        return page;
    }

    private async Task<ModPage> RunAsync(
        string keyword,
        ModSort sort,
        ModWindow window,
        bool includeAdult,
        int offset,
        int count,
        CancellationToken ct,
        bool searchDescription = false,
        string? author = null)
    {
        var filters = new List<object>
        {
            new Dictionary<string, object?>
            {
                ["gameDomainName"] = new object[]
                {
                    new Dictionary<string, object?> { ["value"] = GameDomain, ["op"] = "EQUALS" },
                },
            },
        };
        if (!includeAdult)
            filters.Add(new Dictionary<string, object?>
            {
                ["adultContent"] = new object[]
                {
                    new Dictionary<string, object?> { ["value"] = false, ["op"] = "EQUALS" },
                },
            });
        if (window != ModWindow.All)
        {
            var since = DateTimeOffset.UtcNow.AddDays(-(int)window).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            filters.Add(new Dictionary<string, object?>
            {
                ["updatedAt"] = new object[]
                {
                    new Dictionary<string, object?> { ["value"] = since, ["op"] = "GTE" },
                },
            });
        }
        if (keyword.Length > 0)
        {
            var field = searchDescription ? "description" : "nameStemmed";
            var op = searchDescription ? "MATCHES" : "EQUALS";
            filters.Add(new Dictionary<string, object?>
            {
                [field] = new object[]
                {
                    new Dictionary<string, object?> { ["value"] = keyword, ["op"] = op },
                },
            });
        }

        // 作者筛选：实测 WILDCARD 是模糊匹配（"jimmy" 能同时命中 Jimmyking 和 Jimmyking9999999）
        if (!string.IsNullOrWhiteSpace(author))
        {
            filters.Add(new Dictionary<string, object?>
            {
                ["author"] = new object[]
                {
                    new Dictionary<string, object?> { ["value"] = author, ["op"] = "WILDCARD" },
                },
            });
        }

        var variables = new Dictionary<string, object?>
        {
            ["filter"] = new Dictionary<string, object?>
            {
                ["op"] = "AND",
                ["filter"] = filters,
            },
            ["sort"] = new object[] { SortLiteral(sort) },
            ["offset"] = offset,
            ["count"] = count,
        };
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["query"] = Query,
            ["variables"] = variables,
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("apikey", _apiKey);
        req.Headers.TryAddWithoutValidation("Application-Name", "CU Launcher");
        req.Headers.TryAddWithoutValidation("Application-Version", "1.2.0");

        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new NexusApiException((int)resp.StatusCode, Describe((int)resp.StatusCode));

        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array && errs.GetArrayLength() > 0)
        {
            var msg = errs[0].TryGetProperty("message", out var m) ? m.GetString() : "GraphQL 查询失败";
            throw new NexusApiException(400, "Nexus 查询失败：" + Trim(msg, 200));
        }
        if (!root.TryGetProperty("data", out var data) || !data.TryGetProperty("mods", out var mods))
            throw new NexusApiException(500, "Nexus 返回的数据格式不认识。");

        var page = new ModPage { Offset = offset };
        if (mods.TryGetProperty("totalCount", out var tc) && tc.TryGetInt32(out var total)) page.TotalCount = total;
        if (mods.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array)
        {
            foreach (var n in nodes.EnumerateArray())
            {
                var mod = Map(n);
                if (mod is not null) page.Mods.Add(mod);
            }
        }
        return page;
    }

    private const string QueryName = "CULauncherMods";

    private static object SortLiteral(ModSort sort)
    {
        var field = sort switch
        {
            ModSort.Endorsements => "endorsements",
            ModSort.Updated => "updatedAt",
            ModSort.Created => "createdAt",
            ModSort.Name => "name",
            _ => "downloads",
        };
        var direction = sort == ModSort.Name ? "ASC" : "DESC";
        return new Dictionary<string, object?>
        {
            [field] = new Dictionary<string, object?> { ["direction"] = direction },
        };
    }

    private static OnlineMod? Map(JsonElement n)
    {
        long modId = Long(n, "modId") ?? 0;
        if (modId <= 0) return null;
        var name = Str(n, "name");
        return new OnlineMod
        {
            Key = "nexus:" + modId.ToString(CultureInfo.InvariantCulture),
            SourceType = ModSourceType.Nexus,
            NexusModId = modId.ToString(CultureInfo.InvariantCulture),
            Name = string.IsNullOrWhiteSpace(name) ? "（未命名模组）" : name!,
            Summary = Str(n, "summary") ?? "",
            Description = Str(n, "description"),
            Author = Str(n, "author"),
            Version = Str(n, "version"),
            Downloads = Long(n, "downloads"),
            Endorsements = Long(n, "endorsements"),
            ImageUrl = Str(n, "pictureUrl"),
            PageUrl = "https://www.nexusmods.com/" + GameDomain + "/mods/" + modId,
            UpdatedAt = Date(n, "updatedAt")?.LocalDateTime,
            Adult = n.TryGetProperty("adultContent", out var ad) && ad.ValueKind == JsonValueKind.True,
            CanDirectDownload = false,
            ExtraNote = "Nexus 下载需要在网页上点（免费账号登录后即可）",
        };
    }

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Long(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l)) return l;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var p)) return p;
        return null;
    }

    private static DateTimeOffset? Date(JsonElement e, string name)
    {
        var s = Str(e, name);
        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string Describe(int status) => status switch
    {
        401 or 403 => "Nexus 说这个 API Key 无效或已过期（401/403）。去「设置」里换一个。",
        404 => "Nexus 上找不到这个游戏或这个模组（404）。",
        429 => "请求太频繁，被 Nexus 限流了（429）。等一会儿再试。",
        400 => "Nexus 拒绝了这次查询（400）。可能是关键词里有特殊字符。",
        _ => $"Nexus 接口返回 HTTP {status}。",
    };

    private static string Trim(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s!.Length <= max ? s : s.Substring(0, max) + "…";
    }

    public void Dispose() { }
}
