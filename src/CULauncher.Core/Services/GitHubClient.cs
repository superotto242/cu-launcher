using System.Net.Http;
using System.Text.Json;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

public sealed class GitHubAsset
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public long Size { get; set; }
    public string SizeText => Size >= 1024 * 1024 ? (Size / 1024.0 / 1024.0).ToString("0.0") + " MB" : (Size / 1024.0).ToString("0") + " KB";
}

public sealed class GitHubRelease
{
    public string Tag { get; set; } = "";
    public string? Name { get; set; }
    public string Url { get; set; } = "";
    public DateTime? PublishedAt { get; set; }
    public string? Body { get; set; }
    public List<GitHubAsset> Assets { get; } = new();
    public bool Prerelease { get; set; }

    public string Version => Tag.TrimStart('v', 'V');
    /// <summary>优先挑 .dll / .zip 资产，且排除明显不是 Windows 的。</summary>
    public GitHubAsset? BestAsset
    {
        get
        {
            var candidates = Assets.Where(a =>
                a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                a.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                a.Name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)).ToList();
            return candidates.FirstOrDefault(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                   ?? candidates.FirstOrDefault();
        }
    }
}

/// <summary>GitHub 公共 API（无需 Key，未登录限流 60 次/小时，带 token 5000 次）。</summary>
public sealed class GitHubClient : IDisposable
{
    private readonly HttpClient _http;

    public GitHubClient(string? token = null)
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CULauncher/1.0.0");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        if (!string.IsNullOrWhiteSpace(token))
            _http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer " + token.Trim());
    }

    public static (string owner, string repo)? ParseSlug(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug)) return null;
        var s = slug.Trim();
        if (s.Contains("github.com", StringComparison.OrdinalIgnoreCase))
        {
            var idx = s.IndexOf("github.com", StringComparison.OrdinalIgnoreCase) + "github.com".Length;
            s = s[idx..].TrimStart('/', ':');
        }
        s = s.Trim('/');
        var parts = s.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        var repo = parts[1];
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repo = repo[..^4];
        return (parts[0], repo);
    }

    public async Task<GitHubRelease?> GetLatestReleaseAsync(string owner, string repo, CancellationToken ct = default)
    {
        try
        {
            var json = await GetAsync($"https://api.github.com/repos/{owner}/{repo}/releases/latest", ct);
            using var doc = JsonDocument.Parse(json);
            return MapRelease(doc.RootElement);
        }
        catch (HttpRequestException) { return null; }
    }

    public async Task<List<GitHubRelease>> GetReleasesAsync(string owner, string repo, int count = 10, CancellationToken ct = default)
    {
        var list = new List<GitHubRelease>();
        try
        {
            var json = await GetAsync($"https://api.github.com/repos/{owner}/{repo}/releases?per_page={count}", ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var r = MapRelease(el);
                if (r is not null) list.Add(r);
            }
        }
        catch { }
        return list;
    }

    /// <summary>把一个仓库包装成仓库列表里的条目。</summary>
    public async Task<OnlineMod?> GetRepoAsModAsync(string slug, CancellationToken ct = default)
    {
        var p = ParseSlug(slug);
        if (p is null) return null;
        try
        {
            var json = await GetAsync($"https://api.github.com/repos/{p.Value.owner}/{p.Value.repo}", ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var mod = new OnlineMod
            {
                Key = $"github:{p.Value.owner}/{p.Value.repo}",
                SourceType = ModSourceType.GitHub,
                GitHubOwner = p.Value.owner,
                GitHubRepo = p.Value.repo,
                Name = Str(root, "name") ?? p.Value.repo,
                Summary = Str(root, "description") ?? "",
                Author = p.Value.owner,
                Downloads = Long(root, "stargazers_count"),
                PageUrl = Str(root, "html_url"),
                UpdatedAt = ParseDate(Str(root, "pushed_at")),
                CanDirectDownload = true
            };
            var rel = await GetLatestReleaseAsync(p.Value.owner, p.Value.repo, ct);
            if (rel is not null)
            {
                mod.Version = rel.Version;
                var asset = rel.BestAsset;
                mod.DirectDownloadUrl = asset?.Url;
                mod.DirectDownloadName = asset?.Name;
                mod.UpdatedAt = rel.PublishedAt ?? mod.UpdatedAt;
                if (!string.IsNullOrWhiteSpace(rel.Body)) mod.Summary = Truncate(rel.Body!.Replace("\r", ""), 400);
            }
            else
            {
                mod.ExtraNote = "该仓库没有 Release，需要手动下载源码/构建产物";
                mod.CanDirectDownload = false;
            }
            return mod;
        }
        catch { return null; }
    }

    private async Task<string> GetAsync(string url, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(url, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"GitHub API {(int)resp.StatusCode}: {Truncate(body, 200)}");
        return body;
    }

    private static GitHubRelease? MapRelease(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        var tag = Str(el, "tag_name");
        if (tag is null) return null;
        var r = new GitHubRelease
        {
            Tag = tag,
            Name = Str(el, "name"),
            Url = Str(el, "html_url") ?? "",
            PublishedAt = ParseDate(Str(el, "published_at")),
            Body = Str(el, "body"),
            Prerelease = el.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True
        };
        if (el.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                r.Assets.Add(new GitHubAsset
                {
                    Name = Str(a, "name") ?? "",
                    Url = Str(a, "browser_download_url") ?? "",
                    Size = Long(a, "size") ?? 0
                });
            }
        }
        return r;
    }

    private static string? Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Long(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l)) return l;
        return null;
    }

    private static DateTime? ParseDate(string? s) =>
        DateTime.TryParse(s, out var d) ? d.ToLocalTime() : null;

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    public void Dispose() => _http.Dispose();
}
