using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

public sealed class NexusApiException : Exception
{
    public int StatusCode { get; }
    public NexusApiException(int status, string message) : base(message) => StatusCode = status;
}

/// <summary>
/// Nexus Mods 公开 API 的最小封装（只读）。需要用户在设置里填免费 API Key。
/// 注意：v1 API 没有文本搜索接口 —— 只能拉 latest_added / trending / updated，然后在本地过滤。
/// 文件下载走 Nexus 网站且需要 Premium，所以这里只给"打开网页"和"用内置浏览器点下载"。
/// </summary>
public sealed class NexusClient : IDisposable
{
    public const string GameDomain = "scavprototype";
    private const string Base = "https://api.nexusmods.com/v1";
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    private readonly HttpClient _http;

    public NexusClient(string? apiKey)
    {
        ApiKey = apiKey;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Application-Name", "CU Launcher");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Application-Version", "1.0.0");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CULauncher/1.0.0");
        if (!string.IsNullOrWhiteSpace(apiKey))
            _http.DefaultRequestHeaders.TryAddWithoutValidation("apikey", apiKey.Trim());
    }

    public string? ApiKey { get; }
    public bool HasKey => !string.IsNullOrWhiteSpace(ApiKey);

    public async Task<bool> ValidateKeyAsync(CancellationToken ct = default)
    {
        if (!HasKey) return false;
        try
        {
            var json = await GetAsync($"{Base}/users/validate.json", ct);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("is_premium", out _) || doc.RootElement.TryGetProperty("name", out _);
        }
        catch { return false; }
    }

    public async Task<List<OnlineMod>> GetLatestAsync(int count = 60, CancellationToken ct = default)
        => Map(await FetchListAsync($"{Base}/games/{GameDomain}/mods/latest_added.json?count={count}", ct));

    public async Task<List<OnlineMod>> GetTrendingAsync(int count = 60, CancellationToken ct = default)
        => Map(await FetchListAsync($"{Base}/games/{GameDomain}/mods/trending.json?count={count}", ct));

    /// <summary>最近更新的模组（Nexus 的 latest_updated 榜，固定 10 条）。</summary>
    public async Task<List<OnlineMod>> GetUpdatedAsync(CancellationToken ct = default)
        => Map(await FetchListAsync($"{Base}/games/{GameDomain}/mods/latest_updated.json", ct));

    /// <summary>三个榜合并去重后按更新时间倒序（Nexus v1 每个榜固定 10 条，合并最多 30 条）。</summary>
    public async Task<List<OnlineMod>> GetAllAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var seen = new Dictionary<string, OnlineMod>();
        var jobs = new (string label, Func<CancellationToken, Task<List<OnlineMod>>> run)[]
        {
            ("最新发布", c => GetLatestAsync(60, c)),
            ("热门", c => GetTrendingAsync(60, c)),
            ("最近更新", c => GetUpdatedAsync(c)),
        };
        foreach (var (label, run) in jobs)
        {
            progress?.Report("正在拉取：" + label + "…");
            try
            {
                foreach (var m in await run(ct)) seen.TryAdd(m.Key, m);
            }
            catch (NexusApiException ex) { progress?.Report(label + " 失败：" + ex.Message); }
        }
        return seen.Values
            .OrderByDescending(m => m.UpdatedAt ?? DateTime.MinValue)
            .ToList();
    }

    /// <summary>拉单个模组的完整详情（带 description 正文、点赞数）。</summary>

    public async Task<OnlineMod?> GetModAsync(string modId, CancellationToken ct = default)
    {
        var json = await GetAsync($"{Base}/games/{GameDomain}/mods/{modId}.json", ct);
        using var doc = JsonDocument.Parse(json);
        return MapOne(doc.RootElement);
    }

    private async Task<JsonElement> FetchListAsync(string url, CancellationToken ct)
    {
        var json = await GetAsync(url, ct);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private async Task<string> GetAsync(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            var code = (int)resp.StatusCode;
            var hint = code switch
            {
                401 or 403 => "API Key 无效或没有权限（Nexus 免费 Key 需要在 account 页面生成）",
                404 => "游戏域名或模组 ID 不存在",
                429 => "请求太频繁，Nexus 限流了，等一会儿再试",
                _ => "HTTP " + code
            };
            throw new NexusApiException(code, hint + (body.Length is > 0 and < 300 ? "：" + body : ""));
        }
        return body;
    }

    private static List<OnlineMod> Map(JsonElement root)
    {
        var list = new List<OnlineMod>();
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in root.EnumerateArray())
            {
                var m = MapOne(el);
                if (m is not null) list.Add(m);
            }
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            // trending/updated 可能包一层 { "mods": [...] }
            if (root.TryGetProperty("mods", out var mods) && mods.ValueKind == JsonValueKind.Array)
                foreach (var el in mods.EnumerateArray())
                {
                    var m = MapOne(el);
                    if (m is not null) list.Add(m);
                }
            else
            {
                var m = MapOne(root);
                if (m is not null) list.Add(m);
            }
        }
        return list;
    }

    private static OnlineMod? MapOne(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        var id = Int(el, "mod_id")?.ToString();
        if (id is null) return null;

        var name = Str(el, "name") ?? ("模组 " + id);
        var summary = Str(el, "summary") ?? "";
        var description = Str(el, "description");
        if (string.IsNullOrWhiteSpace(summary)) summary = FirstLine(description ?? "");

        var updated = Long(el, "updated_timestamp") ?? Long(el, "updated_time");
        return new OnlineMod
        {
            Key = "nexus:" + id,
            SourceType = ModSourceType.Nexus,
            NexusModId = id,
            Name = name,
            Summary = Truncate(summary, 300),
            Description = description,
            Author = Str(el, "author") ?? Str(el, "uploaded_by"),
            Version = Str(el, "version"),
            Downloads = Long(el, "mod_downloads"),
            Endorsements = Long(el, "endorsement_count"),
            ImageUrl = Str(el, "picture_url"),
            PageUrl = $"https://www.nexusmods.com/{GameDomain}/mods/{id}",
            UpdatedAt = updated is null ? null : DateTimeOffset.FromUnixTimeSeconds(updated.Value).LocalDateTime,
            Adult = Bool(el, "adult") || Bool(el, "contains_adult_content"),
            CanDirectDownload = false,
            ExtraNote = "Nexus 下载需在网页上点（免费账号也可，只需登录）"
        };
    }

    private static string FirstLine(string s)
    {
        var t = s.Replace("\r", "").Split('\n').FirstOrDefault(l => l.Trim().Length > 0) ?? "";
        return t.Length > 300 ? t[..300] : t;
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    private static string? Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Long(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.TryGetInt64(out var l) ? l : (long)v.GetDouble();
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var p)) return p;
        return null;
    }

    private static int? Int(JsonElement el, string name) => (int?)Long(el, name);

    private static bool Bool(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public void Dispose() => _http.Dispose();
}
