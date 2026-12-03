using System.Net.Http;

namespace CULauncher.Core.Services;

public sealed class DepCandidate
{
    public long ModId { get; set; }
    public string Name { get; set; } = "";
    public string Author { get; set; } = "";
    public string? Version { get; set; }
    public long? Downloads { get; set; }
    public string PageUrl => $"https://www.nexusmods.com/{NexusClient.GameDomain}/mods/{ModId}";
}

public sealed class DepFetchResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public string? FilePath { get; set; }
    public DepCandidate? Candidate { get; set; }
    /// <summary>下载不成、但找到了候选时，给一个可以打开的内置浏览器地址。</summary>
    public string? FallbackUrl { get; set; }
}

/// <summary>
/// 按「缺失依赖的 GUID 猜出来的名字」去 Nexus 找候选，并尽量直接把包下下来。
/// Nexus 的直链需要 Premium 账号：不是 Premium 时会返回 403，
/// 这里会优雅退化成「打开模组页让用户点一下下载」，启动器照样接住。
/// </summary>
public sealed class NexusDepFetcher : IDisposable
{
    private readonly string _apiKey;
    private readonly HttpClient _http;

    public NexusDepFetcher(string apiKey)
    {
        _apiKey = apiKey;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
        _http.DefaultRequestHeaders.Add("apikey", apiKey);
        _http.DefaultRequestHeaders.Add("Application-Name", "CUL Launcher");
        _http.DefaultRequestHeaders.Add("Application-Version", "1.2.2");
        _http.DefaultRequestHeaders.Add("User-Agent", "CUL-Launcher/1.2.2");
    }

    public bool HasKey => !string.IsNullOrWhiteSpace(_apiKey);

    /// <summary>按关键词搜模组（走 GraphQL，和在线库同一套接口）。</summary>
    public async Task<List<DepCandidate>> SearchAsync(string query, int count = 6, CancellationToken ct = default)
    {
        if (!HasKey || string.IsNullOrWhiteSpace(query)) return new List<DepCandidate>();
        using var gql = new NexusGqlClient(_apiKey);
        var page = await gql.GetModsAsync(query, ModSort.Downloads, ModWindow.All, includeAdult: true,
            offset: 0, count: count, progress: null, ct: ct);
        return page.Mods.Select(m => new DepCandidate
        {
            ModId = long.TryParse(m.NexusModId, out var id) ? id : 0,
            Name = m.Name,
            Author = m.Author ?? "",
            Version = m.Version,
            Downloads = m.Downloads,
        }).Where(c => c.ModId > 0).ToList();
    }

    /// <summary>取这个模组最新主文件的信息：fileId + 文件名。</summary>
    private async Task<(long fileId, string fileName)?> GetLatestMainFileAsync(long modId, CancellationToken ct)
    {
        var url = $"https://api.nexusmods.com/v1/games/{NexusClient.GameDomain}/mods/{modId}/files.json?category=main";
        var json = await GetJsonAsync(url, ct);
        if (json is null) return null;
        if (!json.Value.TryGetProperty("files", out var files) || files.ValueKind != System.Text.Json.JsonValueKind.Array)
            return null;

        long bestId = 0;
        string bestName = "";
        DateTime bestTime = DateTime.MinValue;
        foreach (var f in files.EnumerateArray())
        {
            if (!f.TryGetProperty("file_id", out var idEl) || !idEl.TryGetInt64(out var id)) continue;
            var name = f.TryGetProperty("file_name", out var n) ? n.GetString() ?? "" : "";
            var t = DateTime.MinValue;
            if (f.TryGetProperty("uploaded_timestamp", out var ts) && ts.TryGetInt64(out var secs))
                t = DateTimeOffset.FromUnixTimeSeconds(secs).UtcDateTime;
            if (bestId == 0 || t > bestTime)
            {
                bestId = id;
                bestName = name;
                bestTime = t;
            }
        }
        return bestId == 0 ? null : (bestId, bestName);
    }

    /// <summary>Premium 直链；非 Premium 会抛 NexusApiException(403)。</summary>
    private async Task<string?> GetDownloadLinkAsync(long modId, long fileId, CancellationToken ct)
    {
        var url = $"https://api.nexusmods.com/v1/games/{NexusClient.GameDomain}/mods/{modId}/files/{fileId}/download_link.json";
        var json = await GetJsonAsync(url, ct);
        if (json is null) return null;
        if (json.Value.ValueKind != System.Text.Json.JsonValueKind.Array) return null;
        foreach (var item in json.Value.EnumerateArray())
            if (item.TryGetProperty("URI", out var uri)) return uri.GetString();
        return null;
    }

    /// <summary>
    /// 给一个候选，尝试「找主文件 → 拿直链 → 下到 data\downloads」。
    /// 失败时返回 FallbackUrl（模组页），调用方可以打开内置浏览器接力。
    /// </summary>
    public async Task<DepFetchResult> TryDownloadAsync(DepCandidate cand, IProgress<string>? progress, CancellationToken ct = default)
    {
        var result = new DepFetchResult { Candidate = cand, FallbackUrl = cand.PageUrl };
        if (!HasKey)
        {
            result.Message = "没有配 Nexus API Key，只能打开页面手动下。";
            return result;
        }

        try
        {
            progress?.Report($"查 {cand.Name} 的文件列表…");
            var file = await GetLatestMainFileAsync(cand.ModId, ct);
            if (file is null)
            {
                result.Message = "这个模组没有可下载的主文件，打开页面自己挑一个吧。";
                return result;
            }

            progress?.Report("取下载直链…");
            var link = await GetDownloadLinkAsync(cand.ModId, file.Value.fileId, ct);
            if (string.IsNullOrWhiteSpace(link))
            {
                result.Message = "没拿到直链，打开页面手动下载。";
                return result;
            }

            var name = SafeName(file.Value.fileName, cand.Name);
            var dir = System.IO.Path.Combine(AppPaths.DataDir, "downloads");
            System.IO.Directory.CreateDirectory(dir);
            var target = System.IO.Path.Combine(dir, name);
            if (System.IO.File.Exists(target))
                target = System.IO.Path.Combine(dir,
                    System.IO.Path.GetFileNameWithoutExtension(name) + "_" + DateTime.Now.ToString("HHmmss") +
                    System.IO.Path.GetExtension(name));

            progress?.Report("下载中…");
            using var resp = await _http.GetAsync(link, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                result.Message = $"直链不可用（HTTP {(int)resp.StatusCode}），打开页面手动下载。";
                return result;
            }

            await using (var fs = System.IO.File.Create(target))
                await resp.Content.CopyToAsync(fs, ct);

            var size = new System.IO.FileInfo(target).Length;
            if (size < 1024)
            {
                result.Message = "下下来的文件太小，八成被拦了，打开页面手动下载。";
                try { System.IO.File.Delete(target); } catch { }
                return result;
            }

            result.Ok = true;
            result.FilePath = target;
            result.Message = $"已下载 {name}（{size / 1024.0:0.#} KB）";
            return result;
        }
        catch (NexusApiException ex)
        {
            result.Message = ex.StatusCode == 403
                ? "Nexus 直链只对 Premium 账号开放 —— 已帮你打开模组页，点一下 Manual 下载，启动器会自动接住。"
                : ex.Message;
            return result;
        }
        catch (Exception ex)
        {
            result.Message = "下载失败：" + ex.Message;
            return result;
        }
    }

    private static string SafeName(string fileName, string fallback)
    {
        var name = string.IsNullOrWhiteSpace(fileName) ? fallback + ".zip" : fileName;
        foreach (var c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }

    private async Task<System.Text.Json.JsonElement?> GetJsonAsync(string url, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            throw new NexusApiException((int)resp.StatusCode, resp.StatusCode switch
            {
                System.Net.HttpStatusCode.Unauthorized => "Nexus API Key 无效（401）。",
                System.Net.HttpStatusCode.Forbidden => "Nexus 拒绝了这次请求（403，多为非 Premium 账号取直链）。",
                System.Net.HttpStatusCode.NotFound => "Nexus 上找不到这个资源（404）。",
                System.Net.HttpStatusCode.TooManyRequests => "Nexus 限流了（429），等几十秒再试。",
                _ => $"Nexus 返回 HTTP {(int)resp.StatusCode}：{Trim(body)}",
            });
        }
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await System.Text.Json.JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return doc.RootElement.Clone();
    }

    private static string Trim(string s) => s.Length <= 160 ? s : s[..160] + "…";

    public void Dispose() => _http.Dispose();
}
